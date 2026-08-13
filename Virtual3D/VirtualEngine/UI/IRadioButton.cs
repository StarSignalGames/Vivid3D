using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Draw;
using System;
using System.Linq;
using System.ComponentModel;

namespace Virtual3D.UI
{
    public class IRadioButton : UIControl
    {
        [ShowInEditor]
        [Category("State")]
        public string GroupName { get; set; } = "DefaultGroup";

        [ShowInEditor]
        [Category("State")]
        public bool IsChecked { get; set; } = false;

        [Browsable(false)]
        public Action<bool>? OnValueChanged { get; set; }

        public override Vector2 DefaultSize => new Vector2(20, 20);

        public IRadioButton()
        {
            Size = DefaultSize;
        }

        public override void OnMouseDown(MouseButton button)
        {
            base.OnMouseDown(button);
            if (button == MouseButton.Left && IsMouseOver())
            {
                if (!IsChecked)
                {
                    UpdateGroup();
                    IsChecked = true;
                    OnValueChanged?.Invoke(true);
                }
            }
        }

        private void UpdateGroup()
        {
            if (Parent == null) return;
            foreach (var child in Parent.Children.OfType<IRadioButton>())
            {
                if (child != this && child.GroupName == this.GroupName && child.IsChecked)
                {
                    child.IsChecked = false;
                    child.OnValueChanged?.Invoke(false);
                }
            }
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            base.OnRender(renderer, font);
            
            // local center (relative to Vector2.Zero)
            Vector2 center = Size * 0.5f;
            float radius = Math.Min(Size.X, Size.Y) * 0.5f;

            // Outer circle
            renderer.DrawCircleOutline(center, radius, Vector4.One, 1.5f);

            // Inner focus
            if (IsChecked)
            {
                renderer.DrawCircle(center, radius * 0.6f, new Vector4(0.2f, 0.6f, 1.0f, 1.0f));
            }
            else if (IsHovered)
            {
                renderer.DrawCircle(center, radius * 0.6f, new Vector4(1, 1, 1, 0.2f));
            }
        }
    }
}
