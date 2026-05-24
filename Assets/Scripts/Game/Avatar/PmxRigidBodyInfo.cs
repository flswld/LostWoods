// PMX 刚体导入到 Magica Cloth 后保留的原始元数据。
//
// Magica Cloth 1.x 没有 PMX/MMD 的 16 组 collision group/mask 概念,这个组件只负责把
// 原始刚体信息留在生成的 Collider GameObject 上,方便 Inspector 检查和后续重新分配 ColliderList。
using UnityEngine;

namespace LostWoods.Game
{
    [DisallowMultipleComponent]
    public sealed class PmxRigidBodyInfo : MonoBehaviour
    {
        [SerializeField] private string rigidBodyName;
        [SerializeField] private string boneName;
        [SerializeField] private int boneIndex = -1;
        [SerializeField] private int rigidBodyType;
        [SerializeField] private int shape;
        [SerializeField] private Vector3 pmxSize;
        [SerializeField, Range(0, 15)] private int collisionGroup;
        [SerializeField] private int collisionMask;
        [SerializeField] private string collisionMaskHex;

        public string RigidBodyName => rigidBodyName;
        public string BoneName => boneName;
        public int BoneIndex => boneIndex;
        public int RigidBodyType => rigidBodyType;
        public int Shape => shape;
        public Vector3 PmxSize => pmxSize;
        public int CollisionGroup => collisionGroup;
        public int CollisionMask => collisionMask;

        public void SetPmxData(
            string newRigidBodyName,
            string newBoneName,
            int newBoneIndex,
            int newRigidBodyType,
            int newShape,
            Vector3 newPmxSize,
            int newCollisionGroup,
            int newCollisionMask)
        {
            rigidBodyName = newRigidBodyName;
            boneName = newBoneName;
            boneIndex = newBoneIndex;
            rigidBodyType = newRigidBodyType;
            shape = newShape;
            pmxSize = newPmxSize;
            collisionGroup = Mathf.Clamp(newCollisionGroup, 0, 15);
            collisionMask = newCollisionMask & 0xFFFF;
            collisionMaskHex = $"0x{collisionMask:X4}";
        }

        public bool CanCollideWithGroup(int group)
        {
            if (group < 0 || group > 15)
                return true;

            // mmd_tools 导入器把 PMX mask bit=0 解释为"不能和该组碰撞"。
            return (collisionMask & (1 << group)) != 0;
        }
    }
}
