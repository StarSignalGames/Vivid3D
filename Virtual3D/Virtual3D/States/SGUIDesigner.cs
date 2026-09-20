using Virtual3D.States;
using Virtual3D.UI;
using Virtual3D.World;
using Virtual3D.Draw;
using Virtual3D.Core;
using OpenTK.Windowing.Common;
using OpenTK.Mathematics;
using VirtualEditor.UI;
using VirtualEditor.Localization;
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
        private IButton? _btnTranslateStep;
        private IButton? _btnResizeStep;
        private IButton? _btnRotateStep;
        private IGizmoStepPopup? _activeStepPopup;

        private IUIControls? _uiControls;
        private IGUIViewport? _guiViewport;
        private IUIProperties? _uiProperties;
        private IContent? _content;
        private IGameUITree? _uiTree;

        public override void InitState()
        {
            base.InitState();
            GameUI.ClearStatics();
            EditorUiFonts.Initialize();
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
            fileMenu.AddItem(new IMenuItem { Text = Loc.T("New UI"), OnClick = () => NewUI() });
            fileMenu.AddItem(new IMenuItem { Text = Loc.T("Load UI"), OnClick = () => LoadUI() });
            fileMenu.AddItem(new IMenuItem { Text = Loc.T("Save UI"), OnClick = () => SaveUI() });
            fileMenu.AddItem(new IMenuItem { IsSeparator = true });
            fileMenu.AddItem(new IMenuItem { Text = Loc.T("Back To Editor"), OnClick = () => { Window.PopState(); Window.PushState(new SEditorMain()); } });

            var editMenu = new IVerticalMenu();
            editMenu.AddItem(new IMenuItem { Text = Loc.T("Undo"), OnClick = () => HistoryManager.Undo(), ShortcutText = "Ctrl+Z" });
            editMenu.AddItem(new IMenuItem { Text = Loc.T("Redo"), OnClick = () => HistoryManager.Redo(), ShortcutText = "Ctrl+Y" });
            editMenu.AddItem(new IMenuItem { IsSeparator = true });
            editMenu.AddItem(new IMenuItem { Text = Loc.T("Delete"), OnClick = () => _guiViewport?.TryDeleteControl(GUIDesignerGlobals.CurrentControl), ShortcutText = "Del" });

            var windowsMenu = new IVerticalMenu();
            windowsMenu.AddItem(new IMenuItem { Text = Loc.T("UI Controls"), OnClick = () => ShowWindow(_uiControls) });
            windowsMenu.AddItem(new IMenuItem { Text = Loc.T("UI Tree"), OnClick = () => ShowWindow(_uiTree) });
            windowsMenu.AddItem(new IMenuItem { Text = Loc.T("GUI Viewport"), OnClick = () => ShowWindow(_guiViewport) });
            windowsMenu.AddItem(new IMenuItem { Text = Loc.T("UI Properties"), OnClick = () => ShowWindow(_uiProperties) });
            windowsMenu.AddItem(new IMenuItem { Text = Loc.T("Content Browser"), OnClick = () => ShowWindow(_content) });

            _mainMenu.AddItem(new IMenuItem { Text = Loc.T("File"), SubMenu = fileMenu });
            _mainMenu.AddItem(new IMenuItem { Text = Loc.T("Edit"), SubMenu = editMenu });
            _mainMenu.AddItem(new IMenuItem { Text = Loc.T("Windows"), SubMenu = windowsMenu });

            UI.MainMenu = _mainMenu;
        }

        private void SetupToolBar()
        {
            _toolBar = new IToolBar
            {
                Size = new Vector2(Window.ClientSize.X, 36),
                Position = new Vector2(0, 24)
            };

            var snapGroup = new ControlGroup(Loc.T("Snap"));
            _btnTranslateStep = new IButton
            {
                Icon = ProceduralIcons.TranslateStep32,
                IconOnly = true,
                Size = new Vector2(23, 20),
                TintIcon = false,
                Tooltip = Loc.T("Translate step (30 px)"),
                OnClick = () =>
                {
                    GUIDesignerGlobals.TranslateStepMode = !GUIDesignerGlobals.TranslateStepMode;
                    UpdateToolbarHighlights();
                },
                OnRightClick = () => ShowDesignerStepPopup(_btnTranslateStep!, DesignerStepKind.Translate)
            };
            snapGroup.AddControl(_btnTranslateStep);

            _btnResizeStep = new IButton
            {
                Icon = ProceduralIcons.ResizeStep32,
                IconOnly = true,
                Size = new Vector2(23, 20),
                TintIcon = false,
                Tooltip = Loc.T("Resize step (30 px)"),
                OnClick = () =>
                {
                    GUIDesignerGlobals.ResizeStepMode = !GUIDesignerGlobals.ResizeStepMode;
                    UpdateToolbarHighlights();
                },
                OnRightClick = () => ShowDesignerStepPopup(_btnResizeStep!, DesignerStepKind.Resize)
            };
            snapGroup.AddControl(_btnResizeStep);

            _btnRotateStep = new IButton
            {
                Icon = ProceduralIcons.RotateStep32,
                IconOnly = true,
                Size = new Vector2(23, 20),
                TintIcon = false,
                Tooltip = Loc.T("Rotate step (5°)"),
                OnClick = () =>
                {
                    GUIDesignerGlobals.RotateStepMode = !GUIDesignerGlobals.RotateStepMode;
                    UpdateToolbarHighlights();
                },
                OnRightClick = () => ShowDesignerStepPopup(_btnRotateStep!, DesignerStepKind.Rotate)
            };
            snapGroup.AddControl(_btnRotateStep);

            _toolBar.AddTool(snapGroup);
            UI.ToolBar = _toolBar;
            UpdateToolbarHighlights();
        }

        private enum DesignerStepKind { Translate, Resize, Rotate }

        private void ShowDesignerStepPopup(UIControl anchor, DesignerStepKind kind)
        {
            _activeStepPopup?.Close();
            _activeStepPopup = null;

            bool isRotation = kind == DesignerStepKind.Rotate;
            float current = kind switch
            {
                DesignerStepKind.Resize => GUIDesignerGlobals.ResizeStepPx,
                DesignerStepKind.Rotate => GUIDesignerGlobals.RotateStepDegrees,
                _ => GUIDesignerGlobals.TranslateStepPx
            };
            string title = kind switch
            {
                DesignerStepKind.Resize => Loc.T("Resize snap (px)"),
                DesignerStepKind.Rotate => Loc.T("Rotation snap (°)"),
                _ => Loc.T("Translation snap (px)")
            };
            string hint = isRotation ? Loc.T("Degrees per snap step") : Loc.T("Pixels per snap step");

            var popup = new IGizmoStepPopup(title, current, isRotation, hint);
            popup.OnClosed = () =>
            {
                if (_activeStepPopup == popup)
                    _activeStepPopup = null;
            };
            popup.OnApply = step =>
            {
                switch (kind)
                {
                    case DesignerStepKind.Resize:
                        GUIDesignerGlobals.ResizeStepPx = step;
                        break;
                    case DesignerStepKind.Rotate:
                        GUIDesignerGlobals.RotateStepDegrees = step;
                        break;
                    default:
                        GUIDesignerGlobals.TranslateStepPx = step;
                        break;
                }
                UpdateToolbarHighlights();
            };

            Vector2 anchorPos = anchor.GetAbsolutePosition();
            popup.Position = anchorPos + new Vector2(-80f, anchor.Size.Y + 4f);
            float maxX = UI.Size.X - popup.Size.X - 8f;
            float maxY = UI.Size.Y - popup.Size.Y - 8f;
            popup.Position = new Vector2(
                Math.Clamp(popup.Position.X, 8f, Math.Max(8f, maxX)),
                Math.Clamp(popup.Position.Y, 8f, Math.Max(8f, maxY)));

            _activeStepPopup = popup;
            UI.AddOverlay(popup);
        }

        private void UpdateToolbarHighlights()
        {
            if (_btnTranslateStep != null)
            {
                _btnTranslateStep.IsSelected = GUIDesignerGlobals.TranslateStepMode;
                _btnTranslateStep.Tooltip = Loc.Tf("Translate step ({0} px)", GUIDesignerGlobals.TranslateStepPx);
            }
            if (_btnResizeStep != null)
            {
                _btnResizeStep.IsSelected = GUIDesignerGlobals.ResizeStepMode;
                _btnResizeStep.Tooltip = Loc.Tf("Resize step ({0} px)", GUIDesignerGlobals.ResizeStepPx);
            }
            if (_btnRotateStep != null)
            {
                _btnRotateStep.IsSelected = GUIDesignerGlobals.RotateStepMode;
                _btnRotateStep.Tooltip = Loc.Tf("Rotate step ({0}°)", GUIDesignerGlobals.RotateStepDegrees);
            }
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
                _uiProperties?.SetTarget(control);
                _uiTree?.TreeView?.SetSelected(control);
            };

            _uiTree.TreeView.OnItemSelected = (control) =>
            {
                _uiProperties?.SetTarget(control);
                _guiViewport?.SetSelectedControl(control);
            };

            HistoryManager.OnHistoryChanged += OnDesignerHistoryChanged;
        }

        private void OnDesignerHistoryChanged()
        {
            _uiTree?.Refresh();
            _uiProperties?.SetTarget(GUIDesignerGlobals.CurrentControl);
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

        private void NewUI()
        {
            if (_guiViewport == null || _uiTree == null)
                return;

            var board = _guiViewport.ViewportUI.Roots.OfType<IDesignerBoard>().FirstOrDefault();
            if (board != null)
            {
                board.ClearChildren();
            }
            else
            {
                _guiViewport.ViewportUI.Roots.Clear();
            }

            _guiViewport.SetSelectedControl(null);
            _uiProperties?.SetTarget(null);
            _uiTree.Refresh();
            HistoryManager.Clear();
            HistoryManager.MarkSaved();
            Console.WriteLine("[SGUIDesigner] New UI canvas.");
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
                Title = Loc.T("Save GUI"),
                Mode = FileBrowserMode.Save,
                InitialDirectory = initialDir,
                Filter = "*.ui",
                FilterDisplayName = Loc.T("UI Files"),
                SelectButtonText = Loc.T("Save")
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
                Title = Loc.T("Load GUI"),
                Mode = FileBrowserMode.Open,
                InitialDirectory = initialDir,
                Filter = "*.ui",
                FilterDisplayName = Loc.T("UI Files"),
                SelectButtonText = Loc.T("Open")
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path) || _guiViewport == null || _uiTree == null)
                    return;

                var loadedControls = ResourceManager.LoadUI(path);
                _guiViewport.ViewportUI.ApplyDocumentSettings(loadedControls);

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
            UpdateToolbarHighlights();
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
            HistoryManager.OnHistoryChanged -= OnDesignerHistoryChanged;

            if (_guiViewport != null)
                _guiViewport.OnControlSelected = null;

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
            _activeStepPopup?.Close();
            _activeStepPopup = null;

            base.DestroyState();
        }
    }
}
