using UnityEngine;
using Proto;

namespace LostWoods.Game
{
    // 已生成的角色 GameObject 的轻量包装。当前仅支持 Avatar 类型。
    public sealed class EntityView
    {
        // 远端隐身时显示的"小树"替身 prefab,跟本地 HiddenToggle 用的同一个。
        private const string HiddenPrefabPath = "Prefabs/Local_Player_Hidden";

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
        private GameObject _standIn;          // 隐身状态下显示的小树替身,Root 的子物体,自动跟随移动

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
        }

        public void ApplyMotion(MotionInfo motion)
        {
            if (Root == null) return;
            MotionConverter.ApplyTo(Root.transform, motion);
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
            UpdateStandIn(visible);
        }

        // 显身: 隐藏 stand-in;隐身: 懒创建 stand-in(挂到 Root 下,自动跟随移动)。
        // stand-in 用 Local_Player_Hidden prefab,但它自带 PlayerMover/CC 是为本地玩家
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
