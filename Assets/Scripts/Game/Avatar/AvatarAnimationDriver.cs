using System.Collections.Generic;
using Proto;
using UnityEngine;
using static LostWoods.Game.AvatarAnimationState;

namespace LostWoods.Game
{
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(10)] // 在移动和网络快照更新后采样本帧的混合参数。
    public sealed class AvatarAnimationDriver : MonoBehaviour
    {
        private const float CrossFadeSeconds = 0.08f;
        private const float GlideBankDampSeconds = 0.18f;
        private static readonly int Slope = Animator.StringToHash("Cline");
        private static readonly int PoseHorizontal = Animator.StringToHash("ClimbHor");
        private static readonly int PoseVertical = Animator.StringToHash("ClimbVer");
        private static readonly int ClimbHorizontal = Animator.StringToHash("ClimbHorMove1");
        private static readonly int ClimbVertical = Animator.StringToHash("ClimbVerMove1");
        private static readonly int ClimbJumpAngle = Animator.StringToHash("ClimbJumpAngle");
        private static readonly int ClimbJumpSub = Animator.StringToHash("ClimbJumpSub");
        private static readonly int SwimDirection = Animator.StringToHash("SwimPose");

        private Animator animator;
        private PlayerMover mover;
        private RuntimeAnimatorController controller;
        private Avatar avatar;
        private bool useSupportActions;
        private Transform leftFoot, rightFoot;
        private readonly Dictionary<int, float> leftFootBranches = new Dictionary<int, float>();
        private MotionState requested;
        private MotionState? groundIntent;
        private Vector3? velocity;
        private bool motionChanged;
        private AvatarAnimationState lastGait, destination, playing;
        private bool observed;

        public static AvatarAnimationDriver For(GameObject root)
        {
            if (root == null || !root.TryGetComponent<Animator>(out var target) || !target.runtimeAnimatorController)
                return null;
            return root.TryGetComponent<AvatarAnimationDriver>(out var driver)
                ? driver : root.AddComponent<AvatarAnimationDriver>();
        }

        private void Awake()
        {
            animator = GetComponent<Animator>();
            mover = GetComponent<PlayerMover>();
        }
        private void OnEnable() => ResetToStandby();

        public void ResetToStandby()
        {
            requested = MotionState.MotionStandby;
            groundIntent = null;
            velocity = null;
            ClearPlayback();
        }

        private void ClearPlayback()
        {
            playing = destination = null;
            lastGait = Idle;
            motionChanged = true;
        }

        // localVelocity 是角色朝向空间的物理速度。远端缺字段时保留该运动的默认姿势。
        public void SetMotion(MotionState motion, Vector3? localVelocity = null, MotionState? groundMotion = null)
        {
            if (motion == MotionState.MotionNone || motion == MotionState.MotionNotify || motion == MotionState.MotionLandSpeed ||
                motion == MotionState.MotionMoveFailAck || motion == MotionState.MotionForceSetPos ||
                motion == MotionState.MotionAirCompensation) return;
            velocity = localVelocity;
            groundIntent = groundMotion;
            if (motion == requested) return;
            requested = motion;
            motionChanged = true;
            // 保留同一帧内先后收到的起跳、落地等状态边沿。
            ApplyPendingMotion();
        }

        internal void SetSnapshotMotion(MotionInfo motion, Quaternion facing)
        {
            Vector3? worldVelocity = motion.Speed == null ? (Vector3?)null : MotionConverter.ToUnityVector3(motion.Speed);
            MotionState? ground = null;
            if (worldVelocity.HasValue && (motion.State == MotionState.MotionJump || motion.State == MotionState.MotionFallOnGround))
            {
                ground = MotionConverter.GroundGait(worldVelocity.Value, mover);
                // 没有角色速度配置时，沿用快照中最近一次明确的冲刺步态。
                if (!mover && ground == MotionState.MotionRun && lastGait == Sprint) ground = MotionState.MotionDash;
            }
            SetMotion(motion.State, Quaternion.Inverse(facing) * worldVelocity, ground);
        }

        private void Update()
        {
            if (!ApplyPendingMotion()) return;
            UpdateBlend();
            if (playing == destination || !PlaybackFinished()) return;

            if (playing == StartClimb && Has(FinishClimbEntry)) Play(FinishClimbEntry);
            else if (playing == PutAway && Has(FinishPutAway)) Play(FinishPutAway);
            else if (playing == SprintToRun && destination == Walk && Has(RunToWalk)) Play(RunToWalk);
            else Play(destination);
        }

        private bool ApplyPendingMotion()
        {
            if (!animator || !animator.isActiveAndEnabled || !animator.isInitialized)
            {
                controller = null;
                return false;
            }
            if (controller != animator.runtimeAnimatorController || avatar != animator.avatar)
            {
                controller = animator.runtimeAnimatorController;
                avatar = animator.avatar;
                ClearPlayback();
                useSupportActions = controller && !animator.HasState(0, SitLoop.Hash);
                leftFootBranches.Clear();
                foreach (var parameter in animator.parameters)
                    if (parameter.type == AnimatorControllerParameterType.Float && parameter.name.StartsWith("@"))
                        leftFootBranches[parameter.nameHash] = parameter.defaultFloat;
                leftFoot = animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.LeftFoot) : null;
                rightFoot = animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.RightFoot) : null;
            }
            if (controller == null) return false;
            if (motionChanged)
            {
                motionChanged = false;
                ApplyMotion();
            }
            return true;
        }

        private static AvatarAnimationState Gait(MotionState motion)
        {
            switch (motion)
            {
                case MotionState.MotionStandby:
                case MotionState.MotionDangerStandby: return Idle;
                case MotionState.MotionWalk:
                case MotionState.MotionDangerWalk:
                case MotionState.MotionStandbyMove:
                case MotionState.MotionDangerStandbyMove: return Walk;
                case MotionState.MotionRun:
                case MotionState.MotionDangerRun: return Run;
                case MotionState.MotionDash:
                case MotionState.MotionDangerDash:
                case MotionState.MotionDashBeforeShake: return Sprint;
                default: return null;
            }
        }

        private void ApplyMotion()
        {
            var gait = Gait(requested);
            if (gait != null || requested == MotionState.MotionFallOnGround)
            {
                var ground = gait ?? Gait(groundIntent.GetValueOrDefault()) ?? lastGait;
                bool touchdown = requested == MotionState.MotionFallOnGround || destination == Drop || destination == Fly || destination == SwimDrop;
                lastGait = ground;
                if (touchdown)
                {
                    // 重复的接地包可能晚于地面意图，已经在落地时沿用同一段恢复动作。
                    if (destination != ground || playing != ground.Landing)
                        Begin(ground, ground.Landing);
                }
                else Route(ground);
                return;
            }

            switch (requested)
            {
                case MotionState.MotionReset:
                    ClearPlayback();
                    motionChanged = false;
                    Begin(Idle);
                    break;
                case MotionState.MotionJump:
                    lastGait = Gait(groundIntent.GetValueOrDefault()) ?? lastGait;
                    Begin(Drop, lastGait.Takeoff);
                    break;
                case MotionState.MotionDrop:
                    if (destination != SwimDrop) Route(Drop);
                    break;
                case MotionState.MotionJumpOffWall: Begin(Drop, WallJump); break;
                case MotionState.MotionFlyIdle:
                case MotionState.MotionFlySlow:
                case MotionState.MotionFlyFast:
                case MotionState.MotionFly:
                case MotionState.MotionPoweredFly: Route(Fly); break;
                case MotionState.MotionFight: Route(ArmedIdle); break;
                case MotionState.MotionStandbyToClimb: Begin(ClimbIdle, StartClimb); break;
                case MotionState.MotionClimb: break; // 攀爬的静止与移动由连续速度区分。
                case MotionState.MotionClimbJump:
                    var v = velocity.GetValueOrDefault();
                    float angle = Mathf.Atan2(v.x, Mathf.Max(0f, v.y)) / Mathf.PI + 0.5f;
                    animator.SetFloat(ClimbJumpAngle, angle);
                    animator.SetFloat(ClimbJumpSub, angle < 0.5f ? 0f : 1f);
                    Begin(ClimbIdle, ClimbJump);
                    break;
                case MotionState.MotionJumpUpWallForStandby: Begin(Idle, UpWall); break;
                case MotionState.MotionSlip: Route(Slip); break;
                case MotionState.MotionGoUpstairs: Begin(lastGait, Stairs); break;
                case MotionState.MotionSwimMove: Route(Swim); break;
                case MotionState.MotionSwimIdle: Route(SwimIdle); break;
                case MotionState.MotionSwimDash: Route(SwimDash); break;
                case MotionState.MotionSwimJump: Begin(SwimDrop, SwimJump); break;
                case MotionState.MotionCrouchIdle: Route(Has(CrouchIdle) ? CrouchIdle : Idle); break;
                case MotionState.MotionCrouchMove: Route(Has(CrouchMove) ? CrouchMove : Walk); break;
                case MotionState.MotionCrouchRoll: Begin(Has(CrouchIdle) ? CrouchIdle : Idle, CrouchRoll); break;
                case MotionState.MotionSitIdle: Route(SitLoop); break;
                default: Route(Idle); break;
            }
        }

        private void Route(AvatarAnimationState target)
        {
            if (destination == target) return;
            // 收步未完成又开始移动时，直接从当前姿势接回循环。
            bool resume = playing == WalkToIdle || playing == RunToIdle || playing == SprintToIdle;
            var entry = (destination ?? Idle).TransitionTo(target);
            if (destination == null && target.IsGait) entry = null;
            Begin(target, resume && target.IsGait ? null : entry);
        }

        private int StateHash(AvatarAnimationState state) => useSupportActions && state.SupportHash != 0 ? state.SupportHash : state.Hash;
        private bool Has(AvatarAnimationState state) => animator.HasState(0, StateHash(state));

        private void Begin(AvatarAnimationState target, AvatarAnimationState entry = null)
        {
            destination = Has(target) ? target : Idle;
            if (entry != null && Has(entry)) Play(entry);
            else if (destination != playing) Play(destination);
        }

        private bool PlaybackFinished()
        {
            var current = animator.GetCurrentAnimatorStateInfo(0);
            if (animator.IsInTransition(0))
            {
                var next = animator.GetNextAnimatorStateInfo(0);
                if (next.fullPathHash == StateHash(playing)) current = next;
                else if (current.fullPathHash == StateHash(playing) && next.fullPathHash == StateHash(destination))
                {
                    // 坐下和攀爬收尾等状态自带退出边，由控制器完成混合。
                    playing = destination;
                    return false;
                }
            }
            if (current.fullPathHash != StateHash(playing))
            {
                if (current.fullPathHash == StateHash(destination) && observed) playing = destination;
                return observed && playing != destination;
            }
            observed = true;
            return current.normalizedTime >= 1f;
        }

        private void Play(AvatarAnimationState state)
        {
            if (leftFoot && rightFoot && leftFootBranches.TryGetValue(state.StrideParameter, out float leftBranch))
            {
                bool leftAhead = Vector3.Dot(leftFoot.position - rightFoot.position, transform.forward) > 0f;
                animator.SetFloat(state.StrideParameter, leftAhead ? leftBranch : 1f - leftBranch);
            }
            if (playing == null) animator.Play(StateHash(state), 0, 0f);
            else animator.CrossFadeInFixedTime(StateHash(state), CrossFadeSeconds, 0, 0f);
            playing = state;
            observed = false;
        }

        private void UpdateBlend()
        {
            var v = velocity.GetValueOrDefault();
            if (requested == MotionState.MotionClimb)
            {
                var direction = velocity.HasValue ? new Vector2(v.x, v.y) : Vector2.up;
                var target = direction.sqrMagnitude < 0.0025f ? ClimbIdle : Climb;
                if (playing == StartClimb || playing == FinishClimbEntry) destination = target;
                else Route(target);
                direction.Normalize();
                animator.SetFloat(ClimbHorizontal, direction.x);
                animator.SetFloat(ClimbVertical, direction.y);
            }
            if (destination == Walk || destination == Run)
            {
                float horizontal = new Vector2(v.x, v.z).magnitude;
                float slope = horizontal > 0.05f ? Mathf.Atan2(v.y, horizontal) * Mathf.Rad2Deg / 60f : 0f;
                animator.SetFloat(Slope, Mathf.Clamp(slope, -1f, 1f), 0.1f, Time.deltaTime);
            }
            else if (destination == Fly)
            {
                float pitch = requested == MotionState.MotionFlySlow ? -1f :
                    requested == MotionState.MotionFlyFast || requested == MotionState.MotionPoweredFly ? 1f : 0f;
                animator.SetFloat(PoseVertical, pitch);
                // 快速换向或松手时，让身体从当前侧倾姿势平滑过渡。
                animator.SetFloat(PoseHorizontal, v.normalized.x, GlideBankDampSeconds, Time.deltaTime);
            }
            else if (destination == ClimbIdle)
            {
                animator.SetFloat(PoseHorizontal, 0f);
                animator.SetFloat(PoseVertical, 1f);
            }
            else if (destination == Swim || destination == SwimDash)
                animator.SetFloat(SwimDirection, v.normalized.x);
        }
    }
}
