// BigWorld 昼夜循环与环境色控制器。
//
// 服务端只下发整数 game_time,客户端以 PlayerGameTimeNotify 为准点校时;
// 两次 Notify 之间按"现实 1 秒 = 游戏 1 分钟"在本地预测,保证光照、天空盒、草地颜色和 Time HUD 连续变化。
//
// 运行时会克隆 skybox 材质,避免 Play Mode 直接写项目资产;草地材质是 Terrain 共享资产,
// 所以 Awake 缓存原色,OnDestroy 时还原。
using System;
using UnityEngine;

namespace LostWoods.Game
{
    [DisallowMultipleComponent]
    public sealed class DayNightCycle : MonoBehaviour
    {
        private const float HoursPerDay = 24f;
        private const float MinutesPerHour = 60f;
        private const uint MinutesPerHourInt = 60u;
        private const uint MinutesPerDay = 24u * MinutesPerHourInt;
        private const string GrassColorProperty = "_Color";

        [Header("时间")]
        [Tooltip("初始游戏时间,单位:小时。8.0 表示早上 8 点。")]
        public float InitialHour = 9f;

        [Tooltip("每现实秒推进多少游戏分钟。1 表示现实 1 秒 = 游戏 1 分钟。")]
        public float GameMinutesPerRealSecond = 1f;

        [Header("太阳")]
        [Tooltip("场景里的 Directional Light。为空时会使用 RenderSettings.sun。")]
        public Light Sun;

        [Tooltip("太阳绕 Y 轴的固定方位角。昼夜循环只改变俯仰角。")]
        public float SunYaw = 18.41312f;

        [Tooltip("太阳绕 Z 轴的固定倾斜角,用于保持原场景光照方向的轻微偏斜。")]
        public float SunRoll = 6.052495f;

        public float DaySunIntensity = 1f;
        public float NightSunIntensity = 1f;
        public Color NoonSunColor = new Color(1.0f, 0.86f, 0.68f, 1.0f);
        public Color HorizonSunColor = new Color(0.811765f, 0.478431f, 0.686275f, 1f);
        public Color NightSunColor = new Color(0.529412f, 0.321569f, 0.611765f, 1f);

        [Header("环境")]
        public float DayAmbientIntensity = 1f;
        public float NightAmbientIntensity = 1f;
        public Color DayFogColor = new Color(0.321569f, 0.611765f, 0.529412f, 1f);
        public Color NightFogColor = new Color(0.529412f, 0.321569f, 0.611765f, 1f);

        [Header("天空盒")]
        public float DaySkyboxExposure = 1f;
        public float NightSkyboxExposure = 1f;
        public float DayCubemapTransition = 0.0f;
        public float NightCubemapTransition = 1.0f;

        [Header("草地")]
        [Tooltip("Terrain 草地使用的材质球列表。SNature/Grass 的 Base Color 对应 _Color 属性。")]
        public Material[] GrassMaterials;

        public Color DayGrassColor = new Color(0.0f, 1.0f, 0.0f, 1.0f);
        public Color NightGrassColor = new Color(0.498039f, 0.498039f, 0.498039f, 1f);

        public float TimeOfDayHours { get; private set; }
        public uint GameTime => ClampToGameTime(_gameTimePrecise);
        public bool HasServerGameTime { get; private set; }

        private Material _originalSkybox;
        private Material _runtimeSkybox;
        private Color[] _originalGrassColors;
        private bool[] _hasOriginalGrassColors;
        private double _gameTimePrecise;

        private void Awake()
        {
            TimeOfDayHours = NormalizeHour(InitialHour);
            _gameTimePrecise = TimeOfDayHours * MinutesPerHour;
            if (Sun == null) Sun = RenderSettings.sun;

            _originalSkybox = RenderSettings.skybox;
            if (_originalSkybox != null)
            {
                // 运行时克隆一份天空盒材质,避免 Play Mode 中直接改项目里的 shared material 资产。
                _runtimeSkybox = new Material(_originalSkybox);
                _runtimeSkybox.name = "Runtime DayNight Skybox";
                RenderSettings.skybox = _runtimeSkybox;
            }

            if (GrassMaterials != null && GrassMaterials.Length > 0)
            {
                // 草材质是项目资产引用,运行时会直接影响所有使用它的 Terrain 草。逐个缓存原色,退出时还原。
                _originalGrassColors = new Color[GrassMaterials.Length];
                _hasOriginalGrassColors = new bool[GrassMaterials.Length];
                for (int i = 0; i < GrassMaterials.Length; i++)
                {
                    Material material = GrassMaterials[i];
                    if (material == null || !material.HasProperty(GrassColorProperty)) continue;

                    _originalGrassColors[i] = material.GetColor(GrassColorProperty);
                    _hasOriginalGrassColors[i] = true;
                }
            }

            ApplyTimeOfDay(TimeOfDayHours);
        }

        private void Update()
        {
            AdvancePredictedTime(Time.deltaTime);
            ApplyTimeOfDay(TimeOfDayHours);
        }

        public void SkipToNextHour()
        {
            // 手动调时间时永远跳到“下一小时的 00 分”,即便当前刚好已经是整点也继续往后走一小时。
            SetGameTime(CalculateNextHourGameTime());
        }

        public void SyncFromServerGameTime(uint gameTime)
        {
            HasServerGameTime = true;
            SetGameTime(gameTime);
        }

        public uint CalculateNextHourGameTime()
        {
            uint current = GameTime;
            uint minuteOfDay = current % MinutesPerDay;
            uint nextHour = minuteOfDay / MinutesPerHourInt + 1u;
            uint targetMinuteOfDay = nextHour * MinutesPerHourInt % MinutesPerDay;

            ulong target = (ulong)(current - minuteOfDay) + targetMinuteOfDay;
            if (targetMinuteOfDay <= minuteOfDay)
                target += MinutesPerDay;

            return target > uint.MaxValue ? uint.MaxValue : (uint)target;
        }

        public uint CalculateExtraDaysForTarget(uint targetGameTime)
        {
            uint currentDay = GameTime / MinutesPerDay;
            uint targetDay = targetGameTime / MinutesPerDay;
            return targetDay > currentDay ? targetDay - currentDay : 0u;
        }

        private void OnDestroy()
        {
            if (_runtimeSkybox != null && RenderSettings.skybox == _runtimeSkybox)
                RenderSettings.skybox = _originalSkybox;
            if (_runtimeSkybox != null)
                Destroy(_runtimeSkybox);

            if (GrassMaterials != null && _originalGrassColors != null && _hasOriginalGrassColors != null)
            {
                int count = GrassMaterials.Length;
                if (_originalGrassColors.Length < count) count = _originalGrassColors.Length;
                if (_hasOriginalGrassColors.Length < count) count = _hasOriginalGrassColors.Length;
                for (int i = 0; i < count; i++)
                {
                    Material material = GrassMaterials[i];
                    if (!_hasOriginalGrassColors[i] || material == null || !material.HasProperty(GrassColorProperty)) continue;

                    material.SetColor(GrassColorProperty, _originalGrassColors[i]);
                }
            }
        }

        private void ApplyTimeOfDay(float hour)
        {
            float dayFactor = ComputeDayFactor(hour);
            float smoothDay = Mathf.SmoothStep(0f, 1f, dayFactor);

            ApplySun(hour, smoothDay);
            ApplyEnvironment(smoothDay);
            ApplySkybox(smoothDay);
            ApplyGrass(smoothDay);
        }

        private void AdvancePredictedTime(float deltaTime)
        {
            if (deltaTime <= 0f) return;

            // 客户端把协议里的 game_time 当作“游戏分钟刻度”使用;服务端每现实秒 +1,
            // 正好对应默认的现实 1 秒 = 游戏 1 分钟。
            double gameMinutes = GameMinutesPerRealSecond * deltaTime;
            _gameTimePrecise = Math.Min(uint.MaxValue, _gameTimePrecise + gameMinutes);
            TimeOfDayHours = GameTimeToHour(_gameTimePrecise);
        }

        private void SetGameTime(uint gameTime)
        {
            _gameTimePrecise = gameTime;
            TimeOfDayHours = GameTimeToHour(gameTime);
            ApplyTimeOfDay(TimeOfDayHours);
        }

        private void ApplySun(float hour, float dayFactor)
        {
            if (Sun == null) return;

            // 6 点太阳在地平线,12 点最高,18 点落到地平线下。
            float pitch = hour / HoursPerDay * 360f - 90f;
            Sun.transform.rotation = Quaternion.Euler(pitch, SunYaw, SunRoll);
            Sun.intensity = Mathf.Lerp(NightSunIntensity, DaySunIntensity, dayFactor);

            Color dayColor = Color.Lerp(HorizonSunColor, NoonSunColor, dayFactor);
            Sun.color = Color.Lerp(NightSunColor, dayColor, dayFactor);
        }

        private void ApplyEnvironment(float dayFactor)
        {
            RenderSettings.ambientIntensity = Mathf.Lerp(NightAmbientIntensity, DayAmbientIntensity, dayFactor);
            RenderSettings.reflectionIntensity = Mathf.Lerp(0.25f, 1.0f, dayFactor);
            if (RenderSettings.fog)
                RenderSettings.fogColor = Color.Lerp(NightFogColor, DayFogColor, dayFactor);
        }

        private void ApplySkybox(float dayFactor)
        {
            if (_runtimeSkybox == null) return;

            if (_runtimeSkybox.HasProperty("_Exposure"))
                _runtimeSkybox.SetFloat("_Exposure", Mathf.Lerp(NightSkyboxExposure, DaySkyboxExposure, dayFactor));

            // BOXOPHOBIC Skybox Cubemap Blend:0=Blue Sky,1=Night Sky。
            if (_runtimeSkybox.HasProperty("_CubemapTransition"))
                _runtimeSkybox.SetFloat("_CubemapTransition", Mathf.Lerp(NightCubemapTransition, DayCubemapTransition, dayFactor));
        }

        private void ApplyGrass(float dayFactor)
        {
            if (GrassMaterials == null) return;

            Color grassColor = Color.Lerp(NightGrassColor, DayGrassColor, dayFactor);
            foreach (Material material in GrassMaterials)
            {
                if (material == null || !material.HasProperty(GrassColorProperty)) continue;

                material.SetColor(GrassColorProperty, grassColor);
            }
        }

        private static float ComputeDayFactor(float hour)
        {
            // 正午为 1,日出/日落为 0,夜晚保持 0。
            float angle = (hour - 6f) / 12f * Mathf.PI;
            return Mathf.Clamp01(Mathf.Sin(angle));
        }

        private static float NormalizeHour(float hour)
        {
            hour %= HoursPerDay;
            if (hour < 0f) hour += HoursPerDay;
            return hour;
        }

        private static float GameTimeToHour(double gameTime)
        {
            double minuteOfDay = gameTime % MinutesPerDay;
            if (minuteOfDay < 0d) minuteOfDay += MinutesPerDay;
            return (float)(minuteOfDay / MinutesPerHour);
        }

        private static uint ClampToGameTime(double gameTime)
        {
            if (gameTime <= 0d) return 0u;
            if (gameTime >= uint.MaxValue) return uint.MaxValue;
            return (uint)Math.Floor(gameTime);
        }
    }
}
