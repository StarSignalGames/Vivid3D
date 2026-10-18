using System;

namespace Virtual3D.Draw
{
    /// <summary>Named packs of tracing / denoise settings. Does not change reflection look.</summary>
    public enum RaytracingSetup
    {
        Custom = 0,
        Default,
        SharpMirrors,
        InteriorArchviz,
        ExteriorArchviz,
        GlossyMetals,
        BrushedMetal,
        WetSurfaces,
        ProductStudio,
        Cinematic,
        SoftIndirect,
        NightMood,
        StylizedClean,
        Performance,
        HighQuality,
        RawNoisy
    }

    /// <summary>Named reflection lobe. Independent of <see cref="RaytracingSetup"/>.</summary>
    public enum RtReflectionQuality
    {
        Custom = 0,
        LookingGlass,
        Polished,
        ClearCoat,
        Satin,
        Brushed,
        Frosted
    }

    /// <summary>
    /// Scene-tunable Vulkan ray-tracing look. Pushed into <see cref="RTConstants"/> each frame.
    /// </summary>
    public static class RtSettings
    {
        public const int MinBounces = 1;
        public const int MaxBounces = 8;
        public const int MinDenoisePasses = 1;
        public const int MaxDenoisePasses = 4;

        public static RaytracingSetup Setup { get; set; } = RaytracingSetup.Custom;
        public static RtReflectionQuality ReflectionQuality { get; set; } = RtReflectionQuality.Custom;

        public static int BounceCount { get; set; } = 2;
        public static float MaxRayDistance { get; set; } = 10000f;
        public static float ShadowRayBias { get; set; } = 0.01f;
        public static bool EnableReflections { get; set; } = true;
        /// <summary>When true, camera-facing billboard particles appear in RT reflection bounces (not primary rays).</summary>
        public static bool EnableBillboardReflections { get; set; } = true;
        public static bool EnableShadows { get; set; } = true;

        /// <summary>Lights past the two shadow lights still add light. Off shades only those two.</summary>
        public static bool EnableFillLights { get; set; } = true;
        /// <summary>
        /// Reflection misses sample the CubeMap sky cubemap (same as the skybox pass).
        /// Independent of <see cref="EnvIntensity"/> / PBR IBL. No-op under PBR sky.
        /// </summary>
        public static bool EnableSkyboxReflections { get; set; } = true;

        public static float RoughnessScale { get; set; } = 1f;
        public static float RoughnessBias { get; set; } = 0f;
        public static float MetallicScale { get; set; } = 1f;
        public static float MetallicBias { get; set; } = 0f;

        /// <summary>Multiplies material roughness when spreading reflection rays (0 = mirror).</summary>
        public static float ReflectionSoftness { get; set; } = 0f;
        /// <summary>Only fire a reflection bounce when metallic is at least this (matches previous 0.01 cutoff).</summary>
        public static float ReflectionMetallicMin { get; set; } = 0f;
        /// <summary>Also reflect glossy dielectrics (wet floors, varnish) using Fresnel, not just metals.</summary>
        public static bool EnableDielectricReflections { get; set; } = true;
        /// <summary>Scales energy carried into the next bounce.</summary>
        public static float IndirectScale { get; set; } = 1f;

        /// <summary>IBL / environment map contribution on ray-traced surfaces. 0 = none (misses stay black).</summary>
        public static float EnvIntensity { get; set; } = 0.4f;

        /// <summary>Master switch. Off = raw ray image, no temporal and no spatial filter.</summary>
        public static bool EnableDenoise { get; set; } = true;
        public static int DenoisePasses { get; set; } = 4;
        public static bool EnableFireflyClamp { get; set; } = true;
        public static float FireflyThreshold { get; set; } = 1.5f;
        public static float FireflyMix { get; set; } = 0.9f;
        public static float SpatialStrength { get; set; } = 1f;
        public static float DepthSensitivity { get; set; } = 1f;
        public static float NormalSensitivity { get; set; } = 1f;
        public static float LumaSensitivity { get; set; } = 1f;
        public static bool EnableTemporal { get; set; } = true;
        public static float TemporalHistory { get; set; } = 0.92f;

        /// <summary>
        /// Halton primary-ray subpixel jitter (with temporal) and soft hybrid silhouette blend.
        /// </summary>
        public static bool EnableRtAntiAliasing { get; set; } = true;
        /// <summary>
        /// Extra primary rays at distance (2–4 spp) plus far temporal/denoise widening.
        /// </summary>
        public static bool EnableDistanceRtAa { get; set; } = true;
        /// <summary>
        /// Water plane uses RT for reflection/refraction (hits Raytraced|RasterizerRT).
        /// Normal-map ripples stay in the water shader; planar raster frames are skipped.
        /// </summary>
        public static bool EnableRtWater { get; set; } = true;

        /// <summary>
        /// RT water: screen-space reflect march first (linear depth + scene HDR), TraceRay
        /// only on low-confidence / off-screen misses (Far Cry 6 / AMD hybrid style).
        /// </summary>
        public static bool EnableRtWaterHybridSsr { get; set; } = true;

        /// <summary>
        /// TraceRays / RT-water map resolution as a fraction of the rasterizer render size
        /// (<see cref="VulkanRTManager.RenderWidth"/> — already FSR internal res when FSR is on).
        /// 1.0 = match raster/FSR native; 0.5 = half; clamp 0.25–1.0.
        /// </summary>
        public static float TraceResolutionScale { get; set; } = 1f;

        public const float MinTraceResolutionScale = 0.25f;
        public const float MaxTraceResolutionScale = 1f;

        /// <summary>
        /// Drop TLAS instances whose world AABB is farther than this (meters) from the camera.
        /// 0 = off. Spatial BLAS chunks make this effective for merged city meshes.
        /// </summary>
        public static float TlasCullDistance { get; set; } = 0f;

        /// <summary>
        /// Drop TLAS instances whose world AABB is outside the camera frustum.
        /// Uses per-chunk AABBs so looking away from part of a merged city culls those blocks.
        /// </summary>
        public static bool EnableTlasFrustumCull { get; set; } = true;

        /// <summary>
        /// Shader Execution Reordering in rt_gen (hitObject + reorderThread). Requires
        /// VK_EXT_ray_tracing_invocation_reorder. Improves coherent closest-hit execution
        /// on divergent city materials.
        /// </summary>
        public static bool EnableSer { get; set; } = true;

        /// <summary>
        /// Legacy editor-nav cut (WASD/pan used to drop RT reflections/water). Kept false;
        /// <see cref="UseReflections"/> and other <c>Use*</c> accessors ignore it.
        /// </summary>
        public static bool NavigationQualityCut { get; set; }

        public static bool UseReflections => EnableReflections;
        public static bool UseTemporal => EnableTemporal;
        public static bool UseDistanceRtAa => EnableDistanceRtAa;
        public static bool UseRtAntiAliasing => EnableRtAntiAliasing;
        public static bool UseRtWater => EnableRtWater;
        public static bool UseRtWaterHybridSsr => EnableRtWaterHybridSsr;
        /// <summary>True when TraceRays / RT water should run below full render resolution.</summary>
        public static bool UseScaledTracing => TraceResolutionScale < 0.999f;
        public static bool UseSer => EnableSer;

        /// <summary>Pixel extent for TraceRays / RT-water maps from the current raster render size.</summary>
        public static void GetTraceExtent(int renderWidth, int renderHeight, out int traceW, out int traceH)
        {
            float s = Math.Clamp(TraceResolutionScale, MinTraceResolutionScale, MaxTraceResolutionScale);
            traceW = Math.Max(1, (int)MathF.Round(renderWidth * s));
            traceH = Math.Max(1, (int)MathF.Round(renderHeight * s));
        }

        public static void NotifyManualEdit()
        {
            Setup = RaytracingSetup.Custom;
        }

        public static void NotifyReflectionEdit()
        {
            ReflectionQuality = RtReflectionQuality.Custom;
        }

        public static void Reset()
        {
            ApplyPipelineDefaults();
            Setup = RaytracingSetup.Custom;
            ReflectionQuality = RtReflectionQuality.Custom;
            EnableReflections = true;
            EnableBillboardReflections = true;
            EnableShadows = true;
            EnableFillLights = true;
            EnableDielectricReflections = true;
            EnableSkyboxReflections = true;
            EnableRtAntiAliasing = true;
            EnableDistanceRtAa = true;
            EnableRtWater = true;
            EnableRtWaterHybridSsr = true;
            TraceResolutionScale = 1f;
            TlasCullDistance = 0f;
            EnableTlasFrustumCull = true;
            EnableSer = true;
            ReflectionMetallicMin = 0f;
            Clamp();
        }

        public static void ApplyReflectionQuality(RtReflectionQuality quality)
        {
            switch (quality)
            {
                case RtReflectionQuality.Custom:
                    ReflectionQuality = RtReflectionQuality.Custom;
                    Clamp();
                    return;
                case RtReflectionQuality.LookingGlass:
                    ReflectionSoftness = 0f;
                    EnableDielectricReflections = false;
                    ReflectionMetallicMin = 0.01f;
                    break;
                case RtReflectionQuality.Polished:
                    ReflectionSoftness = 0.18f;
                    EnableDielectricReflections = false;
                    ReflectionMetallicMin = 0.01f;
                    break;
                case RtReflectionQuality.ClearCoat:
                    ReflectionSoftness = 0.45f;
                    EnableDielectricReflections = true;
                    ReflectionMetallicMin = 0f;
                    break;
                case RtReflectionQuality.Satin:
                    ReflectionSoftness = 0.9f;
                    EnableDielectricReflections = true;
                    ReflectionMetallicMin = 0f;
                    break;
                case RtReflectionQuality.Brushed:
                    ReflectionSoftness = 1.65f;
                    EnableDielectricReflections = false;
                    ReflectionMetallicMin = 0.01f;
                    break;
                case RtReflectionQuality.Frosted:
                    ReflectionSoftness = 3.0f;
                    EnableDielectricReflections = true;
                    ReflectionMetallicMin = 0f;
                    break;
            }

            ReflectionQuality = quality;
            Clamp();
        }

        public static void ApplySetup(RaytracingSetup setup)
        {
            ApplyPipelineDefaults();
            switch (setup)
            {
                case RaytracingSetup.Custom:
                    Setup = RaytracingSetup.Custom;
                    Clamp();
                    return;
                case RaytracingSetup.Default:
                    break;
                case RaytracingSetup.SharpMirrors:
                    RoughnessBias = 0f;
                    TemporalHistory = 0.94f;
                    LumaSensitivity = 1.35f;
                    DepthSensitivity = 1.25f;
                    NormalSensitivity = 1.2f;
                    SpatialStrength = 0.85f;
                    break;
                case RaytracingSetup.InteriorArchviz:
                    BounceCount = 3;
                    EnvIntensity = 0.25f;
                    IndirectScale = 1.05f;
                    TemporalHistory = 0.9f;
                    SpatialStrength = 1.1f;
                    FireflyThreshold = 1.4f;
                    break;
                case RaytracingSetup.ExteriorArchviz:
                    BounceCount = 2;
                    MaxRayDistance = 50000f;
                    EnvIntensity = 0.75f;
                    TemporalHistory = 0.88f;
                    SpatialStrength = 1.05f;
                    break;
                case RaytracingSetup.GlossyMetals:
                    BounceCount = 3;
                    TemporalHistory = 0.82f;
                    SpatialStrength = 1.35f;
                    LumaSensitivity = 0.55f;
                    FireflyMix = 0.7f;
                    FireflyThreshold = 1.8f;
                    DenoisePasses = 4;
                    break;
                case RaytracingSetup.BrushedMetal:
                    BounceCount = 3;
                    RoughnessBias = 0.04f;
                    TemporalHistory = 0.78f;
                    SpatialStrength = 1.55f;
                    LumaSensitivity = 0.45f;
                    FireflyMix = 0.65f;
                    FireflyThreshold = 2.0f;
                    break;
                case RaytracingSetup.WetSurfaces:
                    BounceCount = 3;
                    RoughnessScale = 0.7f;
                    RoughnessBias = -0.12f;
                    EnvIntensity = 0.4f;
                    TemporalHistory = 0.86f;
                    SpatialStrength = 1.2f;
                    LumaSensitivity = 0.7f;
                    break;
                case RaytracingSetup.ProductStudio:
                    BounceCount = 3;
                    EnvIntensity = 1.15f;
                    TemporalHistory = 0.93f;
                    SpatialStrength = 1.15f;
                    FireflyThreshold = 1.35f;
                    break;
                case RaytracingSetup.Cinematic:
                    BounceCount = 4;
                    EnvIntensity = 0.5f;
                    IndirectScale = 1.12f;
                    TemporalHistory = 0.9f;
                    SpatialStrength = 1.25f;
                    FireflyThreshold = 1.25f;
                    LumaSensitivity = 0.75f;
                    break;
                case RaytracingSetup.SoftIndirect:
                    BounceCount = 5;
                    IndirectScale = 1.3f;
                    EnvIntensity = 0.55f;
                    TemporalHistory = 0.86f;
                    SpatialStrength = 1.45f;
                    LumaSensitivity = 0.55f;
                    DenoisePasses = 4;
                    break;
                case RaytracingSetup.NightMood:
                    BounceCount = 3;
                    EnvIntensity = 0.12f;
                    IndirectScale = 0.85f;
                    FireflyThreshold = 1.2f;
                    FireflyMix = 0.8f;
                    TemporalHistory = 0.9f;
                    SpatialStrength = 1.05f;
                    break;
                case RaytracingSetup.StylizedClean:
                    RoughnessScale = 0.8f;
                    RoughnessBias = 0.14f;
                    EnableDenoise = true;
                    DenoisePasses = 4;
                    TemporalHistory = 0.96f;
                    SpatialStrength = 1.75f;
                    LumaSensitivity = 0.4f;
                    FireflyMix = 1f;
                    FireflyThreshold = 1.3f;
                    break;
                case RaytracingSetup.Performance:
                    BounceCount = 1;
                    MaxRayDistance = 5000f;
                    EnvIntensity = 0f;
                    DenoisePasses = 2;
                    TemporalHistory = 0.8f;
                    SpatialStrength = 0.85f;
                    EnableFireflyClamp = true;
                    TraceResolutionScale = 0.5f;
                    // Far enough for bridge→city (~2km); chunk AABBs still drop distant blocks up close.
                    TlasCullDistance = 4500f;
                    EnableTlasFrustumCull = true;
                    EnableSer = true;
                    break;
                case RaytracingSetup.HighQuality:
                    BounceCount = 6;
                    EnvIntensity = 0.4f;
                    IndirectScale = 1.1f;
                    DenoisePasses = 4;
                    TemporalHistory = 0.95f;
                    SpatialStrength = 1.2f;
                    FireflyThreshold = 1.35f;
                    DepthSensitivity = 1.15f;
                    NormalSensitivity = 1.15f;
                    break;
                case RaytracingSetup.RawNoisy:
                    EnableDenoise = false;
                    EnableTemporal = false;
                    BounceCount = 2;
                    break;
            }

            Setup = setup;
            Clamp();
        }

        public static void Clamp()
        {
            BounceCount = Math.Clamp(BounceCount, MinBounces, MaxBounces);
            MaxRayDistance = Math.Clamp(MaxRayDistance, 1f, 1_000_000f);
            ShadowRayBias = Math.Clamp(ShadowRayBias, 0.0001f, 0.25f);
            RoughnessScale = Math.Clamp(RoughnessScale, 0f, 4f);
            RoughnessBias = Math.Clamp(RoughnessBias, -1f, 1f);
            MetallicScale = Math.Clamp(MetallicScale, 0f, 4f);
            MetallicBias = Math.Clamp(MetallicBias, -1f, 1f);
            ReflectionSoftness = Math.Clamp(ReflectionSoftness, 0f, 4f);
            ReflectionMetallicMin = Math.Clamp(ReflectionMetallicMin, 0f, 1f);
            IndirectScale = Math.Clamp(IndirectScale, 0f, 4f);
            EnvIntensity = Math.Clamp(EnvIntensity, 0f, 8f);
            DenoisePasses = Math.Clamp(DenoisePasses, MinDenoisePasses, MaxDenoisePasses);
            FireflyThreshold = Math.Clamp(FireflyThreshold, 0.5f, 8f);
            FireflyMix = Math.Clamp(FireflyMix, 0f, 1f);
            SpatialStrength = Math.Clamp(SpatialStrength, 0.1f, 4f);
            DepthSensitivity = Math.Clamp(DepthSensitivity, 0.1f, 4f);
            NormalSensitivity = Math.Clamp(NormalSensitivity, 0.1f, 4f);
            LumaSensitivity = Math.Clamp(LumaSensitivity, 0.1f, 4f);
            TemporalHistory = Math.Clamp(TemporalHistory, 0f, 0.99f);
            TlasCullDistance = Math.Clamp(TlasCullDistance, 0f, 1_000_000f);
            TraceResolutionScale = Math.Clamp(TraceResolutionScale, MinTraceResolutionScale, MaxTraceResolutionScale);
        }

        private static void ApplyPipelineDefaults()
        {
            BounceCount = 2;
            MaxRayDistance = 10000f;
            ShadowRayBias = 0.01f;
            EnableShadows = true;
            RoughnessScale = 1f;
            RoughnessBias = 0f;
            MetallicScale = 1f;
            MetallicBias = 0f;
            IndirectScale = 1f;
            EnvIntensity = 0.4f;
            EnableReflections = true;
            EnableBillboardReflections = true;
            EnableShadows = true;
            EnableFillLights = true;
            EnableDielectricReflections = true;
            EnableSkyboxReflections = true;
            ReflectionMetallicMin = 0f;
            EnableDenoise = true;
            DenoisePasses = 4;
            EnableFireflyClamp = true;
            FireflyThreshold = 1.5f;
            FireflyMix = 0.9f;
            SpatialStrength = 1f;
            DepthSensitivity = 1f;
            NormalSensitivity = 1f;
            LumaSensitivity = 1f;
            EnableTemporal = true;
            TemporalHistory = 0.92f;
            EnableRtAntiAliasing = true;
            EnableDistanceRtAa = true;
            EnableRtWater = true;
            EnableRtWaterHybridSsr = true;
            TraceResolutionScale = 1f;
            TlasCullDistance = 0f;
            EnableTlasFrustumCull = true;
            EnableSer = true;
        }
    }
}
