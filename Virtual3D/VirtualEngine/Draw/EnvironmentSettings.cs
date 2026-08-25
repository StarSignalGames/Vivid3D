using System;
using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    /// <summary>How the scene background / sky is produced.</summary>
    public enum EnvironmentType
    {
        /// <summary>HDR / cubemap skybox (current default).</summary>
        CubeMap = 0,
        /// <summary>Solid background color.</summary>
        Color = 1,
        /// <summary>Physically based atmosphere sky (Bruneton / Hillaire LUTs).</summary>
        PbrSky = 2
    }

    /// <summary>Quick time-of-day look for PBR sky (maps to <see cref="PbrSkySettings.TimeOfDayHours"/>).</summary>
    public enum PbrSkyTimePreset
    {
        Dawn = 0,
        Morning = 1,
        Noon = 2,
        Afternoon = 3,
        Dusk = 4,
        Night = 5,
        Custom = 6
    }

    /// <summary>Cloud amount / density look (Light → Heavy).</summary>
    public enum CloudAmountPreset
    {
        Light = 0,
        Medium = 1,
        Heavy = 2,
        Custom = 3
    }

    /// <summary>Cloud march quality (step count / empty-space aggressiveness).</summary>
    public enum CloudQualityPreset
    {
        Low = 0,
        Medium = 1,
        High = 2
    }

    /// <summary>Cloud wind drift speed.</summary>
    public enum CloudWindPreset
    {
        Calm = 0,
        Moderate = 1,
        Strong = 2,
        Custom = 3
    }

    /// <summary>Volumetric light-shaft strength through cloud gaps.</summary>
    public enum CloudShaftStrengthPreset
    {
        Soft = 0,
        Medium = 1,
        Strong = 2,
        Custom = 3
    }

    /// <summary>Authorable PBR sky / day-night parameters (shared; Vulkan consumes first).</summary>
    public static class PbrSkySettings
    {
        /// <summary>Local civil time in hours [0, 24) at LongitudeDeg.</summary>
        public static float TimeOfDayHours { get; set; } = 14f;

        /// <summary>Day of year 1..366 (default ≈ full moon on 2024-06-22 so moon rises near sunset).</summary>
        public static int DayOfYear { get; set; } = 174;

        /// <summary>Observer latitude in degrees.</summary>
        public static float LatitudeDeg { get; set; } = 51.5f;

        /// <summary>Observer longitude in degrees (east positive). Used with TimeOfDay as local civil time.</summary>
        public static float LongitudeDeg { get; set; } = 0f;

        /// <summary>Hours of simulated time advanced per real second (0 = paused).</summary>
        public static float PlayRate { get; set; } = 0f;

        /// <summary>Stable seed for procedural stars.</summary>
        public static float StarSeed { get; set; } = 42.17f;

        /// <summary>Force an IBL cubemap rebake on next frame.</summary>
        public static bool ForceIblRebake { get; set; }

        public static PbrSkyAstronomy.CelestialState Current { get; private set; }

        /// <summary>Last hours value used for IBL bake gating.</summary>
        public static float LastIblBakeHours { get; set; } = float.NaN;

        public static void Tick(float deltaSeconds)
        {
            if (PlayRate != 0f && deltaSeconds > 0f)
            {
                TimeOfDayHours += PlayRate * deltaSeconds;
                while (TimeOfDayHours >= 24f) { TimeOfDayHours -= 24f; DayOfYear++; }
                while (TimeOfDayHours < 0f) { TimeOfDayHours += 24f; DayOfYear--; }
                if (DayOfYear > 366) DayOfYear = 1;
                if (DayOfYear < 1) DayOfYear = 366;
            }

            Current = PbrSkyAstronomy.Evaluate(TimeOfDayHours, DayOfYear, LatitudeDeg);
        }

        public static bool ShouldRebakeIbl(float hoursDeltaThreshold = 0.25f)
        {
            if (ForceIblRebake)
                return true;
            if (float.IsNaN(LastIblBakeHours))
                return true;
            float d = MathF.Abs(TimeOfDayHours - LastIblBakeHours);
            if (d > 12f) d = 24f - d;
            return d >= hoursDeltaThreshold;
        }

        public static void MarkIblBaked()
        {
            LastIblBakeHours = TimeOfDayHours;
            ForceIblRebake = false;
        }

        public static float HoursForPreset(PbrSkyTimePreset preset) => preset switch
        {
            PbrSkyTimePreset.Dawn => 5.5f,
            PbrSkyTimePreset.Morning => 9f,
            PbrSkyTimePreset.Noon => 12f,
            PbrSkyTimePreset.Afternoon => 15f,
            PbrSkyTimePreset.Dusk => 19.5f,
            PbrSkyTimePreset.Night => 22f,
            _ => TimeOfDayHours
        };

        public static void ApplyTimePreset(PbrSkyTimePreset preset)
        {
            if (preset == PbrSkyTimePreset.Custom)
                return;
            TimeOfDayHours = HoursForPreset(preset);
            ForceIblRebake = true;
            Tick(0f);
        }

        public static PbrSkyTimePreset DetectTimePreset()
        {
            float h = TimeOfDayHours;
            foreach (PbrSkyTimePreset p in new[]
                     {
                         PbrSkyTimePreset.Dawn, PbrSkyTimePreset.Morning, PbrSkyTimePreset.Noon,
                         PbrSkyTimePreset.Afternoon, PbrSkyTimePreset.Dusk, PbrSkyTimePreset.Night
                     })
            {
                if (MathF.Abs(h - HoursForPreset(p)) < 0.05f)
                    return p;
            }
            return PbrSkyTimePreset.Custom;
        }

        /// <summary>Restore factory PBR sky parameters (File → New Scene / Reset Defaults).</summary>
        public static void ResetToDefaults()
        {
            DayOfYear = 174;
            LatitudeDeg = 51.5f;
            LongitudeDeg = 0f;
            PlayRate = 0f;
            StarSeed = 42.17f;
            LastIblBakeHours = float.NaN;
            ForceIblRebake = true;
            ApplyTimePreset(PbrSkyTimePreset.Afternoon);
        }
    }

    /// <summary>
    /// World-centered volumetric cloud parameters (Vulkan PBR sky only).
    /// Tweaking these must not force IBL rebakes — clouds sample atmosphere LUTs independently.
    /// </summary>
    public static class CloudSettings
    {
        public static bool Enabled { get; set; }

        /// <summary>World-space AABB center.</summary>
        public static Vector3 Center { get; set; } = new Vector3(0f, 850f, 0f);

        /// <summary>Half-size of the cloud AABB (world units). Y tall enough for 3D towers.</summary>
        public static Vector3 HalfExtents { get; set; } = new Vector3(2000f, 600f, 2000f);

        public static float Coverage { get; set; } = 0.58f;
        public static float DensityScale { get; set; } = 0.06f;
        public static float Absorption { get; set; } = 0.004f;
        public static float Scattering { get; set; } = 0.22f;
        public static float PhaseG { get; set; } = 0.55f;
        public static int Seed { get; set; } = 1337;
        /// <summary>World-meter scroll applied when sampling the density volume (wraps).</summary>
        public static Vector3 WindOffset { get; set; } = Vector3.Zero;
        /// <summary>Meters of wind travel per simulated hour (scaled by <see cref="PbrSkySettings.PlayRate"/>).</summary>
        public static float AnimSpeed { get; set; } = 400f;
        /// <summary>Wind direction (world). Default roughly west→east.</summary>
        public static Vector3 WindDirection { get; set; } = new Vector3(1f, 0f, 0.25f);
        public static int MaxSteps { get; set; } = 80;
        /// <summary>0=low, 1=medium, 2=high — scales step count / empty-space aggressiveness.</summary>
        public static int Quality { get; set; } = 1;
        /// <summary>Cloud→terrain shadow darkening strength (0–1).</summary>
        public static float ShadowStrength { get; set; } = 1.0f;

        /// <summary>
        /// Master switch for cloud shadow cookie (volumetric shafts + optional ground apply).
        /// </summary>
        public static bool EnableCloudShadows { get; set; } = true;

        /// <summary>
        /// Late HDR density darken on the ground. Off by default.
        /// </summary>
        public static bool EnableCloudShadowGroundApply { get; set; } = false;

        /// <summary>
        /// Deprecated: sun no longer injects into froxels (volumetric shafts replace that).
        /// Point/spot volumetrics are unchanged.
        /// </summary>
        public static bool EnableSunVolumetric { get; set; } = false;

        /// <summary>
        /// Master switch for volumetric light shafts through cloud gaps. Implemented as a
        /// per-pixel forward raymarch through open air (see VulkanCloudShafts) that samples
        /// the existing cloud shadow cookie — a real light-space transmittance map baked from
        /// the actual 3D cloud density volume — at each 3D sample point. Name kept for scene
        /// serialization compatibility; this is no longer the screen-space epipolar path.
        /// </summary>
        public static bool EnableEpipolarShafts { get; set; } = true;

        /// <summary>Overall shaft brightness multiplier (sun color × intensity in the march). Used when shafts enabled.</summary>
        public static float EpipolarShaftIntensity { get; set; } = 0.95f;

        /// <summary>
        /// Cookie contrast (≥1) passed straight through to SampleCloudShadowCookieShaft
        /// (pow(transmittance, contrast)). Higher = harder-edged beams through cloud gaps.
        /// Does not affect deferred/ground cookie sampling.
        /// </summary>
        public static float ShaftCookieContrast { get; set; } = 2.2f;

        /// <summary>
        /// Drives the Henyey-Greenstein forward-scattering anisotropy (g) used by the shaft
        /// raymarch: higher = tighter, brighter beams when looking toward the sun.
        /// </summary>
        public static float ShaftContrast { get; set; } = 2.0f;

        /// <summary>Legacy Mitchell god-ray intensity — unused (path removed).</summary>
        public static float GodRayIntensity { get; set; } = 0f;

        /// <summary>Bumped when density-bake inputs change (UI / serialize).</summary>
        public static int BakeRevision { get; private set; }

        /// <summary>Bumped when temporal history should reset (settings / camera cut).</summary>
        public static int TemporalRevision { get; private set; }

        public static void MarkBakeDirty()
        {
            BakeRevision++;
            TemporalRevision++;
        }

        public static void MarkTemporalDirty() => TemporalRevision++;

        /// <summary>Restore factory cloud / shaft parameters and force rebake (New Scene / Reset Defaults).</summary>
        public static void ResetToDefaults()
        {
            Enabled = false;
            EnableEpipolarShafts = true;
            EnableCloudShadows = true;
            EnableCloudShadowGroundApply = false;
            EnableSunVolumetric = false;
            Seed = 1337;
            Center = new Vector3(0f, 850f, 0f);
            HalfExtents = new Vector3(2000f, 600f, 2000f);
            WindOffset = Vector3.Zero;
            WindDirection = new Vector3(1f, 0f, 0.25f);
            GodRayIntensity = 0f;
            ApplyAmountPreset(CloudAmountPreset.Medium);
            ApplyQualityPreset(CloudQualityPreset.Medium);
            ApplyWindPreset(CloudWindPreset.Moderate);
            ApplyShaftStrengthPreset(CloudShaftStrengthPreset.Medium);
            MarkBakeDirty();
        }

        public static void ApplyAmountPreset(CloudAmountPreset preset)
        {
            switch (preset)
            {
                case CloudAmountPreset.Light:
                    Coverage = 0.34f;
                    DensityScale = 0.04f;
                    Absorption = 0.003f;
                    Scattering = 0.16f;
                    PhaseG = 0.50f;
                    ShadowStrength = 0.55f;
                    break;
                case CloudAmountPreset.Medium:
                    Coverage = 0.58f;
                    DensityScale = 0.06f;
                    Absorption = 0.004f;
                    Scattering = 0.22f;
                    PhaseG = 0.55f;
                    ShadowStrength = 1.0f;
                    break;
                case CloudAmountPreset.Heavy:
                    Coverage = 0.78f;
                    DensityScale = 0.095f;
                    Absorption = 0.007f;
                    Scattering = 0.30f;
                    PhaseG = 0.60f;
                    ShadowStrength = 1.0f;
                    break;
                default:
                    return;
            }
            MarkBakeDirty();
        }

        public static CloudAmountPreset DetectAmountPreset()
        {
            if (Near(Coverage, 0.34f) && Near(DensityScale, 0.04f)) return CloudAmountPreset.Light;
            if (Near(Coverage, 0.58f) && Near(DensityScale, 0.06f)) return CloudAmountPreset.Medium;
            if (Near(Coverage, 0.78f) && Near(DensityScale, 0.095f)) return CloudAmountPreset.Heavy;
            return CloudAmountPreset.Custom;
        }

        public static void ApplyQualityPreset(CloudQualityPreset preset)
        {
            Quality = (int)preset;
            MaxSteps = preset switch
            {
                CloudQualityPreset.Low => 48,
                CloudQualityPreset.High => 112,
                _ => 80
            };
            MarkTemporalDirty();
        }

        public static CloudQualityPreset DetectQualityPreset() =>
            (CloudQualityPreset)Math.Clamp(Quality, 0, 2);

        public static void ApplyWindPreset(CloudWindPreset preset)
        {
            AnimSpeed = preset switch
            {
                CloudWindPreset.Calm => 60f,
                CloudWindPreset.Strong => 1200f,
                CloudWindPreset.Moderate => 400f,
                _ => AnimSpeed
            };
        }

        public static CloudWindPreset DetectWindPreset()
        {
            if (Near(AnimSpeed, 60f, 5f)) return CloudWindPreset.Calm;
            if (Near(AnimSpeed, 400f, 20f)) return CloudWindPreset.Moderate;
            if (Near(AnimSpeed, 1200f, 40f)) return CloudWindPreset.Strong;
            return CloudWindPreset.Custom;
        }

        public static void ApplyShaftStrengthPreset(CloudShaftStrengthPreset preset)
        {
            switch (preset)
            {
                case CloudShaftStrengthPreset.Soft:
                    EpipolarShaftIntensity = 0.55f;
                    ShaftCookieContrast = 2.0f;
                    ShaftContrast = 1.4f;
                    break;
                case CloudShaftStrengthPreset.Medium:
                    EpipolarShaftIntensity = 0.95f;
                    ShaftCookieContrast = 2.2f;
                    ShaftContrast = 2.0f;
                    break;
                case CloudShaftStrengthPreset.Strong:
                    EpipolarShaftIntensity = 1.35f;
                    ShaftCookieContrast = 2.5f;
                    ShaftContrast = 2.6f;
                    break;
                default:
                    return;
            }
            MarkTemporalDirty();
        }

        public static CloudShaftStrengthPreset DetectShaftStrengthPreset()
        {
            if (Near(EpipolarShaftIntensity, 0.55f, 0.05f) && Near(ShaftContrast, 1.4f, 0.08f))
                return CloudShaftStrengthPreset.Soft;
            if (Near(EpipolarShaftIntensity, 0.95f, 0.05f) && Near(ShaftContrast, 2.0f, 0.08f))
                return CloudShaftStrengthPreset.Medium;
            if (Near(EpipolarShaftIntensity, 1.35f, 0.05f) && Near(ShaftContrast, 2.6f, 0.08f))
                return CloudShaftStrengthPreset.Strong;
            return CloudShaftStrengthPreset.Custom;
        }

        private static bool Near(float a, float b, float eps = 0.012f) => MathF.Abs(a - b) <= eps;

        /// <summary>
        /// Advance wind scroll when PBR sky time is playing.
        /// PlayRate is simulated hours per real second — clouds drift at AnimSpeed m/hour.
        /// </summary>
        public static void TickWind(float deltaSeconds)
        {
            if (deltaSeconds <= 0f) return;
            float play = PbrSkySettings.PlayRate;
            if (MathF.Abs(play) < 1e-6f) return;

            Vector3 dir = WindDirection;
            float lenSq = dir.LengthSquared;
            if (lenSq < 1e-8f)
                dir = new Vector3(1f, 0f, 0f);
            else
                dir = Vector3.Normalize(dir);

            float speed = AnimSpeed > 1e-3f ? AnimSpeed : 400f;
            // meters = (m / sim-hour) * (sim-hours / real-sec) * real-sec
            WindOffset += dir * (speed * play * deltaSeconds);

            // Keep offsets bounded to avoid huge floats; wrapping is in the shader.
            float wrapX = Math.Max(HalfExtents.X * 2f, 1f);
            float wrapY = Math.Max(HalfExtents.Y * 2f, 1f);
            float wrapZ = Math.Max(HalfExtents.Z * 2f, 1f);
            WindOffset = new Vector3(
                WindOffset.X - wrapX * MathF.Floor(WindOffset.X / wrapX),
                WindOffset.Y - wrapY * MathF.Floor(WindOffset.Y / wrapY),
                WindOffset.Z - wrapZ * MathF.Floor(WindOffset.Z / wrapZ));
        }

        public static int EffectiveMaxSteps()
        {
            int q = Math.Clamp(Quality, 0, 2);
            float scale = q switch { 0 => 0.65f, 2 => 1.25f, _ => 1f };
            return Math.Clamp((int)(MaxSteps * scale), 24, 128);
        }
    }

    public static class EnvironmentColorUtil
    {
        /// <summary>
        /// Map a display-referred picker RGB into scene-linear HDR so that after the
        /// engine tonemap (Narkowicz ACES + gamma 2.2) the on-screen color matches the swatch.
        /// Without this, saturated reds shift toward orange under ACES.
        /// </summary>
        public static Vector3 ToHdrForTonemap(Vector3 displayRgb)
        {
            float r = InverseTonemapChannel(Math.Clamp(displayRgb.X, 0f, 1f));
            float g = InverseTonemapChannel(Math.Clamp(displayRgb.Y, 0f, 1f));
            float b = InverseTonemapChannel(Math.Clamp(displayRgb.Z, 0f, 1f));
            return new Vector3(r, g, b);
        }

        private static float InverseTonemapChannel(float display)
        {
            float y = MathF.Pow(display, 2.2f);
            return InverseAcesFilm(y);
        }

        private static float InverseAcesFilm(float y)
        {
            y = Math.Clamp(y, 0f, 0.99f);
            if (y <= 1e-6f)
                return 0f;

            float lo = 0f, hi = 64f;
            for (int i = 0; i < 28; i++)
            {
                float mid = 0.5f * (lo + hi);
                if (AcesFilm(mid) < y) lo = mid;
                else hi = mid;
            }
            return 0.5f * (lo + hi);
        }

        private static float AcesFilm(float x)
        {
            const float a = 2.51f, b = 0.03f, c = 2.43f, d = 0.59f, e = 0.14f;
            return Math.Clamp((x * (a * x + b)) / (x * (c * x + d) + e), 0f, 1f);
        }
    }
}
