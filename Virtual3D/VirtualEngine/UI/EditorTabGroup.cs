using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Draw;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Virtual3D.UI
{
    public class EditorTabGroup : UIControl
    {
        public List<IWindow> Windows { get; } = new List<IWindow>();
        
        private int _activeTabIndex = -1;
        public int ActiveTabIndex
        {
            get => _activeTabIndex;
            set
            {
                _activeTabIndex = value;
                RecalculateLayout();
            }
        }

        public IWindow? ActiveWindow => (ActiveTabIndex >= 0 && ActiveTabIndex < Windows.Count) 
            ? Windows[ActiveTabIndex] 
            : null;

        private bool _isTabDragging = false;
        private int _draggedTabIndex = -1;
        private Vector2 _dragStartPos;
        private int _hoveredCloseTabIndex = -1;
        private int _hoveredTabIndex = -1;
        private readonly List<float> _tabHoverT = new();
        private readonly List<float> _tabCloseT = new();
        private readonly List<float> _tabCloseHoverT = new();
        private float _indicatorX = -1f;
        private float _indicatorW;
        private readonly HashSet<IWindow> _pinned = new();

        /// <summary>
        /// Bottom dock: tabs sit as a strip. Click peeks a drawer; double-click pins that tab into the layout.
        /// </summary>
        public bool AutoHideBottom { get; set; }
        public Action<IWindow?>? PeekRequested { get; set; }
        public Action? PinChanged { get; set; }

        public bool HasPinned => _pinned.Count > 0;
        public bool IsPinned(IWindow window) => _pinned.Contains(window);

        public const float TabBarHeight = 30f;
        private const float TabStripPadX = 8f;
        private const float TabTitlePadX = 12f;
        /// <summary>Flush multi-tab segments (no pill gaps that leave a black void).</summary>
        private const float TabGap = 0f;
        private const float TabTitleScale = 0.68f;
        private const float CloseSize = 12f;
        private const float CloseInset = 8f;

        private bool IsSingleTabHeader => Windows.Count <= 1;
        private const float AutoHideDoubleClickSec = 0.35f;
        private float _clock;
        private int _lastAutoHidePressIndex = -1;
        private float _lastAutoHidePressTime = -1f;

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
            float dt = (float)args.Time;
            _clock += dt;
            while (_tabHoverT.Count < Windows.Count) _tabHoverT.Add(0f);
            while (_tabCloseT.Count < Windows.Count) _tabCloseT.Add(0f);
            while (_tabCloseHoverT.Count < Windows.Count) _tabCloseHoverT.Add(0f);
            for (int i = 0; i < Windows.Count; i++)
            {
                bool hover = i == _hoveredTabIndex;
                bool active = i == ActiveTabIndex;
                _tabHoverT[i] = UIAnim.Approach(_tabHoverT[i], hover ? 1f : 0f, dt, UIAnim.Fast);
                _tabCloseT[i] = UIAnim.Approach(_tabCloseT[i], (hover || active) ? 1f : 0f, dt, UIAnim.Fast);
                _tabCloseHoverT[i] = UIAnim.Approach(_tabCloseHoverT[i], i == _hoveredCloseTabIndex ? 1f : 0f, dt, UIAnim.Fast);
            }

            if (ActiveTabIndex >= 0 && ActiveTabIndex < Windows.Count)
            {
                float targetX = GetTabLeftX(ActiveTabIndex);
                float targetW = MeasureTabWidth(ActiveTabIndex, GameUI.CurrentFont);
                if (_indicatorX < 0f)
                {
                    _indicatorX = targetX;
                    _indicatorW = targetW;
                }
                _indicatorX = UIAnim.Approach(_indicatorX, targetX, dt, UIAnim.Medium);
                _indicatorW = UIAnim.Approach(_indicatorW, targetW, dt, UIAnim.Medium);
            }
        }

        private float MeasureTabWidth(int index, Font? font)
        {
            // VS Code "single" mode: one tab owns the full header width (caption + close).
            if (IsSingleTabHeader)
                return Math.Max(1f, Size.X);

            string? title = Windows[index].Title;
            float textW = font != null
                ? (title != null ? CachedTitleWidth(font, title) : font.MeasureString(title, TabTitleScale).X)
                : 56f;
            return TabTitlePadX + textW + CloseInset + CloseSize + 8f;
        }

        // Title widths are needed several times per frame (update, layout, render). They only change with the font or the text.
        private Font? _titleWidthFont;
        private readonly Dictionary<string, float> _titleWidths = new(StringComparer.Ordinal);

        private float CachedTitleWidth(Font font, string title)
        {
            if (!ReferenceEquals(font, _titleWidthFont) || _titleWidths.Count > 256)
            {
                _titleWidths.Clear();
                _titleWidthFont = font;
            }
            if (!_titleWidths.TryGetValue(title, out float w))
            {
                w = font.MeasureString(title, TabTitleScale).X;
                _titleWidths[title] = w;
            }
            return w;
        }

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

        public void CloseTab(int index)
        {
            if (index >= 0 && index < Windows.Count)
            {
                var win = Windows[index];
                win.IsVisible = false;
                win.OnClose?.Invoke();
                RemoveWindow(win);

                WindowDockManager? dock = FindDockManager();
                if (Windows.Count == 0 && !AutoHideBottom)
                {
                    dock?.RemoveNode(this);
                }
                else
                {
                    dock?.FlagLayoutDirty();
                    if (AutoHideBottom)
                        PinChanged?.Invoke();
                }
            }
        }

        public EditorTabGroup()
        {
            AcceptsChildren = true;
            CanBeEdited = false;
        }

        public void AddWindow(IWindow window, bool activate = true)
        {
            if (window.NoDockingAllowed) return;

            if (OwnerUI == null)
            {
                var dock = FindDockManager();
                if (dock?.OwnerUI != null)
                    OwnerUI = dock.OwnerUI;
            }

            if (Windows.Contains(window))
            {
                if (activate)
                    ActiveTabIndex = Windows.IndexOf(window);
                return;
            }

            GameUI.EnsureFullyUndocked(window);
            window.IsDraggable = false;
            window.IsResizable = false;
            window.IsInternal = true;
            window.ShowTitleBar = false;
            window.IsTabbed = true;

            Windows.Add(window);
            AddChild(window);
            EnsureWindowOwnerUI(window);
            if (activate || ActiveTabIndex < 0)
                ActiveTabIndex = Windows.Count - 1;
            else
                RecalculateLayout();
            FloatingWindowManager.OnPanelDocked(window);
        }

        private void EnsureWindowOwnerUI(IWindow window)
        {
            if (window.OwnerUI != null) return;

            if (OwnerUI != null)
            {
                window.OwnerUI = OwnerUI;
                return;
            }

            var dock = FindDockManager();
            if (dock?.OwnerUI != null)
                window.OwnerUI = dock.OwnerUI;
        }

        public void RemoveWindow(IWindow window)
        {
            if (Windows.Contains(window))
            {
                Windows.Remove(window);
                if (window.Parent == this)
                    RemoveChild(window);
                _pinned.Remove(window);
                window.IsInternal = false;
                window.ShowTitleBar = true;
                window.IsTabbed = false;

                if (ActiveTabIndex >= Windows.Count)
                    ActiveTabIndex = Windows.Count - 1;
                
                RecalculateLayout();
            }
        }

        private float TabStripStartX => IsSingleTabHeader ? 0f : TabStripPadX;

        /// <summary>
        /// Right edge of the tab cluster. Trailing space to <see cref="Size"/>.X is the
        /// unified header drag / dock-drop zone (same surface, not a void).
        /// </summary>
        public float GetTabsTotalWidth()
        {
            if (IsSingleTabHeader)
                return Math.Max(1f, Size.X);

            // Must match DrawTabStrip / ProcessInput tab width (CurrentFont), not NarrationFont.
            Font? font = GameUI.CurrentFont ?? GameUI.NarrationFont;
            float currentX = TabStripStartX;
            for (int i = 0; i < Windows.Count; i++)
                currentX += MeasureTabWidth(i, font) + TabGap;
            return currentX;
        }

        public void RecalculateLayout()
        {
            float tabBarHeight = TabBarHeight;
            IWindow? docked = ResolveDockedContent();
            for (int i = 0; i < Windows.Count; i++)
            {
                var win = Windows[i];
                if (win.Parent != this)
                    continue;

                bool show = docked != null ? win == docked : (i == ActiveTabIndex && !AutoHideBottom);
                win.IsVisible = show;
                if (show)
                {
                    // Auto-hide strip stays on the bottom edge. The pinned window fills
                    // the space above it and stops at the strip.
                    if (AutoHideBottom)
                    {
                        win.Position = Vector2.Zero;
                        win.Size = new Vector2(Size.X, Math.Max(0f, Size.Y - tabBarHeight));
                    }
                    else
                    {
                        win.Position = new Vector2(0, tabBarHeight);
                        win.Size = new Vector2(Size.X, Math.Max(0, Size.Y - tabBarHeight));
                    }
                    win.SizeExcludesTitleBar = true;
                }
            }
        }

        private IWindow? ResolveDockedContent()
        {
            if (!AutoHideBottom)
                return ActiveTabIndex >= 0 && ActiveTabIndex < Windows.Count ? Windows[ActiveTabIndex] : null;
            if (_pinned.Count == 0)
                return null;
            if (ActiveTabIndex >= 0 && ActiveTabIndex < Windows.Count && _pinned.Contains(Windows[ActiveTabIndex]))
                return Windows[ActiveTabIndex];
            foreach (var win in Windows)
            {
                if (_pinned.Contains(win))
                    return win;
            }
            return null;
        }

        public void SetPinned(IWindow window, bool pinned)
        {
            if (window == null || !Windows.Contains(window))
                return;
            bool changed = pinned ? _pinned.Add(window) : _pinned.Remove(window);
            if (!changed)
                return;
            if (pinned)
            {
                foreach (var other in _pinned.ToList())
                {
                    if (!ReferenceEquals(other, window))
                        _pinned.Remove(other);
                }
                ActiveTabIndex = Windows.IndexOf(window);
            }
            else
            {
                // Hide the pane before the splitter collapses so content does not paint over the strip.
                RecalculateLayout();
            }
            PinChanged?.Invoke();
            RecalculateLayout();
        }

        public void TogglePinned(IWindow window)
        {
            if (window == null) return;
            SetPinned(window, !_pinned.Contains(window));
        }

        /// <summary>Keep the window in the tab list while it is parented to the peek drawer.</summary>
        public void ReleaseChildForPeek(IWindow window)
        {
            if (window.Parent == this)
                RemoveChild(window);
        }

        public void ReclaimFromPeek(IWindow window)
        {
            if (window == null || !Windows.Contains(window))
                return;
            if (window.Parent != this)
                AddChild(window);
            RecalculateLayout();
        }

        public void RefreshAfterDock()
        {
            foreach (var win in Windows)
            {
                win.IsExternalFloating = false;
                if (win.OwnerUI == null && OwnerUI != null)
                    win.OwnerUI = OwnerUI;
            }

            if (ActiveTabIndex < 0 && Windows.Count > 0)
                ActiveTabIndex = 0;
            else if (ActiveTabIndex >= Windows.Count)
                ActiveTabIndex = Windows.Count - 1;

            RecalculateLayout();
        }

        protected override void OnResize(Vector2 oldSize, Vector2 newSize)
        {
            base.OnResize(oldSize, newSize);
            RecalculateLayout();
        }

        public override bool ProcessInput(bool inputConsumed = false)
        {
            if (!IsVisible || !IsEnabled) return false;
            UpdateLocalMouseHit();

            if (GameUI.DragData != null && GameUI.DragData is not IWindow)
                return base.ProcessInput(inputConsumed);

            Vector2 mouse = LocalMouseHit;
            _hoveredCloseTabIndex = -1;
            _hoveredTabIndex = -1;

            if (_isTabDragging)
            {
                if (Input.GameInput.IsButtonReleased((int)MouseButton.Left))
                {
                    bool dragged = Vector2.Distance(mouse, _dragStartPos) > 10f;
                    int idx = _draggedTabIndex;
                    _isTabDragging = false;
                    _draggedTabIndex = -1;
                    GameUI.MouseLockedControl = null;
                    if (!dragged && AutoHideBottom && idx >= 0 && idx < Windows.Count)
                        HandleAutoHideTabClick(idx);
                }
                else
                {
                    if (Vector2.Distance(mouse, _dragStartPos) > 10f && _draggedTabIndex >= 0 && _draggedTabIndex < Windows.Count)
                    {
                        UndockTab(_draggedTabIndex);
                        _isTabDragging = false;
                        _draggedTabIndex = -1;
                        GameUI.MouseLockedControl = null;
                        return true;
                    }
                }
                return true;
            }

            float tabBarHeight = TabBarHeight;
            UpdateStripTop();
            if (!inputConsumed && mouse.X >= 0 && mouse.X <= Size.X && mouse.Y >= _stripTop && mouse.Y <= _stripTop + tabBarHeight)
            {
                Font? font = GameUI.CurrentFont;
                float currentX = TabStripStartX;
                for (int i = 0; i < Windows.Count; i++)
                {
                    float tabWidth = MeasureTabWidth(i, font);
                    GetCloseRect(currentX, tabWidth, out float closeBtnX, out float closeBtnY);

                    if (mouse.X >= currentX && mouse.X <= currentX + tabWidth)
                    {
                        _hoveredTabIndex = i;
                        if (mouse.X >= closeBtnX && mouse.X <= closeBtnX + CloseSize
                            && mouse.Y >= closeBtnY && mouse.Y <= closeBtnY + CloseSize)
                        {
                            _hoveredCloseTabIndex = i;
                            if (Input.GameInput.IsButtonPressed((int)MouseButton.Left))
                            {
                                CloseTab(i);
                                return true;
                            }
                        }
                        else
                        {
                            if (Input.GameInput.IsButtonPressed((int)MouseButton.Left))
                            {
                                // GameInput flags the double-click after this frame's UI pass,
                                // so a second press was treated as another peek toggle.
                                if (AutoHideBottom
                                    && i == _lastAutoHidePressIndex
                                    && _lastAutoHidePressTime >= 0f
                                    && _clock - _lastAutoHidePressTime <= AutoHideDoubleClickSec)
                                {
                                    _lastAutoHidePressIndex = -1;
                                    _lastAutoHidePressTime = -1f;
                                    TogglePinned(Windows[i]);
                                    return true;
                                }

                                if (AutoHideBottom)
                                {
                                    _lastAutoHidePressIndex = i;
                                    _lastAutoHidePressTime = _clock;
                                }

                                if (!AutoHideBottom)
                                {
                                    if (ActiveTabIndex != i)
                                        FindDockManager()?.FlagLayoutDirty();
                                    ActiveTabIndex = i;
                                }

                                _isTabDragging = true;
                                _draggedTabIndex = i;
                                _dragStartPos = mouse;
                                GameUI.MouseLockedControl = this;
                                return true;
                            }
                        }
                    }
                    currentX += tabWidth + TabGap;
                }
                return true;
            }

            return base.ProcessInput(inputConsumed);
        }

        private void HandleAutoHideTabClick(int index)
        {
            if (index < 0 || index >= Windows.Count)
                return;
            var win = Windows[index];
            ActiveTabIndex = index;
            FindDockManager()?.FlagLayoutDirty();
            if (_pinned.Contains(win))
            {
                RecalculateLayout();
                PeekRequested?.Invoke(null);
                return;
            }
            PeekRequested?.Invoke(win);
        }

        private float GetTabLeftX(int tabIndex)
        {
            float currentX = TabStripStartX;
            Font? font = GameUI.CurrentFont;
            for (int i = 0; i < tabIndex; i++)
                currentX += MeasureTabWidth(i, font) + TabGap;
            return currentX;
        }

        private void GetCloseRect(float tabX, float tabWidth, out float x, out float y)
        {
            // Single-tab caption: close anchors to the far right of the header.
            if (IsSingleTabHeader)
                x = Size.X - CloseInset - CloseSize;
            else
                x = tabX + tabWidth - CloseInset - CloseSize;
            y = _stripTop + (TabBarHeight - CloseSize) * 0.5f;
        }

        public void UndockTab(int index)
        {
            if (index >= 0 && index < Windows.Count)
            {
                IWindow win = Windows[index];

                Vector2 tabGroupAbs = GetAbsolutePosition();
                float tabLeftX = GetTabLeftX(index);

                RemoveWindow(win);

                WindowDockManager? dock = FindDockManager();

                if (dock != null)
                {
                    if (Windows.Count == 0 && !AutoHideBottom)
                        dock.RemoveNode(this);
                    else
                    {
                        dock.FlagLayoutDirty();
                        if (AutoHideBottom)
                            PinChanged?.Invoke();
                    }
                }

                win.Parent = null;
                win.IsTabbed = false;
                win.IsVisible = true;
                win.IsEnabled = true;
                win.ShowTitleBar = true;
                win.IsDraggable = true;
                win.IsResizable = true;
                win.IsInternal = false;
                win.ApplyExternalFloatingSize();
                if (AutoHideBottom)
                    ClampFloatingSizeFromBottomStrip(win);

                Vector2 mouseClient = UiCoordinates.GetMainWindowClientMouse();
                Vector2 grabLocal = UiCoordinates.TabStripToTitleGrab(
                    mouseClient, tabGroupAbs, tabLeftX, win.TitleBarHeight);

                win.Position = mouseClient - grabLocal;
                if (OwnerUI != null && win.Parent == null
                    && !OwnerUI.Roots.Contains(win) && !OwnerUI.EditorRoots.Contains(win))
                    OwnerUI.AddControl(win);

                win.StartDraggingExternal(grabLocal);
                GameUI.MouseLockedControl = win;
                GameUI.StartDrag(win, win, null);
            }
        }

        /// <summary>
        /// Soft starting size when a bottom-strip tab becomes floating — not a resize limit.
        /// Caps at 70% of the host width and 45% of its height.
        /// </summary>
        private void ClampFloatingSizeFromBottomStrip(IWindow win)
        {
            Vector2 host = OwnerUI != null && OwnerUI.Size.X > 1f && OwnerUI.Size.Y > 1f
                ? OwnerUI.Size
                : Virtual3D.Core.GameManager.ScreenSize;
            if (host.X < 1f || host.Y < 1f)
                return;

            float maxW = host.X * 0.70f;
            float maxH = host.Y * 0.45f;
            Vector2 def = win.DefaultSize;
            float w = win.Size.X;
            float h = win.Size.Y;
            if (w > maxW) w = maxW;
            if (h > maxH) h = maxH;
            // Strip-only / collapsed panes leave a tiny size — grow to a usable default.
            if (w < def.X * 0.5f) w = Math.Min(def.X, maxW);
            if (h < def.Y * 0.5f) h = Math.Min(def.Y, maxH);
            w = Math.Max(w, Math.Min(win.MinSize.X > 1f ? win.MinSize.X : 200f, maxW));
            h = Math.Max(h, Math.Min(win.MinSize.Y > 1f ? win.MinSize.Y : 160f, maxH));
            win.Size = new Vector2(w, h);
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            renderer.DrawRect(Vector2.Zero, Size, theme.TabGroupBgColor, null);

            DrawTabStrip(renderer, font);

            base.OnRender(renderer, font);

            // Child viewports (e.g. cine Video Track) can paint after the first strip pass.
            // Re-paint the strip on top so translucent inactive tabs never show a ghost frame.
            DrawTabStrip(renderer, font);
        }

        /// <summary>Draws the tab bar chrome + tab buttons in local space.</summary>
        private float _stripTop;

        /// <summary>Auto-hide tabs sit on the bottom edge so a pinned window ends above the strip.</summary>
        private void UpdateStripTop()
        {
            _stripTop = AutoHideBottom ? Math.Max(0f, Size.Y - TabBarHeight) : 0f;
        }

        public void DrawTabStrip(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            float tabBarHeight = TabBarHeight;
            UpdateStripTop();
            if (theme.FlatChrome)
            {
                DrawFlatTabStrip(renderer, font, theme, tabBarHeight);
                return;
            }
            // Opaque bar first so inactive tabs (often alpha < 1) never reveal underlying viewport content.
            renderer.DrawRectGradientVertical(new Vector2(0, _stripTop), new Vector2(Size.X, tabBarHeight), theme.TabBarBgColorTop, theme.TabBarBgColorBottom, null);
            renderer.DrawLine(new Vector2(0, _stripTop + tabBarHeight), new Vector2(Size.X, _stripTop + tabBarHeight), theme.TabBarSeparatorColor);

            float currentX = 0f;
            for (int i = 0; i < Windows.Count; i++)
            {
                var win = Windows[i];
                float tabTextWidth = font != null ? font.MeasureString(win.Title, 0.7f).X : 56f;
                float tabWidth = tabTextWidth + 36f;
                bool isActive = (i == ActiveTabIndex);

                Vector4 tabColorTop = isActive ? theme.TabActiveTopColor : theme.TabInactiveTopColor;
                Vector4 tabColorBottom = isActive ? theme.TabActiveBottomColor : theme.TabInactiveBottomColor;
                // Force inactive tabs opaque when covering possible viewport bleed.
                if (!isActive)
                {
                    tabColorTop.W = 1f;
                    tabColorBottom.W = 1f;
                }
                renderer.DrawRoundedRectGradientVertical(new Vector2(currentX, _stripTop), new Vector2(tabWidth, tabBarHeight), tabColorTop, tabColorBottom, 4f);

                if (isActive)
                    renderer.DrawRect(new Vector2(currentX, _stripTop), new Vector2(tabWidth, 2f), theme.TabActiveHeaderLineColor, null);

                if (font != null)
                {
                    font.DrawString(renderer, win.Title, new Vector2(currentX + 12f, _stripTop + tabBarHeight / 2f + font.Ascent * 0.7f / 2f), 0.7f, isActive ? theme.TabActiveTextColor : theme.TabInactiveTextColor);
                }

                GetCloseRect(currentX, tabWidth, out float closeBtnX, out float closeBtnY);
                bool isCloseHovered = i == _hoveredCloseTabIndex;
                ChromeGlyphs.DrawTabCloseRect(renderer, new Vector2(closeBtnX, closeBtnY), CloseSize,
                    1f, isCloseHovered ? 1f : 0f, theme.IsLight);

                currentX += tabWidth + 2f;
            }
        }

        /// <summary>
        /// Unified pane header (Dockview / VS Code single): continuous surface, not pills on a void.
        /// One tab → full-width caption; many → flush segments + trailing drag zone.
        /// Tab widths must stay identical to <see cref="ProcessInput"/> hit testing.
        /// </summary>
        private void DrawFlatTabStrip(Draw2D renderer, Font? font, UITheme theme, float tabBarHeight)
        {
            // Continuous header fill (residual = same surface, never a gap hole).
            Vector4 headerBg = IsSingleTabHeader ? theme.TabActiveTopColor : theme.TabBarBgColorTop;
            renderer.DrawRect(new Vector2(0f, _stripTop), new Vector2(Size.X, tabBarHeight), headerBg, null);
            renderer.DrawRect(new Vector2(0f, _stripTop + tabBarHeight - 1f), new Vector2(Size.X, 1f), theme.TabBarSeparatorColor, null);

            if (IsSingleTabHeader)
            {
                DrawSingleTabCaption(renderer, font, theme, tabBarHeight);
                return;
            }

            float currentX = TabStripStartX;
            for (int i = 0; i < Windows.Count; i++)
            {
                var win = Windows[i];
                float tabWidth = MeasureTabWidth(i, font);
                bool isActive = i == ActiveTabIndex;
                float hoverT = i < _tabHoverT.Count ? _tabHoverT[i] : 0f;
                Vector2 segPos = new Vector2(currentX, _stripTop);
                Vector2 segSize = new Vector2(tabWidth, tabBarHeight);

                bool pinned = AutoHideBottom && _pinned.Contains(win);
                if (isActive)
                {
                    // Flush with content below (panel colour joins the body).
                    renderer.DrawRect(segPos, segSize, theme.TabActiveTopColor, null);
                }
                else if (pinned)
                {
                    Vector4 p = theme.TabActiveTopColor;
                    renderer.DrawRect(segPos, segSize, new Vector4(p.X, p.Y, p.Z, (theme.IsLight ? 0.55f : 0.45f) * p.W), null);
                }
                else if (hoverT > 0.002f)
                {
                    Vector4 h = theme.MenuHoverBgColor;
                    renderer.DrawRect(segPos, segSize, new Vector4(h.X, h.Y, h.Z, h.W * hoverT), null);
                }

                if (pinned)
                {
                    Vector4 accent = theme.TabActiveHeaderLineColor;
                    renderer.DrawRoundedRect(
                        new Vector2(currentX + 5f, _stripTop + tabBarHeight * 0.32f),
                        new Vector2(3f, tabBarHeight * 0.36f), accent, 1f);
                }

                if (font != null)
                {
                    float ty = _stripTop + (tabBarHeight - font.Height * TabTitleScale) * 0.5f
                        + font.Ascent * TabTitleScale;
                    font.DrawString(renderer, win.Title, new Vector2(currentX + TabTitlePadX, ty), TabTitleScale,
                        isActive ? theme.TabActiveTextColor : theme.TabInactiveTextColor);
                }

                float closeVis = i < _tabCloseT.Count ? _tabCloseT[i] : (isActive ? 1f : 0f);
                if (closeVis > 0.02f)
                {
                    GetCloseRect(currentX, tabWidth, out float closeBtnX, out float closeBtnY);
                    float closeHover = i < _tabCloseHoverT.Count ? _tabCloseHoverT[i] : 0f;
                    ChromeGlyphs.DrawTabCloseRect(renderer, new Vector2(closeBtnX, closeBtnY), CloseSize,
                        closeVis, closeHover, theme.IsLight);
                }

                // Hairline between flush segments (skip after last).
                if (i < Windows.Count - 1)
                {
                    float sx = currentX + tabWidth;
                    renderer.DrawRect(new Vector2(sx, _stripTop + 6f), new Vector2(1f, tabBarHeight - 12f),
                        theme.TabBarSeparatorColor, null);
                }

                currentX += tabWidth + TabGap;
            }

            if (ActiveTabIndex >= 0 && ActiveTabIndex < Windows.Count)
            {
                float ix = _indicatorX >= 0f ? _indicatorX : GetTabLeftX(ActiveTabIndex);
                float iw = _indicatorX >= 0f ? _indicatorW : MeasureTabWidth(ActiveTabIndex, font);
                float underlineY = _stripTop + tabBarHeight - 1f;
                // Quiet rule darker than the header surface (not accent blue).
                renderer.DrawRect(new Vector2(ix, underlineY), new Vector2(Math.Max(0f, iw), 1f),
                    HeaderRuleColor(theme.TabActiveTopColor), null);
            }
        }

        /// <summary>Hairline under the dock title — darker than the header fill, not accent.</summary>
        private static Vector4 HeaderRuleColor(Vector4 headerFill)
        {
            const float t = 0.42f;
            return new Vector4(
                headerFill.X * (1f - t),
                headerFill.Y * (1f - t),
                headerFill.Z * (1f - t),
                1f);
        }

        /// <summary>Full-bleed caption when the group has a single docked window.</summary>
        private void DrawSingleTabCaption(Draw2D renderer, Font? font, UITheme theme, float tabBarHeight)
        {
            var win = Windows[0];
            bool pinned = AutoHideBottom && _pinned.Contains(win);

            if (pinned)
            {
                Vector4 accent = theme.TabActiveHeaderLineColor;
                renderer.DrawRoundedRect(
                    new Vector2(TabTitlePadX - 6f, _stripTop + tabBarHeight * 0.32f),
                    new Vector2(3f, tabBarHeight * 0.36f), accent, 1f);
            }

            if (font != null)
            {
                float ty = _stripTop + (tabBarHeight - font.Height * TabTitleScale) * 0.5f
                    + font.Ascent * TabTitleScale;
                float maxTitleW = Math.Max(20f, Size.X - TabTitlePadX - CloseInset - CloseSize - 12f);
                string title = win.Title ?? "";
                if (font.MeasureString(title, TabTitleScale).X > maxTitleW)
                    title = EllipsizeTitle(font, title, TabTitleScale, maxTitleW);
                font.DrawString(renderer, title, new Vector2(TabTitlePadX, ty), TabTitleScale, theme.TabActiveTextColor);
            }

            float closeVis = _tabCloseT.Count > 0 ? _tabCloseT[0] : 1f;
            if (closeVis > 0.02f)
            {
                GetCloseRect(0f, Size.X, out float closeBtnX, out float closeBtnY);
                float closeHover = _tabCloseHoverT.Count > 0 ? _tabCloseHoverT[0] : 0f;
                ChromeGlyphs.DrawTabCloseRect(renderer, new Vector2(closeBtnX, closeBtnY), CloseSize,
                    closeVis, closeHover, theme.IsLight);
            }

            // Quiet full-width rule (darker than the caption fill).
            float underlineY = _stripTop + tabBarHeight - 1f;
            renderer.DrawRect(new Vector2(0f, underlineY), new Vector2(Size.X, 1f),
                HeaderRuleColor(theme.TabActiveTopColor), null);
        }

        private static string EllipsizeTitle(Font font, string text, float scale, float maxW)
        {
            if (string.IsNullOrEmpty(text) || font.MeasureString(text, scale).X <= maxW)
                return text;
            const string ellipsis = "…";
            float ellW = font.MeasureString(ellipsis, scale).X;
            if (ellW >= maxW) return ellipsis;
            int lo = 0, hi = text.Length;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (font.MeasureString(text.Substring(0, mid), scale).X + ellW <= maxW)
                    lo = mid;
                else
                    hi = mid - 1;
            }
            return lo <= 0 ? ellipsis : text.Substring(0, lo) + ellipsis;
        }

        /// <summary>
        /// After the full dock tree has rendered, repaint every tab strip on top so a mid-tree
        /// viewport overlay cannot leave a ghost in neighboring tab bars.
        /// </summary>
        public static void RepaintAllTabStrips(UIControl? root, Draw2D renderer, Font? font)
        {
            if (root == null || !root.IsVisible) return;

            if (root is EditorTabGroup group)
            {
                renderer.PushTransform(group.GetWorldMatrix());
                group.DrawTabStrip(renderer, font);
                renderer.PopTransform();
            }

            var children = root.Children;
            for (int i = 0; i < children.Count; i++)
            {
                if (children[i] is UIControl child)
                    RepaintAllTabStrips(child, renderer, font);
            }
        }

        public override void ResetInteractionState()
        {
            base.ResetInteractionState();
            _isTabDragging = false;
            _draggedTabIndex = -1;
            _hoveredCloseTabIndex = -1;
        }

        public override void Dispose()
        {
            Windows.Clear();
            _activeTabIndex = -1;
            _draggedTabIndex = -1;
            _hoveredCloseTabIndex = -1;
            _hoveredTabIndex = -1;
            base.Dispose();
        }
    }
}
