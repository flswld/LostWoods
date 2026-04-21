using UnityEngine;
using Proto;

namespace LostWoods.Net.Hk4e.SceneEntity
{
    // hk4e-go ships positions as (X, Y, Z) in meters and rotations as Euler degrees.
    public static class MotionConverter
    {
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

        // ---- outbound helpers (local avatar → server) ------------------------------------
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
