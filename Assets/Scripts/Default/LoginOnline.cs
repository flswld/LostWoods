using System.Collections;
using System.Collections.Generic;
using UnityEngine;

using Google.Protobuf;
using Proto;
using System;
using UnityEngine.UI;

public class LoginOnline : MonoBehaviour
{
    private ProtoEnDecode protoEnDecode;
    private System.Diagnostics.Stopwatch pingSendSw;
    private ulong pingSeqSend = 1;
    private ulong pingSeqSendLast = 1;
    private ulong pingSeqRecv = 1;
    private DateTime pingSendTime;
    public void RecvPingReply(ServerPingReply serverPingReply)
    {
        if (serverPingReply.Seq == pingSeqSendLast)
        {
            TimeSpan rtt = DateTime.Now - pingSendTime;
            string rttStr = Convert.ToInt64(rtt.TotalMilliseconds).ToString();
            UnityEngine.Debug.Log("ping: " + rttStr);
            Text pingText = GameObject.Find("Ui_BigWorld_Canvas/PingText").GetComponent<Text>();
            pingText.text = "Ping: " + rttStr;
            pingSeqRecv = serverPingReply.Seq;
        }
    }
    IEnumerator SendPingRequest()
    {
        pingSendSw.Start();
        while (true)
        {
            // 控制速率1000/1000=1次每秒
            if (pingSendSw.ElapsedMilliseconds < 1000)
            {
                yield return 0;
            }
            else
            {
                pingSendSw.Stop();
                pingSendSw.Reset();
                pingSendSw.Start();
                ClientPingRequest clientPingRequest = new ClientPingRequest();
                clientPingRequest.Uid = GlobalValue.Uid;
                clientPingRequest.Token = GlobalValue.Token;
                clientPingRequest.Seq = pingSeqSend;
                protoEnDecode.EncodeClientPingRequest(clientPingRequest);
                pingSendTime = DateTime.Now;
                pingSeqSendLast = pingSeqSend;
                pingSeqSend++;
                if (pingSeqSend > pingSeqRecv + 5)
                {
                    UnityEngine.Debug.Log("ping: 999");
                    Text pingText = GameObject.Find("Ui_BigWorld_Canvas/PingText").GetComponent<Text>();
                    pingText.text = "Ping: 999";
                }
            }
        }
    }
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
        PlayerMoveController playerMoveController = localPlayerGameObject.GetComponent<PlayerMoveController>();
        Joystick joystick = GameObject.Find("Variable Joystick").GetComponent<Joystick>();
        playerMoveController.joystick = joystick;
        // 发送上线消息
        protoEnDecode = ProtoEnDecode.instance;
        ClientPlayerOnlineOffline clientPlayerOnlineOffline = new ClientPlayerOnlineOffline();
        clientPlayerOnlineOffline.Uid = GlobalValue.Uid;
        clientPlayerOnlineOffline.Token = GlobalValue.Token;
        clientPlayerOnlineOffline.Type = 1;
        clientPlayerOnlineOffline.Character = GlobalValue.Character;
        protoEnDecode.EncodeClientPlayerOnlineOffline(clientPlayerOnlineOffline);
        pingSendSw = new System.Diagnostics.Stopwatch();
        pingSendTime = DateTime.Now;
        StartCoroutine(SendPingRequest());
    }
    void Update()
    {
    }
}
