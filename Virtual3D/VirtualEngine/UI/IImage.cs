using OpenTK.Mathematics;
using Virtual3D.Draw;
using System;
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

        /// <summary>Texture blit offset in local pixels. Children are not moved (menu parallax).</summary>
        [Browsable(false)]
        public Vector2 TextureOffset { get; set; }

        /// <summary>Extra pixels on each side of the texture blit so a parallax offset does not show edges.</summary>
        [Browsable(false)]
        public float TextureOverscan { get; set; }

        /// <summary>Fill the control rect (crop overflow) instead of letterboxing.</summary>
        [Browsable(false)]
        public bool CoverFill { get; set; }

        /// <summary>Draw a faint perspective scan-field over the image, under children.</summary>
        [Browsable(false)]
        public bool ShowDigitalField { get; set; }

        /// <summary>Time seed for the digital field animation.</summary>
        [Browsable(false)]
        public float DigitalFieldTime { get; set; }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            // Using local coordinates (relative to Vector2.Zero)
            // because the renderer already has our world transform pushed.
            
            if (Image != null)
            {
                Vector2 drawPos;
                Vector2 drawSize;
                float texAspect = Image.Height > 0 ? (float)Image.Width / Image.Height : 1f;
                float viewAspect = Size.X / Math.Max(Size.Y, 0.001f);

                if (CoverFill)
                {
                    drawPos = Vector2.Zero;
                    if (texAspect > viewAspect)
                    {
                        drawSize = new Vector2(Size.Y * texAspect, Size.Y);
                        drawPos.X += (Size.X - drawSize.X) * 0.5f;
                    }
                    else
                    {
                        drawSize = new Vector2(Size.X, Size.X / texAspect);
                        drawPos.Y += (Size.Y - drawSize.Y) * 0.5f;
                    }
                }
                else if (KeepAspectRatio)
                {
                    drawPos = Vector2.Zero;
                    if (texAspect > viewAspect)
                    {
                        drawSize = new Vector2(Size.X, Size.X / texAspect);
                        drawPos.Y += (Size.Y - drawSize.Y) * 0.5f;
                    }
                    else
                    {
                        drawSize = new Vector2(Size.Y * texAspect, Size.Y);
                        drawPos.X += (Size.X - drawSize.X) * 0.5f;
                    }
                }
                else
                {
                    drawPos = Vector2.Zero;
                    drawSize = Size;
                }

                float over = Math.Max(0f, TextureOverscan);
                drawPos += TextureOffset - new Vector2(over, over);
                drawSize += new Vector2(over * 2f, over * 2f);

                renderer.DrawRect(drawPos, drawSize, Tint, Image);

                if (ShowDigitalField)
                    DigitalLinkHud.DrawScanField(renderer, Size, DigitalFieldTime, 0.22f);
            }

            if (ShowBorder)
            {
                renderer.DrawRectOutline(Vector2.Zero, Size, BorderColor, BorderThickness);
            }

            base.OnRender(renderer, font);
        }
    }
}
