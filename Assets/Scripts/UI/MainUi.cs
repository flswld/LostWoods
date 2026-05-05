using System;
using System.Collections;
using Google.Protobuf;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Proto;
using LostWoods.Net.Client;
using LostWoods.Game;

namespace LostWoods.UI
{
    public class MainUi : MonoBehaviour
    {
        // ---- Ping HUD ----
        // 每 5s 发一次 PingReq → 收到 PingRsp 时把 RTT(毫秒)写到 Ui_BigWorld_Canvas/PingText。
        // 如果连发 5 次以上还没收到对应的 Rsp,显示 "Ping: 999" 作为离线信号。
        private const float PingIntervalSec = 5.0f;
    
        private bool _loggingOut;
        private MpDialog _mpDialog;
    
        private Hk4eClient _client;
        private Text       _pingText;
        private float      _pingTimer;
        private DateTime   _pingSendTime;
        private uint       _pingSeqSend = 1;
        private uint       _pingSeqSendLast;
        private uint       _pingSeqRecv;
    
        private void Start()
        {
            // MpButton 通过代码而不是 Inspector 接线,这样组件本身是自洽的 —
            // 场景里只要 GameObject 存在就够了,不需要额外手工挂引用。
            _mpDialog = GetComponent<MpDialog>();
            if (_mpDialog == null) _mpDialog = gameObject.AddComponent<MpDialog>();
    
            var mpBtnT = transform.Find("MpButton");
            if (mpBtnT != null)
            {
                var btn = mpBtnT.GetComponent<Button>();
                if (btn != null) btn.onClick.AddListener(MpButton);
            }
    
            // Ping HUD 接线 — PingText 是 Ui_BigWorld_Canvas(本组件所在 GameObject)下的兄弟节点。
            var pingT = transform.Find("PingText");
            if (pingT != null) _pingText = pingT.GetComponent<Text>();
    
            _client = Hk4eClientRunner.Instance != null ? Hk4eClientRunner.Instance.Client : null;
            if (_client != null) _client.OnMessage += OnHk4eMessage;
            _pingTimer = PingIntervalSec; // 进入第一次 Update 时立即发一发
        }
    
        private void OnDestroy()
        {
            if (_client != null) _client.OnMessage -= OnHk4eMessage;
        }
    
        public void LogoutButton()
        {
            Logout();
        }
        public void JumpButton()
        {
            var mover = GameObject.FindGameObjectWithTag("Player").GetComponent<PlayerMover>();
            mover.JumpInput();
        }
        public void HideButton()
        {
            var toggle = GameObject.Find("GM").GetComponent<HiddenToggle>();
            toggle.HideInput();
        }
        public void MapButton()
        {
            var map = GameObject.Find("GM").GetComponent<BigWorldMap>();
            map.SwitchMap();
        }
        public void MpButton()
        {
            if (_mpDialog != null) _mpDialog.Show();
        }
        void Logout()
        {
            if (_loggingOut) return;
            _loggingOut = true;
            StartCoroutine(LogoutSequence());
        }
    
        private IEnumerator LogoutSequence()
        {
            // 通知服务端,让它立即清理资源,不用等 KCP 超时。
            var runner = Hk4eClientRunner.Instance;
            if (runner != null && runner.Client != null && runner.Client.State == Hk4eClientState.EnteredScene)
            {
                runner.Client.Send(new PlayerForceExitReq());
                // 给后台 KCP 线程一点时间把包冲出去。
                yield return new WaitForSeconds(0.1f);
            }
            if (runner != null)
            {
                runner.Client?.Shutdown();   // 销毁前抑制自动重连
                Destroy(runner.gameObject);
            }
            SceneManager.LoadScene(0);
        }
    
        void Update()
        {
            if (!_loggingOut && Input.GetKey(KeyCode.Escape))
            {
                Logout();
            }
    
            // 用 Update 驱动 ping 节奏,不用 coroutine — 频率一致,且没有 GC 分配。
            if (_client != null)
            {
                _pingTimer += Time.deltaTime;
                if (_pingTimer >= PingIntervalSec)
                {
                    _pingTimer = 0f;
                    SendPing();
                }
            }
        }
    
        private void SendPing()
        {
            // ClientTime: Unix 秒(uint32 会在 2106 年溢出,对 hk4e 来说够用)。
            var req = new PingReq
            {
                Seq        = _pingSeqSend,
                ClientTime = (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            };
            _client.Send(req);
            _pingSendTime    = DateTime.Now;
            _pingSeqSendLast = _pingSeqSend;
            _pingSeqSend++;
    
            // 已经超过 5 个未回应的 ping → 显示离线标记。
            if (_pingSeqSend > _pingSeqRecv + 5 && _pingText != null)
            {
                _pingText.text = "Ping: 999";
            }
        }
    
        private void OnHk4eMessage(ushort cmdId, IMessage message)
        {
            if (message is PingRsp rsp) HandlePingRsp(rsp);
        }
    
        private void HandlePingRsp(PingRsp rsp)
        {
            if (rsp.Seq != _pingSeqSendLast) return;
            long rttMs = (long)(DateTime.Now - _pingSendTime).TotalMilliseconds;
            if (_pingText != null) _pingText.text = "Ping: " + rttMs;
            _pingSeqRecv = rsp.Seq;
        }
    }
}
