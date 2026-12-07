// MMD 角色的"常驻表情 + 随机眨眼"驱动器。
//
// MMD 模型的面部表情靠 morph(变形目标)叠加实现 — 每个 morph 是一组顶点位移,
// 用 weight ∈ [0, 1] 控制叠加强度,多个 morph 可以同时叠在脸上。MMD4Mecanim 把
// 这些 morph 暴露在 MMD4MecanimModel.morphList,每帧写 weight 即可。
//
// 我们在这里每帧设 4 个 morph 的 weight:
//   - "あ"   (a 元音的张嘴形): weight=0.1   → 让嘴稍微张开一点,角色看起来不僵
//   - "照れ" (害羞/脸红 主):  weight=0.9   → 脸颊上一片淡红
//   - "照れ2"(害羞/脸红 副):  weight=1.0   → 跟 "照れ" 叠加,增强红晕
//   - "笑い" (微笑/眯眼):     weight=blinkWeight → 由协程驱动 0→1→0,效果就是眨眼
//
// (morph 名是 MMD 通用约定的日文命名,几乎所有日式 MMD 模型都自带这套 morph,
// 跨模型不需要改 — 给项目里所有 Mmd4m_ 角色挂这个组件都能工作。)
//
// 眨眼时序: 协程每 3-10s 触发一次 startBlink=true,Update 把 blinkWeight 用
// BlinkSpeed * dt 升到 1,然后立即开始降到 0 — 走个三角形包络,持续 0.2s 左右,
// 比人类眨眼略快但视觉上没违和感。3-10s 的随机间隔贴近人类自然眨眼频率(平均 4-6s)。
using System.Collections;
using UnityEngine;

namespace LostWoods.Game
{
    public class Mmd4mFace : MonoBehaviour
    {
        // 眨眼包络上升/下降的速率(weight/秒)。10 → 闭眼/睁眼各耗 0.1s,合计眨一下 0.2s。
        public float BlinkSpeed = 10.0f;
        // 当前帧的眨眼 morph weight,由协程触发 startBlink 后在 Update 里被 BlinkSpeed 推到 1 再推回 0。
        private float blinkWeight = 0.0f;
        // 用 Stopwatch 而不是 Time.deltaTime 累加 — 协程 yield return 0 会跨帧,
        // Stopwatch 给我们一个独立于游戏时间的真实墙钟,即使游戏卡顿也按真实时间触发。
        private System.Diagnostics.Stopwatch randBlinkSw;
        // 协程置 true 后下一次 Update 里 blinkWeight 开始上升;升到 1 后自己置回 false 进入下降阶段。
        private bool startBlink = false;
        void Start()
        {
            randBlinkSw = new System.Diagnostics.Stopwatch();
            StartCoroutine(RandomBlink());
        }
        void Update()
        {
            // ---- 1) 推进眨眼包络 ----
            // 上升: blinkWeight 从 0 推到 1(闭眼),到顶切回下降阶段。
            // 下降: blinkWeight 从 1 推回 0(睁眼),到底就停在 0 等下一次触发。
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

            // ---- 2) 把当前帧的 weight 同步到 MMD 模型的 morph 列表 ----
            // MMD4Mecanim 没提供按名字查 morph 的索引,只能整张表线性扫一遍。这个 list
            // 长度通常 < 30,且每帧只跑一次,代价可以忽略。
            MMD4MecanimModel mmd4mModel = GetComponent<MMD4MecanimModel>();
            // 模型在脚本热重载后的第一帧可能仍在重建表情表。
            var faceCtrlList = mmd4mModel ? mmd4mModel.morphList : null;
            if (faceCtrlList == null) return;
            for (int i = 0; i < faceCtrlList.Length; i++)
            {
                var faceCtrlItem = faceCtrlList[i];
                // 张嘴: 0.1 是"嘴角微启"的视觉效果,避免抿嘴看起来僵硬
                if (faceCtrlItem.name == "あ")
                {
                    faceCtrlItem.weight = 0.1f;
                }
                // 脸红主层 + 副层叠加: 0.9 + 1.0 让脸颊有比较明显的红晕,跟二次元美术风一致
                if (faceCtrlItem.name == "照れ")
                {
                    faceCtrlItem.weight = 0.9f;
                }
                if (faceCtrlItem.name == "照れ2")
                {
                    faceCtrlItem.weight = 1.0f;
                }
                // 眨眼: 这个 morph 实际是"微笑/眯眼",在 weight=1 时眼睛几乎闭合,
                //       配合上升下降包络就是眨眼动作
                if (faceCtrlItem.name == "笑い")
                {
                    faceCtrlItem.weight = blinkWeight;
                }
            }
        }

        // 每 3-10s 随机触发一次眨眼。这个区间贴近人类自然眨眼频率(平均 4-6s,但有较大方差)。
        IEnumerator RandomBlink()
        {
            randBlinkSw.Start();
            int waitTime = 0;
            while (true)
            {
                // 控制速率: 在 waitTime 毫秒过完之前不触发,过完就重置 Stopwatch 并触发一次眨眼。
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
