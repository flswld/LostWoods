using System;
using System.Collections;
using UnityEngine;
using UnityEngine.UI;
using Google.Protobuf;
using Proto;
using LostWoods.Net.Hk4e.Client;

public class LoginOnline : MonoBehaviour
{
    private Hk4eClient _client;
    private System.Diagnostics.Stopwatch _pingSendSw;
    private DateTime _pingSendTime;
    private uint _pingSeqSend = 1;
    private uint _pingSeqSendLast;
    private uint _pingSeqRecv;
    private Text _pingText;

    void Start()
    {
        // 加载玩家模型
        GameObject localPlayerGameObject = null;
        if (Application.platform == RuntimePlatform.WindowsPlayer || Application.platform == RuntimePlatform.WindowsEditor)
        {
            string path = "Prefabs/Local_Player_Mmd4m_" + GlobalValue.Character;
            localPlayerGameObject = Instantiate(Resources.Load(path)) as GameObject;
        }
        else if (Application.platform == RuntimePlatform.Android)
        {
            string path = "Prefabs/Local_Player_Normal_" + GlobalValue.Character;
            localPlayerGameObject = Instantiate(Resources.Load(path)) as GameObject;
        }
        var playerMoveController = localPlayerGameObject.GetComponent<PlayerMoveController>();
        var joystick = GameObject.Find("Variable Joystick").GetComponent<Joystick>();
        playerMoveController.joystick = joystick;

        var pingGo = GameObject.Find("Ui_BigWorld_Canvas/PingText");
        if (pingGo != null) _pingText = pingGo.GetComponent<Text>();

        _client = Hk4eClientRunner.Instance.Client;
        _client.OnMessage += OnHk4eMessage;

        _pingSendSw  = System.Diagnostics.Stopwatch.StartNew();
        _pingSendTime = DateTime.Now;
        StartCoroutine(SendPingLoop());
    }

    void OnDestroy()
    {
        if (_client != null) _client.OnMessage -= OnHk4eMessage;
    }

    private IEnumerator SendPingLoop()
    {
        while (true)
        {
            if (_pingSendSw.ElapsedMilliseconds < 5000)
            {
                yield return null;
                continue;
            }
            _pingSendSw.Restart();

            // ClientTime: Unix seconds (uint32 rolls over in 2106, fine for hk4e).
            var req = new PingReq
            {
                Seq        = _pingSeqSend,
                ClientTime = (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            };
            _client.Send(req);
            _pingSendTime   = DateTime.Now;
            _pingSeqSendLast = _pingSeqSend;
            _pingSeqSend++;

            if (_pingSeqSend > _pingSeqRecv + 5 && _pingText != null)
            {
                _pingText.text = "Ping: 999";
            }
        }
    }

    private void OnHk4eMessage(ushort cmdId, IMessage message)
    {
        if (message is PingRsp rsp) HandlePingRsp(rsp);
    }

    private void HandlePingRsp(PingRsp rsp)
    {
        if (rsp.Seq != _pingSeqSendLast) return;
        var rtt = DateTime.Now - _pingSendTime;
        long rttMs = Convert.ToInt64(rtt.TotalMilliseconds);
        UnityEngine.Debug.Log("ping: " + rttMs);
        if (_pingText != null) _pingText.text = "Ping: " + rttMs;
        _pingSeqRecv = rsp.Seq;
    }
}
