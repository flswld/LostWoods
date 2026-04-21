// Drives the local avatar's outbound motion sync via a fixed-cadence "shuttle":
//
//   - A single timer ticks every (1 / ShuttleHz) seconds (default 10Hz → 100ms).
//   - Each tick:
//       1. If a local avatar exists, gather its current motion as one ENTITY_MOVE
//          CombatInvokeEntry and store it keyed by entity_id. Multiple gathers for
//          the same entity within one tick are deduped — last-write-wins — since
//          sending the same entity's motion twice in one packet is pure waste.
//       2. Assemble all deduped entries into one CombatInvocationsNotify, wrap it
//          as one UnionCmd, append to the UnionCmdNotify "shuttle bus".
//       3. If the shuttle bus has anything on board, send; otherwise do nothing.
//
// Future message types (AbilityInvocations, etc.) can contribute additional UnionCmd
// entries to the same shuttle tick — the cadence and batching stay consistent.
//
// Wire-level reference: hk4e-go gate/net/proto_endecode.go:156-209 recursively decodes
// UnionCmdNotify.cmd_list entries by their embedded message_id.
//
// MotionState inference is velocity-based (grounded + horizontal speed band). We emit
// MotionFallOnGround for exactly one tick on the landing transition; other transient
// states (climb/swim/fly) are out of scope for v1.
using System;
using System.Collections.Generic;
using Google.Protobuf;
using UnityEngine;
using LostWoods.Net.Hk4e.Client;
using Proto;

namespace LostWoods.Net.Hk4e.SceneEntity
{
    [RequireComponent(typeof(EntityManager))]
    public sealed class LocalAvatarMotionUploader : MonoBehaviour
    {
        [Tooltip("How often the shuttle runs (Hz). Each tick: gather one sample per moving entity, " +
                 "then flush a UnionCmdNotify if anything is pending.")]
        public float ShuttleHz = 10.0f;

        [Tooltip("Horizontal speed (m/s) above which MotionWalk is reported.")]
        public float WalkThreshold = 0.1f;

        [Tooltip("Horizontal speed (m/s) above which MotionRun is reported.")]
        public float RunThreshold = 2.0f;

        private EntityManager _entityManager;
        private Hk4eClient _client;
        private GameObject _localPlayer;
        private CharacterController _cc;
        private float _shuttleTimer;
        private float _sceneStart;
        private uint _reliableSeq;
        private MotionState _lastState = MotionState.MotionNone;
        private bool _wasGrounded = true;
        private ushort _combatCmdId;

        // Per-tick dedupe bucket for ENTITY_MOVE entries (keyed by entity_id, last-write-wins).
        // Cleared at the end of every shuttle tick.
        private readonly Dictionary<uint, CombatInvokeEntry> _pendingMoves = new Dictionary<uint, CombatInvokeEntry>(4);

        private void Awake()
        {
            _entityManager = GetComponent<EntityManager>();
        }

        private void Start()
        {
            var runner = Hk4eClientRunner.Instance;
            _client = runner != null ? runner.Client : null;

            if (!CmdIdRegistry.TryGetCmdId<CombatInvocationsNotify>(out _combatCmdId))
            {
                Debug.LogError("[LocalAvatarMotionUploader] CombatInvocationsNotify cmdId not registered — disabling");
                enabled = false;
                return;
            }

            if (_entityManager != null)
            {
                _entityManager.OnLocalAvatarSpawned    += OnLocalSpawned;
                _entityManager.OnLocalAvatarDespawning += OnLocalDespawning;
                if (_entityManager.LocalAvatar != null) OnLocalSpawned(_entityManager.LocalAvatar);
            }
            _sceneStart = Time.realtimeSinceStartup;
        }

        private void OnDestroy()
        {
            if (_entityManager != null)
            {
                _entityManager.OnLocalAvatarSpawned    -= OnLocalSpawned;
                _entityManager.OnLocalAvatarDespawning -= OnLocalDespawning;
            }
        }

        private void OnLocalSpawned(GameObject player)
        {
            _localPlayer = player;
            _cc = player != null ? player.GetComponent<CharacterController>() : null;
            _lastState     = MotionState.MotionNone;
            _wasGrounded   = true;
            _reliableSeq   = 0;
            _shuttleTimer  = 0f;
        }

        private void OnLocalDespawning(Vector3 lastPos, Quaternion lastRot)
        {
            // Take one last sample so the server sees our final transform before the switch,
            // then fire an unscheduled shuttle.
            GatherMotion();
            RunShuttle();
            _localPlayer = null;
            _cc = null;
        }

        private void Update()
        {
            if (_client == null) return;

            float interval = 1.0f / Mathf.Max(ShuttleHz, 1.0f);
            _shuttleTimer += Time.deltaTime;
            if (_shuttleTimer < interval) return;
            // Catch up cleanly even if a frame hiccup pushed us past multiple intervals.
            _shuttleTimer %= interval;

            GatherMotion();
            RunShuttle();
        }

        // Step 1: sample current motion and stash as a dedupe-keyed CombatInvokeEntry.
        private void GatherMotion()
        {
            if (_localPlayer == null) return;
            uint entityId = _entityManager != null ? _entityManager.ActiveAvatarEntityId : 0u;
            if (entityId == 0) return;

            var t = _localPlayer.transform;
            var velocity = _cc != null ? _cc.velocity : Vector3.zero;
            var state = InferMotionState(velocity);
            bool stateChanged = state != _lastState;
            _lastState = state;

            var motion = new MotionInfo
            {
                Pos   = MotionConverter.FromUnityVector3(t.position),
                Rot   = MotionConverter.FromUnityEuler(t.rotation),
                Speed = MotionConverter.FromUnityVector3(velocity),
                State = state,
            };
            var move = new EntityMoveInfo
            {
                EntityId    = entityId,
                MotionInfo  = motion,
                SceneTime   = (uint)Mathf.Max(0f, (Time.realtimeSinceStartup - _sceneStart) * 1000f),
                ReliableSeq = ++_reliableSeq,
                IsReliable  = stateChanged,
            };
            // Last-write-wins dedupe: if GatherMotion is called twice in one tick, only
            // the most recent sample for this entity survives into the packet.
            _pendingMoves[entityId] = new CombatInvokeEntry
            {
                ArgumentType = CombatTypeArgument.EntityMove,
                ForwardType  = ForwardType.ForwardToAll,
                CombatData   = move.ToByteString(),
            };
        }

        // Step 2+3: wrap all pending entries into a single CombatInvocationsNotify, push
        // that as one UnionCmd onto the shuttle bus, and fire if the bus isn't empty.
        private void RunShuttle()
        {
            var union = new UnionCmdNotify();

            if (_pendingMoves.Count > 0)
            {
                var combat = new CombatInvocationsNotify();
                foreach (var entry in _pendingMoves.Values)
                    combat.InvokeList.Add(entry);
                _pendingMoves.Clear();

                union.CmdList.Add(new UnionCmd
                {
                    MessageId = _combatCmdId,
                    Body      = combat.ToByteString(),
                });
            }

            // Future: other per-tick message sources (AbilityInvocations, etc.) append
            // additional UnionCmd entries here before the flush.

            if (union.CmdList.Count == 0) return;
            try { _client.Send(union); }
            catch (Exception e) { Debug.LogException(e); }
        }

        private MotionState InferMotionState(Vector3 velocity)
        {
            bool grounded = _cc != null && _cc.isGrounded;
            // One-shot landing signal: fires exactly once on the sample that sees the
            // ground→air → ground transition.
            if (grounded && !_wasGrounded)
            {
                _wasGrounded = true;
                return MotionState.MotionFallOnGround;
            }
            _wasGrounded = grounded;

            if (!grounded)
            {
                return velocity.y > 0.1f ? MotionState.MotionJump : MotionState.MotionDrop;
            }
            Vector3 flat = new Vector3(velocity.x, 0f, velocity.z);
            float speed = flat.magnitude;
            if (speed < WalkThreshold) return MotionState.MotionStandby;
            if (speed < RunThreshold)  return MotionState.MotionWalk;
            return MotionState.MotionRun;
        }
    }
}
