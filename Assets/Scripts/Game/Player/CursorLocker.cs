// BigWorld 场景的鼠标 + 视角锁定控制器:
//   默认状态: 光标隐藏 + 锁在窗口中心 + 视角随鼠标转(MMO 沉浸视角)
//   按住左 Alt: 光标显示 + 可移出窗口 + 视角不转(可以点 UI 按钮)
//
// CameraFollow.RotateView 在转动前会检查 IsViewLocked,实现"按住 Alt 暂停转视角"。
// 跟随 MainUi 生命周期(MainUi.Start 自动 AddComponent),所以只在 BigWorld 场景生效;
// 切回 Login 场景后随 MainUi 一起销毁,OnDisable 会把光标恢复成可见。
//
// ⚠️ 移动平台直接跳过整个组件 — Cursor.lockState/visible 在 Android/iOS 上语义模糊,
// 实测会干扰 IDragHandler 的 OnDrag 路由,让屏幕摇杆按下后不跟手指拖动。
using UnityEngine;

namespace LostWoods.Game
{
    public sealed class CursorLocker : MonoBehaviour
    {
        // 视角是否锁定不动(true = CameraFollow 跳过这帧的 Mouse X/Y 旋转)
        public static bool IsViewLocked { get; private set; }

        // 用编译期宏判断 — 切到 Android Build Target 时 Editor 里也会跳过整个组件,
        // 相当于"在 Editor 里模拟 Android 行为"(光标不锁、Alt 不响应),方便排查移动端问题。
        private void OnEnable()
        {
#if UNITY_ANDROID || UNITY_IOS
            return;
#else
            ApplyHidden();
#endif
        }

        private void OnDisable()
        {
#if UNITY_ANDROID || UNITY_IOS
            return;
#else
            // 退场景或编辑器停止 Play 之前恢复光标可见,避免光标永久"消失"卡住
            Cursor.visible   = true;
            Cursor.lockState = CursorLockMode.None;
            IsViewLocked     = false;
#endif
        }

        private void Update()
        {
#if UNITY_ANDROID || UNITY_IOS
            return;
#else
            // 按住左 Alt 切到"自由光标"模式,松开恢复"沉浸视角"模式。
            // 用 GetKey(持续) 而不是 GetKeyDown(单次): 一直按住期间持续生效。
            bool altHeld = Input.GetKey(KeyCode.LeftAlt);
            if (altHeld && Cursor.lockState != CursorLockMode.None)
                ApplyVisible();
            else if (!altHeld && Cursor.lockState != CursorLockMode.Locked)
                ApplyHidden();
#endif
        }

        private static void ApplyHidden()
        {
            // Locked 模式:光标被锁在屏幕中心,Cursor.visible=false 让它隐形。
            // Locked 隐含"光标无法移出窗口",所以不需要再用 Confined。
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible   = false;
            IsViewLocked     = false;
        }

        private static void ApplyVisible()
        {
            // None 模式:光标完全自由,可以移出游戏窗口(用户能切到桌面、其他窗口)。
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible   = true;
            IsViewLocked     = true;
        }
    }
}
