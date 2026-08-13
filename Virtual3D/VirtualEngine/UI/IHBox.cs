using OpenTK.Mathematics;
using OpenTK.Windowing.Common;

using System.ComponentModel;

namespace Virtual3D.UI
{
    public enum HAlignment { Left, Center }

    public class IHBox : UIControl
    {
        public IHBox()
        {
            CanBeEdited = true;
            AcceptsChildren = true;
        }

        [ShowInEditor]
        [Category("Layout")]
        public float Spacing { get; set; } = 5.0f;

        [ShowInEditor]
        [Category("Layout")]
        [Description("Left, Top, Right, Bottom padding.")]
        public Vector4 Padding { get; set; } = Vector4.Zero;

        [ShowInEditor]
        [Category("Layout")]
        public float Interval { get; set; } = 0.0f;

        [ShowInEditor]
        [Category("Layout")]
        public bool AutoSizeChildren { get; set; } = true;

        [ShowInEditor]
        [Category("Layout")]
        public bool StretchLastChild { get; set; }

        [ShowInEditor]
        [Category("Layout")]
        public HAlignment HorizontalAlignment { get; set; } = HAlignment.Left;

        [ShowInEditor]
        [Category("Layout")]
        public VAlignment VerticalAlignment { get; set; } = VAlignment.Top;

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);
            RecalculateLayout();
        }

        protected override void OnResize(Vector2 oldSize, Vector2 newSize)
        {
            base.OnResize(oldSize, newSize);
            RecalculateLayout();
        }

        public void RecalculateLayout()
        {
            if (Children.Count == 0) return;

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

                // Handle Horizontal Centering
                if (HorizontalAlignment == HAlignment.Center)
                {
                    float totalChildrenWidth = 0;
                    foreach (var child in Children)
                    {
                        totalChildrenWidth += child.Size.X;
                    }
                    totalChildrenWidth += (Children.Count - 1) * Interval;

                    currentX = Padding.X + (Size.X - Padding.X - Padding.Z - totalChildrenWidth) / 2.0f;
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
                    // Keep existing size except for width if we were supposed to fill? No, AutoSizeChildren = false means keep sizes.
                    currentX += child.Size.X + Interval;
                }
            }
        }
    }
}
