using OpenTK.Mathematics;
using Virtual3D.Draw;
using System;
using System.Collections.Generic;

namespace Virtual3D.UI
{
    /// <summary>
    /// Grouped toolbar row with a quiet gray plate (Unity-style tool cluster).
    /// Separated from neighbors by <see cref="ToolDivider"/> hairlines.
    /// </summary>
    public class ToolCluster : UIControl
    {
        private readonly List<UIControl> _controls = new();

        public float Interval { get; set; } = 3f;
        public float PadX { get; set; } = 5f;
        public float PadY { get; set; } = 3f;
        public string? GroupName { get; set; }
        private bool _stackVertical;
        /// <summary>Stack controls in a column when the toolbar is docked to the left or right.</summary>
        public bool StackVertical
        {
            get => _stackVertical;
            set
            {
                if (_stackVertical == value)
                    return;
                _stackVertical = value;
                for (int i = 0; i < _controls.Count; i++)
                {
                    if (_controls[i] is EnumSelector enumSelector)
                        enumSelector.Compact = value;
                    else if (_controls[i] is ISelector selector)
                        selector.Compact = value;
                }
            }
        }
        public IReadOnlyList<UIControl> Controls => _controls;

        public ToolCluster()
        {
            AcceptsChildren = true;
            BackgroundColor = Vector4.Zero;
            ClipsContent = false;
            Size = new Vector2(0f, 28f);
        }

        public ToolCluster(string groupName) : this()
        {
            GroupName = groupName;
        }

        public void AddControl(UIControl control)
        {
            if (_controls.Contains(control))
                return;
            _controls.Add(control);
            AddChild(control);
            Relayout();
            (Parent as IToolBar)?.Relayout();
        }

        public override Vector2 GetPreferredSize()
        {
            float w = 0f, h = 0f;
            bool any = false;
            for (int i = 0; i < _controls.Count; i++)
            {
                var c = _controls[i];
                if (!c.IsVisible) continue;
                any = true;
                if (StackVertical)
                {
                    w = Math.Max(w, c.Size.X);
                    h += c.Size.Y + Interval;
                }
                else
                {
                    w += c.Size.X + (w > 0f ? Interval : 0f);
                    h = Math.Max(h, c.Size.Y);
                }
            }
            if (StackVertical && any)
                h = Math.Max(0f, h - Interval);
            h = Math.Max(h, StackVertical ? 0f : 24f);
            return new Vector2(w + PadX * 2f, h + PadY * 2f);
        }

        protected override void OnResize(Vector2 oldSize, Vector2 newSize)
        {
            base.OnResize(oldSize, newSize);
            Relayout();
        }

        public void Relayout()
        {
            Vector2 pref = GetPreferredSize();
            if (Size != pref)
            {
                Size = pref;
                return; // OnResize re-enters
            }

            if (StackVertical)
            {
                float y = PadY;
                float innerW = Size.X - PadX * 2f;
                foreach (var c in _controls)
                {
                    if (!c.IsVisible) continue;
                    c.Position = new Vector2(PadX + (innerW - c.Size.X) * 0.5f, y);
                    y += c.Size.Y + Interval;
                }
                return;
            }

            float x = PadX;
            float innerH = Size.Y - PadY * 2f;
            foreach (var c in _controls)
            {
                if (!c.IsVisible) continue;
                c.Position = new Vector2(x, PadY + (innerH - c.Size.Y) * 0.5f);
                x += c.Size.X + Interval;
            }
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            DrawPlate(renderer);
            base.OnRender(renderer, font);
        }

        private void DrawPlate(Draw2D renderer)
        {
            var theme = GameUI.CurrentTheme;
            float radius = Math.Max(4f, theme.ButtonCornerRadius - 1f);
            Vector4 top = theme.ControlGroupBgColorTop;
            Vector4 bottom = theme.ControlGroupBgColorBottom;
            Vector4 border = theme.ControlGroupBorderColor;

            // Soft shadow under the cluster
            renderer.DrawRoundedRect(new Vector2(0f, 1.25f), Size, new Vector4(0f, 0f, 0f, theme.IsLight ? 0.08f : 0.28f),
                radius, BlendMode.Alpha);
            renderer.DrawRoundedRectGradientVertical(Vector2.Zero, Size, top, bottom, radius, BlendMode.Alpha);
            renderer.DrawRoundedRectOutline(Vector2.Zero, Size, border, radius, 1f, BlendMode.Alpha);

            float hi = theme.ControlGroupTopHighlightOpacity;
            if (hi > 0.001f)
            {
                renderer.DrawLine(new Vector2(radius, 1f), new Vector2(Size.X - radius, 1f),
                    new Vector4(1f, 1f, 1f, hi), 1f);
            }
        }
    }

    /// <summary>Soft inset rule between toolbar clusters.</summary>
    public class ToolDivider : UIControl
    {
        public ToolDivider()
        {
            Size = new Vector2(10f, 22f);
            IsEnabled = false;
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            Vector4 line = theme.TabBarSeparatorColor;
            if (Size.Y <= 2f && Size.X > Size.Y)
            {
                renderer.DrawRect(new Vector2(4f, 0f), new Vector2(Math.Max(1f, Size.X - 8f), 1f), line, null);
                return;
            }

            float x = Size.X * 0.5f - 0.5f;
            float inset = Math.Max(3f, Size.Y * 0.18f);
            // Soft dual-tone hairline
            renderer.DrawRect(new Vector2(x - 0.5f, inset), new Vector2(1f, Size.Y - inset * 2f),
                new Vector4(0f, 0f, 0f, theme.IsLight ? 0.08f : 0.35f), null);
            renderer.DrawRect(new Vector2(x + 0.5f, inset), new Vector2(1f, Size.Y - inset * 2f),
                new Vector4(1f, 1f, 1f, theme.IsLight ? 0.35f : 0.06f), null);
        }
    }
}
