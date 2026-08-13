using OpenTK.Mathematics;
using Virtual3D.Draw;
using System.Collections.Generic;

namespace Virtual3D.UI
{
    public class IToolBar : UIControl
    {
        private Vector4? _backgroundColor;
        public Vector4 BackgroundColor
        {
            get => _backgroundColor ?? GameUI.CurrentTheme.ToolBarBgColorTop;
            set => _backgroundColor = value;
        }
        public float PaddingLeft { get; set; } = 5f;
        public float PaddingRight { get; set; } = 5f;
        public float PaddingTop { get; set; } = 5f;
        public float Interval { get; set; } = 8f;
        public bool AutoSizeTools { get; set; } = true;

        public override Vector2 DefaultSize => new Vector2(200, 30);

        public IToolBar()
        {
            CanBeEdited = true;
            Size = new Vector2(100, 38); 
            BackgroundColor = Vector4.Zero; // Don't overwrite gradient
        }

        public void AddTool(UIControl control)
        {
            AddChild(control);
            LayoutTools();
        }

        /// <summary>Rebuild left/center/right tool packing. Call after a child changes preferred size.</summary>
        public void Relayout() => LayoutTools();

        public void AddFlexibleSpace()
        {
            AddChild(new UIControl { IsFlexible = true, IsVisible = false });
            LayoutTools();
        }

        protected override void OnResize(Vector2 oldSize, Vector2 newSize)
        {
            base.OnResize(oldSize, newSize);
            LayoutTools();
        }

        private Dictionary<UIControl, float> _toolOffsets = new Dictionary<UIControl, float>();

        public void SetToolVerticalOffset(UIControl tool, float offset)
        {
            _toolOffsets[tool] = offset;
            LayoutTools();
        }

        private void LayoutTools()
        {
            // Group children by anchor
            List<UIControl> leftGroup = new List<UIControl>();
            List<UIControl> centerGroup = new List<UIControl>();
            List<UIControl> rightGroup = new List<UIControl>();

            foreach (var child in Children)
            {
                if (child.HorizontalAnchor == UIAnchorX.Center) centerGroup.Add(child);
                else if (child.HorizontalAnchor == UIAnchorX.Right) rightGroup.Add(child);
                else leftGroup.Add(child);
            }

            // Layout Left
            float curX = PaddingLeft;
            float leftEnd = PaddingLeft;
            foreach (var child in leftGroup)
            {
                float offset = 0;
                _toolOffsets.TryGetValue(child, out offset);
                float childWidth = AutoSizeTools ? child.GetPreferredSize().X : child.Size.X;
                float y = (Size.Y - child.Size.Y) * 0.5f - offset;
                child.Position = new Vector2(curX, y);
                if (AutoSizeTools) child.Size = new Vector2(childWidth, child.Size.Y);
                leftEnd = curX + childWidth;
                curX += childWidth + Interval;
            }

            // Layout Right
            curX = Size.X - PaddingRight;
            float rightStart = Size.X - PaddingRight;
            for (int i = rightGroup.Count - 1; i >= 0; i--)
            {
                var child = rightGroup[i];
                float offset = 0;
                _toolOffsets.TryGetValue(child, out offset);
                float childWidth = AutoSizeTools ? child.GetPreferredSize().X : child.Size.X;
                float y = (Size.Y - child.Size.Y) * 0.5f - offset;
                curX -= childWidth;
                child.Position = new Vector2(curX, y);
                if (AutoSizeTools) child.Size = new Vector2(childWidth, child.Size.Y);
                rightStart = curX;
                curX -= Interval;
            }

            // Layout Center as a block, clamped so it never overlaps left/right tools.
            if (centerGroup.Count > 0)
            {
                float totalCenterWidth = centerGroup.Sum(c => AutoSizeTools ? c.GetPreferredSize().X : c.Size.X)
                    + (centerGroup.Count - 1) * Interval;
                float idealStart = (Size.X - totalCenterWidth) * 0.5f;
                float minStart = leftGroup.Count > 0 ? leftEnd + Interval : PaddingLeft;
                float maxStart = rightGroup.Count > 0
                    ? rightStart - Interval - totalCenterWidth
                    : Size.X - PaddingRight - totalCenterWidth;

                float startX = idealStart;
                if (maxStart < minStart)
                    startX = minStart; // Prefer clearing the left stack when space is tight
                else
                    startX = Math.Clamp(idealStart, minStart, maxStart);

                curX = startX;
                foreach (var child in centerGroup)
                {
                    float offset = 0;
                    _toolOffsets.TryGetValue(child, out offset);
                    float childWidth = AutoSizeTools ? child.GetPreferredSize().X : child.Size.X;
                    float y = (Size.Y - child.Size.Y) * 0.5f - offset;
                    child.Position = new Vector2(curX, y);
                    if (AutoSizeTools) child.Size = new Vector2(childWidth, child.Size.Y);
                    curX += childWidth + Interval;
                }
            }
        }

        public void AddSeparator(float width = 10f)
        {
            AddChild(new UIControl { Size = new Vector2(width, 1), IsVisible = false, IsEnabled = false });
            LayoutTools();
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            renderer.DrawRectGradientVertical(Vector2.Zero, Size, theme.ToolBarBgColorTop, theme.ToolBarBgColorBottom, null);
            renderer.DrawRect(new Vector2(0, Size.Y - 1), new Vector2(Size.X, 1), theme.ToolBarBorderColor, null);
            base.OnRender(renderer, font);
        }
    }
}
