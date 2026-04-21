using UnityEngine;
using Proto;

namespace LostWoods.Net.Hk4e.SceneEntity
{
    // Thin wrapper over a spawned avatar GameObject. Avatar-only for now.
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
