// BigWorld 主角第三人称跟随相机 — 持有一个"从角色中心指向相机"的偏移矢量
// CameOffsetVct,通过保持这个矢量的方向(玩家拖鼠标/触摸改它的水平和俯仰角)+
// 长度(滚轮缩放改它的模长),每帧把相机重新放到 "角色位置 + 偏移" 的位置。
//
// 生命周期: 订阅 EntityManager.OnLocalAvatarSpawned/Despawning,本地角色出现时
// 把相机摆到角色身后的初始位姿,角色销毁/切换时把 _localPlayer 清空但保留
// CameOffsetVct(下次新角色出现时无缝接续视角)。
//
// 跟 CursorLocker 协作: PC 上玩家按住左 Alt 时 CursorLocker.IsViewLocked=true,
// RotateView 会直接 return — 视角暂停转动,玩家可以点 UI 按钮。
//
// 平台分流: 用 Application.platform runtime 判据 — Editor 调试期不论是否切到
// Android Build Target 都走鼠标分支(方便桌面调试),只有 Android 真机才走 Touch API。
//
// Touch 输入(Android): 双指捏合 → 缩放视角距离;单指拖动 → 转动视角。
// 状态机和过滤(排除摇杆区域)抽在 TouchInputHelper 里,跟 MapCameraPan 共用同一份实现。
using UnityEngine;

namespace LostWoods.Game
{
    public class CameraFollow : MonoBehaviour
    {
        // 滚轮/双指缩放每单位输入对相机距离的影响(单位:米/scroll-unit)
        public float ScrollSpeed = 1.0f;
        // 鼠标/触摸每单位"水平"位移对相机绕角色 Y 轴旋转的角度倍率(单位:度/输入单位)
        public float RotateSpeed = 2.0f;
        // 鼠标/触摸每单位"垂直"位移对相机俯仰的角度倍率。Mouse Y 跟 Mouse X 默认灵敏度
        // 相当,但人对水平视角的容忍度远高于俯仰,所以默认值给得比 RotateSpeed 小 —
        // 1.0 大致是水平的一半,跟之前的 RotateSpeed=2 × 0.5 等效。两个字段独立调,
        // 不再走"乘倍率"的耦合写法。
        public float VerticalRotateSpeed = 1.0f;
        // 角色身高(米) — 用来把相机的"看向目标"从角色脚下(transform.position)抬到胸口,
        // 视觉上"跟随的是人,不是脚"。CharaHeight=1.0 默认值适合 unity-chan 大小的角色。
        public float CharaHeight = 1.0f;
        // Zoom 过渡的 SmoothDamp 时间常数(秒) — HiddenToggle 切换替身时触发 Zoom(mult),
        // 用大一点的值留出"镜头推远"的视觉感。
        public float ZoomSmoothTime   = 0.25f;
        // 滚轮 / 双指捏合的 SmoothDamp 时间常数(秒)— PC 滚轮是离散事件,一次只触发一帧,
        // 如果直接把"一次 scroll * ScrollSpeed"加到 distance 会看到"咯噔一下"。改成
        // 累加到 _targetDistance + 每帧 SmoothDamp 当前距离朝它推进,体验就跟双指连续
        // 输入一致。这个时间常数比 ZoomSmoothTime 小,因为玩家滚轮期望"反应感"而非过渡感。
        public float ScrollSmoothTime = 0.1f;
        // 从角色中心(GetPlayerPosition)指向相机的矢量。所有视角变化都在改它的方向+模长,
        // 然后每帧 transform.position = CameOffsetVct + GetPlayerPosition() 重新放相机。
        private Vector3 CameOffsetVct;
        private GameObject _localPlayer;
        private EntityManager _entityManager;
        // 首次本地角色出现时,把相机摆到初始姿态。后续切换角色不重置(让视角保持连贯)。
        private bool _initialized;
        // 相机距离的"目标值" — 每帧 SmoothDamp 当前距离朝它推进。滚轮 / 双指累加到这里,
        // Zoom() 直接设这里;不再走"distance 立即变 → 然后 lerp 回 zoom target"那套混合
        // 逻辑,统一渐进逼近,滚轮/双指/切换三个来源体验一致。
        private float _targetDistance;
        private float _zoomVelocity;
        // 区分 _targetDistance 最近一次更新的来源:true=滚轮/双指(用 ScrollSmoothTime),
        // false=Zoom() 切换(用 ZoomSmoothTime)。让"切换镜头要看出来"跟"滚轮要跟手"分开。
        private bool _scrollDrivenTarget;
        // "1x"(默认/角色)状态对应的相机距离。Zoom(mult) 调用时按 base × mult 算目标距离,
        // 所以反复切换"角色 ↔ 树"会回到同一对固定距离 — 不会因频繁打断 zoom 而累积漂移。
        // 玩家用滚轮调整时,ScrollView 末尾按当前 multiplier 反推回 _baseDistance,保留
        // 玩家的偏好(在树状态调远 → 切回角色后也按比例近一些)。
        private float _baseDistance     = 1.0f;
        private float _currentMultiplier = 1.0f;
        // Android Touch 状态机 — 摇杆触点(起始位置落在屏幕左下 1/3 宽 × 1/2 高的矩形内)
        // 不参与视角操作。归属在 fingerId 第一次出现时按起始位置锁定,即使后续滑出/滑入
        // 摇杆区域也不会重新分类 — 否则"左手按住摇杆然后滑出 → 被误判为视角触点 → 右手单指
        // 拖动被当成双指捏合"会让视角失灵。
        private readonly TouchInputHelper _touch = new TouchInputHelper(
            touchFilter: pos => pos.x >= Screen.width / 3f || pos.y >= Screen.height / 2f);
        void Start()
        {
            _entityManager = FindObjectOfType<EntityManager>();
            if (_entityManager != null)
            {
                _entityManager.OnLocalAvatarSpawned    += OnLocalSpawned;
                _entityManager.OnLocalAvatarDespawning += OnLocalDespawning;
                // 组件挂得比 EntityManager 晚的情况: 直接补一次回调
                if (_entityManager.LocalAvatar != null) OnLocalSpawned(_entityManager.LocalAvatar);
            }
        }
        void OnDestroy()
        {
            if (_entityManager != null)
            {
                _entityManager.OnLocalAvatarSpawned    -= OnLocalSpawned;
                _entityManager.OnLocalAvatarDespawning -= OnLocalDespawning;
            }
        }
        private void OnLocalSpawned(GameObject player)
        {
            _localPlayer = player;
            if (!_initialized)
            {
                // 初始相机姿态: 角色后方 2.2m + 略高于"看向目标"。
                //   - +y = 2.2 - CharaHeight: 让 CameOffsetVct 的 Y 分量约等于 1.2(2.2 - 1.0),
                //     从角色胸口(y + CharaHeight)抬头看 → 镜头实际上略高于角色胸口,接近肩膀,
                //     这就是 MMO 标准的"过肩第三人称"视角
                //   - -z = -2.2: 角色背后 2.2m,相机距离合适,既能看到角色背影又有足够前景
                //   - pitch=20°: 镜头略向下,有"俯视小角色"的代入感(完全水平显得太硬)
                transform.position = GetPlayerPosition() + new Vector3(0.0f, 2.2f - CharaHeight, -2.2f);
                transform.eulerAngles = new Vector3(20.0f, 0.0f, 0.0f);
                CameOffsetVct = transform.position - GetPlayerPosition();
                _baseDistance = CameOffsetVct.magnitude;
                _initialized = true;
            }
        }
        private void OnLocalDespawning(Vector3 lastPos, Quaternion lastRot)
        {
            // 角色销毁时只清引用 — CameOffsetVct 保留,下次新角色出现就直接复用,视角无跳变
            _localPlayer = null;
        }
        /// <summary>
        /// 把相机距离平滑推到 _baseDistance × multiplier(绝对目标)。HiddenToggle 切换
        /// 替身(角色 ↔ 隐身树)时调用 — 角色用 1.0,树用 3.0(更大的模型需要拉远镜头)。
        /// 用绝对目标而不是"乘当前距离"避免反复打断 zoom 时距离累积漂移:无论按多少次 H,
        /// 角色状态总回到 base × 1,树状态总回到 base × 3。目标距离 clamp 到 ≥0.9m。
        /// </summary>
        public void Zoom(float multiplier)
        {
            if (multiplier <= 0f) return;
            float target = _baseDistance * multiplier;
            if (target < 0.9f) target = 0.9f;
            _targetDistance     = target;
            _currentMultiplier  = multiplier;
            _zoomVelocity       = 0f;
            _scrollDrivenTarget = false;  // 切换来源 → 用 ZoomSmoothTime
        }
        void LateUpdate()
        {
            if (_localPlayer == null) return;
            // LateUpdate 而不是 Update — 跟随逻辑要在角色已经移动完的本帧末尾跑,
            // 否则相机会比角色慢一帧,看起来"角色拖着相机走"。
            ScrollView();
            RotateView();
        }
        void ScrollView()
        {
            // 视角缩放: PC 滚轮 / Android 双指捏合
            float cameScroll = 0.0f;
            if (Application.platform == RuntimePlatform.WindowsPlayer || Application.platform == RuntimePlatform.WindowsEditor)
            {
                cameScroll = Input.GetAxis("Mouse ScrollWheel");
            }
            else if (Application.platform == RuntimePlatform.Android)
            {
                cameScroll = _touch.SamplePinch();
            }
            // 第一次跑 ScrollView(或 Despawn 后重新 Spawn)时 _targetDistance 仍是 0,
            // 同步成当前距离避免首帧 SmoothDamp 把镜头瞬移到 0。
            if (_targetDistance <= 0f) _targetDistance = CameOffsetVct.magnitude;

            // 滚轮 / 双指输入累加到 target,而不是直接改 distance — 离散的滚轮事件被
            // SmoothDamp 分摊到多帧,体验跟双指连续输入一致。
            if (Mathf.Abs(cameScroll) > 0.0001f)
            {
                _targetDistance    -= cameScroll * ScrollSpeed;
                _scrollDrivenTarget = true;
            }
            // 限制目标距离最小 0.9m — 略大于角色胸口到头顶,再近相机会塞进身体里
            if (_targetDistance < 0.9f) _targetDistance = 0.9f;

            // 当前距离朝 target 平滑推进。两种来源用不同 SmoothTime — 切换镜头要有视觉
            // 过渡感,滚轮则要"跟手"。
            float smoothTime = _scrollDrivenTarget ? ScrollSmoothTime : ZoomSmoothTime;
            float distance = CameOffsetVct.magnitude;
            distance = Mathf.SmoothDamp(distance, _targetDistance, ref _zoomVelocity, smoothTime);

            // 保持偏移方向不变,只改长度 — 缩放只影响"远近",不影响"角度"
            CameOffsetVct = CameOffsetVct.normalized * distance;
            // 根据角色当前位置改变相机的世界坐标
            transform.position = CameOffsetVct + GetPlayerPosition();
            // _baseDistance 反推 — _targetDistance 就是 base × multiplier,反过来 base 就是
            // target / multiplier。这样玩家在任一状态滚轮调远/近,base 会自动同步,切换到
            // 另一状态时会按 3 倍/1 倍比例保留玩家偏好。
            if (_currentMultiplier > 0.001f)
            {
                _baseDistance = _targetDistance / _currentMultiplier;
            }
        }
        void RotateView()
        {
            // 按住左 Alt 时(CursorLocker 进入"自由光标"模式)暂停视角旋转,让玩家能点 UI 按钮
            if (CursorLocker.IsViewLocked) return;

            // 视角旋转: PC 鼠标 / Android 单指拖动
            float cameMoveX = 0.0f;
            float cameMoveY = 0.0f;
            if (Application.platform == RuntimePlatform.WindowsPlayer || Application.platform == RuntimePlatform.WindowsEditor)
            {
                cameMoveX = Input.GetAxis("Mouse X");
                cameMoveY = Input.GetAxis("Mouse Y");
            }
            else if (Application.platform == RuntimePlatform.Android)
            {
                Vector2 drag = _touch.SampleDrag();
                cameMoveX = drag.x;
                cameMoveY = drag.y;
            }
            // 绕角色Y轴旋转
            transform.RotateAround(GetPlayerPosition(), Vector3.up, RotateSpeed * cameMoveX);
            Vector3 originPosition = transform.position;
            Quaternion originRotation = transform.rotation;
            // 绕角色X轴旋转(俯仰)— 上下看;垂直速度跟水平独立,各自可在 Inspector 调
            transform.RotateAround(GetPlayerPosition(), transform.right, -VerticalRotateSpeed * cameMoveY);
            // 限制 pitch 范围: eulerAngles.x ∈ [0, 360),正常 pitch 在 [0, 70] 跟 [290, 360] 之间,
            // (70, 290) 是"俯仰超过 70°/-70°"的死区 — 看得太陡会把相机翻过来,体验崩坏。
            // 超出范围时回滚到旋转前的 position+rotation,等于"卡死在边界,不再继续转"。
            if (transform.eulerAngles.x > 70 && transform.eulerAngles.x < 290)
            {
                transform.position = originPosition;
                transform.rotation = originRotation;
            }
            // 旋转后重算偏移矢量 — 下一帧 ScrollView/RotateView 用这个新值继续推进
            CameOffsetVct = transform.position - GetPlayerPosition();
        }
        Vector3 GetPlayerPosition()
        {
            // 获取角色中心位置
            Vector3 playerPosition = _localPlayer.transform.position;
            playerPosition.Set(playerPosition.x, playerPosition.y + CharaHeight, playerPosition.z);
            return playerPosition;
        }
    }
}
