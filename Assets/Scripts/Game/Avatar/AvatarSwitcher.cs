// BigWorld 主界面的简化切角器。
//
// 当前客户端没有四人队伍 UI,所以这里把 hk4e 的队伍系统收敛成"永远只保留一个 avatar guid":
//   - 按钮点击时按 AvatarDataNotify/AvatarAddNotify 缓存的拥有角色顺序循环。
//   - 只选择 AvatarPrefabMap.csv 中本地有 prefab 的角色,避免切到客户端无法实例化的 avatar id。
//   - 收到 SceneTeamUpdateNotify 时顺手修复脏队伍:本地角色不支持就请求切到可支持角色,人数 > 1 就清队。
//   - 单人世界走 SetUpAvatarTeamReq,多人世界走 ChangeMpTeamAvatarReq。
using System;
using System.Collections;
using System.Collections.Generic;
using Google.Protobuf;
using UnityEngine;
using LostWoods.Net;
using Proto;

namespace LostWoods.Game
{
    public sealed class AvatarSwitcher : MonoBehaviour
    {
        private Hk4eClient _client;

        // 只记录当前玩家自己的队伍 guid。SceneTeamUpdateNotify 里也会带其他玩家,
        // 清理多余角色时不能误动别人。
        private readonly List<ulong> _localTeamGuidList = new List<ulong>(4);
        private ulong _currentAvatarGuid;

        // 队伍清理请求靠 SceneTeamUpdateNotify 触发。服务端如果短时间内重复广播同一份异常队伍,
        // 这里做一个轻量去重,避免每帧式地补发相同协议包。
        private ulong _lastCleanupRequestGuid;
        private bool _lastCleanupRequestWasMp;
        private ulong _lastUnsupportedAvatarGuidError;
        private uint _lastUnsupportedAvatarIdError;

        // WorldDataNotify 是多人状态的常规来源,SceneTeamUpdateNotify 自己也带 IsInMp。
        // 按钮点击时两边任一为真就走 MP 切队协议,兼容通知到达顺序上的细小差异。
        private bool _lastSceneTeamWasMp;
        private bool _autoGrantStarted;

        private void Awake()
        {
            var runner = Hk4eClientRunner.Instance;
            _client = runner != null ? runner.Client : null;
            if (_client != null) _client.OnMessage += OnHk4eMessage;
        }

        private void Start()
        {
            // 正常路径会在 OnHk4eMessage 收到 PostEnterSceneRsp 后触发。
            // 这里兜底处理 UI 组件订阅晚于 PostEnterSceneRsp 的极端时序。
            StartCoroutine(AvatarPrefabTable.LoadAsync());
            TryStartAutoGrantSupportedAvatars();
        }

        private void OnDestroy()
        {
            if (_client != null) _client.OnMessage -= OnHk4eMessage;
        }

        public void SwitchNextAvatar()
        {
            // AvatarDataNotify 登录期就会下发并缓存在 Hk4eClient 上;BigWorld UI 只消费这份快照。
            if (_client == null || _client.State != Hk4eClientState.EnteredScene)
            {
                Debug.LogWarning("[AvatarSwitcher] switch ignored: client is not in scene");
                return;
            }

            var owned = _client.OwnedAvatars;
            if (owned == null || owned.Count == 0)
            {
                Debug.LogWarning("[AvatarSwitcher] switch ignored: AvatarDataNotify not received yet");
                return;
            }
            if (!AvatarPrefabTable.IsLoaded)
            {
                Debug.LogWarning("[AvatarSwitcher] switch ignored: AvatarPrefabMap is not loaded yet");
                return;
            }

            int switchableCount = CountSwitchableOwnedAvatars(owned);
            if (switchableCount <= 1)
            {
                Debug.Log("[AvatarSwitcher] switch ignored: only one supported owned avatar");
                return;
            }

            ulong targetGuid = FindNextOwnedAvatarGuid(owned);
            if (targetGuid == 0 || targetGuid == _currentAvatarGuid)
            {
                Debug.LogWarning("[AvatarSwitcher] switch ignored: no next avatar guid");
                return;
            }

            SendSingleAvatarTeam(targetGuid, _lastSceneTeamWasMp || _client.IsMultiplayer, force: true, reason: "button");
        }

        private ulong FindNextOwnedAvatarGuid(IReadOnlyList<Hk4eClient.OwnedAvatarInfo> owned)
        {
            int currentIndex = -1;
            for (int i = 0; i < owned.Count; i++)
            {
                if (owned[i].Guid == _currentAvatarGuid)
                {
                    currentIndex = i;
                    break;
                }
            }

            // 如果当前 guid 不在 AvatarDataNotify 里(脏档/服务端数据异常),currentIndex=-1,
            // 下面会自然从第一个拥有角色开始。
            for (int step = 1; step <= owned.Count; step++)
            {
                int index = (currentIndex + step + owned.Count) % owned.Count;
                if (IsSwitchableOwnedAvatar(owned[index])) return owned[index].Guid;
            }
            return 0;
        }

        private static int CountSwitchableOwnedAvatars(IReadOnlyList<Hk4eClient.OwnedAvatarInfo> owned)
        {
            int count = 0;
            for (int i = 0; i < owned.Count; i++)
            {
                if (IsSwitchableOwnedAvatar(owned[i])) count++;
            }
            return count;
        }

        private static bool IsSwitchableOwnedAvatar(Hk4eClient.OwnedAvatarInfo avatar)
        {
            // 老号可能还带着已经从客户端资源表移除的 avatar id;切角循环只消费仍有 prefab 的角色。
            return avatar.Guid != 0 && AvatarPrefabTable.IsSupportedAvatarId(avatar.AvatarId);
        }

        private void OnHk4eMessage(ushort cmdId, IMessage message)
        {
            switch (message)
            {
                case SceneTeamUpdateNotify team:      HandleSceneTeamUpdate(team); break;
                case PostEnterSceneRsp postEnterRsp:  HandlePostEnterSceneRsp(postEnterRsp); break;
                case SetUpAvatarTeamRsp setupRsp:     HandleSetUpAvatarTeamRsp(setupRsp); break;
                case ChangeMpTeamAvatarRsp mpTeamRsp: HandleChangeMpTeamAvatarRsp(mpTeamRsp); break;
            }
        }

        private void HandlePostEnterSceneRsp(PostEnterSceneRsp rsp)
        {
            if (rsp.Retcode != 0) return;
            TryStartAutoGrantSupportedAvatars();
        }

        private void TryStartAutoGrantSupportedAvatars()
        {
            if (_autoGrantStarted || _client == null || !_client.ShouldAutoGrantSupportedAvatars)
                return;

            _autoGrantStarted = true;
            StartCoroutine(AutoGrantSupportedAvatars());
        }

        private IEnumerator AutoGrantSupportedAvatars()
        {
            // 只有新号出生流程会打开这个开关。老号不自动改存档,避免每次登录都刷一遍 GM 命令。
            yield return AvatarPrefabTable.LoadAsync();
            if (_client == null || _client.State != Hk4eClientState.EnteredScene || !_client.ShouldAutoGrantSupportedAvatars)
            {
                _autoGrantStarted = false;
                yield break;
            }

            int sent = 0;
            var avatarIds = AvatarPrefabTable.SupportedAvatarIds;
            for (int i = 0; i < avatarIds.Count; i++)
            {
                uint avatarId = avatarIds[i];
                if (avatarId == 0 || HasOwnedAvatarId(avatarId)) continue;

                try
                {
                    // GmTalkReq 普通文本在 lost-woods-go 里等同于玩家私聊"小可爱"命令。
                    // avatar add 会走 GMAddAvatar,成功后服务端再下发 AvatarAddNotify 更新本地缓存。
                    _client.Send(new GmTalkReq { Msg = $"avatar add {avatarId}" });
                    sent++;
                }
                catch (Exception e) { Debug.LogException(e); }
            }

            _client.MarkSupportedAvatarAutoGrantDone();
            Debug.Log($"[AvatarSwitcher] auto grant supported avatars, requested={sent}");
        }

        private bool HasOwnedAvatarId(uint avatarId)
        {
            var owned = _client != null ? _client.OwnedAvatars : null;
            if (owned == null) return false;
            for (int i = 0; i < owned.Count; i++)
            {
                if (owned[i].AvatarId == avatarId) return true;
            }
            return false;
        }

        private void HandleSceneTeamUpdate(SceneTeamUpdateNotify notify)
        {
            _lastSceneTeamWasMp = notify.IsInMp;
            _localTeamGuidList.Clear();
            ulong activeGuid = 0;
            uint activeAvatarId = 0;
            ulong firstLocalGuid = 0;
            uint firstLocalAvatarId = 0;
            foreach (var avatar in notify.SceneTeamAvatarList)
            {
                if (avatar.PlayerUid != _client.Uid || avatar.AvatarGuid == 0) continue;
                _localTeamGuidList.Add(avatar.AvatarGuid);
                uint avatarId = GetSceneTeamAvatarId(avatar);
                if (firstLocalGuid == 0)
                {
                    firstLocalGuid = avatar.AvatarGuid;
                    firstLocalAvatarId = avatarId;
                }
                if (avatar.IsPlayerCurAvatar)
                {
                    activeGuid = avatar.AvatarGuid;
                    activeAvatarId = avatarId;
                }
            }

            if (activeGuid != 0) _currentAvatarGuid = activeGuid;

            ulong currentTeamGuid = activeGuid != 0 ? activeGuid : firstLocalGuid;
            uint currentTeamAvatarId = activeGuid != 0 ? activeAvatarId : firstLocalAvatarId;
            if (TryRepairUnsupportedCurrentAvatar(currentTeamGuid, currentTeamAvatarId, notify.IsInMp || _client.IsMultiplayer))
                return;

            // 当前客户端没有四人队伍 UI,所以任何时候发现自己的本地队伍超过 1 人,
            // 都立刻向服务端写回"只保留当前角色"的单 guid 队伍。
            if (_localTeamGuidList.Count > 1)
            {
                ulong keepGuid = _currentAvatarGuid != 0 ? _currentAvatarGuid : _localTeamGuidList[0];
                SendSingleAvatarTeam(keepGuid, notify.IsInMp || _client.IsMultiplayer, force: false, reason: "cleanup");
            }
            else
            {
                _lastCleanupRequestGuid = 0;
                _lastCleanupRequestWasMp = false;
                _lastUnsupportedAvatarGuidError = 0;
                _lastUnsupportedAvatarIdError = 0;
            }
        }

        private uint GetSceneTeamAvatarId(SceneTeamAvatar avatar)
        {
            if (avatar.AvatarInfo != null && avatar.AvatarInfo.AvatarId != 0)
                return avatar.AvatarInfo.AvatarId;
            if (avatar.SceneAvatarInfo != null && avatar.SceneAvatarInfo.AvatarId != 0)
                return avatar.SceneAvatarInfo.AvatarId;

            var owned = _client != null ? _client.OwnedAvatars : null;
            if (owned == null) return 0;
            for (int i = 0; i < owned.Count; i++)
            {
                if (owned[i].Guid == avatar.AvatarGuid) return owned[i].AvatarId;
            }
            return 0;
        }

        private bool TryRepairUnsupportedCurrentAvatar(ulong currentGuid, uint currentAvatarId, bool isMp)
        {
            if (currentGuid == 0 || currentAvatarId == 0 || !AvatarPrefabTable.IsLoaded)
                return false;
            if (AvatarPrefabTable.IsSupportedAvatarId(currentAvatarId))
                return false;

            if (TryFindFirstSwitchableOwnedAvatar(currentGuid, out ulong fallbackGuid, out uint fallbackAvatarId))
            {
                _lastUnsupportedAvatarGuidError = 0;
                _lastUnsupportedAvatarIdError = 0;
                Debug.LogWarning($"[AvatarSwitcher] current team avatar is unsupported avatarId={currentAvatarId}, guid={currentGuid}; request fallback avatarId={fallbackAvatarId}, guid={fallbackGuid}");
                SendSingleAvatarTeam(fallbackGuid, isMp, force: false, reason: "unsupported");
            }
            else if (_lastUnsupportedAvatarGuidError != currentGuid || _lastUnsupportedAvatarIdError != currentAvatarId)
            {
                _lastUnsupportedAvatarGuidError = currentGuid;
                _lastUnsupportedAvatarIdError = currentAvatarId;
                Debug.LogError($"[AvatarSwitcher] current team avatar is unsupported avatarId={currentAvatarId}, guid={currentGuid}, and no supported owned avatar is available");
            }
            return true;
        }

        private bool TryFindFirstSwitchableOwnedAvatar(ulong excludedGuid, out ulong avatarGuid, out uint avatarId)
        {
            avatarGuid = 0;
            avatarId = 0;
            var owned = _client != null ? _client.OwnedAvatars : null;
            if (owned == null) return false;

            for (int i = 0; i < owned.Count; i++)
            {
                if (owned[i].Guid == excludedGuid) continue;
                if (!IsSwitchableOwnedAvatar(owned[i])) continue;
                avatarGuid = owned[i].Guid;
                avatarId = owned[i].AvatarId;
                return true;
            }
            return false;
        }

        private void SendSingleAvatarTeam(ulong avatarGuid, bool isMp, bool force, string reason)
        {
            if (avatarGuid == 0 || _client == null) return;
            if (!force && _lastCleanupRequestGuid == avatarGuid && _lastCleanupRequestWasMp == isMp)
                return;

            try
            {
                // lost-woods-go 单人/多人切队走两套 handler。两边字段名不同,
                // 但这里都只填一个 guid,保持客户端的"单角色队伍"约束。
                if (isMp)
                {
                    var req = new ChangeMpTeamAvatarReq { CurAvatarGuid = avatarGuid };
                    req.AvatarGuidList.Add(avatarGuid);
                    _client.Send(req);
                }
                else
                {
                    uint teamId = _client.CurrentAvatarTeamId != 0 ? _client.CurrentAvatarTeamId : 1u;
                    var req = new SetUpAvatarTeamReq { TeamId = teamId, CurAvatarGuid = avatarGuid };
                    req.AvatarTeamGuidList.Add(avatarGuid);
                    _client.Send(req);
                }

                if (!force)
                {
                    _lastCleanupRequestGuid = avatarGuid;
                    _lastCleanupRequestWasMp = isMp;
                }
                Debug.Log($"[AvatarSwitcher] request single-avatar team guid={avatarGuid}, mp={isMp}, reason={reason}");
            }
            catch (Exception e) { Debug.LogException(e); }
        }

        private static void HandleSetUpAvatarTeamRsp(SetUpAvatarTeamRsp rsp)
        {
            if (rsp.Retcode != 0)
                Debug.LogWarning($"[AvatarSwitcher] SetUpAvatarTeamRsp retcode={rsp.Retcode}");
        }

        private static void HandleChangeMpTeamAvatarRsp(ChangeMpTeamAvatarRsp rsp)
        {
            if (rsp.Retcode != 0)
                Debug.LogWarning($"[AvatarSwitcher] ChangeMpTeamAvatarRsp retcode={rsp.Retcode}");
        }
    }
}
