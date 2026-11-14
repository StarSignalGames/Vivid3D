using OpenTK.Mathematics;
using OpenTK.Windowing.Common;

using System.ComponentModel;

namespace Vivid3D.UI
{
    public enum VAlignment { Top, Center, Bottom }

    public class IVBox : UIControl, ILayoutContainer
    {
        private bool _layoutDirty = true;
        private bool _isPerformingLayout;
        private float _spacing = 5.0f;
        private Vector4 _padding = Vector4.Zero;
        private float _interval;
        private bool _autoSizeChildren = true;
        private bool _stretchWidth = true;
        private VAlignment _verticalAlignment = VAlignment.Top;
        private UIAlignment _horizontalAlignment = UIAlignment.Left;

        public IVBox()
        {
            CanBeEdited = true;
            AcceptsChildren = true;
        }

        public bool IsPerformingLayout => _isPerformingLayout;

        public void FlagLayoutDirty() => _layoutDirty = true;

        [ShowInEditor]
        [Category("Layout")]
        public float Spacing
        {
            get => _spacing;
            set
            {
                if (_spacing == value) return;
                _spacing = value;
                FlagLayoutDirty();
            }
        }

        public override Vector2 DefaultSize => new Vector2(100, 100);

        [ShowInEditor]
        [Category("Layout")]
        [Description("Left, Top, Right, Bottom padding.")]
        public Vector4 Padding
        {
            get => _padding;
            set
            {
                if (_padding == value) return;
                _padding = value;
                FlagLayoutDirty();
            }
        }

        [ShowInEditor]
        [Category("Layout")]
        public float Interval
        {
            get => _interval;
            set
            {
                if (_interval == value) return;
                _interval = value;
                FlagLayoutDirty();
            }
        }

        [ShowInEditor]
        [Category("Layout")]
        public bool AutoSizeChildren
        {
            get => _autoSizeChildren;
            set
            {
                if (_autoSizeChildren == value) return;
                _autoSizeChildren = value;
                FlagLayoutDirty();
            }
        }

        [ShowInEditor]
        [Category("Layout")]
        public bool StretchWidth
        {
            get => _stretchWidth;
            set
            {
                if (_stretchWidth == value) return;
                _stretchWidth = value;
                FlagLayoutDirty();
            }
        }

        [ShowInEditor]
        [Category("Layout")]
        public VAlignment VerticalAlignment
        {
            get => _verticalAlignment;
            set
            {
                if (_verticalAlignment == value) return;
                _verticalAlignment = value;
                FlagLayoutDirty();
            }
        }

        [ShowInEditor]
        [Category("Layout")]
        public UIAlignment HorizontalAlignment
        {
            get => _horizontalAlignment;
            set
            {
                if (_horizontalAlignment == value) return;
                _horizontalAlignment = value;
                FlagLayoutDirty();
            }
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);
            if (_layoutDirty)
                RecalculateLayout();
        }

        protected override void OnResize(Vector2 oldSize, Vector2 newSize)
        {
            base.OnResize(oldSize, newSize);
            RecalculateLayout();
        }

        public override float GetContentHeight()
        {
            if (AutoSizeChildren)
                return Size.Y;

            if (Children.Count == 0) return Padding.Y + Padding.W;

            float h = Padding.Y;
            var children = Children;
            for (int i = 0; i < children.Count; i++)
            {
                var child = children[i];
                if (child.IsVisible) h += child.Size.Y + Interval;
            }
            return h - Interval + Padding.W;
        }

        // Cheap layout-input signature so callers that re-measure every frame (e.g. property category sections)
        // can skip a full PerformLayout when nothing that feeds the layout changed.
        private int _sigCount = -1;
        private float _sigSumX, _sigSumY, _sigW, _sigH;

        private void ComputeSignature(out int n, out float sx, out float sy)
        {
            n = 0; sx = 0f; sy = 0f;
            var children = Children;
            for (int i = 0; i < children.Count; i++)
            {
                var c = children[i];
                if (!c.IsVisible) continue;
                n++;
                sx += c.Size.X;
                sy += c.Size.Y;
            }
        }

        /// <summary>Recalculates layout only if child count/sizes/visibility or this box's size changed since the last layout.</summary>
        public bool RecalculateLayoutIfChanged()
        {
            ComputeSignature(out int n, out float sx, out float sy);
            if (!_layoutDirty && n == _sigCount && sx == _sigSumX && sy == _sigSumY && Size.X == _sigW && Size.Y == _sigH)
                return false;
            RecalculateLayout();
            return true;
        }

        /// <summary>Force layout now and clear the dirty flag (safe to call from outside).</summary>
        public void RecalculateLayout()
        {
            PerformLayout();
            ComputeSignature(out _sigCount, out _sigSumX, out _sigSumY);
            _sigW = Size.X; _sigH = Size.Y;
            _layoutDirty = false;
        }

        private void PerformLayout()
        {
            if (Children.Count == 0) return;

            _isPerformingLayout = true;
            try
            {
                if (AutoSizeChildren)
                {
                    int visibleCount = 0;
                    var children = Children;
                    for (int i = 0; i < children.Count; i++)
                    {
                        if (children[i].IsVisible)
                            visibleCount++;
                    }
                    if (visibleCount == 0) return;

                    float availableHeight = Size.Y - Padding.Y - Padding.W - (visibleCount - 1) * Interval;
                    if (availableHeight < 0) availableHeight = 0;

                    float childHeight = availableHeight / visibleCount;
                    float currentY = Padding.Y;

                    for (int i = 0; i < children.Count; i++)
                    {
                        var child = children[i];
                        if (!child.IsVisible) continue;

                        child.Position = new Vector2(Padding.X, currentY);
                        float childWidth = StretchWidth ? (Size.X - Padding.X - Padding.Z) : child.Size.X;
                        child.Size = new Vector2(childWidth, childHeight);
                        currentY += childHeight + Interval;
                    }
                }
                else
                {
                    float currentY = Padding.Y;

                    // Handle Vertical Centering/Bottom (visible children only —
                    // IsVisible=false must not reserve layout space).
                    float totalChildrenHeight = 0;
                    int visibleCount = 0;
                    var children = Children;
                    for (int i = 0; i < children.Count; i++)
                    {
                        var child = children[i];
                        if (!child.IsVisible) continue;
                        totalChildrenHeight += child.Size.Y;
                        visibleCount++;
                    }
                    if (visibleCount > 0)
                        totalChildrenHeight += (visibleCount - 1) * Interval;

                    if (VerticalAlignment == VAlignment.Center)
                    {
                        currentY = Padding.Y + (Size.Y - Padding.Y - Padding.W - totalChildrenHeight) / 2.0f;
                    }
                    else if (VerticalAlignment == VAlignment.Bottom)
                    {
                        currentY = Size.Y - Padding.W - totalChildrenHeight;
                    }

                    for (int i = 0; i < children.Count; i++)
                    {
                        var child = children[i];
                        if (!child.IsVisible) continue;

                        float currentX = Padding.X;
                        if (HorizontalAlignment == UIAlignment.Center)
                            currentX = Padding.X + (Size.X - Padding.X - Padding.Z - child.Size.X) * 0.5f;
                        else if (HorizontalAlignment == UIAlignment.Right)
                            currentX = Size.X - Padding.Z - child.Size.X;

                        child.Position = new Vector2(currentX, currentY);
                        if (StretchWidth)
                            child.Size = new Vector2(Size.X - Padding.X - Padding.Z, child.Size.Y);

                        currentY += child.Size.Y + Interval;
                    }
                }
            }
            finally
            {
                _isPerformingLayout = false;
            }
        }
    }
}
