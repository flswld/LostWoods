// BigWorld 场景作用域的实体管理器。订阅 hk4e 服务端的 notify,按需生成/销毁 Avatar GameObject。
//
// 当前版本范围:
//   - 只实例化 ProtEntityAvatar 类型,其他实体类型只记录日志后跳过。
//   - 通过 SceneTeamUpdateNotify 得知当前本地角色的 entity_id。
//     如果 Appear 先于第一次队伍更新到达,先标记为"待分类",等队伍更新到达后再升级为 local。
//   - CombatInvocationsNotify(服务端 → 客户端)通过 EntityMoveInfo 携带远端角色的运动数据;
//     我们直接硬切 transform(暂未做插值)。本地角色的上行运动由同 GameObject 上的兄弟组件
//     LocalAvatarMotionUploader 驱动。
//
// 角色切换时相机 / 摇杆的交接:
//   本地角色销毁时,OnLocalAvatarDespawning 携带最后一次已知 transform 触发,
//   让 HiddenToggle / 相机跟随能够定格在原地,直到新角色出现。
using System;
using System.Collections.Generic;
using Google.Protobuf;
using UnityEngine;
using LostWoods.Net;
using Proto;

namespace LostWoods.Game
{
    public sealed class EntityManager : MonoBehaviour
    {
        private Hk4eClient _client;
        private readonly Dictionary<uint, EntityView> _entities = new Dictionary<uint, EntityView>();
        private uint _activeAvatarEntityId;
        private readonly HashSet<uint> _teamAvatarEntityIds = new HashSet<uint>();
        private readonly HashSet<uint> _localTeamAvatarEntityIds = new HashSet<uint>();
        private bool _teamInfoReady;

        // 跟踪本地角色的最后一次 transform,角色切换瞬间相机/隐身组件可以定格在该处。
        private Vector3 _lastLocalPos;
        private Quaternion _lastLocalRot = Quaternion.identity;
        private PlayerMover _localMover;
        private HiddenToggle _hiddenToggle;

        internal PlayerMover ControlledMover
        {
            get
            {
                if (!_localMover) return null;
                var standIn = _hiddenToggle ? _hiddenToggle.ActiveStandIn : null;
                var mover = standIn ? standIn : _localMover;
                return mover.isActiveAndEnabled ? mover : null;
            }
        }

        /// <summary>本地操控的角色生成时触发(首次登录或角色切换)。</summary>
        public event Action<GameObject> OnLocalAvatarSpawned;
        /// <summary>当前本地角色即将被销毁前触发,Pos/Rot 携带其最后一次 transform。</summary>
        public event Action<Vector3, Quaternion> OnLocalAvatarDespawning;

        public GameObject LocalAvatar
        {
            get
            {
                if (_activeAvatarEntityId == 0) return null;
                return _entities.TryGetValue(_activeAvatarEntityId, out var v) ? v.Root : null;
            }
        }

        /// <summary>当前本地角色的 entity id,无本地角色时为 0。</summary>
        public uint ActiveAvatarEntityId => _activeAvatarEntityId;

        private void Awake()
        {
            _hiddenToggle = GetComponent<HiddenToggle>();
            var runner = Hk4eClientRunner.Instance;
            _client = runner.Client;
            _client.OnMessage       += OnMessage;
            _client.OnReEnterScene  += OnReEnterScene;
            // 启动 AvatarPrefabMap 异步加载。KCP 登录握手要花几秒,所以第一次 SceneEntityAppearNotify
            // 调用 SpawnOne 时,这张表一定已经加载完毕。
            StartCoroutine(AvatarPrefabTable.LoadAsync());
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

        // 每帧推进所有远端角色的 transform 插值(Lerp/Slerp 在 InterpDuration 秒内
        // 把 hard-set 平滑成一段过渡)。本地角色由 PlayerMover 驱动,Tick 内部 IsLocal 短路。
        private void Update()
        {
            foreach (var v in _entities.Values) v.Tick();
        }

        // 重新进入场景(多人加入 / 传送 / 副本)复用同一个 Unity BigWorld 场景,但服务端会给我们一份
        // 全新的世界。这里把所有实体状态清掉,让接下来的 SceneEntityAppearNotify 波次从零开始。
        // 优先触发 OnLocalAvatarDespawning,让相机 / BigWorldMap 在旧本地角色销毁前先解绑。
        private void OnReEnterScene(Proto.PlayerEnterSceneNotify notify)
        {
            if (_activeAvatarEntityId != 0
                && _entities.TryGetValue(_activeAvatarEntityId, out var local)
                && local.IsLocal)
            {
                NotifyLocalDespawning(local);
            }
            foreach (var v in _entities.Values) v.Destroy();
            _entities.Clear();
            _activeAvatarEntityId = 0;
            _teamAvatarEntityIds.Clear();
            _localTeamAvatarEntityIds.Clear();
            _teamInfoReady = false;
            Debug.Log($"[EntityManager] re-enter scene (sceneId={notify.SceneId}) — entity state reset");
        }

        private void OnMessage(ushort cmdId, IMessage message)
        {
            switch (message)
            {
                case SceneEntityAppearNotify appear:                  HandleAppear(appear); break;
                case SceneEntityDisappearNotify disappear:            HandleDisappear(disappear); break;
                case SceneTeamUpdateNotify team:                      HandleTeamUpdate(team); break;
                case CombatInvocationsNotify combat:                  HandleCombatInvocations(combat); break;
                case EvtEntityRenderersChangedNotify renderersNotify: HandleRenderersChanged(renderersNotify); break;
            }
        }

        // 远端玩家隐身/显身的同步信号。显式状态(非 toggle):RendererChangedInfo.ChangedRenderers
        // map 为空 = 显身;非空 = 隐身。即使丢包/补发也能保证两端一致,不会因 toggle 错位而反过来。
        // 发送方用 ForwardToAllExceptCur,服务端不再 echo 给自己,但保留 _activeAvatarEntityId
        // 检查作为最后保险。
        private void HandleRenderersChanged(EvtEntityRenderersChangedNotify notify)
        {
            if (notify.EntityId == 0 || notify.EntityId == _activeAvatarEntityId) return;
            if (!_entities.TryGetValue(notify.EntityId, out var view)) return;
            bool wantHidden = notify.RendererChangedInfo != null
                              && notify.RendererChangedInfo.ChangedRenderers.Count > 0;
            view.SetVisible(!wantHidden);
            Debug.Log($"[EntityManager] entity={notify.EntityId} renderers changed, hidden={wantHidden}");
        }

        // 远端角色的运动数据以 CombatInvokeEntry{ ENTITY_MOVE, combat_data=EntityMoveInfo } 的形式
        // 装在 CombatInvocationsNotify 里下发。我们忽略 entity_id 等于自己本地角色的条目(那是服务端
        // 把我们刚上传的运动 echo 回来的)。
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
            var oldTeamIds = new List<uint>(_teamAvatarEntityIds);
            var teamAvatarSnapshot = new List<SceneTeamAvatar>(notify.SceneTeamAvatarList.Count);
            _teamAvatarEntityIds.Clear();
            _localTeamAvatarEntityIds.Clear();
            uint newActive = 0;
            foreach (var ta in notify.SceneTeamAvatarList)
            {
                if (ta.EntityId != 0)
                {
                    _teamAvatarEntityIds.Add(ta.EntityId);
                    teamAvatarSnapshot.Add(ta);
                }
                if (ta.PlayerUid == _client.Uid && ta.EntityId != 0)
                    _localTeamAvatarEntityIds.Add(ta.EntityId);
                if (ta.IsPlayerCurAvatar && ta.PlayerUid == _client.Uid)
                {
                    newActive = ta.EntityId;
                }
            }
            _teamInfoReady = true;

            // 3.2 客户端路径下切角不一定有配套的 VISION_REPLACE appear/disappear。
            // SceneTeamUpdateNotify 在 MP 中是整份 world avatar roster:谁不在新快照里,
            // 本地就必须清掉谁,否则远端玩家切角/退出后旧实体会卡在最后一帧。
            foreach (uint oldId in oldTeamIds)
            {
                if (oldId != 0 && !_teamAvatarEntityIds.Contains(oldId))
                    DespawnOne(oldId);
            }

            if (newActive != _activeAvatarEntityId)
            {
                // 如果 active id 变更但我们没看到对应的 Appear,把已存在的实体升级/降级
                // (正常情况下不该发生 — 防御性处理)。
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

            // 3.2 切角没有 VISION_REPLACE 时,本机和远端新角色都靠 SceneTeamAvatar.SceneEntityInfo
            // 补 spawn。_activeAvatarEntityId 已经更新,所以 SpawnOne 能正确区分本地/远端。
            foreach (var ta in teamAvatarSnapshot)
            {
                if (ta.EntityId == 0 || _entities.ContainsKey(ta.EntityId) || ta.SceneEntityInfo == null)
                    continue;
                SpawnOne(ta.SceneEntityInfo);
            }
            Debug.Log($"[EntityManager] SceneTeamUpdateNotify — active={_activeAvatarEntityId}, team=[{string.Join(",", _teamAvatarEntityIds)}]");
        }

        private void HandleAppear(SceneEntityAppearNotify notify)
        {
            // VisionType 的含义来自服务端实际下发的语义,不只是 logging hint:
            //   VISION_BORN   — 实体首次 spawn(进场全量同步 / NPC/monster 生成)
            //   VISION_MEET   — 新玩家/实体进入视野(其他客户端首次"看见"我)
            //   VISION_REPLACE— 角色切换(SetUpAvatarTeam/ChooseCurAvatarTeam/ChangeMpTeamAvatar),
            //                    Param 字段携带被替换的旧 entity id
            // 服务端发 REPLACE 之前会先发 SceneEntityDisappearNotify{VISION_REPLACE, [Param]},
            // 所以旧 entity 已经 DespawnOne,这里只需要 spawn 新 entity。本地角色切换的 promote
            // 依靠先到的 SceneTeamUpdateNotify(_activeAvatarEntityId 已更新成新 id),SpawnOne
            // 内部的 shouldBeLocal 判定会拿到 true。
            string suffix = notify.AppearType == VisionType.VisionReplace && notify.Param != 0
                ? $", replacedEntityId={notify.Param}"
                : string.Empty;
            Debug.Log($"[EntityManager] SceneEntityAppearNotify type={notify.AppearType} count={notify.EntityList.Count}{suffix}");
            foreach (var info in notify.EntityList)
            {
                SpawnOne(info);
            }
        }

        private void HandleDisappear(SceneEntityDisappearNotify notify)
        {
            // VISION_REPLACE 在 Disappear 这边表示"被替换掉的旧 entity"(后面会有一条 Appear)。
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
            var prefab = Resources.Load<GameObject>(resPath);
            if (prefab == null)
            {
                Debug.LogError($"[EntityManager] prefab '{resPath}' not found in Resources");
                return;
            }

            var go = SpawnMmdAvatar(prefab);
            // 先关掉 prefab 自带的 PlayerMover / CharacterController,再写入服务端位姿。
            // Android build target 下复用已加载角色时,CC 内部位置可能还停在 prefab 原点,
            // 如果下一帧 Move 先跑,会把刚设置好的 transform 拉回 (0,0,0)。
            DisableLocalControls(go);
            // normal 模型的材质/Shader 需要额外补光;桌面 Mmd4m 分支不挂这套组件。
            if (AvatarPrefabTable.UsesNormalPrefabs)
                NormalAvatarPointLight.Ensure(go);
            var view = new EntityView(info.EntityId, info.EntityType, avatarId, isLocal: false, root: go);
            view.ApplyMotion(info.MotionInfo);
            _entities[info.EntityId] = view;

            // 判定该实体是否为本地角色。
            bool shouldBeLocal = _teamInfoReady
                ? (info.EntityId == _activeAvatarEntityId)
                : false; // 暂缓判定;等下一次 team update 再升级。

            if (shouldBeLocal)
            {
                PromoteToLocal(view);
            }
            else
            {
                // 应用服务端 cache 的隐身状态 — 让新加入的玩家进场时直接看到对方
                // 当前的渲染状态(EntityRendererChangedInfo.ChangedRenderers 非空 = 隐身)。
                // 这个字段的填充依赖于发送方的 IsServerCache=true 和服务端的 cache 逻辑。
                var rendererInfo = info.EntityAuthorityInfo?.RendererChangedInfo;
                if (rendererInfo != null && rendererInfo.ChangedRenderers.Count > 0)
                {
                    view.SetVisible(false);
                }
            }
            Debug.Log($"[EntityManager] spawned entity={info.EntityId} avatar_id={avatarId} local={shouldBeLocal}");
        }

        private void DespawnOne(uint entityId)
        {
            if (!_entities.TryGetValue(entityId, out var view)) return;
            _entities.Remove(entityId);
            if (view.IsLocal)
            {
                NotifyLocalDespawning(view);
                _activeAvatarEntityId = 0;
            }
            view.Destroy();
        }

        // 把 view 标记为本地角色:启用 PlayerMover(prefab 自带),绑定摇杆,打 "Player" tag,
        // 如果是刚切换的角色还要恢复最后一次已知的 transform。
        private void PromoteToLocal(EntityView view)
        {
            if (view.IsLocal) return;

            // 替换为一个新的 local view,保留原 EntityView 记录里的字段。
            var upgraded = new EntityView(view.EntityId, view.EntityType, view.AvatarId, isLocal: true, root: view.Root);
            _entities[view.EntityId] = upgraded;
            _activeAvatarEntityId = view.EntityId;

            var go = view.Root;
            go.tag = "Player";

            // 如果我们刚销毁了上一个本地角色,服务端发的 pos 可能跟最后一次已知 local pos 略有差异;
            // 这里用服务端 pos(SpawnOne 已经应用),但把当前 transform 缓存为"最后一次 local"基线。
            _lastLocalPos = go.transform.position;
            _lastLocalRot = go.transform.rotation;

            _localMover = EnableLocalControls(go);

            try { OnLocalAvatarSpawned?.Invoke(go); }
            catch (Exception e) { Debug.LogException(e); }
        }

        private void DemoteLocal(EntityView view)
        {
            NotifyLocalDespawning(view);
            DisableLocalControls(view.Root);
            var demoted = new EntityView(view.EntityId, view.EntityType, view.AvatarId, isLocal: false, root: view.Root);
            _entities[view.EntityId] = demoted;
        }

        private void NotifyLocalDespawning(EntityView view)
        {
            var mover = ControlledMover;
            var pose = mover ? mover.transform : view.Root ? view.Root.transform : null;
            if (pose)
            {
                _lastLocalPos = pose.position;
                _lastLocalRot = pose.rotation;
            }
            // 最后一份运动快照仍要读取旧控制器，通知完成后才解绑。
            try { OnLocalAvatarDespawning?.Invoke(_lastLocalPos, _lastLocalRot); }
            catch (Exception e) { Debug.LogException(e); }
            _localMover = null;
        }

        private static PlayerMover EnableLocalControls(GameObject go)
        {
            var pmc = go.GetComponent<PlayerMover>();
            if (pmc != null)
            {
                pmc.enabled = true;
                var joystickGo = GameObject.Find("Variable Joystick");
                if (joystickGo != null) pmc.joystick = joystickGo.GetComponent<Joystick>();
            }
            var cc = go.GetComponent<CharacterController>();
            if (cc != null) cc.enabled = true;
            return pmc;
        }

        private static void DisableLocalControls(GameObject go)
        {
            var pmc = go.GetComponent<PlayerMover>();
            if (pmc != null) pmc.enabled = false;
            var cc = go.GetComponent<CharacterController>();
            if (cc != null) cc.enabled = false;
        }

        // 按平台分流的 MMD 角色生成:
        //   * 桌面端: 直接 Instantiate + 注入 MmdLocalSpacePhysics(transform 替身让物理本地空间模拟,
        //              移动时衣服不抖)。
        //   * Android: MMD4MecanimBulletPhysics 没提供 arm64-v8a .so,APK 走 ARM64 时 P/Invoke 会
        //              DllNotFoundException。用 inactive Instantiate + 反射改 physicsEngine=None
        //              让 MMD 模型的 Awake 跳过物理初始化。代价:Android 上衣服头发不飘(蒙皮还在,
        //              只是没 cloth simulation)。
        private static GameObject SpawnMmdAvatar(GameObject prefab)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            bool savedActive = prefab.activeSelf;
            prefab.SetActive(false);
            var go = Instantiate(prefab);
            prefab.SetActive(savedActive);
            DisableMmdBulletPhysics(go);
            go.SetActive(true);
            return go;
#else
            var go = Instantiate(prefab);
            if (go.GetComponent<MMD4MecanimModel>() != null && go.GetComponent<MmdLocalSpacePhysics>() == null)
                go.AddComponent<MmdLocalSpacePhysics>();
            return go;
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        // 反射缓存:MMD4MecanimModelImpl.physicsEngine 字段(嵌套 enum,None=0/BulletPhysics=1)。
        private static System.Reflection.FieldInfo s_physicsEngineField;
        private static void DisableMmdBulletPhysics(GameObject go)
        {
            var mmd = go.GetComponent<MMD4MecanimModel>();
            if (mmd == null) return;
            if (s_physicsEngineField == null)
            {
                s_physicsEngineField = typeof(MMD4MecanimModel).BaseType.GetField(
                    "physicsEngine",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
            }
            if (s_physicsEngineField != null)
                s_physicsEngineField.SetValue(mmd, System.Enum.ToObject(s_physicsEngineField.FieldType, 0));
        }
#endif
    }
}
