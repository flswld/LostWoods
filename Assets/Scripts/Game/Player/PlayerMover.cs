using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace LostWoods.Game
{
    public class PlayerMover : MonoBehaviour
    {
        public Joystick joystick;
        // 跑步速度
        public float RunSpeed = 3.0f;
        // 行走速度
        public float WalkSpeed = 1.5f;
        // 转身平滑时间(秒) — Mathf.SmoothDampAngle 大致到目标的时间。
        // 关键:不论 45° 还是 180° 偏角,完成时间都接近这个值(原神 PC 转身手感)。
        // 大角度差自动给高初速度,小角度差自动给低初速度,起步快收尾减速。
        public float TurnSmoothTime = 0.15f;
        private float _yawVelocity;     // SmoothDampAngle 内部状态(critically damped 的"当前角速度")
        // 跳跃速度
        public float JumpSpeed = 3.0f;
        // 跳跃时间
        public float JumpTime = 0.5f;
        // 重力
        public float G = 8.0f;
        private CharacterController charCtrl;
        private Animator anim;
        private Camera came;
        private bool isRun;
        private bool isJump;
        // 跳跃累计时间
        private float jumpTotalTime;
        private bool jumpInput = false;
        public void JumpInput()
        {
            jumpInput = true;
        }
        void Start()
        {
            charCtrl = GetComponent<CharacterController>();
            anim = GetComponent<Animator>();
            came = Camera.main;
            isRun = true;
            isJump = false;
            jumpTotalTime = 0.0f;
        }
        void Update()
        {
            // 玩家在 GmDialog/MpDialog 等输入框打字时,键盘所有物理按键都不应触发角色行为
            bool textInput = InputGuard.IsTextInputActive;

            // ---- 1) 收集输入 ----
            float horizontal = textInput ? 0f : Input.GetAxisRaw("Horizontal");
            float vertical   = textInput ? 0f : Input.GetAxisRaw("Vertical");
            // 屏幕摇杆。PC 上鼠标拖摇杆也能触发,这时覆盖键盘输入。
            // Android 上键盘恒为 0,永远会被这里覆盖。
            if (joystick != null && (Mathf.Abs(joystick.Horizontal) > 0.01f || Mathf.Abs(joystick.Vertical) > 0.01f))
            {
                horizontal = joystick.Horizontal;
                vertical   = joystick.Vertical;
            }

            // ---- 2) 算"世界空间目标方向" — 输入向量按摄像机水平朝向旋转
            // 关键:这个 worldDir 才是玩家"想去的方向",移动直接用它,不依赖 transform.forward。
            // 反向输入时角色立即沿世界空间反向走,身体朝向用 Slerp 在视觉上慢慢追上来。
            Vector3 worldDir = Vector3.zero;
            float magn = Mathf.Sqrt(horizontal * horizontal + vertical * vertical);
            if (magn > 0.001f)
            {
                float cameYaw = came != null ? came.transform.eulerAngles.y : 0f;
                worldDir = Quaternion.Euler(0f, cameYaw, 0f) * (new Vector3(horizontal, 0f, vertical) / magn);
            }

            // ---- 3) 角色朝向 — SmoothDampAngle: 大小角度都接近恒定时间到达
            if (worldDir.sqrMagnitude > 0.001f)
            {
                float currentY = transform.eulerAngles.y;
                float targetY  = Mathf.Atan2(worldDir.x, worldDir.z) * Mathf.Rad2Deg;
                float newY = Mathf.SmoothDampAngle(currentY, targetY, ref _yawVelocity, TurnSmoothTime);
                transform.rotation = Quaternion.Euler(0f, newY, 0f);
            }
            else
            {
                _yawVelocity = 0f;       // 没输入时清零,避免下次有输入瞬间有残留角速度
            }

            // ---- 4) 移动速度 + 同步 Animator Speed/Direction 参数 ----
            Vector3 moveFwdVct = Vector3.zero;
            if (worldDir.sqrMagnitude > 0.001f)
            {
                float moveSpeed = isRun ? RunSpeed : WalkSpeed;
                moveFwdVct = worldDir * moveSpeed * Time.deltaTime;
                if (anim != null)
                {
                    anim.SetFloat("Speed", isRun ? 0.9f : 0.3f);
                    // Direction: worldDir(玩家想去的方向)与当前 forward 的左右偏角,映射到 [-1, 1]。
                    // 转大弯时角色 forward 还没追上 worldDir,这个偏角让 BlendTree 混合 _L/_R 跑动画
                    // 显示出"转弯侧倾"的视觉效果。dampTime=0.1 让参数过渡平滑,避免数值跳变。
                    Vector3 fwdFlat = transform.forward; fwdFlat.y = 0f;
                    float targetDir = 0f;
                    if (fwdFlat.sqrMagnitude > 0.001f)
                    {
                        fwdFlat.Normalize();
                        float angle = Vector3.SignedAngle(fwdFlat, worldDir, Vector3.up);
                        targetDir = Mathf.Clamp(angle / 90f, -1f, 1f);
                    }
                    anim.SetFloat("Direction", targetDir, 0.1f, Time.deltaTime);
                }
            }
            else if (anim != null)
            {
                // 无输入时缓慢减速动画(原行为保留 — 0.1 衰减),Direction 也平滑回 0
                float animSpeed = Mathf.Max(0f, anim.GetFloat("Speed") - 0.1f);
                anim.SetFloat("Speed", animSpeed);
                anim.SetFloat("Direction", 0f, 0.1f, Time.deltaTime);
            }

            // ---- 5) 跳跃 + 重力 ----
            Vector3 moveHeightVct = Vector3.zero;
            if (anim != null) anim.SetBool("Jump", false);
            float jump = textInput ? 0f : Input.GetAxis("Jump");
            if (jump > 0f || jumpInput)
            {
                isJump = true;
                if (anim != null) anim.SetBool("Jump", true);
                jumpInput = false;
            }
            if (isJump)
            {
                if (jumpTotalTime < JumpTime)
                {
                    // 上升: 恒定 Y 速度
                    moveHeightVct = new Vector3(0f, JumpSpeed * Time.deltaTime, 0f);
                    jumpTotalTime += Time.deltaTime;
                }
                else
                {
                    // 下落: 重力,落地后清状态
                    moveHeightVct = new Vector3(0f, -G * Time.deltaTime, 0f);
                    if (charCtrl.isGrounded)
                    {
                        jumpTotalTime = 0f;
                        isJump = false;
                    }
                }
            }
            else
            {
                if (charCtrl.isGrounded)
                {
                    // 贴地力 — 防止下斜坡时 CC 反复 grounded/not-grounded 切换导致 Y 抖动
                    moveHeightVct = new Vector3(0f, -2f * Time.deltaTime, 0f);
                }
                else
                {
                    moveHeightVct = new Vector3(0f, -G * Time.deltaTime, 0f);
                }
            }
            charCtrl.Move(moveFwdVct + moveHeightVct);

            // ---- 6) 走/跑切换 ----
            if (!textInput && Input.GetKeyDown(KeyCode.LeftControl))
            {
                isRun = !isRun;
            }
        }
    }
}
