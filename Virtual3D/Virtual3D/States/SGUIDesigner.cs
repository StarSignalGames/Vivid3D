using Virtual3D.States;
using Virtual3D.UI;
using Virtual3D.World;
using Virtual3D.Draw;
using Virtual3D.Core;
using OpenTK.Windowing.Common;
using OpenTK.Mathematics;
using VirtualEditor.UI;
using System;
using System.Linq;

namespace VirtualEditor.States
{
    public class SGUIDesigner : State
    {
        private Draw2D? _renderer;
        private WindowDockManager? _dockManager;
        private IMainMenu? _mainMenu;
        private IToolBar? _toolBar;

        private IUIControls? _uiControls;
        private IGUIViewport? _guiViewport;
        private IUIProperties? _uiProperties;
        private IContent? _content;
        private IGameUITree? _uiTree;

        public override void InitState()
        {
            base.InitState();
            GameUI.ClearStatics();
            GameManager.ScreenSize = new Vector2(Window.ClientSize.X, Window.ClientSize.Y);
            _renderer = new Draw2D(Window.ClientSize.X, Window.ClientSize.Y);
            GameManager.Renderer = _renderer;

            SetupMainMenu();
            SetupToolBar();
            SetupPanels();
            SetupDockLayout();
        }

        private void SetupMainMenu()
        {
            _mainMenu = new IMainMenu
            {
                Size = new Vector2(Window.ClientSize.X, 24),
                Position = Vector2.Zero
            };

            var fileMenu = new IVerticalMenu();
            fileMenu.AddItem(new IMenuItem { Text = "New UI", OnClick = () => Console.WriteLine("New UI") });
            fileMenu.AddItem(new IMenuItem { Text = "Load UI", OnClick = () => LoadUI() });
            fileMenu.AddItem(new IMenuItem { Text = "Save UI", OnClick = () => SaveUI() });
            fileMenu.AddItem(new IMenuItem { IsSeparator = true });
            fileMenu.AddItem(new IMenuItem { Text = "Back To Editor", OnClick = () => { Window.PopState(); Window.PushState(new SEditorMain()); } });

            var editMenu = new IVerticalMenu();
            editMenu.AddItem(new IMenuItem { Text = "Undo", OnClick = () => HistoryManager.Undo(), ShortcutText = "Ctrl+Z" });
            editMenu.AddItem(new IMenuItem { Text = "Redo", OnClick = () => HistoryManager.Redo(), ShortcutText = "Ctrl+Y" });

            var windowsMenu = new IVerticalMenu();
            windowsMenu.AddItem(new IMenuItem { Text = "UI Controls", OnClick = () => ShowWindow(_uiControls) });
            windowsMenu.AddItem(new IMenuItem { Text = "UI Tree", OnClick = () => ShowWindow(_uiTree) });
            windowsMenu.AddItem(new IMenuItem { Text = "GUI Viewport", OnClick = () => ShowWindow(_guiViewport) });
            windowsMenu.AddItem(new IMenuItem { Text = "UI Properties", OnClick = () => ShowWindow(_uiProperties) });
            windowsMenu.AddItem(new IMenuItem { Text = "Content Browser", OnClick = () => ShowWindow(_content) });

            _mainMenu.AddItem(new IMenuItem { Text = "File", SubMenu = fileMenu });
            _mainMenu.AddItem(new IMenuItem { Text = "Edit", SubMenu = editMenu });
            _mainMenu.AddItem(new IMenuItem { Text = "Windows", SubMenu = windowsMenu });

            UI.MainMenu = _mainMenu;
        }

        private void SetupToolBar()
        {
            _toolBar = new IToolBar
            {
                Size = new Vector2(Window.ClientSize.X, 36),
                Position = new Vector2(0, 24)
            };
            UI.ToolBar = _toolBar;
        }

        private void SetupPanels()
        {
            _uiControls = new IUIControls { GlassTitleBar = false, GlassContent = false };
            _guiViewport = new IGUIViewport { GlassTitleBar = false, GlassContent = false };
            _uiProperties = new IUIProperties { GlassTitleBar = false, GlassContent = false };
            _content = new IContent { GlassTitleBar = false, GlassContent = false };
            _uiTree = new IGameUITree { GlassTitleBar = false, GlassContent = false };

            if (_guiViewport.ViewportUI != null)
                _uiTree.SetTargetUI(_guiViewport.ViewportUI);

            _uiControls.OnControlTypeSelected = (type) =>
            {
                _guiViewport.AddControlToViewport(type);
                _uiTree?.Refresh();
            };

            _guiViewport.OnControlSelected = (control) =>
            {
                _uiProperties.SetTarget(control);
                _uiTree?.TreeView.SetSelected(control);
            };

            _uiTree.TreeView.OnItemSelected = (control) =>
            {
                _uiProperties.SetTarget(control);
                _guiViewport.SetSelectedControl(control);
            };
        }

        private void SetupDockLayout()
        {
            float availableHeight = Window.ClientSize.Y - 60f;
            float width = Math.Max(1f, Window.ClientSize.X);

            _dockManager = new WindowDockManager
            {
                Size = new Vector2(Window.ClientSize.X, availableHeight),
                Position = new Vector2(0, 60f),
                LeftWidth = 250f,
                RightWidth = 320f,
                BottomHeight = 200f
            };
            UI.Dock = _dockManager;

            // Left: UI Controls + UI Tree as tabs (replaces legacy IWindow.Dock)
            var leftGroup = new EditorTabGroup();
            leftGroup.AddWindow(_uiControls!);
            leftGroup.AddWindow(_uiTree!);

            // Center: GUI Viewport
            var centerGroup = new EditorTabGroup();
            centerGroup.AddWindow(_guiViewport!);

            // Right: UI Properties
            var rightGroup = new EditorTabGroup();
            rightGroup.AddWindow(_uiProperties!);

            var centerRightSplit = new ISplitter
            {
                Orientation = SplitterOrientation.Horizontal,
                SplitPoint = (width - 320f) / width,
                MinChildSize = 120f
            };
            centerRightSplit.Control1 = centerGroup;
            centerRightSplit.Control2 = rightGroup;

            var upperSplit = new ISplitter
            {
                Orientation = SplitterOrientation.Horizontal,
                SplitPoint = 250f / width,
                MinChildSize = 120f
            };
            upperSplit.Control1 = leftGroup;
            upperSplit.Control2 = centerRightSplit;

            // Bottom: Content Browser
            var bottomGroup = new EditorTabGroup();
            bottomGroup.AddWindow(_content!);

            var rootSplit = new ISplitter
            {
                Orientation = SplitterOrientation.Vertical,
                SplitPoint = (availableHeight - 200f) / Math.Max(1f, availableHeight),
                MinChildSize = 80f
            };
            rootSplit.Control1 = upperSplit;
            rootSplit.Control2 = bottomGroup;

            _dockManager.RootNode = rootSplit;
        }

        private void ShowWindow(IWindow? window)
        {
            if (window == null) return;

            window.IsVisible = true;

            if (window.Parent == null && !UI.Roots.Contains(window) && !UI.EditorRoots.Contains(window))
            {
                GameUI.EnsureFullyUndocked(window);
                window.IsVisible = true;
                window.Size = window.DefaultSize;
                window.Position = new Vector2(
                    (Window.ClientSize.X - window.Size.X) / 2f,
                    (Window.ClientSize.Y - window.Size.Y) / 2f);
                UI.AddControl(window);
            }
        }

        private void SaveUI()
        {
            if (_guiViewport == null) return;

            string? initialDir = null;
            string projectDir = ProjectInfo.CurrentProjectPath;
            if (System.IO.Directory.Exists(projectDir))
            {
                string uiDir = System.IO.Path.Combine(projectDir, "ui");
                if (!System.IO.Directory.Exists(uiDir)) System.IO.Directory.CreateDirectory(uiDir);
                initialDir = uiDir;
            }

            FileBrowser.Show(UI, new FileBrowserOptions
            {
                MemoryKey = "SGUIDesigner.Save",
                Title = "Save GUI",
                Mode = FileBrowserMode.Save,
                InitialDirectory = initialDir,
                Filter = "*.ui",
                FilterDisplayName = "UI Files",
                SelectButtonText = "Save"
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path) || _guiViewport == null)
                    return;
                Vector2 canvasSize = _guiViewport.CanvasSize;
                UISerializer.Save(path, _guiViewport.ViewportUI, canvasSize);
                Console.WriteLine($"[SGUIDesigner] Saved GUI to {path} (Canvas Ref Res: {canvasSize})");
            });
        }

        private void LoadUI()
        {
            if (_guiViewport == null || _uiTree == null) return;

            string? initialDir = null;
            string projectDir = ProjectInfo.CurrentProjectPath;
            if (System.IO.Directory.Exists(projectDir))
            {
                string uiDir = System.IO.Path.Combine(projectDir, "ui");
                initialDir = uiDir;
            }

            FileBrowser.Show(UI, new FileBrowserOptions
            {
                MemoryKey = "SGUIDesigner.Load",
                Title = "Load GUI",
                Mode = FileBrowserMode.Open,
                InitialDirectory = initialDir,
                Filter = "*.ui",
                FilterDisplayName = "UI Files",
                SelectButtonText = "Open"
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path) || _guiViewport == null || _uiTree == null)
                    return;

                var loadedControls = ResourceManager.LoadUI(path);

                var board = _guiViewport.ViewportUI.Roots.OfType<IDesignerBoard>().FirstOrDefault();
                if (board != null)
                {
                    board.ClearChildren();
                    foreach (var ctrl in loadedControls)
                        board.AddChild(ctrl);
                }
                else
                {
                    _guiViewport.ViewportUI.Roots.Clear();
                    foreach (var ctrl in loadedControls)
                        _guiViewport.ViewportUI.AddControl(ctrl);
                }

                _uiTree.Refresh();
                Console.WriteLine($"[SGUIDesigner] Loaded {loadedControls.Count} controls from {path}");
            });
        }

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);
        }

        public override void RenderState(FrameEventArgs args)
        {
            base.RenderState(args);
            if (_renderer == null) return;

            _renderer.Begin();
            _renderer.DrawRect(Vector2.Zero, new Vector2(Window.ClientSize.X, 60), new Vector4(0.08f, 0.08f, 0.1f, 1.0f), null);
            _renderer.DrawLine(new Vector2(0, 59), new Vector2(Window.ClientSize.X, 59), new Vector4(0.2f, 0.2f, 0.25f, 0.6f));
            UI.Render(_renderer);
            _renderer.End();
        }

        public override void ResizeState(ResizeEventArgs e)
        {
            base.ResizeState(e);
            GameManager.ScreenSize = new Vector2(e.Width, e.Height);
            _renderer?.Resize(e.Width, e.Height);

            if (_mainMenu != null)
            {
                _mainMenu.Size = new Vector2(e.Width, 24);
                _mainMenu.Position = Vector2.Zero;
            }

            if (_toolBar != null)
            {
                _toolBar.Size = new Vector2(e.Width, 36);
                _toolBar.Position = new Vector2(0, 24);
            }

            if (_dockManager != null)
            {
                _dockManager.Position = new Vector2(0, 60f);
                _dockManager.Size = new Vector2(e.Width, e.Height - 60f);
                _dockManager.RecalculateLayout();
            }
        }

        public override void DestroyState()
        {
            if (GameManager.Renderer == _renderer)
                GameManager.Renderer = null;

            _renderer?.Dispose();
            _renderer = null;

            if (UI.Dock == _dockManager)
                UI.Dock = null;

            if (_uiControls != null) { GameUI.EnsureFullyUndocked(_uiControls); _uiControls = null; }
            if (_uiTree != null) { GameUI.EnsureFullyUndocked(_uiTree); _uiTree = null; }
            if (_guiViewport != null) { GameUI.EnsureFullyUndocked(_guiViewport); _guiViewport = null; }
            if (_uiProperties != null) { GameUI.EnsureFullyUndocked(_uiProperties); _uiProperties = null; }
            if (_content != null) { GameUI.EnsureFullyUndocked(_content); _content = null; }

            _dockManager?.Dispose();
            _dockManager = null;

            if (UI.MainMenu == _mainMenu) UI.MainMenu = null;
            if (UI.ToolBar == _toolBar) UI.ToolBar = null;

            base.DestroyState();
        }
    }
}
