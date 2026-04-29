using System;
using System.Collections;
using Google.Protobuf;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Proto;
using LostWoods.Net.Hk4e.Client;
using LostWoods.UI;

public class MainUiController : MonoBehaviour
{
    // ---- Ping HUD ----
    // 5s cadence PingReq → on PingRsp updates Ui_BigWorld_Canvas/PingText with RTT (ms).
    // If we send 5+ PingReqs without seeing the matching Rsp, show "Ping: 999" as a stale signal.
    private const float PingIntervalSec = 5.0f;

    private bool _loggingOut;
    private MpDialogController _mpDialog;

    private Hk4eClient _client;
    private Text       _pingText;
    private float      _pingTimer;
    private DateTime   _pingSendTime;
    private uint       _pingSeqSend = 1;
    private uint       _pingSeqSendLast;
    private uint       _pingSeqRecv;

    private void Start()
    {
        // The MpButton is wired in code (not via Inspector) so the component stays
        // self-contained — no scene hookup needed beyond the GameObject existing.
        _mpDialog = GetComponent<MpDialogController>();
        if (_mpDialog == null) _mpDialog = gameObject.AddComponent<MpDialogController>();

        var mpBtnT = transform.Find("MpButton");
        if (mpBtnT != null)
        {
            var btn = mpBtnT.GetComponent<Button>();
            if (btn != null) btn.onClick.AddListener(MpButton);
        }

        // Ping HUD wiring — PingText sits as a sibling under Ui_BigWorld_Canvas (this controller's GameObject).
        var pingT = transform.Find("PingText");
        if (pingT != null) _pingText = pingT.GetComponent<Text>();

        _client = Hk4eClientRunner.Instance != null ? Hk4eClientRunner.Instance.Client : null;
        if (_client != null) _client.OnMessage += OnHk4eMessage;
        _pingTimer = PingIntervalSec; // fire one immediately on first Update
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
        PlayerMoveController playerMoveController = GameObject.FindGameObjectWithTag("Player").GetComponent<PlayerMoveController>();
        playerMoveController.JumpInput();
    }
    public void HideButton()
    {
        HiddenController hiddenController = GameObject.Find("GM").GetComponent<HiddenController>();
        hiddenController.HideInput();
    }
    public void MapButton()
    {
        BigWorldMapController bigWorldMap = GameObject.Find("GM").GetComponent<BigWorldMapController>();
        bigWorldMap.SwitchMap();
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
        // Notify server so it cleans up immediately instead of waiting for KCP timeout.
        var runner = Hk4eClientRunner.Instance;
        if (runner != null && runner.Client != null && runner.Client.State == Hk4eClientState.EnteredScene)
        {
            runner.Client.Send(new PlayerForceExitReq());
            // Give the background KCP thread a moment to flush the packet.
            yield return new WaitForSeconds(0.1f);
        }
        if (runner != null)
        {
            runner.Client?.Shutdown();   // suppress auto-reconnect before tearing down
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

        // Drive the ping pulse off Update instead of a coroutine — same cadence, no GC.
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
        // ClientTime: Unix seconds (uint32 rolls over in 2106, fine for hk4e).
        var req = new PingReq
        {
            Seq        = _pingSeqSend,
            ClientTime = (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
        };
        _client.Send(req);
        _pingSendTime    = DateTime.Now;
        _pingSeqSendLast = _pingSeqSend;
        _pingSeqSend++;

        // 5+ outstanding pings → show stale marker.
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
