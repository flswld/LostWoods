using System.Collections.Generic;
using UnityEngine;

namespace LostWoods.Net.Hk4e.SceneEntity
{
    // CSV format: avatar_id,prefab_suffix,description
    // Runtime path = "Prefabs/Local_Player_Mmd4m_<suffix>" on Windows, "Prefabs/Local_Player_Normal_<suffix>" on Android.
    public static class AvatarPrefabTable
    {
        private const string ResourcePath = "Config/AvatarPrefabMap";
        private static Dictionary<uint, string> s_idToSuffix;
        private static bool s_loaded;

        public static bool TryGetPrefabPath(uint avatarId, out string resourcePath)
        {
            EnsureLoaded();
            resourcePath = null;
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

        private static void EnsureLoaded()
        {
            if (s_loaded) return;
            s_loaded = true;

            var asset = Resources.Load<TextAsset>(ResourcePath);
            if (asset == null)
            {
                Debug.LogError($"[AvatarPrefabTable] missing Resources/{ResourcePath}.csv");
                s_idToSuffix = new Dictionary<uint, string>();
                return;
            }

            s_idToSuffix = new Dictionary<uint, string>();
            var lines = asset.text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (line.Length == 0) continue;
                if (i == 0 && line.StartsWith("avatar_id")) continue; // header
                var cols = line.Split(',');
                if (cols.Length < 2) continue;
                if (!uint.TryParse(cols[0].Trim(), out var avatarId)) continue;
                var suffix = cols[1].Trim();
                if (suffix.Length == 0) continue;
                s_idToSuffix[avatarId] = suffix;
            }
            Debug.Log($"[AvatarPrefabTable] loaded {s_idToSuffix.Count} avatar mappings");
        }
    }
}
