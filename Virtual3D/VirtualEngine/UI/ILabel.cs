using OpenTK.Mathematics;
using Virtual3D.Draw;
using System.ComponentModel;

namespace Virtual3D.UI
{
    /// <summary>Read-only text label for editor and plugin UIs.</summary>
    public class ILabel : UIControl
    {
        [ShowInEditor]
        [Category("Appearance")]
        public bool Muted { get; set; }

        [ShowInEditor]
        [Category("Appearance")]
        public bool VerticalCenter { get; set; } = true;

        [ShowInEditor]
        [Category("Appearance")]
        public Vector2 TextOffset { get; set; } = Vector2.Zero;

        public ILabel()
        {
            CanBeEdited = false;
            TextScale = 0.82f;
        }

        public ILabel(string text) : this()
        {
            Text = text;
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            if (font != null && !string.IsNullOrEmpty(Text))
            {
                var theme = GameUI.CurrentTheme;
                Vector4 color = TextColor;
                if (color == Vector4.One)
                    color = Muted ? theme.TextColor * new Vector4(1f, 1f, 1f, 0.55f) : theme.TextColor;

                float y = TextOffset.Y;
                if (VerticalCenter)
                {
                    Vector2 textSize = font.MeasureString(Text, TextScale);
                    y = (Size.Y - textSize.Y) * 0.5f + font.Ascent * TextScale;
                }

                font.DrawString(renderer, Text, new Vector2(TextOffset.X, y), TextScale, color);
            }

            base.OnRender(renderer, font);
        }
    }
}
