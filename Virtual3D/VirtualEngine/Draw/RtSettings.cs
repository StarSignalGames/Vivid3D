using System;

namespace Virtual3D.Draw
{
    /// <summary>Named packs of <see cref="RtSettings"/> for the Render Settings dropdown.</summary>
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

    /// <summary>
    /// Scene-tunable Vulkan ray-tracing look. Pushed into <see cref="RTConstants"/> each frame.
    /// </summary>
    public static class RtSettings
    {
        public const int MinBounces = 1;
        public const int MaxBounces = 8;
        public const int MinDenoisePasses = 1;
        public const int MaxDenoisePasses = 4;

        public static RaytracingSetup Setup { get; set; } = RaytracingSetup.Default;

        public static int BounceCount { get; set; } = 2;
        public static float MaxRayDistance { get; set; } = 10000f;
        public static float ShadowRayBias { get; set; } = 0.01f;
        public static bool EnableReflections { get; set; } = true;
        public static bool EnableShadows { get; set; } = true;

        public static float RoughnessScale { get; set; } = 1f;
        public static float RoughnessBias { get; set; } = 0f;
        public static float MetallicScale { get; set; } = 1f;
        public static float MetallicBias { get; set; } = 0f;

        /// <summary>Multiplies material roughness when spreading reflection rays (0 = mirror, matching previous sharp RT reflections).</summary>
        public static float ReflectionSoftness { get; set; } = 0f;
        /// <summary>Only fire a reflection bounce when metallic is at least this (matches previous 0.01 cutoff).</summary>
        public static float ReflectionMetallicMin { get; set; } = 0.01f;
        /// <summary>Also reflect glossy dielectrics (wet floors, varnish) using Fresnel, not just metals.</summary>
        public static bool EnableDielectricReflections { get; set; } = false;
        /// <summary>Scales energy carried into the next bounce.</summary>
        public static float IndirectScale { get; set; } = 1f;

        /// <summary>IBL / environment map contribution on ray-traced surfaces. 0 matches the previous hardcoded ambient (none).</summary>
        public static float EnvIntensity { get; set; } = 0f;

        /// <summary>Master switch. Off = raw ray image, no temporal and no spatial filter.</summary>
        public static bool EnableDenoise { get; set; } = true;
        public static int DenoisePasses { get; set; } = 4;
        public static bool EnableFireflyClamp { get; set; } = true;
        /// <summary>Luma ratio above the 3×3 median that counts as a firefly (shader default 1.5).</summary>
        public static float FireflyThreshold { get; set; } = 1.5f;
        /// <summary>How hard fireflies snap toward the median (shader default 0.9).</summary>
        public static float FireflyMix { get; set; } = 0.9f;
        /// <summary>Scales à-trous blur radius. 1 = previous default.</summary>
        public static float SpatialStrength { get; set; } = 1f;
        /// <summary>Scales depth-edge weights. Higher = less bleed across silhouettes.</summary>
        public static float DepthSensitivity { get; set; } = 1f;
        /// <summary>Scales normal-edge weights. Higher = less blur across creases.</summary>
        public static float NormalSensitivity { get; set; } = 1f;
        /// <summary>Scales luma-edge weights. Higher = less blur across lighting edges.</summary>
        public static float LumaSensitivity { get; set; } = 1f;
        public static bool EnableTemporal { get; set; } = true;
        /// <summary>History mix for temporal accumulate (0 = current frame only, ~0.92 = previous default).</summary>
        public static float TemporalHistory { get; set; } = 0.92f;

        public static void NotifyManualEdit()
        {
            Setup = RaytracingSetup.Custom;
        }

        public static void Reset()
        {
            ApplySetup(RaytracingSetup.Default);
        }

        public static void ApplySetup(RaytracingSetup setup)
        {
            ApplyBaseDefaults();
            switch (setup)
            {
                case RaytracingSetup.Custom:
                    Setup = RaytracingSetup.Custom;
                    Clamp();
                    return;
                case RaytracingSetup.Default:
                    break;
                case RaytracingSetup.SharpMirrors:
                    ReflectionSoftness = 0f;
                    EnableDielectricReflections = false;
                    ReflectionMetallicMin = 0.01f;
                    RoughnessBias = 0f;
                    TemporalHistory = 0.94f;
                    LumaSensitivity = 1.35f;
                    DepthSensitivity = 1.25f;
                    NormalSensitivity = 1.2f;
                    SpatialStrength = 0.85f;
                    break;
                case RaytracingSetup.InteriorArchviz:
                    BounceCount = 3;
                    ReflectionSoftness = 0.12f;
                    EnableDielectricReflections = true;
                    EnvIntensity = 0.25f;
                    IndirectScale = 1.05f;
                    TemporalHistory = 0.9f;
                    SpatialStrength = 1.1f;
                    FireflyThreshold = 1.4f;
                    break;
                case RaytracingSetup.ExteriorArchviz:
                    BounceCount = 2;
                    MaxRayDistance = 50000f;
                    ReflectionSoftness = 0f;
                    EnvIntensity = 0.75f;
                    EnableDielectricReflections = false;
                    TemporalHistory = 0.88f;
                    SpatialStrength = 1.05f;
                    break;
                case RaytracingSetup.GlossyMetals:
                    BounceCount = 3;
                    ReflectionSoftness = 0.85f;
                    EnableDielectricReflections = false;
                    TemporalHistory = 0.82f;
                    SpatialStrength = 1.35f;
                    LumaSensitivity = 0.55f;
                    FireflyMix = 0.7f;
                    FireflyThreshold = 1.8f;
                    DenoisePasses = 4;
                    break;
                case RaytracingSetup.BrushedMetal:
                    BounceCount = 3;
                    ReflectionSoftness = 1.6f;
                    RoughnessBias = 0.04f;
                    TemporalHistory = 0.78f;
                    SpatialStrength = 1.55f;
                    LumaSensitivity = 0.45f;
                    FireflyMix = 0.65f;
                    FireflyThreshold = 2.0f;
                    break;
                case RaytracingSetup.WetSurfaces:
                    BounceCount = 3;
                    EnableDielectricReflections = true;
                    ReflectionMetallicMin = 0f;
                    RoughnessScale = 0.7f;
                    RoughnessBias = -0.12f;
                    ReflectionSoftness = 0.35f;
                    EnvIntensity = 0.4f;
                    TemporalHistory = 0.86f;
                    SpatialStrength = 1.2f;
                    LumaSensitivity = 0.7f;
                    break;
                case RaytracingSetup.ProductStudio:
                    BounceCount = 3;
                    EnvIntensity = 1.15f;
                    ReflectionSoftness = 0.22f;
                    EnableDielectricReflections = true;
                    ReflectionMetallicMin = 0f;
                    TemporalHistory = 0.93f;
                    SpatialStrength = 1.15f;
                    FireflyThreshold = 1.35f;
                    break;
                case RaytracingSetup.Cinematic:
                    BounceCount = 4;
                    EnableDielectricReflections = true;
                    EnvIntensity = 0.5f;
                    ReflectionSoftness = 0.4f;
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
                    ReflectionSoftness = 0.5f;
                    EnableDielectricReflections = true;
                    TemporalHistory = 0.86f;
                    SpatialStrength = 1.45f;
                    LumaSensitivity = 0.55f;
                    DenoisePasses = 4;
                    break;
                case RaytracingSetup.NightMood:
                    BounceCount = 3;
                    EnvIntensity = 0.12f;
                    IndirectScale = 0.85f;
                    ReflectionSoftness = 0.1f;
                    FireflyThreshold = 1.2f;
                    FireflyMix = 0.8f;
                    TemporalHistory = 0.9f;
                    SpatialStrength = 1.05f;
                    break;
                case RaytracingSetup.StylizedClean:
                    RoughnessScale = 0.8f;
                    RoughnessBias = 0.14f;
                    ReflectionSoftness = 0f;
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
                    ReflectionSoftness = 0f;
                    EnableDielectricReflections = false;
                    EnvIntensity = 0f;
                    DenoisePasses = 2;
                    TemporalHistory = 0.8f;
                    SpatialStrength = 0.85f;
                    EnableFireflyClamp = true;
                    break;
                case RaytracingSetup.HighQuality:
                    BounceCount = 6;
                    EnableDielectricReflections = true;
                    EnvIntensity = 0.4f;
                    ReflectionSoftness = 0.2f;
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
                    ReflectionSoftness = 0f;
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
        }

        private static void ApplyBaseDefaults()
        {
            BounceCount = 2;
            MaxRayDistance = 10000f;
            ShadowRayBias = 0.01f;
            EnableReflections = true;
            EnableShadows = true;
            RoughnessScale = 1f;
            RoughnessBias = 0f;
            MetallicScale = 1f;
            MetallicBias = 0f;
            ReflectionSoftness = 0f;
            ReflectionMetallicMin = 0.01f;
            EnableDielectricReflections = false;
            IndirectScale = 1f;
            EnvIntensity = 0f;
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
        }
    }
}
