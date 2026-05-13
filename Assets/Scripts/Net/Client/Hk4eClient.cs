// lost-woods-go 的登录状态机。
// 持有单个 KcpClient,把解码后的消息路由到分发器,驱动整个握手流程:
//   [ec2b key]   -> GetPlayerTokenReq
//                  <- GetPlayerTokenRsp           (xorKey 切换为 KeyBlock(seed))
//   [session key] -> PlayerLoginReq
//       老账号:
//                    <- PlayerEnterSceneNotify    (触发 OnLoginSucceeded → 加载 BigWorld)
//                    <- PlayerLoginRsp            (只是 ack;只做 retcode 检查)
//       新账号(跟昵称对话框交叠):
//                    <- DoSetPlayerBornDataNotify (触发 OnBornDataRequired 对话框)
//                    <- PlayerLoginRsp            (对话框还开着时到达;仅作 ack)
//                       -> SetPlayerBornDataReq   (UI 输入后通过 SubmitBornData 发出)
//                    <- PlayerEnterSceneNotify    (触发 OnLoginSucceeded → 加载 BigWorld)
//                    <- SetPlayerBornDataRsp      (在进场之后到达;仅作 ack)
//
// 本类是纯托管代码 — 由独立的 Hk4eClientRunner MonoBehaviour 每个 Unity 帧调一次 DispatchEvents(),
// 保证回调在主线程执行。
using System;
using System.Collections.Generic;
using Google.Protobuf;
using UnityEngine;

namespace LostWoods.Net
{
    public enum Hk4eClientState
    {
        Disconnected,
        Connecting,
        HandshakeSent,      // 已发 GetPlayerTokenReq,等 Rsp
        TokenReceived,      // 收到 GetPlayerTokenRsp,xorKey 已切换
        LoginSent,          // 已发 PlayerLoginReq,等 DoSetPlayerBornDataNotify 或 PlayerEnterSceneNotify
        AwaitingBornData,   // 首次登录:UI 需要提交 SetPlayerBornDataReq
        BornDataSent,       // 已发 SetPlayerBornDataReq,等 PlayerEnterSceneNotify
        EnteredScene,       // 收到 PlayerEnterSceneNotify → 场景切换已发起
        Reconnecting,       // EnteredScene 之后掉线 — 在等下次重试
        Failed,
    }

    public sealed class Hk4eClient : IDisposable
    {
        public readonly struct OwnedAvatarInfo
        {
            public readonly uint AvatarId;
            public readonly ulong Guid;

            public OwnedAvatarInfo(uint avatarId, ulong guid)
            {
                AvatarId = avatarId;
                Guid = guid;
            }
        }

        private readonly byte[] _dispatchKey; // 4096 字节的 ec2b xor key
        private byte[] _xorKey;               // 当前生效的 xor key
        private KcpClient _kcp;
        private string _accountUid;
        private string _accountToken;
        private readonly string _clientVersion;
        private uint _sendSeq;                // 单调递增的 ClientSequenceId,写入 PacketHead

        // 重连状态。
        private string _serverIp;
        private ushort _serverPort;
        private bool _logoutInitiated;        // Shutdown() 之后置 true,抑制自动重连
        private bool _reconnectActive;        // 处于重连流程中(从首次掉线到 OnReconnected 之间)
        private int _reconnectAttempt;
        private DateTime _nextReconnectAt;

        // 进场握手 — token 通过 EnterSceneReady/SceneInitFinish/EnterSceneDone/PostEnterScene 一路回传。
        // 正常路径下 Ready/InitFinish/Done 由 Unity 场景加载的里程碑驱动(登录 UI + runner),
        // 但重连时没有真实的场景加载,所以我们内部链式自动发送。
        private uint _enterSceneToken;
        private bool _autoDriveSceneEntry;        // 重连路径下置 true — 收到 Rsp 后链式触发 Ready/InitFinish/Done
        private DateTime _postEnterSceneAt;       // PostEnterScene 的计划发送时间(MinValue = 未启用)
        private readonly List<OwnedAvatarInfo> _ownedAvatars = new List<OwnedAvatarInfo>();
        private bool _bornDataRequiredThisSession;
        private bool _supportedAvatarAutoGrantDone;
        private bool _hasGameTime;
        private uint _gameTime;

        public Hk4eClientState State { get; private set; } = Hk4eClientState.Disconnected;
        public uint Uid { get; private set; }
        public string AccountUid => _accountUid;
        public int Rtt => _kcp?.Rtt ?? 0;
        // 最近一次 PlayerEnterSceneNotify 的关键字段快照(服务端权威值)。
        // HostUid: 当前所在世界的房主 UID。单人世界 == Uid;MP 加入别人世界时 == 房主 PlayerId。
        // LastEnterType / LastSceneId: 最近一次进场的类型和场景 id,给 OnReEnterScene 监听方做更精细判断。
        public uint HostUid { get; private set; }
        public Proto.EnterType LastEnterType { get; private set; }
        public uint LastSceneId { get; private set; }
        // 服务端 EnterScenePeerNotify 下发的"世界内编号"(1-based)。1=房主, 2/3/4=客人按加入顺序。
        // 服务端在每次 EnterSceneReadyReq 之后、EnterSceneReadyRsp 之前发(player_scene.go:143/161),
        // 所以首登、MP 加入、传送、副本都会刷新。PeerId == 0 表示尚未收到(刚启动 / 重连握手中)。
        public uint PeerId { get; private set; }
        public uint HostPeerId { get; private set; }
        // 当前所在世界是否多人模式。来源 WorldDataNotify.WorldPropMap[2] (IS_IN_MP_MODE)。
        // 服务端在进场和 HostEnterMpWorld 时刷新。单人世界用 PeerId 无法区分(自己永远是 1P),
        // 必须靠这个字段判断"是否多人"。
        public bool IsMultiplayer { get; private set; }
        // AvatarDataNotify 通常早于 BigWorld 场景 UI 创建,所以由长生命周期的 Hk4eClient 缓存。
        // 顺序保持服务端 repeated AvatarList 的顺序,角色按钮按这份列表循环。
        public IReadOnlyList<OwnedAvatarInfo> OwnedAvatars => _ownedAvatars;
        public uint CurrentAvatarTeamId { get; private set; } = 1;
        // 新号自动补角色必须等 PostEnterSceneRsp 成功后再发 GM,避免压到进场尾包之前。
        public bool PostEnterSceneCompleted { get; private set; }
        public bool ShouldAutoGrantSupportedAvatars => _bornDataRequiredThisSession && PostEnterSceneCompleted && !_supportedAvatarAutoGrantDone;
        // PlayerGameTimeNotify 是服务端游戏时间的权威源。ChangeGameTimeRsp 只表示请求结果,不拿来改本地时间。
        public bool HasGameTime => _hasGameTime;
        public uint GameTime => _gameTime;

        public event Action<Hk4eClientState, Hk4eClientState> OnStateChanged;
        public event Action OnBornDataRequired;         // 首次登录账号 — UI 需要弹昵称对话框
        public event Action<Proto.PlayerEnterSceneNotify> OnLoginSucceeded;  // 收到 PlayerEnterSceneNotify 时触发 — 真正的"已进场"信号
        public event Action<string> OnLoginFailed;      // 人类可读的失败原因(只在首次登录;重连失败静默重试)
        public event Action<int> OnReconnecting;        // 每次重连尝试前触发,参数 = 尝试次数(从 1 开始)
        public event Action OnReconnected;              // 重连流程重新回到 EnteredScene 时触发
        /// <summary>已经在场景里又收到一份 PlayerEnterSceneNotify 时触发(MP 加入、传送、副本)。
        /// 监听方需要清掉过期的场景状态 — BigWorld Unity 场景没有重新加载,
        /// 但服务端刚刚下发了一份新的 world / sceneId。</summary>
        public event Action<Proto.PlayerEnterSceneNotify> OnReEnterScene;
        public event Action<ushort, IMessage> OnMessage;// 每条解码后的入站消息(供调试 / 功能扩展)

        public Hk4eClient(byte[] dispatchKey, string clientVersion = "LostWoodsDev3.2.0")
        {
            if (dispatchKey == null || dispatchKey.Length == 0)
                throw new ArgumentException("dispatchKey must be non-empty", nameof(dispatchKey));
            _dispatchKey   = dispatchKey;
            _xorKey        = dispatchKey;
            _clientVersion = clientVersion;
        }

        public void Connect(string ip, ushort port, string accountUid, string accountToken = "")
        {
            if (State != Hk4eClientState.Disconnected && State != Hk4eClientState.Failed)
                throw new InvalidOperationException($"Hk4eClient.Connect called in state {State}");

            _accountUid   = accountUid ?? "";
            _accountToken = accountToken ?? "";
            _serverIp     = ip;
            _serverPort   = port;
            _logoutInitiated  = false;
            _reconnectActive  = false;
            _reconnectAttempt = 0;
            _xorKey  = _dispatchKey;
            _sendSeq = 0;
            _autoDriveSceneEntry = false;
            _postEnterSceneAt    = DateTime.MinValue;
            PostEnterSceneCompleted = false;
            _bornDataRequiredThisSession = false;
            _supportedAvatarAutoGrantDone = false;
            _hasGameTime = false;
            _gameTime = 0;
            _ownedAvatars.Clear();
            CurrentAvatarTeamId = 1;

            _kcp = new KcpClient();
            _kcp.OnConnected     += OnKcpConnected;
            _kcp.OnConnectFailed += OnKcpConnectFailed;
            _kcp.OnDisconnected  += OnKcpDisconnected;
            _kcp.OnReceived      += OnKcpReceived;

            TransitionTo(Hk4eClientState.Connecting);
            // 服务端握手 magic 校验 — data 字段由 lost-woods-go 的 gate 服务验证。
            if (!_kcp.Connect(ip, port, token: 0, data: 1234567890u))
            {
                Fail($"KcpClient.Connect({ip}:{port}) rejected by DLL");
            }
        }

        /// <summary>优雅关闭 — 阻止自动重连触发。用户登出 Dispose 之前先调它。</summary>
        public void Shutdown()
        {
            _logoutInitiated = true;
            _reconnectActive = false;
            Disconnect();
        }

        /// <summary>提前标记登出 — Shutdown 之前的过渡态用。
        /// 跟 Shutdown 的区别:不断 KCP,所以登出包(PlayerForceExitReq)还能正常发出去;
        /// 同时 _logoutInitiated=true 让服务端响应 force exit 时主动断 KCP 触发的
        /// OnKcpDisconnected 走"主动登出"分支(直接 Disconnected),不走"意外掉线"分支
        /// (ScheduleReconnect)。</summary>
        public void MarkLogoutInitiated()
        {
            _logoutInitiated = true;
            _reconnectActive = false;
        }

        /// <summary>OnBornDataRequired 触发后,UI 用这个方法提交昵称。</summary>
        public void SubmitBornData(string nickName, uint avatarId = 10000007)
        {
            if (State != Hk4eClientState.AwaitingBornData)
            {
                Debug.LogWarning($"[Hk4eClient] SubmitBornData ignored (state={State})");
                return;
            }
            var req = new Proto.SetPlayerBornDataReq { AvatarId = avatarId, NickName = nickName ?? "" };
            Send(req);
            TransitionTo(Hk4eClientState.BornDataSent);
        }

        /// <summary>Unity 主线程每帧调一次。</summary>
        public void DispatchEvents()
        {
            _kcp?.DispatchEvents();
            if (State == Hk4eClientState.Reconnecting
                && _kcp == null
                && !_logoutInitiated
                && DateTime.UtcNow >= _nextReconnectAt)
            {
                AttemptReconnect();
            }
            if (_postEnterSceneAt != DateTime.MinValue && DateTime.UtcNow >= _postEnterSceneAt)
            {
                _postEnterSceneAt = DateTime.MinValue;
                Send(new Proto.PostEnterSceneReq { EnterSceneToken = _enterSceneToken });
            }
        }

        public void Disconnect()
        {
            if (_kcp != null)
            {
                try { _kcp.Disconnect(); } catch { /* 尽力清理,失败也无所谓 */ }
            }
            TransitionTo(Hk4eClientState.Disconnected);
        }

        public void Dispose()
        {
            _logoutInitiated = true;
            _reconnectActive = false;
            DisposeKcp();
        }

        private void DisposeKcp()
        {
            if (_kcp == null) return;
            _kcp.OnConnected     -= OnKcpConnected;
            _kcp.OnConnectFailed -= OnKcpConnectFailed;
            _kcp.OnDisconnected  -= OnKcpDisconnected;
            _kcp.OnReceived      -= OnKcpReceived;
            try { _kcp.Dispose(); } catch { /* 尽力清理,失败也无所谓 */ }
            _kcp = null;
        }

        // ---- KCP 回调(由 KcpClient.DispatchEvents 在主线程触发)-------------

        private void OnKcpConnected()
        {
            Debug.Log($"[Hk4eClient] KCP connected, sending GetPlayerTokenReq (uid={_accountUid})");
            var req = new Proto.GetPlayerTokenReq
            {
                AccountUid    = _accountUid,
                AccountToken  = _accountToken,
                ClientRandKey = "",  // key_id == 0 时不使用
                KeyId         = 0,   // 简单路径 — 服务端回 SecretKeySeed
            };
            Send(req);
            TransitionTo(Hk4eClientState.HandshakeSent);
        }

        private void OnKcpConnectFailed()
        {
            if (_reconnectActive) { ScheduleReconnect("kcp connect failed"); return; }
            Fail("KCP connect failed");
        }

        private void OnKcpDisconnected()
        {
            if (_logoutInitiated) { TransitionTo(Hk4eClientState.Disconnected); return; }
            if (_reconnectActive) { ScheduleReconnect("kcp disconnect during reconnect"); return; }
            if (State == Hk4eClientState.EnteredScene)
            {
                // 进场后意外掉线 — 启动重连流程。
                _reconnectActive  = true;
                _reconnectAttempt = 0;
                ScheduleReconnect("connection lost");
                return;
            }
            if (State == Hk4eClientState.Failed) { TransitionTo(Hk4eClientState.Disconnected); return; }
            Fail("disconnected mid-handshake");
        }

        private readonly List<Hk4eMsg> _decodeScratch = new List<Hk4eMsg>(4);
        private void OnKcpReceived(byte[] data)
        {
            _decodeScratch.Clear();
            int n = Hk4eCodec.Decode(data, _xorKey, _decodeScratch, out var err);
            if (err != null)
                Debug.LogWarning($"[Hk4eClient] decode error ({n} parsed before): {err}");
            for (int i = 0; i < _decodeScratch.Count; i++)
            {
                HandleMessage(_decodeScratch[i]);
            }
        }

        // ---- 消息处理 -----------------------------------------------------------

        private void HandleMessage(Hk4eMsg msg)
        {
            if (!msg.TryParse(out var parsed))
            {
                Debug.Log($"[Hk4eClient] << cmdId={msg.CmdId} (unregistered, {msg.Payload?.Length ?? 0}B)");
                return;
            }

            // 先 switch 更新自己的状态字段(PeerId / IsMultiplayer / HostUid 等),再触发 OnMessage —
            // 这样监听方读 Hk4eClient 的属性能拿到这条消息已经 apply 后的最新值,不会读到 stale 值。
            switch (parsed)
            {
                case Proto.GetPlayerTokenRsp rsp:        HandleGetPlayerTokenRsp(rsp); break;
                case Proto.DoSetPlayerBornDataNotify _:  HandleBornDataRequired();     break;
                case Proto.PlayerLoginRsp lrsp:          HandlePlayerLoginRsp(lrsp);   break;
                case Proto.PlayerEnterSceneNotify en:    HandleEnterScene(en);         break;
                case Proto.SetPlayerBornDataRsp brsp:    HandleBornDataRsp(brsp);      break;
                case Proto.EnterSceneReadyRsp  r:        HandleEnterSceneReadyRsp(r);  break;
                case Proto.SceneInitFinishRsp  r:        HandleSceneInitFinishRsp(r);  break;
                case Proto.EnterSceneDoneRsp   r:        HandleEnterSceneDoneRsp(r);   break;
                case Proto.PostEnterSceneRsp   r:        HandlePostEnterSceneRsp(r);   break;
                case Proto.EnterScenePeerNotify peer:    HandleEnterScenePeer(peer);   break;
                case Proto.WorldDataNotify worldData:    HandleWorldData(worldData);   break;
                case Proto.AvatarDataNotify avatarData:  HandleAvatarData(avatarData); break;
                case Proto.AvatarAddNotify avatarAdd:    HandleAvatarAdd(avatarAdd);   break;
                case Proto.PlayerGameTimeNotify gameTime: HandlePlayerGameTime(gameTime); break;
                default:
                    // 登录期间还会收到一堆其它 notify(属性、avatar、世界状态……),
                    // 我们暂时不处理,留给后续移植阶段。
                    break;
            }

            // 所有入站消息触发 OnMessage,让上层观察。此时 Hk4eClient 自身状态已经更新到最新。
            try { OnMessage?.Invoke(msg.CmdId, parsed); }
            catch (Exception e) { Debug.LogException(e); }
        }

        private void HandleGetPlayerTokenRsp(Proto.GetPlayerTokenRsp rsp)
        {
            if (rsp.Retcode != 0)
            {
                Fail($"GetPlayerTokenRsp retcode={rsp.Retcode} msg={rsp.Msg}");
                return;
            }
            Uid = rsp.Uid;
            // 切换到会话 xor key: 因为我们用了 KeyId=0,所以走 KeyBlock(seed, useMagicSeed=false)。
            _xorKey = KeyBlock.Derive(rsp.SecretKeySeed, useMagicSeed: false);
            TransitionTo(Hk4eClientState.TokenReceived);
            Debug.Log($"[Hk4eClient] token received (uid={Uid}, seed=0x{rsp.SecretKeySeed:X16}); sending PlayerLoginReq");

            var req = new Proto.PlayerLoginReq
            {
                ChecksumClientVersion = _clientVersion,
                AccountUid            = _accountUid,
                Token                 = _accountToken,
            };
            Send(req);
            TransitionTo(Hk4eClientState.LoginSent);
        }

        private void HandleBornDataRequired()
        {
            _bornDataRequiredThisSession = true;
            Debug.Log("[Hk4eClient] DoSetPlayerBornDataNotify received — UI should prompt for nickname");
            TransitionTo(Hk4eClientState.AwaitingBornData);
            try { OnBornDataRequired?.Invoke(); }
            catch (Exception e) { Debug.LogException(e); }
        }

        private void HandleBornDataRsp(Proto.SetPlayerBornDataRsp rsp)
        {
            if (rsp.Retcode != 0)
            {
                Fail($"SetPlayerBornDataRsp retcode={rsp.Retcode}");
                return;
            }
            // 只是 ack — 这条到达时 PlayerEnterSceneNotify 已经把我们切到 EnteredScene 了。
            Debug.Log("[Hk4eClient] SetPlayerBornDataRsp ok");
        }

        private void HandlePlayerLoginRsp(Proto.PlayerLoginRsp rsp)
        {
            if (rsp.Retcode != 0)
            {
                Fail($"PlayerLoginRsp retcode={rsp.Retcode}");
                return;
            }
            // 只是 ack — PlayerEnterSceneNotify 才是真正完成登录的标志。
            Debug.Log($"[Hk4eClient] PlayerLoginRsp ok (uid={Uid}, isNewPlayer={rsp.IsNewPlayer})");
        }

        private void HandleEnterScene(Proto.PlayerEnterSceneNotify notify)
        {
            // 先记录切换前的状态,这样能区分"首次登录"(首次进场)和
            // "重新进入"(已在场景中,例如 MP 加入或传送)。
            var prev = State;
            _enterSceneToken = notify.EnterSceneToken;
            PostEnterSceneCompleted = false;
            HostUid       = notify.TargetUid;   // MP 加入时这是房主 PlayerId,单人世界 == 自己 Uid
            LastEnterType = notify.Type;
            LastSceneId   = notify.SceneId;
            TransitionTo(Hk4eClientState.EnteredScene);

            // 服务端字段汇总(调试用): 房主 / 进场类型 / 出生位置 / 世界等级 / 是否首登
            string fields = $"type={notify.Type}, hostUid={notify.TargetUid}, sceneId={notify.SceneId}, "
                          + $"pos=({notify.Pos?.X:F1},{notify.Pos?.Y:F1},{notify.Pos?.Z:F1}), "
                          + $"worldLevel={notify.WorldLevel}, isFirstLogin={notify.IsFirstLoginEnterScene}, "
                          + $"token={_enterSceneToken}";

            if (_reconnectActive)
            {
                var attempt = _reconnectAttempt;
                _reconnectActive  = false;
                _reconnectAttempt = 0;
                Debug.Log($"[Hk4eClient] reconnected after {attempt} attempt(s) — {fields}");
                try { OnReconnected?.Invoke(); }
                catch (Exception e) { Debug.LogException(e); }
                // 重连时 Unity 场景不会重新加载 — 我们自己驱动 4 个包的握手。
                _autoDriveSceneEntry = true;
                SendEnterSceneReady();
                return;
            }

            if (prev == Hk4eClientState.EnteredScene)
            {
                // 重新进场: 我们已在场景中,服务端又推了一份 PlayerEnterSceneNotify
                // (JoinPlayerScene、传送、副本)。BigWorld Unity 场景不会重新加载,所以
                // Hk4eClientRunner 的 sceneLoaded 钩子不会触发。这里跟重连一样自己链式
                // 驱动 4 个包的握手,同时让监听方(EntityManager 等)在新一波
                // SceneEntityAppearNotify 到来前清掉过期的世界状态。
                // 服务端字段 IsFirstLoginEnterScene=false 验证这条不是登录引发的(防御性 sanity check)。
                if (notify.IsFirstLoginEnterScene)
                    Debug.LogWarning($"[Hk4eClient] re-enter while IsFirstLoginEnterScene=true — unexpected, prev={prev}");
                Debug.Log($"[Hk4eClient] PlayerEnterSceneNotify (re-enter) — {fields}");
                try { OnReEnterScene?.Invoke(notify); }
                catch (Exception e) { Debug.LogException(e); }
                _autoDriveSceneEntry = true;
                SendEnterSceneReady();
                return;
            }

            // 首次登录路径 — 外部驱动(登录 UI + Hk4eClientRunner)负责:
            // LoadScene(BigWorld) 之前发 Ready,sceneLoaded 时发 InitFinish,首帧之后发 Done。
            // 这里 IsFirstLoginEnterScene 理论上一定是 true(服务端只在 OnLogin 路径发首登 notify)。
            if (!notify.IsFirstLoginEnterScene)
                Debug.LogWarning($"[Hk4eClient] login enter while IsFirstLoginEnterScene=false — unexpected");
            Debug.Log($"[Hk4eClient] PlayerEnterSceneNotify (login) — {fields}");
            _autoDriveSceneEntry = false;
            try { OnLoginSucceeded?.Invoke(notify); }
            catch (Exception e) { Debug.LogException(e); }
        }

        /// <summary>发送 EnterSceneReadyReq。在 Unity 开始加载 BigWorld 场景之前调用。</summary>
        public void SendEnterSceneReady()
        {
            Send(new Proto.EnterSceneReadyReq { EnterSceneToken = _enterSceneToken });
        }

        /// <summary>发送 SceneInitFinishReq。BigWorld 加载完成后,在 SceneManager.sceneLoaded 里调用。</summary>
        public void SendSceneInitFinish()
        {
            Send(new Proto.SceneInitFinishReq { EnterSceneToken = _enterSceneToken });
        }

        /// <summary>发送 EnterSceneDoneReq。在 sceneLoaded 之后的一帧调用,保证首帧已渲染。</summary>
        public void SendEnterSceneDone()
        {
            Send(new Proto.EnterSceneDoneReq { EnterSceneToken = _enterSceneToken });
        }

        private void HandleEnterSceneReadyRsp(Proto.EnterSceneReadyRsp rsp)
        {
            if (rsp.Retcode != 0)
            {
                Debug.LogWarning($"[Hk4eClient] EnterSceneReadyRsp retcode={rsp.Retcode}");
                return;
            }
            if (_autoDriveSceneEntry) SendSceneInitFinish();
        }

        private void HandleSceneInitFinishRsp(Proto.SceneInitFinishRsp rsp)
        {
            if (rsp.Retcode != 0)
            {
                Debug.LogWarning($"[Hk4eClient] SceneInitFinishRsp retcode={rsp.Retcode}");
                return;
            }
            if (_autoDriveSceneEntry) SendEnterSceneDone();
        }

        private void HandleEnterSceneDoneRsp(Proto.EnterSceneDoneRsp rsp)
        {
            if (rsp.Retcode != 0)
            {
                Debug.LogWarning($"[Hk4eClient] EnterSceneDoneRsp retcode={rsp.Retcode}");
                return;
            }
            // PostEnterScene 固定在 Done 成功后 1s 触发 — 模拟真实客户端加载完成后的尾包。
            _postEnterSceneAt = DateTime.UtcNow.AddSeconds(1);
        }

        private void HandlePostEnterSceneRsp(Proto.PostEnterSceneRsp rsp)
        {
            if (rsp.Retcode != 0)
            {
                Debug.LogWarning($"[Hk4eClient] PostEnterSceneRsp retcode={rsp.Retcode}");
                return;
            }
            _autoDriveSceneEntry = false;
            PostEnterSceneCompleted = true;
            Debug.Log("[Hk4eClient] scene-entry handshake complete (token=" + _enterSceneToken + ")");
        }

        // EnterScenePeerNotify 服务端在 EnterSceneReadyReq 之后、EnterSceneReadyRsp 之前下发,
        // 携带"我在当前世界的编号"(1=房主, 2/3/4=客人按加入顺序)。监听方读 PeerId 属性即可。
        private void HandleEnterScenePeer(Proto.EnterScenePeerNotify peer)
        {
            PeerId     = peer.PeerId;
            HostPeerId = peer.HostPeerId;
            Debug.Log($"[Hk4eClient] EnterScenePeerNotify — peerId={PeerId}, hostPeerId={HostPeerId}, destSceneId={peer.DestSceneId}");
        }

        // WorldDataNotify.WorldPropMap[2] = IS_IN_MP_MODE,值 0=单人 / 1=多人。
        // 服务端在玩家进场 (player_scene.go:244) 和 HostEnterMpWorld (player_multiplayer.go:498) 时发。
        // PropValue 用 oneof,Ival 才是 lost-woods-go 写入的整数值(同 SetPlayerPropReq 双填约定)。
        private void HandleWorldData(Proto.WorldDataNotify ntf)
        {
            if (ntf.WorldPropMap != null && ntf.WorldPropMap.TryGetValue(2, out var prop) && prop != null)
            {
                IsMultiplayer = prop.Ival != 0;
                Debug.Log($"[Hk4eClient] WorldDataNotify — isMultiplayer={IsMultiplayer}");
            }
        }

        private void HandleAvatarData(Proto.AvatarDataNotify notify)
        {
            if (notify.CurAvatarTeamId != 0) CurrentAvatarTeamId = notify.CurAvatarTeamId;
            _ownedAvatars.Clear();
            foreach (var avatar in notify.AvatarList)
            {
                AddOwnedAvatar(avatar);
            }
            Debug.Log($"[Hk4eClient] AvatarDataNotify — ownedAvatars={_ownedAvatars.Count}, curTeamId={CurrentAvatarTeamId}");
        }

        private void HandleAvatarAdd(Proto.AvatarAddNotify notify)
        {
            if (AddOwnedAvatar(notify.Avatar))
            {
                Debug.Log($"[Hk4eClient] AvatarAddNotify — avatarId={notify.Avatar.AvatarId}, ownedAvatars={_ownedAvatars.Count}");
            }
        }

        private bool AddOwnedAvatar(Proto.AvatarInfo avatar)
        {
            if (avatar == null || avatar.AvatarId == 0 || avatar.Guid == 0) return false;
            for (int i = 0; i < _ownedAvatars.Count; i++)
            {
                if (_ownedAvatars[i].Guid == avatar.Guid || _ownedAvatars[i].AvatarId == avatar.AvatarId)
                    return false;
            }
            _ownedAvatars.Add(new OwnedAvatarInfo(avatar.AvatarId, avatar.Guid));
            return true;
        }

        private void HandlePlayerGameTime(Proto.PlayerGameTimeNotify notify)
        {
            _hasGameTime = true;
            _gameTime = notify.GameTime;
            // 客户端把服务端递增的 gameTime 映射为“游戏分钟刻度”,所以当天时间按 1440 取模。
            uint minuteOfDay = _gameTime % 1440u;
            uint hour = minuteOfDay / 60u;
            uint minute = minuteOfDay % 60u;
            Debug.Log($"[Hk4eClient] PlayerGameTimeNotify — gameTime={_gameTime}, dayTime={hour:00}:{minute:00}, uid={notify.Uid}");
        }

        public void MarkSupportedAvatarAutoGrantDone()
        {
            _supportedAvatarAutoGrantDone = true;
        }

        // ---- 辅助方法 --------------------------------------------------------------------

        public void Send(IMessage message)
        {
            if (_kcp == null || !_kcp.IsConnected)
            {
                Debug.LogWarning($"[Hk4eClient] Send dropped (not connected): {message.GetType().Name}");
                return;
            }
            if (!CmdIdRegistry.TryGetCmdId(message.GetType(), out var cid))
                throw new ArgumentException($"no cmdId registered for {message.GetType().Name}");
            var head = new Proto.PacketHead { ClientSequenceId = ++_sendSeq };
            var wire = Hk4eCodec.Encode(cid, head.ToByteArray(), message.ToByteArray(), _xorKey);
            _kcp.Send(wire);
            // UnionCmdNotify 高频发送(每 tick 一批客户端命令);抑制它的逐次日志,
            // 让控制台里其他包看起来更清楚。
            if (!(message is Proto.UnionCmdNotify))
                Debug.Log($"[Hk4eClient] >> {message.GetType().Name} (cmdId={cid}, seq={_sendSeq}, {wire.Length}B)");
        }

        private void Fail(string reason)
        {
            // 劫持: 如果当前在重连流程里,任何握手失败都转成下一次重试。
            if (_reconnectActive)
            {
                ScheduleReconnect(reason);
                return;
            }
            Debug.LogError($"[Hk4eClient] login failed: {reason}");
            TransitionTo(Hk4eClientState.Failed);
            try { OnLoginFailed?.Invoke(reason); }
            catch (Exception e) { Debug.LogException(e); }
        }

        // ---- 重连 ------------------------------------------------------------------

        private void ScheduleReconnect(string reason)
        {
            Debug.LogWarning($"[Hk4eClient] scheduling reconnect (attempt so far: {_reconnectAttempt}) — {reason}");
            DisposeKcp();
            int delaySec = 1 << Math.Min(_reconnectAttempt, 3);  // 1, 2, 4, 8, 8, ……
            if (delaySec > 8) delaySec = 8;
            _nextReconnectAt = DateTime.UtcNow.AddSeconds(delaySec);
            TransitionTo(Hk4eClientState.Reconnecting);
        }

        private void AttemptReconnect()
        {
            _reconnectAttempt++;
            Debug.Log($"[Hk4eClient] reconnect attempt #{_reconnectAttempt} → {_serverIp}:{_serverPort}");
            try { OnReconnecting?.Invoke(_reconnectAttempt); }
            catch (Exception e) { Debug.LogException(e); }

            _xorKey  = _dispatchKey;  // 新一轮握手用回 ec2b key
            _sendSeq = 0;

            _kcp = new KcpClient();
            _kcp.OnConnected     += OnKcpConnected;
            _kcp.OnConnectFailed += OnKcpConnectFailed;
            _kcp.OnDisconnected  += OnKcpDisconnected;
            _kcp.OnReceived      += OnKcpReceived;

            TransitionTo(Hk4eClientState.Connecting);
            if (!_kcp.Connect(_serverIp, _serverPort, token: 0, data: 1234567890u))
            {
                ScheduleReconnect("KcpClient.Connect rejected");
            }
        }

        private void TransitionTo(Hk4eClientState next)
        {
            if (State == next) return;
            var prev = State;
            State = next;
            try { OnStateChanged?.Invoke(prev, next); }
            catch (Exception e) { Debug.LogException(e); }
        }
    }
}
