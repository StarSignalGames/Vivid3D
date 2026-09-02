using System;
using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Scene-level rain / weather driver. Intensity drives GPU rain, splashes,
    /// auto puddles around the active camera, and optional lens flecks.
    /// </summary>
    public static class RainWeatherSettings
    {
        public const int HeightMapResolution = 4096;
        public const int WaveMapResolution = 256;
        public const int WetMapResolution = HeightMapResolution;
        /// <summary>World meters the puddle-wetness map covers. Stable across cinematic camera cuts.</summary>
        public const float WetMapWorldSize = 384f;

        /// <summary>Linear seconds to dry under a roof, and to re-wet after it leaves.</summary>
        public static float PuddleFadeSeconds { get; set; } = 0.8f;

        public static bool Enabled { get; set; }

        /// <summary>0 = dry, 1 = storm.</summary>
        public static float Intensity { get; set; } = 0.55f;

        /// <summary>Horizontal wind in meters/second (world XZ). Y ignored.</summary>
        public static Vector3 Wind { get; set; } = new Vector3(1.8f, 0f, 0.4f);

        /// <summary>Lagging wetness 0–1. Ramps toward intensity while raining.</summary>
        public static float Wetness { get; private set; }

        /// <summary>How strongly auto basins fill with water (0–1).</summary>
        public static float PuddleAmount { get; set; } = 0.85f;

        /// <summary>Meters around the active camera that receive puddles / rain volume.</summary>
        public static float PuddleRadius { get; set; } = 44f;

        /// <summary>Kill rain and skip puddles under roofs (top-down height map).</summary>
        public static bool IndoorOcclusion { get; set; } = true;

        public static bool Splashes { get; set; } = true;

        /// <summary>MGS2-style refractive flecks on the lens.</summary>
        public static bool LensFlecks { get; set; } = true;

        /// <summary>Half-height of the camera-following rain box (meters).</summary>
        public static float RainBoxHeight { get; set; } = 32f;

        /// <summary>World-space rain follow volume (half-extents, meters). Keep in sync with particle_simulate.comp.</summary>
        public const float RainFollowRadius = 26f;
        public const float RainFollowHalfHeight = 22f;

        public static float LiveIntensity => Enabled ? Math.Clamp(Intensity, 0f, 1f) : 0f;

        public static void Tick(float dt)
        {
            float target = LiveIntensity;
            float rate = target > Wetness ? 0.35f : 0.12f;
            Wetness = Math.Clamp(Wetness + (target - Wetness) * (1f - MathF.Exp(-rate * Math.Max(dt, 0f))), 0f, 1f);
        }

        public static void ResetToDefaults()
        {
            Enabled = false;
            Virtual3D.Audio.RainWeatherAudio.Stop();
            Intensity = 0.55f;
            Wind = new Vector3(1.8f, 0f, 0.4f);
            Wetness = 0f;
            PuddleAmount = 0.85f;
            PuddleRadius = 44f;
            IndoorOcclusion = true;
            Splashes = true;
            LensFlecks = true;
            RainBoxHeight = 32f;
            PuddleFadeSeconds = 0.8f;
        }
    }
}
