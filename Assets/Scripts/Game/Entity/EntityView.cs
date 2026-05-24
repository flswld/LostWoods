// 单个 avatar entity 的运行时视图包装。
//
// EntityManager 负责"何时生成/销毁",EntityView 负责"这个已生成 GameObject 如何表现":
//   - 远端 transform 插值,把 10Hz 服务端 snapshot 平滑成每帧过渡。
//   - 根据 MotionState 驱动远端 Animator,本地角色仍由 PlayerMover 驱动。
//   - 应用远端隐身状态,并维护小树替身与 normal 模型补光。
using UnityEngine;
using Proto;

namespace LostWoods.Game
{
    public sealed class EntityView
    {
        // 远端隐身时显示的"小树"替身 prefab,跟本地 HiddenToggle 用的同一个。
        private const string HiddenPrefabPath = "Prefabs/Player_Hidden";

        public uint EntityId { get; }
        public ProtEntityType EntityType { get; }
        public uint AvatarId { get; }
        public bool IsLocal { get; }
        public GameObject Root { get; }
        public bool IsVisible { get; private set; } = true;

        // 构造时缓存原始 Renderer 列表 —— SetVisible 时只对它们操作,不动 stand-in 内部的 Renderer。
        // 不能每次都 GetComponentsInChildren:stand-in 是 Root 的子物体,递归会把 stand-in 自己
        // 的 Renderer 也关掉,导致第二次隐身切换时小树看不见。
        private readonly SkinnedMeshRenderer[] _skinnedRenderers;
        private readonly MeshRenderer[]        _meshRenderers;
        // 远端角色的 Animator,跟 PlayerMover.anim 是同一个组件;但 PlayerMover.enabled=false
        // 时它不会被驱动,所以这里直接根据服务端下发的 MotionState 设 Speed/Jump/Falling 让动画跑起来。
        private readonly Animator _animator;
        // normal 模型的跟随补光;Mmd4m 分支没有这个组件时保持 null。
        private readonly NormalAvatarPointLight _normalLight;
        private GameObject _standIn;          // 隐身状态下显示的小树替身,Root 的子物体,自动跟随移动

        // ---- 远端角色 transform 插值 ----------------------------------------------
        // 服务端以 ShuttleHz=10Hz (100ms) 下发 MotionInfo。直接 hard-set transform 会让远端
        // 角色每 100ms 跳一次,看起来"瞬移卡顿"。改成在两个 snapshot 之间 Lerp:每次收到新
        // snapshot,把"当前 transform"作为起点、服务端目标作为终点,在 InterpDuration 秒内
        // 平滑过渡。t 用 Time.time 计算,如果下一个包准时到达会接力上一段(_interpFrom 重置成
        // 当前已经 lerp 到的位置),网络抖动让下一个包迟到时则停在终点等。
        // InterpDuration 比 100ms 略宽 (12%),给网络抖动留 slack,避免 lerp 频繁停在终点。
        // 第一次 ApplyMotion 走 hard-set(spawn 出生位置不能从 (0,0,0) lerp 过来)。
        private const float InterpDuration = 0.12f;
        private bool _initialized;
        private bool _interpolating;
        private Vector3 _interpFromPos;
        private Quaternion _interpFromRot;
        private Vector3 _interpToPos;
        private Quaternion _interpToRot;
        private float _interpStartTime;

        public EntityView(uint entityId, ProtEntityType type, uint avatarId, bool isLocal, GameObject root)
        {
            EntityId   = entityId;
            EntityType = type;
            AvatarId   = avatarId;
            IsLocal    = isLocal;
            Root       = root;
            _skinnedRenderers = root != null
                ? root.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                : new SkinnedMeshRenderer[0];
            _meshRenderers = root != null
                ? root.GetComponentsInChildren<MeshRenderer>(true)
                : new MeshRenderer[0];
            _animator = root != null ? root.GetComponent<Animator>() : null;
            _normalLight = root != null ? root.GetComponent<NormalAvatarPointLight>() : null;
        }

        public void ApplyMotion(MotionInfo motion)
        {
            if (Root == null || motion == null) return;

            // 服务端可能只下发部分字段(Pos null / Rot null),缺失字段保留当前值不动 — 跟旧
            // MotionConverter.ApplyTo 行为对齐。
            var t = Root.transform;
            Vector3    targetPos = motion.Pos != null ? MotionConverter.ToUnityVector3(motion.Pos) : t.position;
            Quaternion targetRot = motion.Rot != null ? MotionConverter.ToUnityRotation(motion.Rot) : t.rotation;

            if (IsLocal || !_initialized)
            {
                // 本地角色: 几乎不会到这里(EntityManager 跳过 _activeAvatarEntityId 自己的 echo);
                //           保险起见保留 hard-set 旧行为
                // 第一次 (spawn 出生位置): 直接 hard-set,避免从 prefab 默认位置 (0,0,0) lerp 过来
                t.position = targetPos;
                t.rotation = targetRot;
                _initialized   = true;
                _interpolating = false;
            }
            else
            {
                // 远端: 从当前 transform(可能是上一段 lerp 的中间值,接力上去)→ 服务端目标
                _interpFromPos    = t.position;
                _interpFromRot    = t.rotation;
                _interpToPos      = targetPos;
                _interpToRot      = targetRot;
                _interpStartTime  = Time.time;
                _interpolating    = true;
            }

            // Animator 状态在 lerp 一开始就切到目标,远端角色看上去是"先抬腿开始跑、transform 慢
            // 慢追上来",比"先瞬移再开始跑"自然。本地角色的 Animator 由 PlayerMover 驱动,不动。
            if (!IsLocal && _animator != null)
                ApplyMotionStateToAnimator(motion.State);
        }

        // 由 EntityManager.Update 每帧调用,推进远端角色的 transform 插值。
        public void Tick()
        {
            if (Root == null || IsLocal || !_interpolating) return;
            float t = (Time.time - _interpStartTime) / InterpDuration;
            if (t >= 1f)
            {
                Root.transform.position = _interpToPos;
                Root.transform.rotation = _interpToRot;
                _interpolating = false;
                return;
            }
            Root.transform.position = Vector3.Lerp(_interpFromPos, _interpToPos, t);
            Root.transform.rotation = Quaternion.Slerp(_interpFromRot, _interpToRot, t);
        }

        // 把服务端下发的 MotionState 映射到 Animator BlendTree 参数。
        // CharAnimController 的 Locomotion 状态期待 Speed ∈ {0, 0.3, 0.9}(Idle/Walks/Runs),
        // 跟 PlayerMover 本地驱动用的数值保持一致。Direction 不同步 — 远端角色没有"先转后走"
        // 的转身阶段(transform 直接被服务端 hard-set),BlendTree 默认走 _F 即可。
        //
        // 协议里的 MotionState 远不止下面这几个(Climb/Swim/Fly/Dash/Danger... 一共 50 多个),
        // 但 LocalAvatarMotionUploader 只会 emit Standby/Walk/Run/Jump/Drop/FallOnGround,
        // 客户端 AnimController 也只支持 Idle/Walks/Runs/JUMP01。其余状态走 default 回 Idle 即可。
        private void ApplyMotionStateToAnimator(MotionState state)
        {
            // 已有的下落状态驱动伸腿动作，上升和地面状态都清除此标记。
            _animator.SetBool("Falling", state == MotionState.MotionDrop);
            switch (state)
            {
                case MotionState.MotionRun:
                    _animator.SetFloat("Speed", 0.9f);
                    _animator.SetBool("Jump", false);
                    break;
                case MotionState.MotionWalk:
                    _animator.SetFloat("Speed", 0.3f);
                    _animator.SetBool("Jump", false);
                    break;
                // 跳跃/下落:Speed 不清,落地后能直接回到上一段速度的 Locomotion(无一帧 idle 闪烁)
                case MotionState.MotionJump:
                case MotionState.MotionDrop:
                    _animator.SetBool("Jump", true);
                    break;
                // Standby / FallOnGround / 其他状态:回 Idle
                default:
                    _animator.SetFloat("Speed", 0f);
                    _animator.SetBool("Jump", false);
                    break;
            }
        }

        // 切换可见性 — 用于响应 EvtEntityRenderersChangedNotify 的远端隐身/显身。
        // 真实模型的 Renderer 关掉,小树替身 SetActive 切换,GameObject 仍 active
        // (MMD 物理 LateUpdate 继续跑,避免 cloth 突变)。
        public void ToggleVisibility() => SetVisible(!IsVisible);

        public void SetVisible(bool visible)
        {
            if (Root == null) return;
            IsVisible = visible;
            foreach (var smr in _skinnedRenderers) if (smr != null) smr.enabled = visible;
            foreach (var mr in _meshRenderers)     if (mr  != null) mr.enabled  = visible;
            if (_normalLight != null) _normalLight.SetAvatarVisible(visible);
            UpdateStandIn(visible);
        }

        // 显身: 隐藏 stand-in;隐身: 懒创建 stand-in(挂到 Root 下,自动跟随移动)。
        // stand-in 用 Player_Hidden prefab,但它自带 PlayerMover/CC 是为本地玩家
        // 准备的,作为远端玩家的视觉替身要禁用所有 MonoBehaviour 和 CC,只保留 Mesh + Transform。
        private void UpdateStandIn(bool isVisible)
        {
            if (isVisible)
            {
                if (_standIn != null) _standIn.SetActive(false);
                return;
            }
            if (_standIn == null)
            {
                var prefab = Resources.Load<GameObject>(HiddenPrefabPath);
                if (prefab == null) return;
                _standIn = Object.Instantiate(prefab, Root.transform);
                _standIn.transform.localPosition = Vector3.zero;
                _standIn.transform.localRotation = Quaternion.identity;
                foreach (var mb in _standIn.GetComponentsInChildren<MonoBehaviour>(true))
                    mb.enabled = false;
                foreach (var cc in _standIn.GetComponentsInChildren<CharacterController>(true))
                    cc.enabled = false;
            }
            else
            {
                _standIn.SetActive(true);
            }
        }

        public void Destroy()
        {
            // _standIn 是 Root 的子物体,Destroy(Root) 会连带销毁,不用单独处理
            if (Root != null) Object.Destroy(Root);
        }
    }
}
