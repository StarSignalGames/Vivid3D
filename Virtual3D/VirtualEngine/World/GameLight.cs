using OpenTK.Mathematics;
using Virtual3D.Draw;
using Virtual3D.UI;
using System.ComponentModel;

namespace Virtual3D.World
{
    public enum LightType
    {
        Point,
        Spot
    }

    public class GameLight : GameObject, System.IDisposable
    {
        [Category("Light")]
        [Description("The height of the light source above the floor (0-512).")]
        [Range(0.0f, 512.0f)]
        public new float Z { get => base.Z; set => base.Z = value; }

        [Category("Light")]
        [Description("The type of light (Point or Spot).")]
        public LightType Type { get; set; }

        [Category("Light")]
        [Description("The color of the light emitted.")]
        public Vector3 Color { get; set; } = Vector3.One;

        [Category("Light")]
        [Description("Brightness of the light.")]
        [Range(0.0f, 50.0f)]
        public float Intensity { get; set; } = 1.0f;

        [Category("Light")]
        [Description("How far the light travels.")]
        [Range(0.0f, 2048.0f)]
        public float Range { get; set; } = 1024.0f;

        [Category("Light")]
        [Description("The width of the cone for spot lights.")]
        [Range(1.0f, 179.0f)]
        public float SpotAngle { get; set; } = 45.0f; // Cone angle in degrees

        [Category("Shadows")]
        [Description("Enable shadow casting for this light.")]
        public bool CastShadows { get; set; } = true;

        [Category("Shadows")]
        [Description("The blurriness of shadow edges.")]
        [Range(0.0f, 10.0f)]
        public float ShadowSoftness { get; set; } = 1.0f;

        [Category("Shadows")]
        [Description("If enabled, shadows cast infinitely. If disabled, shadows are limited by ShadowLength.")]
        public bool InfiniteShadows { get; set; } = true;

        [Category("Shadows")]
        [Description("The maximum length of shadows in pixels (if InfiniteShadows is off).")]
        [Range(1.0f, 2048.0f)]
        public float ShadowLength { get; set; } = 512.0f;

        [Category("Light Effects")]
        [Description("If enabled, the light will flicker like a torch.")]
        public bool Flicker { get; set; } = false;

        [Category("Light Effects")]
        [Description("The speed of the flicker animation.")]
        [Range(0.1f, 20.0f)]
        public float FlickerSpeed { get; set; } = 1.0f;

        [Category("Light Effects")]
        [Description("How much the light intensity varies during flickering.")]
        [Range(0.0f, 1.0f)]
        public float FlickerIntensity { get; set; } = 0.5f;

        [Category("Light Effects")]
        [Description("If enabled, the light will pulse smoothly.")]
        public bool Pulse { get; set; } = false;

        [Category("Light Effects")]
        [Description("The speed of the pulse animation.")]
        [Range(0.1f, 10.0f)]
        public float PulseSpeed { get; set; } = 1.0f;

        [Category("Light Effects")]
        [Description("The range of the pulse oscillation.")]
        [Range(0.0f, 1.0f)]
        public float PulseIntensity { get; set; } = 0.3f;

        [Category("Visuals")]
        [Description("A texture mask used to project patterns from the light (Gobo).")]
        public Tex2D? CookieMap { get; set; }


        public RenderTarget2D? ShadowMap { get; set; }

        public override bool IsPropertyVisible(string propertyName)
        {
            if (Type == LightType.Point)
            {
                if (propertyName == nameof(Direction) || propertyName == nameof(SpotAngle))
                    return false;
            }

            if (!Flicker && (propertyName == nameof(FlickerSpeed) || propertyName == nameof(FlickerIntensity)))
                return false;

            if (!Pulse && (propertyName == nameof(PulseSpeed) || propertyName == nameof(PulseIntensity)))
                return false;

            if (InfiniteShadows && propertyName == nameof(ShadowLength))
                return false;

            if (!CastShadows && (propertyName == nameof(ShadowSoftness) ||
                                 propertyName == nameof(InfiniteShadows) ||
                                 propertyName == nameof(ShadowLength)))
                return false;

            return base.IsPropertyVisible(propertyName);
        }

        public void Dispose()
        {
            ShadowMap?.Dispose();
            ShadowMap = null;
        }

        public GameLight()
        {
            Position = Vector2.Zero;
            Z = 255.0f; // Default to ceiling/top height
            Rotation = 0.0f;
            Scale = 1.0f;
        }
        private static Tex2D? _editorIcon;

        public override void RenderEditor(Draw2D renderer, GameCamera camera, Vector2 viewCenter, float iconSize, bool isSelected)
        {
            if (Core.ProjectInfo.Mode != Core.EngineMode.Editor) return;

            if (_editorIcon == null)
            {
                string iconPath = System.IO.Path.Combine(System.AppDomain.CurrentDomain.BaseDirectory, "editor/light_icon.png");
                if (System.IO.File.Exists(iconPath))
                {
                    _editorIcon = new Tex2D(iconPath);
                }
            }

            float relX = (WorldPosition.X - camera.Position.X) * camera.Scale;
            float relY = (WorldPosition.Y - camera.Position.Y) * camera.Scale;
            Vector2 p = viewCenter + Core.GameMaths.RotateVec2(new Vector2(relX, relY), camera.Rotation);

            
            Vector4 color = new Vector4(Color, 1.0f);
            
            if (_editorIcon != null)
            {
                renderer.DrawQuad(
                    p + new Vector2(-iconSize/2, -iconSize/2),
                    p + new Vector2(-iconSize/2,  iconSize/2),
                    p + new Vector2( iconSize/2,  iconSize/2),
                    p + new Vector2( iconSize/2, -iconSize/2),
                    color, _editorIcon, Vector2.Zero, Vector2.One);
            }
            else
            {
                renderer.DrawRect(p - new Vector2(iconSize * 0.5f), new Vector2(iconSize), color * 0.8f, null);
            }

            if (isSelected)
            {
                renderer.DrawRectOutline(p - new Vector2(iconSize * 0.6f), new Vector2(iconSize * 1.2f), new Vector4(1, 1, 1, 1), 2.0f);
            }
        }
    }
}
