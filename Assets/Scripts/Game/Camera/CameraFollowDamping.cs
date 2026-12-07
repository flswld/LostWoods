using UnityEngine;

namespace LostWoods.Game
{
    // 在镜头坐标中分配跟随位移，跨帧以世界坐标保存滞后量。
    public sealed class CameraFollowDamping
    {
        private const float TeleportDistance = 8f;
        private Vector3 _previousTarget;
        private const float SlowLagShare = 0.94f;
        private const float FastTimeRatio = 0.07f;
        private Vector3 _slowLag;
        private Vector3 _fastLag;
        private bool _hasTarget;

        public void Reset(Vector3 target)
        {
            _previousTarget = target;
            _slowLag = _fastLag = Vector3.zero;
            _hasTarget = true;
        }

        public Vector3 Follow(Vector3 target, Quaternion rotation, float dt, float smoothTime,
            float maxSideLag, float maxDepthLag, float sideTimeScale = 1f,
            float downRoom = float.PositiveInfinity, float downRoomPerDepth = 0f)
        {
            Vector3 movement = target - _previousTarget;
            if (!_hasTarget || smoothTime <= 0f || movement.sqrMagnitude > TeleportDistance * TeleportDistance)
            {
                Reset(target);
                return target;
            }
            if (dt <= 0f) return _previousTarget - _slowLag - _fastLag;
            _previousTarget = target;

            Quaternion inverse = Quaternion.Inverse(rotation);
            Vector3 velocity = inverse * movement / dt;
            Vector3 slow = inverse * _slowLag;
            Vector3 fast = inverse * _fastLag;
            // 仰视时下落也会向镜头靠近。先保证脚底所在的深度，再分配能留给垂直滞后的余量。
            bool descending = movement.y < 0f;
            float minDepthLag = -maxDepthLag;
            if (descending && downRoomPerDepth > 0f)
                minDepthLag = Mathf.Max(minDepthLag, -Mathf.Max(0f, downRoom) / downRoomPerDepth);
            FollowAxis(velocity.x, dt, smoothTime * Mathf.Max(0.01f, sideTimeScale), -maxSideLag, maxSideLag, ref slow.x, ref fast.x);
            FollowAxis(velocity.z, dt, smoothTime, minDepthLag, maxDepthLag, ref slow.z, ref fast.z);
            float maxDownLag = descending ? Mathf.Max(0f, downRoom + downRoomPerDepth * (slow.z + fast.z)) : float.PositiveInfinity;
            FollowAxis(velocity.y, dt, smoothTime, -maxDownLag, float.PositiveInfinity, ref slow.y, ref fast.y);
            _slowLag = rotation * slow;
            _fastLag = rotation * fast;
            return target - _slowLag - _fastLag;
        }

        private static void FollowAxis(float speed, float dt, float time, float minLag, float maxLag, ref float slow, ref float fast)
        {
            // 同时限制旧偏移与目标偏移，转镜和缩放后第一帧也符合新构图。
            float slowMin = minLag * SlowLagShare;
            float slowMax = maxLag * SlowLagShare;
            float slowGoal = Mathf.Clamp(speed * time, slowMin, slowMax);
            slow = Mathf.Lerp(slowGoal, Mathf.Clamp(slow, slowMin, slowMax), Mathf.Exp(-dt / time));
            float fastTime = time * FastTimeRatio;
            float fastMin = minLag * (1f - SlowLagShare);
            float fastMax = maxLag * (1f - SlowLagShare);
            float fastGoal = Mathf.Clamp((speed - slowGoal / time) * fastTime, fastMin, fastMax);
            fast = Mathf.Lerp(fastGoal, Mathf.Clamp(fast, fastMin, fastMax), Mathf.Exp(-dt / fastTime));
        }
    }
}
