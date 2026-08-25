using Virtual3D.States;
using Virtual3D.UI;
using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.Graphs;
using Virtual3D.Input;
using VirtualEditor.UI;
using VirtualEditor.Localization;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Font = Virtual3D.Draw.Font;
using Keys = OpenTK.Windowing.GraphicsLibraryFramework.Keys;
using VirtualEditor.Utils;

namespace VirtualEditor.States
{
    /// <summary>
    /// Logic graph workspace using the same docking layout as the material / 3D editors.
    /// Left: Properties over Variables. Center: graph. Bottom: content browser.
    /// </summary>
    public class SLogicGraphEditor : State
    {
        private Draw2D? _renderer;
        private WindowDockManager? _dockManager;

        private ILogicGraph? _logicGraph;
        private IProperties? _propertiesEditor;
        private ILogicVars? _varsEditor;
        private IContent? _contentBrowser;
        private IMainMenu? _mainMenu;
        private IToolBar? _toolBar;

        private EditorGraph? _graph;
        private UIControl? _activeNodeSelector;
        private string? _currentFilePath;
        private double _autoSaveTimer;
        private const double AutoSaveInterval = 300.0;

        public override void InitState()
        {
            GameManager.ProjectPath = ProjectInfo.CurrentProjectPath;
            base.InitState();

            EnsureUiFonts();

            GameManager.ScreenSize = new Vector2(Window.ClientSize.X, Window.ClientSize.Y);
            _renderer = new Draw2D(Window.FramebufferSize.X, Window.FramebufferSize.Y);

            SetupChrome();
            SetupDockLayout();

            _graph = new EditorGraph();
            _logicGraph?.SetGraph(_graph);
            if (_varsEditor != null)
                _varsEditor.Graph = _graph;

            if (_logicGraph != null)
            {
                _logicGraph.Editor.OnSelectionChanged = nodes =>
                {
                    EditorGlobals.PropertyTarget = nodes.FirstOrDefault();
                };
                _logicGraph.Editor.OnRightClick = OpenNodeSelector;
            }

            Console.WriteLine("[SLogicGraphEditor] Workspace initialized.");
        }

        private static string GraphsDirectory()
        {
            string project = ProjectInfo.CurrentProjectPath ?? "";
            string dir = Path.Combine(project, "graphs");
            if (!string.IsNullOrWhiteSpace(project))
                Directory.CreateDirectory(dir);
            return Directory.Exists(dir) ? dir : project;
        }

        private static void EnsureUiFonts()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string menuFontPath = Path.Combine(baseDir, "game/UI/menufont.ttf");
            if (GameUI.CurrentFont == null && File.Exists(menuFontPath))
                GameUI.CurrentFont = new Font(menuFontPath, 20);

            if (GameUI.CurrentFont == null)
                Console.WriteLine("[SLogicGraphEditor] WARNING: UI font not loaded (game/UI/menufont.ttf missing). Text will not render.");
        }

        private void SetupChrome()
        {
            var fileMenu = new IVerticalMenu();
            fileMenu.AddItem(new IMenuItem { Text = Loc.T("New Logic Graph"), Icon = ProceduralIcons.New, OnClick = NewGraph });
            fileMenu.AddItem(new IMenuItem { Text = Loc.T("Load Graph..."), Icon = ProceduralIcons.Load, OnClick = LoadGraph });
            fileMenu.AddItem(new IMenuItem { IsSeparator = true });
            fileMenu.AddItem(new IMenuItem { Text = Loc.T("Save Graph"), Icon = ProceduralIcons.Save, OnClick = SaveGraph });
            fileMenu.AddItem(new IMenuItem { IsSeparator = true });
            fileMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Back To Main Editor"),
                Icon = ProceduralIcons.Exit,
                OnClick = () => { Window.PopState(); Window.PushState(new SEditorMain()); }
            });

            _mainMenu = new IMainMenu
            {
                Size = new Vector2(Window.ClientSize.X, 24),
                Position = Vector2.Zero
            };
            _mainMenu.AddItem(new IMenuItem(Loc.T("File"), null) { SubMenu = fileMenu });
            UI.MainMenu = _mainMenu;

            _toolBar = new IToolBar
            {
                Size = new Vector2(Window.ClientSize.X, 36),
                Position = new Vector2(0, 24)
            };

            _toolBar.AddTool(new IButton
            {
                Icon = ProceduralIcons.Compile32,
                IconOnly = true,
                Size = new Vector2(32, 28),
                Color = new Vector4(0.15f, 0.35f, 0.15f, 1.0f),
                HoverColor = new Vector4(0.22f, 0.52f, 0.22f, 1.0f),
                Tooltip = Loc.T("Compile"),
                OnClick = CompileGraph
            });

            _toolBar.AddTool(new IButton
            {
                Icon = ProceduralIcons.Clean32,
                IconOnly = true,
                Size = new Vector2(32, 28),
                Color = new Vector4(0.25f, 0.25f, 0.32f, 1.0f),
                HoverColor = new Vector4(0.35f, 0.35f, 0.44f, 1.0f),
                Tooltip = Loc.T("Auto Clean"),
                OnClick = AutoClean
            });

            UI.ToolBar = _toolBar;
        }

        private void SetupDockLayout()
        {
            float availableHeight = Window.ClientSize.Y - 60f;
            float clientW = Math.Max(1f, Window.ClientSize.X);

            _propertiesEditor = new IProperties { GlassTitleBar = false, GlassContent = false };
            _varsEditor = new ILogicVars { GlassTitleBar = false, GlassContent = false, Size = new Vector2(280, 400) };
            _logicGraph = new ILogicGraph { GlassTitleBar = false, GlassContent = false };
            _contentBrowser = new IContent { GlassTitleBar = false, GlassContent = false };

            _dockManager = new WindowDockManager
            {
                Size = new Vector2(Window.ClientSize.X, availableHeight),
                Position = new Vector2(0, 60f),
                LeftWidth = 280f,
                RightWidth = 300f,
                TopHeight = 200f,
                BottomHeight = 220f
            };
            UI.Dock = _dockManager;

            var propertiesGroup = new EditorTabGroup();
            propertiesGroup.AddWindow(_propertiesEditor);

            var varsGroup = new EditorTabGroup();
            varsGroup.AddWindow(_varsEditor);

            var sidebarSplitter = new ISplitter
            {
                Orientation = SplitterOrientation.Vertical,
                SplitPoint = 0.55f,
                MinChildSize = 80f
            };
            sidebarSplitter.Control1 = propertiesGroup;
            sidebarSplitter.Control2 = varsGroup;

            var graphGroup = new EditorTabGroup();
            graphGroup.AddWindow(_logicGraph);

            var mainSplitter = new ISplitter
            {
                Orientation = SplitterOrientation.Horizontal,
                SplitPoint = 280f / clientW,
                MinChildSize = 80f
            };
            mainSplitter.Control1 = sidebarSplitter;
            mainSplitter.Control2 = graphGroup;

            var contentGroup = new EditorTabGroup();
            contentGroup.AddWindow(_contentBrowser);

            var rootSplitter = new ISplitter
            {
                Orientation = SplitterOrientation.Vertical,
                SplitPoint = (availableHeight - 220f) / Math.Max(1f, availableHeight),
                MinChildSize = 80f
            };
            rootSplitter.Control1 = mainSplitter;
            rootSplitter.Control2 = contentGroup;

            _dockManager.RootNode = rootSplitter;
        }

        private void NewGraph()
        {
            _graph = new EditorGraph();
            _logicGraph?.SetGraph(_graph);
            if (_varsEditor != null)
                _varsEditor.Graph = _graph;
            _currentFilePath = null;
            _autoSaveTimer = 0;
            HistoryManager.Clear();
            HistoryManager.MarkSaved();
            EditorGlobals.PropertyTarget = null;
            Console.WriteLine("[SLogicGraphEditor] Created new graph.");
        }

        private void LoadGraph()
        {
            string initialDir = GraphsDirectory();

            FileBrowser.Show(UI, new FileBrowserOptions
            {
                MemoryKey = "ILogicGraphEditor.Load",
                Title = Loc.T("Load Logic Graph"),
                Mode = FileBrowserMode.Open,
                InitialDirectory = initialDir,
                Filter = "*.lgraph;*.json",
                FilterDisplayName = Loc.T("Logic Graph"),
                SelectButtonText = Loc.T("Open")
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path)) return;

                try
                {
                    _graph = LogicGraphSerializer.Load(path);
                    _logicGraph?.SetGraph(_graph);
                    if (_varsEditor != null)
                        _varsEditor.Graph = _graph;
                    _currentFilePath = path;
                    _autoSaveTimer = 0;
                    HistoryManager.Clear();
                    HistoryManager.MarkSaved();
                    EditorGlobals.PropertyTarget = null;
                    Console.WriteLine($"[SLogicGraphEditor] Loaded graph from {path}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[SLogicGraphEditor] Load error: {ex.Message}");
                }
            });
        }

        private void SaveGraph()
        {
            if (_graph == null) return;

            string initialDir = GraphsDirectory();

            FileBrowser.Show(UI, new FileBrowserOptions
            {
                MemoryKey = "ILogicGraphEditor.Save",
                Title = Loc.T("Save Logic Graph"),
                Mode = FileBrowserMode.Save,
                InitialDirectory = initialDir,
                InitialFileName = string.IsNullOrWhiteSpace(_currentFilePath)
                    ? "logic.lgraph"
                    : Path.GetFileName(LogicGraphSerializer.EnsureExtension(_currentFilePath)),
                Filter = "*.lgraph",
                FilterDisplayName = Loc.T("Logic Graph"),
                SelectButtonText = Loc.T("Save")
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path) || _graph == null) return;

                try
                {
                    LogicGraphSerializer.Save(path, _graph);
                    _currentFilePath = LogicGraphSerializer.EnsureExtension(path);
                    _autoSaveTimer = 0;
                    HistoryManager.MarkSaved();
                    LogicLibraryManager.Initialize();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[SLogicGraphEditor] Save error: {ex.Message}");
                }
            });
        }

        private void AutoSave()
        {
            if (_graph == null || !HistoryManager.IsModified) return;

            string? savePath = _currentFilePath;
            if (string.IsNullOrEmpty(savePath))
            {
                string dir = GraphsDirectory();
                savePath = Path.Combine(dir, "autosave_logic.lgraph");
            }
            else
            {
                savePath = LogicGraphSerializer.EnsureExtension(savePath);
            }

            try
            {
                LogicGraphSerializer.Save(savePath, _graph);
                Console.WriteLine($"[Auto-Save] Graph auto-saved to {savePath}");
                VirtualEditor.Utils.Notifications.Send("Auto-Saved:", Path.GetFileName(savePath));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Auto-Save] Error: {ex.Message}");
            }
        }

        private void CompileGraph()
        {
            if (_graph == null)
            {
                Notifications.Send("Logic Graph:", "No graph to compile.");
                return;
            }

            var errors = new List<string>();
            foreach (var link in _graph.Links)
            {
                if (link.Start?.Owner == null || link.End?.Owner == null
                    || !_graph.Nodes.Contains(link.Start.Owner)
                    || !_graph.Nodes.Contains(link.End.Owner))
                {
                    errors.Add("Dangling link between missing nodes.");
                }
            }

            try
            {
                string tmp = Path.Combine(Path.GetTempPath(), "v3d_logic_compile.lgraph");
                LogicGraphSerializer.Save(tmp, _graph);
                _ = LogicGraphSerializer.Load(tmp);
            }
            catch (Exception ex)
            {
                errors.Add(ex.Message);
            }

            if (errors.Count > 0)
            {
                IMessageBox.Show(UI, Loc.T("Logic Graph Compile Failed"), string.Join("\n", errors));
                return;
            }

            Notifications.Send("Logic Graph:", $"{_graph.Nodes.Count} nodes, {_graph.Links.Count} links — valid.");
        }

        private void AutoClean()
        {
            if (_graph == null || _logicGraph == null) return;

            var selectedControls = _logicGraph.Editor.SelectedNodes.ToList();
            var nodesToClean = selectedControls.Count > 0
                ? selectedControls.Select(c => c.Node).ToList()
                : _graph.Nodes.ToList();

            nodesToClean = nodesToClean
                .Where(n => n.Inputs.Any(i => i.Links.Count > 0) || n.Outputs.Any(o => o.Links.Count > 0))
                .ToList();
            if (nodesToClean.Count == 0) return;

            bool fullClean = selectedControls.Count == 0;
            double oldScore = HelperActions.CalculateLayoutScore(_graph);
            var oldPositions = HelperActions.PerformAutoClean(_graph, nodesToClean, fullClean);

            double newScore = HelperActions.CalculateLayoutScore(_graph);
            if (!fullClean && newScore > oldScore + 100)
            {
                Console.WriteLine($"[SLogicGraphEditor] Auto-Clean discarded: New score {newScore:F0} > old score {oldScore:F0}");
                foreach (var kv in oldPositions) kv.Key.Position = kv.Value;
                return;
            }

            _logicGraph.Editor.BeginLayoutAnimation(oldPositions, fullClean);
        }

        public void OpenNodeSelector()
        {
            if (_logicGraph == null || _graph == null) return;

            if (_activeNodeSelector != null)
            {
                UI.RemoveOverlay(_activeNodeSelector);
                _activeNodeSelector = null;
            }

            var selector = new IMaterialNodeSelector(typeof(LogicNode))
            {
                Graph = _graph,
                Position = UI.LocalMousePosition
            };

            Vector2 pos = selector.Position;
            if (pos.X + selector.Size.X > Window.ClientSize.X)
                pos.X -= selector.Size.X;
            if (pos.Y + selector.Size.Y > Window.ClientSize.Y)
                pos.Y -= selector.Size.Y;
            selector.Position = pos;

            selector.OnNodeSelected = (type, variableName) =>
            {
                bool isVarNode = type == typeof(LogicGetVariableNode) || type == typeof(LogicSetVariableNode);
                string typeKey = (!string.IsNullOrEmpty(variableName) && !isVarNode) ? variableName : type.Name;

                var node = NodeRegistry.CreateNode(typeKey);
                if (node != null && _logicGraph != null)
                {
                    Vector2 activationScreenPos = selector.Position;
                    Vector2 graphEditorScreenPos = _logicGraph.Editor.GetAbsolutePosition();
                    Vector2 localToEditor = activationScreenPos - graphEditorScreenPos;
                    node.Position = _logicGraph.Editor.ScreenToGraph(localToEditor);

                    if (!string.IsNullOrEmpty(variableName) && isVarNode)
                    {
                        if (node is LogicGetVariableNode getVar)
                        {
                            getVar.VariableName = variableName;
                            getVar.SyncType(_graph);
                        }
                        else if (node is LogicSetVariableNode setVar)
                        {
                            setVar.VariableName = variableName;
                            setVar.SyncType(_graph);
                        }
                    }

                    _logicGraph.Editor.AddNodeToView(node);
                }

                UI.RemoveOverlay(selector);
                if (_activeNodeSelector == selector)
                    _activeNodeSelector = null;
            };

            _activeNodeSelector = selector;
            UI.AddOverlay(selector);
            GameUI.FocusedControl = selector;
        }

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);

            _autoSaveTimer += args.Time;
            if (_autoSaveTimer >= AutoSaveInterval)
            {
                _autoSaveTimer = 0;
                AutoSave();
            }

            if (GameInput.IsKeyPressed(Keys.Space))
            {
                bool canOpen = GameUI.FocusedControl == null
                            || GameUI.FocusedControl is IGraphEditor
                            || GameUI.FocusedControl is INodeControl
                            || GameUI.FocusedControl is ILogicGraph;

                if (canOpen)
                    OpenNodeSelector();
            }
        }

        public override void RenderState(FrameEventArgs args)
        {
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
            if (_activeNodeSelector != null)
            {
                UI.RemoveOverlay(_activeNodeSelector);
                _activeNodeSelector = null;
            }

            _renderer?.Dispose();
            _renderer = null;

            if (UI.Dock == _dockManager)
                UI.Dock = null;

            _dockManager?.Dispose();
            _dockManager = null;

            if (UI.MainMenu == _mainMenu) UI.MainMenu = null;
            if (UI.ToolBar == _toolBar) UI.ToolBar = null;

            base.DestroyState();
        }
    }
}
