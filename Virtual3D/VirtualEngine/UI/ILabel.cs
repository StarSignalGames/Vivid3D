using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using System;
using System.ComponentModel;

namespace Virtual3D.UI
{
    /// <summary>Read-only text label for editor and plugin UIs.</summary>
    public class ILabel : UIControl, IDynamicProperties
    {
        private float _fontSize;

        [ShowInEditor]
        [Category("Appearance")]
        public bool Muted { get; set; }

        [ShowInEditor]
        [Category("Appearance")]
        public bool VerticalCenter { get; set; } = true;

        [ShowInEditor]
        [Category("Appearance")]
        public Vector2 TextOffset { get; set; } = Vector2.Zero;

        /// <summary>
        /// Wrap text by word to the label width (minus <see cref="TextOffset"/>.X on both sides).
        /// Off by default so existing single-line labels are unchanged.
        /// </summary>
        [ShowInEditor]
        [Category("Appearance")]
        [DisplayName("Word Wrap")]
        public bool WordWrap { get; set; }

        /// <summary>Line height multiplier used when <see cref="WordWrap"/> is on.</summary>
        [ShowInEditor]
        [Category("Appearance")]
        [DisplayName("Line Spacing")]
        [Range(0.8f, 3f)]
        public float LineSpacing { get; set; } = 1.35f;

        /// <summary>
        /// Baked font pixel height. 0 = use the shared UI/game font with <see cref="UIControl.TextScale"/>
        /// (can look soft when scaled up). Prefer a non-zero size for crisp large text.
        /// </summary>
        [ShowInEditor]
        [Category("Appearance")]
        [DisplayName("Font Size")]
        [Description("Baked pixel size. 0 = shared font + Text Scale. Set e.g. 48 for sharp large text.")]
        [Range(0f, 256f)]
        public float FontSize
        {
            get => _fontSize;
            set => _fontSize = Math.Max(0f, value);
        }

        public ILabel()
        {
            // Designer must be able to select/edit this control on the board.
            CanBeEdited = true;
            TextScale = 0.82f;
        }

        public ILabel(string text) : this()
        {
            Text = text;
        }

        /// <summary>Hide Text Scale when Font Size is set — they fight each other.</summary>
        public bool IsPropertyVisible(string propertyName)
        {
            if (propertyName == nameof(TextScale) && _fontSize > 0.01f)
                return false;
            return true;
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            // Game canvas uses PlayFont; editor chrome uses the passed IBM Plex CurrentFont.
            Font? shared = (OwnerUI != null && OwnerUI.UseGameChrome)
                ? (GameUI.GetActiveFont(OwnerUI) ?? font)
                : (font ?? GameUI.CurrentFont ?? GameUI.GetActiveFont(OwnerUI));
            if (shared == null || string.IsNullOrEmpty(Text))
            {
                base.OnRender(renderer, font);
                return;
            }

            Font drawFont = shared;
            float scale = TextScale;
            if (_fontSize > 0.01f)
            {
                int px = Math.Max(1, (int)Math.Round(_fontSize));
                drawFont = ResourceManager.GetFontAtPixelSize(shared, px) ?? shared;
                // Native bake — do not multiply by TextScale (that causes blur).
                scale = 1f;
            }

            // Honor Text Color literally. (Vector4.One used to mean "theme color", which made
            // the properties swatch show white while the canvas drew theme blue/gray.)
            Vector4 color = TextColor;
            if (Muted)
                color = new Vector4(color.X, color.Y, color.Z, color.W * 0.55f);

            if (WordWrap)
            {
                float maxW = Size.X - TextOffset.X * 2f;
                var lines = ISmartText.WrapText(drawFont, Text, maxW, scale);
                float lineH = drawFont.MeasureString("Ag", scale).Y * Math.Max(0.5f, LineSpacing);
                float ly = TextOffset.Y;
                if (VerticalCenter)
                {
                    float blockH = lineH * (lines.Count - 1) + drawFont.MeasureString("Ag", scale).Y;
                    ly = (Size.Y - blockH) * 0.5f + drawFont.Ascent * scale;
                }
                foreach (string line in lines)
                {
                    drawFont.DrawString(renderer, line, new Vector2(TextOffset.X, ly), scale, color);
                    ly += lineH;
                }
                base.OnRender(renderer, font);
                return;
            }

            float y = TextOffset.Y;
            if (VerticalCenter)
            {
                Vector2 textSize = drawFont.MeasureString(Text, scale);
                y = (Size.Y - textSize.Y) * 0.5f + drawFont.Ascent * scale;
            }

            drawFont.DrawString(renderer, Text, new Vector2(TextOffset.X, y), scale, color);

            base.OnRender(renderer, font);
        }
    }
}
