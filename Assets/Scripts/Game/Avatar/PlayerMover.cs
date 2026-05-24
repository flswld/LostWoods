// 本地角色的移动 + 跳跃 + 朝向 + 走/跑切换控制器,绑在每个 Player_* prefab 根上。
//
// 输入源: WASD/方向键(PC) ∪ Variable Joystick(Android/PC 鼠标拖摇杆)。InputGuard
// 在打字时屏蔽键盘输入,但不影响摇杆 — 玩家在 GmDialog 输框里打字时 WASD 不会让角色乱走。
//
// 输出契约 — 这里只动两类东西:
//   1) transform: 通过 CharacterController.Move 走世界空间偏移,不直接 set position
//   2) Animator: Speed (Float, 0/0.3/0.9) + Direction (Float, ±1) + Jump/Falling (Bool)
//      Speed/Jump/Falling 跟 EntityView.ApplyMotionStateToAnimator 共用同一份契约 — 改一边
//      必须联动改另一边,否则本地动画跟远端同步会不一致。
//      Direction 只有本地角色驱动:转大弯时 worldDir 跟 transform.forward 的左右偏角
//      映射到 ±1,让 Locomotion BlendTree 混合 _L/_F/_R 跑动画做"转弯侧倾"。远端角色
//      被服务端 hard-set transform,没有连续转身阶段,Direction 默认 0(走 _F)即可。
//
// 跟 LocalAvatarMotionUploader 的协作: 这里只管驱动 transform/Animator,
// LocalAvatarMotionUploader 每 100ms 采样一次本地 transform/velocity 推断 MotionState
// 上行给服务端。两个组件之间没有直接依赖,通过 CharacterController.velocity 解耦。
//
// 启用/禁用语义: prefab 自带这个组件,但 EntityManager 创建 EntityView 时会按"本地/
// 远端"标志通过 .enabled = true/false 控制是否生效。HiddenToggle 也临时 disable 它
// (隐身期间真实角色不响应输入)。所以这个 Update 只对"当前激活的本地角色"跑。
using UnityEngine;
using LostWoods.Core;

namespace LostWoods.Game
{
    public class PlayerMover : MonoBehaviour
    {
        public Joystick joystick;
        // 跑步速度；角色 prefab 按 Run 的支撑脚速度和 humanScale 单独标定。
        public float RunSpeed = 5.6f;
        // 行走速度；角色 prefab 按 Walk 的支撑脚速度和 humanScale 单独标定。
        public float WalkSpeed = 1.0f;
        // 转身平滑时间(秒) — Mathf.SmoothDampAngle 大致到目标的时间。
        // 关键:不论 45° 还是 180° 偏角,完成时间都接近这个值(原神 PC 转身手感)。
        // 大角度差自动给高初速度,小角度差自动给低初速度,起步快收尾减速。
        public float TurnSmoothTime = 0.15f;
        private float _yawVelocity;     // SmoothDampAngle 内部状态(critically damped 的"当前角速度")
        // 平均上升速度，与 JumpTime 共同决定跳跃高度。
        public float JumpSpeed = 4.8f;
        // 到达最高点的时间。
        public float JumpTime = 0.25f;
        // 下落速度上限，沿用原有 G 的速度单位。
        public float G = 8.0f;
        private CharacterController charCtrl;
        private Animator anim;
        private Camera came;
        private bool isRun;
        private bool isJump;
        // 跳跃累计时间
        private float jumpTotalTime;
        private float jumpFallSpeed;
        // 起跳动作先用两帧蹬伸，再进入实际腾空；与正式 Flight 动画的入口对齐。
        private const float JumpPreparationDuration = 2f / 60f;
        private bool jumpInput = false;
        // 落地判定 hysteresis — CharacterController.isGrounded 在玩家走斜坡 / 移动中
        // 会高频在 true/false 之间切换,触发 stick force(-2) ↔ gravity(-G) 的 Y 速度
        // 切换,表现为肉眼可见的 Y 轴抖动(尤其是静态 mesh 的 Hidden 替身)。
        // 这里只对"非跳跃中"的 not-grounded 做几帧延迟,跳跃流程依然用原始 isGrounded。
        private int _airFrames;
        private const int kStickHysteresisFrames = 5;
        public void JumpInput()
        {
            jumpInput = true;
        }
        // 清掉跳跃相关的所有运行时状态。隐身切换时真身的 PlayerMover 被 .enabled=false 冻结,
        // 显身时如果不重置,残留的 isJump=true / jumpTotalTime 会让 mover 误以为还在跳跃上升期,
        // 表现为"再跳一下"。HiddenToggle.SetRealAvatarVisible 在恢复 mover 之前调用。
        public void ResetJumpState()
        {
            isJump        = false;
            jumpTotalTime = 0f;
            jumpFallSpeed = 0f;
            jumpInput     = false;
            _airFrames    = 0;
            if (anim != null)
            {
                anim.SetBool("Jump", false);
                anim.SetBool("Falling", false);
            }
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
            // 落地稳定化:走斜坡 / 移动中 isGrounded 会高频闪烁,导致 stick-force ↔ gravity
            // 切换造成 Y 抖动。这里给"非跳跃中的 not-grounded"加几帧延迟 — 跳跃流程
            // 依然使用 CharacterController.Move 返回的实际接地状态，
            // 这样真跳跃落地反应不被 hysteresis 影响。
            if (charCtrl.isGrounded) _airFrames = 0;
            else                     _airFrames++;
            bool effectiveGrounded = !isJump && (charCtrl.isGrounded || _airFrames < kStickHysteresisFrames);

            Vector3 moveHeightVct = Vector3.zero;
            float jump = textInput ? 0f : Input.GetAxis("Jump");
            if ((jump > 0f || jumpInput) && !isJump && charCtrl.isGrounded)
            {
                isJump = true;
                jumpTotalTime = -JumpPreparationDuration;
                jumpFallSpeed = 0f;
            }
            // 空中收到的一次性输入直接消费；按住键盘跳跃仍会在落地后再次起跳。
            jumpInput = false;
            float riseDuration = Mathf.Max(JumpTime, 0.0001f);
            if (isJump)
            {
                float jumpHeight = Mathf.Max(0f, JumpSpeed * JumpTime);
                float remainingTime = Time.deltaTime;
                if (jumpTotalTime < 0f)
                {
                    float preparationTime = Mathf.Min(remainingTime, -jumpTotalTime);
                    jumpTotalTime += preparationTime;
                    remainingTime -= preparationTime;
                    moveHeightVct.y = -2f * preparationTime;
                }
                if (remainingTime > 0f && jumpTotalTime < riseDuration)
                {
                    // 保持原有高度和到顶时间，用解析曲线的差值让上升速度平滑减到零。
                    float ascentTime = Mathf.Min(remainingTime, riseDuration - jumpTotalTime);
                    float start = jumpTotalTime / riseDuration;
                    jumpTotalTime = Mathf.Min(jumpTotalTime + ascentTime, riseDuration);
                    float end = jumpTotalTime / riseDuration;
                    moveHeightVct.y = jumpHeight * ((2f * end - end * end) - (2f * start - start * start));
                    remainingTime -= ascentTime;
                }
                if (remainingTime > 0f)
                {
                    // 跨过最高点的剩余帧时间用于下落；达到 G 后只积算匀速部分。
                    float acceleration = 2f * jumpHeight / (riseDuration * riseDuration);
                    float maxFallSpeed = Mathf.Max(0f, G);
                    float accelerateTime = acceleration > 0f
                        ? Mathf.Min(remainingTime, Mathf.Max(0f, maxFallSpeed - jumpFallSpeed) / acceleration)
                        : 0f;
                    moveHeightVct.y -= jumpFallSpeed * accelerateTime + 0.5f * acceleration * accelerateTime * accelerateTime;
                    jumpFallSpeed = Mathf.Min(maxFallSpeed, jumpFallSpeed + acceleration * accelerateTime);
                    moveHeightVct.y -= jumpFallSpeed * (remainingTime - accelerateTime);
                }
            }
            else
            {
                if (effectiveGrounded)
                {
                    // 贴地力 — 防止下斜坡/移动时 CC 反复 grounded/not-grounded 切换导致 Y 抖动
                    moveHeightVct = new Vector3(0f, -2f * Time.deltaTime, 0f);
                }
                else
                {
                    moveHeightVct = new Vector3(0f, -G * Time.deltaTime, 0f);
                }
            }
            CollisionFlags collisions = charCtrl.Move(moveFwdVct + moveHeightVct);
            if (isJump && moveHeightVct.y > 0f && (collisions & CollisionFlags.Above) != 0)
            {
                // 触顶立即结束上升，下一帧从零速度开始下落。
                jumpTotalTime = riseDuration;
                jumpFallSpeed = 0f;
            }
            if (isJump && jumpTotalTime > 0f && moveHeightVct.y <= 0f
                && (collisions & CollisionFlags.Below) != 0)
            {
                isJump = false;
                jumpTotalTime = 0f;
                jumpFallSpeed = 0f;
            }
            // Jump 表示实际跳跃过程，松开按键后仍保持空中动画，直到落地。
            if (anim != null)
            {
                anim.SetBool("Jump", isJump);
                anim.SetBool("Falling", isJump && jumpTotalTime >= riseDuration);
            }

            // ---- 6) 走/跑切换 ----
            if (!textInput && Input.GetKeyDown(KeyCode.LeftControl))
            {
                isRun = !isRun;
            }
        }
    }
}
