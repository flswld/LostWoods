using UnityEngine;

namespace LostWoods.Game
{
    // 路径和混合树参数属于预制体引用的控制器。协议中的移动意图可以跨过多个动画状态。
    internal sealed class AvatarAnimationState
    {
        private const string Root = "Base Layer.Root.";
        private const string Normal = Root + "HumanoidMove.NormalMove.";
        internal readonly int Hash;
        internal readonly int SupportHash;
        internal readonly int StrideParameter;

        private AvatarAnimationState(string path, bool stride = false, string supportPath = null)
        {
            Hash = Animator.StringToHash(path);
            if (supportPath != null) SupportHash = Animator.StringToHash(supportPath);
            if (stride) StrideParameter = Animator.StringToHash("@" + path.Substring(path.LastIndexOf('.') + 1));
        }

        private static AvatarAnimationState Move(string name, bool stride = true) => new AvatarAnimationState(Normal + "Move." + name, stride);
        private static AvatarAnimationState Air(string name, bool stride = false) => new AvatarAnimationState(Normal + "Air." + name, stride);
        private static AvatarAnimationState State(string name) => new AvatarAnimationState(Normal + name);
        private static AvatarAnimationState Weapon(string name) => new AvatarAnimationState(Root + "HumanoidMove.WeaponMove.MoveWeapon." + name);
        private static AvatarAnimationState Sit(string name) => new AvatarAnimationState(Root + "ActionSubs.Perform.Sit." + name,
            supportPath: Root + "SupportSubs.Perform.Sit." + name);

        internal static readonly AvatarAnimationState Idle = Move("Standby", false);
        internal static readonly AvatarAnimationState Walk = Move("Walk");
        internal static readonly AvatarAnimationState Run = Move("Run");
        internal static readonly AvatarAnimationState Sprint = Move("Sprint");
        internal static readonly AvatarAnimationState WalkToIdle = Move("WalkToIdle");
        internal static readonly AvatarAnimationState RunToIdle = Move("RunToIdle");
        internal static readonly AvatarAnimationState SprintToIdle = Move("SprintToIdle");
        internal static readonly AvatarAnimationState WalkToRun = Move("WalkToRun");
        internal static readonly AvatarAnimationState RunToWalk = Move("RunToWalk");
        internal static readonly AvatarAnimationState SprintStart = Move("SprintBS");
        internal static readonly AvatarAnimationState SprintToRun = Move("SprintToRun");

        internal static readonly AvatarAnimationState Jump = Air("Jump", true);
        internal static readonly AvatarAnimationState WalkJump = Air("JumpForWalk", true);
        internal static readonly AvatarAnimationState RunJump = Air("JumpForRun", true);
        internal static readonly AvatarAnimationState SprintJump = Air("JumpForSprint", true);
        internal static readonly AvatarAnimationState Drop = Air("DropDown");
        internal static readonly AvatarAnimationState Land = Move("Fall.FallOnGroundLit", false);
        internal static readonly AvatarAnimationState RunLand = Move("Fall.FallToGroundRun");
        internal static readonly AvatarAnimationState SprintLand = Move("Fall.FallToGroundSprint");

        internal static readonly AvatarAnimationState FlyStart = Air("FlyStart");
        internal static readonly AvatarAnimationState Fly = Air("Fly");
        internal static readonly AvatarAnimationState Swim = State("Swim.SwimMove");
        internal static readonly AvatarAnimationState SwimIdle = State("Swim.SwimIdle");
        internal static readonly AvatarAnimationState SwimDash = State("Swim.SwimDash");
        internal static readonly AvatarAnimationState SwimJump = State("SwimJump");
        internal static readonly AvatarAnimationState SwimDrop = State("SwimJumpDrop");
        internal static readonly AvatarAnimationState SwimLand = State("SwimJumpToWater");
        internal static readonly AvatarAnimationState Climb = State("Climb.ClimbMove1");
        internal static readonly AvatarAnimationState ClimbIdle = State("Climb.ClimbIdle");
        internal static readonly AvatarAnimationState ClimbJump = State("Climb.ClimbJump");
        internal static readonly AvatarAnimationState StartClimb = State("Standby2ClimbA");
        internal static readonly AvatarAnimationState FinishClimbEntry = State("Standby2ClimbB");
        internal static readonly AvatarAnimationState WallJump = Air("JumpOffWall");
        internal static readonly AvatarAnimationState UpWall = State("JumpUpWallForStandby");
        internal static readonly AvatarAnimationState Slip = State("Slip.SlipLit");
        internal static readonly AvatarAnimationState Stairs = State("Upstairs");
        internal static readonly AvatarAnimationState ArmedIdle = Weapon("StandbyWeapon");
        internal static readonly AvatarAnimationState PutAway = Weapon("StandbyPutaway");
        internal static readonly AvatarAnimationState FinishPutAway = Weapon("StandbyPutawayOver");
        internal static readonly AvatarAnimationState CrouchIdle = State("Crouch.CrouchIdle");
        internal static readonly AvatarAnimationState CrouchMove = State("Crouch.CrouchMove");
        internal static readonly AvatarAnimationState CrouchRoll = State("Crouch.CrouchRoll");
        internal static readonly AvatarAnimationState StandFromCrouch = State("Crouch.CrouchToStandby");
        internal static readonly AvatarAnimationState SitDown = Sit("SitDown");
        internal static readonly AvatarAnimationState SitLoop = Sit("SitLoop");
        internal static readonly AvatarAnimationState SitUp = Sit("SitUp");

        internal bool IsGait => this == Idle || this == Walk || this == Run || this == Sprint;
        internal AvatarAnimationState Takeoff => this == Run ? RunJump : this == Walk ? WalkJump : this == Sprint ? SprintJump : Jump;
        // 控制器没有步行落地片段，接地后从当前脚位接入步行循环。
        internal AvatarAnimationState Landing => this == Walk ? null : this == Run ? RunLand : this == Sprint ? SprintLand : Land;

        internal AvatarAnimationState TransitionTo(AvatarAnimationState to)
        {
            if (to == Idle)
            {
                if (this == Walk) return WalkToIdle;
                if (this == Run) return RunToIdle;
                if (this == Sprint) return SprintToIdle;
                if (this == ArmedIdle) return PutAway;
                if (this == SitLoop) return SitUp;
                if (this == CrouchIdle || this == CrouchMove) return StandFromCrouch;
            }
            if (this == Sprint && (to == Run || to == Walk)) return SprintToRun;
            if (this == Run && to == Walk) return RunToWalk;
            if ((this == Idle || this == Walk) && to == Run) return WalkToRun;
            if (IsGait && to == Sprint) return SprintStart;
            if (this == SwimDrop && (to == SwimIdle || to == Swim || to == SwimDash)) return SwimLand;
            if (to == Fly) return FlyStart;
            if (to == SitLoop) return SitDown;
            return null;
        }
    }
}
