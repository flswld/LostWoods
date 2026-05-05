using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using LostWoods;

namespace LostWoods.Game
{
    // CSV 格式: avatar_id,prefab_suffix,description
    // 运行时路径 = Windows 下 "Prefabs/Local_Player_Mmd4m_<suffix>",Android 下 "Prefabs/Local_Player_Normal_<suffix>"。
    //
    // CSV 放在 StreamingAssets/Config/AvatarPrefabMap.csv。EntityManager.Awake 启动时触发
    // LoadAsync;TryGetPrefabPath 保持同步以便走每次 spawn 的热路径。KCP 登录握手会在第一次
    // Appear 到来前留出多秒的预加载时间窗口,所以 SpawnOne 用到这张表时它一定已经加载完毕。
    public static class AvatarPrefabTable
    {
        private const string StreamingPath = "Config/AvatarPrefabMap.csv";
        private static Dictionary<uint, string> s_idToSuffix;
        private static bool s_loaded;

        public static bool IsLoaded => s_loaded;

        public static IEnumerator LoadAsync()
        {
            if (s_loaded) yield break;

            string text = null;
            string error = null;
            yield return StreamingAssetsLoader.LoadText(StreamingPath, (t, e) => { text = t; error = e; });
            if (error != null)
            {
                Debug.LogError($"[AvatarPrefabTable] load StreamingAssets/{StreamingPath}: {error}");
                s_idToSuffix = new Dictionary<uint, string>();
                s_loaded = true;
                yield break;
            }

            s_idToSuffix = new Dictionary<uint, string>();
            var lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (line.Length == 0) continue;
                if (i == 0 && line.StartsWith("avatar_id")) continue; // 表头
                var cols = line.Split(',');
                if (cols.Length < 2) continue;
                if (!uint.TryParse(cols[0].Trim(), out var avatarId)) continue;
                var suffix = cols[1].Trim();
                if (suffix.Length == 0) continue;
                s_idToSuffix[avatarId] = suffix;
            }
            s_loaded = true;
            Debug.Log($"[AvatarPrefabTable] loaded {s_idToSuffix.Count} avatar mappings");
        }

        public static bool TryGetPrefabPath(uint avatarId, out string resourcePath)
        {
            resourcePath = null;
            if (!s_loaded)
            {
                Debug.LogWarning("[AvatarPrefabTable] TryGetPrefabPath called before LoadAsync finished");
                return false;
            }
            if (s_idToSuffix == null || !s_idToSuffix.TryGetValue(avatarId, out var suffix))
                return false;
            resourcePath = BuildPath(suffix);
            return true;
        }

        public static string BuildPath(string suffix)
        {
            string prefix = (Application.platform == RuntimePlatform.Android)
                ? "Prefabs/Local_Player_Normal_"
                : "Prefabs/Local_Player_Mmd4m_";
            return prefix + suffix;
        }
    }
}
