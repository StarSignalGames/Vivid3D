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
