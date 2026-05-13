// avatar id → Resources prefab 路径的运行时映射表。
//
// 表数据来自 StreamingAssets/Config/AvatarPrefabMap.csv,方便不重编译代码就增删客户端支持的角色。
// 同一个 suffix 会按平台分流:
//   - Windows/Editor 桌面分支加载 Player_Mmd4m_<suffix>,走 MMD4Mecanim 物理。
//   - Android Build Target 加载 Player_Normal_<suffix>,走 Magica Cloth / normal shader 分支。
//
// 这张表也是"客户端是否支持某个 avatar id"的权威来源。AvatarSwitcher 会用它过滤可切角色,
// EntityManager.SpawnOne 则用它决定是否能实例化服务端下发的实体。
using System.Collections;
using LostWoods.Core;
using System.Collections.Generic;
using UnityEngine;

namespace LostWoods.Game
{
    // CSV 格式: avatar_id,prefab_suffix,description。
    // CSV 放在 StreamingAssets/Config/AvatarPrefabMap.csv。EntityManager.Awake 启动时触发
    // LoadAsync;TryGetPrefabPath 保持同步以便走每次 spawn 的热路径。KCP 登录握手会在第一次
    // Appear 到来前留出多秒的预加载时间窗口,所以 SpawnOne 用到这张表时它一定已经加载完毕。
    public static class AvatarPrefabTable
    {
        private const string StreamingPath = "Config/AvatarPrefabMap.csv";
        private static readonly List<uint> s_emptyAvatarIds = new List<uint>(0);
        private static Dictionary<uint, string> s_idToSuffix;
        private static List<uint> s_avatarIds;
        private static bool s_loaded;

        public static bool IsLoaded => s_loaded;
        public static IReadOnlyList<uint> SupportedAvatarIds => s_avatarIds ?? s_emptyAvatarIds;
        public static bool UsesNormalPrefabs
        {
            get
            {
#if UNITY_ANDROID
                return true;
#else
                return false;
#endif
            }
        }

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
            s_avatarIds = new List<uint>();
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
                if (!s_idToSuffix.ContainsKey(avatarId)) s_avatarIds.Add(avatarId);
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

        public static bool IsSupportedAvatarId(uint avatarId)
        {
            return s_loaded && s_idToSuffix != null && s_idToSuffix.ContainsKey(avatarId);
        }

        public static string BuildPath(string suffix)
        {
#if UNITY_ANDROID
            string prefix = "Prefabs/Player_Normal_";
#else
            string prefix = "Prefabs/Player_Mmd4m_";
#endif
            return prefix + suffix;
        }
    }
}
