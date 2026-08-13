using Virtual3D.UI;
using Virtual3D.Graphs;
using Virtual3D.Core;
using OpenTK.Mathematics;
using System;
using System.Linq;
using System.IO;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Professional workspace window for Logic Graphs.
    /// Layout: 
    /// - Vertically split into Top (Workspace) and Bottom (Content Browser).
    /// - Top is horizontally split into Properties (Left) and Graph (Right).
    /// </summary>
    public class ILogicGraphEditor : IWindow
    {
        private IProperties _properties;
        private ILogicVars _varsEditor;
        private IGraphEditor _graphEditor;
        private IContent _contentBrowser;
        private ISplitter _topHorizontalSplitter;
        private ISplitter _sidebarSplitter;
        private ISplitter _mainVerticalSplitter;
        private EditorGraph _graph;
        
        private IMainMenu _mainMenu;
        private IToolBar _toolBar;
        
        private UIControl? _activeNodeSelector;
        private string? _currentFilePath;
        private double _autoSaveTimer = 0;
        private const double AutoSaveInterval = 300.0; // 5 minutes in seconds

        public IGraphEditor GraphEditor => _graphEditor;

        public ILogicGraphEditor()
        {
            Title = "Logic Graph Editor";
            Size = new Vector2(1200, 800);
            ShowTitleBar = true;
            IsDraggable = true;
            IsResizable = true;
            BackgroundColor = new Vector4(0.1f, 0.1f, 0.12f, 1.0f);
            EnableScrollbar = false; // Prevents the whole editor window from scrolling
            DragsOSWindow = true;

            // 1. Initialize Components
            _properties = new IProperties { GlassTitleBar = false, GlassContent = false };
            _varsEditor = new ILogicVars { GlassTitleBar = false, GlassContent = false };
            _graphEditor = new IGraphEditor();
            _contentBrowser = new IContent { GlassTitleBar = false, GlassContent = false };

            // 2. Setup Sidebar Split (Properties | Variables)
            _sidebarSplitter = new ISplitter
            {
                Orientation = SplitterOrientation.Vertical,
                SplitPoint = 400 // Initial split
            };
            _sidebarSplitter.Control1 = _properties;
            _sidebarSplitter.Control2 = _varsEditor;

            // 3. Setup Top Horizontal Split (Sidebar | Graph)
            _topHorizontalSplitter = new ISplitter
            {
                Orientation = SplitterOrientation.Horizontal,
                SplitPoint = 280 // Standard width for sidebar
            };
            _topHorizontalSplitter.Control1 = _sidebarSplitter;
            _topHorizontalSplitter.Control2 = _graphEditor;

            // 3. Setup Main Vertical Split (Top | Content Browser)
            _mainVerticalSplitter = new ISplitter
            {
                Orientation = SplitterOrientation.Vertical,
                SplitPoint = 600 // Take up more height for the graph, making content browser shorter
            };
            _mainVerticalSplitter.Control1 = _topHorizontalSplitter;
            _mainVerticalSplitter.Control2 = _contentBrowser;

            AddChild(_mainVerticalSplitter);

            // 4. Setup Menu and Toolbar
            SetupUI();

            // 4. Initialize Data
            _graph = new EditorGraph();
            _graphEditor.SetGraph(_graph);
            _varsEditor.Graph = _graph;

            // 5. Sync Selection
            _graphEditor.OnSelectionChanged = (nodes) =>
            {
                var firstNode = nodes.FirstOrDefault();
                EditorGlobals.PropertyTarget = firstNode;
            };

            _graphEditor.OnRightClick = () => OpenNodeSelector();
        }

        protected override void LayoutControls()
        {
            base.LayoutControls();
            
            if (_mainVerticalSplitter != null)
            {
                float offset = GetContentOffset();
                _mainVerticalSplitter.Position = Vector2.Zero; // This is inside contentRoot already
                
                // We shouldn't use _scrollContainer's size directly if we want it to fill accurately.
                // IWindow.LayoutControls already sizes _scrollContainer.
                Vector2 contentSize = Size - new Vector2(2, offset + 1);
                _mainVerticalSplitter.Size = contentSize;
                
                _mainVerticalSplitter.RecalculateLayout();
                // _topHorizontalSplitter is automatically sized by _mainVerticalSplitter.RecalculateLayout()
            }
        }

        private void SetupUI()
        {
            // --- Main Menu ---
            var fileMenu = new IVerticalMenu();
            fileMenu.AddItem(new IMenuItem("New Logic Graph", () => NewGraph()));
            fileMenu.AddItem(new IMenuItem("Load Graph...", () => LoadGraph()));
            fileMenu.AddItem(new IMenuItem("", null) { IsSeparator = true });
            fileMenu.AddItem(new IMenuItem("Save Graph", () => SaveGraph()));
            fileMenu.AddItem(new IMenuItem("", null) { IsSeparator = true });
            fileMenu.AddItem(new IMenuItem("Exit Editor", () => ExitEditor()));

            var fileTab = new IMenuItem("File", null) { SubMenu = fileMenu };
            
            _mainMenu = new IMainMenu();
            _mainMenu.AddItem(fileTab);
            MainMenu = _mainMenu;

            // --- ToolBar ---
            _toolBar = new IToolBar();
            
            var compileBtn = new IButton
            {
                Text = "âš™ Compile",
                Size = new Vector2(90, 24),
                Color = new Vector4(0.15f, 0.45f, 0.15f, 1.0f),
                HoverColor = new Vector4(0.25f, 0.65f, 0.25f, 1.0f),
                OnClick = () => CompileGraph()
            };
            _toolBar.AddTool(compileBtn);

            var cleanBtn = new IButton
            {
                Text = "ðŸ§¹ Auto Clean",
                Size = new Vector2(110, 24),
                Color = new Vector4(0.25f, 0.25f, 0.45f, 1.0f),
                HoverColor = new Vector4(0.35f, 0.35f, 0.65f, 1.0f),
                OnClick = () => AutoClean()
            };
            _toolBar.AddTool(cleanBtn);

            ToolBar = _toolBar;
        }

        private void NewGraph()
        {
            _graph = new EditorGraph();
            _graphEditor.SetGraph(_graph);
            _varsEditor.Graph = _graph;
            _currentFilePath = null;
            _autoSaveTimer = 0;
            HistoryManager.Clear();
            HistoryManager.MarkSaved();
            Console.WriteLine("[LogicGraphEditor] Created new graph.");
        }

        private void LoadGraph()
        {
            if (OwnerUI == null) return;

            string initialDir = Path.Combine(ProjectInfo.CurrentProjectPath, "test/graphs");
            if (!Directory.Exists(initialDir))
                initialDir = ProjectInfo.CurrentProjectPath;

            FileBrowser.Show(OwnerUI, new FileBrowserOptions
            {
                MemoryKey = "ILogicGraphEditor.Load",
                Title = "Load Logic Graph",
                Mode = FileBrowserMode.Open,
                InitialDirectory = initialDir,
                Filter = "*.json",
                FilterDisplayName = "Logic Graph",
                SelectButtonText = "Open"
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path)) return;

                try
                {
                    _graph = Virtual3D.Graphs.LogicGraphSerializer.Load(path);
                    _graphEditor.SetGraph(_graph);
                    _varsEditor.Graph = _graph;
                    _currentFilePath = path;
                    _autoSaveTimer = 0;
                    HistoryManager.Clear();
                    HistoryManager.MarkSaved();
                    Console.WriteLine($"[LogicGraphEditor] Loaded graph from {path}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[LogicGraphEditor] Load error: {ex.Message}");
                }
            });
        }

        private void SaveGraph()
        {
            if (OwnerUI == null) return;

            string initialDir = Path.Combine(ProjectInfo.CurrentProjectPath, "test/graphs");
            if (!Directory.Exists(initialDir))
                initialDir = ProjectInfo.CurrentProjectPath;

            FileBrowser.Show(OwnerUI, new FileBrowserOptions
            {
                MemoryKey = "ILogicGraphEditor.Save",
                Title = "Save Logic Graph",
                Mode = FileBrowserMode.Save,
                InitialDirectory = initialDir,
                InitialFileName = "test_logic.json",
                Filter = "*.json",
                FilterDisplayName = "Logic Graph",
                SelectButtonText = "Save"
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path)) return;

                try
                {
                    Virtual3D.Graphs.LogicGraphSerializer.Save(path, _graph);
                    _currentFilePath = path;
                    _autoSaveTimer = 0;
                    HistoryManager.MarkSaved();

                    // Refresh logic library system after saving
                    Virtual3D.Graphs.LogicLibraryManager.Initialize();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[LogicGraphEditor] Save error: {ex.Message}");
                }
            });
        }

        private void AutoSave()
        {
            if (_graph == null || !HistoryManager.IsModified) return;

            string savePath = _currentFilePath;
            if (string.IsNullOrEmpty(savePath))
            {
                string dir = Path.Combine(ProjectInfo.CurrentProjectPath, "test/graphs");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                savePath = Path.Combine(dir, "autosave_logic.json");
            }

            try
            {
                Virtual3D.Graphs.LogicGraphSerializer.Save(savePath, _graph);
                Console.WriteLine($"[Auto-Save] Graph auto-saved to {savePath}");
                VirtualEditor.Utils.Notifications.Send("Auto-Saved:", System.IO.Path.GetFileName(savePath));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Auto-Save] Error: {ex.Message}");
            }
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);

            _autoSaveTimer += args.Time;
            if (_autoSaveTimer >= AutoSaveInterval)
            {
                _autoSaveTimer = 0;
                AutoSave();
            }
        }

        private void ExitEditor()
        {
            OnClose?.Invoke();
        }

        private void CompileGraph()
        {
            Console.WriteLine("[LogicGraphEditor] Compiling Logic Graph... (Not implemented)");
        }

        private void AutoClean()
        {
            if (_graph == null) return;

            var selectedControls = _graphEditor.SelectedNodes.ToList();
            var nodesToClean = selectedControls.Count > 0 
                ? selectedControls.Select(c => c.Node).ToList() 
                : _graph.Nodes.ToList();

            // Filter out isolated nodes
            nodesToClean = nodesToClean.Where(n => n.Inputs.Any(i => i.Links.Count > 0) || n.Outputs.Any(o => o.Links.Count > 0)).ToList();
            if (nodesToClean.Count == 0) return;

            bool fullClean = selectedControls.Count == 0;
            double oldScore = HelperActions.CalculateLayoutScore(_graph);

            // Use the centralized layout engine
            var oldPositions = HelperActions.PerformAutoClean(_graph, nodesToClean, fullClean);

            // Safety Reversion
            double newScore = HelperActions.CalculateLayoutScore(_graph);
            if (!fullClean && newScore > oldScore + 100) // Small tolerance for float errors
            {
                Console.WriteLine($"[LogicGraphEditor] Auto-Clean discarded: New score {newScore:F0} > old score {oldScore:F0}");
                foreach (var kv in oldPositions) kv.Key.Position = kv.Value;
                return;
            }

            _graphEditor.BeginLayoutAnimation(oldPositions, fullClean);
        }

        public void OpenNodeSelector()
        {
            if (_activeNodeSelector != null)
            {
                OwnerUI?.RemoveOverlay(_activeNodeSelector);
                _activeNodeSelector = null;
            }

            var selector = new IMaterialNodeSelector(typeof(LogicNode))
            {
                Graph = _graph,
                Position = (OwnerUI != null) ? OwnerUI.LocalMousePosition : _graphEditor.GetAbsolutePosition() + _graphEditor.LocalMouseHit
            };

            selector.OnNodeSelected = (type, variableName) =>
            {
                // Use variableName as the primary key if provided (used for dynamic nodes)
                // BUT not if it's a variable node! For variable nodes, variableName is the name of the user variable.
                bool isVarNode = type == typeof(LogicGetVariableNode) || type == typeof(LogicSetVariableNode);
                string typeKey = (!string.IsNullOrEmpty(variableName) && !isVarNode) ? variableName : type.Name;
                
                var node = NodeRegistry.CreateNode(typeKey);
                if (node != null)
                {
                    Vector2 activationScreenPos = selector.Position;
                    Vector2 graphEditorScreenPos = _graphEditor.GetAbsolutePosition();
                    Vector2 localToEditor = activationScreenPos - graphEditorScreenPos;
                    node.Position = _graphEditor.ScreenToGraph(localToEditor);
                    
                    // Specific initialization for variable nodes (if relevant)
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

                    _graphEditor.AddNodeToView(node);
                }
            };

            _activeNodeSelector = selector;
            if (OwnerUI != null)
            {
                OwnerUI.AddOverlay(selector);
                GameUI.FocusedControl = selector;
            }
        }
    }
}
