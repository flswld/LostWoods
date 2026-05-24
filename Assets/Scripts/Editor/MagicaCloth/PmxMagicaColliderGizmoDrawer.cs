// 在 Scene 视图中显示 PMX 导入到 Magica Cloth 的碰撞体。
//
// Magica 自带的 gizmo 更偏向“选中后检查”,而 PMX 刚体迁移时更需要一次看完整个角色身上的
// collider 分布,方便快速发现过大、偏移或错误分组的碰撞体。
using LostWoods.Game;
using MagicaCloth;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace LostWoods.Editor
{
    public static class PmxMagicaColliderGizmoDrawer
    {
        private const string ShowMenuPath = "Tools/Magica Cloth/Show PMX Collider Gizmos";
        private const string LabelMenuPath = "Tools/Magica Cloth/Show PMX Collider Labels";
        private const string ShowPrefKey = "LostWoods.PmxMagicaColliderGizmoDrawer.Show";
        private const string LabelPrefKey = "LostWoods.PmxMagicaColliderGizmoDrawer.Labels";

        private static bool ShowGizmos => EditorPrefs.GetBool(ShowPrefKey, true);
        private static bool ShowLabels => EditorPrefs.GetBool(LabelPrefKey, false);

        [MenuItem(ShowMenuPath)]
        private static void ToggleShowGizmos()
        {
            EditorPrefs.SetBool(ShowPrefKey, !ShowGizmos);
            SceneView.RepaintAll();
        }

        [MenuItem(ShowMenuPath, true)]
        private static bool ValidateToggleShowGizmos()
        {
            Menu.SetChecked(ShowMenuPath, ShowGizmos);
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

        [DrawGizmo(GizmoType.Selected | GizmoType.NonSelected)]
        private static void DrawPmxCollider(PmxRigidBodyInfo info, GizmoType gizmoType)
        {
            if (!ShowGizmos || info == null)
                return;

            var selected = (gizmoType & GizmoType.Selected) != 0;
            var previousZTest = Handles.zTest;
            var previousColor = Handles.color;

            // 穿透模型显示,否则身体内部的碰撞体很难一眼看全。
            Handles.zTest = CompareFunction.Always;
            Handles.color = GetColor(info, selected);

            var drawn = false;
            if (info.TryGetComponent<MagicaSphereCollider>(out var sphere))
            {
                DrawSphere(sphere);
                drawn = true;
            }
            else if (info.TryGetComponent<MagicaCapsuleCollider>(out var capsule))
            {
                DrawCapsule(capsule);
                drawn = true;
            }

            if (drawn && (ShowLabels || selected))
                DrawLabel(info);

            Handles.color = previousColor;
            Handles.zTest = previousZTest;
        }

        private static Color GetColor(PmxRigidBodyInfo info, bool selected)
        {
            if (selected)
                return new Color(1f, 0.95f, 0.35f, 1f);

            return info.RigidBodyType switch
            {
                0 => new Color(0.25f, 1f, 0.45f, 0.9f),
                1 => new Color(1f, 0.55f, 0.2f, 0.9f),
                2 => new Color(0.25f, 0.85f, 1f, 0.9f),
                _ => new Color(1f, 1f, 1f, 0.9f),
            };
        }

        private static void DrawSphere(MagicaSphereCollider sphere)
        {
            var transform = sphere.transform;
            var center = transform.TransformPoint(sphere.Center);
            var radius = Mathf.Abs(sphere.Radius * sphere.GetScale());

            Handles.DrawWireDisc(center, transform.right, radius);
            Handles.DrawWireDisc(center, transform.up, radius);
            Handles.DrawWireDisc(center, transform.forward, radius);
        }

        private static void DrawCapsule(MagicaCapsuleCollider capsule)
        {
            var transform = capsule.transform;
            var center = transform.TransformPoint(capsule.Center);
            var axis = transform.TransformDirection(capsule.GetLocalDir()).normalized;
            var up = transform.TransformDirection(capsule.GetLocalUp()).normalized;
            var right = Vector3.Cross(axis, up).normalized;
            if (right.sqrMagnitude < 0.0001f)
                right = Vector3.Cross(axis, Vector3.up).normalized;
            if (right.sqrMagnitude < 0.0001f)
                right = Vector3.Cross(axis, Vector3.right).normalized;
            up = Vector3.Cross(right, axis).normalized;

            var scale = Mathf.Abs(capsule.GetScale());
            var halfLength = capsule.Length * scale;
            var startRadius = capsule.StartRadius * scale;
            var endRadius = capsule.EndRadius * scale;
            var start = center - axis * halfLength;
            var end = center + axis * halfLength;

            Handles.DrawWireDisc(start, axis, startRadius);
            Handles.DrawWireDisc(end, axis, endRadius);

            DrawCapsuleSide(start, end, up, startRadius, endRadius);
            DrawCapsuleSide(start, end, -up, startRadius, endRadius);
            DrawCapsuleSide(start, end, right, startRadius, endRadius);
            DrawCapsuleSide(start, end, -right, startRadius, endRadius);
        }

        private static void DrawCapsuleSide(Vector3 start, Vector3 end, Vector3 direction, float startRadius, float endRadius)
        {
            Handles.DrawLine(start + direction * startRadius, end + direction * endRadius);
        }

        private static void DrawLabel(PmxRigidBodyInfo info)
        {
            var position = info.transform.position;
            var text = string.IsNullOrWhiteSpace(info.RigidBodyName)
                ? info.name
                : $"{info.name}\n{info.RigidBodyName}";
            Handles.Label(position, text);
        }
    }
}
