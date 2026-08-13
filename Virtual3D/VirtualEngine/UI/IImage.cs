using OpenTK.Mathematics;
using Virtual3D.Draw;
using System.ComponentModel;

namespace Virtual3D.UI
{
    public class IImage : UIControl
    {
        public override Vector2 DefaultSize => new Vector2(128, 128);
        public IImage()
        {
            CanBeEdited = true;
            AcceptsChildren = true;
            Size = DefaultSize;
            IsVisible = true;
            IsEnabled = true;
        }

        private string _texturePath = "";

        [ShowInEditor]
        [Category("Appearance")]
        [Description("Project-relative or absolute path to the image file.")]
        public string TexturePath
        {
            get => _texturePath;
            set
            {
                _texturePath = value;
                if (!string.IsNullOrEmpty(_texturePath))
                {
                    Console.WriteLine($"[IImage] Loading TexturePath: {_texturePath}");
                    // Separate GUI cache entry — never mutate a shared material Tex2D.
                    Image = Core.ResourceManager.LoadTexture(_texturePath, forGuiPreview: true);
                    Console.WriteLine($"[IImage] Successfully loaded texture: {Image.Width}x{Image.Height}");
                }
            }
        }

        [Browsable(false)]
        public Tex2D? Image { get; set; }

        [ShowInEditor]
        [Category("Appearance")]
        public Vector4 Tint { get; set; } = Vector4.One;

        [ShowInEditor]
        [Category("Appearance")]
        public bool KeepAspectRatio { get; set; } = false;

        [ShowInEditor]
        [Category("Appearance")]
        public bool ShowBorder { get; set; } = false;

        [ShowInEditor]
        [Category("Appearance")]
        public Vector4 BorderColor { get; set; } = new Vector4(1, 1, 1, 0.4f);

        [ShowInEditor]
        [Category("Appearance")]
        [Range(0f, 16f)]
        public float BorderThickness { get; set; } = 1.0f;

        public override void OnRender(Draw2D renderer, Font? font)
        {
            // Using local coordinates (relative to Vector2.Zero)
            // because the renderer already has our world transform pushed.
            
            if (Image != null)
            {
                if (KeepAspectRatio)
                {
                    float texAspect = (float)Image.Width / Image.Height;
                    float viewAspect = Size.X / Size.Y;

                    Vector2 drawSize;
                    Vector2 drawPos = Vector2.Zero;

                    if (texAspect > viewAspect)
                    {
                        // Texture is wider than view
                        drawSize = new Vector2(Size.X, Size.X / texAspect);
                        drawPos.Y += (Size.Y - drawSize.Y) * 0.5f;
                    }
                    else
                    {
                        // Texture is taller than view
                        drawSize = new Vector2(Size.Y * texAspect, Size.Y);
                        drawPos.X += (Size.X - drawSize.X) * 0.5f;
                    }

                    renderer.DrawRect(drawPos, drawSize, Tint, Image);
                }
                else
                {
                    renderer.DrawRect(Vector2.Zero, Size, Tint, Image);
                }
            }

            if (ShowBorder)
            {
                renderer.DrawRectOutline(Vector2.Zero, Size, BorderColor, BorderThickness);
            }

            base.OnRender(renderer, font);
        }
    }
}
