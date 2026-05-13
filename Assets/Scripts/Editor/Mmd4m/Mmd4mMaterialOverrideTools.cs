// MMD4Mecanim 材质覆盖的编辑器工具。
//
// 背景:
//   MMD4Mecanim 会在 Unity 启动或模型重新导入时初始化 FBX 生成材质,把用户手动改过的 shader/
//   renderQueue/keyword 重置回插件默认值。这里不改第三方插件源码,而是把期望状态保存到每个模型目录下的
//   Mmd4mMaterialOverrides.asset,再在启动后和相关资产导入后自动重放。
//
// 使用方式:
//   - 选中一个或多个 Mmd4m 模型 Materials 目录下的材质,菜单 Tools/MMD4Mecanim/Save Material Overrides 保存。
//   - 菜单 Tools/MMD4Mecanim/Load Material Overrides 可手动重放选中模型或全部模型的覆盖。
//   - Unity 启动后会自动 load 一次,FBX/材质/覆盖 asset 导入后也会延迟 load 一次。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace LostWoods.Editor
{
    [InitializeOnLoad]
    public static class Mmd4mMaterialOverrideTools
    {
        private const string RootPath = "Assets/GameAssets/Models/Mmd4m";
        private const string MaterialsFolderName = "Materials";
        private const string OverrideAssetName = "Mmd4mMaterialOverrides.asset";
        private const string SaveMenuPath = "Tools/MMD4Mecanim/Save Material Overrides";
        private const string LoadMenuPath = "Tools/MMD4Mecanim/Load Material Overrides";
        private const double StartupDelaySeconds = 3.0;

        private static readonly string[] EmptyKeywords = Array.Empty<string>();
        private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;

        private static bool s_importLoadQueued;
        private static bool s_isApplying;
        private static readonly double s_startupTime;

        static Mmd4mMaterialOverrideTools()
        {
            s_startupTime = EditorApplication.timeSinceStartup;
            EditorApplication.update += AutoLoadAfterStartup;
        }

        [MenuItem(SaveMenuPath)]
        public static void SaveSelectedMaterialOverrides()
        {
            // 菜单入口只接受选中的 Material。真正的分组/落盘逻辑在 SaveMaterialOverrides,
            // 这样批量工具和菜单工具能复用同一套保存规则。
            var materialPaths = Selection.objects
                .OfType<Material>()
                .Select(AssetDatabase.GetAssetPath)
                .Where(path => !string.IsNullOrEmpty(path))
                .Distinct(PathComparer)
                .ToList();

            int saved = SaveMaterialOverrides(materialPaths, logResult: true);
            if (saved == 0)
                Debug.LogWarning("[Mmd4mMaterialOverrides] Select one or more Mmd4m materials under a Materials folder before saving overrides.");
        }

        [MenuItem(SaveMenuPath, true)]
        private static bool CanSaveSelectedMaterialOverrides()
        {
            return Selection.objects.OfType<Material>().Any(material =>
                TryGetModelDirectory(AssetDatabase.GetAssetPath(material), out _));
        }

        [MenuItem(LoadMenuPath)]
        public static void LoadSelectedMaterialOverrides()
        {
            var overridePaths = CollectOverridePathsFromSelection(fallbackToAll: true);
            int changed = ApplyOverrideAssets(overridePaths, saveAssets: true, logResult: true);
            if (changed == 0)
                Debug.Log("[Mmd4mMaterialOverrides] Material overrides loaded; no material changes were needed.");
        }

        public static int SaveMaterialOverrides(IEnumerable<string> materialPaths, bool logResult)
        {
            // 覆盖 asset 放在"模型目录"下,不是放在全局目录。这样删除/移动一个模型时,
            // 它的 override 配置会自然跟着模型资产走。
            var groups = new Dictionary<string, List<Material>>(PathComparer);
            foreach (string materialPath in materialPaths ?? Array.Empty<string>())
            {
                if (!TryGetModelDirectory(materialPath, out var modelDirectory)) continue;
                var material = AssetDatabase.LoadAssetAtPath<Material>(materialPath);
                if (material == null) continue;

                if (!groups.TryGetValue(modelDirectory, out var list))
                {
                    list = new List<Material>();
                    groups.Add(modelDirectory, list);
                }
                list.Add(material);
            }

            int savedEntries = 0;
            foreach (var pair in groups)
            {
                var set = GetOrCreateOverrideSet(pair.Key);
                foreach (var material in pair.Value)
                {
                    UpsertEntry(set, material);
                    savedEntries++;
                }

                set.Version = Mmd4mMaterialOverrideSet.CurrentVersion;
                set.Entries.Sort((a, b) => string.Compare(a.materialPath, b.materialPath, StringComparison.OrdinalIgnoreCase));
                EditorUtility.SetDirty(set);
            }

            if (savedEntries > 0)
            {
                AssetDatabase.SaveAssets();
                if (logResult)
                    Debug.Log($"[Mmd4mMaterialOverrides] Saved {savedEntries} material override(s) into {groups.Count} asset file(s).");
            }

            return savedEntries;
        }

        internal static void QueueLoadAfterImport(string[] importedAssets)
        {
            if (s_isApplying || s_importLoadQueued) return;
            if (!ContainsRelatedImport(importedAssets)) return;

            // AssetPostprocessor 回调里直接改材质容易撞上 Unity 正在导入/刷新资产的窗口,
            // 所以丢到 delayCall,等本轮导入结束再统一重放一次。
            s_importLoadQueued = true;
            EditorApplication.delayCall += () =>
            {
                s_importLoadQueued = false;
                ApplyAllOverrides(saveAssets: true, logResult: false);
            };
        }

        private static void AutoLoadAfterStartup()
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            if (EditorApplication.timeSinceStartup - s_startupTime < StartupDelaySeconds) return;

            // 启动阶段 MMD4Mecanim 也可能还在排自己的初始化。延迟几秒只执行一次,
            // 让我们的覆盖尽量排在插件初始化之后。
            EditorApplication.update -= AutoLoadAfterStartup;
            ApplyAllOverrides(saveAssets: true, logResult: true);
        }

        private static int ApplyAllOverrides(bool saveAssets, bool logResult)
        {
            return ApplyOverrideAssets(FindAllOverrideAssetPaths(), saveAssets, logResult);
        }

        private static int ApplyOverrideAssets(IEnumerable<string> overridePaths, bool saveAssets, bool logResult)
        {
            int changed = 0;
            s_isApplying = true;
            try
            {
                foreach (string overridePath in overridePaths.Distinct(PathComparer))
                {
                    var set = AssetDatabase.LoadAssetAtPath<Mmd4mMaterialOverrideSet>(overridePath);
                    if (set == null) continue;
                    changed += ApplyOverrideSet(set);
                }
            }
            finally
            {
                s_isApplying = false;
            }

            if (changed > 0 && saveAssets)
                AssetDatabase.SaveAssets();

            if (logResult && changed > 0)
                Debug.Log($"[Mmd4mMaterialOverrides] Applied {changed} material override(s).");

            return changed;
        }

        private static int ApplyOverrideSet(Mmd4mMaterialOverrideSet set)
        {
            int changed = 0;
            foreach (var entry in set.Entries)
            {
                if (ApplyEntry(entry)) changed++;
            }
            return changed;
        }

        private static bool ApplyEntry(Mmd4mMaterialOverrideEntry entry)
        {
            // 先用 GUID 找资产,GUID 失效时再用保存时的路径兜底。路径主要给人工读 asset 和临时恢复用。
            var material = LoadByGuidOrPath<Material>(entry.materialGuid, entry.materialPath);
            if (material == null)
            {
                Debug.LogWarning($"[Mmd4mMaterialOverrides] Material not found: {entry.materialPath}");
                return false;
            }

            var shader = LoadByGuidOrPath<Shader>(entry.shaderGuid, entry.shaderPath);
            if (shader == null && !string.IsNullOrEmpty(entry.shaderName))
                shader = Shader.Find(entry.shaderName);
            if (shader == null)
            {
                Debug.LogWarning($"[Mmd4mMaterialOverrides] Shader not found for material {entry.materialPath}: {entry.shaderName}");
                return false;
            }

            bool changed = false;
            // 目前只保存 shader / renderQueue / keywords。颜色、贴图这类参数通常由 MMD4Mecanim
            // 生成材质本身管理,这里不抢所有权,避免把插件本该更新的贴图路径锁死。
            if (material.shader != shader)
            {
                material.shader = shader;
                changed = true;
            }

            if (material.renderQueue != entry.renderQueue)
            {
                material.renderQueue = entry.renderQueue;
                changed = true;
            }

            var keywords = entry.shaderKeywords ?? EmptyKeywords;
            if (!KeywordSetsEqual(material.shaderKeywords, keywords))
            {
                material.shaderKeywords = keywords;
                changed = true;
            }

            if (changed)
                EditorUtility.SetDirty(material);

            return changed;
        }

        private static void UpsertEntry(Mmd4mMaterialOverrideSet set, Material material)
        {
            // Save 是 upsert:同一个材质重复保存时更新旧 entry,不会在 asset 里越存越多。
            string materialPath = AssetDatabase.GetAssetPath(material);
            string materialGuid = AssetDatabase.AssetPathToGUID(materialPath);
            var entry = set.Entries.FirstOrDefault(e => e.materialGuid == materialGuid);
            if (entry == null)
            {
                entry = new Mmd4mMaterialOverrideEntry();
                set.Entries.Add(entry);
            }

            entry.materialGuid = materialGuid;
            entry.materialPath = materialPath;

            Shader shader = material.shader;
            string shaderPath = shader != null ? AssetDatabase.GetAssetPath(shader) : string.Empty;
            entry.shaderGuid = !string.IsNullOrEmpty(shaderPath) ? AssetDatabase.AssetPathToGUID(shaderPath) : string.Empty;
            entry.shaderPath = shaderPath;
            entry.shaderName = shader != null ? shader.name : string.Empty;
            entry.renderQueue = material.renderQueue;
            entry.shaderKeywords = (material.shaderKeywords ?? EmptyKeywords)
                .Distinct()
                .OrderBy(keyword => keyword, StringComparer.Ordinal)
                .ToArray();
        }

        private static Mmd4mMaterialOverrideSet GetOrCreateOverrideSet(string modelDirectory)
        {
            string assetPath = GetOverrideAssetPath(modelDirectory);
            var set = AssetDatabase.LoadAssetAtPath<Mmd4mMaterialOverrideSet>(assetPath);
            if (set != null) return set;

            set = ScriptableObject.CreateInstance<Mmd4mMaterialOverrideSet>();
            AssetDatabase.CreateAsset(set, assetPath);
            return set;
        }

        private static List<string> CollectOverridePathsFromSelection(bool fallbackToAll)
        {
            // Load 菜单支持多种选中对象:
            //   - 直接选 override asset:只加载它。
            //   - 选某个材质:加载该材质所属模型目录下的 override asset。
            //   - 选模型目录/Materials 目录:加载该目录及子模型下的 override asset。
            var paths = new HashSet<string>(PathComparer);
            foreach (var obj in Selection.objects)
            {
                string path = AssetDatabase.GetAssetPath(obj);
                if (string.IsNullOrEmpty(path)) continue;

                if (obj is Mmd4mMaterialOverrideSet)
                {
                    paths.Add(path);
                    continue;
                }

                if (obj is Material && TryGetModelDirectory(path, out var modelDirectory))
                {
                    AddOverrideIfExists(paths, GetOverrideAssetPath(modelDirectory));
                    continue;
                }

                if (AssetDatabase.IsValidFolder(path))
                {
                    AddOverridePathsFromFolder(paths, path);
                    continue;
                }

                string directory = Path.GetDirectoryName(path)?.Replace('\\', '/');
                if (!string.IsNullOrEmpty(directory))
                    AddOverridePathsFromFolder(paths, directory);
            }

            if (paths.Count == 0 && fallbackToAll)
                paths.UnionWith(FindAllOverrideAssetPaths());

            return paths.ToList();
        }

        private static void AddOverridePathsFromFolder(HashSet<string> paths, string folder)
        {
            string normalized = NormalizePath(folder);
            if (PathComparer.Equals(Path.GetFileName(normalized), MaterialsFolderName))
                normalized = Path.GetDirectoryName(normalized)?.Replace('\\', '/') ?? normalized;

            AddOverrideIfExists(paths, GetOverrideAssetPath(normalized));

            if (!normalized.StartsWith(RootPath, StringComparison.OrdinalIgnoreCase)) return;
            foreach (string childPath in FindAllOverrideAssetPaths(new[] { normalized }))
                paths.Add(childPath);
        }

        private static void AddOverrideIfExists(HashSet<string> paths, string path)
        {
            if (File.Exists(path)) paths.Add(path);
        }

        private static List<string> FindAllOverrideAssetPaths(string[] searchFolders = null)
        {
            string[] folders = searchFolders ?? new[] { RootPath };
            return AssetDatabase.FindAssets($"t:{nameof(Mmd4mMaterialOverrideSet)}", folders)
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(path => !string.IsNullOrEmpty(path))
                .Distinct(PathComparer)
                .ToList();
        }

        private static bool TryGetModelDirectory(string materialPath, out string modelDirectory)
        {
            modelDirectory = null;
            string normalized = NormalizePath(materialPath);
            if (!normalized.StartsWith(RootPath + "/", StringComparison.OrdinalIgnoreCase)) return false;

            // 约定只保存 Assets/GameAssets/Models/Mmd4m/<Model>/Materials/*.mat。
            // 这样普通项目材质不会被这个工具误收进 MMD 覆盖资产。
            string marker = "/" + MaterialsFolderName + "/";
            int markerIndex = normalized.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (markerIndex < 0 || !normalized.EndsWith(".mat", StringComparison.OrdinalIgnoreCase)) return false;

            modelDirectory = normalized.Substring(0, markerIndex);
            return true;
        }

        private static string GetOverrideAssetPath(string modelDirectory)
        {
            return NormalizePath(modelDirectory).TrimEnd('/') + "/" + OverrideAssetName;
        }

        private static T LoadByGuidOrPath<T>(string guid, string path) where T : UnityEngine.Object
        {
            if (!string.IsNullOrEmpty(guid))
            {
                string guidPath = AssetDatabase.GUIDToAssetPath(guid);
                if (!string.IsNullOrEmpty(guidPath))
                {
                    var byGuid = AssetDatabase.LoadAssetAtPath<T>(guidPath);
                    if (byGuid != null) return byGuid;
                }
            }

            return !string.IsNullOrEmpty(path)
                ? AssetDatabase.LoadAssetAtPath<T>(path)
                : null;
        }

        private static bool ContainsRelatedImport(IEnumerable<string> importedAssets)
        {
            foreach (string path in importedAssets ?? Array.Empty<string>())
            {
                string normalized = NormalizePath(path);
                if (!normalized.StartsWith(RootPath + "/", StringComparison.OrdinalIgnoreCase)) continue;
                if (normalized.EndsWith(".mat", StringComparison.OrdinalIgnoreCase)) return true;
                if (normalized.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase)) return true;
                if (normalized.EndsWith(OverrideAssetName, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static bool KeywordSetsEqual(string[] a, string[] b)
        {
            var left = new HashSet<string>(a ?? EmptyKeywords, StringComparer.Ordinal);
            var right = new HashSet<string>(b ?? EmptyKeywords, StringComparer.Ordinal);
            return left.SetEquals(right);
        }

        private static string NormalizePath(string path)
        {
            return (path ?? string.Empty).Replace('\\', '/');
        }
    }

    public sealed class Mmd4mMaterialOverridePostprocessor : AssetPostprocessor
    {
        private static void OnPostprocessAllAssets(
            string[] importedAssets,
            string[] deletedAssets,
            string[] movedAssets,
            string[] movedFromAssetPaths)
        {
            Mmd4mMaterialOverrideTools.QueueLoadAfterImport(importedAssets);
        }
    }
}
