using System.Collections;
using System.Collections.Generic;
using UnityEngine;

using System;
using Google.Protobuf;
using Proto;
using KcpProject;

public class KcpConn : MonoBehaviour
{
    public static KcpConn instance;
    // 字节缓存数据结构
    private List<byte> decodeBufferList;
    void InitDecodeBuffer()
    {
        decodeBufferList = new List<byte>();
    }
    byte[] DecodeBufferGet()
    {
        byte[] ret = new byte[decodeBufferList.Count];
        for (int i = 0; i < decodeBufferList.Count; i++)
        {
            ret[i] = decodeBufferList[i];
        }
        return ret;
    }
    void DecodeBufferRemoveFront(int length)
    {
        for (int i = 0; i < length; i++)
        {
            decodeBufferList.RemoveAt(0);
        }
    }
    void DecodeBufferAppendBack(byte[] data)
    {
        for (int i = 0; i < data.Length; i++)
        {
            decodeBufferList.Add(data[i]);
        }
    }
    void DecodeBufferClear()
    {
        decodeBufferList.Clear();
    }
    // kcp连接
    private UDPSession connection;
    private ProtoEnDecode protoEnDecode;
    void Awake()
    {
        instance = this;
    }
    void Start()
    {
        protoEnDecode = ProtoEnDecode.instance;
    }
    void Update()
    {
    }
    public void KcpConnect(string serverAddr)
    {
        connection = new UDPSession();
        connection.AckNoDelay = true;
        connection.WriteDelay = false;
        connection.Connect(serverAddr, 7777);
        InitDecodeBuffer();
        StartCoroutine(kcpUpdateCoroutine());
        StartCoroutine(recvCoroutine());
    }
    // kcp update 协程
    IEnumerator kcpUpdateCoroutine()
    {
        while (true)
        {
            connection.Update();
            yield return 0;
        }
    }
    // 解码
    void decode()
    {
        byte[] decodeBuffer = DecodeBufferGet();
        if (decodeBuffer.Length < 4)
        {
            Debug.Log("msg len less 4 byte");
            return;
        }
        if (decodeBuffer[0] != 0XAA)
        {
            Debug.LogError("msg head not 0xaa");
            DecodeBufferClear();
            return;
        }

        byte[] protoLenByte = new byte[2];
        protoLenByte[0] = decodeBuffer[2];
        protoLenByte[1] = decodeBuffer[1];
        UInt16 protoLen = BitConverter.ToUInt16(protoLenByte, 0);

        if (decodeBuffer[protoLen + 3] != 0XFF)
        {
            Debug.LogError("msg end not 0xff");
            DecodeBufferClear();
            return;
        }
        bool haveMoreData = false;
        if (decodeBuffer.Length < protoLen + 4)
        {
            return;
        }
        else if (decodeBuffer.Length > protoLen + 4)
        {
            haveMoreData = true;
        }

        byte[] protoData = new byte[protoLen];
        Buffer.BlockCopy(decodeBuffer, 3, protoData, 0, protoLen);
        Debug.Log("decode buffer: " + BitConverter.ToString(decodeBuffer));
        Debug.Log("proto data: " + BitConverter.ToString(protoData));

        protoEnDecode.DecodeServerMsg(protoData);

        DecodeBufferRemoveFront(protoLen + 4);
        if (haveMoreData)
        {
            decode();
        }
    }
    // 接收协程
    IEnumerator recvCoroutine()
    {
        while (true)
        {
            var recvBuf = new byte[1500];
            var recvLen = connection.Recv(recvBuf, 0, recvBuf.Length);
            if (recvLen == 0)
            {
                yield return 0;
            }
            else if (recvLen < 0)
            {
                Debug.LogError("kcp recv fail");
                break;
            }
            else if (recvLen > 0)
            {
                byte[] recvData = new byte[recvLen];
                Buffer.BlockCopy(recvBuf, 0, recvData, 0, recvLen);
                DecodeBufferAppendBack(recvData);
                decode();
            }
        }
    }
    // 发送
    public void KcpSend(byte[] data)
    {
        var sendLen = connection.Send(data, 0, data.Length);
        if (sendLen < 0)
        {
            Debug.LogError("kcp send fail");
        }
        else if (sendLen >= 0)
        {
        }
    }
}
