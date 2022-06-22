using System.Collections;
using System.Collections.Generic;
using UnityEngine;

using Google.Protobuf;
using Proto;

public class PlayerMoveSync : MonoBehaviour
{
    // 位置同步计时器
    private System.Diagnostics.Stopwatch posSyncSw;
    private ProtoEnDecode protoEnDecode;
    void Start()
    {
        protoEnDecode = ProtoEnDecode.instance;
        posSyncSw = new System.Diagnostics.Stopwatch();
        StartCoroutine(StartSyncPos());
    }
    void Update()
    {
    }
    IEnumerator StartSyncPos()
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
                GameObject player = GameObject.FindGameObjectWithTag("Player");
                Vector3 playerPosition = player.transform.position;
                Vector3 playerRotation = player.transform.eulerAngles;
                ClientPlayerMove clientPlayerMove = new ClientPlayerMove();
                clientPlayerMove.Uid = GlobalValue.Uid;
                clientPlayerMove.Token = GlobalValue.Token;
                clientPlayerMove.Pos = new Pos();
                clientPlayerMove.Pos.PosX = playerPosition.x;
                clientPlayerMove.Pos.PosY = playerPosition.y;
                clientPlayerMove.Pos.PosZ = playerPosition.z;
                clientPlayerMove.Pos.RotY = playerRotation.y;
                protoEnDecode.EncodeClientPlayerMove(clientPlayerMove);
            }
        }
    }
}
