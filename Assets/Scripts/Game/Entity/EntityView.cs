using UnityEngine;
using Proto;

namespace LostWoods.Game
{
    // 已生成的角色 GameObject 的轻量包装。当前仅支持 Avatar 类型。
    public sealed class EntityView
    {
        public uint EntityId { get; }
        public ProtEntityType EntityType { get; }
        public uint AvatarId { get; }
        public bool IsLocal { get; }
        public GameObject Root { get; }

        public EntityView(uint entityId, ProtEntityType type, uint avatarId, bool isLocal, GameObject root)
        {
            EntityId   = entityId;
            EntityType = type;
            AvatarId   = avatarId;
            IsLocal    = isLocal;
            Root       = root;
        }

        public void ApplyMotion(MotionInfo motion)
        {
            if (Root == null) return;
            MotionConverter.ApplyTo(Root.transform, motion);
        }

        public void Destroy()
        {
            if (Root != null) Object.Destroy(Root);
        }
    }
}
