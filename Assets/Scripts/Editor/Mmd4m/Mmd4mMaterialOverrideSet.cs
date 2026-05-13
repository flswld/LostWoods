// MMD4Mecanim 材质覆盖配置资产。
//
// MMD4Mecanim 在 Unity 启动/导入模型时可能重写 FBX 生成材质,导致手动调过的 shader/renderQueue
// 被恢复。这个 ScriptableObject 放在每个模型目录下,记录"最终希望保留的材质状态",
// Mmd4mMaterialOverrideTools 会在启动后和导入后按它重放覆盖。
using System;
using System.Collections.Generic;
using UnityEngine;

namespace LostWoods.Editor
{
    [Serializable]
    public sealed class Mmd4mMaterialOverrideEntry
    {
        // 同时保存 GUID 和路径:GUID 抗重命名,路径方便人工排查 asset 里记录了哪个材质。
        public string materialGuid;
        public string materialPath;
        public string shaderGuid;
        public string shaderPath;
        public string shaderName;
        public int renderQueue;
        public string[] shaderKeywords = Array.Empty<string>();
    }

    // MMD4Mecanim 启动时会重新初始化 FBX 生成材质。这个资产记录"最终想要的材质状态",
    // 后处理工具按它重放,不依赖 git 或上一次启动前的临时文件内容。
    public sealed class Mmd4mMaterialOverrideSet : ScriptableObject
    {
        public const int CurrentVersion = 1;

        [SerializeField] private int version = CurrentVersion;
        [SerializeField] private List<Mmd4mMaterialOverrideEntry> entries = new List<Mmd4mMaterialOverrideEntry>();

        public int Version
        {
            get => version;
            set => version = value;
        }

        public List<Mmd4mMaterialOverrideEntry> Entries => entries;
    }
}
