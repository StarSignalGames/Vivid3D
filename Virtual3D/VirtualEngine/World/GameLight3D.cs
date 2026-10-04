using OpenTK.Mathematics;
using System.ComponentModel;
using Virtual3D.UI;

namespace Virtual3D.World
{
    public enum Light3DType
    {
        Point,
        Directional,
        Spot
    }

    public class GameLight3D : NodeComponent, System.IDisposable
    {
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
        [Description("Maximum range of the light. Not used for Directional lights.")]
        public float Range { get; set; } = 10.0f;

        [ShowInEditor]
        [Category("Shadows")]
        [Description("Physical radius of the light source in world units (PCSS contact-hardening). 0 = engine default soft penumbra (~2.5% of Range). Try 0.15–0.5 for soft area lights.")]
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
        [Category("Shadows")]
        public bool CastShadows { get; set; } = true;

        [Browsable(false)]
        [Category("Shadows")]
        public int ShadowResolution { get; set; } = 2048;

        [Browsable(false)]
        [Category("Shadows")]
        public float ShadowBias { get; set; } = 0.005f;

        [ShowInEditor]
        [Category("Volumetrics")]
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

            if (!CastShadows && propertyName == nameof(SourceRadius))
                return false;

            return base.IsPropertyVisible(propertyName);
        }

        public void Dispose()
        {
            ShadowMap?.Dispose();
            ShadowMap = null;
        }
    }
}
