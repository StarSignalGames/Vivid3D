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
                RemoveChild(window);
                window.IsInternal = false;
                window.ShowTitleBar = true;
                window.IsTabbed = false;

                if (ActiveTabIndex >= Windows.Count)
                    ActiveTabIndex = Windows.Count - 1;
                
                RecalculateLayout();
            }
        }

        public float GetTabsTotalWidth()
        {
            float currentX = 0f;
            // Must match DrawTabStrip / ProcessInput tab width (CurrentFont), not NarrationFont.
            Font? font = GameUI.CurrentFont ?? GameUI.NarrationFont;
            for (int i = 0; i < Windows.Count; i++)
            {
                var win = Windows[i];
                float tabTextWidth = font != null ? font.MeasureString(win.Title, 0.7f).X : 56f;
                float tabWidth = tabTextWidth + 36f;
                currentX += tabWidth + 2f;
            }
            return currentX;
        }

        public void RecalculateLayout()
        {
            float tabBarHeight = 28f;
            for (int i = 0; i < Windows.Count; i++)
            {
                var win = Windows[i];
                win.IsVisible = (i == ActiveTabIndex);
                if (win.IsVisible)
                {
                    win.Position = new Vector2(0, tabBarHeight);
                    win.Size = new Vector2(Size.X, Math.Max(0, Size.Y - tabBarHeight));
                    win.SizeExcludesTitleBar = true;
                }
            }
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

            if (_isTabDragging)
            {
                if (Input.GameInput.IsButtonReleased((int)MouseButton.Left))
                {
                    _isTabDragging = false;
                    _draggedTabIndex = -1;
                    GameUI.MouseLockedControl = null;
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

            float tabBarHeight = 28f;
            if (!inputConsumed && mouse.X >= 0 && mouse.X <= Size.X && mouse.Y >= 0 && mouse.Y <= tabBarHeight)
            {
                float currentX = 0f;
                for (int i = 0; i < Windows.Count; i++)
                {
                    var win = Windows[i];
                    float tabTextWidth = GameUI.CurrentFont != null ? GameUI.CurrentFont.MeasureString(win.Title, 0.7f).X : 56f;
                    float tabWidth = tabTextWidth + 36f;
                    
                    float closeBtnX = currentX + tabWidth - 20f;
                    float closeBtnY = 8f;

                    if (mouse.X >= currentX && mouse.X <= currentX + tabWidth)
                    {
                        if (mouse.X >= closeBtnX && mouse.X <= closeBtnX + 12f && mouse.Y >= closeBtnY && mouse.Y <= closeBtnY + 12f)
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
                                if (ActiveTabIndex != i)
                                    FindDockManager()?.FlagLayoutDirty();
                                ActiveTabIndex = i;
                                _isTabDragging = true;
                                _draggedTabIndex = i;
                                _dragStartPos = mouse;
                                GameUI.MouseLockedControl = this;
                                return true;
                            }
                        }
                    }
                    currentX += tabWidth + 2f;
                }
                return true;
            }

            return base.ProcessInput(inputConsumed);
        }

        private float GetTabLeftX(int tabIndex)
        {
            float currentX = 0f;
            Font? font = GameUI.CurrentFont;
            for (int i = 0; i < tabIndex; i++)
            {
                float tabTextWidth = font != null ? font.MeasureString(Windows[i].Title, 0.7f).X : 56f;
                currentX += tabTextWidth + 36f + 2f;
            }
            return currentX;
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
            float tabBarHeight = 28f;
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

                // Draw close button
                float closeBtnX = currentX + tabWidth - 20f;
                float closeBtnY = 8f;
                bool isCloseHovered = (i == _hoveredCloseTabIndex);

                Vector4 xColor = isCloseHovered ? new Vector4(1f, 1f, 1f, 1.0f) : new Vector4(0.6f, 0.6f, 0.6f, 0.8f);
                if (isCloseHovered)
                {
                    renderer.DrawRoundedRect(new Vector2(closeBtnX - 2f, closeBtnY - 2f), new Vector2(16f, 16f), new Vector4(0.8f, 0.2f, 0.2f, 0.9f), 3f);
                }

                renderer.DrawLine(new Vector2(closeBtnX + 2f, closeBtnY + 2f), new Vector2(closeBtnX + 10f, closeBtnY + 10f), xColor, 1.5f);
                renderer.DrawLine(new Vector2(closeBtnX + 10f, closeBtnY + 2f), new Vector2(closeBtnX + 2f, closeBtnY + 10f), xColor, 1.5f);

                currentX += tabWidth + 2f;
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
            base.Dispose();
        }
    }
}
