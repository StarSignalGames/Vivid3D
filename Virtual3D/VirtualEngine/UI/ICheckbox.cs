using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Draw;
using System;
using System.ComponentModel;

namespace Virtual3D.UI
{
    public class ICheckbox : UIControl
    {
        public override Vector2 DefaultSize => new Vector2(24, 24);

        public ICheckbox() { CanBeEdited = true; }

        [ShowInEditor]
        [Category("State")]
        public bool IsChecked { get; set; }

        [Browsable(false)]
        public Action<bool>? OnValueChanged { get; set; }

        private float _checkT;
        private float _hoverT;

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);
            float dt = Math.Max(0.0001f, (float)args.Time);
            _checkT = UIAnim.Approach(_checkT, IsChecked ? 1f : 0f, dt, UIAnim.Fast);
            _hoverT = UIAnim.Approach(_hoverT, _isHovered ? 1f : 0f, dt, UIAnim.Fast);
        }

        public override void OnMouseDown(MouseButton button)
        {
            base.OnMouseDown(button);
            if (button == MouseButton.Left)
            {
                IsChecked = !IsChecked;
                OnValueChanged?.Invoke(IsChecked);
            }
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;

            float boxSize = Math.Min(Size.Y, 16);
            float radius = theme.FlatChrome ? 4f : 3.5f;
            Vector2 boxPos = new Vector2(4, (Size.Y - boxSize) * 0.5f);
            Vector2 boxSizeVec = new Vector2(boxSize, boxSize);
            Vector4 accent = theme.TabActiveHeaderLineColor;

            if (theme.FlatChrome)
            {
                Vector4 fill = Vector4.Lerp(theme.CheckboxBgTopColor, accent, _checkT);
                renderer.DrawRoundedRect(boxPos, boxSizeVec, fill, radius, BlendMode.Solid);
                Vector4 border = Vector4.Lerp(theme.CheckboxBorderColor, accent, Math.Max(_hoverT, _checkT));
                renderer.DrawRoundedRectOutline(boxPos, boxSizeVec, border, radius, 1.0f, BlendMode.Solid);
                if (_checkT > 0.02f)
                {
                    Vector4 check = theme.CheckboxCheckColor;
                    DrawCheckmark(renderer, boxPos, boxSize, new Vector4(check.X, check.Y, check.Z, check.W * _checkT));
                }
            }
            else
            {
                Vector4 border = _isHovered || IsChecked
                    ? Vector4.Lerp(theme.CheckboxBorderColor, theme.CheckboxHoverBorderColor, _isHovered ? 1f : 0.65f)
                    : theme.CheckboxBorderColor;

                if (IsChecked)
                {
                    Vector4 checkedTop = Vector4.Lerp(theme.CheckboxCheckedTopColor, accent * new Vector4(0.72f, 0.72f, 0.72f, 1f) + new Vector4(0.08f, 0.08f, 0.10f, 0f), 0.75f);
                    Vector4 checkedBottom = Vector4.Lerp(theme.CheckboxCheckedBottomColor, accent * new Vector4(0.52f, 0.52f, 0.52f, 1f) + new Vector4(0.04f, 0.04f, 0.06f, 0f), 0.75f);
                    renderer.DrawRoundedRectGradientVertical(
                        boxPos,
                        boxSizeVec,
                        checkedTop,
                        checkedBottom,
                        radius,
                        BlendMode.Solid);
                }
                else
                {
                    renderer.DrawRoundedRectGradientVertical(
                        boxPos,
                        boxSizeVec,
                        theme.CheckboxBgTopColor,
                        theme.CheckboxBgBottomColor,
                        radius,
                        BlendMode.Solid);
                }

                renderer.DrawRoundedRectOutline(boxPos, boxSizeVec, border, radius, 1.0f, BlendMode.Solid);
                renderer.DrawRect(boxPos + new Vector2(1, 1), new Vector2(boxSize - 2, 1), new Vector4(1f, 1f, 1f, IsChecked ? 0.10f : 0.06f), null, BlendMode.Alpha);

                if (IsChecked)
                    DrawCheckmark(renderer, boxPos, boxSize, theme.CheckboxCheckColor);
            }

            Font? drawFont = theme?.Font ?? font;
            if (drawFont != null && !string.IsNullOrEmpty(Text))
            {
                float x = boxPos.X + boxSize + 10;
                float y = (Size.Y - drawFont.Height * TextScale) * 0.5f + drawFont.Ascent * TextScale;
                // Labels sit on chrome / panel backgrounds — use TextColor (not ButtonTextColor,
                // which is often dark for light button faces and disappears on dark panels).
                Vector4 labelColor = TextColor;
                if (theme != null && TextColor == Vector4.One)
                    labelColor = theme.TextColor;
                drawFont.DrawString(renderer, Text, new Vector2(x, y), TextScale, labelColor);
            }
        }

        private static void DrawCheckmark(Draw2D renderer, Vector2 boxPos, float boxSize, Vector4 color)
        {
            float cx = boxPos.X + boxSize * 0.5f;
            float cy = boxPos.Y + boxSize * 0.5f;
            Vector2 p1 = new Vector2(cx - boxSize * 0.22f, cy + boxSize * 0.02f);
            Vector2 p2 = new Vector2(cx - boxSize * 0.04f, cy + boxSize * 0.24f);
            Vector2 p3 = new Vector2(cx + boxSize * 0.26f, cy - boxSize * 0.18f);
            renderer.DrawLine(p1, p2, color, 2.0f);
            renderer.DrawLine(p2, p3, color, 2.0f);
        }
    }
}
