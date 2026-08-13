using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Draw;
using System;
using System.ComponentModel;

namespace Virtual3D.UI
{
    public class IListItem : UIControl
    {
        [ShowInEditor]
        [Category("Appearance")]
        public string Label { get; set; } = "";

        [ShowInEditor]
        [Category("State")]
        public bool IsSelected { get; set; }

        [Browsable(false)]
        public new object? Tag { get; set; }

        [Browsable(false)]
        public Action<IListItem>? OnSelected { get; set; }

        [Browsable(false)]
        public Action<IListItem>? OnDoubleClicked { get; set; }

        public IListItem()
        {
            Size = new Vector2(100, 28); // Slightly taller for more premium feel
            BackgroundColor = Vector4.Zero;
        }

        public override void OnMouseDown(MouseButton button)
        {
            base.OnMouseDown(button);
            if (button == MouseButton.Left)
            {
                OnSelected?.Invoke(this);
            }
        }

        public override void OnDoubleClick(MouseButton button)
        {
            base.OnDoubleClick(button);
            if (button == MouseButton.Left)
            {
                OnDoubleClicked?.Invoke(this);
            }
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            // Background & Interaction Highlighting
            // Using a more premium "Virtual3D" color palette
            Vector4 selectedCol = new Vector4(0.2f, 0.4f, 0.8f, 1.0f);
            Vector4 hoverCol = new Vector4(0.18f, 0.18f, 0.22f, 1.0f);
            Vector4 normalCol = new Vector4(0.1f, 0.1f, 0.12f, 1.0f);

            Vector4 bgCol = IsSelected ? selectedCol : (IsHovered ? hoverCol : normalCol);
            renderer.DrawRect(Vector2.Zero, Size, bgCol, null);

            // Selection bar on the left
            if (IsSelected)
            {
                renderer.DrawRect(Vector2.Zero, new Vector2(3, Size.Y), new Vector4(0.4f, 0.7f, 1.0f, 1.0f), null);
            }

            // Text
            Font? drawFont = font ?? GameUI.CurrentFont;
            if (drawFont != null)
            {
                float textScale = 0.8f;
                float textY = (Size.Y - drawFont.Height * textScale) * 0.5f + drawFont.Ascent * textScale;
                drawFont.DrawString(renderer, Label, new Vector2(10, textY), textScale, Vector4.One);
            }

            base.OnRender(renderer, font);
        }
    }
}
