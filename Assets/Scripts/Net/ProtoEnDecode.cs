using System.Collections;
using System.Collections.Generic;
using UnityEngine;

using System;
using Google.Protobuf;
using Proto;

public class ProtoEnDecode : MonoBehaviour
{
    public static ProtoEnDecode instance;
    private KcpConn kcpConn;
    void Awake()
    {
        instance = this;
    }
    void Start()
    {
        kcpConn = KcpConn.instance;
    }
    void Update()
    {
    }
    public void DecodeServerMsg(byte[] data)
    {
        byte[] msgIdByte = new byte[2];
        msgIdByte[0] = data[1];
        msgIdByte[1] = data[0];
        UInt16 msgId = BitConverter.ToUInt16(msgIdByte, 0);
        byte[] protoPayload = new byte[data.Length - 2];
        Buffer.BlockCopy(data, 2, protoPayload, 0, data.Length - 2);
        switch (msgId)
        {
            case 200:
                {
                    // 玩家出现消失同步 服务端
                    DecodeServerPlayerAppDisappSync(protoPayload);
                }
                break;
            case 201:
                {
                    // 玩家位置同步 服务端
                    DecodeServerPlayerPosSync(protoPayload);
                }
                break;
            case 202:
                {
                    // ping回复 服务端
                    DecodeServerPingReply(protoPayload);
                }
                break;
            default:
                {
                    Debug.Log("unknown msg id recv");
                }
                break;
        }
    }
    public void DecodeServerPlayerAppDisappSync(byte[] data)
    {
        ServerPlayerAppDisappSync serverPlayerAppDisappSync = ServerPlayerAppDisappSync.Parser.ParseFrom(data);
        Debug.Log("ServerPlayerAppDisappSync: " + serverPlayerAppDisappSync);

        OnlinePlayerController onlinePlayerController = GameObject.Find("GM").GetComponent<OnlinePlayerController>();
        onlinePlayerController.PlayerAppDisappSync(serverPlayerAppDisappSync);
    }
    public void DecodeServerPlayerPosSync(byte[] data)
    {
        ServerPlayerPosSync serverPlayerPosSync = ServerPlayerPosSync.Parser.ParseFrom(data);
        Debug.Log("ServerPlayerPosSync: " + serverPlayerPosSync);

        OnlinePlayerController onlinePlayerController = GameObject.Find("GM").GetComponent<OnlinePlayerController>();
        onlinePlayerController.PlayerPosSync(serverPlayerPosSync);
    }
    public void DecodeServerPingReply(byte[] data)
    {
        ServerPingReply serverPingReply = ServerPingReply.Parser.ParseFrom(data);
        Debug.Log("serverPingReply: " + serverPingReply);

        LoginOnline loginOnline = GameObject.Find("GM").GetComponent<LoginOnline>();
        loginOnline.RecvPingReply(serverPingReply);
    }
    // 玩家移动
    public void EncodeClientPlayerMove(ClientPlayerMove clientPlayerMove)
    {
        byte[] protoData = new byte[clientPlayerMove.CalculateSize()];
        using (CodedOutputStream cos = new CodedOutputStream(protoData))
        {
            clientPlayerMove.WriteTo(cos);
        }
        Encode(100, protoData);
    }
    // 玩家上下线
    public void EncodeClientPlayerOnlineOffline(ClientPlayerOnlineOffline clientPlayerOnlineOffline)
    {
        byte[] protoData = new byte[clientPlayerOnlineOffline.CalculateSize()];
        using (CodedOutputStream cos = new CodedOutputStream(protoData))
        {
            clientPlayerOnlineOffline.WriteTo(cos);
        }
        Encode(101, protoData);
    }
    // ping请求
    public void EncodeClientPingRequest(ClientPingRequest clientPingRequest)
    {
        byte[] protoData = new byte[clientPingRequest.CalculateSize()];
        using (CodedOutputStream cos = new CodedOutputStream(protoData))
        {
            clientPingRequest.WriteTo(cos);
        }
        Encode(102, protoData);
    }
    // 玩家隐藏
    public void EncodeClientPlayerHidden(ClientPlayerHidden clientPlayerHidden)
    {
        byte[] protoData = new byte[clientPlayerHidden.CalculateSize()];
        using (CodedOutputStream cos = new CodedOutputStream(protoData))
        {
            clientPlayerHidden.WriteTo(cos);
        }
        Encode(103, protoData);
    }
    public void Encode(UInt16 msgId, byte[] protoData)
    {
        byte[] sendData = new byte[protoData.Length + 6];
        sendData[0] = 0XAA;
        byte[] protoLen = BitConverter.GetBytes(protoData.Length + 2);
        sendData[1] = protoLen[1];
        sendData[2] = protoLen[0];
        sendData[3] = (byte)(msgId >> 8);
        sendData[4] = (byte)(msgId);
        Buffer.BlockCopy(protoData, 0, sendData, 5, protoData.Length);
        sendData[protoData.Length + 5] = 0XFF;
        kcpConn.KcpSend(sendData);
    }
}
