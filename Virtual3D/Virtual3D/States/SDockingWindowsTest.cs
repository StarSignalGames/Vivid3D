using Virtual3D.States;
using Virtual3D.UI;
using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.Input;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using System;

namespace VirtualEditor.States
{
    /// <summary>
    /// Test state for the Docking Windows system.
    /// Provides multiple test windows that are initially floating, allowing the user
    /// to drag-drop dock them or dock them programmatically via buttons inside the windows.
    /// </summary>
    public class SDockingWindowsTest : State
    {
        private Draw2D? _renderer;
        private WindowDockManager? _dockManager;
        
        // UI Windows
        private IWindow? _hierarchyWindow;
        private IWindow? _inspectorWindow;
        private IWindow? _viewportWindow;
        private IWindow? _consoleWindow;
        
        // Navigation / Header
        private TextButton? _backBtn;
        private TextLabel? _titleLabel;
        private TextLabel? _helpLabel;

        public override void InitState()
        {
            base.InitState();

            _renderer = new Draw2D(Window.ClientSize.X, Window.ClientSize.Y);
            UI.EnsureShellTitleBar();
            float shellTop = UI.ContentInsetTop;

            // 1. Create and register the background WindowDockManager
            _dockManager = new WindowDockManager
            {
                Size = new Vector2(Window.ClientSize.X, Window.ClientSize.Y - 60f - shellTop),
                Position = new Vector2(0, 60f + shellTop),
                LeftWidth = 260f,
                RightWidth = 300f,
                TopHeight = 180f,
                BottomHeight = 200f
            };
            UI.Dock = _dockManager;

            // 2. Create top header controls
            _backBtn = new TextButton
            {
                Text = "< Back to Editor",
                Size = new Vector2(160, 32),
                Position = new Vector2(20, 15f + shellTop),
                ShowBody = true,
                NormalColor = new Vector4(0.2f, 0.2f, 0.25f, 0.8f),
                HoverColor = new Vector4(0.28f, 0.28f, 0.35f, 0.9f),
                TextColor = Vector4.One
            };
            _backBtn.OnClick = () => Window.PopState();
            UI.AddControl(_backBtn);

            _titleLabel = new TextLabel
            {
                Text = "Docking Windows System Test",
                Size = new Vector2(400, 32),
                Position = new Vector2(200, 12f + shellTop),
                TextScale = 1.15f,
                TextColor = new Vector4(0.95f, 0.95f, 1.0f, 1.0f)
            };
            UI.AddControl(_titleLabel);

            _helpLabel = new TextLabel
            {
                Text = "Drag-drop window headers to dock. Use buttons inside windows to dock via code, or drag tabs out to undock.",
                Size = new Vector2(900, 20),
                Position = new Vector2(200, 42f + shellTop),
                TextScale = 0.75f,
                TextColor = new Vector4(0.65f, 0.65f, 0.7f, 1.0f)
            };
            UI.AddControl(_helpLabel);

            // 3. Setup Test Windows (floating by default)
            SetupWindows();
        }

        private void SetupWindows()
        {
            float winWidth = Window.ClientSize.X;
            float winHeight = Window.ClientSize.Y;
            float shellTop = UI.ContentInsetTop;

            // --- A. Scene Hierarchy Window ---
            _hierarchyWindow = new IWindow
            {
                Title = "Scene Hierarchy",
                Size = new Vector2(260, 420),
                Position = new Vector2(20, 80f + shellTop),
                ShowTitleBar = true,
                ShowCloseButton = true,
                IsDraggable = true,
                IsResizable = true,
                BackgroundColor = new Vector4(0.1f, 0.1f, 0.12f, 0.9f)
            };

            var hierContainer = new IVBox
            {
                Size = new Vector2(240, 380),
                Position = new Vector2(10, 10),
                AutoSizeChildren = false,
                Interval = 6
            };
            
            hierContainer.AddChild(new TextLabel { Text = "Scene Objects:", Size = new Vector2(220, 20), TextScale = 0.8f, TextColor = new Vector4(0.5f, 0.7f, 1.0f, 1.0f) });
            hierContainer.AddChild(new TextButton { Text = "[Obj] Player Character", Size = new Vector2(220, 26), TextScale = 0.75f, ShowBody = true, NormalColor = new Vector4(0.15f, 0.15f, 0.18f, 0.8f) });
            hierContainer.AddChild(new TextButton { Text = "[Obj] Camera Rig", Size = new Vector2(220, 26), TextScale = 0.75f, ShowBody = true, NormalColor = new Vector4(0.15f, 0.15f, 0.18f, 0.8f) });
            hierContainer.AddChild(new TextButton { Text = "[Obj] Directional Light", Size = new Vector2(220, 26), TextScale = 0.75f, ShowBody = true, NormalColor = new Vector4(0.15f, 0.15f, 0.18f, 0.8f) });
            
            // Add docking controls for testing code-based docking
            AddDockingUtilityButtons(_hierarchyWindow, hierContainer);

            _hierarchyWindow.AddChild(hierContainer);
            UI.AddControl(_hierarchyWindow);

            // --- B. Inspector Window ---
            _inspectorWindow = new IWindow
            {
                Title = "Properties Inspector",
                Size = new Vector2(300, 420),
                Position = new Vector2(winWidth - 320, 80f + shellTop),
                ShowTitleBar = true,
                ShowCloseButton = true,
                IsDraggable = true,
                IsResizable = true,
                BackgroundColor = new Vector4(0.1f, 0.1f, 0.12f, 0.9f)
            };

            var propContainer = new IVBox
            {
                Size = new Vector2(280, 380),
                Position = new Vector2(10, 10),
                AutoSizeChildren = false,
                Interval = 8
            };

            propContainer.AddChild(new TextLabel { Text = "Object Properties:", Size = new Vector2(260, 20), TextScale = 0.8f, TextColor = new Vector4(0.5f, 0.7f, 1.0f, 1.0f) });
            propContainer.AddChild(new ICheckbox { Text = "Visible in Editor", Size = new Vector2(260, 24), IsChecked = true, TextScale = 0.75f });
            propContainer.AddChild(new ICheckbox { Text = "Static Geometry", Size = new Vector2(260, 24), IsChecked = true, TextScale = 0.75f });
            
            propContainer.AddChild(new TextLabel { Text = "Roughness Intensity:", Size = new Vector2(260, 16), TextScale = 0.7f, TextColor = new Vector4(0.8f, 0.8f, 0.8f, 1.0f) });
            propContainer.AddChild(new ISlider { Size = new Vector2(260, 18), Value = 0.45f });

            // Add docking controls for testing code-based docking
            AddDockingUtilityButtons(_inspectorWindow, propContainer);

            _inspectorWindow.AddChild(propContainer);
            UI.AddControl(_inspectorWindow);

            // --- C. Game Viewport Window ---
            float viewWidth = Math.Max(400, winWidth - 620);
            _viewportWindow = new IWindow
            {
                Title = "Game Viewport",
                Size = new Vector2(viewWidth, 420),
                Position = new Vector2(300, 80f + shellTop),
                ShowTitleBar = true,
                ShowCloseButton = true,
                IsDraggable = true,
                IsResizable = true,
                BackgroundColor = new Vector4(0.06f, 0.06f, 0.08f, 0.95f)
            };

            var viewportContainer = new IVBox
            {
                Size = new Vector2(viewWidth - 20, 380),
                Position = new Vector2(10, 10),
                AutoSizeChildren = false,
                Interval = 8
            };
            
            viewportContainer.AddChild(new TextLabel
            {
                Text = "[ 3D Viewport Area ]",
                Size = new Vector2(300, 24),
                TextScale = 0.95f,
                TextColor = new Vector4(0.7f, 0.7f, 0.75f, 1.0f)
            });

            // Add docking controls for testing code-based docking
            AddDockingUtilityButtons(_viewportWindow, viewportContainer);

            _viewportWindow.AddChild(viewportContainer);
            UI.AddControl(_viewportWindow);

            // --- D. Console Log Window ---
            _consoleWindow = new IWindow
            {
                Title = "Console Window",
                Size = new Vector2(winWidth - 40, 200),
                Position = new Vector2(20, winHeight - 220),
                ShowTitleBar = true,
                ShowCloseButton = true,
                IsDraggable = true,
                IsResizable = true,
                BackgroundColor = new Vector4(0.08f, 0.08f, 0.1f, 0.9f)
            };

            var consoleContainer = new IVBox
            {
                Size = new Vector2(winWidth - 60, 160),
                Position = new Vector2(10, 10),
                AutoSizeChildren = false,
                Interval = 4
            };

            consoleContainer.AddChild(new TextLabel { Text = "[System] Initialization completed successfully.", Size = new Vector2(winWidth - 80, 16), TextScale = 0.7f, TextColor = new Vector4(0.5f, 0.8f, 0.5f, 1.0f) });
            consoleContainer.AddChild(new TextLabel { Text = "[Docking] Use the utility buttons below to test dock.DockWindow(win, Area).", Size = new Vector2(winWidth - 80, 16), TextScale = 0.7f, TextColor = new Vector4(0.3f, 0.6f, 0.9f, 1.0f) });

            // Add docking controls for testing code-based docking
            AddDockingUtilityButtons(_consoleWindow, consoleContainer);

            _consoleWindow.AddChild(consoleContainer);
            UI.AddControl(_consoleWindow);
        }

        /// <summary>
        /// Helper to add a row of buttons to a window container for docking/undocking the window via code.
        /// </summary>
        private void AddDockingUtilityButtons(IWindow window, IVBox parentContainer)
        {
            parentContainer.AddChild(new TextLabel { Text = "Dock Utilities (Code-Based):", Size = new Vector2(200, 16), TextScale = 0.7f, TextColor = new Vector4(0.7f, 0.7f, 0.7f, 1.0f) });

            var row1 = new IHBox { Size = new Vector2(parentContainer.Size.X, 26), Interval = 4, AutoSizeChildren = false };
            var row2 = new IHBox { Size = new Vector2(parentContainer.Size.X, 26), Interval = 4, AutoSizeChildren = false };

            float btnW = (parentContainer.Size.X - 12) / 4f;

            // Row 1 Buttons
            var btnLeft = new TextButton { Text = "Left", Size = new Vector2(btnW, 22), TextScale = 0.65f, ShowBody = true, NormalColor = new Vector4(0.2f, 0.3f, 0.4f, 0.8f) };
            btnLeft.OnClick = () => _dockManager?.DockWindow(window, DockArea.Left);
            row1.AddChild(btnLeft);

            var btnRight = new TextButton { Text = "Right", Size = new Vector2(btnW, 22), TextScale = 0.65f, ShowBody = true, NormalColor = new Vector4(0.2f, 0.3f, 0.4f, 0.8f) };
            btnRight.OnClick = () => _dockManager?.DockWindow(window, DockArea.Right);
            row1.AddChild(btnRight);

            var btnTop = new TextButton { Text = "Top", Size = new Vector2(btnW, 22), TextScale = 0.65f, ShowBody = true, NormalColor = new Vector4(0.2f, 0.3f, 0.4f, 0.8f) };
            btnTop.OnClick = () => _dockManager?.DockWindow(window, DockArea.Top);
            row1.AddChild(btnTop);

            var btnBottom = new TextButton { Text = "Bottom", Size = new Vector2(btnW, 22), TextScale = 0.65f, ShowBody = true, NormalColor = new Vector4(0.2f, 0.3f, 0.4f, 0.8f) };
            btnBottom.OnClick = () => _dockManager?.DockWindow(window, DockArea.Bottom);
            row1.AddChild(btnBottom);

            // Row 2 Buttons
            var btnCenter = new TextButton { Text = "Center", Size = new Vector2(btnW * 1.5f, 22), TextScale = 0.65f, ShowBody = true, NormalColor = new Vector4(0.2f, 0.3f, 0.4f, 0.8f) };
            btnCenter.OnClick = () => _dockManager?.DockWindow(window, DockArea.Center);
            row2.AddChild(btnCenter);

            var btnFloat = new TextButton { Text = "Float Window", Size = new Vector2(btnW * 2.5f, 22), TextScale = 0.65f, ShowBody = true, NormalColor = new Vector4(0.4f, 0.2f, 0.2f, 0.8f) };
            btnFloat.OnClick = () => UndockToFloat(window);
            row2.AddChild(btnFloat);

            parentContainer.AddChild(row1);
            parentContainer.AddChild(row2);
        }

        /// <summary>
        /// Programmatically undocks a window and sets it back to a floating root control.
        /// </summary>
        private void UndockToFloat(IWindow window)
        {
            if (window == null) return;
            
            // Remove from dock parent (will trigger dock manager cleanup via RemoveChild override)
            GameUI.RemoveFromParent(window);

            // Restore standard window configuration
            window.IsDraggable = true;
            window.IsResizable = true;
            window.IsTabbed = false;
            window.ShowTitleBar = true;

            // Set size and position back to default floating values
            window.Size = window.DefaultSize;
            window.Position = new Vector2(100, 120f + UI.ContentInsetTop);

            // Re-add to UI roots list
            UI.AddControl(window);
        }

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);
        }

        public override void RenderState(FrameEventArgs args)
        {
            // Clear screen to a sleek deep charcoal layout background
            _renderer?.Clear(new Vector4(0.04f, 0.04f, 0.05f, 1.0f));

            if (_renderer != null)
            {
                _renderer.Begin();
                
                // Draw header panel below the shell title
                float shellTop = UI.ContentInsetTop;
                _renderer.DrawRect(new Vector2(0, shellTop), new Vector2(Window.ClientSize.X, 60), new Vector4(0.08f, 0.08f, 0.1f, 1.0f), null);
                _renderer.DrawLine(new Vector2(0, shellTop + 59), new Vector2(Window.ClientSize.X, shellTop + 59), new Vector4(0.2f, 0.2f, 0.25f, 0.6f));

                UI.Render(_renderer);
                _renderer.End();
            }
        }

        public override void ResizeState(ResizeEventArgs e)
        {
            base.ResizeState(e);
            _renderer?.Resize(e.Width, e.Height);
            float shellTop = UI.ContentInsetTop;

            // Resize the WindowDockManager
            if (_dockManager != null)
            {
                _dockManager.Position = new Vector2(0, 60f + shellTop);
                _dockManager.Size = new Vector2(e.Width, e.Height - 60f - shellTop);
                _dockManager.RecalculateLayout();
            }

            if (_backBtn != null) _backBtn.Position = new Vector2(20, 15f + shellTop);
            if (_titleLabel != null) _titleLabel.Position = new Vector2(200, 12f + shellTop);
            if (_helpLabel != null) _helpLabel.Position = new Vector2(200, 42f + shellTop);
        }

        public override void DestroyState()
        {
            base.DestroyState();

            _renderer?.Dispose();
            _renderer = null;

            // Ensure the dock manager and all windows are removed from GameUI
            if (UI.Dock == _dockManager)
            {
                UI.Dock = null;
            }

            if (_dockManager != null)
            {
                _dockManager.Dispose();
                _dockManager = null;
            }

            if (_backBtn != null) { UI.RemoveControl(_backBtn); _backBtn = null; }
            if (_titleLabel != null) { UI.RemoveControl(_titleLabel); _titleLabel = null; }
            if (_helpLabel != null) { UI.RemoveControl(_helpLabel); _helpLabel = null; }
            
            if (_hierarchyWindow != null) { UI.RemoveControl(_hierarchyWindow); _hierarchyWindow = null; }
            if (_inspectorWindow != null) { UI.RemoveControl(_inspectorWindow); _inspectorWindow = null; }
            if (_viewportWindow != null) { UI.RemoveControl(_viewportWindow); _viewportWindow = null; }
            if (_consoleWindow != null) { UI.RemoveControl(_consoleWindow); _consoleWindow = null; }
        }
    }
}
