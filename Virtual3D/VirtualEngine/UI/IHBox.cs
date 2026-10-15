using OpenTK.Mathematics;
using OpenTK.Windowing.Common;

using System.ComponentModel;

namespace Virtual3D.UI
{
    public enum HAlignment { Left, Center, Right }

    public class IHBox : UIControl, ILayoutContainer
    {
        private bool _layoutDirty = true;
        private bool _isPerformingLayout;
        private float _spacing = 5.0f;
        private Vector4 _padding = Vector4.Zero;
        private float _interval;
        private bool _autoSizeChildren = true;
        private bool _stretchLastChild;
        private HAlignment _horizontalAlignment = HAlignment.Left;
        private VAlignment _verticalAlignment = VAlignment.Top;

        public IHBox()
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
        public bool StretchLastChild
        {
            get => _stretchLastChild;
            set
            {
                if (_stretchLastChild == value) return;
                _stretchLastChild = value;
                FlagLayoutDirty();
            }
        }

        [ShowInEditor]
        [Category("Layout")]
        public HAlignment HorizontalAlignment
        {
            get => _horizontalAlignment;
            set
            {
                if (_horizontalAlignment == value) return;
                _horizontalAlignment = value;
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

        /// <summary>Force layout now and clear the dirty flag (safe to call from outside).</summary>
        public void RecalculateLayout()
        {
            PerformLayout();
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
                    float availableWidth = Size.X - Padding.X - Padding.Z - (Children.Count - 1) * Interval;
                    if (availableWidth < 0) availableWidth = 0;

                    float childWidth = availableWidth / Children.Count;
                    float currentX = Padding.X;

                    foreach (var child in Children)
                    {
                        child.Position = new Vector2(currentX, Padding.Y);
                        child.Size = new Vector2(childWidth, Size.Y - Padding.Y - Padding.W);
                        currentX += childWidth + Interval;
                    }
                }
                else
                {
                    if (StretchLastChild && Children.Count > 0)
                    {
                        float used = Padding.X + Padding.Z;
                        for (int i = 0; i < Children.Count - 1; i++)
                            used += Children[i].Size.X + Interval;

                        var lastChild = Children[Children.Count - 1];
                        float flexWidth = Math.Max(0f, Size.X - used);
                        lastChild.Size = new Vector2(flexWidth, lastChild.Size.Y);
                    }

                    float currentX = Padding.X;

                    if (HorizontalAlignment == HAlignment.Center || HorizontalAlignment == HAlignment.Right)
                    {
                        float totalChildrenWidth = 0;
                        foreach (var child in Children)
                            totalChildrenWidth += child.Size.X;
                        totalChildrenWidth += (Children.Count - 1) * Interval;
                        float slack = Size.X - Padding.X - Padding.Z - totalChildrenWidth;
                        currentX = Padding.X + (HorizontalAlignment == HAlignment.Center ? slack * 0.5f : slack);
                    }

                    foreach (var child in Children)
                    {
                        float y = Padding.Y;

                        // Handle Vertical Centering within HBox
                        if (VerticalAlignment == VAlignment.Center)
                        {
                            y = Padding.Y + (Size.Y - Padding.Y - Padding.W - child.Size.Y) / 2.0f;
                        }

                        child.Position = new Vector2(currentX, y);
                        currentX += child.Size.X + Interval;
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
