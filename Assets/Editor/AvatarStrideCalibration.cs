using System;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace LostWoods.Editor
{
    internal static class AvatarStrideCalibration
    {
        private const string Menu = "Assets/Lost Woods/校准步态镜像";

        [MenuItem(Menu, true)]
        private static bool CanCalibrate() => Selection.activeObject is AnimatorController;

        [MenuItem(Menu)]
        private static void CalibrateSelected()
        {
            foreach (var controller in Selection.objects.OfType<AnimatorController>())
            {
                try
                {
                    int count = Calibrate(controller);
                    Debug.Log($"{controller.name} 已检查 {count} 个步态混合树。", controller);
                }
                catch (InvalidOperationException ex) { Debug.LogError(ex.Message, controller); }
            }
        }

        internal static int Calibrate(AnimatorController controller)
        {
            var parameters = controller.parameters;
            bool changed = false;
            int count = 0;
            foreach (var state in StrideStates(controller.layers[0].stateMachine, ""))
            {
                var tree = (BlendTree)state.motion;
                var children = tree.children;
                bool usePositions = tree.blendType != BlendTreeType.Simple1D;
                if (children.Length != 2 ||
                    (usePositions ? children[0].position.x : children[0].threshold) != 0f ||
                    (usePositions ? children[1].position.x : children[1].threshold) != 1f)
                    throw new InvalidOperationException($"{state.name} 的步态分支需要位于 0 和 1。");
                var parameter = Array.Find(parameters, p => p.name == tree.blendParameter && p.type == AnimatorControllerParameterType.Float);
                if (parameter == null) throw new InvalidOperationException($"{state.name} 缺少参数 {tree.blendParameter}。");
                float leftBranch = LeftLead(children[1].motion) > LeftLead(children[0].motion) ? 1f : 0f;
                changed |= parameter.defaultFloat != leftBranch;
                parameter.defaultFloat = leftBranch;
                count++;
            }
            if (changed)
            {
                Undo.RecordObject(controller, "校准步态镜像");
                controller.parameters = parameters;
                EditorUtility.SetDirty(controller);
                AssetDatabase.SaveAssetIfDirty(controller);
            }
            return count;
        }

        private static System.Collections.Generic.IEnumerable<AnimatorState> StrideStates(AnimatorStateMachine machine, string parent)
        {
            string path = parent + machine.name + ".";
            if (path.StartsWith("Base Layer.Root.HumanoidMove.NormalMove.Move.", StringComparison.Ordinal) ||
                path == "Base Layer.Root.HumanoidMove.NormalMove.Air.")
            {
                foreach (var child in machine.states)
                    if (child.state.motion is BlendTree tree && tree.blendParameter == "@" + child.state.name)
                        yield return child.state;
            }
            foreach (var child in machine.stateMachines)
                foreach (var state in StrideStates(child.stateMachine, path))
                    yield return state;
        }

        private static float LeftLead(Motion motion)
        {
            // 行走和跑步的子树还包含上下坡，使用平地分支的起始脚位。
            while (motion is BlendTree tree)
                motion = Array.Find(tree.children, child => child.position == Vector2.zero).motion;
            if (!(motion is AnimationClip clip))
                throw new InvalidOperationException("步态混合树缺少平地动作。");
            return FootZ(clip, "LeftFootT.z") - FootZ(clip, "RightFootT.z");
        }

        private static float FootZ(AnimationClip clip, string property)
        {
            var binding = EditorCurveBinding.FloatCurve("", typeof(Animator), property);
            var curve = AnimationUtility.GetEditorCurve(clip, binding);
            if (curve == null) throw new InvalidOperationException($"{clip.name} 缺少 {property} 曲线。");
            return curve.Evaluate(0f);
        }
    }
}
