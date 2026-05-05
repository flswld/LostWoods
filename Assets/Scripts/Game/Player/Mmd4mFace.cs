using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace LostWoods.Game
{
    public class Mmd4mFace : MonoBehaviour
    {
        // 眨眼速度
        public float BlinkSpeed = 10.0f;
        // 眨眼动作数值
        private float blinkWeight = 0.0f;
        private System.Diagnostics.Stopwatch randBlinkSw;
        private bool startBlink = false;
        void Start()
        {
            randBlinkSw = new System.Diagnostics.Stopwatch();
            StartCoroutine(RandomBlink());
        }
        void Update()
        {
            if (startBlink)
            {
                blinkWeight += BlinkSpeed * Time.deltaTime;
                if (blinkWeight >= 1.0f)
                {
                    blinkWeight = 1.0f;
                    startBlink = false;
                }
            }
            else
            {
                blinkWeight -= BlinkSpeed * Time.deltaTime;
                if (blinkWeight <= 0.0f)
                {
                    blinkWeight = 0.0f;
                }
            }
            MMD4MecanimModel mmd4mModel = GetComponent<MMD4MecanimModel>();
            var faceCtrlList = mmd4mModel.morphList;
            for (int i = 0; i < faceCtrlList.Length; i++)
            {
                var faceCtrlItem = faceCtrlList[i];
                // 张嘴
                if (faceCtrlItem.name == "あ")
                {
                    faceCtrlItem.weight = 0.1f;
                }
                // 脸红
                if (faceCtrlItem.name == "照れ")
                {
                    faceCtrlItem.weight = 0.9f;
                }
                if (faceCtrlItem.name == "照れ2")
                {
                    faceCtrlItem.weight = 1.0f;
                }
                // 眨眼
                if (faceCtrlItem.name == "笑い")
                {
                    faceCtrlItem.weight = blinkWeight;
                }
            }
        }
        // 随机眨眼
        IEnumerator RandomBlink()
        {
            randBlinkSw.Start();
            int waitTime = 0;
            while (true)
            {
                // 控制速率waitTime/1000秒每次
                if (randBlinkSw.ElapsedMilliseconds < waitTime)
                {
                    yield return 0;
                }
                else
                {
                    randBlinkSw.Stop();
                    randBlinkSw.Reset();
                    randBlinkSw.Start();
                    startBlink = true;
                    waitTime = Random.Range(3 * 1000, 10 * 1000);
                }
            }
        }
    }
}
