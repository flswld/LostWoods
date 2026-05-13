// MMD4Mecanim Bullet 物理引擎在 LateUpdate 推进 cloth simulation 时,会读 MMD 角色
// GameObject 的 world transform 算骨骼位移 → 帧间速度差被当成惯性力施加给衣服 rigidbody。
// 角色快速移动时这个伪惯性极大,衣服头发剧烈抖动。
//
// 本组件配合兄弟组件 MmdLocalSpacePhysicsRestore + Editor 脚本 MmdScriptOrderSetup
// (一次性把 MMD4MecanimBulletPhysicsImpl 的 ExecutionOrder 改成 100),把 LateUpdate
// 期间物理那一瞬间的 transform 临时替身为 identity,让物理引擎以为角色永远在世界原点。
// 物理算完立刻恢复真实 transform,渲染时用真实位置 → 视觉上看不出来,且物理本地空间
// 模拟无伪惯性,衣服不抖,但仍然能响应骨骼动画(抬手、摆腰等动作衣服跟着飘)。
//
// LateUpdate ExecutionOrder 时序:
//   0   其他普通脚本(CameraFollow 等) 读真实 transform ✓
//   50  本组件 缓存 transform,设为 identity
//   100 MMD4MecanimBulletPhysicsImpl 跑物理 simulation,看到 identity ✓
//   150 MmdLocalSpacePhysicsRestore 恢复真实 transform
//   渲染  用真实 transform 渲染 ✓
//
// 用法: 由 EntityManager.SpawnOne 在创建 MMD 角色时自动 AddComponent,不需要在 prefab 上手动挂。
using UnityEngine;

namespace LostWoods.Game
{
    [DefaultExecutionOrder(50)]
    [DisallowMultipleComponent]
    public sealed class MmdLocalSpacePhysics : MonoBehaviour
    {
        // 帧内缓存的真实 transform,LateUpdate 期间从这里恢复。
        // internal 而不是 private — 让兄弟组件 MmdLocalSpacePhysicsRestore(同一程序集)
        // 能跨实例读到这个值;它的 LateUpdate(ExecutionOrder=150)从 _src.cachedPos/Rot
        // 把 transform 还原回真实位置。
        internal Vector3    cachedPos;
        internal Quaternion cachedRot;

        private void Awake()
        {
            // 自带兄弟,确保两端都到位
            if (GetComponent<MmdLocalSpacePhysicsRestore>() == null)
                gameObject.AddComponent<MmdLocalSpacePhysicsRestore>();
        }

        private void LateUpdate()
        {
            cachedPos = transform.position;
            cachedRot = transform.rotation;
            transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        }
    }

    [DefaultExecutionOrder(150)]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(MmdLocalSpacePhysics))]
    public sealed class MmdLocalSpacePhysicsRestore : MonoBehaviour
    {
        private MmdLocalSpacePhysics _src;

        private void Awake()
        {
            _src = GetComponent<MmdLocalSpacePhysics>();
        }

        private void LateUpdate()
        {
            transform.SetPositionAndRotation(_src.cachedPos, _src.cachedRot);
        }
    }
}
