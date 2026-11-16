using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Vivid3D.Draw;
using Vivid3D.Input;
using System.Collections.Generic;
using System;
using Vivid3D.World; // Added for GameObject
using System.Linq; // Added for OfType<T>()
using Vivid3D.Core; // Added for GameManager
using System.ComponentModel;

namespace Vivid3D.UI
{
    public enum UIAnchorX { Left, Center, Right, Stretch }
    public enum UIAnchorY { Top, Middle, Bottom, Stretch }
    public enum UIAlignment { Left, Center, Right }

    /// <summary>The base class for every on-screen control, with position, size, visibility, rendering, and input handling.</summary>
    public class UIControl : Vivid3D.World.GameObject, IDisposable
    {
        public static bool MouseWheelConsumed { get; set; }

        // --- Transform (shadow GameObject so they appear under ShowInEditor filtering) ---
        [ShowInEditor]
        [Category("Transform")]
        [Description("Local position within the parent or canvas.")]
        public new Vector2 Position
        {
            get => base.Position;
            set
            {
                if (base.Position == value) return;
                base.Position = value;
                InvalidateWorldMatrix();
            }
        }

        [ShowInEditor]
        [Category("Transform")]
        [Description("Width and height of the control.")]
        public virtual Vector2 Size 
        { 
            get => _size; 
            set 
            {
                if (_size != value)
                {
                    Vector2 oldSize = _size;
                    _size = value;
                    OnResize(oldSize, _size);
                    OnResized?.Invoke(oldSize, _size);
                    InvalidateWorldMatrix();
                    NotifyParentLayoutDirty();
                }
            }
        }

        [ShowInEditor]
        [Category("Transform")]
        [Description("Local rotation in degrees.")]
        [Range(0.0f, 360.0f)]
        public new float Rotation
        {
            get => base.Rotation;
            set
            {
                if (base.Rotation == value) return;
                base.Rotation = value;
                InvalidateWorldMatrix();
            }
        }

        [ShowInEditor]
        [Category("Transform")]
        [Description("Local uniform scale.")]
        public new float Scale
        {
            get => base.Scale;
            set => base.Scale = value;
        }

        [HideInEditor]
        [Category("Transform")]
        [Description("Local direction offset in degrees.")]
        [Range(0.0f, 360.0f)]
        public new float Direction
        {
            get => base.Direction;
            set => base.Direction = value;
        }

        [ShowInEditor]
        [Category("Transform")]
        public UIAnchorX HorizontalAnchor { get; set; } = UIAnchorX.Left;

        [ShowInEditor]
        [Category("Transform")]
        public UIAnchorY VerticalAnchor { get; set; } = UIAnchorY.Top;

        /// <summary>
        /// When true, parent window layout will not override this control's Size
        /// (used by fill-to-parent editors that size themselves each frame).
        /// </summary>
        public bool ManagesOwnSize { get; set; }

        private Vector3 _tdRotation = Vector3.Zero;

        [ShowInEditor]
        [Category("Transform")]
        [Description("Optional 3D-style Euler rotation for the control (degrees).")]
        public Vector3 TDRotation
        {
            get => _tdRotation;
            set
            {
                if (_tdRotation == value) return;
                _tdRotation = value;
                InvalidateWorldMatrix();
            }
        }

        private Matrix4 _cachedWorldMatrix = Matrix4.Identity;
        private bool _worldMatrixDirty = true;
        private float _cachedPerspectiveDepth = -1f;

        // Position is now inherited from GameObject
        public override Vector2 WorldPosition
        {
            get => GetAbsolutePosition();
            set 
            {
                if (Parent == null) Position = value;
                else Position = value - Parent.GetChildBasePosition(this);
            }
        }
        
        private Vector2 _size;
        public Action<Vector2, Vector2>? OnResized;

        public virtual Vector2 DefaultSize => new Vector2(100, 100);
        public virtual Vector2 GetPreferredSize() => Size;

        private bool _isVisible = true;

        [ShowInEditor]
        [Category("State")]
        public bool IsVisible
        {
            get => _isVisible;
            set
            {
                if (_isVisible == value) return;
                _isVisible = value;
                NotifyParentLayoutDirty();
            }
        }

        [ShowInEditor]
        [Category("State")]
        public bool IsEnabled { get; set; } = true;

        /// <summary>
        /// True when this control and every UI ancestor is visible.
        /// Use to skip heavy OnUpdate work for tools that stay in the UI tree after Close.
        /// </summary>
        [Browsable(false)]
        public bool IsVisibleInHierarchy
        {
            get
            {
                for (UIControl? c = this; c != null; c = c.Parent as UIControl)
                {
                    if (!c.IsVisible)
                        return false;
                }
                return true;
            }
        }

        [Browsable(false)]
        public bool IsInternal { get; set; } = false;

        /// <summary>
        /// When true, this control is skipped for mouse hit-testing / ProcessInput
        /// (layout/visual only). Useful for empty layout boxes that would otherwise steal drops.
        /// </summary>
        [Browsable(false)]
        public bool IgnoresHitTest { get; set; } = false;

        /// <summary>
        /// Decorative layer (e.g. <c>IBlurBG</c>): never a drop parent, never accepts children,
        /// stays behind siblings on free-layout parents, and never consumes mouse hits
        /// (select it from the UI tree, or by clicking empty canvas where nothing else sits).
        /// </summary>
        [Browsable(false)]
        public virtual bool IsCosmeticBackdrop => false;

        /// <summary>
        /// When true, <see cref="IsCosmeticBackdrop"/> children are rendered after this
        /// control's <see cref="OnPreRender"/> and before <see cref="OnRender"/>, so they
        /// can capture the framebuffer without this control's chrome (outline, fill, …).
        /// </summary>
        protected virtual bool PreRendersBackdropChildren => false;

        /// <summary>
        /// Called after the local transform is pushed, before <see cref="OnRender"/>.
        /// Backdrop controls capture here; most controls leave this empty.
        /// </summary>
        public virtual void OnPreRender(Draw2D renderer, Font? font) { }

        /// <summary>
        /// Corner radius of the visible body (0 = rectangle). Must match what OnRender draws
        /// so <c>IBlurBG</c> Blur Parent Shape can clip to the real outline.
        /// </summary>
        [Browsable(false)]
        public virtual float VisualCornerRadius => 0f;

        /// <summary>
        /// Cosmetic backdrops never steal hover/click — the parent (window, etc.) stays the hit target.
        /// </summary>
        protected bool ShouldReceiveMouseHits()
        {
            if (IgnoresHitTest)
                return false;
            if (IsCosmeticBackdrop)
                return false;
            return true;
        }

        /// <summary>
        /// Keep backdrop layers first in the sibling list so later controls draw and
        /// receive input on top. Layout boxes own their own child order.
        /// </summary>
        private void EnsureCosmeticBackdropBehindSiblings()
        {
            if (Parent == null || Parent is IVBox || Parent is IHBox)
                return;

            var siblings = ((GameObject)Parent).Children;
            int idx = siblings.IndexOf(this);
            if (idx <= 0)
                return;

            siblings.RemoveAt(idx);
            siblings.Insert(0, this);
        }

        [Browsable(false)]
        public bool CanBeEdited { get; set; } = false;

        [Browsable(false)]
        public virtual bool AcceptsChildren { get; set; } = false;

        [ShowInEditor]
        [Category("Appearance")]
        public virtual string Text { get; set; } = "";

        [ShowInEditor]
        [Category("Appearance")]
        public Vector4 TextColor { get; set; } = Vector4.One;

        /// <summary>
        /// Optional per-character alpha multipliers (same length as <see cref="Text"/>).
        /// Used for fade-in FX; null means fully opaque.
        /// </summary>
        [Browsable(false)]
        public float[]? CharacterAlphas { get; set; }

        [ShowInEditor]
        [Category("Appearance")]
        [Range(0.1f, 4.0f)]
        public virtual float TextScale { get; set; } = 1.0f;

        [ShowInEditor]
        [Category("Appearance")]
        public string? Tooltip { get; set; }

        [Browsable(false)]
        public Tex2D? TooltipIcon { get; set; }

        [HideInEditor]
        [Category("Appearance")]
        public string? TooltipShortcut { get; set; }

        [ShowInEditor]
        [Category("Layout")]
        [Description("When true, layout containers may stretch this control to fill available space.")]
        public bool IsFlexible { get; set; } = false;

        [ShowInEditor]
        [Category("Appearance")]
        public Vector4 BackgroundColor { get; set; } = Vector4.Zero;

        [Browsable(false)]
        public Action<FrameEventArgs>? OnUpdateAction { get; set; }

        [Browsable(false)]
        public Action? OnClick { get; set; }

        [Browsable(false)]
        public IVerticalMenu? ContextMenu { get; set; }

        /// <summary>When set, this overlay is rendered/input on the matching OS floating host, not the main window.</summary>
        [Browsable(false)]
        public IWindow? ExternalOverlayHost { get; set; }

        /// <summary>Requested Win32 cursor while this control is hovered (or locked).</summary>
        [Browsable(false)]
        public virtual UICursorKind? CursorKind { get; set; }
        
        [Browsable(false)]
        public DragContent? DragContent { get; set; }
        protected bool _isPreparedToDrag;
        protected bool _isPressed;
        protected Vector2 _dragStartPos;

        [ShowInEditor]
        [Category("Interaction")]
        public bool CanFocus { get; set; } = false;

        [Browsable(false)]
        public bool IsFocused { get; set; } = false;

        /// <summary>When true, this control wants to handle Tab key presses itself.
        /// GameUI will skip focus-cycling and let the control receive the key instead.</summary>
        [Browsable(false)]
        public virtual bool ConsumesTab => false;
        public virtual void OnFocused() { }
        public virtual void OnUnfocused() { }
        public virtual void ActivateFirst() { }

        public void Focus()
        {
            if (OwnerUI != null) GameUI.FocusedControl = this;
        }

        public IWindow? FindExternalFloatingWindow()
        {
            UIControl? c = this;
            while (c != null)
            {
                if (c is IWindow w && w.IsExternalFloating) return w;
                c = c.Parent;
            }
            return null;
        }

        public struct UIChildList : IEnumerable<UIControl>
        {
            private List<GameObject> _list;
            public UIChildList(List<GameObject> list) => _list = list ?? new List<GameObject>();
            public int Count => _list.Count;
            public UIControl this[int i] => (UIControl)_list[i];
            public Enumerator GetEnumerator() => new Enumerator(_list);
            IEnumerator<UIControl> IEnumerable<UIControl>.GetEnumerator() => GetEnumerator();
            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

            public struct Enumerator : IEnumerator<UIControl>
            {
                private List<GameObject>.Enumerator _inner;
                public Enumerator(List<GameObject> list) => _inner = list.GetEnumerator();
                public UIControl Current => (UIControl)_inner.Current;
                object? System.Collections.IEnumerator.Current => Current;
                public void Dispose() => _inner.Dispose();
                public bool MoveNext() => _inner.MoveNext();
                public void Reset() => ((System.Collections.IEnumerator)_inner).Reset();
            }
        }

        // Parent and Children are now inherited from GameObject. 
        // We can cast them to UIControl when needed for UI-specific logic.
        public new UIControl? Parent 
        { 
            get => base.Parent as UIControl; 
            set => base.Parent = value; 
        }
        public new UIChildList Children => new UIChildList(base.Children);

        private GameUI? _ownerUi;
        public virtual GameUI? OwnerUI 
        { 
            get => _ownerUi;
            set
            {
                if (_ownerUi != value)
                {
                    // If we are getting a new owner, we MUST NOT be a root anymore
                    if (value != null && Parent != null)
                    {
                        value.NotifyControlReparented(this);
                    }

                    _ownerUi = value;
                    foreach (var child in Children)
                    {
                        if (child != null) child.OwnerUI = value;
                    }
                }
            }
        }

        public override void AddChild(GameObject child, bool preserveWorldTransform = false)
        {
            if (child is UIControl uiChild)
            {
                // Aggressively scrub the GameUI's root lists to prevent "ghost" 2D rendering 
                // when a control is moved into a 3D window hierarchy.
                if (uiChild.OwnerUI != null)
                {
                    uiChild.OwnerUI.NotifyControlReparented(uiChild);
                }
            }

            base.AddChild(child, preserveWorldTransform);

            if (child is UIControl uiComp)
            {
                uiComp.OwnerUI = this.OwnerUI;
                uiComp.InvalidateWorldMatrix();
            }

            if (this is ILayoutContainer selfLayout)
                selfLayout.FlagLayoutDirty();
        }

        public virtual void AddChild(UIControl child, bool preserveWorldTransform = true)
        {
            AddChild((GameObject)child, preserveWorldTransform);
        }

        public virtual void RemoveChild(UIControl child)
        {
            base.RemoveChild(child);
            if (this is ILayoutContainer selfLayout)
                selfLayout.FlagLayoutDirty();
        }

        /// <summary>Tell a parent VBox/HBox to relayout (ignored while that parent is assigning sizes).</summary>
        protected void NotifyParentLayoutDirty()
        {
            if (Parent is ILayoutContainer parentLayout && !parentLayout.IsPerformingLayout)
                parentLayout.FlagLayoutDirty();
        }

        // Per-instance scratch for ClearChildren / ReplaceChildren (mutation-safe, no ToList).
        private List<UIControl>? _childrenScratch;

        public override void ClearChildren()
        {
            _childrenScratch ??= new List<UIControl>(16);
            _childrenScratch.Clear();
            for (int i = 0; i < Children.Count; i++)
                _childrenScratch.Add(Children[i]);
            for (int i = 0; i < _childrenScratch.Count; i++)
            {
                var child = _childrenScratch[i];
                child.Dispose();
                RemoveChild(child);
            }
            _childrenScratch.Clear();
        }

        // Local-matrix cache. Inputs are compared each call (cheap) instead of rebuilding the
        // rotation/perspective chain for every control every frame. No subclass overrides GetLocalMatrix.
        private Matrix4 _cachedLocalMatrix;
        private Vector2 _cachedLocalPos;
        private Vector2 _cachedLocalSize;
        private Vector3 _cachedLocalTD;
        private float _cachedLocalRot;
        private float _cachedLocalPd;
        private bool _cachedLocalValid;

        internal Matrix4 GetLocalMatrixCached()
        {
            float pd = GameManager.Renderer?.PerspectiveDepth ?? 1000.0f;
            if (_cachedLocalValid
                && _cachedLocalPos == Position
                && _cachedLocalSize == Size
                && _cachedLocalRot == Rotation
                && _cachedLocalTD == TDRotation
                && _cachedLocalPd == pd)
            {
                return _cachedLocalMatrix;
            }

            _cachedLocalMatrix = GetLocalMatrix();
            _cachedLocalPos = Position;
            _cachedLocalSize = Size;
            _cachedLocalRot = Rotation;
            _cachedLocalTD = TDRotation;
            _cachedLocalPd = pd;
            _cachedLocalValid = true;
            return _cachedLocalMatrix;
        }

        public virtual Matrix4 GetLocalMatrix()
        {
            Vector2 center = Size * 0.5f;
            Matrix4 m = Matrix4.Identity;

            if (Rotation != 0 || TDRotation != Vector3.Zero)
            {
                // 1. Move to local origin (center of the control)
                m = Matrix4.CreateTranslation(-center.X, -center.Y, 0);
                
                // 2. Apply Rotations
                if (Rotation != 0)
                    m *= Matrix4.CreateRotationZ(MathHelper.DegreesToRadians(Rotation));
                    
                if (TDRotation != Vector3.Zero)
                {
                     // Apply 3D rotations in X-Y-Z order
                     m *= Matrix4.CreateRotationX(MathHelper.DegreesToRadians(TDRotation.X));
                     m *= Matrix4.CreateRotationY(MathHelper.DegreesToRadians(TDRotation.Y));
                     m *= Matrix4.CreateRotationZ(MathHelper.DegreesToRadians(TDRotation.Z));
                }

                // 3. Apply Local Perspective focal distortion while at the origin
                Matrix4 perspective = Matrix4.Identity;
                perspective.M34 = 1.0f / (GameManager.Renderer?.PerspectiveDepth ?? 1000.0f);
                m *= perspective;

                // 4. Move back to the actual Parent-Relative position 
                // (accounting for our center being at the origin)
                m *= Matrix4.CreateTranslation(Position.X + center.X, Position.Y + center.Y, 0);
            }
            else
            {
                // Simple axis-aligned translation
                m = Matrix4.CreateTranslation(Position.X, Position.Y, 0);
            }

            return m;
        }

        /// <summary>
        /// Invalidate cached world transform for this control and all UI descendants.
        /// Call when Position/Size/Rotation/parent changes (also done automatically by setters).
        /// </summary>
        public void InvalidateWorldMatrix()
        {
            _worldMatrixDirty = true;
            var children = Children;
            for (int i = 0; i < children.Count; i++)
            {
                if (children[i] is UIControl ui)
                    ui.InvalidateWorldMatrix();
            }
        }

        public virtual Matrix4 GetWorldMatrix()
        {
            // 3D UI uses PerspectiveDepth in the local matrix — rebuild if it changed.
            bool usesPerspective = Rotation != 0f || TDRotation != Vector3.Zero;
            if (usesPerspective)
            {
                float pd = GameManager.Renderer?.PerspectiveDepth ?? 1000f;
                if (Math.Abs(pd - _cachedPerspectiveDepth) > 1e-3f)
                    _worldMatrixDirty = true;
            }

            if (!_worldMatrixDirty)
                return _cachedWorldMatrix;

            Matrix4 local = GetLocalMatrixCached();
            if (usesPerspective)
                _cachedPerspectiveDepth = GameManager.Renderer?.PerspectiveDepth ?? 1000f;

            if (Parent is UIControl parentUi)
                _cachedWorldMatrix = local * parentUi.GetWorldMatrix();
            else
                _cachedWorldMatrix = local;

            _worldMatrixDirty = false;
            return _cachedWorldMatrix;
        }

        public virtual void ReplaceChildren(IEnumerable<UIControl> newChildren)
        {
            // Dispose of old children first
            _childrenScratch ??= new List<UIControl>(16);
            _childrenScratch.Clear();
            for (int i = 0; i < Children.Count; i++)
                _childrenScratch.Add(Children[i]);
            for (int i = 0; i < _childrenScratch.Count; i++)
            {
                var child = _childrenScratch[i];
                child.Dispose();
                RemoveChild(child);
            }
            _childrenScratch.Clear();
            // Batch add new children
            foreach (var child in newChildren)
            {
                AddChild(child);
            }
        }

        protected bool _isHovered;
        
        // Expose hovered state so GameUI can check it directly if needed
        public bool IsHovered => _isHovered;
        [Browsable(false)]
        public Vector2 LocalMouseHit { get; protected set; }

        public bool IsMouseOver()
        {
            return _isHovered;
        }

        /// <summary>
        /// True when the mouse is inside this control's screen bounds (including children).
        /// Prefer this over <see cref="IsMouseOver"/> for click-outside dismissal during OnUpdate,
        /// before ProcessInput refreshes hover state.
        /// </summary>
        public bool IsMouseWithinBounds()
        {
            if (!IsVisible || !IsEnabled)
                return false;

            Vector2 mouse = OwnerUI != null ? OwnerUI.LocalMousePosition : GameInput.MousePosition;
            return HitTestAt(mouse, out _);
        }

        /// <summary>
        /// Inverse-projects <paramref name="mousePos"/> onto this control's world plane
        /// (includes 3D rotation / perspective). True when the hit is inside Size.
        /// </summary>
        public bool HitTestAt(Vector2 mousePos, out Vector2 localHit)
        {
            if (!ShouldReceiveMouseHits())
            {
                localHit = new Vector2(-1000, -1000);
                return false;
            }

            return HitTestGeometryAt(mousePos, out localHit);
        }

        /// <summary>
        /// RL / HostBridge-friendly geometry hit (byref <see cref="HitTestGeometryAt"/> is not bridged).
        /// Updates <see cref="LocalMouseHit"/> when true — use for parent hover that includes children.
        /// </summary>
        public bool HitTestGeometryContains(Vector2 mousePos)
        {
            if (!HitTestGeometryAt(mousePos, out Vector2 localHit))
                return false;
            LocalMouseHit = localHit;
            return true;
        }

        /// <summary>
        /// Bounds test that ignores <see cref="ShouldReceiveMouseHits"/> (used to pick cosmetic backdrops from empty canvas).
        /// </summary>
        public bool HitTestGeometryAt(Vector2 mousePos, out Vector2 localHit)
        {
            Matrix4 m = GetWorldMatrix();

            float Sx = mousePos.X;
            float Sy = mousePos.Y;

            float a = m.M11 - Sx * m.M14;
            float b = m.M21 - Sx * m.M24;
            float e = Sx * m.M44 - m.M41;

            float c = m.M12 - Sy * m.M14;
            float d = m.M22 - Sy * m.M24;
            float f = Sy * m.M44 - m.M42;

            float det = a * d - b * c;
            if (Math.Abs(det) < 1e-6)
            {
                localHit = new Vector2(-1000, -1000);
                return false;
            }

            localHit = new Vector2((e * d - b * f) / det, (a * f - e * c) / det);
            return localHit.X >= 0.0f && localHit.X <= Size.X &&
                   localHit.Y >= 0.0f && localHit.Y <= Size.Y;
        }

        public static UIControl? FindDeepestControlAt(UIControl root, Vector2 screenMousePos, Func<UIControl, bool> filter, UIControl? exclude = null)
            => FindDeepestControlAt(root, screenMousePos, filter, exclude, excludeSet: null);

        public static UIControl? FindDeepestControlAt(
            UIControl root,
            Vector2 screenMousePos,
            Func<UIControl, bool> filter,
            UIControl? exclude,
            System.Collections.Generic.ICollection<UIControl>? excludeSet)
        {
            if (!root.IsVisible || !root.IsEnabled) return null;
            if (root == exclude) return null;
            if (excludeSet != null && excludeSet.Contains(root)) return null;

            // Clipped panels cannot contain hits outside their bounds — skip the subtree.
            // (Unclipped parents may host children that extend outside; still walk those.)
            if (root.ClipsContent && !root.HitTestGeometryAt(screenMousePos, out _))
                return null;

            // Deepest child first (top-most in Z-order)
            for (int i = root.Children.Count - 1; i >= 0; i--)
            {
                var result = FindDeepestControlAt(root.Children[i], screenMousePos, filter, exclude, excludeSet);
                if (result != null) return result;
            }

            // If no child matched, check if THIS control matches
            // NEW: Skip controls marked as internal for selection/hit-testing if they shouldn't be picked
            if (root.IsInternal) return null;
            if (root.IsCosmeticBackdrop) return null;
            bool isInside = root.HitTestAt(screenMousePos, out _);

            if (isInside && filter(root))
            {
                return root;
            }

            return null;
        }

        /// <summary>
        /// Shift+click parent pick: prefer the host <see cref="IWindow"/> (skip cosmetics /
        /// internal / layout fillers). If there is no window, climb one editable ancestor.
        /// </summary>
        public static UIControl? ResolveShiftSelectAncestor(UIControl deepestEditable)
        {
            for (UIControl? p = deepestEditable; p != null; p = p.Parent)
            {
                if (p.IsInternal || p.IsCosmeticBackdrop)
                    continue;
                if (p is IWindow)
                    return p;
            }

            UIControl? start = deepestEditable;
            UIControl? current = deepestEditable.OwnerUI?.EditorSelectedControl;
            if (current != null && (ReferenceEquals(current, deepestEditable) || IsAncestorOf(current, deepestEditable)))
                start = current;

            for (UIControl? p = start.Parent; p != null; p = p.Parent)
            {
                if (p.IsInternal || p.IsCosmeticBackdrop)
                    continue;
                if (!p.CanBeEdited)
                    continue;
                if (p.GetType().Name.Contains("Board"))
                    continue;
                return p;
            }

            return deepestEditable;
        }

        private static bool IsAncestorOf(UIControl ancestor, UIControl node)
        {
            for (UIControl? p = node.Parent; p != null; p = p.Parent)
            {
                if (ReferenceEquals(p, ancestor))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Deepest cosmetic backdrop under the cursor (IBlurBG, etc.). Used when nothing interactive consumed the click.
        /// </summary>
        public static UIControl? FindDeepestCosmeticBackdropAt(UIControl root, Vector2 screenMousePos)
        {
            if (!root.IsVisible || !root.IsEnabled) return null;

            if (root.ClipsContent && !root.HitTestGeometryAt(screenMousePos, out _))
                return null;

            for (int i = root.Children.Count - 1; i >= 0; i--)
            {
                if (root.Children[i] is not UIControl child)
                    continue;
                var found = FindDeepestCosmeticBackdropAt(child, screenMousePos);
                if (found != null)
                    return found;
            }

            if (root.IsCosmeticBackdrop && root.HitTestGeometryAt(screenMousePos, out _))
                return root;
            return null;
        }

        public virtual void OnMouseEnter() { }
        public virtual void OnMouseLeave() { }
        public virtual void OnMouseDown(MouseButton button) 
        { 
            if (button == MouseButton.Left)
            {
                _isPressed = true;
                if (DragContent != null)
                {
                    _isPreparedToDrag = true;
                    _dragStartPos = OwnerUI != null ? OwnerUI.LocalMousePosition : GameInput.MousePosition;
                }
            }
            else if (button == MouseButton.Right && ContextMenu != null)
            {
                Vector2 mousePos = OwnerUI != null ? OwnerUI.LocalMousePosition : GameInput.MousePosition;
                if (ContextMenu.OwnerUI == null && OwnerUI != null)
                {
                    OwnerUI.AddControl(ContextMenu);
                }
                ContextMenu.Open(mousePos);
            }
        }
        public virtual void OnMouseUp(MouseButton button) 
        { 
            if (button == MouseButton.Left)
            {
                if (_isPressed && _isHovered && !_isPreparedToDrag)
                {
                    OnClick?.Invoke();
                }
                _isPressed = false;
            }
            _isPreparedToDrag = false;
        }

        public virtual void OnDoubleClick(MouseButton button) { }
        public virtual void OnMouseMove(Vector2 position) 
        { 
            if (_isPreparedToDrag && DragContent != null && GameInput.IsButtonDown((int)MouseButton.Left) && GameUI.DragData == null)
            {
                if (Vector2.Distance(position, _dragStartPos) > 5.0f)
                {
                    GameUI.StartDrag(DragContent, this, (renderer, p) => {
                        GameUI.CurrentFont?.DrawString(renderer, DragContent.Text, p + new Vector2(10, 0), 0.8f, new Vector4(1, 1, 1, 0.7f));
                    });
                    _isPreparedToDrag = false;
                }
            }
        }
        public virtual bool OnMouseWheel(Vector2 offset) { return false; }
        
        public override void Update(float dt)
        {
            base.Update(dt);
            // We still want OnUpdate to be called for legacy/UI specific reasons if needed
        }

        public virtual void OnUpdate(FrameEventArgs args) 
        {
            if (IsCosmeticBackdrop)
                EnsureCosmeticBackdropBehindSiblings();

            // Hidden controls and their subtrees do not tick (matches Render early-out).
            // Closed docks / invisible panels stay in the tree but skip work.
            if (!IsVisible)
                return;

            OnUpdateAction?.Invoke(args);
            // Update children using the base GameObject list
            for (int i = base.Children.Count - 1; i >= 0; i--)
            {
                if (i >= base.Children.Count) continue; // Handle list modification during iteration
                if (base.Children[i] is UIControl uiChild && uiChild.IsVisible)
                {
                    uiChild.OnUpdate(args);
                }
            }
        }

        protected virtual void OnResize(Vector2 oldSize, Vector2 newSize)
        {
        }

        [ShowInEditor]
        [Category("Layout")]
        [Description("When true, children are clipped to this control's bounds.")]
        public bool ClipsContent { get; set; } = false;

        [ThreadStatic] private static int _renderPassDepth;
        // Frame stamp for the one-record-per-pass rule. A new pass takes a new id, and a control
        // is "already rendered" when its stamp equals the current id. No per-frame HashSet.
        [ThreadStatic] private static int _renderPassId;
        private int _renderStamp;

        /// <summary>
        /// One UI pass records each control once. A docked window left on a root list,
        /// or a parent cycle, used to walk the same tree until the Draw2D command buffer threw.
        /// Nested <see cref="GameUI.Render"/> calls share the pass.
        /// </summary>
        internal static void BeginRenderPass()
        {
            if (_renderPassDepth == 0)
            {
                _renderPassId = _renderPassId == int.MaxValue ? 1 : _renderPassId + 1;
            }
            _renderPassDepth++;
        }

        internal static void EndRenderPass()
        {
            if (_renderPassDepth > 0)
                _renderPassDepth--;
        }

        public void Render(Draw2D renderer, Font? font)
        {
            if (!Vivid3D.Core.GuiFrameProfiler.Profiling)
            {
                RenderCore(renderer, font);
                return;
            }
            // Per-control timing (GUI Profiler): exclusive time, so children are not counted in their parent.
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            long prevChild = Vivid3D.Core.GuiFrameProfiler.ChildTicks;
            Vivid3D.Core.GuiFrameProfiler.ChildTicks = 0;
            RenderCore(renderer, font);
            long total = System.Diagnostics.Stopwatch.GetTimestamp() - t0;
            long children = Vivid3D.Core.GuiFrameProfiler.ChildTicks;
            Vivid3D.Core.GuiFrameProfiler.ChildTicks = prevChild + total;
            Vivid3D.Core.GuiFrameProfiler.AddTimer("ui:" + (Name ?? GetType().Name), total - children);
        }

        private void RenderCore(Draw2D renderer, Font? font)
        {
            if (!IsVisible) return;
            // Collapsed clipped panels (e.g. property categories) previously still walked
            // every child and burned the Draw2D VBO. Overlay controls such as GUI designer
            // gizmos intentionally have zero layout size and still need OnRender.
            if (ClipsContent && (Size.X <= 0.5f || Size.Y <= 0.5f))
                return;

            // Fast section: translate-only transforms, no nested clip (FastClipRedundant), outside-clip culling.
            bool fast = renderer.InFastSection;
            bool simple = Rotation == 0f && TDRotation == Vector3.Zero;
            bool savedCullValid = false;
            if (fast && simple && renderer.FastCullValid && IsOutsideFastClip(renderer))
            {
                renderer.FastCulledCount++;
                return;
            }

            if (_renderPassDepth > 0)
            {
                if (_renderStamp == _renderPassId)
                {
                    // Already drawn this pass; counted separately so the profiler can tell skips from real draws.
                    if (Vivid3D.Core.GuiFrameProfiler.Profiling)
                        Vivid3D.Core.GuiFrameProfiler.AddCount("skip:" + (Name ?? GetType().Name));
                    return;
                }
                _renderStamp = _renderPassId;
            }
            if (Vivid3D.Core.GuiFrameProfiler.Profiling)
            {
                Vivid3D.Core.GuiFrameProfiler.AddCount("draw:" + (Name ?? GetType().Name));
                Vivid3D.Core.GuiFrameProfiler.NoteDraw(Name ?? GetType().Name, this);
            }

            Matrix4 localMatrix = Matrix4.Identity;
            bool identityLocal = Position.X == 0f && Position.Y == 0f
                && Rotation == 0f && TDRotation == Vector3.Zero;
            if (!identityLocal)
            {
                if (fast && simple)
                {
                    renderer.PushTranslate(Position.X, Position.Y);
                    renderer.FastOrigin += Position;
                }
                else
                {
                    localMatrix = GetLocalMatrixCached();
                    renderer.PushTransform(localMatrix);
                    if (fast)
                    {
                        savedCullValid = renderer.FastCullValid;
                        renderer.FastCullValid = false;
                    }
                }
            }

            bool clipped = ClipsContent && !(fast && FastClipRedundant != null && FastClipRedundant());
            if (clipped && fast && Draw2D.FastNestedClipStats != null)
            {
                string cn = GetType().Name;
                Draw2D.FastNestedClipStats[cn] = Draw2D.FastNestedClipStats.GetValueOrDefault(cn) + 1;
            }
            if (clipped)
            {
                renderer.PushScissor(Vector2.Zero, Size);
            }

            if (Vivid3D.Core.GuiFrameProfiler.Profiling)
            {
                // Pre-render step on its own, reported as pre:<name> and excluded from the control's own time.
                long p0 = System.Diagnostics.Stopwatch.GetTimestamp();
                OnPreRender(renderer, font);
                long pre = System.Diagnostics.Stopwatch.GetTimestamp() - p0;
                Vivid3D.Core.GuiFrameProfiler.ChildTicks += pre;
                Vivid3D.Core.GuiFrameProfiler.AddTimer("pre:" + (Name ?? GetType().Name), pre);
            }
            else
            {
                OnPreRender(renderer, font);
            }
            if (PreRendersBackdropChildren)
                RenderBackdropChildren(renderer, font);
            OnRender(renderer, font);

            if (clipped)
            {
                renderer.PopScissor();
            }

            if (!identityLocal)
            {
                renderer.PopTransform();
                if (fast)
                {
                    if (simple)
                        renderer.FastOrigin -= Position;
                    else
                        renderer.FastCullValid = savedCullValid;
                }
            }
        }

        /// <summary>
        /// Fast sections only (<see cref="Draw2D.BeginFastSection"/>): when this returns true for a control that has
        /// <see cref="ClipsContent"/>, its own scissor is skipped because the section clip plus culling already bound
        /// the drawing. Return false while the content may overflow the control (e.g. while it animates open/closed).
        /// </summary>
        public Func<bool>? FastClipRedundant;

        /// <summary>Global switch for the fast 2D GUI path (A/B comparison and emergency off). Default on.</summary>
        public static bool FastGuiEnabled { get; set; } = true;

        /// <summary>True when this control (axis-aligned, unscaled) lies fully outside the fast-section clip.</summary>
        private bool IsOutsideFastClip(Draw2D renderer)
        {
            if (Size.X <= 0.5f || Size.Y <= 0.5f)
                return false; // zero-size overlays/gizmos draw outside their own rect
            const float margin = 64f; // shadows, glows, overflowing text
            Vector2 o = renderer.FastOrigin;
            Vector4 c = renderer.FastClip;
            float x = o.X + Position.X, y = o.Y + Position.Y;
            return x + Size.X <= c.X - margin || x >= c.X + c.Z + margin
                || y + Size.Y <= c.Y - margin || y >= c.Y + c.W + margin;
        }

        public virtual void OnRender(Draw2D renderer, Font? font)
        {
            if (BackgroundColor.W > 0)
            {
                renderer.DrawRect(Vector2.Zero, Size, BackgroundColor, null);
            }
            var children = base.Children;
            for (int i = 0; i < children.Count; i++)
            {
                if (children[i] is UIControl uiChild)
                {
                    if (PreRendersBackdropChildren && uiChild.IsCosmeticBackdrop)
                        continue;
                    if (CullOffscreenLeafChildren && IsCullableLeafOutside(uiChild))
                        continue;
                    uiChild.Render(renderer, font);
                }
            }
        }

        /// <summary>
        /// When true, a leaf child that lies entirely outside this control's clipped area is not rendered. Its pixels
        /// would be removed by this control's scissor anyway, so the picture does not change. Only applied when this
        /// control clips its content.
        /// </summary>
        public static bool CullOffscreenLeafChildren { get; set; } = true;

        private bool IsCullableLeafOutside(UIControl child)
        {
            if (!ClipsContent || !child.IsVisible || child.Children.Count > 0)
                return false;
            if (child.Rotation != 0f || child.TDRotation != Vector3.Zero || child.Scale != 1f)
                return false;
            // The margin keeps children whose drawing may reach back into view (shadows, glows, overflowing text).
            const float margin = 64f;
            Vector2 p = child.Position, s = child.Size;
            return p.X + s.X <= -margin || p.Y + s.Y <= -margin
                || p.X >= Size.X + margin || p.Y >= Size.Y + margin;
        }

        private void RenderBackdropChildren(Draw2D renderer, Font? font)
        {
            var children = base.Children;
            for (int i = 0; i < children.Count; i++)
            {
                if (children[i] is UIControl ui && ui.IsVisible && ui.IsCosmeticBackdrop)
                    ui.Render(renderer, font);
            }
        }

        [ThreadStatic] private static int _contentHeightRecursionGuard;
        public virtual float GetContentHeight()
        {
            if (_contentHeightRecursionGuard > 100) return Size.Y;
            _contentHeightRecursionGuard++;
            try
            {
                var children = base.Children;
                float maxContentHeight = 0f;
                bool hasVisibleChildren = false;
                for (int i = 0; i < children.Count; i++)
                {
                    var child = children[i];
                    if (child is UIControl uiChild && uiChild.IsVisible)
                    {
                        maxContentHeight = Math.Max(maxContentHeight, uiChild.Position.Y + uiChild.GetContentHeight());
                        hasVisibleChildren = true;
                    }
                }
                return hasVisibleChildren ? maxContentHeight : Size.Y;
            }
            finally
            {
                _contentHeightRecursionGuard--;
            }
        }

        /// <summary>Width available for layout inside a parent scroll container, excluding scrollbar gutter.</summary>
        public float GetVisualContentWidth()
        {
            UIControl? current = this;
            while (current != null)
            {
                if (current.Parent is IScrollContainer scroll)
                    return scroll.ContentViewportWidth;
                current = current.Parent;
            }

            return Size.X;
        }

        public virtual Vector2 GetChildBasePosition(UIControl child)
        {
            if (_absPosRecursionGuard > 100) return Position;
            return GetAbsolutePosition();
        }

        [ThreadStatic] private static int _absPosRecursionGuard;
        public virtual Vector2 GetAbsolutePosition()
        {
            if (_absPosRecursionGuard > 100)
            {
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[UIControl] CRITICAL: Hierarchy cycle detected at {GetType().Name} ({Name})! Breaking recursion.");
                return Position;
            }
            
            _absPosRecursionGuard++;
            try
            {
                Vector2 res = Position;
                if (Parent != null)
                {
                    res = Position + Parent.GetChildBasePosition(this);
                }
                return res;
            }
            finally
            {
                _absPosRecursionGuard--;
            }
        }

        public virtual void OnDragEnter(object data) { Parent?.OnDragEnter(data); }
        public virtual void OnDragLeave(object data) { Parent?.OnDragLeave(data); }
        public virtual void OnDrop(object data) { Parent?.OnDrop(data); }

        /// <summary>
        /// File/asset drags must only complete on <see cref="GameUI.DragDropTarget"/> (or via
        /// GameUI fallback). Completing OnDrop+EndDrag on whatever control happens to be under
        /// the cursor marks the drag handled even when the bubble is a no-op — that cancels the
        /// sticky property-row / SceneView target and makes drops feel random.
        /// </summary>
        private static bool TryCompleteStickyDragDrop(UIControl self, bool allowIfNoStickyTarget)
        {
            if (GameUI.DragData == null || GameUI.DragDropHandled)
                return false;
            if (GameUI.DragData is Type dragType && dragType.IsSubclassOf(typeof(UIControl)))
                return false;
            // Window undock is completed by IWindow.TryDropOnTarget. A generic OnDrop here
            // docks into whatever was last hovered and can swallow the panel.
            if (GameUI.DragData is IWindow)
                return false;

            if (GameUI.DragData is DragContent)
            {
                UIControl? sticky = GameUI.DragDropTarget;
                if (sticky == null)
                {
                    if (!allowIfNoStickyTarget)
                        return false;
                    sticky = self;
                }
                else if (!ReferenceEquals(sticky, self))
                {
                    // Leave DragData for GameUI fallback / the sticky control itself.
                    return false;
                }

                sticky.OnDrop(GameUI.DragData);
                GameUI.DragDropHandled = true;
                GameUI.EndDrag();
                return true;
            }

            // GraphNode / other non-file drags: existing per-control drop.
            self.OnDrop(GameUI.DragData);
            GameUI.DragDropHandled = true;
            GameUI.EndDrag();
            return true;
        }

        private DateTime[]? _lastClickTime;
        private Vector2[]? _lastClickPos;

        public bool IsLockedOrHasLockedChild()
        {
            if (GameUI.MouseLockedControl == this) return true;
            foreach (var child in base.Children)
            {   
                if (child is UIControl uiChild && uiChild.IsLockedOrHasLockedChild())
                    return true;
            }
            return false;
        }

        [ThreadStatic] private static int _processInputRecursionGuard;
        public virtual bool UpdateLocalMouseHit()
        {
            if (!IsVisible || !IsEnabled) return false;

            Vector2 mousePos = OwnerUI != null ? OwnerUI.LocalMousePosition : GameInput.MousePosition;
            bool inside = HitTestAt(mousePos, out Vector2 localHit);
            LocalMouseHit = localHit;
            return inside;
        }

        public virtual bool ProcessInput(bool inputConsumed = false)
        {
            if (_processInputRecursionGuard > 100)
            {
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[UIControl] CRITICAL: Input recursion loop detected at {GetType().Name} ({Name})! Breaking recursion.");
                return true; 
            }
            _processInputRecursionGuard++;
            try
            {
                if (!IsVisible || !IsEnabled || !ShouldReceiveMouseHits()) return false;

                Vector2 mousePos = OwnerUI != null ? OwnerUI.LocalMousePosition : GameInput.MousePosition;
                bool isInside = UpdateLocalMouseHit();

                if (isInside && GameInput.IsButtonPressed((int)MouseButton.Left))
                {
                    //global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[UIControl] INPUT ENTRY: {GetType().Name} ({Name}). isInside: {isInside}, Consumed: {inputConsumed}");
                }

                bool isLockedByThis = GameUI.MouseLockedControl == this;
                bool isLockedInHierarchy = IsLockedOrHasLockedChild();
                bool anyChildConsumed = false;

                // If this control clips its content and the mouse is outside its bounds, 
                // no child inside should process input UNLESS a child is part of the locked hierarchy.
                bool shouldConsumeForChildren = inputConsumed;
                if (ClipsContent && !isInside && !isLockedInHierarchy)
                {
                    shouldConsumeForChildren = true;
                }

                // Process children first if NOT locked by this control
                // Iterate in reverse order so top-most children get input first
                if (!isLockedByThis)
                {
                    for (int i = base.Children.Count - 1; i >= 0; i--)
                    {
                        if (i >= base.Children.Count) continue; // Safety: Handle list modification during iteration
                        if (base.Children[i] is UIControl uiChild)
                        {
                            // Pass down if input is already consumed by a previous sibling (higher Z-order) or parent
                            bool childConsumed = uiChild.ProcessInput(shouldConsumeForChildren || anyChildConsumed);
                            if (childConsumed && !(shouldConsumeForChildren || anyChildConsumed))
                            {
                                anyChildConsumed = true;
                            }
                        }
                    }
                }

                // If input is already consumed, we can't interact, but we might need to clear hover
                // EXCEPTION: If we are the LOCK (or have a locked child), we should still process 
                // our own logic so we can receive the button RELEASE event to clear the lock.
                if ((inputConsumed || anyChildConsumed) && !isLockedByThis && !isLockedInHierarchy)
                {
                    if (_isHovered)
                    {
                        _isHovered = false;
                        if (GameUI.HoveredControl == this) GameUI.HoveredControl = null;
                        OnMouseLeave();
                        if (GameUI.DragData != null) OnDragLeave(GameUI.DragData);
                    }

                    // NEW: If a child consumed the input but didn't handle the drop, 
                    // this parent gets a chance to handle it. We must NOT handle it if inputConsumed was true (e.g. parent clipped).
                    if (!inputConsumed && anyChildConsumed && GameInput.IsButtonReleased((int)MouseButton.Left) && GameUI.DragData != null)
                    {
                        if (GameUI.DragData is Type dragType && dragType.IsSubclassOf(typeof(UIControl)))
                        {
                            return true;
                        }

                        if (GetType().Name.Contains("Grid") || GetType().Name.Contains("SceneView") || GetType().Name.Contains("TreeView") || GetType().Name.Contains("SceneGraph"))
                        {
                            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[UIControl] Drop Release check: {GetType().Name} ({Name}) -> isInside={isInside}, mousePos={mousePos}, absPos={GetAbsolutePosition()}, size={Size}, localHit={LocalMouseHit}");
                        }
                        if (isInside)
                        {
                            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[UIControl] DROP ATTEMPT (Consumed Path) on {GetType().Name} ({Name})");
                            // DragContent: only sticky target completes (see TryCompleteStickyDragDrop).
                            TryCompleteStickyDragDrop(this, allowIfNoStickyTarget: false);
                        }
                    }

                    // Wheel on this control only when a descendant claimed click/hover — not when
                    // inputConsumed was set by a sibling root (e.g. modal over the editor hub).
                    if (!inputConsumed && !MouseWheelConsumed && isInside)
                    {
                        Vector2 scroll = GameInput.MouseScrollDelta;
                        if (scroll != Vector2.Zero)
                        {
                            if (OnMouseWheel(scroll))
                            {
                                MouseWheelConsumed = true;
                            }
                        }
                    }

                    return true; // Return true as we (or children) are part of the consumed hierarchy
                }

                // We already computed isInside and mousePos/absPos above

                if (isInside || isLockedInHierarchy)
                {
                    if (!_isHovered)
                    {
                        // Only enter if actually inside
                        if (isInside)
                        {
                            _isHovered = true;
                            GameUI.HoveredControl = this;
                            OnMouseEnter();
                            if (GameUI.DragData != null)
                            {
                                OnDragEnter(GameUI.DragData);
                                // Sticky last enter target — release just outside still drops here.
                                GameUI.DragDropTarget = this;
                            }
                        }
                    }
                    else if (!isInside && !isLockedByThis)
                    {
                        // Leave if not inside and not locked
                        _isHovered = false;
                        if (GameUI.HoveredControl == this) GameUI.HoveredControl = null;
                        OnMouseLeave();
                        if (GameUI.DragData != null) OnDragLeave(GameUI.DragData);
                    }
                    else if (!isInside && isLockedByThis)
                    {
                        if (_isHovered)
                        {
                            _isHovered = false;
                            if (GameUI.HoveredControl == this) GameUI.HoveredControl = null;
                            OnMouseLeave();
                            if (GameUI.DragData != null) OnDragLeave(GameUI.DragData);
                        }
                    }
                    else if (isInside && !_isHovered)
                    {
                        _isHovered = true;
                        GameUI.HoveredControl = this;
                        OnMouseEnter();
                        if (GameUI.DragData != null)
                        {
                            OnDragEnter(GameUI.DragData);
                            GameUI.DragDropTarget = this;
                        }
                    }

                    OnMouseMove(mousePos);
                    
                    if (!MouseWheelConsumed && isInside)
                    {
                        Vector2 scroll = GameInput.MouseScrollDelta;
                        if (scroll != Vector2.Zero)
                        {
                            if (OnMouseWheel(scroll))
                            {
                                MouseWheelConsumed = true;
                            }
                        }
                    }

                    if (!inputConsumed)
                    {
                        if (GameInput.IsButtonReleased((int)MouseButton.Left) && GameUI.DragData != null)
                        {
                            // GUI designer palette drops (Type) are completed by IGUIViewport.
                            // Generic OnDrop + EndDrag here races dock chrome and often cancels the drag.
                            if (GameUI.DragData is Type dragType && dragType.IsSubclassOf(typeof(UIControl)))
                            {
                                return true;
                            }

                            if (GetType().Name.Contains("Grid") || GetType().Name.Contains("SceneView") || GetType().Name.Contains("TreeView") || GetType().Name.Contains("SceneGraph"))
                            {
                                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[UIControl] Drop Release check (Primary): {GetType().Name} ({Name}) -> isInside={isInside}, mousePos={mousePos}, absPos={GetAbsolutePosition()}, size={Size}, localHit={LocalMouseHit}");
                            }
                            if (isInside)
                            {
                                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[UIControl] DROP ATTEMPT (Primary Path) on {GetType().Name} ({Name})");
                                // DragContent: only sticky DragDropTarget may complete here; otherwise
                                // GameUI fallback delivers so random chrome can't cancel property drops.
                                if (TryCompleteStickyDragDrop(this, allowIfNoStickyTarget: false))
                                    return true;
                            }
                        }

                        for (int i = 0; i < (int)MouseButton.Last; i++)
                        {
                            if (GameInput.IsButtonPressed(i)) 
                            {
                                if (isInside)
                                {
                                    if (i == (int)MouseButton.Left)
                                    {
                                        // Focusable controls take keyboard focus; everything else
                                        // (scene view, buttons, panels, etc.) commits/deactivates
                                        // any active text or number field.
                                        GameUI.FocusedControl = CanFocus ? this : null;
                                    }

                                    if (GameUI.MouseLockedControl == null && GameUI.DragData == null)
                                    {
                                        global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[UIControl] LOCKING: {GetType().Name} ({Name}) for button {i}");
                                        GameUI.MouseLockedControl = this;
                                    }
                                    
                                    // Selection Logic (Editor Mode only)
                                    if (i == (int)MouseButton.Left && OwnerUI != null && OwnerUI.IsEditorMode)
                                    {
                                        // Bubble up to find the nearest editable control
                                        UIControl? targetSelection = this;
                                        while (targetSelection != null && !targetSelection.CanBeEdited)
                                        {
                                            targetSelection = targetSelection.Parent;
                                        }

                                        // Shift+click: walk up one interactive ancestor (skip cosmetics /
                                        // internal). Repeated clicks climb leaf → IVBox → Window.
                                        bool shiftSelect = GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftShift)
                                            || GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.RightShift);
                                        if (shiftSelect && targetSelection != null)
                                            targetSelection = ResolveShiftSelectAncestor(targetSelection);

                                        if (targetSelection != null && !targetSelection.GetType().Name.Contains("Board"))
                                        {
                                            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[UIControl] SELECTION (Bubbled): {targetSelection.GetType().Name} ({targetSelection.Name})");
                                            OwnerUI.OnControlSelected?.Invoke(targetSelection);
                                        }
                                    }

                                    if (_lastClickTime == null || _lastClickPos == null)
                                    {
                                        _lastClickTime = new DateTime[(int)MouseButton.Last];
                                        _lastClickPos = new Vector2[(int)MouseButton.Last];
                                    }

                                    var now = DateTime.Now;
                                    // Double-click detection must not suppress MouseDown — TextButton / keypad
                                    // OnClick only fires after a pressed Down+Up. Skipping Down on the 2nd
                                    // press within 300ms dropped rapid same-key taps (e.g. keypad 1-2-2-5).
                                    bool isDoubleClick = (now - _lastClickTime[i]).TotalMilliseconds < 300
                                        && Vector2.Distance(mousePos, _lastClickPos[i]) < 5.0f;
                                    OnMouseDown((MouseButton)i);
                                    if (isDoubleClick)
                                    {
                                        OnDoubleClick((MouseButton)i);
                                        _lastClickTime[i] = DateTime.MinValue; // reset to avoid triple click matching
                                    }
                                    else
                                    {
                                        _lastClickTime[i] = now;
                                        _lastClickPos[i] = mousePos;
                                    }

                                    return true; // Consumed click
                                }
                            }

                            if (GameInput.IsButtonReleased(i)) 
                            {
                                OnMouseUp((MouseButton)i);
                                // Unlock on release if we are the locked control
                                if (GameUI.MouseLockedControl == this)
                                {
                                    GameUI.MouseLockedControl = null;
                                }
                            }
                        }
                    }
                    
                    // If we are inside, we consume hover events too? 
                    // Usually yes, UI blocks UI below it.
                    if (isInside) return true;
                }
                else
                {
                    if (_isHovered)
                    {
                        _isHovered = false;
                        if (GameUI.HoveredControl == this) GameUI.HoveredControl = null;
                        OnMouseLeave();
                        if (GameUI.DragData != null) OnDragLeave(GameUI.DragData);
                    }
                }

                return false;
            }
            finally
            {
                _processInputRecursionGuard--;
            }
        }


        public virtual void ResetInteractionState()
        {
            _isHovered = false;
            _isPressed = false;
            _isPreparedToDrag = false;

            if (GameUI.MouseLockedControl == this) GameUI.MouseLockedControl = null;
            if (GameUI.HoveredControl == this) GameUI.HoveredControl = null;

            foreach (var child in Children)
            {
                child.ResetInteractionState();
            }
        }

        public virtual void Dispose()
        {
            if (GameUI.MouseLockedControl == this) GameUI.MouseLockedControl = null;
            if (GameUI.HoveredControl == this) GameUI.HoveredControl = null;
            if (GameUI.DragSource == this) GameUI.EndDrag();

            foreach (var child in Children)
            {
                child.Dispose();
            }
        }
    }
}
