// Login state machine for hk4e-go.
// Owns a single KcpClient, routes decoded messages through the dispatcher, and
// drives the handshake:
//   [ec2b key]  -> GetPlayerTokenReq
//                  <- GetPlayerTokenRsp   (xorKey switches to KeyBlock(seed))
//   [session key] -> PlayerLoginReq
//       Returning account:
//                    <- PlayerEnterSceneNotify       (triggers OnLoginSucceeded → load BigWorld)
//                    <- PlayerLoginRsp               (just an ack; retcode check only)
//       First-time account (interleaves with dialog):
//                    <- DoSetPlayerBornDataNotify    (triggers OnBornDataRequired dialog)
//                    <- PlayerLoginRsp               (arrives while dialog is open; ack only)
//                       -> SetPlayerBornDataReq      (via SubmitBornData after UI input)
//                    <- PlayerEnterSceneNotify       (triggers OnLoginSucceeded → load BigWorld)
//                    <- SetPlayerBornDataRsp         (arrives post-scene; ack only)
//
// This class is pure managed — a separate Hk4eClientRunner MonoBehaviour calls DispatchEvents()
// each Unity frame so callbacks fire on the main thread.
using System;
using System.Collections.Generic;
using Google.Protobuf;
using LostWoods.Net.Hk4e.Crypto;
using LostWoods.Net.Hk4e.Transport;
using UnityEngine;

namespace LostWoods.Net.Hk4e.Client
{
    public enum Hk4eClientState
    {
        Disconnected,
        Connecting,
        HandshakeSent,      // sent GetPlayerTokenReq; awaiting Rsp
        TokenReceived,      // got GetPlayerTokenRsp; xorKey switched
        LoginSent,          // sent PlayerLoginReq; awaiting DoSetPlayerBornDataNotify or PlayerEnterSceneNotify
        AwaitingBornData,   // first-login: UI must submit SetPlayerBornDataReq
        BornDataSent,       // sent SetPlayerBornDataReq; awaiting PlayerEnterSceneNotify
        EnteredScene,       // PlayerEnterSceneNotify received → scene change issued
        Reconnecting,       // post-EnteredScene disconnect — waiting for next retry attempt
        Failed,
    }

    public sealed class Hk4eClient : IDisposable
    {
        private readonly byte[] _dispatchKey; // 4096-byte ec2b xor key
        private byte[] _xorKey;               // currently active xor key
        private KcpClient _kcp;
        private string _accountUid;
        private string _accountToken;
        private readonly string _clientVersion;
        private uint _sendSeq;                // monotonic ClientSequenceId for PacketHead

        // Reconnect bookkeeping.
        private string _serverIp;
        private ushort _serverPort;
        private bool _logoutInitiated;        // true after Shutdown() — suppresses auto-reconnect
        private bool _reconnectActive;        // true while in the reconnect flow (from first drop until OnReconnected)
        private int _reconnectAttempt;
        private DateTime _nextReconnectAt;

        // Scene-entry handshake — token echoed through EnterSceneReady/SceneInitFinish/EnterSceneDone/PostEnterScene.
        // Ready/InitFinish/Done are normally driven by Unity scene-loading milestones (login UI + runner),
        // but during a reconnect there's no real scene load, so we chain-fire them internally instead.
        private uint _enterSceneToken;
        private bool _autoDriveSceneEntry;        // true during reconnect path — chain-fire Ready/InitFinish/Done from Rsps
        private DateTime _postEnterSceneAt;       // scheduled send time for PostEnterScene (MinValue = inactive)

        public Hk4eClientState State { get; private set; } = Hk4eClientState.Disconnected;
        public uint Uid { get; private set; }
        public string AccountUid => _accountUid;
        public int Rtt => _kcp?.Rtt ?? 0;

        public event Action<Hk4eClientState, Hk4eClientState> OnStateChanged;
        public event Action OnBornDataRequired;         // first-time account — UI should show nickname dialog
        public event Action<Proto.PlayerEnterSceneNotify> OnLoginSucceeded;  // fires on PlayerEnterSceneNotify — the real "in scene" gate
        public event Action<string> OnLoginFailed;      // human-readable reason (initial login only; reconnect retries silently)
        public event Action<int> OnReconnecting;        // fires before each reconnect attempt, arg = attempt # (1-based)
        public event Action OnReconnected;              // fires when reconnect flow lands back in EnteredScene
        /// <summary>Fires when a PlayerEnterSceneNotify arrives while we are already in-scene
        /// (MP join, teleport, dungeon). Listeners must wipe stale scene state — the BigWorld Unity
        /// scene stays loaded but the server has just handed us a fresh world / sceneId.</summary>
        public event Action<Proto.PlayerEnterSceneNotify> OnReEnterScene;
        public event Action<ushort, IMessage> OnMessage;// every decoded inbound message (for debug / feature expansion)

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

            _kcp = new KcpClient();
            _kcp.OnConnected     += OnKcpConnected;
            _kcp.OnConnectFailed += OnKcpConnectFailed;
            _kcp.OnDisconnected  += OnKcpDisconnected;
            _kcp.OnReceived      += OnKcpReceived;

            TransitionTo(Hk4eClientState.Connecting);
            // Server-side handshake magic check — the data field is validated by hk4e-go's gate service.
            if (!_kcp.Connect(ip, port, token: 0, data: 1234567890u))
            {
                Fail($"KcpClient.Connect({ip}:{port}) rejected by DLL");
            }
        }

        /// <summary>Graceful shutdown — prevents auto-reconnect from firing. Call before Dispose on user logout.</summary>
        public void Shutdown()
        {
            _logoutInitiated = true;
            _reconnectActive = false;
            Disconnect();
        }

        /// <summary>Submit nickname after OnBornDataRequired fires.</summary>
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

        /// <summary>Call once per frame from Unity main thread.</summary>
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
                try { _kcp.Disconnect(); } catch { /* best-effort */ }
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
            try { _kcp.Dispose(); } catch { /* best-effort */ }
            _kcp = null;
        }

        // ---- KCP callbacks (fire on main thread via KcpClient.DispatchEvents) -------------

        private void OnKcpConnected()
        {
            Debug.Log($"[Hk4eClient] KCP connected, sending GetPlayerTokenReq (uid={_accountUid})");
            var req = new Proto.GetPlayerTokenReq
            {
                AccountUid    = _accountUid,
                AccountToken  = _accountToken,
                ClientRandKey = "",  // unused when key_id == 0
                KeyId         = 0,   // simple path — server replies with SecretKeySeed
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
                // Unexpected drop after we were in-scene — begin the reconnect flow.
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

        // ---- Message handling -----------------------------------------------------------

        private void HandleMessage(Hk4eMsg msg)
        {
            if (!msg.TryParse(out var parsed))
            {
                Debug.Log($"[Hk4eClient] << cmdId={msg.CmdId} (unregistered, {msg.Payload?.Length ?? 0}B)");
                return;
            }

            // All incoming messages fire OnMessage first so higher layers can observe.
            try { OnMessage?.Invoke(msg.CmdId, parsed); }
            catch (Exception e) { Debug.LogException(e); }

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
                default:
                    // Lots of other notifies arrive during login (props, avatars, world state, …).
                    // We intentionally ignore them until later phases of the port.
                    break;
            }
        }

        private void HandleGetPlayerTokenRsp(Proto.GetPlayerTokenRsp rsp)
        {
            if (rsp.Retcode != 0)
            {
                Fail($"GetPlayerTokenRsp retcode={rsp.Retcode} msg={rsp.Msg}");
                return;
            }
            Uid = rsp.Uid;
            // Switch to session xor key: KeyBlock(seed, useMagicSeed=false) because we used KeyId=0.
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
            // Ack only — arrives after PlayerEnterSceneNotify already changed us to EnteredScene.
            Debug.Log("[Hk4eClient] SetPlayerBornDataRsp ok");
        }

        private void HandlePlayerLoginRsp(Proto.PlayerLoginRsp rsp)
        {
            if (rsp.Retcode != 0)
            {
                Fail($"PlayerLoginRsp retcode={rsp.Retcode}");
                return;
            }
            // Ack only — PlayerEnterSceneNotify is the gate that actually finishes login.
            Debug.Log($"[Hk4eClient] PlayerLoginRsp ok (uid={Uid}, isNewPlayer={rsp.IsNewPlayer})");
        }

        private void HandleEnterScene(Proto.PlayerEnterSceneNotify notify)
        {
            // Capture the pre-transition state so we can tell "initial login" (first enter) apart
            // from "re-enter" (already in scene, e.g. MP join or teleport).
            var prev = State;
            _enterSceneToken = notify.EnterSceneToken;
            TransitionTo(Hk4eClientState.EnteredScene);

            if (_reconnectActive)
            {
                var attempt = _reconnectAttempt;
                _reconnectActive  = false;
                _reconnectAttempt = 0;
                Debug.Log($"[Hk4eClient] reconnected after {attempt} attempt(s) — token={_enterSceneToken}");
                try { OnReconnected?.Invoke(); }
                catch (Exception e) { Debug.LogException(e); }
                // No Unity scene reload on reconnect — drive the 4-packet handshake ourselves.
                _autoDriveSceneEntry = true;
                SendEnterSceneReady();
                return;
            }

            if (prev == Hk4eClientState.EnteredScene)
            {
                // Re-enter: server pushed a new PlayerEnterSceneNotify while we were in-scene
                // (JoinPlayerScene, teleport, dungeon). BigWorld Unity scene is NOT reloaded, so
                // Hk4eClientRunner's sceneLoaded hook won't fire. Chain-drive the 4-packet
                // handshake internally (same as reconnect) and let listeners (EntityManager, …)
                // wipe stale world state before the fresh SceneEntityAppearNotify wave lands.
                Debug.Log($"[Hk4eClient] PlayerEnterSceneNotify (re-enter, sceneId={notify.SceneId}, token={_enterSceneToken})");
                try { OnReEnterScene?.Invoke(notify); }
                catch (Exception e) { Debug.LogException(e); }
                _autoDriveSceneEntry = true;
                SendEnterSceneReady();
                return;
            }

            // Initial login path — external driver (login UI + Hk4eClientRunner) will send
            // Ready before LoadScene(BigWorld), InitFinish on sceneLoaded, Done after first frame.
            Debug.Log($"[Hk4eClient] PlayerEnterSceneNotify received (uid={Uid}, token={_enterSceneToken}) — entering scene");
            _autoDriveSceneEntry = false;
            try { OnLoginSucceeded?.Invoke(notify); }
            catch (Exception e) { Debug.LogException(e); }
        }

        /// <summary>Send EnterSceneReadyReq. Call before Unity kicks off BigWorld scene load.</summary>
        public void SendEnterSceneReady()
        {
            Send(new Proto.EnterSceneReadyReq { EnterSceneToken = _enterSceneToken });
        }

        /// <summary>Send SceneInitFinishReq. Call from SceneManager.sceneLoaded after BigWorld finishes loading.</summary>
        public void SendSceneInitFinish()
        {
            Send(new Proto.SceneInitFinishReq { EnterSceneToken = _enterSceneToken });
        }

        /// <summary>Send EnterSceneDoneReq. Call one frame after sceneLoaded so first frame has rendered.</summary>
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
            // PostEnterScene always fires 1s after Done success — simulates a real client's post-load tail.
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
            Debug.Log("[Hk4eClient] scene-entry handshake complete (token=" + _enterSceneToken + ")");
        }

        // ---- helpers --------------------------------------------------------------------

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
            // UnionCmdNotify is sent at high frequency (batched client cmds every tick); suppress
            // its per-send log so other packets stay readable in the console.
            if (!(message is Proto.UnionCmdNotify))
                Debug.Log($"[Hk4eClient] >> {message.GetType().Name} (cmdId={cid}, seq={_sendSeq}, {wire.Length}B)");
        }

        private void Fail(string reason)
        {
            // Hijack: if we're in a reconnect flow, any handshake failure loops back into another retry.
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

        // ---- reconnect ------------------------------------------------------------------

        private void ScheduleReconnect(string reason)
        {
            Debug.LogWarning($"[Hk4eClient] scheduling reconnect (attempt so far: {_reconnectAttempt}) — {reason}");
            DisposeKcp();
            int delaySec = 1 << Math.Min(_reconnectAttempt, 3);  // 1, 2, 4, 8, 8, ...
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

            _xorKey  = _dispatchKey;  // fresh ec2b key for a new handshake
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
