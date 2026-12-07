// 通过固定节奏的 "班车" 机制驱动本地角色的上行运动同步:
//
//   - 单一定时器每 (1 / ShuttleHz) 秒触发一次(默认 10Hz → 100ms)。
//   - 每次 tick:
//       1. 如果本地角色存在,采样当前运动并打包成一个 ENTITY_MOVE CombatInvokeEntry,
//          以 entity_id 为 key 暂存。同一 tick 内对同一实体多次采样会去重(后写入覆盖前写入),
//          因为同一实体的运动数据放两份在同一个包里完全是浪费。
//       2. 把所有去重后的条目打包成一个 CombatInvocationsNotify,再裹成一个 UnionCmd,
//          追加到 UnionCmdNotify 这辆"班车"上。
//       3. 如果班车上有东西,发出去;否则什么也不做。
//
// 未来其他消息类型(AbilityInvocations 等)可以在同一 tick 里加入额外 UnionCmd 条目 —
// 节奏和批量发送保持一致。
//
// 协议层参考: lost-woods-go gate/net/proto_endecode.go:156-209 按 cmd_list 条目内嵌的 message_id
// 递归解码 UnionCmdNotify。
//
// 从当前受控角色（含隐身替身）读取接地状态与整帧速度，首次采样到落地时发送 MotionFallOnGround。
using System;
using System.Collections.Generic;
using Google.Protobuf;
using UnityEngine;
using LostWoods.Net;
using Proto;

namespace LostWoods.Game
{
    [RequireComponent(typeof(EntityManager))]
    public sealed class LocalAvatarMotionUploader : MonoBehaviour
    {
        [Tooltip("班车节奏 (Hz)。每次 tick: 给每个移动的实体采一次样, " +
                 "如果有待发的就 flush 一个 UnionCmdNotify。")]
        public float ShuttleHz = 10.0f;

        [Tooltip("水平速度(m/s)高于此值时上报 MotionWalk。")]
        public float WalkThreshold = MotionConverter.DefaultWalkThreshold;

        [Tooltip("水平速度(m/s)高于此值时上报 MotionRun。")]
        public float RunThreshold = MotionConverter.DefaultRunThreshold;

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

        // 每个 tick 内的 ENTITY_MOVE 去重桶(以 entity_id 为 key,后写入覆盖前写入)。
        // 每次班车跑完都会清空。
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
            // 即使一帧卡顿跨过了多个 interval,也干净地追上。
            _shuttleTimer %= interval;

            GatherMotion();
            RunShuttle();
        }

        // 第 1 步: 采样当前运动,打包成 CombatInvokeEntry 放入去重桶。
        private void GatherMotion()
        {
            if (_localPlayer == null) return;
            uint entityId = _entityManager != null ? _entityManager.ActiveAvatarEntityId : 0u;
            if (entityId == 0) return;

            var mover = _entityManager.ControlledMover;
            var t = mover ? mover.transform : _localPlayer.transform;
            var velocity = mover ? mover.Velocity : _cc ? _cc.velocity : Vector3.zero;
            bool grounded = mover ? mover.IsGrounded : _cc && _cc.isGrounded;
            var state = InferMotionState(velocity, grounded, mover);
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
            // 后写入覆盖去重: 如果同一 tick 内调了两次 GatherMotion,
            // 只有该实体最近一次采样会进入网络包。
            _pendingMoves[entityId] = new CombatInvokeEntry
            {
                ArgumentType = CombatTypeArgument.EntityMove,
                ForwardType  = ForwardType.ForwardToAll,
                CombatData   = move.ToByteString(),
            };
        }

        // 第 2+3 步: 把所有暂存条目封装成一个 CombatInvocationsNotify,
        // 作为一个 UnionCmd 放上班车,班车非空就发出去。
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

            // 未来: 其他每帧消息源(AbilityInvocations 等)在这里追加 UnionCmd
            // 条目,然后再 flush。

            if (union.CmdList.Count == 0) return;
            try { _client.Send(union); }
            catch (Exception e) { Debug.LogException(e); }
        }

        private MotionState InferMotionState(Vector3 velocity, bool grounded, PlayerMover mover)
        {
            // 落地一次性信号: 只在"地面→空中→地面"这次切换的那一帧
            // 恰好触发一次。
            if (grounded && !_wasGrounded)
            {
                _wasGrounded = true;
                return MotionState.MotionFallOnGround;
            }
            _wasGrounded = grounded;

            if (!grounded)
            {
                if (mover) return mover.AirMotion;
                return velocity.y > 0.1f ? MotionState.MotionJump : MotionState.MotionDrop;
            }
            // 起跑和收步期间按输入同步跑步或停步动作，实际位移仍通过 Speed 发送。
            return mover?.GroundRunTransition ?? MotionConverter.GroundGait(velocity, mover, WalkThreshold, RunThreshold);
        }
    }
}
