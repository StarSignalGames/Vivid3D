using Virtual3D.States;
using Virtual3D.UI;
using Virtual3D.Draw;
using OpenTK.Windowing.Common;
using OpenTK.Mathematics;
using Virtual3D.World;
using Virtual3D.Core;
using VirtualEditor.UI;
using System;
using System.IO;
using System.Linq;

namespace VirtualEditor.States
{
    public class SFXDesigner : State
    {
        private Draw2D? _renderer;
        private IWindow? _bgWindow;
        private IFXDesignerMainMenu? _mainMenu;
        private IToolBar? _toolBar;
        private IButton? _btnTranslate, _btnRotate, _btnScale;
        private IButton? _btnTestOnce, _btnTestLoop, _btnStopTest;

        private ISplitter? _rootSplitter; // Vertical
        private ISplitter? _topSplitter;  // Horizontal
        private ISplitter? _middleSplitter; // Horizontal

        private IWindow? _leftPanel;
        private IViewport? _viewport;
        private IProperties? _properties;
        private IContent? _content;
        private IGameMapTreeView? _treeView;

        private IWindow? _libraryWindow, _hierarchyWindow;

        private GameMap? _dummyMap;
        private GameCamera? _camera;

        private void Test(Virtual3D.World.EmitterMode? mode)
        {
            if (EditorGlobals.SelectedObject is ParticleEmitter selected)
            {
                TestRecursive(selected, mode);
            }
            else if (_dummyMap != null)
            {
                // Fallback: Test everything if nothing is selected
                foreach (var e in _dummyMap.ParticleEmitters)
                {
                    TestRecursive(e, mode);
                }
            }
        }

        private void TestRecursive(ParticleEmitter e, Virtual3D.World.EmitterMode? mode)
        {
            if (mode.HasValue)
            {
                e.Mode = mode.Value;
                e.IsPlaying = true;
                e.Reset();
            }
            else
            {
                e.IsPlaying = false;
                e.Particles.Clear();
            }

            foreach (var child in e.Children)
            {
                if (child is ParticleEmitter ce)
                {
                    TestRecursive(ce, mode);
                }
            }
        }

        private void ResetEmitterRecursive(ParticleEmitter e)
        {
            e.Reset();
            foreach (var child in e.Children)
            {
                if (child is ParticleEmitter ce) ResetEmitterRecursive(ce);
            }
        }


        private void UpdateToolbarHighlights()
        {
            Vector4 activeColor = new Vector4(0.3f, 0.3f, 0.5f, 1.0f);
            Vector4 inactiveColor = new Vector4(0.12f, 0.12f, 0.15f, 1.0f);

            if (_btnTranslate != null) _btnTranslate.BackgroundColor = EditorGlobals.EditMode == ObjectEditMode.Translate ? activeColor : inactiveColor;
            if (_btnRotate != null) _btnRotate.BackgroundColor = EditorGlobals.EditMode == ObjectEditMode.Rotate ? activeColor : inactiveColor;
            if (_btnScale != null) _btnScale.BackgroundColor = EditorGlobals.EditMode == ObjectEditMode.Scale ? activeColor : inactiveColor;
        }

        public override void InitState()
        {
            base.InitState();
            GameUI.ClearStatics();
            _renderer = new Draw2D(Window.ClientSize.X, Window.ClientSize.Y);

            _mainMenu = new IFXDesignerMainMenu
            {
                OnBackToEditor = () => { Window.PopState(); Window.PushState(new SEditorMain()); },
                OnNewFX = () =>
                {
                    _dummyMap?.ParticleEmitters.Clear();
                    EditorGlobals.SelectedObject = null;
                },
                OnLoadFX = () =>
                {
                    string? initialDir = null;
                    if (Directory.Exists(ProjectInfo.CurrentProjectPath))
                        initialDir = Path.Combine(ProjectInfo.CurrentProjectPath, "fx");

                    FileBrowser.Show(UI, new FileBrowserOptions
                    {
                        MemoryKey = "SFXDesigner.Load",
                        Title = "Load Particle Effect",
                        Mode = FileBrowserMode.Open,
                        InitialDirectory = initialDir,
                        Filter = "*.pfx",
                        FilterDisplayName = "Particle FX",
                        SelectButtonText = "Open"
                    }, path =>
                    {
                        if (string.IsNullOrWhiteSpace(path))
                            return;
                        try
                        {
                            string json = File.ReadAllText(path);
                            var emitter = ParticleFXSerializer.Load(json);
                            if (emitter != null)
                            {
                                _dummyMap?.ParticleEmitters.Clear();
                                emitter.IgnoreAutoDestroy = true;
                                emitter.Position = Vector2.Zero; // Center in designer
                                _dummyMap?.ParticleEmitters.Add(emitter);
                                ResetEmitterRecursive(emitter);
                                if (_viewport != null) EditorGlobals.SelectedObject = emitter;
                                Console.WriteLine($"Loaded PFX from {path}");
                            }
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"Error loading PFX: {ex.Message}");
                        }
                    });
                },
                OnSaveFX = () =>
                {
                    if (_dummyMap == null || _dummyMap.ParticleEmitters.Count == 0) return;

                    // Find the root emitter (the first one without a parent, or just the first one)
                    var root = _dummyMap.ParticleEmitters.FirstOrDefault(e => e.Parent == null);
                    if (root == null) root = _dummyMap.ParticleEmitters[0];

                    string? initialDir = null;
                    if (Directory.Exists(ProjectInfo.CurrentProjectPath))
                    {
                        string fxDir = Path.Combine(ProjectInfo.CurrentProjectPath, "fx");
                        if (!Directory.Exists(fxDir)) Directory.CreateDirectory(fxDir);
                        initialDir = fxDir;
                    }

                    FileBrowser.Show(UI, new FileBrowserOptions
                    {
                        MemoryKey = "SFXDesigner.Save",
                        Title = "Save Particle Effect",
                        Mode = FileBrowserMode.Save,
                        InitialDirectory = initialDir,
                        Filter = "*.pfx",
                        FilterDisplayName = "Particle FX",
                        SelectButtonText = "Save"
                    }, path =>
                    {
                        if (string.IsNullOrWhiteSpace(path))
                            return;
                        try
                        {
                            string json = ParticleFXSerializer.Save(root);
                            File.WriteAllText(path, json);
                            Console.WriteLine($"Saved PFX to {path}");
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"Error saving PFX: {ex.Message}");
                        }
                    });
                },
                OnSetTestMap = () =>
                {
                    string? initialDir = Directory.Exists(ProjectInfo.CurrentProjectPath)
                        ? Path.Combine(ProjectInfo.CurrentProjectPath, "maps")
                        : null;

                    FileBrowser.Show(UI, new FileBrowserOptions
                    {
                        MemoryKey = "SFXDesigner.SetTestMap",
                        Title = "Set Test Map",
                        Mode = FileBrowserMode.Open,
                        InitialDirectory = initialDir,
                        Filter = "*.map",
                        FilterDisplayName = "Map Files",
                        SelectButtonText = "Open"
                    }, path =>
                    {
                        if (string.IsNullOrWhiteSpace(path) || _dummyMap == null || _camera == null)
                            return;
                        _dummyMap.Load(path, _camera);
                        GameManager.CurrentMap = _dummyMap;
                        foreach (var e in _dummyMap.ParticleEmitters) e.IgnoreAutoDestroy = true;
                        if (_viewport != null) _viewport.Map = _dummyMap;
                        Console.WriteLine($"Loaded test map from {path}");
                    });
                }
            };

            _bgWindow = new IWindow
            {
                Title = "FX Designer",
                Size = new Vector2(Window.ClientSize.X, Window.ClientSize.Y),
                Position = Vector2.Zero,
                ShowTitleBar = true,
                ShowCloseButton = true,
                ShowMaximizeButton = true,
                ShowMinimizeButton = true,
                DragsOSWindow = true,
                IsDraggable = true,
                IsResizable = false,
                EnableScrollbar = false
            };
            _bgWindow.MainMenu = _mainMenu;
            UI.LayoutShellContent(_bgWindow, Window.ClientSize.X, Window.ClientSize.Y);

            _toolBar = new IToolBar { Size = new Vector2(_bgWindow.Size.X, 38) };
            _bgWindow.ToolBar = _toolBar;

            string editorDir = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "editor");

            _btnTranslate = new IButton { Icon = new Tex2D(System.IO.Path.Combine(editorDir, "Translate.png")), IconOnly = true, Size = new Vector2(36, 30), Tooltip = "Translate Emitters" };
            _btnTranslate.OnClick = () => { EditorGlobals.EditMode = ObjectEditMode.Translate; UpdateToolbarHighlights(); };
            _toolBar.AddTool(_btnTranslate);
            _btnTranslate.IsSelected = true;

            _btnRotate = new IButton { Icon = new Tex2D(System.IO.Path.Combine(editorDir, "Rotate.png")), IconOnly = true, Size = new Vector2(36, 30), Tooltip = "Rotate Emitters" };
            _btnRotate.OnClick = () => { EditorGlobals.EditMode = ObjectEditMode.Rotate; UpdateToolbarHighlights(); };
            _toolBar.AddTool(_btnRotate);

            _btnScale = new IButton { Icon = new Tex2D(System.IO.Path.Combine(editorDir, "scale.png")), IconOnly = true, Size = new Vector2(36, 30), Tooltip = "Scale Emitters" };
            _btnScale.OnClick = () => { EditorGlobals.EditMode = ObjectEditMode.Scale; UpdateToolbarHighlights(); };
            _toolBar.AddTool(_btnScale);

            _toolBar.AddSeparator(15);

            _btnTestOnce = new IButton { Text = "Test Once", Size = new Vector2(100, 30), Tooltip = "Run all emitters once" };
            _btnTestOnce.OnClick = () => Test(Virtual3D.World.EmitterMode.Once);
            _toolBar.AddTool(_btnTestOnce);

            _btnTestLoop = new IButton { Text = "Test Loop", Size = new Vector2(100, 30), Tooltip = "Run all emitters in a loop" };
            _btnTestLoop.OnClick = () => Test(Virtual3D.World.EmitterMode.Loop);
            _toolBar.AddTool(_btnTestLoop);

            _btnStopTest = new IButton { Text = "Stop Test", Size = new Vector2(100, 30), Tooltip = "Stop emission and clear particles" };
            _btnStopTest.OnClick = () => Test(null);
            _toolBar.AddTool(_btnStopTest);

            _toolBar.AddSeparator(15);

            var btnUndo = new IButton { Text = "Undo", Size = new Vector2(60, 30), Tooltip = "Undo last action" };
            btnUndo.OnClick = () => Virtual3D.Core.HistoryManager.Undo();
            _toolBar.AddTool(btnUndo);

            var btnRedo = new IButton { Text = "Redo", Size = new Vector2(60, 30), Tooltip = "Redo last action" };
            btnRedo.OnClick = () => Virtual3D.Core.HistoryManager.Redo();
            _toolBar.AddTool(btnRedo);

            UpdateToolbarHighlights();

            float contentY = _bgWindow.TitleBarHeight + 30 + 38;
            float availableHeight = _bgWindow.Size.Y - contentY;

            // Splitters
            _rootSplitter = new ISplitter
            {
                Orientation = SplitterOrientation.Vertical,
                Size = new Vector2(_bgWindow.Size.X, availableHeight),
                SplitPoint = availableHeight - 200
            };

            _topSplitter = new ISplitter
            {
                Orientation = SplitterOrientation.Horizontal,
                SplitPoint = 250
            };

            _middleSplitter = new ISplitter
            {
                Orientation = SplitterOrientation.Horizontal,
                SplitPoint = _bgWindow.Size.X - 250 - 380
            };

            // Components
            _libraryWindow = new IWindow 
            { 
                Title = "Emitter Types", 
                ShowTitleBar = true, 
                IsDraggable = false, 
                IsResizable = false
            };

            var createVBox = new IVBox { Padding = new Vector4(10), Interval = 8, AutoSizeChildren = false };
            _libraryWindow.AddChild(createVBox);

            string[] emitterTypes = { "Standard2DEmitter", "EnergyBurstEmitter", "VortexEmitter", "ShockwaveEmitter", "AdvancedFireEmitter", "TrailEmitter" };
            string[] emitterLabels = { "Standard 2D Emitter", "Energy Burst Emitter", "Vortex Emitter", "Shockwave Emitter", "Advanced Fire Emitter", "Trail Emitter" };

            for (int i = 0; i < emitterTypes.Length; i++)
            {
                var btn = new IButton
                {
                    Text = emitterLabels[i],
                    Size = new Vector2(230, 32),
                    DragContent = new DragContent { Text = emitterTypes[i], Extension = ".emitter" }
                };
                createVBox.AddChild(btn);
            }
            createVBox.Size = new Vector2(250, 400); // Fixed size for scroll content

            _hierarchyWindow = new IWindow { Title = "Map Graph" };
            _treeView = new IGameMapTreeView { Size = new Vector2(250, 600) };
            _treeView.OnItemSelected = (obj) => EditorGlobals.SelectedObject = obj;
            _treeView.OnObjectReparented += (obj, oldParent, newParent) => {
                if (_dummyMap != null && obj is ParticleEmitter pe)
                {
                    if (newParent != null)
                    {
                        if (_dummyMap.ParticleEmitters.Contains(pe)) _dummyMap.ParticleEmitters.Remove(pe);
                    }
                    else
                    {
                        if (!_dummyMap.ParticleEmitters.Contains(pe)) _dummyMap.ParticleEmitters.Add(pe);
                    }
                }
            };
            _hierarchyWindow.AddChild(_treeView);

            _libraryWindow.Dock(_hierarchyWindow);
            _libraryWindow.ActiveDockIndex = -1; // Default to Emitter Types

            _viewport = new IViewport();
            _properties = new IProperties();
            _content = new IContent();
            
            _leftPanel = _libraryWindow;

            // Dummy Map for Viewport
            _dummyMap = new GameMap(10, 10, 1, 64, 64);
            _camera = new GameCamera();
            _viewport.Map = _dummyMap;
            GameManager.CurrentMap = _dummyMap;
            _viewport.Camera = _camera;
            _viewport.AllowEditing = true;
            _viewport.AllowTileEditing = false;
            _viewport.ShowGrid = false;

            // Nesting
            _middleSplitter.Control1 = _viewport;
            _middleSplitter.Control2 = _properties;

            _topSplitter.Control1 = _leftPanel;
            _topSplitter.Control2 = _middleSplitter;

            _rootSplitter.Control1 = _topSplitter;
            _rootSplitter.Control2 = _content;

            _bgWindow.AddChild(_rootSplitter);
            UI.AddControl(_bgWindow);
        }

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);

            // Global Shortcuts are now handled by GameUI.ProcessInput

            _dummyMap?.Update((float)args.Time);

            if (_viewport != null && _dummyMap != null)
            {
                _viewport.OnUpdate(args);

                // Auto-sync tree view when visible (active index 0 is first docked window, i.e., Scene Graph)
                if (_treeView != null && _libraryWindow != null && _libraryWindow.ActiveDockIndex == 0)
                {
                    _treeView.SelectedObject = EditorGlobals.SelectedObject;
                    // Only full rebuild if emitter count changed or we just switched to this tab
                    if (_treeView.SearchQuery == "" && _dummyMap.ParticleEmitters.Count != _lastEmitterCount)
                    {
                        _treeView.SetRoots(_dummyMap.ParticleEmitters);
                        _lastEmitterCount = _dummyMap.ParticleEmitters.Count;
                    }
                }
            }
        }
        
        private int _lastEmitterCount = 0;

        public override void RenderState(FrameEventArgs args)
        {
            base.RenderState(args);
            if (_renderer != null)
            {
                _renderer.Begin();
                UI.Render(_renderer);
                _renderer.End();
            }
        }

        public override void ResizeState(ResizeEventArgs e)
        {
            base.ResizeState(e);
            GameManager.ScreenSize = new Vector2(e.Width, e.Height);
            _renderer?.Resize(e.Width, e.Height);
            if (_bgWindow != null)
            {
                UI.LayoutShellContent(_bgWindow, e.Width, e.Height);
                if (_toolBar != null) _toolBar.Size = new Vector2(_bgWindow.Size.X, _toolBar.Size.Y);
                if (_rootSplitter != null)
                {
                    float contentY = _bgWindow.TitleBarHeight + 30 + 38;
                    _rootSplitter.Size = new Vector2(_bgWindow.Size.X, _bgWindow.Size.Y - contentY);
                    _rootSplitter.RecalculateLayout();
                }
            }
        }

        public override void DestroyState()
        {
            _dummyMap?.Stop();
            if (GameManager.CurrentMap == _dummyMap)
                GameManager.CurrentMap = null;

            _renderer?.Dispose();
            _renderer = null;

            if (_bgWindow != null)
            {
                UI.RemoveControl(_bgWindow);
                _bgWindow = null;
            }

            base.DestroyState();
        }
    }
}
