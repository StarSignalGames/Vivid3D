using System;
using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    /// <summary>Full-system rain look presets (streaks, puddles, haze, flecks, wind).</summary>
    public enum RainWeatherPreset
    {
        Off = 0,
        Drizzle = 1,
        LightRain = 2,
        SteadyRain = 3,
        HeavyRain = 4,
        Downpour = 5,
        Thunderstorm = 6,
        Custom = 7
    }

    /// <summary>
    /// Scene-level rain / weather driver. Intensity drives GPU rain, splashes,
    /// auto puddles around the active camera, and optional lens flecks.
    /// </summary>
    public static class RainWeatherSettings
    {
        public const int HeightMapResolution = 1024;
        public const int WaveMapResolution = 1024;
        /// <summary>Wet film is smoother than roof silhouettes — half of height res is enough.</summary>
        public const int WetMapResolution = 512;
        /// <summary>World meters the puddle-wetness map covers. Stable across cinematic camera cuts.</summary>
        public const float WetMapWorldSize = 768f;

        /// <summary>Linear seconds to dry under a roof, and to re-wet after it leaves.</summary>
        public static float PuddleFadeSeconds { get; set; } = 0.8f;

        public static bool Enabled
        {
            get => _enabled;
            set
            {
                if (_enabled == value)
                    return;
                _enabled = value;
                if (!_enabled)
                {
                    // Disable must clear wet film / puddles immediately — Wetness otherwise
                    // lags for seconds and keeps RainPuddlePostProcess alive after rain stops.
                    Wetness = 0f;
                    Virtual3D.Audio.RainWeatherAudio.Stop();
                }
                RainWeatherSystem.InvalidatePostProcessOrder();
            }
        }
        private static bool _enabled;

        /// <summary>0 = dry, 1 = storm.</summary>
        public static float Intensity { get; set; } = 0.55f;

        /// <summary>Horizontal wind in meters/second (world XZ). Y ignored for wind; fall speed is separate.</summary>
        public static Vector3 Wind { get; set; } = new Vector3(1.8f, 0f, 0.4f);

        /// <summary>Lagging wetness 0–1. Ramps toward intensity while raining.</summary>
        public static float Wetness { get; private set; }

        /// <summary>How strongly auto basins fill with water (0–1).</summary>
        public static float PuddleAmount { get; set; } = 0.85f;

        /// <summary>Meters around the active camera that receive puddles / rain volume.</summary>
        public static float PuddleRadius { get; set; } = 176f;

        /// <summary>Kill rain and skip puddles under roofs (top-down height map).</summary>
        public static bool IndoorOcclusion { get; set; } = true;

        public static bool Splashes { get; set; } = true;

        /// <summary>MGS2-style refractive flecks on the lens.</summary>
        public static bool LensFlecks { get; set; } = true;

        /// <summary>Distance rain haze / volume post-process.</summary>
        public static bool VolumeHaze { get; set; } = true;

        /// <summary>Scales haze optical depth (0–2).</summary>
        public static float VolumeStrength { get; set; } = 1f;

        /// <summary>Scales screen fleck strength when lens flecks are on (0–2).</summary>
        public static float LensStrength { get; set; } = 1f;

        /// <summary>Half-height of the camera-following rain box (meters).</summary>
        public static float RainBoxHeight { get; set; } = 64f;

        /// <summary>Base downward fall speed (m/s) at intensity 0.</summary>
        public static float FallSpeedBase { get; set; } = 6.6f;

        /// <summary>Extra fall speed (m/s) added at intensity 1.</summary>
        public static float FallSpeedBoost { get; set; } = 3.2f;

        /// <summary>Multiplies streak spawn rates (density), not soft-cap.</summary>
        public static float StreakDensity { get; set; } = 1f;

        /// <summary>Multiplies ground splash spawn rate.</summary>
        public static float SplashRate { get; set; } = 1f;

        /// <summary>Wetness approach rate while intensity is rising.</summary>
        public static float WetnessGain { get; set; } = 0.35f;

        /// <summary>Wetness approach rate while intensity is falling / drying.</summary>
        public static float WetnessLoss { get; set; } = 0.12f;

        /// <summary>World-space rain follow volume (half-extents, meters). Keep in sync with particle_simulate.comp.</summary>
        public const float RainFollowRadius = 52f;
        public const float RainFollowHalfHeight = 44f;

        public static float LiveIntensity => Enabled ? Math.Clamp(Intensity, 0f, 1f) : 0f;

        /// <summary>Positive fall speed magnitude (m/s) for current intensity.</summary>
        public static float LiveFallSpeed =>
            Math.Max(0.5f, FallSpeedBase + LiveIntensity * FallSpeedBoost);

        /// <summary>True while rain may drive GPU emitters / height / puddle sim.</summary>
        public static bool IsWeatherSimActive =>
            Enabled && (LiveIntensity > 0.01f || Wetness > 0.02f);

        /// <summary>True while any rain post-process should run (hard off when disabled).</summary>
        public static bool WantsRainPostProcesses => Enabled && LiveIntensity > 0.02f;

        /// <summary>Puddles while raining, or briefly while drying — never when rain is disabled.</summary>
        public static bool WantsPuddles =>
            Enabled && (LiveIntensity > 0.02f || Wetness > 0.02f);

        public static bool WantsVolumeHaze =>
            VolumeHaze && WantsRainPostProcesses;

        public static bool WantsLensFlecks =>
            LensFlecks && WantsRainPostProcesses;

        public static void Tick(float dt)
        {
            if (!Enabled)
            {
                Wetness = 0f;
                return;
            }
            float target = LiveIntensity;
            float rate = target > Wetness
                ? Math.Max(0.01f, WetnessGain)
                : Math.Max(0.01f, WetnessLoss);
            Wetness = Math.Clamp(Wetness + (target - Wetness) * (1f - MathF.Exp(-rate * Math.Max(dt, 0f))), 0f, 1f);
        }

        public static void ResetToDefaults()
        {
            ApplyPreset(RainWeatherPreset.SteadyRain);
            Enabled = false;
            Wetness = 0f;
            Virtual3D.Audio.RainWeatherAudio.Stop();
        }

        public static void ApplyPreset(RainWeatherPreset preset)
        {
            if (preset == RainWeatherPreset.Custom)
                return;

            GetPresetValues(preset,
                out bool en, out float inten, out Vector3 wind,
                out float puddleAmt, out float puddleRad, out float fade,
                out bool indoor, out bool splash, out bool lens, out bool volume,
                out float volStr, out float lensStr, out float boxH,
                out float fallBase, out float fallBoost, out float density, out float splashRate,
                out float wetGain, out float wetLoss);

            Enabled = en;
            Intensity = inten;
            Wind = wind;
            PuddleAmount = puddleAmt;
            PuddleRadius = puddleRad;
            PuddleFadeSeconds = fade;
            IndoorOcclusion = indoor;
            Splashes = splash;
            LensFlecks = lens;
            VolumeHaze = volume;
            VolumeStrength = volStr;
            LensStrength = lensStr;
            RainBoxHeight = boxH;
            FallSpeedBase = fallBase;
            FallSpeedBoost = fallBoost;
            StreakDensity = density;
            SplashRate = splashRate;
            WetnessGain = wetGain;
            WetnessLoss = wetLoss;
            if (!en)
                Wetness = 0f;

            RainWeatherSystem.InvalidatePostProcessOrder();
            RainWeatherSystem.SyncPostProcesses();
        }

        public static RainWeatherPreset DetectPreset()
        {
            if (!Enabled && Intensity <= 0.02f && PuddleAmount <= 0.02f)
                return RainWeatherPreset.Off;

            if (Matches(RainWeatherPreset.Drizzle)) return RainWeatherPreset.Drizzle;
            if (Matches(RainWeatherPreset.LightRain)) return RainWeatherPreset.LightRain;
            if (Matches(RainWeatherPreset.SteadyRain)) return RainWeatherPreset.SteadyRain;
            if (Matches(RainWeatherPreset.HeavyRain)) return RainWeatherPreset.HeavyRain;
            if (Matches(RainWeatherPreset.Downpour)) return RainWeatherPreset.Downpour;
            if (Matches(RainWeatherPreset.Thunderstorm)) return RainWeatherPreset.Thunderstorm;
            return RainWeatherPreset.Custom;
        }

        private static bool Matches(RainWeatherPreset preset)
        {
            GetPresetValues(preset,
                out bool en, out float inten, out Vector3 wind,
                out float puddleAmt, out float puddleRad, out float fade,
                out bool indoor, out bool splash, out bool lens, out bool volume,
                out float volStr, out float lensStr, out float boxH,
                out float fallBase, out float fallBoost, out float density, out float splashRate,
                out float wetGain, out float wetLoss);

            return Enabled == en
                && indoor == IndoorOcclusion
                && splash == Splashes
                && lens == LensFlecks
                && volume == VolumeHaze
                && Near(Intensity, inten)
                && Near(Wind.X, wind.X) && Near(Wind.Z, wind.Z)
                && Near(PuddleAmount, puddleAmt)
                && Near(PuddleRadius, puddleRad, 0.5f)
                && Near(PuddleFadeSeconds, fade)
                && Near(VolumeStrength, volStr)
                && Near(LensStrength, lensStr)
                && Near(RainBoxHeight, boxH, 0.5f)
                && Near(FallSpeedBase, fallBase)
                && Near(FallSpeedBoost, fallBoost)
                && Near(StreakDensity, density)
                && Near(SplashRate, splashRate)
                && Near(WetnessGain, wetGain)
                && Near(WetnessLoss, wetLoss);
        }

        private static void GetPresetValues(
            RainWeatherPreset preset,
            out bool enabled, out float intensity, out Vector3 wind,
            out float puddleAmount, out float puddleRadius, out float puddleFade,
            out bool indoor, out bool splashes, out bool lens, out bool volume,
            out float volumeStrength, out float lensStrength, out float rainBoxHeight,
            out float fallBase, out float fallBoost, out float streakDensity, out float splashRate,
            out float wetGain, out float wetLoss)
        {
            // Defaults match SteadyRain; overridden per case.
            enabled = true;
            intensity = 0.55f;
            wind = new Vector3(1.8f, 0f, 0.4f);
            puddleAmount = 0.85f;
            puddleRadius = 176f;
            puddleFade = 0.8f;
            indoor = true;
            splashes = true;
            lens = true;
            volume = true;
            volumeStrength = 1f;
            lensStrength = 1f;
            rainBoxHeight = 64f;
            fallBase = 6.6f;
            fallBoost = 3.2f;
            streakDensity = 1f;
            splashRate = 1f;
            wetGain = 0.35f;
            wetLoss = 0.12f;

            switch (preset)
            {
                case RainWeatherPreset.Off:
                    enabled = false;
                    intensity = 0f;
                    wind = Vector3.Zero;
                    puddleAmount = 0f;
                    splashes = false;
                    lens = false;
                    volume = false;
                    volumeStrength = 0f;
                    lensStrength = 0f;
                    splashRate = 0f;
                    wetLoss = 0.25f;
                    break;
                case RainWeatherPreset.Drizzle:
                    intensity = 0.18f;
                    wind = new Vector3(0.55f, 0f, 0.15f);
                    puddleAmount = 0.28f;
                    puddleRadius = 120f;
                    puddleFade = 1.35f;
                    splashes = false;
                    lens = false;
                    volumeStrength = 0.35f;
                    lensStrength = 0.4f;
                    rainBoxHeight = 56f;
                    fallBase = 5.2f;
                    fallBoost = 1.6f;
                    streakDensity = 0.55f;
                    splashRate = 0.35f;
                    wetGain = 0.18f;
                    wetLoss = 0.10f;
                    break;
                case RainWeatherPreset.LightRain:
                    intensity = 0.35f;
                    wind = new Vector3(1.1f, 0f, 0.3f);
                    puddleAmount = 0.55f;
                    puddleRadius = 152f;
                    puddleFade = 1.05f;
                    lens = false;
                    volumeStrength = 0.55f;
                    lensStrength = 0.55f;
                    rainBoxHeight = 60f;
                    fallBase = 5.8f;
                    fallBoost = 2.2f;
                    streakDensity = 0.75f;
                    splashRate = 0.7f;
                    wetGain = 0.28f;
                    wetLoss = 0.11f;
                    break;
                case RainWeatherPreset.HeavyRain:
                    intensity = 0.78f;
                    wind = new Vector3(3.6f, 0f, 1.1f);
                    puddleAmount = 0.95f;
                    puddleRadius = 216f;
                    puddleFade = 0.55f;
                    volumeStrength = 1.25f;
                    lensStrength = 1.2f;
                    rainBoxHeight = 72f;
                    fallBase = 7.4f;
                    fallBoost = 3.8f;
                    streakDensity = 1.15f;
                    splashRate = 1.25f;
                    wetGain = 0.48f;
                    wetLoss = 0.10f;
                    break;
                case RainWeatherPreset.Downpour:
                    intensity = 0.92f;
                    wind = new Vector3(5.2f, 0f, 1.8f);
                    puddleAmount = 1f;
                    puddleRadius = 248f;
                    puddleFade = 0.42f;
                    volumeStrength = 1.4f;
                    lensStrength = 1.35f;
                    rainBoxHeight = 80f;
                    fallBase = 8.0f;
                    fallBoost = 4.2f;
                    streakDensity = 1.25f;
                    splashRate = 1.45f;
                    wetGain = 0.55f;
                    wetLoss = 0.09f;
                    break;
                case RainWeatherPreset.Thunderstorm:
                    intensity = 1f;
                    wind = new Vector3(8.5f, 0f, 3.2f);
                    puddleAmount = 1f;
                    puddleRadius = 288f;
                    puddleFade = 0.32f;
                    volumeStrength = 1.55f;
                    lensStrength = 1.5f;
                    rainBoxHeight = 88f;
                    fallBase = 8.8f;
                    fallBoost = 4.8f;
                    streakDensity = 1.35f;
                    splashRate = 1.65f;
                    wetGain = 0.65f;
                    wetLoss = 0.08f;
                    break;
                // SteadyRain uses defaults above.
            }
        }

        private static bool Near(float a, float b, float eps = 0.02f) =>
            MathF.Abs(a - b) <= eps;
    }
}
