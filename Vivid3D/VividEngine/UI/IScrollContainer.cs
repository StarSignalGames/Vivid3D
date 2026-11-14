using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Vivid3D.Draw;
using Vivid3D.Input;
using System;
using System.Linq;

namespace Vivid3D.UI
{
    public class IScrollContainer : UIControl
    {
        private UIControl _content;
        public UIControl Content 
        { 
            get => _content;
            set
            {
                if (_content != value)
                {
                    if (_content != null) RemoveChild(_content);
                    _content = value;
                    if (_content != null)
                    {
                        // Do not enable ClipsContent on the content itself — that scissor
                        // travels with the scrolled content and permanently clips children
                        // below the initial view. The scroll container scissors the viewport.
                        AddChild(_content, false);
                    }
                    
                    if (Children.Cast<UIControl>().Contains(Scroller))
                    {
                        RemoveChild(Scroller);
                        AddChild(Scroller);
                    }
                    UpdateLayout();
                }
            }
        }

        public IVerticalScroller Scroller { get; private set; }
        public float ScrollSpeed { get; set; } = 20.0f;
        public bool AllowScrolling { get; set; } = true;
        public bool ForceDisableScrollbar { get; set; } = false;

        /// <summary>Fires after <see cref="UpdateLayout"/> has placed the content.</summary>
        public Action? AfterUpdateLayout { get; set; }

        /// <summary>Fires when the user moves the scrollbar, not when layout writes <see cref="IVerticalScroller.Value"/>.</summary>
        public Action? UserScrolled { get; set; }

        /// <summary>True while <see cref="UpdateLayout"/> is running from <see cref="OnRender"/>.</summary>
        internal bool InRenderLayout { get; private set; }

        public float ScrollbarGutterWidth =>
            Scroller.IsVisible ? IVerticalScroller.GutterWidth + IVerticalScroller.RightInset : 0f;

        /// <summary>Client width available for content, excluding the vertical scrollbar gutter.</summary>
        public float ContentViewportWidth => Math.Max(0f, Size.X - ScrollbarGutterWidth);

        /// <summary>
        /// Scroll so content local Y <paramref name="contentY"/> is visible in the viewport
        /// (preferably near the top third). <paramref name="contentY"/> is in content space.
        /// </summary>
        public void ScrollToContentY(float contentY, float rowHeight = 24f)
        {
            if (Content == null || ForceDisableScrollbar || !AllowScrolling)
                return;

            float contentHeight = Content.GetContentHeight();
            float viewHeight = Size.Y;
            if (contentHeight <= viewHeight + 0.5f)
            {
                Scroller.Value = 0f;
                UpdateContentPosition();
                return;
            }

            float maxScroll = contentHeight - viewHeight;
            float currentTop = Scroller.Value * maxScroll;
            float currentBottom = currentTop + viewHeight;
            float targetTop = contentY - viewHeight * 0.25f;
            float targetBottom = contentY + rowHeight;

            float newTop = currentTop;
            if (contentY < currentTop || targetBottom > currentBottom)
                newTop = Math.Clamp(targetTop, 0f, maxScroll);

            Scroller.Value = Math.Clamp(newTop / maxScroll, 0f, 1f);
            UpdateContentPosition();
        }

        public IScrollContainer()
        {
            AcceptsChildren = true;
            ClipsContent = true;
            Scroller = new IVerticalScroller
            {
                IsInternal = true,
                Size = new Vector2(IVerticalScroller.GutterWidth, 0),
                Value = 0.0f
            };
            Scroller.OnValueChanged = OnScroll;
            AddChild(Scroller);
        }

        public void SetContent(UIControl content)
        {
            Content = content;
        }

        /// <summary>
        /// Viewport height for parent layout (window / splitter). Scrolled content height
        /// lives on <see cref="Content"/> — using that here inflated parents when content
        /// was tall or when Content.Position.Y was negative from scrolling.
        /// </summary>
        public override float GetContentHeight() =>
            Size.Y > 0.5f ? Size.Y : (Content?.GetContentHeight() ?? base.GetContentHeight());

        private void OnScroll(float value)
        {
            UpdateContentPosition();
            UserScrolled?.Invoke();
        }

        private void UpdateContentPosition()
        {
            if (Content == null) return;

            float contentHeight = Content.GetContentHeight();
            float viewHeight = Size.Y;

            // Always pin X to 0. RemoveChild on UIControl bakes WorldPosition into local
            // Position; preserving X here made swapped content (e.g. settings categories)
            // walk further right on every SetContent.
            if (ForceDisableScrollbar || !AllowScrolling || contentHeight <= viewHeight)
            {
                Content.Position = new Vector2(0, 0);
            }
            else
            {
                float maxScroll = contentHeight - viewHeight;
                Content.Position = new Vector2(0, -Scroller.Value * maxScroll);
            }
        }

        public void UpdateLayout()
        {
            float gutter = (!ForceDisableScrollbar && AllowScrolling) ? IVerticalScroller.GutterWidth : 0f;
            Scroller.Position = new Vector2(Size.X - gutter - IVerticalScroller.RightInset, 2);
            Scroller.Size = new Vector2(gutter, Math.Max(0f, Size.Y - 4));

            if (Content != null)
            {
                float contentWidth = ContentViewportWidth;
                if (Math.Abs(Content.Size.X - contentWidth) > 0.5f)
                    Content.Size = new Vector2(contentWidth, Content.Size.Y);

                float contentHeight = Content.GetContentHeight();
                float viewHeight = Size.Y;
                
                if (!ForceDisableScrollbar && AllowScrolling && contentHeight > viewHeight + 0.5f)
                {
                    float ratio = viewHeight / contentHeight;
                    Scroller.ThumbSize = Math.Max(20, viewHeight * ratio);
                    Scroller.IsEnabled = true;
                    Scroller.IsVisible = true;
                }
                else
                {
                    Scroller.ThumbSize = viewHeight;
                    Scroller.IsEnabled = false; 
                    Scroller.IsVisible = false;
                    Scroller.Value = 0.0f;
                }
                
                UpdateContentPosition();
            }

            AfterUpdateLayout?.Invoke();
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
            UpdateLayout();
        }

        public override bool OnMouseWheel(Vector2 scroll)
        {
            base.OnMouseWheel(scroll);
            
            bool isShift = Vivid3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftShift) ||
                           Vivid3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.RightShift);
            if (isShift) return false;

            if (UIControl.MouseWheelConsumed) return false;

            if (!ForceDisableScrollbar && AllowScrolling && Content != null && Content.GetContentHeight() > Size.Y)
            {
                if (scroll != Vector2.Zero)
                {
                    UIControl.MouseWheelConsumed = true;
                    float contentHeight = Content.GetContentHeight();
                    float viewHeight = Size.Y;
                    float maxScroll = contentHeight - viewHeight;
                    
                    float scrollAmount = ScrollSpeed / maxScroll;
                    float newValue = Scroller.Value - (scroll.Y * scrollAmount);
                    
                    Scroller.Value = Math.Clamp(newValue, 0.0f, 1.0f);
                    Scroller.NotifyWheelActivity();
                    UpdateContentPosition();
                    UserScrolled?.Invoke();
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Opt in to the fast 2D GUI path for everything inside this scroller: a single CPU clip rectangle,
        /// translate-only (x,y) child transforms, culling of off-screen children, and no per-control clip/flush.
        /// </summary>
        public bool FastSection { get; set; }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            InRenderLayout = true;
            try
            {
                UpdateLayout();
            }
            finally
            {
                InRenderLayout = false;
            }

            if (BackgroundColor.W > 0)
                renderer.DrawRect(Vector2.Zero, Size, BackgroundColor, null);

            // Always scissor content to the viewport (not only when a scrollbar gutter exists).
            // Pixel-snap + flush matches SciFiScrollPanel so TDRotation parents clip stably.
            float clipW = Math.Max(1f, ContentViewportWidth);
            float clipH = Math.Max(1f, Size.Y);
            float clipX = 0f;
            float clipY = 0f;
            float snapX = MathF.Ceiling(clipX);
            float snapY = MathF.Ceiling(clipY);
            float snapR = MathF.Floor(clipX + clipW);
            float snapB = MathF.Floor(clipY + clipH);
            float snapW = Math.Max(1f, snapR - snapX);
            float snapH = Math.Max(1f, snapB - snapY);

            // Fast section (opt-in, see Draw2D.BeginFastSection): one CPU clip, translate-only children, off-screen
            // rows skipped, no forced flushes. Falls back to the exact legacy path when the scroller is rotated.
            bool fastSection = FastSection && FastGuiEnabled && Rotation == 0f && TDRotation == Vector3.Zero
                && renderer.BeginFastSection(new Vector2(snapX, snapY), new Vector2(snapW, snapH));
            if (fastSection)
            {
                try
                {
                    var fc = base.Children;
                    for (int i = 0; i < fc.Count; i++)
                    {
                        if (fc[i] is not UIControl child || !child.IsVisible || child == Scroller)
                            continue;
                        child.Render(renderer, font);
                    }
                }
                finally
                {
                    renderer.EndFastSection();
                }
                if (Scroller.IsVisible)
                    Scroller.Render(renderer, font);
                return;
            }

            renderer.Flush();
            renderer.PushScissor(new Vector2(snapX, snapY), new Vector2(snapW, snapH));
            renderer.Flush();
            try
            {
                var children = base.Children;
                for (int i = 0; i < children.Count; i++)
                {
                    if (children[i] is not UIControl child || !child.IsVisible || child == Scroller)
                        continue;
                    child.Render(renderer, font);
                }
            }
            finally
            {
                renderer.Flush();
                renderer.PopScissor();
                renderer.Flush();
            }

            if (Scroller.IsVisible)
                Scroller.Render(renderer, font);
        }
    }
}
