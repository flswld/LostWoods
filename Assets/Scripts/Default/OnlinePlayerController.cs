using System.Collections;
using System.Collections.Generic;
using UnityEngine;

using Google.Protobuf;
using Proto;

public class OnlinePlayerController : MonoBehaviour
{
    public float Smooth = 0.1f;
    class OnlinePlayerInfo
    {
        public GameObject gameObject;
        public Vector3 onlinePosition;
        public float rotateY;
        public bool isHidden;
        public GameObject onlinePlayerHidden;
    }
    class SmoothValue
    {
        public float velocityX = 0.0f;
        public float velocityY = 0.0f;
        public float velocityZ = 0.0f;
    }
    // 在线玩家哈希表
    private Hashtable onlinePlayerList;
    private Hashtable smoothValueList;
    private System.Diagnostics.Stopwatch posSyncSw;
    public void PlayerPosSync(ServerPlayerPosSync serverPlayerPosSync)
    {
        if (serverPlayerPosSync.PlayerPosList.Count > 0)
        {
            for (int i = 0; i < serverPlayerPosSync.PlayerPosList.Count; i++)
            {
                PlayerPos playerPos = serverPlayerPosSync.PlayerPosList[i];
                if (playerPos.Uid == GlobalValue.Uid)
                {
                    // 自己的位置
                    GameObject player = GameObject.FindGameObjectWithTag("Player");
                    player.transform.position = new Vector3(playerPos.Pos.PosX, playerPos.Pos.PosY, playerPos.Pos.PosZ);
                    player.transform.eulerAngles = new Vector3(0.0f, playerPos.Pos.RotY, 0.0f);
                }
                else
                {
                    // 其他玩家的位置
                    OnlinePlayerInfo onlinePlayerInfo = (OnlinePlayerInfo)onlinePlayerList[playerPos.Uid];
                    onlinePlayerInfo.onlinePosition = new Vector3(playerPos.Pos.PosX, playerPos.Pos.PosY, playerPos.Pos.PosZ);
                    onlinePlayerInfo.rotateY = playerPos.Pos.RotY;
                    if (playerPos.Hidden == 1)
                    {
                        onlinePlayerInfo.isHidden = true;
                    }
                    else if (playerPos.Hidden == 2)
                    {
                        onlinePlayerInfo.isHidden = false;
                    }
                }
            }
        }
    }
    public void PlayerAppDisappSync(ServerPlayerAppDisappSync serverPlayerAppDisappSync)
    {
        for (int i = 0; i < serverPlayerAppDisappSync.PlayerAppDisappList.Count; i++)
        {
            PlayerAppDisapp playerAppDisapp = serverPlayerAppDisappSync.PlayerAppDisappList[i];
            if (playerAppDisapp.Type == 1)
            {
                // 玩家出现
                GameObject onlinePlayerGameObject = null;
                string path = "Prefabs/Online_Player_Normal_" + playerAppDisapp.Character;
                onlinePlayerGameObject = Instantiate(Resources.Load(path)) as GameObject;
                OnlinePlayerInfo onlinePlayerInfo = new OnlinePlayerInfo();
                onlinePlayerInfo.gameObject = onlinePlayerGameObject;
                onlinePlayerGameObject.transform.position = new Vector3(playerAppDisapp.Pos.PosX, playerAppDisapp.Pos.PosY, playerAppDisapp.Pos.PosZ);
                onlinePlayerGameObject.transform.eulerAngles = new Vector3(0.0f, playerAppDisapp.Pos.RotY, 0.0f);
                onlinePlayerInfo.onlinePlayerHidden = Instantiate(Resources.Load("Prefabs/Online_Player_Hidden")) as GameObject;
                onlinePlayerInfo.onlinePlayerHidden.SetActive(false);
                onlinePlayerList.Add(playerAppDisapp.Uid, onlinePlayerInfo);
                SmoothValue sv = new SmoothValue();
                sv.velocityX = 0.0f;
                sv.velocityY = 0.0f;
                sv.velocityZ = 0.0f;
                smoothValueList.Add(playerAppDisapp.Uid, sv);
            }
            else if (playerAppDisapp.Type == 2)
            {
                // 玩家消失
                OnlinePlayerInfo onlinePlayerInfo = (OnlinePlayerInfo)onlinePlayerList[playerAppDisapp.Uid];
                GameObject onlinePlayer = onlinePlayerInfo.gameObject;
                Destroy(onlinePlayer);
                Destroy(onlinePlayerInfo.onlinePlayerHidden);
                onlinePlayerList.Remove(playerAppDisapp.Uid);
                smoothValueList.Remove(playerAppDisapp.Uid);
            }
        }
    }
    IEnumerator CalculateOnlinePlayerInput()
    {
        posSyncSw.Start();
        while (true)
        {
            // 控制速率1000/40=25次每秒
            if (posSyncSw.ElapsedMilliseconds < 40)
            {
                yield return 0;
            }
            else
            {
                posSyncSw.Stop();
                posSyncSw.Reset();
                posSyncSw.Start();
            }
        }
    }
    void Start()
    {
        onlinePlayerList = new Hashtable();
        smoothValueList = new Hashtable();
        posSyncSw = new System.Diagnostics.Stopwatch();
        StartCoroutine(CalculateOnlinePlayerInput());
    }
    void Update()
    {
        foreach (DictionaryEntry de in onlinePlayerList)
        {
            OnlinePlayerInfo onlinePlayerInfo = (OnlinePlayerInfo)de.Value;
            Vector3 onlinePosition = onlinePlayerInfo.onlinePosition;
            Vector3 nowPosition = onlinePlayerInfo.gameObject.transform.position;
            Vector3 moveVct = onlinePosition - nowPosition;
            SmoothValue smoothValue = (SmoothValue)smoothValueList[(uint)de.Key];
            float newPositionX = Mathf.SmoothDamp(nowPosition.x, onlinePosition.x, ref smoothValue.velocityX, Smooth);
            float newPositionY = Mathf.SmoothDamp(nowPosition.y, onlinePosition.y, ref smoothValue.velocityY, Smooth);
            float newPositionZ = Mathf.SmoothDamp(nowPosition.z, onlinePosition.z, ref smoothValue.velocityZ, Smooth);
            onlinePlayerInfo.gameObject.transform.position = new Vector3(newPositionX, newPositionY, newPositionZ);
            onlinePlayerInfo.gameObject.transform.eulerAngles = new Vector3(0.0f, onlinePlayerInfo.rotateY, 0.0f);
            Animator animator = onlinePlayerInfo.gameObject.GetComponent<Animator>();
            // 以当前的移动速率和同步速率为参考 moveVct的模长*3.0约等于1.0
            animator.SetFloat("Speed", moveVct.magnitude * 3.0f);
            onlinePlayerInfo.onlinePlayerHidden.transform.position = onlinePlayerInfo.gameObject.transform.position;
            onlinePlayerInfo.onlinePlayerHidden.transform.rotation = onlinePlayerInfo.gameObject.transform.rotation;
            if (onlinePlayerInfo.isHidden)
            {
                onlinePlayerInfo.gameObject.SetActive(false);
                onlinePlayerInfo.onlinePlayerHidden.SetActive(true);
            }
            else
            {
                onlinePlayerInfo.gameObject.SetActive(true);
                onlinePlayerInfo.onlinePlayerHidden.SetActive(false);
            }
        }
    }
}
