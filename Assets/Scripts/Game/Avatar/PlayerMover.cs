// 本地角色的移动、跳跃、滑翔和朝向控制器，挂在 Player_* 预制体根节点上。
//
// 输入源: WASD/方向键(PC) ∪ Variable Joystick(Android/PC 鼠标拖摇杆)。InputGuard
// 在打字时屏蔽键盘输入,但不影响摇杆 — 玩家在 GmDialog 输框里打字时 WASD 不会让角色乱走。
//
// CharacterController 负责位移，本地和远端角色通过 AvatarAnimationDriver 切换动画状态。
//
// 动画和移动同步共用本帧的接地结果与实际速度，包括下台阶时的贴地位移。
//
// 启用/禁用语义: prefab 自带这个组件,但 EntityManager 创建 EntityView 时会按"本地/
// 远端"标志通过 .enabled = true/false 控制是否生效。HiddenToggle 也临时 disable 它
// (隐身期间真实角色不响应输入)。所以这个 Update 只对"当前激活的本地角色"跑。
using UnityEngine;
using Proto;
using LostWoods.Core;
using LostWoods.UI;

namespace LostWoods.Game
{
    public class PlayerMover : MonoBehaviour
    {
        private enum MovementMode { LedgeFall, Grounded, Jump, Glide, GlideFall }
        private enum SprintPhase { None, Burst, Sustained }
        private const float GroundStickSpeed = 2f;
        private const float SprintHoldTime = 0.20f;
        private const float SprintBurstTime = 0.48f;
        private const float SprintStopSmoothTime = 0.34f;
        private const float GlideVelocityTime = 0.20f;
        private const float FoldVelocityTime = 0.06f;
        private const float GlideTurnResponse = 0.085f;

        public Joystick joystick;
        // 世界空间跑步速度（米/秒）。
        public float RunSpeed = 5.6f;
        [SerializeField, Min(0.01f), Tooltip("普通地面跑步从静止加速的平滑时间（秒）。")]
        private float runStartSmoothTime = 0.21f;
        [SerializeField, Min(0.01f), Tooltip("普通地面跑步松开方向后的减速平滑时间（秒）。")]
        private float runStopSmoothTime = 0.095f;
        // 根据导入的跑步和冲刺循环步幅，按每个角色的跑速换算。
        private const float SprintSpeedMultiplier = 1.28f;
        private float SprintSpeed => RunSpeed * SprintSpeedMultiplier;
        internal float SprintThreshold => (RunSpeed + SprintSpeed) * 0.5f;
        // 世界空间行走速度（米/秒）。
        public float WalkSpeed = 1.0f;
        [Min(0f), Tooltip("地面朝向的时间常数（秒）。经过一个时间常数转过剩余角度的约 63%。")]
        public float TurnSmoothTime = 0.07f;
        [SerializeField, Min(1f), Tooltip("滑翔时身体的最大转身速度（度/秒）。")]
        private float glideTurnSpeed = 70f;
        private float _glideYawVelocity;
        // 平均上升速度，与 JumpTime 共同决定跳跃高度。
        public float JumpSpeed = 3f;
        // 到达最高点的时间。
        public float JumpTime = 0.25f;
        // 下落速度上限，沿用原有 G 的速度单位。
        public float G = 8.0f;
        [SerializeField, Min(0.1f), Tooltip("允许展开滑翔的最小脚底离地高度（米）。")]
        private float minimumGlideHeight = 1f;
        [SerializeField, Min(0.1f), Tooltip("滑翔时的下降速度（米/秒）。")]
        private float glideDescentSpeed = 1.2f;
        private CharacterController charCtrl;
        private SprintButton sprintButton;
        private AvatarAnimationDriver animationDriver;
        private Camera movementCamera;
        private bool isRun;
        private MovementMode mode;
        internal bool IsGliding => mode == MovementMode.Glide;
        internal bool IsGrounded => mode == MovementMode.Grounded;
        internal Vector3 Velocity { get; private set; }
        internal MotionState AirMotion => IsGliding ? MotionState.MotionFly :
            mode == MovementMode.Jump && ascentElapsed < RiseDuration ? MotionState.MotionJump : MotionState.MotionDrop;
        private float JumpHeight => Mathf.Max(0f, JumpSpeed * JumpTime);
        // 保留预制体的基础跳高，按起跳步态调整到顶和落地的时间。
        private float RiseDuration => Mathf.Max(JumpTime, 0.0001f) *
            (lastGroundGait == MotionState.MotionDash ? 1.22f : lastGroundGait == MotionState.MotionRun ? 1.08f : 1f);
        private Vector3 groundNormal;
        private Vector3 horizontalVelocity;
        private Vector3 groundRunVelocity;
        private Vector3 groundRunAcceleration;
        private float runStartTurnTime;
        private MotionState lastGroundGait = MotionState.MotionStandby;
        private SprintPhase sprintPhase;
        private float sprintElapsed;
        private Vector3 burstDirection;
        private bool brakingFromSprint;
        internal MotionState? GroundRunTransition => groundRunAcceleration != Vector3.zero ? lastGroundGait : (MotionState?)null;
        private float ascentElapsed;
        private float fallSpeed;
        private bool jumpInput;
        public void JumpInput()
        {
            jumpInput = true;
        }
        // 隐身切换时恢复待机，重新接管角色时丢弃上次操控留下的空中状态。
        public void ResetJumpState()
        {
            ResetMovement();
            animationDriver?.ResetToStandby();
        }

        private void OnDisable() => ResetMovement();

        private void ResetMovement()
        {
            mode          = MovementMode.LedgeFall;
            ascentElapsed = fallSpeed = 0f;
            jumpInput     = false;
            groundNormal = Velocity = Vector3.zero;
            horizontalVelocity = Vector3.zero;
            groundRunVelocity = groundRunAcceleration = Vector3.zero;
            runStartTurnTime = 0f;
            lastGroundGait = MotionState.MotionStandby;
            sprintPhase = SprintPhase.None;
            brakingFromSprint = false;
            _glideYawVelocity = 0f;
        }
        void Start()
        {
            charCtrl = GetComponent<CharacterController>();
            sprintButton = FindObjectOfType<SprintButton>(true);
            animationDriver = AvatarAnimationDriver.For(gameObject);
            movementCamera = Camera.main;
            isRun = true;
        }

        private bool TryGetSurfaceBelow(float footClearance, out RaycastHit nearest)
        {
            // 只在失去支撑或请求展开滑翔时探测，日常沿坡移动直接使用胶囊碰撞法线。
            var bounds = charCtrl.bounds;
            float distance = bounds.extents.y + footClearance;
            var ray = new Ray(bounds.center, Vector3.down);
            if (!Physics.Raycast(ray, out nearest, distance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                return false;
            if (!nearest.collider.transform.IsChildOf(transform)) return nearest.distance < distance;

            // 只有射线先碰到角色自己的碰撞体时，才需要筛选后面的地形。
            var hits = Physics.RaycastAll(ray, distance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            nearest = default;
            foreach (var hit in hits)
            {
                if (hit.distance >= distance || hit.collider.transform.IsChildOf(transform)) continue;
                nearest = hit;
                distance = hit.distance;
            }
            return nearest.collider != null;
        }

        private void HandleJumpInput(bool pressed)
        {
            if (!pressed) return;
            if (IsGrounded)
            {
                mode = MovementMode.Jump;
                ascentElapsed = fallSpeed = 0f;
            }
            else if (IsGliding)
            {
                // 收翼后只收掉已有的水平余速，方向输入不能继续给自由落体加速。
                mode = MovementMode.GlideFall;
                fallSpeed = Mathf.Min(glideDescentSpeed, Mathf.Max(0f, G));
            }
            else if (animationDriver && CanOpenGlider())
            {
                mode = MovementMode.Glide;
                sprintPhase = SprintPhase.None;
                _glideYawVelocity = 0f;
            }
        }

        private bool CanOpenGlider()
        {
            // 平地连点跳跃会经过跳跃最高点。普通起跳须超过自身跳高才算有足够落差。
            float clearance = minimumGlideHeight;
            if (mode == MovementMode.Jump)
                clearance = Mathf.Max(clearance, JumpHeight + charCtrl.skinWidth);
            return !TryGetSurfaceBelow(clearance, out _);
        }

        private Vector3 ReadMovementInput(bool textInput)
        {
            float x = textInput ? 0f : Input.GetAxisRaw("Horizontal");
            float z = textInput ? 0f : Input.GetAxisRaw("Vertical");
            if (joystick && (Mathf.Abs(joystick.Horizontal) > 0.01f || Mathf.Abs(joystick.Vertical) > 0.01f))
            {
                x = joystick.Horizontal;
                z = joystick.Vertical;
            }

            var input = new Vector3(x, 0f, z);
            if (input.sqrMagnitude <= 0.000001f) return Vector3.zero;
            float yaw = movementCamera ? movementCamera.transform.eulerAngles.y : 0f;
            return Quaternion.Euler(0f, yaw, 0f) * Vector3.ClampMagnitude(input, 1f);
        }

        private float JumpDisplacement(float dt)
        {
            float riseDuration = RiseDuration;
            float height = JumpHeight;
            float dy = 0f;
            if (ascentElapsed < riseDuration)
            {
                // 用解析曲线的高度差积分，跨过最高点的剩余时间交给下落段。
                float ascentTime = Mathf.Min(dt, riseDuration - ascentElapsed);
                float start = ascentElapsed / riseDuration;
                ascentElapsed = Mathf.Min(ascentElapsed + ascentTime, riseDuration);
                float end = ascentElapsed / riseDuration;
                dy = height * ((2f * end - end * end) - (2f * start - start * start));
                dt -= ascentTime;
            }
            return dt > 0f ? dy + FallDisplacement(dt, riseDuration) : dy;
        }

        private float FallDisplacement(float dt, float riseDuration)
        {
            float acceleration = 2f * JumpHeight / (riseDuration * riseDuration);
            float terminalSpeed = Mathf.Max(0f, G);
            float accelerateTime = acceleration > 0f
                ? Mathf.Min(dt, Mathf.Max(0f, terminalSpeed - fallSpeed) / acceleration) : 0f;
            float distance = fallSpeed * accelerateTime + 0.5f * acceleration * accelerateTime * accelerateTime;
            fallSpeed = Mathf.Min(terminalSpeed, fallSpeed + acceleration * accelerateTime);
            return -(distance + fallSpeed * (dt - accelerateTime));
        }

        private bool IsWalkable(Vector3 normal) =>
            normal.y > 0.001f && normal.y >= Mathf.Cos(charCtrl.slopeLimit * Mathf.Deg2Rad);

        private void OnControllerColliderHit(ControllerColliderHit hit)
        {
            // 胶囊可能同时碰到地面和墙，保留最朝上的接触面。
            if (hit.normal.y > groundNormal.y) groundNormal = hit.normal;
        }

        private CollisionFlags MoveCapsule(Vector3 displacement)
        {
            groundNormal = Vector3.zero;
            var flags = charCtrl.Move(displacement);
            if ((flags & CollisionFlags.Below) == 0 || !IsWalkable(groundNormal))
                groundNormal = Vector3.zero;
            return flags;
        }

        private void SnapToGround()
        {
            // 只跨过能作为台阶走下去的小落差；射线只用于找表面，接地仍以实际碰撞为准。
            if (!TryGetSurfaceBelow(charCtrl.stepOffset + charCtrl.skinWidth, out var hit) || !IsWalkable(hit.normal))
                return;
            float gap = Mathf.Max(0f, hit.distance - charCtrl.bounds.extents.y);
            var flags = MoveCapsule(Vector3.down * (gap + charCtrl.skinWidth));
            // 跨台阶时胶囊可能仍压在上一级的棱上，此时用脚下可走踏面的法线。
            if ((flags & CollisionFlags.Below) != 0 && groundNormal.y == 0f) groundNormal = hit.normal;
        }

        private MotionState ResolveGait(ref Vector3 input, bool sprintPressed, bool sprintHeld, float dt)
        {
            bool moving = input != Vector3.zero;
            if (IsGrounded && sprintPressed)
            {
                sprintPhase = SprintPhase.Burst;
                sprintElapsed = 0f;
                burstDirection = moving ? input.normalized : transform.forward;
            }
            if (sprintPhase == SprintPhase.Burst)
            {
                if (moving) burstDirection = input.normalized;
                if (sprintHeld && moving && sprintElapsed + dt >= SprintHoldTime)
                    sprintPhase = SprintPhase.Sustained;
                else if (sprintElapsed >= SprintBurstTime)
                    sprintPhase = SprintPhase.None;
                sprintElapsed += dt;
                if (sprintPhase == SprintPhase.Burst && !moving && IsGrounded) input = burstDirection;
            }
            if (sprintPhase == SprintPhase.Sustained && !moving) sprintPhase = SprintPhase.None;
            if (input == Vector3.zero) return MotionState.MotionStandby;
            if (sprintPhase != SprintPhase.None) return MotionState.MotionDash;
            return isRun ? MotionState.MotionRun : MotionState.MotionWalk;
        }

        private void UpdateGroundVelocity(Vector3 input, MotionState gait, float dt)
        {
            bool sprinting = gait == MotionState.MotionDash;
            bool running = gait == MotionState.MotionRun || sprinting;
            if (gait != MotionState.MotionStandby) brakingFromSprint = sprinting;
            bool hasRunMotion = groundRunVelocity != Vector3.zero || groundRunAcceleration != Vector3.zero;
            bool stoppingRun = gait == MotionState.MotionStandby && hasRunMotion;
            if (!running && !stoppingRun)
            {
                groundRunVelocity = groundRunAcceleration = Vector3.zero;
                horizontalVelocity = input.normalized * WalkSpeed;
                return;
            }

            // 速度在地面平面内连续变化。直角转弯保留部分惯性，反向时先减速再向另一侧起步。
            Vector3 start = hasRunMotion ? groundRunVelocity : horizontalVelocity;
            Vector3 target = input.normalized * (sprinting ? SprintSpeed : RunSpeed);
            if (Vector3.Dot(target - start, groundRunAcceleration) < 0f) groundRunAcceleration = Vector3.zero;
            bool reversing = Vector3.Dot(start, target) < 0f;
            // 从站定向身后起步时先转身。额外起步时间只按初始朝向取一次，与镜头朝向无关。
            if (gait == MotionState.MotionRun && lastGroundGait == MotionState.MotionStandby)
                runStartTurnTime = 0.12f * Mathf.Max(0f, -Vector3.Dot(transform.forward, input.normalized));
            else if (!running || reversing || (target - start).sqrMagnitude < 0.01f * RunSpeed * RunSpeed)
                runStartTurnTime = 0f;
            float smoothTime = runStartSmoothTime + runStartTurnTime;
            if (sprinting) smoothTime = 0.09f;
            else if (!running) smoothTime = brakingFromSprint ? SprintStopSmoothTime : runStopSmoothTime;
            else if (reversing) smoothTime = 0.10f;
            float tau = 0.5f * Mathf.Max(0.01f, smoothTime);
            Vector3 slope = groundRunAcceleration + (start - target) / tau;
            float decay = Mathf.Exp(-dt / tau);
            groundRunVelocity = target + (start - target + slope * dt) * decay;
            groundRunAcceleration = (groundRunAcceleration - slope * dt / tau) * decay;
            // 积分本帧的速度曲线，使不同帧率下的步幅和刹停距离一致。
            Vector3 displacement = target * dt + tau * (start - groundRunVelocity) + slope * tau * tau * (1f - decay);
            horizontalVelocity = displacement / dt;
            if ((groundRunVelocity - target).sqrMagnitude < 0.005f * 0.005f)
            {
                groundRunVelocity = target;
                groundRunAcceleration = Vector3.zero;
            }
        }

        private Vector3 EaseAirVelocity(Vector3 target, float response, float dt)
        {
            Vector3 previous = horizontalVelocity;
            float fraction = 1f - Mathf.Exp(-dt / response);
            horizontalVelocity += (target - previous) * fraction;
            if ((horizontalVelocity - target).sqrMagnitude < 0.000025f) horizontalVelocity = target;
            return target * dt + (previous - target) * (response * fraction);
        }

        private Vector3 GetDisplacement(Vector3 input, float dt)
        {
            switch (mode)
            {
                case MovementMode.Grounded:
                    // 保留水平跑速，沿接触面补出竖直分量，再用少量下压力维持接触。
                    float slopeSpeed = -Vector3.Dot(horizontalVelocity, groundNormal) / groundNormal.y;
                    return (horizontalVelocity + Vector3.up * (slopeSpeed - GroundStickSpeed)) * dt;
                case MovementMode.Jump:
                    return horizontalVelocity * dt + Vector3.up * JumpDisplacement(dt);
                case MovementMode.Glide:
                    return EaseAirVelocity(input * RunSpeed, GlideVelocityTime, dt) + Vector3.down * (glideDescentSpeed * dt);
                case MovementMode.GlideFall:
                    return EaseAirVelocity(Vector3.zero, FoldVelocityTime, dt) + Vector3.up * FallDisplacement(dt, RiseDuration);
                default:
                    return (horizontalVelocity + Vector3.down * G) * dt;
            }
        }

        private void MoveCharacter(Vector3 input, float dt)
        {
            var start = transform.position;
            Vector3 step = GetDisplacement(input, dt);
            var flags = MoveCapsule(step);
            if (IsGrounded)
            {
                if (groundNormal.y == 0f) SnapToGround();
                if (groundNormal.y == 0f) mode = MovementMode.LedgeFall;
            }
            else if (mode == MovementMode.Jump && step.y > 0f && (flags & CollisionFlags.Above) != 0)
            {
                ascentElapsed = RiseDuration;
                fallSpeed = 0f;
            }
            else if (step.y <= 0f && groundNormal.y > 0f)
            {
                mode = MovementMode.Grounded;
                ascentElapsed = fallSpeed = 0f;
            }
            Velocity = (transform.position - start) / dt;
        }

        private void UpdateFacing(Vector3 input, float dt)
        {
            if (input == Vector3.zero || (!IsGrounded && !IsGliding))
            {
                _glideYawVelocity = 0f;
                return;
            }
            float targetYaw = Mathf.Atan2(input.x, input.z) * Mathf.Rad2Deg;
            float current = transform.eulerAngles.y;
            float yaw;
            if (IsGliding)
            {
                float delta = Mathf.DeltaAngle(current, targetYaw);
                float rate = Mathf.Sign(delta) * glideTurnSpeed;
                float fraction = 1f - Mathf.Exp(-dt / GlideTurnResponse);
                float step = rate * dt + (_glideYawVelocity - rate) * GlideTurnResponse * fraction;
                _glideYawVelocity += (rate - _glideYawVelocity) * fraction;
                bool reached = Mathf.Abs(delta) < 0.001f || (delta * step > 0f && Mathf.Abs(step) >= Mathf.Abs(delta));
                yaw = reached ? targetYaw : current + step;
                if (reached) _glideYawVelocity = 0f;
            }
            else
            {
                _glideYawVelocity = 0f;
                // 沿最短弧马上开始转身。恰好反向统一取负半圈，连续换键不会继承上次的角速度。
                float delta = Mathf.Repeat(targetYaw - current + 180f, 360f) - 180f;
                float fraction = TurnSmoothTime > 0f ? 1f - Mathf.Exp(-dt / TurnSmoothTime) : 1f;
                yaw = current + delta * fraction;
            }
            transform.rotation = Quaternion.Euler(0f, yaw, 0f);
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;
            bool textInput = InputGuard.IsTextInputActive;
            var input = ReadMovementInput(textInput);
            bool touchSprint = sprintButton && sprintButton.ConsumePress();
            bool sprintPressed = touchSprint || (!textInput && Input.GetKeyDown(KeyCode.LeftShift));
            bool sprintHeld = (sprintButton && sprintButton.IsHeld) || (!textInput && Input.GetKey(KeyCode.LeftShift));
            bool jumpPressed = jumpInput || (!textInput && Input.GetButtonDown("Jump"));
            jumpInput = false;
            if (textInput && input == Vector3.zero && !touchSprint)
            {
                sprintPhase = SprintPhase.None;
                if (IsGrounded) horizontalVelocity = groundRunVelocity = groundRunAcceleration = Vector3.zero;
            }
            TickMovement(input, sprintPressed, sprintHeld, jumpPressed, dt);
            if (!textInput && Input.GetKeyDown(KeyCode.LeftControl)) isRun = !isRun;
        }

        private void TickMovement(Vector3 input, bool sprintPressed, bool sprintHeld, bool jumpPressed, float dt)
        {
            var gait = ResolveGait(ref input, sprintPressed, sprintHeld, dt);

            // 地面输入在起跳前采样；普通跳跃和走出悬崖后都保留最后的水平速度。
            if (IsGrounded)
            {
                UpdateGroundVelocity(input, gait, dt);
                lastGroundGait = gait;
            }
            else
            {
                groundRunVelocity = groundRunAcceleration = Vector3.zero;
            }
            HandleJumpInput(jumpPressed);
            MoveCharacter(input, dt);
            UpdateFacing(input, dt);
            animationDriver?.SetMotion(IsGrounded ? gait : AirMotion, transform.InverseTransformDirection(Velocity),
                IsGrounded ? gait : lastGroundGait);
        }
    }
}
