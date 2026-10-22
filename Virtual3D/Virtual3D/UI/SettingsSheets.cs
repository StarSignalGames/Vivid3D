using System;
using System.ComponentModel;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.UI;
using VirtualEditor;

namespace VirtualEditor.UI
{
    /// <summary>Tools → Settings → Global. Display HDR, edited through the properties editor.</summary>
    public sealed class GlobalSettingsSheet
    {
        [ShowInEditor]
        [Category("Display HDR")]
        [DisplayName("Enable Display HDR")]
        [Description("Applies to the whole editor window. Saved in editor config, not the scene.")]
        public bool Enable
        {
            get => HdrDisplay.Enable;
            set
            {
                HdrDisplay.Enable = value;
                HdrDisplay.Apply(recreateSwapchain: true);
                EditorGlobals.SaveEditorConfig();
            }
        }

        [ShowInEditor]
        [Category("Display HDR")]
        [DisplayName("Output Mode")]
        public HdrOutputMode OutputMode
        {
            get => HdrDisplay.PreferredMode;
            set
            {
                HdrDisplay.PreferredMode = value;
                HdrDisplay.Apply(recreateSwapchain: true);
                EditorGlobals.SaveEditorConfig();
            }
        }

        [ShowInEditor]
        [Category("Display HDR")]
        [DisplayName("Paper White (nits)")]
        public float PaperWhiteNits
        {
            get => HdrDisplay.PaperWhiteNits;
            set => ApplyTone(value, HdrDisplay.MaxNits, HdrDisplay.UiBrightness);
        }

        [ShowInEditor]
        [Category("Display HDR")]
        [DisplayName("Max Display Nits")]
        public float MaxNits
        {
            get => HdrDisplay.MaxNits;
            set => ApplyTone(HdrDisplay.PaperWhiteNits, value, HdrDisplay.UiBrightness);
        }

        [ShowInEditor]
        [Category("Display HDR")]
        [DisplayName("UI Brightness")]
        public float UiBrightness
        {
            get => HdrDisplay.UiBrightness;
            set => ApplyTone(HdrDisplay.PaperWhiteNits, HdrDisplay.MaxNits, value);
        }

        private static void ApplyTone(float paper, float max, float ui)
        {
            HdrDisplay.PaperWhiteNits = paper;
            HdrDisplay.MaxNits = max;
            HdrDisplay.UiBrightness = ui;
            HdrDisplay.ClampSettings();
            HdrDisplay.Apply(recreateSwapchain: false);
            EditorGlobals.SaveEditorConfig();
        }
    }

    /// <summary>
    /// Tools → Settings → Render. The same renderer fields the old render dialog wrote,
    /// exposed so the properties editor can edit them.
    /// </summary>
    public sealed class RenderSettingsSheet
    {
        public int Revision { get; private set; }

        private static void Touch()
        {
            if (EditorGlobals.CurrentGraph != null)
                EditorGlobals.CurrentGraph.IsDirty = true;
            GameRenderer.InvalidateAllCaches();
        }

        /// <summary>Cull toggles only need a resolve rebuild — full InvalidateAllCaches races UI samplers.</summary>
        private static void TouchCull()
        {
            if (EditorGlobals.CurrentGraph != null)
                EditorGlobals.CurrentGraph.IsDirty = true;
            GameRenderer.NotifyCullModeChanged();
        }

        private static void TouchRt()
        {
            Touch();
            VulkanRTManager.Current?.RequestRtQualitySettle();
        }

        private void Bump() => Revision++;

        [ShowInEditor]
        [Category("Shadows")]
        [DisplayName("Shadow Map Cache")]
        public bool ShadowMapCache
        {
            get => GameRenderer.EnableShadowMapCache;
            set { GameRenderer.EnableShadowMapCache = value; Touch(); }
        }

        [ShowInEditor]
        [Category("Ray Tracing")]
        [DisplayName("Raytracing Setup")]
        public RaytracingSetup RaytracingSetup
        {
            get => RtSettings.Setup;
            set
            {
                if (value == RaytracingSetup.Custom)
                    return;
                RtSettings.ApplySetup(value);
                TouchRt();
                Bump();
            }
        }

        [ShowInEditor]
        [Category("Ray Tracing")]
        [DisplayName("Reflections")]
        public RtReflectionQuality ReflectionQuality
        {
            get => RtSettings.ReflectionQuality;
            set
            {
                if (value == RtReflectionQuality.Custom)
                    return;
                RtSettings.ApplyReflectionQuality(value);
                TouchRt();
                Bump();
            }
        }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("Enable Reflections")]
        public bool RtReflections { get => RtSettings.EnableReflections; set { RtSettings.EnableReflections = value; TouchRt(); } }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("Billboard Reflections")]
        public bool RtBillboardReflections { get => RtSettings.EnableBillboardReflections; set { RtSettings.EnableBillboardReflections = value; TouchRt(); } }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("Enable Shadows")]
        public bool RtShadows { get => RtSettings.EnableShadows; set { RtSettings.EnableShadows = value; RtSettings.NotifyManualEdit(); TouchRt(); } }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("Other Lights Add Light")]
        public bool RtFillLights { get => RtSettings.EnableFillLights; set { RtSettings.EnableFillLights = value; RtSettings.NotifyManualEdit(); TouchRt(); } }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("Dielectric Reflections")]
        public bool RtDielectric { get => RtSettings.EnableDielectricReflections; set { RtSettings.EnableDielectricReflections = value; RtSettings.NotifyReflectionEdit(); TouchRt(); } }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("Skybox Reflections")]
        public bool RtSkyboxReflections { get => RtSettings.EnableSkyboxReflections; set { RtSettings.EnableSkyboxReflections = value; TouchRt(); } }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("Bounce Count")]
        public int RtBounces { get => RtSettings.BounceCount; set { RtSettings.BounceCount = Math.Clamp(value, RtSettings.MinBounces, RtSettings.MaxBounces); RtSettings.NotifyManualEdit(); TouchRt(); } }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("Max Ray Distance")]
        public float RtMaxDistance { get => RtSettings.MaxRayDistance; set { RtSettings.MaxRayDistance = value; RtSettings.NotifyManualEdit(); TouchRt(); } }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("Shadow Ray Bias")]
        public float RtShadowBias { get => RtSettings.ShadowRayBias; set { RtSettings.ShadowRayBias = value; RtSettings.NotifyManualEdit(); TouchRt(); } }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("Roughness Scale")]
        public float RtRoughnessScale { get => RtSettings.RoughnessScale; set { RtSettings.RoughnessScale = value; RtSettings.NotifyManualEdit(); TouchRt(); } }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("Roughness Bias")]
        public float RtRoughnessBias { get => RtSettings.RoughnessBias; set { RtSettings.RoughnessBias = value; RtSettings.NotifyManualEdit(); TouchRt(); } }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("Metallic Scale")]
        public float RtMetallicScale { get => RtSettings.MetallicScale; set { RtSettings.MetallicScale = value; RtSettings.NotifyManualEdit(); TouchRt(); } }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("Metallic Bias")]
        public float RtMetallicBias { get => RtSettings.MetallicBias; set { RtSettings.MetallicBias = value; RtSettings.NotifyManualEdit(); TouchRt(); } }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("Reflection Softness")]
        public float RtReflectionSoftness { get => RtSettings.ReflectionSoftness; set { RtSettings.ReflectionSoftness = value; RtSettings.NotifyReflectionEdit(); TouchRt(); } }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("Reflection Metallic Min")]
        public float RtMetallicMin { get => RtSettings.ReflectionMetallicMin; set { RtSettings.ReflectionMetallicMin = value; RtSettings.NotifyReflectionEdit(); TouchRt(); } }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("Indirect Scale")]
        public float RtIndirect { get => RtSettings.IndirectScale; set { RtSettings.IndirectScale = value; RtSettings.NotifyManualEdit(); TouchRt(); } }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("Environment Intensity")]
        public float RtEnvIntensity { get => RtSettings.EnvIntensity; set { RtSettings.EnvIntensity = value; RtSettings.NotifyManualEdit(); TouchRt(); } }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("Denoise")]
        public bool RtDenoise { get => RtSettings.EnableDenoise; set { RtSettings.EnableDenoise = value; RtSettings.NotifyManualEdit(); TouchRt(); } }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("Denoise Passes")]
        public int RtDenoisePasses { get => RtSettings.DenoisePasses; set { RtSettings.DenoisePasses = Math.Clamp(value, RtSettings.MinDenoisePasses, RtSettings.MaxDenoisePasses); RtSettings.NotifyManualEdit(); TouchRt(); } }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("Firefly Clamp")]
        public bool RtFirefly { get => RtSettings.EnableFireflyClamp; set { RtSettings.EnableFireflyClamp = value; RtSettings.NotifyManualEdit(); TouchRt(); } }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("Firefly Threshold")]
        public float RtFireflyThreshold { get => RtSettings.FireflyThreshold; set { RtSettings.FireflyThreshold = value; RtSettings.NotifyManualEdit(); TouchRt(); } }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("Firefly Mix")]
        public float RtFireflyMix { get => RtSettings.FireflyMix; set { RtSettings.FireflyMix = value; RtSettings.NotifyManualEdit(); TouchRt(); } }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("Spatial Strength")]
        public float RtSpatialStrength { get => RtSettings.SpatialStrength; set { RtSettings.SpatialStrength = value; RtSettings.NotifyManualEdit(); TouchRt(); } }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("Depth Sensitivity")]
        public float RtDepthSensitivity { get => RtSettings.DepthSensitivity; set { RtSettings.DepthSensitivity = value; RtSettings.NotifyManualEdit(); TouchRt(); } }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("Normal Sensitivity")]
        public float RtNormalSensitivity { get => RtSettings.NormalSensitivity; set { RtSettings.NormalSensitivity = value; RtSettings.NotifyManualEdit(); TouchRt(); } }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("Luma Sensitivity")]
        public float RtLumaSensitivity { get => RtSettings.LumaSensitivity; set { RtSettings.LumaSensitivity = value; RtSettings.NotifyManualEdit(); TouchRt(); } }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("Temporal")]
        public bool RtTemporal { get => RtSettings.EnableTemporal; set { RtSettings.EnableTemporal = value; RtSettings.NotifyManualEdit(); TouchRt(); } }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("Temporal History")]
        public float RtTemporalHistory { get => RtSettings.TemporalHistory; set { RtSettings.TemporalHistory = value; RtSettings.NotifyManualEdit(); TouchRt(); } }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("Ray-Traced Anti-Aliasing")]
        public bool RtAntiAliasing { get => RtSettings.EnableRtAntiAliasing; set { RtSettings.EnableRtAntiAliasing = value; TouchRt(); } }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("Distance Anti-Aliasing")]
        public bool RtDistanceAa { get => RtSettings.EnableDistanceRtAa; set { RtSettings.EnableDistanceRtAa = value; TouchRt(); } }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("Ray-Traced Water")]
        public bool RtWater { get => RtSettings.EnableRtWater; set { RtSettings.EnableRtWater = value; TouchRt(); } }

        [ShowInEditor, Category("Ray Tracing"), DisplayName("RT Water Hybrid SSR")]
        public bool RtWaterHybridSsr { get => RtSettings.EnableRtWaterHybridSsr; set { RtSettings.EnableRtWaterHybridSsr = value; TouchRt(); } }

        /// <summary>1.0 = raster/FSR render size; 0.5 = half. Shared with Performance.</summary>
        [ShowInEditor, Category("Ray Tracing"), DisplayName("RT Trace Scale"), Range(0.25f, 1f)]
        public float RtTraceScale
        {
            get => RtSettings.TraceResolutionScale;
            set
            {
                RtSettings.TraceResolutionScale = value;
                RtSettings.Clamp();
                RtSettings.NotifyManualEdit();
                TouchRt();
            }
        }

        [ShowInEditor, Category("Environment"), DisplayName("Environment")]
        public EnvironmentType Environment
        {
            get => GameRenderer.ActiveEnvironmentType;
            set
            {
                GameRenderer.ActiveEnvironmentType = value;
                if (GameRenderer.UsesPbrSky)
                {
                    PbrSkySettings.ForceIblRebake = true;
                    PbrSkySettings.LastIblBakeHours = float.NaN;
                }
                Touch();
            }
        }

        [ShowInEditor, Category("Environment"), DisplayName("Image-Based Lighting")]
        public bool ImageBasedLighting { get => GameRenderer.EnableIBL; set { GameRenderer.EnableIBL = value; Touch(); } }

        [ShowInEditor, Category("Lighting"), DisplayName("Soft Shadow Umbra Floor")]
        [Description("When on, deep cast shadows keep ~12% of the light (old soft fill). Off = fully black umbras unless another light or IBL hits them.")]
        public bool SoftShadowUmbraFloor
        {
            get => GameRenderer.SoftShadowUmbraFloor;
            set
            {
                GameRenderer.SoftShadowUmbraFloor = value;
                EngineSettings.Current.SoftShadowUmbraFloor = value;
                Touch();
            }
        }

        [ShowInEditor, Category("Environment"), DisplayName("HDR Path")]
        public string EnvironmentHdrPath
        {
            get => GameRenderer.EnvironmentHdrPath ?? "";
            set
            {
                GameRenderer.EnvironmentHdrPath = ResourceManager.NormalizePath(value ?? "");
                Touch();
            }
        }

        [ShowInEditor, Category("Environment"), DisplayName("HDR Brightness")]
        public float EnvironmentHdrBrightness
        {
            get => GameRenderer.EnvironmentHdrBrightness;
            set { GameRenderer.EnvironmentHdrBrightness = value; Touch(); }
        }

        [ShowInEditor, Category("Environment"), DisplayName("Background Color")]
        public Vector3 EnvironmentColor
        {
            get => GameRenderer.EnvironmentColor;
            set { GameRenderer.EnvironmentColor = value; Touch(); }
        }

        [ShowInEditor, Category("Environment"), DisplayName("Time of Day Preset")]
        public PbrSkyTimePreset TimeOfDayPreset
        {
            get => PbrSkySettings.DetectTimePreset();
            set
            {
                if (value == PbrSkyTimePreset.Custom)
                    return;
                PbrSkySettings.ApplyTimePreset(value);
                PbrSkySettings.ForceIblRebake = true;
                Touch();
                Bump();
            }
        }

        [ShowInEditor, Category("Environment"), DisplayName("Time of Day (hours)")]
        public float TimeOfDayHours
        {
            get => PbrSkySettings.TimeOfDayHours;
            set
            {
                PbrSkySettings.TimeOfDayHours = value;
                PbrSkySettings.ForceIblRebake = true;
                Touch();
            }
        }

        [ShowInEditor, Category("Environment"), DisplayName("Day of Year")]
        public int DayOfYear
        {
            get => PbrSkySettings.DayOfYear;
            set
            {
                PbrSkySettings.DayOfYear = Math.Clamp(value, 1, 366);
                PbrSkySettings.ForceIblRebake = true;
                Touch();
            }
        }

        [ShowInEditor, Category("Environment"), DisplayName("Latitude")]
        public float Latitude
        {
            get => PbrSkySettings.LatitudeDeg;
            set { PbrSkySettings.LatitudeDeg = value; PbrSkySettings.ForceIblRebake = true; Touch(); }
        }

        [ShowInEditor, Category("Environment"), DisplayName("Longitude")]
        public float Longitude
        {
            get => PbrSkySettings.LongitudeDeg;
            set { PbrSkySettings.LongitudeDeg = value; PbrSkySettings.ForceIblRebake = true; Touch(); }
        }

        [ShowInEditor, Category("Environment"), DisplayName("Play Rate")]
        public float PlayRate
        {
            get => PbrSkySettings.PlayRate;
            set { PbrSkySettings.PlayRate = value; Touch(); }
        }

        [ShowInEditor, Category("Clouds"), DisplayName("Volumetric Clouds")]
        public bool Clouds
        {
            get => CloudSettings.Enabled;
            set { CloudSettings.Enabled = value; CloudSettings.MarkTemporalDirty(); Touch(); }
        }

        [ShowInEditor, Category("Clouds"), DisplayName("Amount")]
        public CloudAmountPreset CloudAmount
        {
            get => CloudSettings.DetectAmountPreset();
            set
            {
                if (value == CloudAmountPreset.Custom) return;
                CloudSettings.ApplyAmountPreset(value);
                Touch();
                Bump();
            }
        }

        [ShowInEditor, Category("Clouds"), DisplayName("Quality")]
        public CloudQualityPreset CloudQuality
        {
            get => CloudSettings.DetectQualityPreset();
            set { CloudSettings.ApplyQualityPreset(value); Touch(); Bump(); }
        }

        [ShowInEditor, Category("Clouds"), DisplayName("Wind")]
        public CloudWindPreset CloudWind
        {
            get => CloudSettings.DetectWindPreset();
            set
            {
                if (value == CloudWindPreset.Custom) return;
                CloudSettings.ApplyWindPreset(value);
                Touch();
                Bump();
            }
        }

        [ShowInEditor, Category("Clouds"), DisplayName("Light Shafts")]
        public bool LightShafts
        {
            get => CloudSettings.EnableEpipolarShafts;
            set { CloudSettings.EnableEpipolarShafts = value; CloudSettings.MarkTemporalDirty(); Touch(); }
        }

        [ShowInEditor, Category("Clouds"), DisplayName("Shaft Strength")]
        public CloudShaftStrengthPreset ShaftStrength
        {
            get => CloudSettings.DetectShaftStrengthPreset();
            set
            {
                if (value == CloudShaftStrengthPreset.Custom) return;
                CloudSettings.ApplyShaftStrengthPreset(value);
                Touch();
                Bump();
            }
        }

        [ShowInEditor, Category("Clouds"), DisplayName("Seed")]
        public int CloudSeed
        {
            get => CloudSettings.Seed;
            set { CloudSettings.Seed = value; CloudSettings.MarkBakeDirty(); Touch(); }
        }

        [ShowInEditor, Category("Clouds"), DisplayName("Center")]
        public Vector3 CloudCenter
        {
            get => CloudSettings.Center;
            set { CloudSettings.Center = value; CloudSettings.MarkBakeDirty(); Touch(); }
        }

        [ShowInEditor, Category("Clouds"), DisplayName("Half Extents")]
        public Vector3 CloudHalfExtents
        {
            get => CloudSettings.HalfExtents;
            set { CloudSettings.HalfExtents = value; CloudSettings.MarkBakeDirty(); Touch(); }
        }

        [ShowInEditor, Category("Weather"), DisplayName("Rain Preset")]
        public RainWeatherPreset RainPreset
        {
            get => RainWeatherSettings.DetectPreset();
            set
            {
                if (value == RainWeatherPreset.Custom) return;
                RainWeatherSettings.ApplyPreset(value);
                RainWeatherSystem.SyncPostProcesses();
                Touch();
                Bump();
            }
        }

        [ShowInEditor, Category("Weather"), DisplayName("Enable Rain")]
        public bool Rain { get => RainWeatherSettings.Enabled; set { RainWeatherSettings.Enabled = value; Touch(); } }

        [ShowInEditor, Category("Weather"), DisplayName("Intensity")]
        public float RainIntensity { get => RainWeatherSettings.Intensity; set { RainWeatherSettings.Intensity = Math.Clamp(value, 0f, 1f); Touch(); } }

        [ShowInEditor, Category("Weather"), DisplayName("Wind")]
        public Vector3 RainWind { get => RainWeatherSettings.Wind; set { RainWeatherSettings.Wind = value; Touch(); } }

        [ShowInEditor, Category("Weather"), DisplayName("Streak Density")]
        public float RainStreakDensity { get => RainWeatherSettings.StreakDensity; set { RainWeatherSettings.StreakDensity = Math.Clamp(value, 0.05f, 2.5f); Touch(); } }

        [ShowInEditor, Category("Weather"), DisplayName("Fall Speed Base")]
        public float RainFallBase { get => RainWeatherSettings.FallSpeedBase; set { RainWeatherSettings.FallSpeedBase = Math.Clamp(value, 1f, 20f); Touch(); } }

        [ShowInEditor, Category("Weather"), DisplayName("Fall Speed Boost")]
        public float RainFallBoost { get => RainWeatherSettings.FallSpeedBoost; set { RainWeatherSettings.FallSpeedBoost = Math.Clamp(value, 0f, 12f); Touch(); } }

        [ShowInEditor, Category("Weather"), DisplayName("Box Height")]
        public float RainBoxHeight { get => RainWeatherSettings.RainBoxHeight; set { RainWeatherSettings.RainBoxHeight = Math.Clamp(value, 8f, 80f); Touch(); } }

        [ShowInEditor, Category("Weather"), DisplayName("Puddle Amount")]
        public float PuddleAmount { get => RainWeatherSettings.PuddleAmount; set { RainWeatherSettings.PuddleAmount = Math.Clamp(value, 0f, 1f); Touch(); } }

        [ShowInEditor, Category("Weather"), DisplayName("Puddle Radius")]
        public float PuddleRadius { get => RainWeatherSettings.PuddleRadius; set { RainWeatherSettings.PuddleRadius = Math.Clamp(value, 6f, 400f); Touch(); } }

        [ShowInEditor, Category("Weather"), DisplayName("Puddle Fade Seconds")]
        public float PuddleFade { get => RainWeatherSettings.PuddleFadeSeconds; set { RainWeatherSettings.PuddleFadeSeconds = Math.Clamp(value, 0.15f, 8f); Touch(); } }

        [ShowInEditor, Category("Weather"), DisplayName("Wetness Gain")]
        public float WetnessGain { get => RainWeatherSettings.WetnessGain; set { RainWeatherSettings.WetnessGain = Math.Clamp(value, 0.01f, 2f); Touch(); } }

        [ShowInEditor, Category("Weather"), DisplayName("Wetness Loss")]
        public float WetnessLoss { get => RainWeatherSettings.WetnessLoss; set { RainWeatherSettings.WetnessLoss = Math.Clamp(value, 0.01f, 2f); Touch(); } }

        [ShowInEditor, Category("Weather"), DisplayName("Indoor Occlusion")]
        public bool IndoorOcclusion { get => RainWeatherSettings.IndoorOcclusion; set { RainWeatherSettings.IndoorOcclusion = value; Touch(); } }

        [ShowInEditor, Category("Weather"), DisplayName("Splashes")]
        public bool RainSplashes { get => RainWeatherSettings.Splashes; set { RainWeatherSettings.Splashes = value; Touch(); } }

        [ShowInEditor, Category("Weather"), DisplayName("Splash Rate")]
        public float SplashRate { get => RainWeatherSettings.SplashRate; set { RainWeatherSettings.SplashRate = Math.Clamp(value, 0f, 2.5f); Touch(); } }

        [ShowInEditor, Category("Weather"), DisplayName("Volume Haze")]
        public bool VolumeHaze
        {
            get => RainWeatherSettings.VolumeHaze;
            set { RainWeatherSettings.VolumeHaze = value; RainWeatherSystem.SyncPostProcesses(); Touch(); }
        }

        [ShowInEditor, Category("Weather"), DisplayName("Volume Strength")]
        public float VolumeStrength { get => RainWeatherSettings.VolumeStrength; set { RainWeatherSettings.VolumeStrength = Math.Clamp(value, 0f, 2f); Touch(); } }

        [ShowInEditor, Category("Weather"), DisplayName("Screen Flecks")]
        public bool LensFlecks
        {
            get => RainWeatherSettings.LensFlecks;
            set { RainWeatherSettings.LensFlecks = value; RainWeatherSystem.SyncPostProcesses(); Touch(); }
        }

        [ShowInEditor, Category("Weather"), DisplayName("Fleck Strength")]
        public float LensStrength { get => RainWeatherSettings.LensStrength; set { RainWeatherSettings.LensStrength = Math.Clamp(value, 0f, 2f); Touch(); } }

        [ShowInEditor, Category("Post Processing"), DisplayName("Ambient Occlusion (GTAO)")]
        public bool Gtao { get => GameRenderer.EnableGtao; set { GameRenderer.EnableGtao = value; Touch(); } }

        [ShowInEditor, Category("Post Processing"), DisplayName("GTAO Radius")]
        public float GtaoRadius { get => GameRenderer.GtaoRadius; set { GameRenderer.GtaoRadius = Math.Clamp(value, 0.05f, 8f); Touch(); } }

        [ShowInEditor, Category("Post Processing"), DisplayName("GTAO Intensity")]
        public float GtaoIntensity { get => GameRenderer.GtaoIntensity; set { GameRenderer.GtaoIntensity = Math.Clamp(value, 0f, 4f); Touch(); } }

        [ShowInEditor, Category("Post Processing"), DisplayName("GTAO Quality")]
        public int GtaoQuality { get => GameRenderer.GtaoQuality; set { GameRenderer.GtaoQuality = Math.Clamp(value, 0, 2); Touch(); } }

        [ShowInEditor, Category("Post Processing"), DisplayName("Emissive Bloom")]
        public bool EmissiveBloom
        {
            get => GameRenderer.EnableEmissiveBloom;
            set
            {
                GameRenderer.EnableEmissiveBloom = value;
                // Keep EngineSettings.BloomQuality in sync — otherwise NotifyChanged/Load would
                // re-apply Mid tiers and turn bloom back on after unrelated Performance edits.
                if (!value)
                    EngineSettings.Current.BloomQuality = PostEffectQuality.Off;
                else if (EngineSettings.Current.BloomQuality == PostEffectQuality.Off)
                    EngineSettings.Current.BloomQuality = PostEffectQuality.Mid;
                Touch();
            }
        }

        [ShowInEditor, Category("Post Processing"), DisplayName("Bloom Intensity")]
        public float BloomIntensity { get => GameRenderer.EmissiveBloomIntensity; set { GameRenderer.EmissiveBloomIntensity = value; Touch(); } }

        [ShowInEditor, Category("Post Processing"), DisplayName("Bloom Blur Radius")]
        public float BloomBlurRadius { get => GameRenderer.EmissiveBloomBlurRadius; set { GameRenderer.EmissiveBloomBlurRadius = value; Touch(); } }

        [ShowInEditor, Category("Post Processing"), DisplayName("Bloom Blur Passes")]
        public int BloomPasses { get => GameRenderer.EmissiveBloomBlurPasses; set { GameRenderer.EmissiveBloomBlurPasses = value; Touch(); } }

        [ShowInEditor, Category("Post Processing"), DisplayName("Bloom Boost")]
        public float BloomBoost { get => GameRenderer.EmissiveBloomBoost; set { GameRenderer.EmissiveBloomBoost = value; Touch(); } }

        [ShowInEditor, Category("Post Processing"), DisplayName("Bloom Threshold")]
        public float BloomThreshold { get => GameRenderer.EmissiveBloomThreshold; set { GameRenderer.EmissiveBloomThreshold = value; Touch(); } }

        [ShowInEditor, Category("Volumetrics"), DisplayName("Volumetric Fog")]
        public bool VolumetricFog { get => GameRenderer.EnableVolumetricFog; set { GameRenderer.EnableVolumetricFog = value; Touch(); } }

        [ShowInEditor, Category("Volumetrics"), DisplayName("Shadow Contrast")]
        public float VolShadowContrast { get => GameRenderer.VolumetricShadowContrast; set { GameRenderer.VolumetricShadowContrast = value; Touch(); } }

        [ShowInEditor, Category("Volumetrics"), DisplayName("Shadow Softness")]
        public float VolShadowSoftness { get => GameRenderer.VolumetricShadowSoftness; set { GameRenderer.VolumetricShadowSoftness = value; Touch(); } }

        [ShowInEditor, Category("Volumetrics"), DisplayName("Shadow Floor")]
        public float VolShadowFloor { get => GameRenderer.VolumetricShadowFloor; set { GameRenderer.VolumetricShadowFloor = value; Touch(); } }

        [ShowInEditor, Category("Volumetrics"), DisplayName("Scattering Scale")]
        public float VolScattering { get => GameRenderer.VolumetricScatteringScale; set { GameRenderer.VolumetricScatteringScale = value; Touch(); } }

        [ShowInEditor, Category("Volumetrics"), DisplayName("Temporal History")]
        public bool VolTemporal { get => GameRenderer.EnableVolumetricTemporal; set { GameRenderer.EnableVolumetricTemporal = value; Touch(); } }

        [ShowInEditor, Category("Volumetrics"), DisplayName("Temporal Blend")]
        public float VolTemporalBlend { get => GameRenderer.VolumetricTemporalBlend; set { GameRenderer.VolumetricTemporalBlend = value; Touch(); } }

        /// <summary>Same backing field as Ray Tracing → RT Trace Scale.</summary>
        [ShowInEditor, Category("Performance"), DisplayName("RT Trace Scale"), Range(0.25f, 1f)]
        public float PerfRtTraceScale
        {
            get => RtSettings.TraceResolutionScale;
            set
            {
                RtSettings.TraceResolutionScale = value;
                RtSettings.Clamp();
                RtSettings.NotifyManualEdit();
                TouchRt();
            }
        }

        [ShowInEditor, Category("Performance"), DisplayName("Scene MSAA")]
        public GameRenderer.MsaaQuality SceneMsaa
        {
            get => GameRenderer.SceneMsaaQuality;
            set
            {
                GameRenderer.SceneMsaaQuality = value;
                EngineSettings.Current.SceneAntiAliasing = EngineSettings.FromMsaa(value);
                Touch();
            }
        }

        [ShowInEditor, Category("Performance"), DisplayName("Overlay MSAA")]
        public GameRenderer.MsaaQuality OverlayMsaa
        {
            get => GameRenderer.OverlayMsaaQuality;
            set { GameRenderer.OverlayMsaaQuality = value; Touch(); }
        }

        [ShowInEditor, Category("Performance"), DisplayName("Editor GUI MSAA")]
        public GameRenderer.MsaaQuality EditorGuiMsaa
        {
            get => GameRenderer.EditorGuiMsaaQuality;
            set { GameRenderer.EditorGuiMsaaQuality = value; Touch(); }
        }

        [ShowInEditor, Category("Performance"), DisplayName("Game GUI MSAA")]
        public GameRenderer.MsaaQuality GameGuiMsaa
        {
            get => GameRenderer.GameGuiMsaaQuality;
            set
            {
                GameRenderer.GameGuiMsaaQuality = value;
                EngineSettings.Current.GuiAntiAliasing = EngineSettings.FromMsaa(value);
                Touch();
            }
        }

        [ShowInEditor, Category("Performance"), DisplayName("Half-Res Deferred Shading")]
        public bool HalfResShading { get => GameRenderer.HalfResShading; set { GameRenderer.HalfResShading = value; Touch(); } }

        [ShowInEditor, Category("Performance"), DisplayName("Half-Res G-Buffer Resolve")]
        public bool HalfResResolve { get => GameRenderer.HalfResResolve; set { GameRenderer.HalfResResolve = value; Touch(); } }

        [ShowInEditor, Category("Performance"), DisplayName("Resolve Tile Skip")]
        public bool ResolveTileSkip { get => GameRenderer.ResolveTileSkip; set { GameRenderer.ResolveTileSkip = value; Touch(); } }

        [ShowInEditor, Category("Performance"), DisplayName("GPU-Driven Instances")]
        public bool GpuDrivenInstances { get => GameRenderer.GpuDrivenInstances; set { GameRenderer.GpuDrivenInstances = value; Touch(); } }

        [ShowInEditor, Category("Culling"), DisplayName("Instance Cull Mode")]
        [Description("Cpu No Cull: CPU fills draws. Instance Cull: flat GPU instance_cull + Hi-Z. Gpu Bvh Cull: hierarchical BVH compute (default).")]
        public GameRenderer.InstanceCullMode InstanceCullMode
        {
            get => GameRenderer.CullMode;
            set
            {
                GameRenderer.CullMode = value;
                EngineSettings.Current.InstanceCullMode = value;
                TouchCull();
            }
        }

        [ShowInEditor, Category("Culling"), DisplayName("Enable GPU BVH Cull")]
        [Description("On selects Gpu Bvh Cull. Off falls back to GPU Instance Cull (or stays Cpu No Cull).")]
        public bool EnableGpuBvhCull
        {
            get => GameRenderer.EnableGpuBvhCull;
            set
            {
                GameRenderer.EnableGpuBvhCull = value;
                EngineSettings.Current.EnableGpuBvhCull = value;
                TouchCull();
            }
        }

        [ShowInEditor, Category("Culling"), DisplayName("Occlusion Culling")]
        [Description("Prev-frame Hi-Z occlusion (GPU BVH leaves + instance cull). Off if meshes pop/disappear when dollying the camera.")]
        public bool EnableOcclusionCulling
        {
            get => GameRenderer.EnableOcclusionCulling;
            set
            {
                GameRenderer.EnableOcclusionCulling = value;
                EngineSettings.Current.EnableOcclusionCulling = value;
                TouchCull();
            }
        }

        [ShowInEditor, Category("Performance"), DisplayName("Upscaler")]
        public GameRenderer.UpScalingType Upscaler
        {
            get
            {
                if (GameRenderer.Current == null)
                    return GameRenderer.UpScalingType.None;
                // Show FSR3 while idle native init is pending so the dropdown does not snap back.
                if (GameRenderer.Current.FsrNativeInitPending)
                    return GameRenderer.UpScalingType.FSR3;
                return GameRenderer.Current.Upscaling;
            }
            set
            {
                if (GameRenderer.Current != null)
                {
                    if (value == GameRenderer.UpScalingType.FSR3)
                    {
                        GameRenderer.Current.EnableFsr3Quality();
                        EngineSettings.Current.AiScaling = AiScalingMode.FSR3;
                    }
                    else
                    {
                        if (value == GameRenderer.UpScalingType.None && GameRenderer.Current.RenderScale < 0.999f)
                        {
                            GameRenderer.Current.RenderScale = 1f;
                            EngineSettings.Current.RenderScale = 1f;
                        }
                        GameRenderer.Current.Upscaling = value;
                        EngineSettings.Current.AiScaling = EngineSettings.FromUpscaling(value);
                        if (value == GameRenderer.UpScalingType.None)
                            GameRenderer.Current.CancelFsrLifecycle();
                    }
                }
                Touch();
            }
        }

        [ShowInEditor, Category("Performance"), DisplayName("Internal Render Scale")]
        [Range(0.25f, 2f)]
        public float RenderScale
        {
            get => GameRenderer.Current?.RenderScale ?? 1f;
            set
            {
                float scale = Math.Clamp(value, 0.25f, 2f);
                if (GameRenderer.Current != null)
                {
                    if (Math.Abs(GameRenderer.Current.RenderScale - scale) < 0.0001f &&
                        Math.Abs(EngineSettings.Current.RenderScale - scale) < 0.0001f)
                        return;
                    GameRenderer.Current.RenderScale = scale;
                    EngineSettings.Current.RenderScale = scale;
                }
                Touch();
            }
        }

        [ShowInEditor, Category("Viewport"), DisplayName("Show Floor Grid")]
        public bool ShowFloorGrid
        {
            get => EditorGlobals.ShowViewportGrid;
            set
            {
                EditorGlobals.ShowViewportGrid = value;
                EditorGlobals.SaveEditorConfig();
            }
        }
    }

    /// <summary>Tools → Settings → Meshlets. Leaf meshlets, plus an optional Flux cut.</summary>
    public sealed class MeshletsSettingsSheet
    {
        [ShowInEditor, Category("Meshlets"), DisplayName("Enable")]
        [Description("Rigid meshes at or above the triangle threshold draw as meshlets (frustum and back-face cone). Skeletal meshes stay on the normal path.")]
        public bool Enable
        {
            get => GameRenderer.MeshletsEnabled;
            set => GameRenderer.MeshletsEnabled = value;
        }

        [ShowInEditor, Category("Meshlets"), DisplayName("Flux")]
        [Description("Use coarser cluster levels when the extra error is under about a pixel. Off keeps the original meshlets and only culls them.")]
        public bool Flux
        {
            get => GameRenderer.MeshletFlux;
            set => GameRenderer.MeshletFlux = value;
        }

        [ShowInEditor, Category("Meshlets"), DisplayName("Triangle Threshold")]
        [Description("Meshes with fewer triangles keep the normal hardware draw.")]
        public int TriangleThreshold
        {
            get => GameRenderer.MeshletTriangleThreshold;
            set => GameRenderer.MeshletTriangleThreshold = value;
        }
    }
}
