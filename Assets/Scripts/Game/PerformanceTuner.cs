// 移动端的"渲染距离"按平台分开,补 QualitySettings 覆盖不到的几个字段。
// QualitySettings 管的(阴影/AA/LOD/纹理质量等)走 Project Settings → Quality 档位机制,
// 这里只管:
//   - Camera.farClipPlane                 (相机远裁剪面)
//   - Terrain.detailObjectDistance        (草/花渲染距离)
//   - Terrain.treeDistance                (树渲染距离)
//   - RenderSettings.fogEndDistance       (雾完全不透明距离)
//
// PC 保留场景默认值(Far=300/Detail=60/Fog=60);移动端激进降低,跟视觉上"被雾糊住"
// 的距离对齐 → 玩家看不到远处的东西,Unity 也不画。
//
// 用编译期宏判断 — 切到 Android Build Target 时 Editor 里也能直接预览移动端配置,
// 跟 CursorLocker 同套路(详见 CursorLocker.cs 头部注释)。
//
// 挂在 MainUi 上跟 BigWorld 生命周期一致(MainUi.Start 自动 AddComponent)。
using UnityEngine;

namespace LostWoods.Game
{
    public sealed class PerformanceTuner : MonoBehaviour
    {
#if UNITY_ANDROID || UNITY_IOS
        // 移动端目标值。改这里就能整体调,不用动 prefab/scene。
        private const float MobileCameraFar       = 100f;
        private const float MobileDetailDistance  = 30f;
        private const float MobileTreeDistance    = 80f;
        private const float MobileFogEndDistance  = 30f;
#endif

        private void Start()
        {
#if UNITY_ANDROID || UNITY_IOS
            ApplyMobile();
#endif
        }

#if UNITY_ANDROID || UNITY_IOS
        private static void ApplyMobile()
        {
            var cam = Camera.main;
            if (cam != null) cam.farClipPlane = MobileCameraFar;

            var terrain = Terrain.activeTerrain;
            if (terrain != null)
            {
                terrain.detailObjectDistance = MobileDetailDistance;
                terrain.treeDistance         = MobileTreeDistance;
            }

            // 让雾完全不透明的距离 = Detail Distance — 玩家看不到 30m 外的东西
            RenderSettings.fogEndDistance = MobileFogEndDistance;

            Debug.Log($"[PerformanceTuner] mobile: cameraFar={MobileCameraFar} detailDist={MobileDetailDistance} fogEnd={MobileFogEndDistance}");
        }
#endif
    }
}
