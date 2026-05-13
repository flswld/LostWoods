// normal 角色模型的运行时跟随补光。
//
// Android/normal prefab 使用的材质和 shader 与桌面 Mmd4m 模型不同,在夜晚或背光时需要一个轻量点光源
// 才能保持角色可读性。EntityManager 只在 AvatarPrefabTable.UsesNormalPrefabs 为 true 时动态挂载它。
// 隐身时 EntityView/HiddenToggle 会调用 SetAvatarVisible(false),同步关闭补光。
using UnityEngine;

namespace LostWoods.Game
{
    [DisallowMultipleComponent]
    public sealed class NormalAvatarPointLight : MonoBehaviour
    {
        // 如果后续需要精调,可以在 Resources/Prefabs 下放一个同名 prefab;
        // 找不到 prefab 时才创建下面这些默认参数的 Light。
        private const string OptionalPrefabPath = "Prefabs/NormalAvatarPointLight";
        private const string FallbackLightName = "NormalAvatarPointLight";

        [Header("Fallback Light")]
        [SerializeField] private Vector3 localOffset = new Vector3(0f, 1.2f, 0.25f);
        [SerializeField] private Color color = new Color(1f, 0.9333333f, 0.8666667f, 1f);
        [SerializeField, Min(0f)] private float intensity = 0.6f;
        [SerializeField, Min(0f)] private float range = 10f;

        private GameObject _lightRoot;
        private Light _light;
        private bool _usesPrefab;
        private bool _avatarVisible = true;

        public static NormalAvatarPointLight Ensure(GameObject avatarRoot)
        {
            if (avatarRoot == null) return null;
            var component = avatarRoot.GetComponent<NormalAvatarPointLight>();
            if (component == null) component = avatarRoot.AddComponent<NormalAvatarPointLight>();
            component.EnsureLight();
            return component;
        }

        private void Awake()
        {
            EnsureLight();
        }

        private void OnEnable()
        {
            ApplyVisibility();
        }

        private void OnValidate()
        {
            if (!Application.isPlaying || _usesPrefab) return;
            ApplyFallbackSettings();
        }

        public void SetAvatarVisible(bool visible)
        {
            _avatarVisible = visible;
            ApplyVisibility();
        }

        private void EnsureLight()
        {
            if (_lightRoot != null && _light != null) return;

            var prefab = Resources.Load<GameObject>(OptionalPrefabPath);
            if (prefab != null)
            {
                _usesPrefab = true;
                _lightRoot = Instantiate(prefab, transform);
                _lightRoot.name = FallbackLightName;
                _light = _lightRoot.GetComponentInChildren<Light>(true);
                if (_light == null) _light = _lightRoot.AddComponent<Light>();
            }
            else
            {
                _usesPrefab = false;
                _lightRoot = new GameObject(FallbackLightName);
                _lightRoot.transform.SetParent(transform, false);
                _light = _lightRoot.AddComponent<Light>();
                ApplyFallbackSettings();
            }

            ApplyVisibility();
        }

        private void ApplyFallbackSettings()
        {
            if (_lightRoot == null || _light == null) return;

            _lightRoot.transform.localPosition = localOffset;
            _lightRoot.transform.localRotation = Quaternion.identity;
            _light.type = LightType.Point;
            _light.color = color;
            _light.intensity = intensity;
            _light.range = range;
            _light.shadows = LightShadows.None;
        }

        private void ApplyVisibility()
        {
            EnsureLight();
            if (_lightRoot != null) _lightRoot.SetActive(_avatarVisible);
            if (_light != null) _light.enabled = _avatarVisible;
        }
    }
}
