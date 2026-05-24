// 在 Scene 视图中显示当前选中角色的骨骼结构。
//
// 这个工具只读取 SkinnedMeshRenderer.bones,不会修改 prefab 或场景数据。它适合和 PMX collider
// gizmo 一起使用,快速判断碰撞体是否挂在了正确骨骼附近。
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace LostWoods.Editor
{
    [InitializeOnLoad]
    public static class AvatarBoneGizmoDrawer
    {
        private const string ShowMenuPath = "Tools/Avatar/Show Selected Avatar Bones";
        private const string LabelMenuPath = "Tools/Avatar/Show Avatar Bone Labels";
        private const string ShowPrefKey = "LostWoods.AvatarBoneGizmoDrawer.Show";
        private const string LabelPrefKey = "LostWoods.AvatarBoneGizmoDrawer.Labels";

        private static readonly Color BoneLineColor = new Color(0.15f, 0.9f, 1f, 0.95f);
        private static readonly Color BonePointColor = new Color(1f, 0.95f, 0.25f, 1f);

        static AvatarBoneGizmoDrawer()
        {
            SceneView.duringSceneGui -= DrawSelectedAvatarBones;
            SceneView.duringSceneGui += DrawSelectedAvatarBones;
        }

        private static bool ShowBones => EditorPrefs.GetBool(ShowPrefKey, true);
        private static bool ShowLabels => EditorPrefs.GetBool(LabelPrefKey, false);

        [MenuItem(ShowMenuPath)]
        private static void ToggleShowBones()
        {
            EditorPrefs.SetBool(ShowPrefKey, !ShowBones);
            SceneView.RepaintAll();
        }

        [MenuItem(ShowMenuPath, true)]
        private static bool ValidateToggleShowBones()
        {
            Menu.SetChecked(ShowMenuPath, ShowBones);
            return true;
        }

        [MenuItem(LabelMenuPath)]
        private static void ToggleShowLabels()
        {
            EditorPrefs.SetBool(LabelPrefKey, !ShowLabels);
            SceneView.RepaintAll();
        }

        [MenuItem(LabelMenuPath, true)]
        private static bool ValidateToggleShowLabels()
        {
            Menu.SetChecked(LabelMenuPath, ShowLabels);
            return true;
        }

        private static void DrawSelectedAvatarBones(SceneView sceneView)
        {
            if (!ShowBones || Event.current.type != EventType.Repaint)
                return;

            var selectedTransforms = Selection.transforms;
            if (selectedTransforms == null || selectedTransforms.Length == 0)
                return;

            var drawnRoots = new HashSet<Transform>();
            foreach (var selected in selectedTransforms)
            {
                var root = ResolveAvatarRoot(selected);
                if (root == null || !drawnRoots.Add(root))
                    continue;

                var bones = CollectBones(root);
                if (bones.Count == 0)
                    continue;

                DrawBoneSet(bones);
            }
        }

        private static Transform ResolveAvatarRoot(Transform selected)
        {
            if (selected == null)
                return null;

            // Animator 通常挂在角色根节点上,优先用它来避免选中 Mesh 子节点时丢掉外部骨架。
            for (var t = selected; t != null; t = t.parent)
            {
                if (t.GetComponent<Animator>() != null && HasSkinnedMeshRenderer(t))
                    return t;
            }

            // 没有 Animator 的 prefab 也可以使用,只要它的某个祖先下面包含 SkinnedMeshRenderer。
            for (var t = selected; t != null; t = t.parent)
            {
                if (HasSkinnedMeshRenderer(t))
                    return t;
            }

            return null;
        }

        private static bool HasSkinnedMeshRenderer(Transform root)
        {
            return root != null && root.GetComponentInChildren<SkinnedMeshRenderer>(true) != null;
        }

        private static HashSet<Transform> CollectBones(Transform root)
        {
            var bones = new HashSet<Transform>();
            var renderers = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);

            foreach (var renderer in renderers)
            {
                AddBoneAndParents(root, renderer.rootBone, bones);

                foreach (var bone in renderer.bones)
                    AddBoneAndParents(root, bone, bones);
            }

            bones.Remove(null);
            return bones;
        }

        private static void AddBoneAndParents(Transform root, Transform bone, HashSet<Transform> bones)
        {
            for (var t = bone; t != null; t = t.parent)
            {
                if (t != root && !t.IsChildOf(root))
                    break;

                bones.Add(t);
                if (t == root)
                    break;
            }
        }

        private static void DrawBoneSet(HashSet<Transform> bones)
        {
            var previousZTest = Handles.zTest;
            var previousColor = Handles.color;

            // 穿透角色显示骨架,否则骨骼在模型内部时很难观察。
            Handles.zTest = CompareFunction.Always;

            Handles.color = BoneLineColor;
            foreach (var bone in bones)
            {
                if (bone == null || bone.parent == null || !bones.Contains(bone.parent))
                    continue;

                Handles.DrawLine(bone.parent.position, bone.position);
            }

            Handles.color = BonePointColor;
            foreach (var bone in bones)
            {
                if (bone == null)
                    continue;

                var size = HandleUtility.GetHandleSize(bone.position) * 0.025f;
                Handles.DotHandleCap(0, bone.position, Quaternion.identity, size, EventType.Repaint);

                if (ShowLabels)
                    Handles.Label(bone.position, bone.name);
            }

            Handles.color = previousColor;
            Handles.zTest = previousZTest;
        }
    }
}
