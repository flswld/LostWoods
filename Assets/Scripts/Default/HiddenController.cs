using System.Collections;
using System.Collections.Generic;
using UnityEngine;

using Google.Protobuf;
using Proto;

public class HiddenController : MonoBehaviour
{
    private bool isHidden = false;
    private GameObject localPlayer = null;
    private GameObject localPlayerHidden = null;
    private System.Diagnostics.Stopwatch watchHiddenStateSw;
    private ProtoEnDecode protoEnDecode;
    void Start()
    {
        localPlayer = GameObject.FindGameObjectWithTag("Player");
        localPlayerHidden = Instantiate(Resources.Load("Prefabs/Local_Player_Hidden")) as GameObject;
        PlayerMoveController playerMoveController = localPlayerHidden.GetComponent<PlayerMoveController>();
        Joystick joystick = GameObject.Find("Variable Joystick").GetComponent<Joystick>();
        playerMoveController.joystick = joystick;
        localPlayerHidden.SetActive(false);
        watchHiddenStateSw = new System.Diagnostics.Stopwatch();
        protoEnDecode = ProtoEnDecode.instance;
        StartCoroutine(WatchHiddenState());
    }
    void Update()
    {
        if (Input.GetKeyDown(KeyCode.H))
        {
            HideInput();
        }
        if (isHidden)
        {
            localPlayer.transform.position = localPlayerHidden.transform.position;
            localPlayer.transform.rotation = localPlayerHidden.transform.rotation;
        }
        else
        {
            localPlayerHidden.transform.position = localPlayer.transform.position;
            localPlayerHidden.transform.rotation = localPlayer.transform.rotation;
        }
    }
    public void HideInput()
    {
        if (!isHidden)
        {
            localPlayer.SetActive(false);
            localPlayerHidden.SetActive(true);
            isHidden = true;
        }
        else
        {
            localPlayer.SetActive(true);
            localPlayerHidden.SetActive(false);
            isHidden = false;
        }
    }
    IEnumerator WatchHiddenState()
    {
        watchHiddenStateSw.Start();
        bool isHiddenLast = false;
        while (true)
        {
            // 控制速率1000/40=25次每秒
            if (watchHiddenStateSw.ElapsedMilliseconds < 40)
            {
                yield return 0;
            }
            else
            {
                watchHiddenStateSw.Stop();
                watchHiddenStateSw.Reset();
                watchHiddenStateSw.Start();
                if (isHidden != isHiddenLast)
                {
                    ClientPlayerHidden clientPlayerHidden = new ClientPlayerHidden();
                    clientPlayerHidden.Uid = GlobalValue.Uid;
                    clientPlayerHidden.Token = GlobalValue.Token;
                    if (isHidden)
                    {
                        clientPlayerHidden.Hidden = 1;
                    }
                    else
                    {
                        clientPlayerHidden.Hidden = 2;
                    }
                    protoEnDecode.EncodeClientPlayerHidden(clientPlayerHidden);
                    isHiddenLast = isHidden;
                }
            }
        }
    }
}
