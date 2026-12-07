using UnityEngine;

namespace LostWoods.Game
{
    [RequireComponent(typeof(Camera))]
    public class CameraFollow : MonoBehaviour
    {
        [Header("初始构图")]
        [SerializeField, Min(0.1f)] private float initialBackDistance = 2.77f;
        [SerializeField, Tooltip("初始镜头相对角色脚下的高度（米）。")] private float initialHeight = 1.67f;
        [SerializeField, Range(-70f, 70f)] private float initialPitch = 9.5f;

        [Header("角色跟随")]
        public float CharaHeight = 1f;
        [Min(0f), Tooltip("角色跟随的阻尼时间常数（秒）。起停的可见时长还取决于角色加减速和当前构图。")]
        public float FollowSmoothTime = 0.22f;
        [SerializeField, Range(0.1f, 1f), Tooltip("横移跟随时间相对于纵向跟随时间的比例。")]
        private float sideFollowTimeScale = 0.32f;
        [Range(0f, 0.5f), Tooltip("横向偏移上限，占整个画面宽度的比例。")]
        public float MaxHorizontalScreenOffset = 0.065f;
        [Range(0f, 0.5f), Tooltip("前后距离偏差上限，占当前缩放下角色基准深度的比例。")]
        public float MaxRelativeDepthOffset = 0.26f;
        [SerializeField, Range(0f, 0.5f), Tooltip("下落跟随时，脚底到画面下沿的预留比例。")]
        private float minimumFootScreenMargin = 0.08f;

        [Header("视角旋转")]
        public float RotateSpeed = 1.15f;
        public float VerticalRotateSpeed = 0.25f;
        [SerializeField, Tooltip("触屏拖动的水平与垂直灵敏度。")]
        private Vector2 touchRotateSpeed = new Vector2(2f, 1f);
        [Min(0f), Tooltip("手动转镜的时间常数（秒）。")] public float RotationSmoothTime = 0.062f;
        private const float StrafeYawResponse = 0.08f;
        [SerializeField, Min(0f), Tooltip("地面以普通跑速横移时，镜头向跑动侧转过的角度（度/秒）。")]
        private float groundStrafeYawSpeed = 14f;

        [Header("视角缩放")]
        public float ScrollSpeed = 1f;
        [Min(0f)] public float ScrollSmoothTime = 0.1f;
        [Min(0f)] public float ZoomSmoothTime = 0.25f;
        [SerializeField] private RectTransform sprintButtonRect;

        private const float MinDistance = 0.9f;
        private readonly CameraFollowDamping _follow = new CameraFollowDamping();
        private Camera _camera;
        private EntityManager _entities;
        private Transform _player;
        private PlayerMover _lastAirborneMover;
        private TouchInputHelper _input;

        private Vector3 _localBoomDirection;
        private float _yaw;
        private float _pitch;
        private Vector2 _pendingLook;
        private float _strafeYawRate;

        private float _preferredDistance;
        private float _distance;
        private float _zoomVelocity;
        private float _zoomMultiplier = 1f;
        private bool _manualZoom;
        private float TargetDistance => Mathf.Max(MinDistance, _preferredDistance * _zoomMultiplier);
        private Vector3 TargetCenter => _player.position + Vector3.up * CharaHeight;

        private bool AllowsCameraTouch(Vector2 point) =>
            (point.x >= Screen.width / 3f || point.y >= Screen.height / 2f) &&
            !(sprintButtonRect && sprintButtonRect.gameObject.activeInHierarchy &&
              RectTransformUtility.RectangleContainsScreenPoint(sprintButtonRect, point));

        private void OnEnable()
        {
            _camera = GetComponent<Camera>();
            if (_input == null) _input = new TouchInputHelper(AllowsCameraTouch);
            if (!_entities) _entities = FindObjectOfType<EntityManager>();
            if (_entities)
            {
                // 地图打开期间也要接收换人通知；重新启用或脚本热重载时恢复订阅。
                _entities.OnLocalAvatarSpawned -= OnLocalSpawned;
                _entities.OnLocalAvatarDespawning -= OnLocalDespawning;
                _entities.OnLocalAvatarSpawned += OnLocalSpawned;
                _entities.OnLocalAvatarDespawning += OnLocalDespawning;
                if (_entities.LocalAvatar) OnLocalSpawned(_entities.LocalAvatar);
            }
            if (_player) _follow.Reset(TargetCenter);
        }

        private void OnDisable()
        {
            _lastAirborneMover = null;
            _pendingLook = Vector2.zero;
            _strafeYawRate = 0f;
            _input?.Reset();
        }

        private void OnDestroy()
        {
            if (!_entities) return;
            _entities.OnLocalAvatarSpawned -= OnLocalSpawned;
            _entities.OnLocalAvatarDespawning -= OnLocalDespawning;
        }

        private void OnLocalSpawned(GameObject player)
        {
            _lastAirborneMover = null;
            _player = player.transform;
            _strafeYawRate = 0f;
            if (_distance > 0f) return;
            _pitch = initialPitch;
            Vector3 offset = new Vector3(0f, initialHeight - CharaHeight, -initialBackDistance);
            Quaternion rotation = Quaternion.Euler(_pitch, _yaw, 0f);
            _distance = _preferredDistance = offset.magnitude;
            _localBoomDirection = Quaternion.Inverse(rotation) * offset.normalized;
            _follow.Reset(TargetCenter);
            transform.SetPositionAndRotation(TargetCenter + offset, rotation);
        }

        private void OnLocalDespawning(Vector3 lastPosition, Quaternion lastRotation)
        {
            _player = null;
            _strafeYawRate = 0f;
            _pendingLook = Vector2.zero;
        }

        // 隐身替身使用绝对倍率，切换期间继续保留玩家选的基础距离。
        public void Zoom(float multiplier)
        {
            if (multiplier <= 0f) return;
            _zoomMultiplier = multiplier;
            _zoomVelocity = 0f;
            _manualZoom = false;
        }

        private void LateUpdate()
        {
            if (!_player) return;
            _input.Read(out Vector2 drag, out float scroll);
            var mover = _entities ? _entities.ControlledMover : null;
            UpdateView(mover, drag, scroll, CursorLocker.IsViewLocked, Time.deltaTime);
        }

        private void UpdateView(PlayerMover mover, Vector2 drag, float scroll, bool lockLook, float dt)
        {
            bool manualView = drag != Vector2.zero || Mathf.Abs(scroll) > 0.0001f ||
                _pendingLook.sqrMagnitude > 0.0001f || (_input != null && _input.HasActiveTouch);
            UpdateStrafeYaw(mover, lockLook || manualView, dt);
            Quaternion rotation = UpdateOrbit(drag, lockLook, dt);
            UpdateDistance(scroll, dt);
            Vector3 localOffset = _localBoomDirection * _distance;
            Vector3 target = mover ? mover.transform.position + Vector3.up * CharaHeight : TargetCenter;
            bool grounded = mover && mover.IsGrounded;
            // 落地帧的位移仍含最后一段下落，从下一帧恢复贴地跟随。
            bool groundStep = grounded && mover != _lastAirborneMover;
            _lastAirborneMover = grounded ? null : mover;
            Vector3 center = FollowTarget(target, rotation, localOffset, dt, groundStep);
            transform.SetPositionAndRotation(center + rotation * localOffset, rotation);
        }

        private Vector3 FollowTarget(Vector3 target, Quaternion rotation, Vector3 localOffset, float dt, bool grounded)
        {
            // 透视镜头按最近允许深度计算横向余量，斜向跑动也能同时满足两个构图限制。
            bool orthographic = _camera.orthographic;
            float depth = Mathf.Max(0f, -localOffset.z);
            float depthLimit = orthographic ? float.PositiveInfinity : depth * MaxRelativeDepthOffset;
            float tanHalfFov = orthographic ? 0f : Mathf.Tan(0.5f * _camera.fieldOfView * Mathf.Deg2Rad);
            float halfHeight = orthographic ? _camera.orthographicSize :
                (depth - depthLimit) * tanHalfFov;
            float sideLimit = 2f * halfHeight * _camera.aspect * MaxHorizontalScreenOffset;

            // 沿坡移动和胶囊贴地都可能降低脚底高度。接地时始终使用普通跟随范围。
            if (grounded)
                return _follow.Follow(target, rotation, dt, FollowSmoothTime, sideLimit, depthLimit, sideFollowTimeScale);

            // 脚底到下边界的余量取决于俯仰、缩放和前后滞后，近景已经裁脚时不再叠加向下滞后。
            Vector3 foot = Quaternion.Inverse(rotation) * (Vector3.down * CharaHeight) - localOffset;
            float lowerExtent = 1f - 2f * minimumFootScreenMargin;
            float downRoomPerDepth = lowerExtent * tanHalfFov;
            float downRoom = foot.y + (orthographic ? lowerExtent * halfHeight : downRoomPerDepth * foot.z);
            return _follow.Follow(target, rotation, dt, FollowSmoothTime, sideLimit, depthLimit,
                sideFollowTimeScale, downRoom, downRoomPerDepth);
        }

        private Quaternion UpdateOrbit(Vector2 drag, bool lockLook, float dt)
        {
            if (lockLook)
            {
                _pendingLook = Vector2.zero;
            }
            else
            {
                Vector2 sensitivity = _input != null && _input.HasActiveTouch ? touchRotateSpeed : new Vector2(RotateSpeed, VerticalRotateSpeed);
                _pendingLook.x += drag.x * sensitivity.x;
                _pendingLook.y = Mathf.Clamp(_pitch + _pendingLook.y - drag.y * sensitivity.y, -70f, 70f) - _pitch;
                float fraction = RotationSmoothTime > 0f ? 1f - Mathf.Exp(-dt / RotationSmoothTime) : 1f;
                Vector2 step = _pendingLook * fraction;
                _pendingLook -= step;
                _yaw = Mathf.Repeat(_yaw + step.x, 360f);
                _pitch += step.y;
            }
            return Quaternion.Euler(_pitch, _yaw, 0f);
        }

        private void UpdateStrafeYaw(PlayerMover mover, bool suppress, float dt)
        {
            if (suppress || !mover || !mover.IsGrounded || mover.RunSpeed <= 0f)
            {
                _strafeYawRate = 0f;
                return;
            }

            // 跟随实际横移。顶墙、急转和松键时按真实速度收住镜头，前后直跑没有横向分量。
            Vector3 right = Quaternion.Euler(0f, _yaw, 0f) * Vector3.right;
            float side = Vector3.Dot(mover.Velocity, right) / mover.RunSpeed;
            float rate = groundStrafeYawSpeed * Mathf.Clamp(side, -1f, 1f);
            float blend = 1f - Mathf.Exp(-dt / StrafeYawResponse);
            float angle = rate * dt + (_strafeYawRate - rate) * StrafeYawResponse * blend;
            _strafeYawRate = Mathf.Lerp(_strafeYawRate, rate, blend);
            _yaw = Mathf.Repeat(_yaw + angle, 360f);
        }

        private void UpdateDistance(float scroll, float dt)
        {
            if (Mathf.Abs(scroll) > 0.0001f)
            {
                _preferredDistance = Mathf.Max(MinDistance, TargetDistance - scroll * ScrollSpeed) / _zoomMultiplier;
                _manualZoom = true;
            }
            float smoothTime = _manualZoom ? ScrollSmoothTime : ZoomSmoothTime;
            if (smoothTime <= 0f)
            {
                _distance = TargetDistance;
                _zoomVelocity = 0f;
            }
            else if (dt > 0f)
            {
                _distance = Mathf.SmoothDamp(_distance, TargetDistance, ref _zoomVelocity, smoothTime, Mathf.Infinity, dt);
            }
        }
    }
}
