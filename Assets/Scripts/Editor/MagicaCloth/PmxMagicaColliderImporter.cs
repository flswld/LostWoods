// 从 PMX 模型里读取刚体碰撞体,并转换成 Magica Cloth 可用的 Collider。
//
// 用法:
// 1. 菜单 Tools/Magica Cloth/Import PMX Colliders 打开窗口
// 2. 把 Normal prefab 或场景里的角色根节点拖到 Target Root
// 3. 把同源的 .pmx 文件拖到 PMX File
// 4. 保持默认只导入 Bone-follow 刚体,点击 Generate Colliders
//
// 当前版本会做两件事:
// 1. 类型 0(Bone-follow)刚体 -> Magica Sphere/Capsule Collider
// 2. 类型 1/2(动态)刚体绑定骨骼 -> 推断 Hair/Skirt/Accessory 的 MagicaBoneCloth Root List
//
// 注意: 脚本只生成配置,不会自动点 Magica Inspector 的 [Create] 烘焙 ClothData。
// 生成后先检查 Root List 分类是否合理,再手动 [Create]。
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using MagicaCloth;
using UnityEditor;
using UnityEngine;
using UnityObject = UnityEngine.Object;

namespace LostWoods.Editor
{
    public sealed class PmxMagicaColliderImporter : EditorWindow
    {
        private const string MenuPath = "Tools/Magica Cloth/Import PMX Colliders";
        private const string DefaultContainerName = "_PmxMagicaDefaultColliders";

        // 这里只保留 CATS/mmd_tools 对骨骼名影响最大的词条,用于 PMX 骨骼名和 CATS 导出的 FBX 骨骼名互相匹配。
        private static readonly (string From, string To)[] CatsBoneTokenReplacements =
        {
            ("全ての親", "ParentNode"),
            ("操作中心", "ControlNode"),
            ("センター", "Center"),
            ("ｾﾝﾀｰ", "Center"),
            ("上半身", "UpperBody"),
            ("下半身", "LowerBody"),
            ("前髪", "FrontHair"),
            ("横髪", "SideHair"),
            ("三つ編み", "Braid"),
            ("ツインテ", "Twintail"),
            ("おさげ", "Pigtail"),
            ("もみあげ", "Sideburn"),
            ("あほ毛", "Antenna"),
            ("アホ毛", "Antenna"),
            ("スカート", "Skirt"),
            ("ｽｶｰﾄ", "Skirt"),
            ("スカト", "Skirt"),
            ("裙子", "Skirt"),
            ("腰布", "Skirt"),
            ("袖口", "Wristband"),
            ("胸補助", "BreastSupport"),
            ("胸押さえ", "BreastGuard"),
            ("手首", "Wrist"),
            ("足首", "Ankle"),
            ("鎖骨", "Clavicle"),
            ("ネクタイ", "Necktie"),
            ("ﾈｸﾀｲ", "Necktie"),
            ("リボン", "Ribbon"),
            ("飾り", "Accessory"),
            ("イヤリング", "Earring"),
            ("帽子", "Hat"),
            ("蝶", "Butterfly"),
            ("結", "Connection"),
            ("结", "Connection"),
            ("髪", "Hair"),
            ("髮", "Hair"),
            ("发", "Hair"),
            ("頭", "Head"),
            ("头", "Head"),
            ("耳", "Ear"),
            ("首", "Neck"),
            ("ひじ", "Elbow"),
            ("ひざ", "Knee"),
            ("腰", "Waist"),
            ("外", "Outside"),
            ("小辫子", "SmallBraid"),
            ("辫子", "Braid"),
            ("辫", "Braid"),
            ("字", "Character"),
            ("胸", "Breast"),
            ("おっぱい", "Breast"),
            ("乳", "Breast"),
            ("肩", "Shoulder"),
            ("腕", "Arm"),
            ("うで", "Arm"),
            ("肘", "Elbow"),
            ("手", "Hand"),
            ("腿", "Thigh"),
            ("足", "Leg"),
            ("袖", "Sleeve"),
            ("裾", "Skirt"),
            ("裙", "Skirt"),
            ("帯", "Band"),
            ("带", "Band"),
            ("紐", "String"),
            ("調整", "Adjustment"),
            ("前", "Front"),
            ("後ろ", "Back"),
            ("後", "Back"),
            ("后", "Back"),
            ("左", "Left"),
            ("右", "Right"),
            ("横", "Side"),
            ("中", "Middle"),
            ("上", "Upper"),
            ("下", "Lower"),
            ("先", "Tip"),
            ("親", "Parent"),
            ("根", "Base"),
            ("毛", "Strand"),
            ("尾", "Tail"),
            ("ボーン", "Bone"),
            ("０", "0"),
            ("１", "1"),
            ("２", "2"),
            ("３", "3"),
            ("４", "4"),
            ("５", "5"),
            ("６", "6"),
            ("７", "7"),
            ("８", "8"),
            ("９", "9"),
            ("＿", "_"),
            ("－", "-")
        };

        private GameObject _targetRoot;
        private DefaultAsset _pmxAsset;
        private float _modelScale = 0.08f;
        private float _minRadius = 0.005f;
        private bool _mirrorX = true;
        private bool _attachToBones = true;
        private bool _replaceExisting = true;
        private bool _assignToBoneCloths = true;
        private bool _includeBoneRigidBodies = true;
        private bool _includePhysicsRigidBodies;
        private bool _includePhysicsAndBoneRigidBodies;
        private bool _approximateBoxes = true;
        private bool _createBoneCloths = true;
        private bool _replaceExistingBoneCloths = true;
        private string _containerName = DefaultContainerName;
        private Vector2 _scroll;
        private string _lastSummary = "尚未解析 PMX。";

        [MenuItem(MenuPath)]
        private static void Open()
        {
            GetWindow<PmxMagicaColliderImporter>("PMX Colliders");
        }

        private void OnEnable()
        {
            if (_targetRoot == null && Selection.activeGameObject != null)
                _targetRoot = Selection.activeGameObject;

            if (_pmxAsset == null && Selection.activeObject is DefaultAsset asset)
            {
                var path = AssetDatabase.GetAssetPath(asset);
                if (IsPmxPath(path))
                    _pmxAsset = asset;
            }
        }

        private void OnGUI()
        {
            _scroll = EditorGUILayout.BeginScrollView(_scroll);

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("输入", EditorStyles.boldLabel);
            _targetRoot = (GameObject)EditorGUILayout.ObjectField(
                new GUIContent("Target Root", "Normal prefab 资产或场景里的角色根节点。"),
                _targetRoot,
                typeof(GameObject),
                true);
            _pmxAsset = (DefaultAsset)EditorGUILayout.ObjectField(
                new GUIContent("PMX File", "同源 PMX 文件。Unity 会把 .pmx 当 DefaultAsset 导入。"),
                _pmxAsset,
                typeof(DefaultAsset),
                false);

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("转换参数", EditorStyles.boldLabel);
            _modelScale = EditorGUILayout.FloatField(
                new GUIContent("Model Scale", "PMX 单位到 Unity 单位的缩放。MMD4Mecanim 常见值是 0.08。"),
                _modelScale);
            _minRadius = EditorGUILayout.FloatField(
                new GUIContent("Min Radius", "避免过小碰撞体在 Magica 里几乎不可见。"),
                _minRadius);
            _mirrorX = EditorGUILayout.Toggle(
                new GUIContent("Mirror X", "常见 PMX -> Unity 坐标转换会翻转 X。若碰撞体左右反了就关掉。"),
                _mirrorX);
            _attachToBones = EditorGUILayout.Toggle(
                new GUIContent("Attach To Bones", "按 PMX 刚体绑定骨骼挂到对应 Transform 下。"),
                _attachToBones);
            _replaceExisting = EditorGUILayout.Toggle(
                new GUIContent("Replace Existing", "生成前删除同名容器,避免重复导入。"),
                _replaceExisting);
            _assignToBoneCloths = EditorGUILayout.Toggle(
                new GUIContent("Assign To BoneCloth", "把生成的 Collider 填进现有 MagicaBoneCloth 的 ColliderList。"),
                _assignToBoneCloths);
            _containerName = EditorGUILayout.TextField(
                new GUIContent("Default Container Name", "Attach To Bones 开启时,这里只收纳未匹配到骨骼的碰撞体;关闭时则收纳全部碰撞体。"),
                string.IsNullOrWhiteSpace(_containerName) ? DefaultContainerName : _containerName);

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("导入哪些 PMX 刚体", EditorStyles.boldLabel);
            _includeBoneRigidBodies = EditorGUILayout.Toggle(
                new GUIContent("Bone-follow", "PMX 刚体类型 0,通常是身体/腿/头等碰撞体。建议默认只勾这个。"),
                _includeBoneRigidBodies);
            _includePhysicsRigidBodies = EditorGUILayout.Toggle(
                new GUIContent("Physics", "PMX 刚体类型 1,通常是头发/裙摆动态刚体。一般不适合直接当 Magica collider。"),
                _includePhysicsRigidBodies);
            _includePhysicsAndBoneRigidBodies = EditorGUILayout.Toggle(
                new GUIContent("Physics + Bone", "PMX 刚体类型 2,动态后再回写骨骼。调试时可以导入观察。"),
                _includePhysicsAndBoneRigidBodies);
            _approximateBoxes = EditorGUILayout.Toggle(
                new GUIContent("Approximate Boxes", "Magica 1.x 没有 box collider,用胶囊近似 PMX box。"),
                _approximateBoxes);

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("自动 BoneCloth", EditorStyles.boldLabel);
            _createBoneCloths = EditorGUILayout.ToggleLeft(
                new GUIContent("Create BoneCloths", "从 PMX 动态刚体推断头发/裙摆/饰带 Root List,自动创建 MagicaBoneCloth。"),
                _createBoneCloths);
            using (new EditorGUI.DisabledScope(!_createBoneCloths))
            {
                _replaceExistingBoneCloths = EditorGUILayout.ToggleLeft(
                    new GUIContent("Replace Existing BoneCloths", "删除工具生成的 _MagicaBoneCloth_Hair/_Skirt/_Accessory 后重新创建。"),
                    _replaceExistingBoneCloths);
            }

            EditorGUILayout.Space();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Analyze PMX", GUILayout.Height(26)))
                    Analyze();

                using (new EditorGUI.DisabledScope(!CanGenerate()))
                {
                    if (GUILayout.Button("Generate Colliders", GUILayout.Height(26)))
                        Generate();
                }
            }

            EditorGUILayout.Space();
            EditorGUILayout.HelpBox(_lastSummary, MessageType.Info);

            EditorGUILayout.EndScrollView();
        }

        private bool CanGenerate()
        {
            return _targetRoot != null && GetPmxPath() != null;
        }

        private void Analyze()
        {
            var path = GetPmxPath();
            if (path == null)
            {
                _lastSummary = "请先指定 PMX 文件。";
                return;
            }

            try
            {
                var pmx = PmxParser.Parse(path);
                _lastSummary = BuildAnalyzeSummary(pmx);
                Debug.Log($"[PmxMagicaColliderImporter] analyzed {path}: bones={pmx.Bones.Count}, rigidBodies={pmx.RigidBodies.Count}, joints={pmx.Joints.Count}");
            }
            catch (Exception ex)
            {
                _lastSummary = $"解析失败: {ex.Message}";
                Debug.LogException(ex);
            }
        }

        private void Generate()
        {
            var pmxPath = GetPmxPath();
            if (pmxPath == null || _targetRoot == null)
                return;

            if (_modelScale <= 0f)
            {
                EditorUtility.DisplayDialog("PMX Colliders", "Model Scale 必须大于 0。", "OK");
                return;
            }

            try
            {
                var pmx = PmxParser.Parse(pmxPath);
                var prefabPath = AssetDatabase.GetAssetPath(_targetRoot);

                // Project 里选中 prefab 资产时,必须通过 PrefabUtility 载入内容再保存。
                if (!string.IsNullOrEmpty(prefabPath) &&
                    prefabPath.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) &&
                    PrefabUtility.IsPartOfPrefabAsset(_targetRoot))
                {
                    var contents = PrefabUtility.LoadPrefabContents(prefabPath);
                    try
                    {
                        var result = GenerateIntoRoot(contents, pmx, false);
                        PrefabUtility.SaveAsPrefabAsset(contents, prefabPath);
                        AssetDatabase.SaveAssets();
                        AssetDatabase.Refresh();
                        ReportResult(prefabPath, result);
                    }
                    finally
                    {
                        PrefabUtility.UnloadPrefabContents(contents);
                    }
                }
                else if (!string.IsNullOrEmpty(prefabPath) && prefabPath.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase))
                {
                    EditorUtility.DisplayDialog("PMX Colliders", "不能直接修改 FBX 模型资产。请先创建 prefab,再对 prefab 生成碰撞体。", "OK");
                }
                else
                {
                    Undo.RegisterFullObjectHierarchyUndo(_targetRoot, "Import PMX Magica Colliders");
                    var result = GenerateIntoRoot(_targetRoot, pmx, true);
                    EditorUtility.SetDirty(_targetRoot);
                    ReportResult(_targetRoot.name, result);
                }
            }
            catch (Exception ex)
            {
                _lastSummary = $"生成失败: {ex.Message}";
                Debug.LogException(ex);
                EditorUtility.DisplayDialog("PMX Colliders", $"生成失败:\n{ex.Message}", "OK");
            }
        }

        private ImportResult GenerateIntoRoot(GameObject root, PmxModel pmx, bool registerUndo)
        {
            var result = new ImportResult();
            var boneMap = BuildBoneMap(root.transform);
            CleanupExistingGeneratedColliders(root.transform, registerUndo);
            var container = PrepareContainer(root.transform, registerUndo);
            var generated = new List<GeneratedCollider>();
            var dynamicRootGroups = BuildDynamicRootGroups(pmx, boneMap);

            foreach (var rb in pmx.RigidBodies)
            {
                if (!ShouldImport(rb))
                {
                    result.SkippedByType++;
                    continue;
                }

                var collider = CreateCollider(root.transform, container.transform, boneMap, pmx, rb, registerUndo);
                if (collider == null)
                {
                    result.SkippedByShape++;
                    continue;
                }

                generated.Add(new GeneratedCollider(collider, rb));
                result.Created++;
            }

            if (_createBoneCloths)
                result.CreatedBoneCloths = CreateAutoBoneCloths(root, dynamicRootGroups, registerUndo);

            if (_assignToBoneCloths)
            {
                var assignResult = AssignToBoneCloths(root, pmx, dynamicRootGroups, generated);
                result.AssignedToBoneCloth = assignResult.Assigned;
                result.SkippedByCollisionMask = assignResult.SkippedByCollisionMask;
            }

            result.BoneClothCount = root.GetComponentsInChildren<MagicaBoneCloth>(true).Length;
            result.UnmatchedBones = CountUnmatchedImportedBones(pmx, boneMap);
            return result;
        }

        private GameObject PrepareContainer(Transform root, bool registerUndo)
        {
            string safeName = string.IsNullOrWhiteSpace(_containerName) ? DefaultContainerName : _containerName.Trim();
            var old = root.Find(safeName);
            if (old != null && _replaceExisting)
            {
                if (registerUndo)
                    Undo.DestroyObjectImmediate(old.gameObject);
                else
                    DestroyImmediate(old.gameObject);
            }

            var existing = root.Find(safeName);
            if (existing != null)
                return existing.gameObject;

            var container = new GameObject(safeName);
            if (registerUndo)
                Undo.RegisterCreatedObjectUndo(container, "Create PMX Collider Container");
            container.transform.SetParent(root, false);
            return container;
        }

        private void CleanupExistingGeneratedColliders(Transform root, bool registerUndo)
        {
            if (!_replaceExisting)
                return;

            var transforms = root.GetComponentsInChildren<Transform>(true);
            for (int i = transforms.Length - 1; i >= 0; i--)
            {
                var t = transforms[i];
                if (t == root || !t.name.StartsWith("PMX_", StringComparison.Ordinal))
                    continue;
                if (t.GetComponent<ColliderComponent>() == null)
                    continue;

                if (registerUndo)
                    Undo.DestroyObjectImmediate(t.gameObject);
                else
                    DestroyImmediate(t.gameObject);
            }
        }

        private ColliderComponent CreateCollider(
            Transform root,
            Transform container,
            Dictionary<string, Transform> boneMap,
            PmxModel pmx,
            PmxRigidBody rb,
            bool registerUndo)
        {
            var parent = ResolveParentBone(container, boneMap, pmx, rb);
            var go = new GameObject(BuildColliderName(rb));
            if (registerUndo)
                Undo.RegisterCreatedObjectUndo(go, "Create PMX Collider");

            // 先在根节点局部空间摆好 PMX 刚体姿态,再切到骨骼下保持世界姿态。
            go.transform.SetParent(root, false);
            go.transform.localPosition = ConvertPosition(rb.Position) * _modelScale;
            go.transform.localRotation = ConvertRotation(rb.Rotation);
            go.transform.localScale = Vector3.one;
            if (_attachToBones && parent != null)
                go.transform.SetParent(parent, true);
            else
                go.transform.SetParent(container, true);

            ColliderComponent collider;
            if (rb.Shape == PmxRigidBodyShape.Sphere)
            {
                var sphere = go.AddComponent<MagicaSphereCollider>();
                sphere.Center = Vector3.zero;
                sphere.Radius = Mathf.Max(_minRadius, rb.Size.x * _modelScale);
                collider = sphere;
            }
            else if (rb.Shape == PmxRigidBodyShape.Capsule)
            {
                var capsule = go.AddComponent<MagicaCapsuleCollider>();
                capsule.Center = Vector3.zero;
                capsule.AxisMode = MagicaCapsuleCollider.Axis.Y;
                capsule.StartRadius = Mathf.Max(_minRadius, rb.Size.x * _modelScale);
                capsule.EndRadius = capsule.StartRadius;
                capsule.Length = Mathf.Max(_minRadius, rb.Size.y * _modelScale * 0.5f);
                collider = capsule;
            }
            else if (rb.Shape == PmxRigidBodyShape.Box && _approximateBoxes)
            {
                var capsule = go.AddComponent<MagicaCapsuleCollider>();
                ConfigureBoxApproximation(capsule, rb.Size * _modelScale);
                collider = capsule;
            }
            else
            {
                if (registerUndo)
                    Undo.DestroyObjectImmediate(go);
                else
                    DestroyImmediate(go);
                return null;
            }

            var info = go.AddComponent<LostWoods.Game.PmxRigidBodyInfo>();
            info.SetPmxData(
                rb.Name,
                GetBoneName(pmx, rb.BoneIndex),
                rb.BoneIndex,
                (int)rb.Type,
                (int)rb.Shape,
                rb.Size,
                rb.CollisionGroup,
                rb.CollisionMask);

            EditorUtility.SetDirty(go);
            EditorUtility.SetDirty(collider);
            EditorUtility.SetDirty(info);
            return collider;
        }

        private Transform ResolveParentBone(
            Transform fallback,
            Dictionary<string, Transform> boneMap,
            PmxModel pmx,
            PmxRigidBody rb)
        {
            if (!_attachToBones)
                return fallback;
            if (rb.BoneIndex < 0 || rb.BoneIndex >= pmx.Bones.Count)
                return fallback;

            var boneName = pmx.Bones[rb.BoneIndex].Name;
            if (TryFindBone(boneMap, boneName, out var bone))
                return bone;

            return fallback;
        }

        private static string GetBoneName(PmxModel pmx, int boneIndex)
        {
            return boneIndex >= 0 && boneIndex < pmx.Bones.Count
                ? pmx.Bones[boneIndex].Name
                : string.Empty;
        }

        private void ConfigureBoxApproximation(MagicaCapsuleCollider capsule, Vector3 size)
        {
            capsule.Center = Vector3.zero;

            // PMX box 没有 Magica 1.x 的直接对应物,沿最长轴放一根胶囊近似。
            var abs = new Vector3(Mathf.Abs(size.x), Mathf.Abs(size.y), Mathf.Abs(size.z));
            if (abs.x >= abs.y && abs.x >= abs.z)
            {
                capsule.AxisMode = MagicaCapsuleCollider.Axis.X;
                capsule.Length = Mathf.Max(_minRadius, abs.x * 0.5f);
                capsule.StartRadius = capsule.EndRadius = Mathf.Max(_minRadius, Mathf.Min(abs.y, abs.z) * 0.5f);
            }
            else if (abs.y >= abs.x && abs.y >= abs.z)
            {
                capsule.AxisMode = MagicaCapsuleCollider.Axis.Y;
                capsule.Length = Mathf.Max(_minRadius, abs.y * 0.5f);
                capsule.StartRadius = capsule.EndRadius = Mathf.Max(_minRadius, Mathf.Min(abs.x, abs.z) * 0.5f);
            }
            else
            {
                capsule.AxisMode = MagicaCapsuleCollider.Axis.Z;
                capsule.Length = Mathf.Max(_minRadius, abs.z * 0.5f);
                capsule.StartRadius = capsule.EndRadius = Mathf.Max(_minRadius, Mathf.Min(abs.x, abs.y) * 0.5f);
            }
        }

        private ColliderAssignResult AssignToBoneCloths(
            GameObject root,
            PmxModel pmx,
            DynamicRootGroups dynamicRootGroups,
            List<GeneratedCollider> colliders)
        {
            var result = new ColliderAssignResult();
            if (colliders.Count == 0)
                return result;

            var cloths = root.GetComponentsInChildren<MagicaBoneCloth>(true);
            foreach (var cloth in cloths)
            {
                var clothRigidBodies = GetDynamicRigidBodiesForCloth(pmx, dynamicRootGroups, cloth);
                foreach (var collider in colliders)
                {
                    if (clothRigidBodies.Count > 0 && !CanColliderAffectAny(collider.RigidBody, pmx, clothRigidBodies))
                    {
                        result.SkippedByCollisionMask++;
                        continue;
                    }

                    if (!cloth.TeamData.ColliderList.Contains(collider.Collider))
                    {
                        cloth.TeamData.ColliderList.Add(collider.Collider);
                        result.Assigned++;
                    }
                }
                cloth.TeamData.ValidateColliderList();
                EditorUtility.SetDirty(cloth);
            }
            return result;
        }

        private static HashSet<int> GetDynamicRigidBodiesForCloth(
            PmxModel pmx,
            DynamicRootGroups groups,
            MagicaBoneCloth cloth)
        {
            if (cloth == null)
                return new HashSet<int>();

            var name = cloth.gameObject.name;
            if (name.IndexOf("Hair", StringComparison.OrdinalIgnoreCase) >= 0)
                return BuildDynamicRigidBodySet(pmx, groups.Hair);
            if (name.IndexOf("Skirt", StringComparison.OrdinalIgnoreCase) >= 0)
                return BuildDynamicRigidBodySet(pmx, groups.Skirt);
            if (name.IndexOf("Accessory", StringComparison.OrdinalIgnoreCase) >= 0)
                return BuildDynamicRigidBodySet(pmx, groups.Accessory);

            return new HashSet<int>();
        }

        private static HashSet<int> BuildDynamicRigidBodySet(PmxModel pmx, List<DynamicRoot> roots)
        {
            var result = new HashSet<int>();
            if (roots.Count == 0)
                return result;

            var rootSet = new HashSet<int>();
            foreach (var root in roots)
                rootSet.Add(root.BoneIndex);

            var dynamicBoneSet = BuildDynamicBoneSet(pmx);
            for (int i = 0; i < pmx.RigidBodies.Count; i++)
            {
                var rb = pmx.RigidBodies[i];
                if (!IsDynamicRigidBody(rb) || rb.BoneIndex < 0 || rb.BoneIndex >= pmx.Bones.Count)
                    continue;

                int rootIndex = FindDynamicRootIndex(pmx, rb.BoneIndex, dynamicBoneSet);
                if (rootSet.Contains(rootIndex))
                    result.Add(i);
            }

            return result;
        }

        private static HashSet<int> BuildDynamicBoneSet(PmxModel pmx)
        {
            var set = new HashSet<int>();
            foreach (var rb in pmx.RigidBodies)
            {
                if (IsDynamicRigidBody(rb) && rb.BoneIndex >= 0 && rb.BoneIndex < pmx.Bones.Count)
                    set.Add(rb.BoneIndex);
            }
            return set;
        }

        private static int FindDynamicRootIndex(PmxModel pmx, int boneIndex, HashSet<int> dynamicBoneSet)
        {
            int current = boneIndex;
            while (current >= 0 && current < pmx.Bones.Count)
            {
                int parent = pmx.Bones[current].ParentIndex;
                if (parent < 0 || !dynamicBoneSet.Contains(parent))
                    return current;
                current = parent;
            }

            return boneIndex;
        }

        private static bool CanColliderAffectAny(PmxRigidBody collider, PmxModel pmx, HashSet<int> dynamicRigidBodies)
        {
            foreach (var rbIndex in dynamicRigidBodies)
            {
                if (rbIndex < 0 || rbIndex >= pmx.RigidBodies.Count)
                    continue;
                if (CanPmxRigidBodiesCollide(collider, pmx.RigidBodies[rbIndex]))
                    return true;
            }

            return false;
        }

        private static bool CanPmxRigidBodiesCollide(PmxRigidBody a, PmxRigidBody b)
        {
            return CanCollideWithGroup(a, b.CollisionGroup) &&
                   CanCollideWithGroup(b, a.CollisionGroup);
        }

        private static bool CanCollideWithGroup(PmxRigidBody rb, int group)
        {
            if (group < 0 || group > 15)
                return true;

            // mmd_tools 把 PMX mask bit=0 转成"不能和该组碰撞",因此这里按 bit=1 表示允许碰撞处理。
            return (rb.CollisionMask & (1 << group)) != 0;
        }

        private static bool IsDynamicRigidBody(PmxRigidBody rb)
        {
            return rb.Type == PmxRigidBodyType.Physics || rb.Type == PmxRigidBodyType.PhysicsAndBone;
        }

        private int CreateAutoBoneCloths(
            GameObject root,
            DynamicRootGroups groups,
            bool registerUndo)
        {
            int created = 0;

            created += CreateBoneClothGroup(root.transform, "_MagicaBoneCloth_Hair", groups.Hair, BoneClothTarget.ConnectionMode.Line, registerUndo) ? 1 : 0;
            created += CreateBoneClothGroup(root.transform, "_MagicaBoneCloth_Skirt", groups.Skirt, BoneClothTarget.ConnectionMode.Mesh, registerUndo) ? 1 : 0;
            created += CreateBoneClothGroup(root.transform, "_MagicaBoneCloth_Accessory", groups.Accessory, BoneClothTarget.ConnectionMode.Line, registerUndo) ? 1 : 0;

            return created;
        }

        private bool CreateBoneClothGroup(
            Transform root,
            string objectName,
            List<DynamicRoot> rootList,
            BoneClothTarget.ConnectionMode connection,
            bool registerUndo)
        {
            if (rootList.Count == 0)
                return false;

            var old = root.Find(objectName);
            if (old != null && _replaceExistingBoneCloths)
            {
                if (registerUndo)
                    Undo.DestroyObjectImmediate(old.gameObject);
                else
                    DestroyImmediate(old.gameObject);
            }

            var existing = root.Find(objectName);
            GameObject go;
            MagicaBoneCloth cloth;
            if (existing != null)
            {
                go = existing.gameObject;
                cloth = go.GetComponent<MagicaBoneCloth>() ?? go.AddComponent<MagicaBoneCloth>();
            }
            else
            {
                go = new GameObject(objectName);
                if (registerUndo)
                    Undo.RegisterCreatedObjectUndo(go, "Create PMX BoneCloth");
                go.transform.SetParent(root, false);
                cloth = go.AddComponent<MagicaBoneCloth>();
            }

            var so = new SerializedObject(cloth);
            var roots = so.FindProperty("clothTarget.rootList");
            roots.arraySize = rootList.Count;
            for (int i = 0; i < rootList.Count; i++)
                roots.GetArrayElementAtIndex(i).objectReferenceValue = rootList[i].Transform;

            so.FindProperty("clothTarget.connection").enumValueIndex = (int)connection;
            so.FindProperty("clothParams.useCollision").boolValue = true;
            so.FindProperty("clothParams.usePenetration").boolValue = true;
            so.FindProperty("clothParams.penetrationMode").enumValueIndex = (int)ClothParams.PenetrationMode.ColliderPenetration;
            so.ApplyModifiedPropertiesWithoutUndo();

            EditorUtility.SetDirty(go);
            EditorUtility.SetDirty(cloth);
            return true;
        }

        private DynamicRootGroups BuildDynamicRootGroups(PmxModel pmx, Dictionary<string, Transform> boneMap)
        {
            var dynamicBoneSet = BuildDynamicBoneSet(pmx);

            var rootIndices = new List<int>();
            foreach (var boneIndex in dynamicBoneSet)
            {
                int parent = pmx.Bones[boneIndex].ParentIndex;
                if (parent < 0 || !dynamicBoneSet.Contains(parent))
                    rootIndices.Add(boneIndex);
            }

            var siblingCounts = CountDynamicRootsByParent(pmx, rootIndices);
            var groups = new DynamicRootGroups();
            var used = new HashSet<Transform>();

            foreach (var boneIndex in rootIndices)
            {
                var bone = pmx.Bones[boneIndex];
                if (!TryFindBone(boneMap, bone.Name, out var transform) || transform == null)
                    continue;
                if (!used.Add(transform))
                    continue;

                switch (ClassifyDynamicRoot(pmx, boneIndex, siblingCounts))
                {
                    case DynamicRootKind.Hair:
                        groups.Hair.Add(new DynamicRoot(boneIndex, transform));
                        break;
                    case DynamicRootKind.Skirt:
                        groups.Skirt.Add(new DynamicRoot(boneIndex, transform));
                        break;
                    default:
                        groups.Accessory.Add(new DynamicRoot(boneIndex, transform));
                        break;
                }
            }

            SortTransforms(groups.Hair);
            SortTransforms(groups.Skirt);
            SortTransforms(groups.Accessory);
            return groups;
        }

        private Dictionary<int, int> CountDynamicRootsByParent(PmxModel pmx, List<int> rootIndices)
        {
            var counts = new Dictionary<int, int>();
            foreach (var boneIndex in rootIndices)
            {
                int parent = pmx.Bones[boneIndex].ParentIndex;
                if (!counts.ContainsKey(parent))
                    counts.Add(parent, 0);
                counts[parent]++;
            }
            return counts;
        }

        private DynamicRootKind ClassifyDynamicRoot(PmxModel pmx, int boneIndex, Dictionary<int, int> siblingCounts)
        {
            string chain = BuildAncestorNameChain(pmx, boneIndex, 8);
            if (ContainsAny(chain, "hair", "bang", "髪", "髮", "发", "頭", "头", "head", "neck", "首", "kami", "maegami", "yokogami", "ushirogami"))
                return DynamicRootKind.Hair;

            if (ContainsAny(chain, "skirt", "裙", "裾", "スカート", "腰布", "cloth", "suso"))
                return DynamicRootKind.Skirt;

            int parent = pmx.Bones[boneIndex].ParentIndex;
            siblingCounts.TryGetValue(parent, out int siblingRootCount);
            var y01 = NormalizeY(pmx, pmx.Bones[boneIndex].Position.y);

            // 裙摆通常是腰/髋/脊柱附近多条并排动态链,这比单纯看骨骼名更可靠。
            if (siblingRootCount >= 4 &&
                y01 > 0.25f &&
                y01 < 0.72f &&
                ContainsAny(chain, "hips", "pelvis", "spine", "body", "center", "センター", "下半身", "上半身", "腰", "尻", "骨盤", "body"))
            {
                return DynamicRootKind.Skirt;
            }

            // 高位动态链大多是头发/头饰;名称没有明显提示时先归到 Hair,方便单独调参数。
            if (y01 >= 0.72f)
                return DynamicRootKind.Hair;

            return DynamicRootKind.Accessory;
        }

        private string BuildAncestorNameChain(PmxModel pmx, int boneIndex, int maxDepth)
        {
            var sb = new StringBuilder();
            int current = boneIndex;
            for (int i = 0; i < maxDepth && current >= 0 && current < pmx.Bones.Count; i++)
            {
                sb.Append(NormalizeBoneName(pmx.Bones[current].Name));
                sb.Append('|');
                current = pmx.Bones[current].ParentIndex;
            }
            return sb.ToString();
        }

        private static bool ContainsAny(string value, params string[] keys)
        {
            foreach (var key in keys)
            {
                if (value.IndexOf(NormalizeBoneName(key), StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private float NormalizeY(PmxModel pmx, float y)
        {
            if (pmx.Bones.Count == 0)
                return 0.5f;

            float min = float.MaxValue;
            float max = float.MinValue;
            foreach (var bone in pmx.Bones)
            {
                min = Mathf.Min(min, bone.Position.y);
                max = Mathf.Max(max, bone.Position.y);
            }
            return Mathf.InverseLerp(min, max, y);
        }

        private static void SortTransforms(List<Transform> transforms)
        {
            transforms.Sort((a, b) => string.CompareOrdinal(GetTransformPath(a), GetTransformPath(b)));
        }

        private static void SortTransforms(List<DynamicRoot> roots)
        {
            roots.Sort((a, b) => string.CompareOrdinal(GetTransformPath(a.Transform), GetTransformPath(b.Transform)));
        }

        private static string GetTransformPath(Transform t)
        {
            if (t == null)
                return string.Empty;

            var names = new Stack<string>();
            for (var cur = t; cur != null; cur = cur.parent)
                names.Push(cur.name);
            return string.Join("/", names.ToArray());
        }

        private bool ShouldImport(PmxRigidBody rb)
        {
            return rb.Type switch
            {
                PmxRigidBodyType.Bone => _includeBoneRigidBodies,
                PmxRigidBodyType.Physics => _includePhysicsRigidBodies,
                PmxRigidBodyType.PhysicsAndBone => _includePhysicsAndBoneRigidBodies,
                _ => false
            };
        }

        private string GetPmxPath()
        {
            if (_pmxAsset == null)
                return null;

            var path = AssetDatabase.GetAssetPath(_pmxAsset);
            return IsPmxPath(path) ? path : null;
        }

        private static bool IsPmxPath(string path)
        {
            return !string.IsNullOrEmpty(path) &&
                   path.EndsWith(".pmx", StringComparison.OrdinalIgnoreCase);
        }

        private static Dictionary<string, Transform> BuildBoneMap(Transform root)
        {
            var map = new Dictionary<string, Transform>();
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                foreach (var key in BuildBoneNameKeys(t.name))
                {
                    if (!map.ContainsKey(key))
                        map.Add(key, t);
                }
            }
            return map;
        }

        private static string NormalizeBoneName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return string.Empty;

            return NormalizeBoneNameCore(ApplyCatsBoneTranslations(name));
        }

        private static string NormalizeBoneNameCore(string name)
        {
            if (string.IsNullOrEmpty(name))
                return string.Empty;

            var s = name.Trim();
            s = s.Replace(" ", string.Empty)
                 .Replace("_", string.Empty)
                 .Replace("-", string.Empty)
                 .Replace(".", string.Empty)
                 .Replace(":", string.Empty)
                 .Replace("　", string.Empty);
            return RemoveCommonBonePrefixes(s).ToLowerInvariant();
        }

        private static IEnumerable<string> BuildBoneNameKeys(string name)
        {
            var set = new HashSet<string>();

            foreach (var variant in BuildCatsStyleNameVariants(name))
            {
                var raw = NormalizeBoneNameCore(variant);
                AddBoneNameKey(set, raw);
                AddBoneNameKey(set, RemoveCommonBonePrefixes(raw));

                AddLeftRightAliases(set, raw, "左", "l");
                AddLeftRightAliases(set, raw, "右", "r");
                AddLeftRightAliases(set, raw, "left", "l");
                AddLeftRightAliases(set, raw, "right", "r");
                AddCatsLeftRightSuffixAlias(set, raw, "左", "l");
                AddCatsLeftRightSuffixAlias(set, raw, "右", "r");
                AddCatsLeftRightSuffixAlias(set, raw, "left", "l");
                AddCatsLeftRightSuffixAlias(set, raw, "right", "r");
            }

            foreach (var key in set)
                yield return key;
        }

        private static bool TryFindBone(Dictionary<string, Transform> boneMap, string name, out Transform bone)
        {
            foreach (var key in BuildBoneNameKeys(name))
            {
                if (boneMap.TryGetValue(key, out bone))
                    return true;
            }

            bone = null;
            return false;
        }

        private static void AddLeftRightAliases(HashSet<string> set, string value, string prefix, string suffix)
        {
            if (!value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return;

            var body = RemoveCommonBonePrefixes(value.Substring(prefix.Length));
            AddBoneNameKey(set, body + suffix);
            AddBoneNameKey(set, suffix + body);
        }

        private static void AddCatsLeftRightSuffixAlias(HashSet<string> set, string value, string marker, string suffix)
        {
            int index = value.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
                return;

            // mmd_tools 的 convertNameToLR 会移除名称中最后一个左/右标记,再追加 .L/.R。
            var body = value.Remove(index, marker.Length);
            body = RemoveCommonBonePrefixes(body);
            AddBoneNameKey(set, body + suffix);
            AddBoneNameKey(set, suffix + body);
        }

        private static void AddBoneNameKey(HashSet<string> set, string key)
        {
            if (string.IsNullOrEmpty(key) || !set.Add(key))
                return;

            AddSemanticBoneAliases(set, key);
        }

        private static void AddSemanticBoneAliases(HashSet<string> set, string key)
        {
            // CATS 的 Fix Armature 会把 MMD 的基础骨骼重命名成人形骨骼,这里补一层常见同义 key。
            if (key == "lowerbody")
            {
                set.Add("hips");
                set.Add("pelvis");
            }
            else if (key == "upperbody")
            {
                set.Add("spine");
                set.Add("chest");
            }
            else if (key == "upperbody2")
            {
                set.Add("chest");
                set.Add("upperchest");
                set.Add("spine");
            }
            else if (key == "upperbody3")
            {
                set.Add("upperchest");
                set.Add("chest");
            }

            if (key.EndsWith("d", StringComparison.OrdinalIgnoreCase) &&
                (key.Contains("leg") || key.Contains("knee") || key.Contains("ankle") || key.Contains("elbow")))
            {
                set.Add(key.Substring(0, key.Length - 1));
            }

            AddOptionalDuplicateIndexAlias(set, key, "breastupper", "2");
            AddOptionalDuplicateIndexAlias(set, key, "breastlower", "2");
        }

        private static void AddOptionalDuplicateIndexAlias(HashSet<string> set, string key, string token, string index)
        {
            int pos = key.IndexOf(token, StringComparison.OrdinalIgnoreCase);
            if (pos < 0)
                return;

            var withIndex = key.Insert(pos + token.Length, index);
            var withoutIndex = key.Replace(token + index, token);
            set.Add(withIndex);
            set.Add(withoutIndex);
        }

        private static IEnumerable<string> BuildCatsStyleNameVariants(string name)
        {
            if (string.IsNullOrEmpty(name))
                yield break;

            yield return name;
            yield return ApplyCatsBoneTranslations(name);
            yield return ConvertCatsLeftRightSuffix(name, useUnderscore: false);
            yield return ConvertCatsLeftRightSuffix(name, useUnderscore: true);
            yield return ApplyCatsBoneTranslations(ConvertCatsLeftRightSuffix(name, useUnderscore: false));
            yield return ApplyCatsBoneTranslations(ConvertCatsLeftRightSuffix(name, useUnderscore: true));
        }

        private static string ConvertCatsLeftRightSuffix(string name, bool useUnderscore)
        {
            var delimiter = useUnderscore ? "_" : ".";
            var converted = ConvertCatsLeftRightSuffix(name, "左", delimiter + "L");
            converted = ConvertCatsLeftRightSuffix(converted, "右", delimiter + "R");
            converted = ConvertCatsLeftRightSuffix(converted, "Left", delimiter + "L");
            converted = ConvertCatsLeftRightSuffix(converted, "Right", delimiter + "R");
            return converted;
        }

        private static string ConvertCatsLeftRightSuffix(string name, string marker, string suffix)
        {
            int index = name.LastIndexOf(marker, StringComparison.Ordinal);
            return index >= 0 ? name.Remove(index, marker.Length) + suffix : name;
        }

        private static string ApplyCatsBoneTranslations(string name)
        {
            if (string.IsNullOrEmpty(name))
                return string.Empty;

            var result = name;
            foreach (var replacement in CatsBoneTokenReplacements)
                result = result.Replace(replacement.From, replacement.To);

            return result.Replace(".L", "_L")
                .Replace(".R", "_R")
                .Replace("  ", " ")
                .Replace("し", string.Empty)
                .Replace("っ", string.Empty)
                .Trim();
        }

        private static string RemoveCommonBonePrefixes(string value)
        {
            value = RemovePrefix(value, "MMD4MecanimBone");
            value = RemovePrefix(value, "MMD4Mecanim");
            value = RemovePrefix(value, "ValveBiped");
            value = RemovePrefix(value, "Valvebiped");
            value = RemovePrefix(value, "CfJ");
            value = RemovePrefix(value, "CfS");
            value = RemovePrefix(value, "Joint");
            value = RemovePrefix(value, "Def");
            value = RemovePrefix(value, "Bone");
            return value;
        }

        private static string RemovePrefix(string value, string prefix)
        {
            return value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                ? value.Substring(prefix.Length)
                : value;
        }

        private string BuildColliderName(PmxRigidBody rb)
        {
            var shape = rb.Shape == PmxRigidBodyShape.Box && _approximateBoxes ? "BoxAsCapsule" : rb.Shape.ToString();
            var type = rb.Type.ToString();
            return $"PMX_{type}_{shape}_{SanitizeName(rb.Name)}";
        }

        private static string SanitizeName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return "RigidBody";

            foreach (var c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name;
        }

        private Vector3 ConvertPosition(Vector3 value)
        {
            return _mirrorX ? new Vector3(-value.x, value.y, value.z) : value;
        }

        private Quaternion ConvertRotation(Vector3 radians)
        {
            var q = Quaternion.Euler(radians * Mathf.Rad2Deg);
            return _mirrorX ? new Quaternion(q.x, -q.y, -q.z, q.w) : q;
        }

        private int CountUnmatchedImportedBones(PmxModel pmx, Dictionary<string, Transform> boneMap)
        {
            var unmatched = new HashSet<int>();
            foreach (var rb in pmx.RigidBodies)
            {
                if (!ShouldImport(rb) || rb.BoneIndex < 0 || rb.BoneIndex >= pmx.Bones.Count)
                    continue;

                if (!TryFindBone(boneMap, pmx.Bones[rb.BoneIndex].Name, out _))
                    unmatched.Add(rb.BoneIndex);
            }
            return unmatched.Count;
        }

        private string BuildAnalyzeSummary(PmxModel pmx)
        {
            int bone = 0;
            int physics = 0;
            int physicsAndBone = 0;
            int sphere = 0;
            int capsule = 0;
            int box = 0;

            foreach (var rb in pmx.RigidBodies)
            {
                if (rb.Type == PmxRigidBodyType.Bone) bone++;
                else if (rb.Type == PmxRigidBodyType.Physics) physics++;
                else if (rb.Type == PmxRigidBodyType.PhysicsAndBone) physicsAndBone++;

                if (rb.Shape == PmxRigidBodyShape.Sphere) sphere++;
                else if (rb.Shape == PmxRigidBodyShape.Capsule) capsule++;
                else if (rb.Shape == PmxRigidBodyShape.Box) box++;
            }

            return $"PMX: {Path.GetFileName(GetPmxPath())}\n" +
                   $"Bones: {pmx.Bones.Count}\n" +
                   $"RigidBodies: {pmx.RigidBodies.Count} (Bone-follow {bone}, Physics {physics}, Physics+Bone {physicsAndBone})\n" +
                   $"Shapes: Sphere {sphere}, Capsule {capsule}, Box {box}\n" +
                   $"Joints: {pmx.Joints.Count}";
        }

        private void ReportResult(string targetName, ImportResult result)
        {
            _lastSummary = $"已生成到 {targetName}\n" +
                           $"Created: {result.Created}\n" +
                           $"Created BoneCloths: {result.CreatedBoneCloths}\n" +
                           $"MagicaBoneCloth Count: {result.BoneClothCount}\n" +
                           $"Assigned To BoneCloth entries: {result.AssignedToBoneCloth}\n" +
                           $"Skipped By PMX Collision Mask: {result.SkippedByCollisionMask}\n" +
                           $"Skipped By Type: {result.SkippedByType}\n" +
                           $"Skipped By Shape: {result.SkippedByShape}\n" +
                           $"Unmatched Imported Bones: {result.UnmatchedBones}";
            if (result.BoneClothCount == 0)
            {
                _lastSummary += "\n\n注意: 目标上没有 MagicaBoneCloth。当前只生成了碰撞体,运行时不会产生衣服/头发物理效果。";
                Debug.LogWarning($"[PmxMagicaColliderImporter] {targetName}: no MagicaBoneCloth found, generated colliders are passive until cloth components are added");
            }
            Debug.Log($"[PmxMagicaColliderImporter] {targetName}: created={result.Created}, createdBoneCloths={result.CreatedBoneCloths}, boneCloth={result.BoneClothCount}, assigned={result.AssignedToBoneCloth}, skippedByMask={result.SkippedByCollisionMask}, skippedType={result.SkippedByType}, skippedShape={result.SkippedByShape}, unmatchedBones={result.UnmatchedBones}");
            EditorUtility.DisplayDialog("PMX Colliders", _lastSummary, "OK");
        }

        private sealed class ImportResult
        {
            public int Created;
            public int CreatedBoneCloths;
            public int BoneClothCount;
            public int AssignedToBoneCloth;
            public int SkippedByType;
            public int SkippedByShape;
            public int SkippedByCollisionMask;
            public int UnmatchedBones;
        }

        private readonly struct GeneratedCollider
        {
            public readonly ColliderComponent Collider;
            public readonly PmxRigidBody RigidBody;

            public GeneratedCollider(ColliderComponent collider, PmxRigidBody rigidBody)
            {
                Collider = collider;
                RigidBody = rigidBody;
            }
        }

        private sealed class ColliderAssignResult
        {
            public int Assigned;
            public int SkippedByCollisionMask;
        }

        private enum DynamicRootKind
        {
            Hair,
            Skirt,
            Accessory
        }

        private sealed class DynamicRootGroups
        {
            public readonly List<DynamicRoot> Hair = new List<DynamicRoot>();
            public readonly List<DynamicRoot> Skirt = new List<DynamicRoot>();
            public readonly List<DynamicRoot> Accessory = new List<DynamicRoot>();
        }

        private readonly struct DynamicRoot
        {
            public readonly int BoneIndex;
            public readonly Transform Transform;

            public DynamicRoot(int boneIndex, Transform transform)
            {
                BoneIndex = boneIndex;
                Transform = transform;
            }
        }

        private enum PmxRigidBodyShape : byte
        {
            Sphere = 0,
            Box = 1,
            Capsule = 2
        }

        private enum PmxRigidBodyType : byte
        {
            Bone = 0,
            Physics = 1,
            PhysicsAndBone = 2
        }

        private sealed class PmxModel
        {
            public readonly List<PmxBone> Bones = new List<PmxBone>();
            public readonly List<PmxRigidBody> RigidBodies = new List<PmxRigidBody>();
            public readonly List<PmxJoint> Joints = new List<PmxJoint>();
        }

        private readonly struct PmxBone
        {
            public readonly string Name;
            public readonly int ParentIndex;
            public readonly Vector3 Position;

            public PmxBone(string name, int parentIndex, Vector3 position)
            {
                Name = name;
                ParentIndex = parentIndex;
                Position = position;
            }
        }

        private readonly struct PmxRigidBody
        {
            public readonly string Name;
            public readonly int BoneIndex;
            public readonly int CollisionGroup;
            public readonly int CollisionMask;
            public readonly PmxRigidBodyShape Shape;
            public readonly Vector3 Size;
            public readonly Vector3 Position;
            public readonly Vector3 Rotation;
            public readonly PmxRigidBodyType Type;

            public PmxRigidBody(
                string name,
                int boneIndex,
                int collisionGroup,
                int collisionMask,
                PmxRigidBodyShape shape,
                Vector3 size,
                Vector3 position,
                Vector3 rotation,
                PmxRigidBodyType type)
            {
                Name = name;
                BoneIndex = boneIndex;
                CollisionGroup = collisionGroup;
                CollisionMask = collisionMask;
                Shape = shape;
                Size = size;
                Position = position;
                Rotation = rotation;
                Type = type;
            }
        }

        private readonly struct PmxJoint
        {
            public readonly string Name;
            public readonly int RigidBodyA;
            public readonly int RigidBodyB;

            public PmxJoint(string name, int rigidBodyA, int rigidBodyB)
            {
                Name = name;
                RigidBodyA = rigidBodyA;
                RigidBodyB = rigidBodyB;
            }
        }

        private sealed class PmxParser
        {
            private readonly BinaryReader _reader;
            private Encoding _encoding = Encoding.Unicode;
            private int _additionalUvCount;
            private int _vertexIndexSize;
            private int _textureIndexSize;
            private int _materialIndexSize;
            private int _boneIndexSize;
            private int _morphIndexSize;
            private int _rigidBodyIndexSize;

            private PmxParser(byte[] data)
            {
                _reader = new BinaryReader(new MemoryStream(data), Encoding.UTF8);
            }

            public static PmxModel Parse(string assetPath)
            {
                var fullPath = Path.GetFullPath(assetPath);
                var parser = new PmxParser(File.ReadAllBytes(fullPath));
                return parser.Parse();
            }

            private PmxModel Parse()
            {
                ReadHeader();
                SkipModelInfo();
                SkipVertices();
                SkipFaces();
                SkipTextures();
                SkipMaterials();

                var model = new PmxModel();
                ReadBones(model);
                SkipMorphs();
                SkipDisplayFrames();
                ReadRigidBodies(model);
                ReadJoints(model);
                return model;
            }

            private void ReadHeader()
            {
                var magic = _reader.ReadBytes(4);
                if (magic.Length != 4 || magic[0] != 'P' || magic[1] != 'M' || magic[2] != 'X' || magic[3] != ' ')
                    throw new InvalidDataException("不是有效的 PMX 文件。");

                var version = _reader.ReadSingle();
                if (version < 2.0f || version >= 3.0f)
                    throw new InvalidDataException($"不支持的 PMX 版本: {version}");

                int globalsSize = _reader.ReadByte();
                var globals = _reader.ReadBytes(globalsSize);
                if (globals.Length < 8)
                    throw new InvalidDataException("PMX global header 长度异常。");

                _encoding = globals[0] == 0 ? Encoding.Unicode : Encoding.UTF8;
                _additionalUvCount = globals[1];
                _vertexIndexSize = globals[2];
                _textureIndexSize = globals[3];
                _materialIndexSize = globals[4];
                _boneIndexSize = globals[5];
                _morphIndexSize = globals[6];
                _rigidBodyIndexSize = globals[7];
            }

            private void SkipModelInfo()
            {
                ReadText();
                ReadText();
                ReadText();
                ReadText();
            }

            private void SkipVertices()
            {
                int count = _reader.ReadInt32();
                for (int i = 0; i < count; i++)
                {
                    SkipBytes(12); // position
                    SkipBytes(12); // normal
                    SkipBytes(8);  // uv
                    SkipBytes(_additionalUvCount * 16);

                    byte deform = _reader.ReadByte();
                    switch (deform)
                    {
                        case 0: // BDEF1
                            ReadIndex(_boneIndexSize);
                            break;
                        case 1: // BDEF2
                            ReadIndex(_boneIndexSize);
                            ReadIndex(_boneIndexSize);
                            SkipBytes(4);
                            break;
                        case 2: // BDEF4
                        case 4: // QDEF(PMX 2.1)
                            for (int j = 0; j < 4; j++) ReadIndex(_boneIndexSize);
                            SkipBytes(16);
                            break;
                        case 3: // SDEF
                            ReadIndex(_boneIndexSize);
                            ReadIndex(_boneIndexSize);
                            SkipBytes(4 + 12 + 12 + 12);
                            break;
                        default:
                            throw new InvalidDataException($"未知 vertex deform 类型: {deform}");
                    }

                    SkipBytes(4); // edge scale
                }
            }

            private void SkipFaces()
            {
                int count = _reader.ReadInt32();
                SkipBytes(count * _vertexIndexSize);
            }

            private void SkipTextures()
            {
                int count = _reader.ReadInt32();
                for (int i = 0; i < count; i++)
                    ReadText();
            }

            private void SkipMaterials()
            {
                int count = _reader.ReadInt32();
                for (int i = 0; i < count; i++)
                {
                    ReadText();
                    ReadText();
                    SkipBytes(16); // diffuse
                    SkipBytes(12); // specular
                    SkipBytes(4);  // shininess
                    SkipBytes(12); // ambient
                    SkipBytes(1);  // draw flags
                    SkipBytes(16); // edge color
                    SkipBytes(4);  // edge size
                    ReadIndex(_textureIndexSize);
                    ReadIndex(_textureIndexSize);
                    SkipBytes(1);  // sphere mode
                    byte toonFlag = _reader.ReadByte();
                    if (toonFlag == 0)
                        ReadIndex(_textureIndexSize);
                    else
                        SkipBytes(1);
                    ReadText();
                    SkipBytes(4); // surface count
                }
            }

            private void ReadBones(PmxModel model)
            {
                int count = _reader.ReadInt32();
                for (int i = 0; i < count; i++)
                {
                    string name = ReadText();
                    ReadText();
                    var position = ReadVector3();
                    int parentIndex = ReadIndex(_boneIndexSize);
                    SkipBytes(4);  // layer
                    ushort flags = _reader.ReadUInt16();

                    if ((flags & 0x0001) != 0)
                        ReadIndex(_boneIndexSize);
                    else
                        SkipBytes(12);

                    if ((flags & 0x0100) != 0 || (flags & 0x0200) != 0)
                    {
                        ReadIndex(_boneIndexSize);
                        SkipBytes(4);
                    }

                    if ((flags & 0x0400) != 0)
                        SkipBytes(12);

                    if ((flags & 0x0800) != 0)
                        SkipBytes(24);

                    if ((flags & 0x2000) != 0)
                        SkipBytes(4);

                    if ((flags & 0x0020) != 0)
                    {
                        ReadIndex(_boneIndexSize); // target
                        SkipBytes(4);              // loop count
                        SkipBytes(4);              // angle limit
                        int linkCount = _reader.ReadInt32();
                        for (int j = 0; j < linkCount; j++)
                        {
                            ReadIndex(_boneIndexSize);
                            byte hasLimit = _reader.ReadByte();
                            if (hasLimit != 0)
                                SkipBytes(24);
                        }
                    }

                    model.Bones.Add(new PmxBone(name, parentIndex, position));
                }
            }

            private void SkipMorphs()
            {
                int count = _reader.ReadInt32();
                for (int i = 0; i < count; i++)
                {
                    ReadText();
                    ReadText();
                    SkipBytes(1); // panel
                    byte type = _reader.ReadByte();
                    int offsetCount = _reader.ReadInt32();
                    for (int j = 0; j < offsetCount; j++)
                        SkipMorphOffset(type);
                }
            }

            private void SkipMorphOffset(byte type)
            {
                switch (type)
                {
                    case 0: // group
                    case 9: // flip
                        ReadIndex(_morphIndexSize);
                        SkipBytes(4);
                        break;
                    case 1: // vertex
                        ReadIndex(_vertexIndexSize, false);
                        SkipBytes(12);
                        break;
                    case 2: // bone
                        ReadIndex(_boneIndexSize);
                        SkipBytes(28);
                        break;
                    case 3: // uv
                    case 4:
                    case 5:
                    case 6:
                    case 7:
                        ReadIndex(_vertexIndexSize, false);
                        SkipBytes(16);
                        break;
                    case 8: // material
                        ReadIndex(_materialIndexSize);
                        SkipBytes(1 + 112);
                        break;
                    case 10: // impulse
                        ReadIndex(_rigidBodyIndexSize);
                        SkipBytes(1 + 24);
                        break;
                    default:
                        throw new InvalidDataException($"未知 morph 类型: {type}");
                }
            }

            private void SkipDisplayFrames()
            {
                int count = _reader.ReadInt32();
                for (int i = 0; i < count; i++)
                {
                    ReadText();
                    ReadText();
                    SkipBytes(1);
                    int elementCount = _reader.ReadInt32();
                    for (int j = 0; j < elementCount; j++)
                    {
                        byte type = _reader.ReadByte();
                        if (type == 0)
                            ReadIndex(_boneIndexSize);
                        else
                            ReadIndex(_morphIndexSize);
                    }
                }
            }

            private void ReadRigidBodies(PmxModel model)
            {
                int count = _reader.ReadInt32();
                for (int i = 0; i < count; i++)
                {
                    string name = ReadText();
                    ReadText();
                    int boneIndex = ReadIndex(_boneIndexSize);
                    int collisionGroup = _reader.ReadByte();
                    int collisionMask = _reader.ReadUInt16();
                    var shape = (PmxRigidBodyShape)_reader.ReadByte();
                    var size = ReadVector3();
                    var position = ReadVector3();
                    var rotation = ReadVector3();
                    SkipBytes(4); // mass
                    SkipBytes(4); // linear damping
                    SkipBytes(4); // angular damping
                    SkipBytes(4); // restitution
                    SkipBytes(4); // friction
                    var type = (PmxRigidBodyType)_reader.ReadByte();

                    model.RigidBodies.Add(new PmxRigidBody(name, boneIndex, collisionGroup, collisionMask, shape, size, position, rotation, type));
                }
            }

            private void ReadJoints(PmxModel model)
            {
                if (_reader.BaseStream.Position >= _reader.BaseStream.Length)
                    return;

                int count = _reader.ReadInt32();
                for (int i = 0; i < count; i++)
                {
                    string name = ReadText();
                    ReadText();
                    SkipBytes(1); // joint type
                    int rigidBodyA = ReadIndex(_rigidBodyIndexSize);
                    int rigidBodyB = ReadIndex(_rigidBodyIndexSize);
                    SkipBytes(12); // position
                    SkipBytes(12); // rotation
                    SkipBytes(12); // translation lower
                    SkipBytes(12); // translation upper
                    SkipBytes(12); // rotation lower
                    SkipBytes(12); // rotation upper
                    SkipBytes(12); // spring translation
                    SkipBytes(12); // spring rotation
                    model.Joints.Add(new PmxJoint(name, rigidBodyA, rigidBodyB));
                }
            }

            private string ReadText()
            {
                int length = _reader.ReadInt32();
                if (length <= 0)
                    return string.Empty;

                return _encoding.GetString(_reader.ReadBytes(length));
            }

            private Vector3 ReadVector3()
            {
                return new Vector3(_reader.ReadSingle(), _reader.ReadSingle(), _reader.ReadSingle());
            }

            private int ReadIndex(int size, bool signed = true)
            {
                return size switch
                {
                    1 => signed ? _reader.ReadSByte() : _reader.ReadByte(),
                    2 => signed ? _reader.ReadInt16() : _reader.ReadUInt16(),
                    4 => _reader.ReadInt32(),
                    _ => throw new InvalidDataException($"不支持的 index size: {size}")
                };
            }

            private void SkipBytes(int bytes)
            {
                if (bytes < 0)
                    throw new InvalidDataException("PMX skip bytes 小于 0。");

                var stream = _reader.BaseStream;
                if (stream.Position + bytes > stream.Length)
                    throw new EndOfStreamException("读取 PMX 时到达文件结尾。");

                stream.Seek(bytes, SeekOrigin.Current);
            }
        }
    }
}
