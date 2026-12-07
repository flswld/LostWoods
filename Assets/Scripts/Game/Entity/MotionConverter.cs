// hk4e MotionInfo 与 Unity Transform 类型之间的窄转换层。
//
// 服务端协议使用 Proto.Vector 表示位置/欧拉角,单位与 Unity 一致都是米和角度。
// 把这些转换集中在这里,可以避免 EntityManager / EntityView / LocalAvatarMotionUploader
// 各自散落一份坐标转换逻辑。
using UnityEngine;
using Proto;

namespace LostWoods.Game
{
    public static class MotionConverter
    {
        internal const float DefaultWalkThreshold = 0.1f;
        internal const float DefaultRunThreshold = 2f;

        internal static MotionState GroundGait(Vector3 velocity, PlayerMover mover, float walkThreshold = DefaultWalkThreshold,
            float runThreshold = DefaultRunThreshold)
        {
            float speed = new Vector2(velocity.x, velocity.z).magnitude;
            if (speed < walkThreshold) return MotionState.MotionStandby;
            if (speed < runThreshold) return MotionState.MotionWalk;
            return mover && speed >= mover.SprintThreshold ? MotionState.MotionDash : MotionState.MotionRun;
        }

        public static Vector3 ToUnityVector3(Proto.Vector v)
        {
            if (v == null) return Vector3.zero;
            return new Vector3(v.X, v.Y, v.Z);
        }

        public static Quaternion ToUnityRotation(Proto.Vector euler)
        {
            if (euler == null) return Quaternion.identity;
            return Quaternion.Euler(euler.X, euler.Y, euler.Z);
        }

        public static void ApplyTo(Transform t, MotionInfo motion)
        {
            if (t == null || motion == null) return;
            if (motion.Pos != null) t.position = ToUnityVector3(motion.Pos);
            if (motion.Rot != null) t.rotation = ToUnityRotation(motion.Rot);
        }

        // ---- 出站辅助方法(本地角色 → 服务端) ------------------------------------
        public static Proto.Vector FromUnityVector3(Vector3 v)
        {
            return new Proto.Vector { X = v.x, Y = v.y, Z = v.z };
        }

        public static Proto.Vector FromUnityEuler(Quaternion q)
        {
            var e = q.eulerAngles;
            return new Proto.Vector { X = e.x, Y = e.y, Z = e.z };
        }
    }
}
