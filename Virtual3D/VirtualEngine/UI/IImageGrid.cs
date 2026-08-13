using Virtual3D.UI;
using Virtual3D.Draw;
using Font = Virtual3D.Draw.Font;
using Virtual3D.Input;
using OpenTK.Mathematics;
using System.Collections.Generic;
using System;

namespace Virtual3D.UI
{
    public class IImageGrid : UIControl
    {
        public List<Tex2D> Images { get; } = new List<Tex2D>();
        public int TileSize { get; set; } = 64;
        public int Padding { get; set; } = 8;
        public int SelectedIndex { get; set; } = -1;
        public Action<int>? OnSelected { get; set; }

        public override Vector2 Size
        {
            get => new Vector2(base.Size.X, Math.Max(base.Size.Y, GetContentHeight()));
            set => base.Size = value;
        }

        public override float GetContentHeight()
        {
            float width = base.Size.X;
            if (width <= 0) width = 1;
            int cols = (int)Math.Max(1, Math.Floor(width / (TileSize + Padding)));
            int rows = (int)Math.Ceiling((double)Images.Count / cols);
            return rows * (TileSize + Padding);
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            float x = 0;
            float y = 0;
            float width = Size.X;
            float height = GetContentHeight();

            // Calculate total possible grid slots
            int cols = (int)Math.Max(1, Math.Floor(width / (TileSize + Padding)));
            int rows = (int)Math.Max(1, Math.Ceiling((double)Images.Count / cols));
            int totalSlots = cols * rows;

            for (int i = 0; i < Math.Max(totalSlots, Images.Count); i++)
            {
                if (x + TileSize > width)
                {
                    x = 0;
                    y += TileSize + Padding;
                }

                // Don't render out of bounds
                if (y + TileSize > height) break;

                Vector2 pos = new Vector2(x + 5, y + 5);
                Vector2 size = new Vector2(TileSize, TileSize);

                // Highlight selection
                if (i == SelectedIndex)
                {
                    renderer.DrawRect(pos - new Vector2(2), size + new Vector2(4), new Vector4(1, 1, 0, 0.8f), null);
                }

                if (i < Images.Count)
                {
                    renderer.DrawRect(pos, size, Vector4.One, Images[i]);
                }
                else
                {
                    // Empty slot
                    renderer.DrawRectOutline(pos, size, new Vector4(1, 1, 1, 0.15f), 1.0f);
                }

                x += TileSize + Padding;
            }
        }

        public override void OnMouseDown(OpenTK.Windowing.GraphicsLibraryFramework.MouseButton button)
        {
            base.OnMouseDown(button);
            if (button == OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left)
            {
                Vector2 mousePos = LocalMouseHit;
                
                float x = 0;
                float y = 0;
                float width = Size.X;

                for (int i = 0; i < Images.Count; i++)
                {
                    if (x + TileSize > width)
                    {
                        x = 0;
                        y += TileSize + Padding;
                    }

                    Vector2 pos = new Vector2(x + 5, y + 5);
                    if (mousePos.X >= pos.X && mousePos.X <= pos.X + TileSize &&
                        mousePos.Y >= pos.Y && mousePos.Y <= pos.Y + TileSize)
                    {
                        SelectedIndex = i;
                        OnSelected?.Invoke(i);
                        return;
                    }

                    x += TileSize + Padding;
                }
            }
        }
    }
}
