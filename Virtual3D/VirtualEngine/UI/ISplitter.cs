using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Draw;
using System;

namespace Virtual3D.UI
{
    public enum SplitterOrientation
    {
        Horizontal,
        Vertical
    }

    public class ISplitter : UIControl
    {
        public bool IsSplitterDragging => _isDragging;

        /// <summary>
        /// True while any dock splitter is being dragged. SceneView uses this to defer
        /// Vulkan RT rebuilds and stretch-blit the last frame instead.
        /// </summary>
        public static bool AnyDragging { get; private set; }

        /// <summary>
        /// True while a programmatic dock height animation runs (bottom strip pin/unpin).
        /// SceneView treats this like <see cref="AnyDragging"/>.
        /// </summary>
        public static bool LayoutAnimating { get; set; }

        public float MinChildSize { get; set; } = 80f;

        /// <summary>
        /// When set, Control2 is locked to this pixel height (tab-strip auto-hide) and the
        /// grip is hidden. Null restores normal SplitPoint layout.
        /// </summary>
        public float? Control2FixedHeight
        {
            get => _control2FixedHeight;
            set
            {
                if (_control2FixedHeight == value) return;
                _control2FixedHeight = value;
                RecalculateLayout();
            }
        }
        private float? _control2FixedHeight;

        private float PaneThickness => _control2FixedHeight.HasValue ? 0f : _paneSize;

        private UIControl? _control1;
        private UIControl? _control2;
        private float _splitPoint = 0.5f;
        private float _paneSize = 6;
        private bool _isDragging = false;
        private float _dragOffset = 0; // Local offset within the splitter to the pane start
        private SplitterOrientation _orientation = SplitterOrientation.Horizontal;
        private bool _isPaneHovered = false;
        
        public bool KeepSplitPointFixed { get; set; } = false;

        private WindowDockManager? FindDockManager()
        {
            UIControl? curr = Parent;
            while (curr != null)
            {
                if (curr is WindowDockManager d)
                    return d;
                curr = curr.Parent;
            }
            return null;
        }

        public override Vector2 Size 
        { 
            get => base.Size; 
            set 
            { 
                Vector2 oldSize = base.Size;
                if (oldSize == value) return;

                if (KeepSplitPointFixed)
                {
                    float oldTotal = (Orientation == SplitterOrientation.Horizontal) ? oldSize.X : oldSize.Y;
                    float newTotal = (Orientation == SplitterOrientation.Horizontal) ? value.X : value.Y;
                    if (newTotal > 0.001f)
                    {
                        // Growing from a zero/unknown size must keep the ratio — otherwise
                        // oldAbsolute becomes 0 and the pane collapses on first real layout.
                        if (oldTotal > 0.001f)
                        {
                            float oldAbsolute = _splitPoint * oldTotal;
                            base.Size = value;
                            _splitPoint = MathHelper.Clamp(oldAbsolute / newTotal, 0.0f, 1.0f);
                        }
                        else
                        {
                            base.Size = value;
                        }
                    }
                    else
                    {
                        base.Size = value;
                    }
                }
                else
                {
                    base.Size = value;
                }
                RecalculateLayout(); 
            } 
        }

        public SplitterOrientation Orientation 
        { 
            get => _orientation; 
            set { _orientation = value; RecalculateLayout(); } 
        }

        public float SplitPoint 
        { 
            get => _splitPoint; 
            set 
            { 
                if (value > 1.0f)
                {
                    float total = (Orientation == SplitterOrientation.Horizontal) ? Size.X : Size.Y;
                    if (total > 0.001f)
                        _splitPoint = MathHelper.Clamp(value / total, 0.0f, 1.0f);
                    else
                        _splitPoint = 0.5f;
                }
                else
                {
                    _splitPoint = MathHelper.Clamp(value, 0.0f, 1.0f);
                }
                RecalculateLayout(); 
            } 
        }

        public UIControl? Control1 
        { 
            get => _control1; 
            set 
            { 
                if (_control1 != null) RemoveChild(_control1);
                _control1 = value; 
                if (_control1 != null) AddChild(_control1);
                RecalculateLayout(); 
            } 
        }

        public UIControl? Control2 
        { 
            get => _control2; 
            set 
            { 
                if (_control2 != null) RemoveChild(_control2);
                _control2 = value; 
                if (_control2 != null) AddChild(_control2);
                RecalculateLayout(); 
            } 
        }

        private Vector4? _paneColor;
        public Vector4 PaneColor
        {
            get => _paneColor ?? GameUI.CurrentTheme.SplitterColor;
            set => _paneColor = value;
        }

        private Vector4? _paneHoverColor;
        public Vector4 PaneHoverColor
        {
            get => _paneHoverColor ?? GameUI.CurrentTheme.SplitterHoverColor;
            set => _paneHoverColor = value;
        }

        public ISplitter()
        {
            // Initial size should be zero to avoid incorrect proportional calculation 
            // during the very first layout pass.
            Size = Vector2.Zero;
        }

        protected override void OnResize(Vector2 oldSize, Vector2 newSize)
        {
            base.OnResize(oldSize, newSize);
            RecalculateLayout();
        }

        public void RecalculateLayout()
        {
            float minSplit = MinChildSize;
            float totalSize = (Orientation == SplitterOrientation.Horizontal) ? Size.X : Size.Y;
            float pane = PaneThickness;
            float absoluteSplit = _splitPoint * totalSize;

            if (Orientation == SplitterOrientation.Vertical && _control2FixedHeight is float fixedH)
            {
                float h2 = Math.Clamp(fixedH, 0f, Math.Max(0f, Size.Y));
                float h1 = Math.Max(0f, Size.Y - h2);
                if (_control1 != null)
                {
                    _control1.Position = Vector2.Zero;
                    _control1.Size = new Vector2(Size.X, h1);
                    _control1.IsVisible = h1 > 0.5f;
                }
                if (_control2 != null)
                {
                    _control2.Position = new Vector2(0f, h1);
                    _control2.Size = new Vector2(Size.X, h2);
                    _control2.IsVisible = h2 > 0.5f;
                }
                return;
            }

            if (Orientation == SplitterOrientation.Horizontal)
            {
                // Only clamp if we have enough size to enforce constraints comfortably
                if (Size.X > minSplit + pane + minSplit)
                {
                    float maxSplit = Math.Max(minSplit, Size.X - minSplit - pane);
                    absoluteSplit = MathHelper.Clamp(absoluteSplit, minSplit, maxSplit);
                }

                // Support collapsing (splitpoint at 0 or 1)
                if (_splitPoint < 0.01f) absoluteSplit = 0;
                else if (_splitPoint > 0.99f) absoluteSplit = Size.X - pane;

                if (_control1 != null)
                {
                    _control1.Position = Vector2.Zero;
                    _control1.Size = new Vector2(absoluteSplit, Size.Y);
                    _control1.IsVisible = absoluteSplit > 0;
                }
                if (_control2 != null)
                {
                    _control2.Position = new Vector2(absoluteSplit + pane, 0);
                    _control2.Size = new Vector2(Size.X - absoluteSplit - pane, Size.Y);
                    _control2.IsVisible = (Size.X - absoluteSplit - pane) > 0;
                }
            }
            else
            {
                // Only clamp if we have enough size to enforce constraints comfortably
                if (Size.Y > minSplit + pane + minSplit)
                {
                    float maxSplit = Math.Max(minSplit, Size.Y - minSplit - pane);
                    absoluteSplit = MathHelper.Clamp(absoluteSplit, minSplit, maxSplit);
                }

                // Support collapsing (splitpoint at 0 or 1)
                if (_splitPoint < 0.01f) absoluteSplit = 0;
                else if (_splitPoint > 0.99f) absoluteSplit = Size.Y - pane;

                if (_control1 != null)
                {
                    _control1.Position = Vector2.Zero;
                    _control1.Size = new Vector2(Size.X, absoluteSplit);
                    _control1.IsVisible = absoluteSplit > 0;
                }
                if (_control2 != null)
                {
                    _control2.Position = new Vector2(0, absoluteSplit + pane);
                    _control2.Size = new Vector2(Size.X, Size.Y - absoluteSplit - pane);
                    _control2.IsVisible = (Size.Y - absoluteSplit - pane) > 0;
                }
            }
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            if (_control2FixedHeight.HasValue)
            {
                base.OnRender(renderer, font);
                return;
            }

            // Draw Pane
            Vector2 panePos;
            Vector2 paneSize;
            float totalSize = (Orientation == SplitterOrientation.Horizontal) ? Size.X : Size.Y;
            float minSplit = MinChildSize;
            float absoluteSplit = _splitPoint * totalSize;
            if (Orientation == SplitterOrientation.Horizontal)
            {
                if (Size.X > minSplit + _paneSize + minSplit)
                {
                    float maxSplit = Math.Max(minSplit, Size.X - minSplit - _paneSize);
                    absoluteSplit = MathHelper.Clamp(absoluteSplit, minSplit, maxSplit);
                }
                if (_splitPoint < 0.01f) absoluteSplit = 0;
                else if (_splitPoint > 0.99f) absoluteSplit = Size.X - _paneSize;

                panePos = new Vector2(absoluteSplit, 0);
                paneSize = new Vector2(_paneSize, Size.Y);
            }
            else
            {
                if (Size.Y > minSplit + _paneSize + minSplit)
                {
                    float maxSplit = Math.Max(minSplit, Size.Y - minSplit - _paneSize);
                    absoluteSplit = MathHelper.Clamp(absoluteSplit, minSplit, maxSplit);
                }
                if (_splitPoint < 0.01f) absoluteSplit = 0;
                else if (_splitPoint > 0.99f) absoluteSplit = Size.Y - _paneSize;

                panePos = new Vector2(0, absoluteSplit);
                paneSize = new Vector2(Size.X, _paneSize);
            }

            bool isPaneHovered = _isPaneHovered;
            if (GameUI.CurrentTheme.FlatChrome)
            {
                renderer.DrawRect(panePos, paneSize, PaneColor, null);
                if (isPaneHovered || _isDragging)
                {
                    Vector2 linePos = Orientation == SplitterOrientation.Horizontal
                        ? new Vector2(panePos.X + paneSize.X * 0.5f - 1f, panePos.Y)
                        : new Vector2(panePos.X, panePos.Y + paneSize.Y * 0.5f - 1f);
                    Vector2 lineSize = Orientation == SplitterOrientation.Horizontal
                        ? new Vector2(2f, paneSize.Y)
                        : new Vector2(paneSize.X, 2f);
                    renderer.DrawRect(linePos, lineSize, PaneHoverColor, null);
                }
                base.OnRender(renderer, font);
                return;
            }
            renderer.DrawRect(panePos, paneSize, (isPaneHovered || _isDragging) ? PaneHoverColor : PaneColor, null);

            // Draw Grip Dots
            Vector4 dotCol = (isPaneHovered || _isDragging) ? Vector4.One : new Vector4(0.5f, 0.5f, 0.5f, 1.0f);
            if (Orientation == SplitterOrientation.Horizontal)
            {
                float midY = panePos.Y + paneSize.Y * 0.5f;
                for (int i = -2; i <= 2; i++)
                    renderer.DrawRect(new Vector2(panePos.X + 2, midY + i * 8), new Vector2(2, 2), dotCol, null);
            }
            else
            {
                float midX = panePos.X + paneSize.X * 0.5f;
                for (int i = -2; i <= 2; i++)
                    renderer.DrawRect(new Vector2(midX + i * 8, panePos.Y + 2), new Vector2(2, 2), dotCol, null);
            }

            base.OnRender(renderer, font);
        }

        private bool IsMouseOverPane()
        {
            Vector2 mousePos = LocalMouseHit; // Use local hit test result
            // Slop area for easier clicking
            const float slop = 2.0f;
            float totalSize = (Orientation == SplitterOrientation.Horizontal) ? Size.X : Size.Y;
            float minSplit = MinChildSize;
            float absoluteSplit = _splitPoint * totalSize;
            if (Orientation == SplitterOrientation.Horizontal)
            {
                if (Size.X > minSplit + _paneSize + minSplit)
                {
                    float maxSplit = Math.Max(minSplit, Size.X - minSplit - _paneSize);
                    absoluteSplit = MathHelper.Clamp(absoluteSplit, minSplit, maxSplit);
                }
                if (_splitPoint < 0.01f) absoluteSplit = 0;
                else if (_splitPoint > 0.99f) absoluteSplit = Size.X - _paneSize;

                return mousePos.X >= absoluteSplit - slop && mousePos.X <= absoluteSplit + _paneSize + slop &&
                       mousePos.Y >= 0 && mousePos.Y <= Size.Y;
            }
            else
            {
                if (Size.Y > minSplit + _paneSize + minSplit)
                {
                    float maxSplit = Math.Max(minSplit, Size.Y - minSplit - _paneSize);
                    absoluteSplit = MathHelper.Clamp(absoluteSplit, minSplit, maxSplit);
                }
                if (_splitPoint < 0.01f) absoluteSplit = 0;
                else if (_splitPoint > 0.99f) absoluteSplit = Size.Y - _paneSize;

                return mousePos.X >= 0 && mousePos.X <= Size.X &&
                       mousePos.Y >= absoluteSplit - slop && mousePos.Y <= absoluteSplit + _paneSize + slop;
            }
        }

        public override void OnMouseDown(MouseButton button)
        {
            if (_control2FixedHeight.HasValue)
            {
                base.OnMouseDown(button);
                return;
            }

            if (button == MouseButton.Left && IsMouseOverPane())
            {
                if (Input.GameInput.IsDoubleClicked((int)MouseButton.Left))
                {
                    SplitPoint = 0.5f;
                    _isDragging = false;
                    AnyDragging = false;
                    return;
                }

                _isDragging = true;
                AnyDragging = true;
                Vector2 mousePos = LocalMouseHit;
                float totalSize = (Orientation == SplitterOrientation.Horizontal) ? Size.X : Size.Y;
                float minSplit = MinChildSize;
                float absoluteSplit = _splitPoint * totalSize;

                // Support collapsing without clamping in drag start offset calculations
                if (_splitPoint < 0.01f)
                {
                    absoluteSplit = 0;
                }
                else if (_splitPoint > 0.99f)
                {
                    absoluteSplit = totalSize - _paneSize;
                }
                else
                {
                    if (Orientation == SplitterOrientation.Horizontal)
                    {
                        if (Size.X > minSplit + _paneSize + minSplit)
                        {
                            float maxSplit = Math.Max(minSplit, Size.X - minSplit - _paneSize);
                            absoluteSplit = MathHelper.Clamp(absoluteSplit, minSplit, maxSplit);
                        }
                    }
                    else
                    {
                        if (Size.Y > minSplit + _paneSize + minSplit)
                        {
                            float maxSplit = Math.Max(minSplit, Size.Y - minSplit - _paneSize);
                            absoluteSplit = MathHelper.Clamp(absoluteSplit, minSplit, maxSplit);
                        }
                    }
                }

                _dragOffset = (Orientation == SplitterOrientation.Horizontal) 
                    ? (mousePos.X - absoluteSplit) 
                    : (mousePos.Y - absoluteSplit);
            }
            base.OnMouseDown(button);
        }

        public override void OnMouseMove(Vector2 position)
        {
            if (_isDragging)
            {
                Vector2 localPos = LocalMouseHit;
                float totalSize = (Orientation == SplitterOrientation.Horizontal) ? Size.X : Size.Y;
                
                if (totalSize > 0.001f)
                {
                    float minVal = MinChildSize;
                    float maxVal = Math.Max(minVal, totalSize - _paneSize - MinChildSize);
                    
                    float targetSplit = (Orientation == SplitterOrientation.Horizontal) 
                        ? (localPos.X - _dragOffset) 
                        : (localPos.Y - _dragOffset);

                    float clampedSplit = MathHelper.Clamp(targetSplit, minVal, maxVal);
                    _splitPoint = clampedSplit / totalSize;
                    RecalculateLayout();
                }
            }
            base.OnMouseMove(position);
        }

        public override void OnMouseUp(MouseButton button)
        {
            if (button == MouseButton.Left)
            {
                _isDragging = false;
                AnyDragging = false;
            }
            base.OnMouseUp(button);
        }

        public override bool ProcessInput(bool inputConsumed = false)
        {
            if (!IsVisible || !IsEnabled) return false;

            // Update local hit testing with current frame data
            bool isInside = UpdateLocalMouseHit();

            if (_control2FixedHeight.HasValue)
                return base.ProcessInput(inputConsumed);

            // If already dragging, handle it immediately
            if (_isDragging)
            {
                CursorKind = Orientation == SplitterOrientation.Horizontal
                    ? UICursorKind.SizeWestEast
                    : UICursorKind.SizeNorthSouth;
                OnMouseMove(Input.GameInput.MousePosition);
                if (Input.GameInput.IsButtonReleased((int)MouseButton.Left))
                {
                    OnMouseUp(MouseButton.Left);
                    if (GameUI.MouseLockedControl == this) GameUI.MouseLockedControl = null;
                    CursorKind = null;
                    FindDockManager()?.FlagLayoutDirty();
                }
                return true;
            }

            // Grip hover consumes the whole subtree. If another control already owns the
            // mouse (scrollbar, slider), or a palette/content drag is in progress, that
            // would drop mouse-up and leave the drag unhandled.
            if ((GameUI.MouseLockedControl != null && GameUI.MouseLockedControl != this)
                || (GameUI.DragData != null && GameUI.DragData is not IWindow))
            {
                _isPaneHovered = false;
                CursorKind = null;
                return base.ProcessInput(inputConsumed);
            }

            // High priority: check if we are over the pane.
            // If we are, we should get the click BEFORE children to prevent overlap issues
            bool overPane = !inputConsumed && isInside && IsMouseOverPane();
            
            if (overPane)
            {
                _isPaneHovered = true;
                CursorKind = Orientation == SplitterOrientation.Horizontal
                    ? UICursorKind.SizeWestEast
                    : UICursorKind.SizeNorthSouth;
                GameUI.HoveredControl = this;

                if (Input.GameInput.IsButtonPressed((int)MouseButton.Left))
                {
                    if (GameUI.MouseLockedControl == null) GameUI.MouseLockedControl = this;
                    OnMouseDown(MouseButton.Left);
                    return true; 
                }
                
                // Still handle hover highlight even if not clicking
                if (!_isHovered)
                {
                    _isHovered = true;
                    OnMouseEnter();
                }
                OnMouseMove(Input.GameInput.MousePosition);
                return true; // Consume input so children don't get hovered under the pane slop
            }
            else
            {
                _isPaneHovered = false;
                CursorKind = null;
            }

            return base.ProcessInput(inputConsumed);
        }

        public override void ResetInteractionState()
        {
            base.ResetInteractionState();
            _isDragging = false;
            AnyDragging = false;
            _isPaneHovered = false;
        }
    }
}
