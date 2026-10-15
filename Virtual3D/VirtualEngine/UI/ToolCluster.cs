using OpenTK.Mathematics;
using Virtual3D.Draw;
using System;
using System.Collections.Generic;

namespace Virtual3D.UI
{
    /// <summary>
    /// Frameless row of toolbar controls. Sits flush on the toolbar (no plate, grip, or collapse);
    /// clusters are separated by <see cref="ToolDivider"/> hairlines.
    /// </summary>
    public class ToolCluster : UIControl
    {
        private readonly List<UIControl> _controls = new();

        public float Interval { get; set; } = 2f;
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
            return new Vector2(w, Math.Max(h, StackVertical ? 0f : 24f));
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
                float y = 0f;
                foreach (var c in _controls)
                {
                    if (!c.IsVisible) continue;
                    c.Position = new Vector2((Size.X - c.Size.X) * 0.5f, y);
                    y += c.Size.Y + Interval;
                }
                return;
            }

            float x = 0f;
            foreach (var c in _controls)
            {
                if (!c.IsVisible) continue;
                c.Position = new Vector2(x, (Size.Y - c.Size.Y) * 0.5f);
                x += c.Size.X + Interval;
            }
        }
    }

    /// <summary>1px vertical hairline between toolbar clusters.</summary>
    public class ToolDivider : UIControl
    {
        public ToolDivider()
        {
            Size = new Vector2(1f, 18f);
            IsEnabled = false;
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            if (Size.Y <= 2f && Size.X > Size.Y)
                renderer.DrawRect(new Vector2(4f, 0f), new Vector2(Math.Max(1f, Size.X - 8f), 1f), GameUI.CurrentTheme.TabBarSeparatorColor, null);
            else
                renderer.DrawRect(Vector2.Zero, Size, GameUI.CurrentTheme.TabBarSeparatorColor, null);
        }
    }
}
