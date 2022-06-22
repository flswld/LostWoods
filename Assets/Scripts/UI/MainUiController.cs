using System.Collections;
using System.Collections.Generic;
using UnityEngine;

using Google.Protobuf;
using Proto;
using UnityEngine.SceneManagement;

public class MainUiController : MonoBehaviour
{
    private ProtoEnDecode protoEnDecode;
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
        BigWorldMap bigWorldMap = GameObject.Find("GM").GetComponent<BigWorldMap>();
        bigWorldMap.SwitchMap();
    }
    void Logout()
    {
        protoEnDecode = ProtoEnDecode.instance;
        ClientPlayerOnlineOffline clientPlayerOnlineOffline = new ClientPlayerOnlineOffline();
        clientPlayerOnlineOffline.Uid = GlobalValue.Uid;
        clientPlayerOnlineOffline.Token = GlobalValue.Token;
        clientPlayerOnlineOffline.Type = 2;
        // 发送下线消息
        protoEnDecode.EncodeClientPlayerOnlineOffline(clientPlayerOnlineOffline);
        Destroy(GameObject.Find("NetworkController"));
        SceneManager.LoadScene(0);
    }
    void Start()
    {
    }
    void Update()
    {
        bool isExit = Input.GetKey(KeyCode.Escape);
        if (isExit)
        {
            Logout();
        }
    }
}
