// 在编辑器加载/脚本重编译时把 MMD4MecanimBulletPhysicsImpl 的 ScriptExecutionOrder 钉在
// 100,以便 MmdLocalSpacePhysics(50) 和 MmdLocalSpacePhysicsRestore(150) 能在它前后
// 夹击 — 物理 LateUpdate 那一瞬间看到 identity transform(本地空间模拟,衣服不抖),
// 而 ExecutionOrder=0 的普通脚本(CameraFollow 等)仍读到真实 transform。
//
// 写入持久化在 ProjectSettings/MonoManager.asset,只要这里跑过一次就一直生效;每次脚本
// 重编译会再来一次幂等检查,如果意外被外部改回 0 也能自动纠回。
using UnityEditor;
using UnityEngine;

namespace LostWoods.Game.Editor
{
    [InitializeOnLoad]
    internal static class MmdScriptOrderSetup
    {
        private const int    TargetOrder     = 100;
        private const string TargetClassName = "MMD4MecanimBulletPhysicsImpl";

        static MmdScriptOrderSetup()
        {
            // delayCall 让 MonoImporter API 在编辑器完全初始化之后再调用,避免启动期间的边角问题
            EditorApplication.delayCall += Apply;
        }

        private static void Apply()
        {
            // 同名类可能存在多份(MMD4Mecanim 在 dll 内有 internal/public 两条命名空间分支),
            // 全部钉到目标 ExecutionOrder,避免实际场景挂载到的那份没被设到。
            int hits = 0;
            foreach (var script in MonoImporter.GetAllRuntimeMonoScripts())
            {
                var t = script.GetClass();
                if (t == null || t.Name != TargetClassName) continue;
                int cur = MonoImporter.GetExecutionOrder(script);
                if (cur != TargetOrder)
                {
                    MonoImporter.SetExecutionOrder(script, TargetOrder);
                    Debug.Log($"[MmdScriptOrderSetup] {t.FullName} ExecutionOrder: {cur} → {TargetOrder}");
                }
                hits++;
            }
            if (hits == 0)
                Debug.LogWarning($"[MmdScriptOrderSetup] MonoScript for {TargetClassName} not found");
        }
    }
}
