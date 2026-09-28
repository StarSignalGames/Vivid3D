using System.ComponentModel;
using OpenTK.Mathematics;
using Virtual3D.Draw;

namespace Virtual3D.UI
{
    /// <summary>
    /// Solid (or translucent) body with a single line of text.
    /// Intended for in-game panels such as keypad readouts.
    /// </summary>
    public class TextPanel : UIControl
    {
        public override Vector2 DefaultSize => new Vector2(160, 40);

        public TextPanel()
        {
            CanBeEdited = true;
            Size = DefaultSize;
            Text = "Text";
            BodyColor = new Vector4(0.12f, 0.12f, 0.14f, 0.92f);
            TextColor = Vector4.One;
            TextScale = 1.0f;
        }

        [ShowInEditor]
        [Category("Appearance")]
        [DisplayName("Show Body")]
        [Description("Draw the filled body behind the text.")]
        public bool ShowBody { get; set; } = true;

        [ShowInEditor]
        [Category("Appearance")]
        [DisplayName("Body Color")]
        [Description("Fill color of the panel body. Alpha controls translucency.")]
        public Vector4 BodyColor { get; set; }

        [ShowInEditor]
        [Category("Appearance")]
        [DisplayName("Text Align")]
        [Description("Horizontal alignment of the text within the panel.")]
        public UIAlignment HorizontalAlignment { get; set; } = UIAlignment.Center;

        [ShowInEditor]
        [Category("Appearance")]
        [DisplayName("Padding")]
        [Description("Inset from the left/right edges when aligning text.")]
        [Range(0f, 64f)]
        public float Padding { get; set; } = 8f;

        public override void OnRender(Draw2D renderer, Font? font)
        {
            if (ShowBody && BodyColor.W > 0f)
                renderer.DrawRect(Vector2.Zero, Size, BodyColor, null, BlendMode.Alpha);

            base.OnRender(renderer, font);

            bool gameChrome = OwnerUI != null && OwnerUI.UseGameChrome;
            Font? drawFont = gameChrome
                ? (GameUI.GetActiveFont(OwnerUI) ?? font ?? GameUI.NarrationFont)
                : (font ?? GameUI.CurrentFont ?? GameUI.GetActiveFont(OwnerUI) ?? GameUI.NarrationFont);

            if (drawFont == null || string.IsNullOrEmpty(Text))
                return;

            Vector2 textSize = drawFont.MeasureString(Text, TextScale);
            float pad = MathHelper.Clamp(Padding, 0f, Size.X * 0.5f);
            float x;
            if (HorizontalAlignment == UIAlignment.Center)
                x = (Size.X - textSize.X) * 0.5f;
            else if (HorizontalAlignment == UIAlignment.Right)
                x = Size.X - textSize.X - pad;
            else
                x = pad;

            float y = (Size.Y - drawFont.Height * TextScale) * 0.5f + drawFont.Ascent * TextScale;
            drawFont.DrawString(renderer, Text, new Vector2(x, y), TextScale, TextColor);
        }
    }
}
