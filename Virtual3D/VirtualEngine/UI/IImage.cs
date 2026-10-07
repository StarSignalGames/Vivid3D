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
        private int _reloadAttempts;
        private int _stuckLoadingFrames;
        private int _framesSinceReload;

        [ShowInEditor]
        [Category("Appearance")]
        [Description("Project-relative or absolute path to the image file.")]
        public string TexturePath
        {
            get => _texturePath;
            set
            {
                _texturePath = value ?? "";
                _reloadAttempts = 0;
                _stuckLoadingFrames = 0;
                _framesSinceReload = 0;
                if (string.IsNullOrWhiteSpace(_texturePath))
                {
                    Image = null;
                    return;
                }

                try
                {
                    Console.WriteLine($"[IImage] Loading TexturePath: {_texturePath}");
                    // Separate GUI cache entry — never mutate a shared material Tex2D.
                    Image = Core.ResourceManager.LoadTexture(_texturePath, forGuiPreview: true);
                    Console.WriteLine(
                        $"[IImage] Loaded texture: {Image?.Width}x{Image?.Height} loading={Image?.IsLoading}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[IImage] TexturePath load failed '{_texturePath}': {ex.Message}");
                    Image = null;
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

            // Retry when deserialize left Image null, or a prior load poisoned the GUI cache (1×1).
            // Keep retrying (throttled) — a hard 3-attempt cap burned out while ProjectPath settled.
            if (!string.IsNullOrWhiteSpace(_texturePath)
                && (Image == null || (!Image.IsLoading && Image.Width <= 1)))
            {
                _stuckLoadingFrames = 0;
                _framesSinceReload++;
                bool tryNow = Image == null || _reloadAttempts == 0 || _framesSinceReload >= 30;
                if (tryNow)
                {
                    _framesSinceReload = 0;
                    _reloadAttempts++;
                    try
                    {
                        Image = Core.ResourceManager.LoadTexture(_texturePath, forGuiPreview: true);
                        if (_reloadAttempts <= 3 || (_reloadAttempts % 10) == 0)
                        {
                            Console.WriteLine(
                                $"[IImage] Reload '{_texturePath}' #{_reloadAttempts}: {Image?.Width}x{Image?.Height} loading={Image?.IsLoading}");
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[IImage] OnRender reload failed '{_texturePath}': {ex.Message}");
                    }
                }
            }
            else if (!string.IsNullOrWhiteSpace(_texturePath)
                     && Image != null && Image.IsLoading && Image.Width <= 1)
            {
                // Stuck async placeholder — force a fresh LoadTexture after ~1.5s at 60fps.
                _stuckLoadingFrames++;
                if (_stuckLoadingFrames >= 90)
                {
                    _stuckLoadingFrames = 0;
                    _reloadAttempts++;
                    Console.WriteLine($"[IImage] Stuck loading '{_texturePath}' — forcing reload");
                    try
                    {
                        Core.ResourceManager.InvalidateGuiTexture(_texturePath);
                        Image = Core.ResourceManager.LoadTexture(_texturePath, forGuiPreview: true);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[IImage] Stuck reload failed '{_texturePath}': {ex.Message}");
                    }
                }
            }
            else
            {
                _stuckLoadingFrames = 0;
                _framesSinceReload = 0;
            }

            // Finish async decode → GPU before sampling (safe no-op if still loading).
            Image?.EnsureGpuUpload();

            // Draw as soon as pixels exist. Width==0 while IsLoading; Width==1 is a failed placeholder.
            if (Image != null && !Image.IsLoading && Image.Width > 1)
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

                // Full-bleed / letterboxed backgrounds: One/Zero replace. Default BlendMode.Solid
                // still SrcAlpha-blends — zero texel alpha (24bpp PNG quirks) or swapchain a=0
                // left TitleScreen invisible while TextButtons still drew.
                bool opaqueBg = (KeepAspectRatio || CoverFill)
                    && Tint.W >= 0.999f
                    && Tint.X >= 0.999f && Tint.Y >= 0.999f && Tint.Z >= 0.999f;
                if (opaqueBg)
                    renderer.DrawOpaqueReplaceRect(drawPos, drawSize, Image);
                else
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
