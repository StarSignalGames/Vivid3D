using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Vivid3D.Draw;
using Vivid3D.Input;
using System;
using OpenTK.Graphics.OpenGL4;
using Vivid3D.Core;
using System.Collections.Generic;
using System.Linq;
using Vivid3D.World;
using System.ComponentModel;

namespace Vivid3D.UI
{
    [Flags]
    public enum WindowResizeEdges
    {
        None = 0,
        Left = 1,
        Right = 2,
        Top = 4,
        Bottom = 8,
    }

    /// <summary>A movable, resizable window that can contain other controls, with an optional title bar.</summary>
    public partial class IWindow : UIControl
    {
        private const float ExternalMinWidth = 240f;
        private const float ExternalMinHeight = 180f;
        private const float ResizeEdgeGrip = 6f;

        // --- Properties ---
        public override Vector2 DefaultSize => new Vector2(400, 300);

        /// <summary>
        /// Smallest size a user resize can reach (floating / OS-hosted windows). Zero = engine default.
        /// Docked / tabbed windows are sized by the dock; layouts should still clamp content to this.
        /// </summary>
        public Vector2 MinSize { get; set; } = Vector2.Zero;

        private float EffectiveMinWidth => Math.Max(ExternalMinWidth, MinSize.X);
        private float EffectiveMinHeight => Math.Max(ExternalMinHeight, MinSize.Y);

        /// <summary>Grows a free-floating (undocked, in-canvas) window back up to <see cref="MinSize"/>.</summary>
        protected void EnforceMinSize()
        {
            if (Parent != null || IsDocked || IsTabbed || IsExternalFloating)
                return;
            if (Size.X >= MinSize.X && Size.Y >= MinSize.Y)
                return;
            Size = new Vector2(Math.Max(Size.X, MinSize.X), Math.Max(Size.Y, MinSize.Y));
        }

        /// <summary>Matches the body drawn in <see cref="OnRender"/>. Docked/tabbed panes are square.</summary>
        public override float VisualCornerRadius
        {
            get
            {
                if (IsTabbed || IsDocked || IsDockedGuest)
                    return 0f;
                return GameUI.CurrentTheme != null && GameUI.CurrentTheme.FlatChrome ? 12f : 8f;
            }
        }

        /// <summary>Frost the scene before fill/outline so chrome is not in the capture.</summary>
        protected override bool PreRendersBackdropChildren => true;
        
        private string _title = "Window";

        [ShowInEditor]
        [Category("Window")]
        public string Title 
        { 
            get => _title; 
            set { _title = value; if (_originalTitle == null) _originalTitle = value; }
        }

        [ShowInEditor]
        [Category("Window")]
        public bool IsDraggable { get; set; } = true;

        [ShowInEditor]
        [Category("Window")]
        public bool IsResizable { get; set; } = true;

        [ShowInEditor]
        [Category("Window")]
        public bool ShowTitleBar { get; set; } = true;

        [ShowInEditor]
        [Category("Window")]
        public float TitleBarHeight { get; set; } = 30.0f;

        public const float FloatingTitleIconSize = 18f;
        public const float FloatingTitleIconPad = 6f;

        private Tex2D? _icon;
        /// <summary>Title-bar icon when floating (not docked/tabbed). Defaults to editor/v3dicon.png.</summary>
        [Browsable(false)]
        public Tex2D? Icon
        {
            get => _icon ?? WindowIcons.V3D;
            set => _icon = value;
        }

        [Browsable(false)]
        public bool DragsOSWindow { get; set; } = false;
        /// <summary>When false, this panel stays in the main window even if undocked (e.g. full-screen shell windows).</summary>
        [Browsable(false)]
        public bool CanBeOSWindow { get; set; } = false;
        /// <summary>When true, this panel cannot be dropped into the dock system or tab-merged with other windows.</summary>
        [Browsable(false)]
        public bool NoDockingAllowed { get; set; } = false;
        /// <summary>When true, edge resize grips are disabled even if <see cref="IsResizable"/> is true.</summary>
        [Browsable(false)]
        public bool NoResizing { get; set; } = false;
        /// <summary>When true, an OS-hosted panel stays above the main editor window (HWND_TOPMOST).</summary>
        [Browsable(false)]
        public bool StayOnTop { get; set; } = true;
        /// <summary>When true, apply <see cref="GetSmartContentSize"/> once when the panel is first undocked to an OS window.</summary>
        [Browsable(false)]
        public bool SmartResize { get; set; }
        public bool IsResizing => _isResizing;

        public WindowResizeEdges GetActiveResizeEdges() =>
            _isResizing ? _resizeEdges : WindowResizeEdges.None;
        
        [ShowInEditor]
        [Category("Window")]
        public bool ShowCloseButton { get; set; } = true;

        [ShowInEditor]
        [Category("Window")]
        public bool ShowMaximizeButton { get; set; } = false;

        [ShowInEditor]
        [Category("Window")]
        public bool ShowMinimizeButton { get; set; } = false;

        [ShowInEditor]
        [Category("Window")]
        public bool ShowShadow { get; set; } = true;
        
        [Browsable(false)]
        public bool GlassTitleBar { get; set; } = true;
        [Browsable(false)]
        public bool GlassContent { get; set; } = true;

        [ShowInEditor]
        [Category("Window")]
        public float FooterHeight { get; set; } = 0;

        [ShowInEditor]
        [Category("Window")]
        public bool EnableScrollbar
        {
            get => _scrollContainer != null && _scrollContainer.AllowScrolling;
            set { if (_scrollContainer != null) _scrollContainer.AllowScrolling = value; }
        }

        [Browsable(false)]
        public bool DisableScrollbar
        {
            get => _scrollContainer != null && _scrollContainer.ForceDisableScrollbar;
            set { if (_scrollContainer != null) _scrollContainer.ForceDisableScrollbar = value; }
        }
        
        private Vector4? _backgroundColorTop;
        [ShowInEditor]
        [Category("Appearance")]
        public Vector4 BackgroundColorTop
        {
            get
            {
                if (_backgroundColorTop.HasValue)
                {
                    if (_backgroundColor.HasValue)
                    {
                        var val = _backgroundColor.Value;
                        if ((val.X == 0.12f && val.Y == 0.12f && val.Z == 0.15f) ||
                            (val.X == 0.2f && val.Y == 0.2f && val.Z == 0.2f) ||
                            (val.X == 0.08f && val.Y == 0.08f && val.Z == 0.1f) ||
                            (val.X == 0.12f && val.Y == 0.12f && val.Z == 0.12f) ||
                            (val.X == 0.1f && val.Y == 0.1f && val.Z == 0.12f) ||
                            (val.X == 0.15f && val.Y == 0.15f && val.Z == 0.18f))
                        {
                            return GameUI.CurrentTheme.WindowBgColorTop;
                        }
                    }
                    return _backgroundColorTop.Value;
                }
                return GameUI.CurrentTheme.WindowBgColorTop;
            }
            set => _backgroundColorTop = value;
        }

        private Vector4? _backgroundColorBottom;
        [ShowInEditor]
        [Category("Appearance")]
        public Vector4 BackgroundColorBottom
        {
            get
            {
                if (_backgroundColorBottom.HasValue)
                {
                    if (_backgroundColor.HasValue)
                    {
                        var val = _backgroundColor.Value;
                        if ((val.X == 0.12f && val.Y == 0.12f && val.Z == 0.15f) ||
                            (val.X == 0.2f && val.Y == 0.2f && val.Z == 0.2f) ||
                            (val.X == 0.08f && val.Y == 0.08f && val.Z == 0.1f) ||
                            (val.X == 0.12f && val.Y == 0.12f && val.Z == 0.12f) ||
                            (val.X == 0.1f && val.Y == 0.1f && val.Z == 0.12f) ||
                            (val.X == 0.15f && val.Y == 0.15f && val.Z == 0.18f))
                        {
                            return GameUI.CurrentTheme.WindowBgColorBottom;
                        }
                    }
                    return _backgroundColorBottom.Value;
                }
                return GameUI.CurrentTheme.WindowBgColorBottom;
            }
            set => _backgroundColorBottom = value;
        }
        
        private Vector4? _backgroundColor;
        [ShowInEditor]
        [Category("Appearance")]
        public new Vector4 BackgroundColor
        {
            get
            {
                if (_backgroundColor.HasValue)
                {
                    var val = _backgroundColor.Value;
                    if ((val.X == 0.12f && val.Y == 0.12f && val.Z == 0.15f) ||
                        (val.X == 0.2f && val.Y == 0.2f && val.Z == 0.2f) ||
                        (val.X == 0.08f && val.Y == 0.08f && val.Z == 0.1f) ||
                        (val.X == 0.12f && val.Y == 0.12f && val.Z == 0.12f) ||
                        (val.X == 0.1f && val.Y == 0.1f && val.Z == 0.12f) ||
                        (val.X == 0.15f && val.Y == 0.15f && val.Z == 0.18f))
                    {
                        return GameUI.CurrentTheme.BackgroundColor;
                    }
                    return val;
                }
                return GameUI.CurrentTheme.BackgroundColor;
            }
            set
            {
                _backgroundColor = value;
                _backgroundColorTop = new Vector4(Math.Min(1.0f, value.X * 1.1f), Math.Min(1.0f, value.Y * 1.1f), Math.Min(1.0f, value.Z * 1.1f), value.W);
                _backgroundColorBottom = new Vector4(value.X * 0.75f, value.Y * 0.75f, value.Z * 0.75f, value.W);
            }
        }

        private Vector4? _titleBarColorTop;
        public Vector4 TitleBarColorTop
        {
            get => _titleBarColorTop ?? GameUI.CurrentTheme.WindowTitleBarColorTop;
            set => _titleBarColorTop = value;
        }

        private Vector4? _titleBarColorBottom;
        public Vector4 TitleBarColorBottom
        {
            get => _titleBarColorBottom ?? GameUI.CurrentTheme.WindowTitleBarColorBottom;
            set => _titleBarColorBottom = value;
        }
        
        private Vector4? _titleBarColor;
        [ShowInEditor]
        [Category("Appearance")]
        public Vector4 TitleBarColor
        {
            get => _titleBarColor ?? new Vector4(0.1f, 0.1f, 0.1f, 1.0f);
            set
            {
                _titleBarColor = value;
                _titleBarColorTop = new Vector4(Math.Min(1.0f, value.X * 1.2f), Math.Min(1.0f, value.Y * 1.2f), Math.Min(1.0f, value.Z * 1.2f), value.W);
                _titleBarColorBottom = new Vector4(value.X * 0.8f, value.Y * 0.8f, value.Z * 0.8f, value.W);
            }
        }

        private Vector4? _borderColor;
        [ShowInEditor]
        [Category("Appearance")]
        public Vector4 BorderColor
        {
            get
            {
                if (_borderColor.HasValue)
                {
                    var val = _borderColor.Value;
                    if (val.X == 0.5f && val.Y == 0.5f && val.Z == 0.5f && val.W == 1.0f)
                    {
                        return GameUI.CurrentTheme.WindowBorderColor;
                    }
                    return val;
                }
                return GameUI.CurrentTheme.WindowBorderColor;
            }
            set => _borderColor = value;
        }
        
        public Action? OnClose { get; set; }

        /// <summary>
        /// User-initiated close (title X / OS host close). Hides the window, invokes
        /// <see cref="OnClose"/>, and marks the dock layout dirty so autosave drops it.
        /// </summary>
        public void CloseFromUser()
        {
            // Docked tabs: remove from the dock tree so siblings reclaim space, then autosave.
            if (Parent is EditorTabGroup group)
            {
                int idx = group.Windows.IndexOf(this);
                if (idx >= 0)
                {
                    group.CloseTab(idx);
                    return;
                }
            }

            IsVisible = false;
            IsEnabled = false;
            OnClose?.Invoke();
            NotifyLayoutClosed();
        }

        /// <summary>Ask the dock manager to re-save layout without this (now closed) window.</summary>
        public void NotifyLayoutClosed()
        {
            WindowDockManager? dock = OwnerUI?.Dock;
            if (dock == null)
            {
                UIControl? curr = Parent;
                while (curr != null)
                {
                    if (curr is WindowDockManager d)
                    {
                        dock = d;
                        break;
                    }
                    curr = curr.Parent;
                }
            }

            dock?.FlagLayoutDirty();
        }

        // --- Components ---
        protected IButton _closeBtn;
        protected IButton _maxBtn;
        protected IButton _minBtn;
        protected IScrollContainer _scrollContainer;
        protected UIControl _contentRoot;
        
        private IMainMenu? _mainMenu;
        public IMainMenu? MainMenu 
        { 
            get => _mainMenu;
            set 
            { 
                if (_mainMenu == value) return;
                if (_mainMenu != null) base.RemoveChild(_mainMenu); 
                _mainMenu = value; 
                if (_mainMenu != null) 
                {
                    _mainMenu.IsInternal = true;
                    base.AddChild(_mainMenu); 
                }
            }
        }
        
        private IToolBar? _toolBar;
        public IToolBar? ToolBar 
        { 
            get => _toolBar;
            set 
            { 
                if (_toolBar == value) return;
                if (_toolBar != null) base.RemoveChild(_toolBar); 
                _toolBar = value; 
                if (_toolBar != null) 
                {
                    _toolBar.IsInternal = true;
                    base.AddChild(_toolBar); 
                }
            }
        }

        /// <summary>When false, the window is omitted from saved dock layouts (e.g. ephemeral document tabs).</summary>
        public virtual bool PersistInLayout => true;

        /// <summary>Optional path used to restore document windows (e.g. .cs file path).</summary>
        public virtual string? LayoutRestorePath => null;

        // --- Docking & Tabbing ---
        public List<IWindow> DockedEntries { get; } = new List<IWindow>();
        public int ActiveDockIndex { get; set; } = -1;
        public bool IsDockedGuest => Parent is IWindow;
        public bool IsDocked => Parent is WindowDockManager || Parent is ISplitter || Parent is EditorTabGroup;
        /// <summary>Panel is hosted in its own OS window (see FloatingWindowManager).</summary>
        public bool IsExternalFloating { get; internal set; }
        public bool IsExternalPanelDragging => IsExternalFloating && _isDragging;

        /// <summary>Window-local grab point while dragging (matches in-main floating behavior).</summary>
        public Vector2 DragOffset => _dragOffset;
        public bool IsTabbed { get; set; } = false;

        /// <summary>
        /// When true, <see cref="Size"/> is content-only (title bar hidden while docked in a tab group).
        /// </summary>
        public bool SizeExcludesTitleBar { get; set; }

        /// <summary>Expands <see cref="Size"/> to include the virtual title bar for floating/OS layout.</summary>
        public void ApplyExternalFloatingSize()
        {
            if (!SizeExcludesTitleBar) return;
            Size = new Vector2(Size.X, Size.Y + TitleBarHeight);
            SizeExcludesTitleBar = false;
        }

        /// <summary>Client size for an OS floating host, accounting for docked content-only layout.</summary>
        public Vector2 GetExternalFloatingSize()
        {
            float w = Math.Max(EffectiveMinWidth, Size.X);
            float h = Size.Y;
            if (SizeExcludesTitleBar)
                h += TitleBarHeight;
            return new Vector2(w, Math.Max(EffectiveMinHeight, h));
        }

        /// <summary>Desired client size for one-time <see cref="SmartResize"/> on undock; null keeps current size.</summary>
        public virtual Vector2? GetSmartContentSize() => null;

        /// <summary>
        /// Force layout and expand height so documentation screenshots show full dialog content
        /// (including content that would otherwise sit behind a scrollbar).
        /// </summary>
        public void PrepareForDocsCapture(float maxHeight = 1400f)
        {
            IsVisible = true;
            IsEnabled = true;
            LayoutControls();

            float contentH = _contentRoot != null ? _contentRoot.GetContentHeight() : 0f;
            float chrome = GetContentOffset() + FooterHeight + 4f;
            float needed = chrome + contentH;
            if (needed > Size.Y + 0.5f)
            {
                Size = new Vector2(Size.X, MathF.Min(maxHeight, MathF.Max(Size.Y, needed)));
                DisableScrollbar = true;
                LayoutControls();
            }

            OnUpdate(new FrameEventArgs(0.016));
        }

        /// <summary>Hit-test resize grips in window-local coordinates.</summary>
        public WindowResizeEdges GetResizeEdgesAt(Vector2 localMouse) =>
            CanUseEdgeResize() ? HitTestResizeEdges(localMouse) : WindowResizeEdges.None;

        public float TabHeight => 30f;
        
        // --- State ---
        private string? _originalTitle;
        public void RebuildTitle()
        {
             if (ActiveDockIndex == -1) Title = _originalTitle ?? Title;
             else if (ActiveDockIndex >= 0 && ActiveDockIndex < DockedEntries.Count) Title = DockedEntries[ActiveDockIndex].Title;
        }
        private bool _isDragging;
        private bool _isResizing;
        private bool _isTabDragging;
        private bool _isDockDragging;
        private Vector2 _dragStartPos;
        private Vector2 _dragOffset;
        private Vector2 _resizeStartSize;
        private Vector2 _resizeStartMouse;
        private Vector2 _resizeStartScreenMouse;
        private Vector2 _resizeStartPosition;
        private Vector2 _resizeHostStartScreen;
        private WindowResizeEdges _resizeEdges;
        
        private static Shader? _blurShader;
        private Tex2D? _glassTexture;

        public IWindow()
        {
            AcceptsChildren = true;
            CanBeEdited = true;
            ClipsContent = true;

            // Initialize Title Buttons
            _closeBtn = CreateChromeButton("X", new Vector4(0.8f, 0.2f, 0.2f, 0.8f), "Close", ProceduralIcons.Close);
            _closeBtn.OnClick = () =>
            {
                if (DragsOSWindow && OwnerUI?.Host != null)
                    OwnerUI.Host.Close();
                else
                    CloseFromUser();
            };
            
            _maxBtn = CreateChromeButton("[]", new Vector4(0.3f, 0.3f, 0.3f, 0.8f), "Maximize");
            _maxBtn.OnClick = () => { if (DragsOSWindow && OwnerUI?.Host != null) OwnerUI.Host.WindowState = OwnerUI.Host.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; };
            
            _minBtn = CreateChromeButton("_", new Vector4(0.3f, 0.3f, 0.3f, 0.8f), "Minimize");
            _minBtn.OnClick = () => { if (DragsOSWindow && OwnerUI?.Host != null) OwnerUI.Host.WindowState = WindowState.Minimized; };

            // Content Structure
            _contentRoot = new UIControl { Name = "ContentRoot", IsInternal = true, CanBeEdited = false };
            _scrollContainer = new IScrollContainer { Name = "WindowScroller", IsInternal = true, CanBeEdited = false };
            _scrollContainer.SetContent(_contentRoot);
            
            base.AddChild((Vivid3D.World.GameObject)_scrollContainer);
            base.AddChild((Vivid3D.World.GameObject)_closeBtn);
            base.AddChild((Vivid3D.World.GameObject)_maxBtn);
            base.AddChild((Vivid3D.World.GameObject)_minBtn);
        }

        private IButton CreateChromeButton(string text, Vector4 color, string tooltip, Tex2D? icon = null)
        {
            bool glyph = icon != null;
            return new IButton
            {
                Text = glyph ? "" : text,
                Icon = icon,
                IconOnly = glyph,
                TintIcon = true,
                HoverIconScale = 1.0f,
                IsInternal = true,
                CanBeEdited = false,
                Size = glyph ? new Vector2(22, 22) : new Vector2(20, 16),
                Color = color,
                HoverColor = color * 1.2f,
                TextColor = Vector4.One,
                TextScale = 0.7f,
                Tooltip = tooltip
            };
        }

        public float GetContentOffset()
        {
            float offset = (IsTabbed || IsDockedGuest) ? 0 : (ShowTitleBar ? TitleBarHeight : 0);
            if (MainMenu != null && MainMenu.IsVisible) offset += MainMenu.Size.Y;
            // Only add toolbar height if we are actually rendering the host's toolbar
            if (ActiveDockIndex == -1 && ToolBar != null && ToolBar.IsVisible) offset += ToolBar.Size.Y;
            return offset;
        }

        public override void AddChild(Vivid3D.World.GameObject child, bool preserveWorldTransform = false)
        {
            if (child is UIControl uiChild && uiChild.IsCosmeticBackdrop)
            {
                base.AddChild(child, preserveWorldTransform);
                return;
            }

            if (child is UIControl ui && !ui.IsInternal)
                _contentRoot.AddChild(ui, preserveWorldTransform);
            else
                base.AddChild(child, preserveWorldTransform);
        }

        public void AddChild(UIControl child)
        {
            AddChild((Vivid3D.World.GameObject)child, false);
        }

        protected virtual void LayoutControls()
        {
            float offset = GetContentOffset();
            float titleY = (IsTabbed || IsDockedGuest) ? 0 : (ShowTitleBar ? TitleBarHeight : 0);
            bool noTabActive = ActiveDockIndex < 0;

            // Layout Menus
            if (MainMenu != null)
            {
                MainMenu.IsVisible = noTabActive;
                MainMenu.Position = new Vector2(1, titleY);
                MainMenu.Size = new Vector2(Size.X - 2, MainMenu.Size.Y);
            }
            if (ToolBar != null)
            {
                ToolBar.IsVisible = noTabActive;
                float tbY = titleY + (MainMenu != null && MainMenu.IsVisible ? MainMenu.Size.Y : 0);
                ToolBar.Position = new Vector2(1, tbY);
                ToolBar.Size = new Vector2(Size.X - 2, ToolBar.Size.Y);
            }

            // Layout Content Scroller
            _scrollContainer.IsVisible = noTabActive;
            _scrollContainer.Position = new Vector2(1, offset);
            _scrollContainer.Size = new Vector2(Size.X - 2, Math.Max(0, Size.Y - offset - FooterHeight));
            LayoutContentRoot();

            // Layout Chrome Buttons
            float bx = Size.X - 5;
            _closeBtn.IsVisible = ShowCloseButton && !IsTabbed && !IsDockedGuest;
            if (_closeBtn.IsVisible) { _closeBtn.Position = new Vector2(bx - _closeBtn.Size.X, (TitleBarHeight - _closeBtn.Size.Y) / 2); bx -= _closeBtn.Size.X + 4; }
            _maxBtn.IsVisible = ShowMaximizeButton && !IsTabbed && !IsDockedGuest;
            if (_maxBtn.IsVisible) { _maxBtn.Position = new Vector2(bx - _maxBtn.Size.X, (TitleBarHeight - _maxBtn.Size.Y) / 2); bx -= 22; }
            _minBtn.IsVisible = ShowMinimizeButton && !IsTabbed && !IsDockedGuest;
            if (_minBtn.IsVisible) { _minBtn.Position = new Vector2(bx - _minBtn.Size.X, (TitleBarHeight - _minBtn.Size.Y) / 2); bx -= 22; }
        }

        private void LayoutContentRoot()
        {
            _scrollContainer.UpdateLayout();

            float viewportW = _scrollContainer.ContentViewportWidth;
            float viewportH = _scrollContainer.Size.Y;

            foreach (var child in _contentRoot.Children)
            {
                if (child is not UIControl ui || !ui.IsVisible)
                    continue;
                if (ui.ManagesOwnSize || ui.IsCosmeticBackdrop)
                    continue;

                // Only layout boxes fill / stretch to the client area and then
                // split space among their own children. Free-placed controls
                // (TextPanel, IImage, TextButton, …) keep designer size/position.
                if (IsFillLayoutBox(ui))
                {
                    if (Math.Abs(ui.Size.X - viewportW) > 0.5f || Math.Abs(ui.Size.Y - viewportH) > 0.5f)
                        ui.Size = new Vector2(viewportW, viewportH);
                    if (ui is IVBox vbox) vbox.RecalculateLayout();
                    else if (ui is IHBox hbox) hbox.RecalculateLayout();
                    continue;
                }

                if (ui is IVBox or IHBox)
                {
                    float childH = Math.Max(ui.Size.Y, ui.GetContentHeight());
                    if (Math.Abs(ui.Size.X - viewportW) > 0.5f || childH > ui.Size.Y + 0.5f)
                        ui.Size = new Vector2(viewportW, childH);
                    if (ui is IVBox vbox) vbox.RecalculateLayout();
                    else if (ui is IHBox hbox) hbox.RecalculateLayout();
                }
            }

            float contentH = _contentRoot.GetContentHeight();
            _contentRoot.Size = new Vector2(viewportW, Math.Max(viewportH, contentH));
        }

        private static bool IsFillLayoutBox(UIControl ui)
        {
            return (ui is IVBox vbox && vbox.AutoSizeChildren)
                || (ui is IHBox hbox && hbox.AutoSizeChildren);
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            LayoutControls();
            base.OnUpdate(args);
            
            // Manage Docked Tabs visibility and layout
            for (int i = 0; i < DockedEntries.Count; i++)
            {
                var win = DockedEntries[i];
                if (i == ActiveDockIndex)
                {
                    win.IsVisible = true;
                    float offset = GetContentOffset();
                    win.Position = new Vector2(1, offset);
                    win.Size = new Vector2(Size.X - 2, Math.Max(0, Size.Y - offset - 1));
                }
                else
                {
                    win.IsVisible = false;
                }
            }
        }

        public override bool ProcessInput(bool inputConsumed = false)
        {
            if (!IsVisible || !IsEnabled) return false;
            UpdateLocalMouseHit();

            // Handle Drag/Resize Lock
            if (_isDragging || _isResizing || _isDockDragging || _isTabDragging)
            {
                if (GameInput.IsButtonReleased((int)MouseButton.Left))
                {
                    if (_isDragging && !DragsOSWindow)
                    {
                        if (IsExternalFloating)
                            FloatingWindowManager.PrepareExternalDrop(this);
                        TryDropOnTarget();
                        if (IsExternalFloating)
                            FloatingWindowManager.EndExternalPanelDrag(this);
                    }
                    _isDragging = _isResizing = _isTabDragging = _isDockDragging = false;
                    GameUI.MouseLockedControl = null;
                    if (!IsExternalFloating)
                        GameUI.EndDrag();
                    else if (GameUI.DragData == this)
                        GameUI.EndDrag();
                }
                else if (_isResizing)
                {
                    // Screen delta avoids jitter when left/top resize moves the OS window under a stationary cursor.
                    Vector2 delta = UiCoordinates.GetCursorScreenPosition() - _resizeStartScreenMouse;
                    ApplyResizeDrag(delta);
                }
                else if (_isDragging && !DragsOSWindow)
                {
                    if (IsExternalFloating)
                    {
                        // Position stays at origin inside the OS host; the host moves instead.
                        Position = Vector2.Zero;
                    }
                    else
                    {
                        Position = GameInput.MousePosition - _dragOffset;
                        TryDropOnTarget();
                    }
                }
                else if (_isDockDragging)
                {
                    if (Vector2.Distance(LocalMouseHit, _dragStartPos) > 10f)
                    {
                        UndockFromDockSystem();
                        _isDockDragging = false;
                    }
                }
                else if (_isTabDragging)
                {
                    if (Vector2.Distance(LocalMouseHit, _dragStartPos) > 10f)
                    {
                        UndockTab(ActiveDockIndex);
                        _isTabDragging = false;
                    }
                }
                return true;
            }

            // Priority 2: Edge/corner resize. Title-bar interior is not a Top grip (corners still are).
            // Interactive controls under the pointer (buttons, inputs, …) win over edge grips so
            // bottom/side controls near the frame stay clickable.
            // Designer-canvas windows (GUI designer) use the transform gizmo instead.
            if (!inputConsumed && CanUseEdgeResize() && !IsDesignerCanvasWindow())
            {
                WindowResizeEdges edges = HitTestResizeEdges(LocalMouseHit);
                if (edges != WindowResizeEdges.None)
                {
                    UIControl? deep = FindDeepestControlAtPointer();
                    bool interactiveBlocks = deep != null && deep != this && IsInteractiveResizeBlocker(deep);
                    if (!interactiveBlocks)
                    {
                        UpdateResizeCursor(edges);
                        GameUI.HoveredControl = this;
                        if (GameInput.IsButtonPressed((int)MouseButton.Left))
                        {
                            _isResizing = true;
                            _resizeEdges = edges;
                            _resizeStartSize = Size;
                            _resizeStartMouse = LocalMouseHit;
                            _resizeStartScreenMouse = UiCoordinates.GetCursorScreenPosition();
                            _resizeStartPosition = Position;
                            if (IsExternalFloating && FloatingWindowManager.TryGetHost(this, out var host))
                                _resizeHostStartScreen = new Vector2(host.ScreenLocation.X, host.ScreenLocation.Y);
                            GameUI.MouseLockedControl = this;
                            return true;
                        }
                        return true;
                    }

                    ClearResizeCursorKind();
                }
                else
                {
                    ClearResizeCursorKind();
                }
            }

            // Priority 3: TitleBar (Tab switching / Drag)
            if (!inputConsumed && ShowTitleBar && !IsTabbed && !IsDockedGuest)
            {
                if (LocalMouseHit.Y >= 0 && LocalMouseHit.Y <= TitleBarHeight && LocalMouseHit.X >= 0 && LocalMouseHit.X <= Size.X)
                {
                    // Check Titlebar Chrome Buttons first so they get hover/clicks and aren't intercepted by the TitleBar drag
                    if (_closeBtn != null && _closeBtn.IsVisible && _closeBtn.ProcessInput(inputConsumed))
                        return true;
                    if (_maxBtn != null && _maxBtn.IsVisible && _maxBtn.ProcessInput(inputConsumed))
                        return true;
                    if (_minBtn != null && _minBtn.IsVisible && _minBtn.ProcessInput(inputConsumed))
                        return true;

                    // Tab Switching check
                    if (DockedEntries.Count > 0)
                    {
                        float tx = 0;
                        for (int i = -1; i < DockedEntries.Count; i++)
                        {
                            string t = i == -1 ? (_originalTitle ?? Title) : DockedEntries[i].Title;
                            float tw = (GameUI.CurrentFont?.MeasureString(t, 0.7f).X ?? 80f) + 24;
                            if (LocalMouseHit.X >= tx && LocalMouseHit.X < tx + tw)
                            {
                                if (GameInput.IsButtonPressed((int)MouseButton.Left)) 
                                { 
                                    if (ActiveDockIndex != i)
                                        OwnerUI?.Dock?.FlagLayoutDirty();
                                    ActiveDockIndex = i; 
                                    _isTabDragging = true; 
                                    _dragStartPos = LocalMouseHit;
                                    GameUI.MouseLockedControl = this;
                                    return true; 
                                }
                            }
                            tx += tw;
                        }
                    }

                    if (GameInput.IsButtonPressed((int)MouseButton.Left))
                    {
                        if (IsDesignerCanvasWindow())
                        {
                            OwnerUI?.OnControlSelected?.Invoke(this);
                            return true;
                        }

                        if (IsDraggable)
                        {
                            _isDragging = true;
                            _dragOffset = LocalMouseHit;
                            GameUI.MouseLockedControl = this;
                            if (!DragsOSWindow) GameUI.StartDrag(this, this, null);
                        }
                        else if (IsDocked)
                        {
                            _isDockDragging = true;
                            _dragStartPos = LocalMouseHit;
                            GameUI.MouseLockedControl = this;
                        }
                        return true;
                    }
                    return true;
                }
            }

            // Priority 4: Standard UI Hierarchy Processing (Children + Self Events)
            // This ensures that all components (MainMenu, ToolBar, Scroller) are processed 
            // in their correct Z-order and that standard events (OnMouseDown, OnMouseWheel) 
            // are fired for the window itself (crucial for Viewport interaction).
            return base.ProcessInput(inputConsumed);
        }

        public override void OnMouseMove(Vector2 position)
        {
            base.OnMouseMove(position);
            if (_isTabDragging && Vector2.Distance(LocalMouseHit, _dragStartPos) > 10f)
            {
                UndockTab(ActiveDockIndex);
                _isTabDragging = false;
            }

            if (_isDockDragging && Vector2.Distance(LocalMouseHit, _dragStartPos) > 10f)
            {
                UndockFromDockSystem();
                _isDockDragging = false;
            }

            if (_isDragging && DragsOSWindow && OwnerUI?.Host != null)
            {
                OwnerUI.Host.Location += new Vector2i((int)GameInput.ScreenMouseDeltaX, (int)GameInput.ScreenMouseDeltaY);
            }
        }

        /// <summary>
        /// Editor windows render their content through the fast 2D GUI path (see docs/FastGui.md): one CPU clip,
        /// translate-only transforms, culling, one batch. Never used for game/play UIs (they need TDRotation) or
        /// GUI-designer canvases; set false to force the legacy path for one window.
        /// </summary>
        public bool FastGui { get; set; } = true;

        private bool UseFastGui =>
            FastGui && FastGuiEnabled && Rotation == 0f && TDRotation == Vector3.Zero
            && OwnerUI != null && !OwnerUI.UseGameChrome && !OwnerUI.IsEditorMode;

        public override void OnRender(Draw2D renderer, Font? font)
        {
            if (!IsVisible) return;
            Vector2 absPos = GetAbsolutePosition();
            float radius = VisualCornerRadius;
            bool dockedPane = IsTabbed || IsDocked || IsDockedGuest;

            // 1. Drop shadow — bottom/right overhang only. A full offset rounded rect of
            // Size fills the transparent BR AABB notch (other corners stay clear).
            if (ShowShadow && !IsTabbed && !IsDockedGuest)
                DrawWindowDropShadow(renderer, radius);

            var theme = GameUI.CurrentTheme;
            Vector4 bgTop = BackgroundColorTop;
            Vector4 bgBottom = BackgroundColorBottom;
            Vector4 titleTop = TitleBarColorTop;
            Vector4 titleBottom = TitleBarColorBottom;
            Vector4 borderColor = BorderColor;
            if (theme.FlatChrome && !IsTabbed && !IsDockedGuest)
            {
                bgTop = theme.PropHeaderNormalColor;
                bgBottom = bgTop;
                titleTop = bgTop;
                titleBottom = bgTop;
            }

            // Docked panes fill the slot edge-to-edge (no floating rounded card look).
            if (dockedPane || radius < 0.5f)
                renderer.DrawRectGradientVertical(Vector2.Zero, Size, bgTop, bgBottom, null);
            else
                renderer.DrawRoundedRectGradientVertical(Vector2.Zero, Size, bgTop, bgBottom, radius);

            // 3. Title Bar / Tabs
            // Sharp title rects poke past the rounded body at the top corners — draw a
            // rounded title band (scissored to TitleBarHeight so the bottom stays sharp).
            if (ShowTitleBar && !IsTabbed && !IsDockedGuest)
            {
                float titleR = Math.Min(radius, TitleBarHeight);
                if (titleR >= 0.5f)
                {
                    renderer.PushScissor(Vector2.Zero, new Vector2(Size.X, TitleBarHeight));
                    renderer.DrawRoundedRectGradientVertical(
                        Vector2.Zero,
                        new Vector2(Size.X, TitleBarHeight + titleR),
                        titleTop,
                        titleBottom,
                        titleR);
                    renderer.PopScissor();
                }
                else
                {
                    renderer.DrawRectGradientVertical(Vector2.Zero, new Vector2(Size.X, TitleBarHeight), titleTop, titleBottom, null);
                }
                renderer.DrawLine(new Vector2(0, TitleBarHeight - 1), new Vector2(Size.X, TitleBarHeight - 1),
                    theme.FlatChrome ? theme.TabBarSeparatorColor : new Vector4(0.4f, 0.4f, 0.4f, 0.5f));
                
                if (DockedEntries.Count > 0)
                {
                    float tx = 0;
                    for (int i = -1; i < DockedEntries.Count; i++)
                    {
                        string t = i == -1 ? (_originalTitle ?? Title) : DockedEntries[i].Title;
                        float tw = (font?.MeasureString(t, 0.7f).X ?? 80f) + 24;
                        bool active = (i == ActiveDockIndex);
                        
                        Vector4 tabColorTop = active ? theme.TabActiveTopColor : theme.TabInactiveTopColor;
                        Vector4 tabColorBottom = active ? theme.TabActiveBottomColor : theme.TabInactiveBottomColor;
                        renderer.DrawRoundedRectGradientVertical(new Vector2(tx, 0), new Vector2(tw, TitleBarHeight), tabColorTop, tabColorBottom, 4f);
                        if (active) renderer.DrawRect(new Vector2(tx, 0), new Vector2(tw, 2), theme.TabActiveHeaderLineColor, null);
                        
                        font?.DrawString(renderer, t, new Vector2(tx + 12, TitleBarHeight / 2 + font.Ascent * 0.7f / 2), 0.7f, active ? theme.TabActiveTextColor : theme.TabInactiveTextColor);
                        tx += tw;
                    }
                }
                else
                {
                    float titleX = 10f;
                    // Play/game chrome has no editor app icon. A window can still set Icon explicitly.
                    Tex2D? icon = OwnerUI != null && OwnerUI.UseGameChrome ? _icon : Icon;
                    if (icon != null)
                    {
                        float iconY = (TitleBarHeight - FloatingTitleIconSize) * 0.5f;
                        renderer.DrawRect(
                            new Vector2(titleX, iconY),
                            new Vector2(FloatingTitleIconSize, FloatingTitleIconSize),
                            Vector4.One,
                            icon);
                        titleX += FloatingTitleIconSize + FloatingTitleIconPad;
                    }

                    font?.DrawString(
                        renderer,
                        Title,
                        new Vector2(titleX, TitleBarHeight / 2 + font.Ascent * 0.85f / 2),
                        0.85f,
                        theme.WindowTitleTextColor);
                }
            }

            // 4. Chrome Overlays (Outline and resize grips)
            // We draw this BEFORE children to avoid stencil contamination from nested child scissors
            if (!IsTabbed && !IsDockedGuest)
            {
                renderer.DrawRoundedRectOutline(Vector2.Zero, Size, borderColor, radius, 1f);
                // Edge resize hit-test stays; no painted grips (they read as corner artifacts).
            }

            // 5. Standard UI Hierarchy Rendering (Children)
            // We render the scroller LAST so it sits on top, but we render other children 
            // (like internal chrome buttons) FIRST so they aren't clipped by the scroller's stencil.
            var windowChildren = Children;
            for (int i = 0; i < windowChildren.Count; i++)
            {
                if (windowChildren[i] is UIControl uiChild && uiChild.IsVisible && uiChild != _scrollContainer && !uiChild.IsCosmeticBackdrop)
                {
                    uiChild.Render(renderer, font);
                }
            }

            // Finally, render the scroller
            if (_scrollContainer != null && _scrollContainer.IsVisible)
            {
                _scrollContainer.FastSection = UseFastGui;
                _scrollContainer.Render(renderer, font);
            }
        }

        private bool CanUseEdgeResize() =>
            !NoResizing && (IsResizable || IsExternalFloating) && !IsTabbed && !IsDockedGuest;

        /// <summary>
        /// True when this window lives on a GUI-designer canvas. Native title-bar drag
        /// uses screen mouse coords and jumps; move/resize go through the designer gizmo.
        /// </summary>
        private bool IsDesignerCanvasWindow() => OwnerUI != null && OwnerUI.IsEditorMode;

        private WindowResizeEdges HitTestResizeEdges(Vector2 local)
        {
            bool left = local.X >= 0 && local.X <= ResizeEdgeGrip;
            bool right = local.X >= Size.X - ResizeEdgeGrip && local.X <= Size.X;
            bool top = local.Y >= 0 && local.Y <= ResizeEdgeGrip;
            bool bottom = local.Y >= Size.Y - ResizeEdgeGrip && local.Y <= Size.Y;

            // Title bar owns move/drag. Pure Top resize across the title shows the NS cursor
            // and steals clicks — only keep Top when combined with Left/Right (corner grips).
            if (ShowTitleBar && !IsTabbed && !IsDockedGuest
                && local.Y >= 0 && local.Y <= TitleBarHeight
                && !(left || right))
            {
                top = false;
            }

            WindowResizeEdges edges = WindowResizeEdges.None;
            if (left) edges |= WindowResizeEdges.Left;
            if (right) edges |= WindowResizeEdges.Right;
            if (top) edges |= WindowResizeEdges.Top;
            if (bottom) edges |= WindowResizeEdges.Bottom;
            return edges;
        }

        /// <summary>
        /// Deepest visible/enabled descendant under the current pointer (window-local hit already updated).
        /// </summary>
        private UIControl? FindDeepestControlAtPointer()
        {
            UIControl? best = null;
            FindDeepestControlAtPointerCore(this, ref best);
            return best;
        }

        private static void FindDeepestControlAtPointerCore(UIControl root, ref UIControl? best)
        {
            if (!root.IsVisible)
                return;

            // Disabled buttons/inputs must still win against edge grips (otherwise the NS/WE
            // cursor appears over them and clicks never reach OnClick when re-enabled).
            bool allowDisabledHit = root is TextButton || root is TextInput || root.OnClick != null;
            if (!root.IsEnabled && !allowDisabledHit)
                return;

            if (!root.UpdateLocalMouseHit())
                return;

            best = root;
            for (int i = root.Children.Count - 1; i >= 0; i--)
            {
                if (root.Children[i] is UIControl child)
                    FindDeepestControlAtPointerCore(child, ref best);
            }
        }

        private static bool IsInteractiveResizeBlocker(UIControl c)
        {
            if (c is TextButton or TextInput or ISlider)
                return true;
            if (c.OnClick != null)
                return true;
            if (c.DragContent != null)
                return true;
            return false;
        }

        private void ClearResizeCursorKind()
        {
            if (CursorKind is UICursorKind.SizeWestEast
                or UICursorKind.SizeNorthSouth
                or UICursorKind.SizeNorthWestSouthEast
                or UICursorKind.SizeNorthEastSouthWest)
            {
                CursorKind = null;
            }
        }

        private void ApplyResizeDrag(Vector2 delta)
        {
            float newW = _resizeStartSize.X;
            float newH = _resizeStartSize.Y;

            if ((_resizeEdges & WindowResizeEdges.Right) != 0) newW += delta.X;
            if ((_resizeEdges & WindowResizeEdges.Left) != 0) newW -= delta.X;
            if ((_resizeEdges & WindowResizeEdges.Bottom) != 0) newH += delta.Y;
            if ((_resizeEdges & WindowResizeEdges.Top) != 0) newH -= delta.Y;

            newW = Math.Max(EffectiveMinWidth, newW);
            newH = Math.Max(EffectiveMinHeight, newH);
            Size = new Vector2(newW, newH);

            if (IsExternalFloating)
            {
                var screenPos = _resizeHostStartScreen;
                if ((_resizeEdges & WindowResizeEdges.Left) != 0)
                    screenPos.X += _resizeStartSize.X - newW;
                if ((_resizeEdges & WindowResizeEdges.Top) != 0)
                    screenPos.Y += _resizeStartSize.Y - newH;
                FloatingWindowManager.SetHostBounds(this, screenPos, new Vector2(newW, newH));
            }
            else if (Parent == null && !IsDocked && !IsTabbed)
            {
                Vector2 pos = _resizeStartPosition;
                if ((_resizeEdges & WindowResizeEdges.Left) != 0)
                    pos.X += _resizeStartSize.X - newW;
                if ((_resizeEdges & WindowResizeEdges.Top) != 0)
                    pos.Y += _resizeStartSize.Y - newH;
                Position = pos;
            }
        }

        private void UpdateResizeCursor(WindowResizeEdges edges)
        {
            if (IsExternalFloating) return;

            bool horizontal = (edges & (WindowResizeEdges.Left | WindowResizeEdges.Right)) != 0;
            bool vertical = (edges & (WindowResizeEdges.Top | WindowResizeEdges.Bottom)) != 0;
            if (horizontal && !vertical)
                CursorKind = UICursorKind.SizeWestEast;
            else if (vertical && !horizontal)
                CursorKind = UICursorKind.SizeNorthSouth;
            else if (horizontal && vertical)
                CursorKind = ((edges & WindowResizeEdges.Left) != 0 && (edges & WindowResizeEdges.Top) != 0)
                    || ((edges & WindowResizeEdges.Right) != 0 && (edges & WindowResizeEdges.Bottom) != 0)
                    ? UICursorKind.SizeNorthWestSouthEast
                    : UICursorKind.SizeNorthEastSouthWest;
            else
                CursorKind = null;
        }

        /// <summary>
        /// Soft drop along bottom + right outside the chrome. Never paints inside the
        /// window AABB corner notches (a full Size offset shadow did that at BR).
        /// </summary>
        private void DrawWindowDropShadow(Draw2D renderer, float radius)
        {
            bool flat = GameUI.CurrentTheme != null && GameUI.CurrentTheme.FlatChrome;
            float o = flat ? 10f : 4f;
            var c = flat ? new Vector4(0f, 0f, 0f, 0.22f) : new Vector4(0f, 0f, 0f, 0.40f);
            float r = Math.Max(0f, radius);
            float bottomW = Math.Max(0f, Size.X - r + o);
            float rightH = Math.Max(0f, Size.Y - r);
            if (bottomW > 0f)
                renderer.DrawRect(new Vector2(r, Size.Y), new Vector2(bottomW, o), c, null);
            if (rightH > 0f)
                renderer.DrawRect(new Vector2(Size.X, r), new Vector2(o, rightH), c, null);
            if (flat)
            {
                var soft = new Vector4(0f, 0f, 0f, 0.10f);
                if (bottomW > 0f)
                    renderer.DrawRect(new Vector2(r, Size.Y + o), new Vector2(bottomW, 8f), soft, null);
                if (rightH > 0f)
                    renderer.DrawRect(new Vector2(Size.X + o, r), new Vector2(8f, rightH), soft, null);
            }
        }

        public void Dock(IWindow win)
        {
            if (win == this || DockedEntries.Contains(win) || win.NoDockingAllowed) return;

            // Extract all nested tabs to perform a flat merge
            var nestedGuests = new List<IWindow>(win.DockedEntries);
            win.DockedEntries.Clear();
            win.ActiveDockIndex = -1;
            foreach (var guest in nestedGuests)
            {
                win.RemoveChild(guest);
            }
            win.RebuildTitle();

            GameUI.EnsureFullyUndocked(win);
            
            win.IsTabbed = true;
            win.ShowTitleBar = false;
            win.IsInternal = true; // Stay at host level, don't go into content root
            DockedEntries.Add(win);
            ActiveDockIndex = DockedEntries.Count - 1;

            // Use base.AddChild to ensure OwnerUI propagation and hierarchical state management,
            // but we will skip these in the default Render/ProcessInput loops to handle them manually.
            base.AddChild(win);

            // Recursively dock the extracted nested tabs to the new host
            foreach (var guest in nestedGuests)
            {
                Dock(guest);
            }
        }

        public void AddDocked(IWindow window)
        {
            Dock(window);
        }

        public void UndockFromDockSystem()
        {
            WindowDockManager? dock = null;
            UIControl? curr = Parent;
            while (curr != null)
            {
                if (curr is WindowDockManager d)
                {
                    dock = d;
                    break;
                }
                curr = curr.Parent;
            }

            if (dock != null)
            {
                dock.UndockWindow(this);

                Vector2 grabLocal = new Vector2(
                    Math.Clamp(LocalMouseHit.X, 0f, Size.X),
                    Math.Clamp(LocalMouseHit.Y, 0f, TitleBarHeight));

                Position = UiCoordinates.GetMainWindowClientMouse() - grabLocal;

                OwnerUI?.AddControl(this);

                _isDragging = true;
                _dragOffset = grabLocal;
                GameUI.MouseLockedControl = this;
                GameUI.StartDrag(this, this, null);
            }
        }

        private float GetDockedTabLeftX(int dockedEntryIndex)
        {
            float tx = 0f;
            Font? font = GameUI.CurrentFont;
            for (int i = -1; i < DockedEntries.Count; i++)
            {
                if (i == dockedEntryIndex) return tx;
                string t = i == -1 ? (_originalTitle ?? Title) : DockedEntries[i].Title;
                float tw = (font?.MeasureString(t, 0.7f).X ?? 80f) + 24;
                tx += tw;
            }
            return tx;
        }

        public void UndockTab(int index)
        {
            if (index == -1) 
            { 
                if (Parent is WindowDockManager || Parent is ISplitter)
                {
                    UndockFromDockSystem();
                }
                return; 
            }
            if (index >= 0 && index < DockedEntries.Count)
            {
                IWindow win = DockedEntries[index];
                Vector2 hostAbs = GetAbsolutePosition();
                float tabLeftX = GetDockedTabLeftX(index);

                RemoveChild(win);
                
                DockedEntries.RemoveAt(index);
                ActiveDockIndex = DockedEntries.Count > 0 ? 0 : -1;
                
                win.Parent = null;
                win.IsTabbed = false;
                win.IsVisible = true;
                win.IsEnabled = true;
                win.ShowTitleBar = true;
                win.IsDraggable = true;
                win.IsResizable = true;
                win.IsInternal = false;

                Vector2 mouseClient = UiCoordinates.GetMainWindowClientMouse();
                Vector2 grabLocal = UiCoordinates.TabStripToTitleGrab(
                    mouseClient, hostAbs, tabLeftX, win.TitleBarHeight);

                win.Position = mouseClient - grabLocal;
                if (OwnerUI != null && win.Parent == null
                    && !OwnerUI.Roots.Contains(win) && !OwnerUI.EditorRoots.Contains(win))
                    OwnerUI.AddControl(win);
                
                win._isDragging = true;
                win._dragOffset = grabLocal;
                GameUI.MouseLockedControl = win;
                GameUI.StartDrag(win, win, null);
            }
        }

        public void StartDraggingExternal(Vector2 dragOffset)
        {
            _isDragging = true;
            _dragOffset = dragOffset;
        }

        public void TryDropOnTarget()
        {
            if (OwnerUI == null || NoDockingAllowed) return;
            if (!GameInput.IsButtonReleased((int)MouseButton.Left)) return;

            if (OwnerUI.Dock != null)
            {
                OwnerUI.Dock.UpdateLocalMouseHit();
                Vector2 m = OwnerUI.Dock.LocalMouseHit;
                if (m.X >= 0 && m.X <= OwnerUI.Dock.Size.X && m.Y >= 0 && m.Y <= OwnerUI.Dock.Size.Y)
                {
                    if (OwnerUI.Dock.TryDropWindow(this, m))
                        return;
                }
            }

            // 2. Tab-dock only when the pointer is actually on another visible title bar.
            // A hidden window keeps a stale LocalMouseHit (often 0,0, which sits in the
            // title bar) and used to swallow the undocked panel at random.
            foreach (var root in OwnerUI.Roots.Concat(OwnerUI.EditorRoots).ToList())
            {
                if (root is IWindow win && win != this && win.IsVisible && win.IsEnabled && !win.NoDockingAllowed)
                {
                    if (!win.UpdateLocalMouseHit())
                        continue;
                    if (win.LocalMouseHit.Y >= 0f && win.LocalMouseHit.Y <= win.TitleBarHeight)
                    {
                        win.Dock(this);
                        return;
                    }
                }
            }

            KeepFloatingAfterMissedDrop();
        }

        /// <summary>
        /// Release was not over a dock compass or title bar. Stay a visible floating window.
        /// </summary>
        private void KeepFloatingAfterMissedDrop()
        {
            IsVisible = true;
            IsEnabled = true;
            IsTabbed = false;
            ShowTitleBar = true;
            IsDraggable = true;
            IsResizable = true;
            IsInternal = false;
            if (Parent != null)
                GameUI.RemoveFromParent(this);
            if (OwnerUI == null)
                return;
            if (!OwnerUI.Roots.Contains(this) && !OwnerUI.EditorRoots.Contains(this))
                OwnerUI.AddEditorControl(this);
        }
    }
}
