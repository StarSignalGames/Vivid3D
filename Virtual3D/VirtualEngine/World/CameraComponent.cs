using Virtual3D.Draw;
using OpenTK.Mathematics;
using System;
using System.ComponentModel;
using Virtual3D.UI;

namespace Virtual3D.World
{
    public class CameraComponent : NodeComponent
    {
        [ShowInEditor]
        [Category("Lens")]
        [Description("Vertical field of view in degrees.")]
        public float FieldOfView { get; set; } = 60.0f;

        [Browsable(false)]
        [Category("Lens")]
        [Description("Near clip plane distance in world units.")]
        public float NearPlane { get; set; } = 0.1f;

        [Browsable(false)]
        [Category("Lens")]
        [Description("Far clip plane distance in world units.")]
        public float FarPlane { get; set; } = 1000.0f;

        [Browsable(false)]
        [Category("Lens")]
        [Description("Width / height aspect ratio used for projection.")]
        public float AspectRatio { get; set; } = 1.77f;

        [ShowInEditor]
        [Category("Depth Of Field")]
        [Description("Enable physically-inspired depth of field on this camera.")]
        public bool EnableDepthOfField { get; set; } = false;

        [ShowInEditor]
        [Category("Focus")]
        [Description("Linear eye-space distance (meters) where the scene is sharpest.")]
        public float FocusDistance { get; set; } = 5.0f;

        [ShowInEditor]
        [Category("Focus")]
        [Description("Distance range around the focus plane that stays sharp. Smaller = thinner focal plane.")]
        public float FocusRange { get; set; } = 2.5f;

        [ShowInEditor]
        [Category("Bokeh")]
        [Description("Maximum blur radius in pixels at half resolution. Controls bokeh size.")]
        public float MaxBlurSize { get; set; } = 12.0f;

        [ShowInEditor]
        [Category("Bokeh")]
        [Description("Overall blend strength of the defocused layer (0 = off, 1 = full).")]
        public float DoFIntensity { get; set; } = 1.0f;

        [Browsable(false)]
        [Category("Quality")]
        [Description("Number of gather samples for the bokeh pass. Higher = smoother, slower.")]
        public int DoFSampleCount { get; set; } = 32;

        public CameraComponent()
        {
            Name = "Camera";
        }

        public override bool IsPropertyVisible(string propertyName)
        {
            if (!EnableDepthOfField)
            {
                if (propertyName == nameof(FocusDistance) ||
                    propertyName == nameof(FocusRange) ||
                    propertyName == nameof(MaxBlurSize) ||
                    propertyName == nameof(DoFIntensity))
                {
                    return false;
                }
            }

            return base.IsPropertyVisible(propertyName);
        }

        public Matrix4 GetViewMatrix()
        {
            if (Owner == null) return Matrix4.Identity;
            return Matrix4.Invert(Owner.WorldMatrix);
        }

        public Matrix4 GetProjectionMatrix()
        {
            return Matrix4.CreatePerspectiveFieldOfView(
                MathHelper.DegreesToRadians(FieldOfView),
                AspectRatio,
                NearPlane,
                FarPlane
            );
        }

        public void ApplyToRenderer()
        {
            if (Renderer.IsShadowPass) return;

            Renderer.ViewMatrix = GetViewMatrix();
            Renderer.ProjectionMatrix = GetProjectionMatrix();
            Renderer.CameraPosition = Owner?.WorldPosition ?? Vector3.Zero;
            Renderer.NearPlane = NearPlane;
            Renderer.FarPlane = FarPlane;
        }

        public override void OnUpdate(float dt)
        {
            base.OnUpdate(dt);
        }
    }
}
