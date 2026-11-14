using OpenTK.Mathematics;
using System;
using System.ComponentModel;
using Vivid3D.UI;

namespace Vivid3D.World
{
    public enum Light3DType
    {
        Point,
        Directional,
        Spot
    }

    /// <summary>
    /// Per-light shadow density. Point/spot use atlas pixels (High=4K…).
    /// Directional clipmaps use near-window size (page resolution stays 128).
    /// </summary>
    public enum LightShadowQuality
    {
        High,
        Mid,
        Low,
        Retro
    }

    /// <summary>
    /// Vogel-disk PCF for directional / point / spot soft shadows (when Smooth is on).
    /// High/Mid/Low change tap count and disk radius — rotated per pixel.
    /// </summary>
    public enum SoftShadowsQuality
    {
        High,
        Mid,
        Low
    }

    /// <summary>
    /// Whether this light is expected to move. Static point lights cache a cube of unmoving
    /// casters. Moving point lights redraw the full cube, because a light-space cache is
    /// wrong as soon as the light moves.
    /// </summary>
    public enum LightMobility
    {
        Static,
        Moving
    }

    public static class LightShadowQualityUtil
    {
        public const int UltraPixels = 8192;
        public const int HighPixels = 4096;
        public const int MidPixels = 2048;
        public const int LowPixels = 1024;
        public const int RetroPixels = 512;

        public static int ToPixels(LightShadowQuality quality) => quality switch
        {
            LightShadowQuality.High => HighPixels,
            LightShadowQuality.Mid => MidPixels,
            LightShadowQuality.Low => LowPixels,
            LightShadowQuality.Retro => RetroPixels,
            _ => MidPixels
        };

        /// <summary>Snap an arbitrary pixel size to the nearest quality tier.</summary>
        public static LightShadowQuality FromPixels(int pixels)
        {
            if (pixels <= 0)
                return LightShadowQuality.Mid;

            int bestDist = int.MaxValue;
            var best = LightShadowQuality.Mid;
            foreach (LightShadowQuality q in Enum.GetValues(typeof(LightShadowQuality)))
            {
                int d = Math.Abs(ToPixels(q) - pixels);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = q;
                }
            }
            return best;
        }
    }

    public class GameLight3D : NodeComponent, System.IDisposable
    {
        private LightShadowQuality _shadowQuality = LightShadowQuality.Mid;
        private int _shadowResolution = LightShadowQualityUtil.MidPixels;
        private SoftShadowsQuality _softShadowsQuality = SoftShadowsQuality.High;

        [Browsable(false)]
        public int ShadowMapIdx { get; set; } = -1;

        [ShowInEditor]
        [Category("Light")]
        [Description("The type of light: Point (omnidirectional), Directional (sun-like), or Spot (cone).")]
        public Light3DType Type { get; set; } = Light3DType.Point;

        [ShowInEditor]
        [Category("Light")]
        public Vector3 Color { get; set; } = Vector3.One;

        [ShowInEditor]
        [Category("Light")]
        public float Intensity { get; set; } = 1.0f;

        [ShowInEditor]
        [Category("Light")]
        [DisplayName("Ambient Lighting")]
        [Description("Directional lights only: scene-wide ambient on/off. Off removes ALL ambient (sky/IBL, hemisphere fill and the flat term below), so surfaces no light reaches are 0,0,0.")]
        public bool AmbientEnabled { get; set; } = true;

        [ShowInEditor]
        [Category("Light")]
        [DisplayName("Ambient Color (0-255)")]
        [Description("Directional lights only: flat ambient term added to surfaces (scaled by albedo and AO) while Ambient Lighting is on. 0,0,0 = none.")]
        public Vector3 AmbientColor { get; set; } = new Vector3(64f, 64f, 64f);

        [ShowInEditor]
        [Category("Light")]
        [Description("Maximum range of the light. Not used for Directional lights.")]
        public float Range { get; set; } = 10.0f;

        [ShowInEditor]
        [Category("Light")]
        [Description("Area-light radius (m) for contact-hardening penumbra. 0 = sharp umbra with tier soft edge only. Try 0.02–0.08 for a soft rim; larger values look blurry.")]
        public float SourceRadius { get; set; } = 0.0f;

        [ShowInEditor]
        [Category("Light")]
        [Description("Inner cone angle in degrees (spot lights only).")]
        public float InnerAngle { get; set; } = 25.0f;

        [ShowInEditor]
        [Category("Light")]
        [Description("Outer cone angle in degrees (spot lights only).")]
        public float OuterAngle { get; set; } = 35.0f;

        [ShowInEditor]
        [Category("Light")]
        [Description("Toggle specular highlights for this light.")]
        public bool HasSpecular { get; set; } = true;

        [ShowInEditor]
        [Category("Light")]
        public bool CastShadows { get; set; } = true;

        [ShowInEditor]
        [Category("Light")]
        [DisplayName("Smooth Shadows")]
        [Description("Soft penumbra via Vogel-disk PCF (rotated per pixel). Off = hard 1-tap. Point/Spot/Directional.")]
        public bool Smooth { get; set; } = true;

        [ShowInEditor]
        [Category("Light")]
        [DisplayName("Smoothing Quality")]
        [Description("Vogel filter when Smooth Shadows is on. High=more taps / thin edge (not blurrier). Mid is usually best for solid+soft.")]
        public SoftShadowsQuality SoftShadowsQuality
        {
            get => _softShadowsQuality;
            set => _softShadowsQuality = value;
        }

        [ShowInEditor]
        [Category("Light")]
        [Description("Static caches the unmoving world into the point-light cube. Moving redraws the whole cube because the light itself can move.")]
        public LightMobility Mobility { get; set; } = LightMobility.Static;

        [ShowInEditor]
        [Category("Light")]
        [Description("Shadow density. Point/Spot: High=4K…Retro=0.5K. Directional: High≈1cm clipmap texels (sharpest near window), Mid/Low/Retro widen coverage.")]
        public LightShadowQuality ShadowQuality
        {
            get => _shadowQuality;
            set
            {
                _shadowQuality = value;
                _shadowResolution = LightShadowQualityUtil.ToPixels(value);
            }
        }

        /// <summary>Pixel resolution derived from <see cref="ShadowQuality"/> (used by raster/RT paths).</summary>
        [Browsable(false)]
        [Category("Light")]
        public int ShadowResolution
        {
            get => _shadowResolution;
            set
            {
                _shadowQuality = LightShadowQualityUtil.FromPixels(value);
                _shadowResolution = LightShadowQualityUtil.ToPixels(_shadowQuality);
            }
        }

        [ShowInEditor]
        [Category("Light")]
        [DisplayName("Shadow Bias")]
        [Description("Extra receiver bias in metres (raises the auto distance-scaled floor; never replaces it). Directional default 0.005. Raise if acne.")]
        public float ShadowBias { get; set; } = 0.005f;

        [ShowInEditor]
        [Category("Light")]
        public bool EnableVolumetric { get; set; } = false;

        /// <summary>World-space travel direction (sun → scene). Lighting uses L = -Direction.</summary>
        [Browsable(false)]
        public new Vector3 Direction
        {
            get
            {
                if (Owner != null)
                    return Owner.Forward;
                // Prefer downward sun over -Z: -Z leaves upward decks with NdotL≈0 while walls stay lit.
                return -Vector3.UnitY;
            }
        }

        [Browsable(false)]
        public Draw.RenderTargetCube? ShadowMap { get; set; }

        public override void OnRender()
        {
            // Weights are collected by Renderer.RenderScene in a pre-pass.
        }

        public override bool IsPropertyVisible(string propertyName)
        {
            if (Type != Light3DType.Spot && (propertyName == nameof(InnerAngle) || propertyName == nameof(OuterAngle)))
                return false;

            if (Type == Light3DType.Directional && propertyName == nameof(Range))
                return false;

            if (!CastShadows && (propertyName == nameof(SourceRadius)
                || propertyName == nameof(ShadowQuality)
                || propertyName == nameof(Smooth)
                || propertyName == nameof(SoftShadowsQuality)
                || propertyName == nameof(ShadowBias)))
                return false;

            // Always show Smooth / Smoothing Quality / Shadow Bias when casting.
            return base.IsPropertyVisible(propertyName);
        }

        public void Dispose()
        {
            ShadowMap?.Dispose();
            ShadowMap = null;
        }
    }
}
