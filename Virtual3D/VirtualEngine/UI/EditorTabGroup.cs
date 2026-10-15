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
        private const float SingleTabNudgeX = -3f;
        private const float TabGap = 4f;
        private const float TabTitleScale = 0.68f;
        private const float CloseSize = 12f;
        private const float CloseInset = 6f;

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
            float dt = (float)args.Time;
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
            float textW = font != null ? font.MeasureString(Windows[index].Title, TabTitleScale).X : 56f;
            return 12f + textW + CloseInset + CloseSize + 8f;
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
                if (Windows.Count == 0)
                {
                    if (dock != null)
                    {
                        dock.RemoveNode(this);
                    }
                }
                else
                {
                    dock?.FlagLayoutDirty();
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

        private float TabStripStartX => TabStripPadX + (Windows.Count <= 1 ? SingleTabNudgeX : 0f);

        public float GetTabsTotalWidth()
        {
            float currentX = 0f;
            // Must match DrawTabStrip / ProcessInput tab width (CurrentFont), not NarrationFont.
            Font? font = GameUI.CurrentFont ?? GameUI.NarrationFont;
            currentX = TabStripStartX;
            for (int i = 0; i < Windows.Count; i++)
            {
                currentX += MeasureTabWidth(i, font) + TabGap;
            }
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
                    win.Position = new Vector2(0, tabBarHeight);
                    win.Size = new Vector2(Size.X, Math.Max(0, Size.Y - tabBarHeight));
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
                ActiveTabIndex = Windows.IndexOf(window);
            RecalculateLayout();
            PinChanged?.Invoke();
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
            if (!inputConsumed && mouse.X >= 0 && mouse.X <= Size.X && mouse.Y >= 0 && mouse.Y <= tabBarHeight)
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
                                if (AutoHideBottom && Input.GameInput.IsDoubleClicked((int)MouseButton.Left))
                                {
                                    TogglePinned(Windows[i]);
                                    return true;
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

        private static void GetCloseRect(float tabX, float tabWidth, out float x, out float y)
        {
            x = tabX + tabWidth - CloseInset - CloseSize;
            y = (TabBarHeight - CloseSize) * 0.5f;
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
                    if (Windows.Count == 0)
                    {
                        dock.RemoveNode(this);
                    }
                    else
                    {
                        dock.FlagLayoutDirty();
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
        public void DrawTabStrip(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            float tabBarHeight = TabBarHeight;
            if (theme.FlatChrome)
            {
                DrawFlatTabStrip(renderer, font, theme, tabBarHeight);
                return;
            }
            // Opaque bar first so inactive tabs (often alpha < 1) never reveal underlying viewport content.
            renderer.DrawRectGradientVertical(Vector2.Zero, new Vector2(Size.X, tabBarHeight), theme.TabBarBgColorTop, theme.TabBarBgColorBottom, null);
            renderer.DrawLine(new Vector2(0, tabBarHeight), new Vector2(Size.X, tabBarHeight), theme.TabBarSeparatorColor);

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
                renderer.DrawRoundedRectGradientVertical(new Vector2(currentX, 0), new Vector2(tabWidth, tabBarHeight), tabColorTop, tabColorBottom, 4f);

                if (isActive)
                    renderer.DrawRect(new Vector2(currentX, 0), new Vector2(tabWidth, 2f), theme.TabActiveHeaderLineColor, null);

                if (font != null)
                {
                    font.DrawString(renderer, win.Title, new Vector2(currentX + 12f, tabBarHeight / 2f + font.Ascent * 0.7f / 2f), 0.7f, isActive ? theme.TabActiveTextColor : theme.TabInactiveTextColor);
                }

                GetCloseRect(currentX, tabWidth, out float closeBtnX, out float closeBtnY);
                bool isCloseHovered = i == _hoveredCloseTabIndex;
                ChromeGlyphs.DrawTabCloseRect(renderer, new Vector2(closeBtnX, closeBtnY), CloseSize,
                    1f, isCloseHovered ? 1f : 0f, theme.IsLight);

                currentX += tabWidth + 2f;
            }
        }

        /// <summary>
        /// Flat strip: floating rounded pills on the gap colour. Active tab is a surface pill
        /// with a sliding accent underline. Close is a small red rectangle.
        /// Tab widths must stay identical to <see cref="ProcessInput"/> hit testing.
        /// </summary>
        private void DrawFlatTabStrip(Draw2D renderer, Font? font, UITheme theme, float tabBarHeight)
        {
            renderer.DrawRect(Vector2.Zero, new Vector2(Size.X, tabBarHeight), theme.TabBarBgColorTop, null);
            renderer.DrawRect(new Vector2(0f, tabBarHeight - 1f), new Vector2(Size.X, 1f), theme.TabBarSeparatorColor, null);

            float currentX = TabStripStartX;
            const float radius = 8f;
            const float insetY = 3f;
            for (int i = 0; i < Windows.Count; i++)
            {
                var win = Windows[i];
                float tabWidth = MeasureTabWidth(i, font);
                bool isActive = i == ActiveTabIndex;
                float hoverT = i < _tabHoverT.Count ? _tabHoverT[i] : 0f;
                Vector2 pillPos = new Vector2(currentX, insetY);
                Vector2 pillSize = new Vector2(tabWidth, tabBarHeight - insetY * 2f);

                bool pinned = AutoHideBottom && _pinned.Contains(win);
                if (isActive)
                {
                    renderer.DrawRoundedRect(pillPos, pillSize, theme.TabActiveTopColor, radius);
                }
                else if (pinned)
                {
                    Vector4 p = theme.TabActiveTopColor;
                    renderer.DrawRoundedRect(pillPos, pillSize, new Vector4(p.X, p.Y, p.Z, (theme.IsLight ? 0.55f : 0.45f) * p.W), radius);
                }
                else if (hoverT > 0.002f)
                {
                    Vector4 h = theme.MenuHoverBgColor;
                    renderer.DrawRoundedRect(pillPos, pillSize, new Vector4(h.X, h.Y, h.Z, h.W * hoverT), radius);
                }
                if (pinned)
                {
                    Vector4 accent = theme.TabActiveHeaderLineColor;
                    renderer.DrawRoundedRect(pillPos + new Vector2(4f, pillSize.Y * 0.32f), new Vector2(3f, pillSize.Y * 0.36f), accent, 1f);
                }

                if (font != null)
                {
                    float ty = pillPos.Y + (pillSize.Y - font.Height * TabTitleScale) * 0.5f + font.Ascent * TabTitleScale;
                    font.DrawString(renderer, win.Title, new Vector2(currentX + 12f, ty), TabTitleScale,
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

                currentX += tabWidth + TabGap;
            }

            if (ActiveTabIndex >= 0 && ActiveTabIndex < Windows.Count)
            {
                float ix = _indicatorX >= 0f ? _indicatorX : GetTabLeftX(ActiveTabIndex);
                float iw = _indicatorX >= 0f ? _indicatorW : MeasureTabWidth(ActiveTabIndex, font);
                float underlineY = tabBarHeight - insetY - 3f;
                renderer.DrawRoundedRect(new Vector2(ix + 10f, underlineY), new Vector2(Math.Max(0f, iw - 20f), 2f),
                    theme.TabActiveHeaderLineColor, 1f);
            }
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
