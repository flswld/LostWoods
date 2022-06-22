using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class NetworkController : MonoBehaviour
{
    public static NetworkController instance;
    private KcpConn kcpConn;
    public void ConnectToServer(string serverAddr)
    {
        kcpConn.KcpConnect(serverAddr);
    }
    void Awake()
    {
        instance = this;
    }
    void Start()
    {
        DontDestroyOnLoad(this);
        kcpConn = KcpConn.instance;
    }
    void Update()
    {
    }
}
