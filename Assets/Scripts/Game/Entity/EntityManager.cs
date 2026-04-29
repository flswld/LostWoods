// BigWorld-scoped entity manager. Subscribes to hk4e server notifies and
// spawns/despawns Avatar GameObjects accordingly.
//
// First-version scope:
//   - Only ProtEntityAvatar is materialised. Other types are logged and skipped.
//   - SceneTeamUpdateNotify is consumed to learn which entity_id is the active local avatar.
//     If an Appear arrives before the first team update, the spawn is tracked as a
//     "pending classification" and upgraded to local when the team update lands.
//   - CombatInvocationsNotify (server → client) delivers remote-avatar motion via
//     EntityMoveInfo entries; we hard-snap transforms (no interpolation yet).
//     Local avatar upload is driven by LocalAvatarMotionUploader (a sibling component).
//
// Camera / joystick handover during character switch:
//   On local avatar despawn, OnLocalAvatarDespawning fires with the last-known transform so
//   HiddenController / camera-follow can pin in place until the replacement appears.
using System;
using System.Collections.Generic;
using Google.Protobuf;
using UnityEngine;
using LostWoods.Net.Hk4e.Client;
using Proto;

namespace LostWoods.Game.Entity
{
    public sealed class EntityManager : MonoBehaviour
    {
        private Hk4eClient _client;
        private readonly Dictionary<uint, EntityView> _entities = new Dictionary<uint, EntityView>();
        private uint _activeAvatarEntityId;
        private readonly HashSet<uint> _teamAvatarEntityIds = new HashSet<uint>();
        private bool _teamInfoReady;

        // Tracks the local avatar's last transform so camera/Hidden can freeze during a switch.
        private Vector3 _lastLocalPos;
        private Quaternion _lastLocalRot = Quaternion.identity;

        /// <summary>Fires when a local-controlled avatar spawns (initial login or character switch).</summary>
        public event Action<GameObject> OnLocalAvatarSpawned;
        /// <summary>Fires right before the current local avatar is destroyed. Pos/Rot carry its last transform.</summary>
        public event Action<Vector3, Quaternion> OnLocalAvatarDespawning;

        public GameObject LocalAvatar
        {
            get
            {
                if (_activeAvatarEntityId == 0) return null;
                return _entities.TryGetValue(_activeAvatarEntityId, out var v) ? v.Root : null;
            }
        }

        /// <summary>Entity id of the current local avatar, 0 if none.</summary>
        public uint ActiveAvatarEntityId => _activeAvatarEntityId;

        private void Awake()
        {
            var runner = Hk4eClientRunner.Instance;
            _client = runner.Client;
            _client.OnMessage       += OnMessage;
            _client.OnReEnterScene  += OnReEnterScene;
        }

        private void OnDestroy()
        {
            if (_client != null)
            {
                _client.OnMessage      -= OnMessage;
                _client.OnReEnterScene -= OnReEnterScene;
            }
            foreach (var v in _entities.Values) v.Destroy();
            _entities.Clear();
        }

        // Re-entry (MP join / teleport / dungeon) reuses the BigWorld Unity scene but the server
        // hands us a fresh world. Wipe all entity state so the incoming SceneEntityAppearNotify
        // wave starts clean. Fire OnLocalAvatarDespawning first so camera / BigWorldMapController detach
        // from the stale local avatar before it gets destroyed.
        private void OnReEnterScene(Proto.PlayerEnterSceneNotify notify)
        {
            if (_activeAvatarEntityId != 0
                && _entities.TryGetValue(_activeAvatarEntityId, out var local)
                && local.IsLocal)
            {
                CaptureLocalTransform(local);
                try { OnLocalAvatarDespawning?.Invoke(_lastLocalPos, _lastLocalRot); }
                catch (Exception e) { Debug.LogException(e); }
            }
            foreach (var v in _entities.Values) v.Destroy();
            _entities.Clear();
            _activeAvatarEntityId = 0;
            _teamAvatarEntityIds.Clear();
            _teamInfoReady = false;
            Debug.Log($"[EntityManager] re-enter scene (sceneId={notify.SceneId}) — entity state reset");
        }

        private void OnMessage(ushort cmdId, IMessage message)
        {
            switch (message)
            {
                case SceneEntityAppearNotify appear:       HandleAppear(appear); break;
                case SceneEntityDisappearNotify disappear: HandleDisappear(disappear); break;
                case SceneTeamUpdateNotify team:           HandleTeamUpdate(team); break;
                case CombatInvocationsNotify combat:       HandleCombatInvocations(combat); break;
            }
        }

        // Remote-avatar motion arrives as CombatInvokeEntry{ ENTITY_MOVE, combat_data=EntityMoveInfo }
        // inside CombatInvocationsNotify. We ignore entries whose entity_id is our own local avatar
        // (would be a server echo of our own upload).
        private void HandleCombatInvocations(CombatInvocationsNotify notify)
        {
            foreach (var entry in notify.InvokeList)
            {
                if (entry.ArgumentType != CombatTypeArgument.EntityMove) continue;
                EntityMoveInfo move;
                try { move = EntityMoveInfo.Parser.ParseFrom(entry.CombatData); }
                catch (Exception e)
                {
                    Debug.LogWarning($"[EntityManager] bad EntityMoveInfo: {e.Message}");
                    continue;
                }
                if (move.EntityId == 0 || move.EntityId == _activeAvatarEntityId) continue;
                if (!_entities.TryGetValue(move.EntityId, out var view)) continue;
                view.ApplyMotion(move.MotionInfo);
            }
        }

        private void HandleTeamUpdate(SceneTeamUpdateNotify notify)
        {
            _teamAvatarEntityIds.Clear();
            uint newActive = 0;
            foreach (var ta in notify.SceneTeamAvatarList)
            {
                if (ta.EntityId != 0) _teamAvatarEntityIds.Add(ta.EntityId);
                if (ta.IsPlayerCurAvatar && ta.PlayerUid == _client.Uid)
                    newActive = ta.EntityId;
            }
            _teamInfoReady = true;

            if (newActive != _activeAvatarEntityId)
            {
                // Promote / demote an already-spawned entity if the active id changes without
                // us having seen a matching Appear (shouldn't normally happen — belt and braces).
                if (_activeAvatarEntityId != 0 && _entities.TryGetValue(_activeAvatarEntityId, out var oldView) && oldView.IsLocal)
                {
                    DemoteLocal(oldView);
                }
                _activeAvatarEntityId = newActive;
                if (newActive != 0 && _entities.TryGetValue(newActive, out var newView) && !newView.IsLocal)
                {
                    PromoteToLocal(newView);
                }
            }
            Debug.Log($"[EntityManager] SceneTeamUpdateNotify — active={_activeAvatarEntityId}, team=[{string.Join(",", _teamAvatarEntityIds)}]");
        }

        private void HandleAppear(SceneEntityAppearNotify notify)
        {
            Debug.Log($"[EntityManager] SceneEntityAppearNotify type={notify.AppearType} count={notify.EntityList.Count}");
            foreach (var info in notify.EntityList)
            {
                SpawnOne(info);
            }
        }

        private void HandleDisappear(SceneEntityDisappearNotify notify)
        {
            Debug.Log($"[EntityManager] SceneEntityDisappearNotify type={notify.DisappearType} ids=[{string.Join(",", notify.EntityList)}]");
            foreach (var id in notify.EntityList)
            {
                DespawnOne(id);
            }
        }

        private void SpawnOne(SceneEntityInfo info)
        {
            if (info.EntityType != ProtEntityType.ProtEntityAvatar)
            {
                // Debug.Log($"[EntityManager] skip non-avatar entity {info.EntityId} (type={info.EntityType})");
                return;
            }
            if (_entities.ContainsKey(info.EntityId))
            {
                Debug.LogWarning($"[EntityManager] duplicate appear for entity {info.EntityId}, ignoring");
                return;
            }

            uint avatarId = info.Avatar != null ? info.Avatar.AvatarId : 0;
            if (!AvatarPrefabTable.TryGetPrefabPath(avatarId, out var resPath))
            {
                Debug.LogWarning($"[EntityManager] no prefab mapping for avatar_id={avatarId} (entity {info.EntityId})");
                return;
            }
            var prefab = Resources.Load(resPath);
            if (prefab == null)
            {
                Debug.LogError($"[EntityManager] prefab '{resPath}' not found in Resources");
                return;
            }

            var go = (GameObject)Instantiate(prefab);
            var view = new EntityView(info.EntityId, info.EntityType, avatarId, isLocal: false, root: go);
            view.ApplyMotion(info.MotionInfo);
            _entities[info.EntityId] = view;

            // Decide whether this is the local avatar.
            bool shouldBeLocal = _teamInfoReady
                ? (info.EntityId == _activeAvatarEntityId)
                : false; // defer; team update will promote later

            if (shouldBeLocal)
            {
                PromoteToLocal(view);
            }
            else
            {
                // Remote avatar: disable local-only control scripts if the prefab ships with them.
                DisableLocalControls(go);
            }
            Debug.Log($"[EntityManager] spawned entity={info.EntityId} avatar_id={avatarId} local={shouldBeLocal}");
        }

        private void DespawnOne(uint entityId)
        {
            if (!_entities.TryGetValue(entityId, out var view)) return;
            _entities.Remove(entityId);
            if (view.IsLocal)
            {
                CaptureLocalTransform(view);
                try { OnLocalAvatarDespawning?.Invoke(_lastLocalPos, _lastLocalRot); }
                catch (Exception e) { Debug.LogException(e); }
                _activeAvatarEntityId = 0;
            }
            view.Destroy();
        }

        // Mark view as local: enable PlayerMoveController (prefab already carries it), bind joystick,
        // tag as "Player", restore last known transform if we just switched characters.
        private void PromoteToLocal(EntityView view)
        {
            if (view.IsLocal) return;

            // Swap in a new local view, preserving stats from the same EntityView record.
            var upgraded = new EntityView(view.EntityId, view.EntityType, view.AvatarId, isLocal: true, root: view.Root);
            _entities[view.EntityId] = upgraded;
            _activeAvatarEntityId = view.EntityId;

            var go = view.Root;
            go.tag = "Player";

            // If we just despawned a previous local avatar, the server-sent pos may differ slightly
            // from the last-known local pos; use the server pos (already applied in SpawnOne),
            // but stash the current transform as the "last local" baseline.
            _lastLocalPos = go.transform.position;
            _lastLocalRot = go.transform.rotation;

            EnableLocalControls(go);

            try { OnLocalAvatarSpawned?.Invoke(go); }
            catch (Exception e) { Debug.LogException(e); }
        }

        private void DemoteLocal(EntityView view)
        {
            CaptureLocalTransform(view);
            try { OnLocalAvatarDespawning?.Invoke(_lastLocalPos, _lastLocalRot); }
            catch (Exception e) { Debug.LogException(e); }
            DisableLocalControls(view.Root);
            var demoted = new EntityView(view.EntityId, view.EntityType, view.AvatarId, isLocal: false, root: view.Root);
            _entities[view.EntityId] = demoted;
        }

        private void CaptureLocalTransform(EntityView view)
        {
            if (view.Root == null) return;
            _lastLocalPos = view.Root.transform.position;
            _lastLocalRot = view.Root.transform.rotation;
        }

        private static void EnableLocalControls(GameObject go)
        {
            var pmc = go.GetComponent<PlayerMoveController>();
            if (pmc != null)
            {
                pmc.enabled = true;
                var joystickGo = GameObject.Find("Variable Joystick");
                if (joystickGo != null) pmc.joystick = joystickGo.GetComponent<Joystick>();
            }
            var cc = go.GetComponent<CharacterController>();
            if (cc != null) cc.enabled = true;
        }

        private static void DisableLocalControls(GameObject go)
        {
            var pmc = go.GetComponent<PlayerMoveController>();
            if (pmc != null) pmc.enabled = false;
            var cc = go.GetComponent<CharacterController>();
            if (cc != null) cc.enabled = false;
        }
    }
}
