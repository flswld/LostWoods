// 一键清理 prefab 上所有 MagicaBoneCloth 的烘焙数据(SelectionData / MeshData / ClothData)。
//
// 为什么需要这个工具:
// Magica Cloth 1 的 [Create] 流程里有这一句 — `if (ClothSelection == null) InitSelectorData();`
// 也就是只在 ClothSelection 为 null 时才重新初始化。改了 Root List 后旧 selection 还在,
// 长度对应旧 transformList,新 transformList 用旧 selection 索引就 IndexOutOfRange。
//
// Magica Cloth 内嵌的 SelectionData / MeshData / ClothData 是 prefab 的 sub-asset,
// Project 窗口里 Delete 键会报 "cannot delete root folder",只能走代码 Object.DestroyImmediate。
//
// 用法: Project 窗口选中一个 prefab → 菜单 Tools/Magica Cloth/Clear Selected Prefab Cloth Data
// 然后再为每个 MagicaBoneCloth 重新点 [Create] 烘焙。
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using MagicaCloth;

namespace LostWoods.Editor
{
    internal static class MagicaClothCleanup
    {
        private const string MenuPath = "Tools/Magica Cloth/Clear Selected Prefab Cloth Data";

        [MenuItem(MenuPath)]
        private static void Run()
        {
            var prefabPath = GetSelectedPrefabPath();
            if (prefabPath == null) return;

            var contents = PrefabUtility.LoadPrefabContents(prefabPath);
            if (contents == null)
            {
                Debug.LogError($"[MagicaClothCleanup] failed to load prefab contents: {prefabPath}");
                return;
            }

            int clothCount     = 0;
            int subAssetsCount = 0;
            try
            {
                // 清空 BoneCloth 上的引用(SerializedObject 路径,确保字段标 dirty 保存到 prefab)
                var clothComps = contents.GetComponentsInChildren<MagicaBoneCloth>(true);
                foreach (var bc in clothComps)
                {
                    var so = new SerializedObject(bc);
                    foreach (var fname in new[] { "clothSelection", "meshData", "clothData" })
                    {
                        var prop = so.FindProperty(fname);
                        if (prop != null) prop.objectReferenceValue = null;
                    }
                    so.ApplyModifiedPropertiesWithoutUndo();
                    EditorUtility.SetDirty(bc);
                    clothCount++;
                }
                PrefabUtility.SaveAsPrefabAsset(contents, prefabPath);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(contents);
            }

            // 删除 prefab 内嵌的 Magica sub-assets(走 DestroyImmediate 因为 Project 窗口禁了 SoftDelete)
            var subs = AssetDatabase.LoadAllAssetsAtPath(prefabPath);
            foreach (var a in subs)
            {
                if (a is MeshData || a is ClothData || a is SelectionData)
                {
                    Object.DestroyImmediate(a, true);
                    subAssetsCount++;
                }
            }
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            var msg = $"已清理 {System.IO.Path.GetFileName(prefabPath)}:\n" +
                      $"  • 清空 {clothCount} 个 MagicaBoneCloth 的引用\n" +
                      $"  • 删除 {subAssetsCount} 个内嵌 sub-asset (Selection/Mesh/Cloth Data)\n\n" +
                      "现在去 Inspector 给每个 MagicaBoneCloth 重新点 [Create] 烘焙。";
            Debug.Log($"[MagicaClothCleanup] {prefabPath}: cleared {clothCount} cloth refs, deleted {subAssetsCount} sub-assets");
            EditorUtility.DisplayDialog("Magica Cloth Cleanup", msg, "OK");
        }

        // 校验函数: 菜单项在没选中 prefab 时灰掉
        [MenuItem(MenuPath, true)]
        private static bool ValidateRun()
        {
            return GetSelectedPrefabPath() != null;
        }

        // 当前选中的对象如果是 prefab 资产,返回它的路径;否则 null
        private static string GetSelectedPrefabPath()
        {
            var obj = Selection.activeObject;
            if (obj == null) return null;

            var path = AssetDatabase.GetAssetPath(obj);
            if (string.IsNullOrEmpty(path)) return null;
            if (!path.EndsWith(".prefab", System.StringComparison.OrdinalIgnoreCase)) return null;

            return path;
        }
    }
}
