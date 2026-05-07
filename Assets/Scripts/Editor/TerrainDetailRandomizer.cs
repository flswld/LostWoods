// 一键给选中的 Terrain 随机生成 Detail(草/花)。
//
// 用法: 菜单 Tools → Terrain → Detail Randomizer 打开窗口,把场景里的 Terrain
// 拖到 Terrain 字段,勾选要生成的 Detail layer,调好参数,点"生成"。
//
// 算法: 用 Perlin 噪声给每个 Detail Patch 生成一个 0-1 的密度因子;
// 噪声值低于 (1 - Coverage) 的格子留空 → 形成"草地有疏密、有空地"的自然分布。
// 不同 Detail layer 用不同的噪声偏移,互相错开。
using UnityEditor;
using UnityEngine;

namespace LostWoods.Game.Editor
{
    public sealed class TerrainDetailRandomizer : EditorWindow
    {
        private Terrain _terrain;
        private bool[]  _enabled = new bool[0];
        private float[] _strength = new float[0];   // 每个 layer 的密度系数 (0-1)
        private float   _noiseScale = 0.05f;        // 噪声粒度: 越小斑块越大
        private float   _coverage   = 0.7f;         // 总覆盖率: 1=铺满, 0=空
        private int     _maxPerCell = 16;           // 每个 detail patch 最多放几株 (Unity 上限 16)
        private int     _seed       = 12345;
        private bool    _additive   = false;        // true: 在现有基础上叠加; false: 覆盖

        [MenuItem("Tools/Terrain/Detail Randomizer")]
        private static void Open()
        {
            GetWindow<TerrainDetailRandomizer>("Detail Randomizer");
        }

        private void OnEnable()
        {
            // 默认选当前激活 Terrain
            if (_terrain == null && Selection.activeGameObject != null)
                _terrain = Selection.activeGameObject.GetComponent<Terrain>();
        }

        private void OnGUI()
        {
            EditorGUILayout.Space();
            _terrain = (Terrain)EditorGUILayout.ObjectField("Terrain", _terrain, typeof(Terrain), true);
            if (_terrain == null)
            {
                EditorGUILayout.HelpBox("把场景里的 Terrain 拖到上面", MessageType.Info);
                return;
            }

            var data   = _terrain.terrainData;
            var protos = data.detailPrototypes;
            if (protos == null || protos.Length == 0)
            {
                EditorGUILayout.HelpBox("Terrain 上还没添加任何 Detail Prototype，先在 Paint Details 里 Add Detail Mesh", MessageType.Warning);
                return;
            }

            // 同步勾选/强度数组到 prototype 数量(可能在 Paint Details 里增删)
            if (_enabled.Length != protos.Length)
            {
                System.Array.Resize(ref _enabled,  protos.Length);
                System.Array.Resize(ref _strength, protos.Length);
                for (int i = 0; i < protos.Length; i++)
                {
                    _enabled[i] = true;
                    if (_strength[i] <= 0f) _strength[i] = 1f;
                }
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("勾选要生成的 Detail Layer", EditorStyles.boldLabel);
            for (int i = 0; i < protos.Length; i++)
            {
                EditorGUILayout.BeginHorizontal();
                _enabled[i] = EditorGUILayout.Toggle(_enabled[i], GUILayout.Width(20));
                string name = protos[i].prototype != null ? protos[i].prototype.name : $"Layer {i}";
                EditorGUILayout.LabelField(name, GUILayout.Width(160));
                using (new EditorGUI.DisabledScope(!_enabled[i]))
                    _strength[i] = EditorGUILayout.Slider("密度", _strength[i], 0f, 1f);
                EditorGUILayout.EndHorizontal();
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("分布参数", EditorStyles.boldLabel);
            _noiseScale = EditorGUILayout.Slider(new GUIContent("噪声粒度", "越小斑块越大"),  _noiseScale, 0.005f, 0.3f);
            _coverage   = EditorGUILayout.Slider(new GUIContent("总覆盖率", "1=铺满, 0=空"),  _coverage, 0f, 1f);
            _maxPerCell = EditorGUILayout.IntSlider(new GUIContent("每格最大株数", "Unity 限制 16"), _maxPerCell, 1, 16);
            _seed       = EditorGUILayout.IntField("随机种子", _seed);
            _additive   = EditorGUILayout.Toggle(new GUIContent("叠加模式", "勾选: 在现有基础上添加; 不勾: 覆盖现有"), _additive);

            EditorGUILayout.Space();
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("随机种子", GUILayout.Width(80)))
                _seed = Random.Range(0, int.MaxValue);
            if (GUILayout.Button("生成", GUILayout.Height(28)))
                Generate();
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space();
            if (GUILayout.Button("清空所有 Detail", GUILayout.Height(22)))
            {
                if (EditorUtility.DisplayDialog("清空 Detail", "确定要清空 Terrain 上所有 Detail 吗?(只清 detail,不影响 tree 和 splat)", "清空", "取消"))
                    Clear();
            }
        }

        private void Generate()
        {
            var data = _terrain.terrainData;
            int w = data.detailWidth;
            int h = data.detailHeight;
            // 用 Unity 的 Random 而不是 System.Random,因为我们只在 detail count 上加微抖动,不需要严格统计性
            Random.InitState(_seed);

            Undo.RegisterCompleteObjectUndo(data, "Randomize Terrain Detail");

            int totalChanged = 0;
            for (int layer = 0; layer < _enabled.Length; layer++)
            {
                if (!_enabled[layer]) continue;

                int[,] map = _additive
                    ? data.GetDetailLayer(0, 0, w, h, layer)
                    : new int[h, w];

                // 给每个 layer 一个独立的噪声偏移,让分布互相错开
                float layerOffsetX = layer * 137.13f;
                float layerOffsetY = layer * 71.71f;

                for (int y = 0; y < h; y++)
                {
                    for (int x = 0; x < w; x++)
                    {
                        float n = Mathf.PerlinNoise(
                            (x + layerOffsetX + _seed * 0.001f) * _noiseScale,
                            (y + layerOffsetY + _seed * 0.001f) * _noiseScale);
                        float threshold = 1f - _coverage;
                        if (n < threshold) continue;

                        // 噪声只决定 "有/无",密度由 strength 主导:
                        //   strength=1 → 每个 "有" 的格子都接近上限(70%-100% maxPerCell);
                        //   strength=0.5 → 每个 "有" 的格子约 50% 上限。
                        // 这样手感跟 Paint Details 画笔 Opacity=1 / Target Strength=1 一致。
                        float local   = (n - threshold) / Mathf.Max(_coverage, 0.001f);  // 0-1, 仅做点缀变化
                        float density = Mathf.Lerp(0.7f, 1f, local) * _strength[layer];
                        int   add     = Mathf.RoundToInt(density * _maxPerCell);
                        // 加 ±1 株的随机抖动,避免边缘太"切"
                        add = Mathf.Clamp(add + Random.Range(-1, 2), 0, _maxPerCell);
                        if (add <= 0) continue;

                        map[y, x] = Mathf.Clamp(map[y, x] + add, 0, _maxPerCell);
                        totalChanged++;
                    }
                }
                data.SetDetailLayer(0, 0, layer, map);
            }

            EditorUtility.SetDirty(data);
            Debug.Log($"[TerrainDetailRandomizer] generated detail on {totalChanged} cells across {_enabled.Length} layer(s)");
        }

        private void Clear()
        {
            var data = _terrain.terrainData;
            int w = data.detailWidth;
            int h = data.detailHeight;
            var empty = new int[h, w];

            Undo.RegisterCompleteObjectUndo(data, "Clear Terrain Detail");
            for (int layer = 0; layer < data.detailPrototypes.Length; layer++)
                data.SetDetailLayer(0, 0, layer, empty);
            EditorUtility.SetDirty(data);
            Debug.Log("[TerrainDetailRandomizer] cleared all detail layers");
        }
    }
}
