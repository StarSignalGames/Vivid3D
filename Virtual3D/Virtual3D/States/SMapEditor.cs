using Virtual3D.States;
using Virtual3D.UI;
using Virtual3D.Draw;
using OpenTK.Windowing.Common;
using OpenTK.Mathematics;
using OpenTK.Graphics.OpenGL4;
using Virtual3D.World;
using Virtual3D.Scripting;
using Virtual3D.Core;
using VirtualEditor.UI;
using Virtual3D.Input;
using System.IO;
using System.Linq;
using System;

namespace VirtualEditor.States
{
    public enum EditMode
    {
        Select,
        SingleTile,
        Line,
        Rect,
        FilledRect,
        Circle,
        FilledCircle,
        Fill,
        SmartFill
    }

    public class SMapEditor : State
    {
        private Draw2D? _renderer;
        private UI.IMapEditorMainMenu? _mainMenu;
        private IWindow? _bgWindow;
        private ISplitter? _rootSplitter;
        private ISplitter? _topSplitter;
        private ISplitter? _viewportSplitter;

        private IViewport? _viewport;
        private IMapGraph? _mapGraph;
        private IProperties? _properties;
        private IContent? _content;
        private ITileManager? _tileManager;
        private IConversationEditor? _conversationEditor;
        private IEventEditor? _eventEditor;
        private ICinematicEditor? _cinematicEditor;
        private IBlendSpaceEditor? _blendSpaceEditor;
        private IToolBar? _toolBar;

        private IButton? _btnTranslate;
        private IButton? _btnRotate;
        private IButton? _btnScale;
        
        private IButton? _btnPlay;
        private IButton? _btnStop;
        private IButton? _btnViewportDebug;

        public EditMode CurrentEditMode { get; private set; } = EditMode.SingleTile;
        
        private GameMap? _map;
        private GameCamera? _camera;
        private IPostProcessEditor? _ppEditor;
        private IVerticalMenu? _activeViewportMenu;
        private bool _pendingMapUpdate = false;

        public override void InitState()
        {
            base.InitState();
            // Load saved project path before anything else
            EditorGlobals.LoadEditorConfig();

            Virtual3D.Core.GameManager.StateHost = Window;
            GameUI.ClearStatics();
            // Initialize default font for UI (menufont) and Narration (gamefont)
            string menuFontPath = System.IO.Path.Combine(System.AppDomain.CurrentDomain.BaseDirectory, "game/UI/menufont.ttf");
            if (System.IO.File.Exists(menuFontPath)) {
                GameUI.CurrentFont = new Virtual3D.Draw.Font(menuFontPath, 20);
                Console.WriteLine("[SMapEditor] Successfully loaded GameUI.CurrentFont (menufont).");
            }
            
            string gameFontPath = System.IO.Path.Combine(System.AppDomain.CurrentDomain.BaseDirectory, "game/UI/gamefont.ttf");
            if (System.IO.File.Exists(gameFontPath)) {
                GameUI.NarrationFont = new Virtual3D.Draw.Font(gameFontPath, 24);
                Console.WriteLine("[SMapEditor] Successfully loaded GameUI.NarrationFont (gamefont).");
            }
            
            _renderer = new Draw2D(Window.ClientSize.X, Window.ClientSize.Y);

            _mainMenu = new UI.IMapEditorMainMenu
            {
                Size = new Vector2(Window.ClientSize.X, 30),
                Position = Vector2.Zero,
                OnBackToEditor = () => { Window.PopState(); Window.PushState(new SEditorMain()); },
                OnUpdatePhysics = () => _map?.InitPhysics(),
                OnMapSettingsClicked = () => { if (_map != null) EditorGlobals.SelectedObject = (Virtual3D.World.GameObject)_map; },
                OnUndo = () => Virtual3D.Core.HistoryManager.Undo(),
                OnRedo = () => Virtual3D.Core.HistoryManager.Redo(),
                OnCut = () => PerformCut(),
                OnCopy = () => PerformCopy(),
                OnPaste = () => PerformPasteFromMenu()
            };

            _mainMenu.OnTileManagerClicked = () => {
                if (_tileManager == null) {
                    _tileManager = new ITileManager();
                    _tileManager.Position = new Vector2(Window.ClientSize.X / 2 - 300, Window.ClientSize.Y / 2 - 250);
                    UI.AddControl(_tileManager);
                } else {
                    _tileManager.IsVisible = !_tileManager.IsVisible;
                }
            };
            
            _mainMenu.OnPostProcessClicked = () => {
                if (_ppEditor == null) {
                    _ppEditor = new IPostProcessEditor();
                    _ppEditor.Position = new Vector2(Window.ClientSize.X / 2 - 175, Window.ClientSize.Y / 2 - 200);
                    UI.AddControl(_ppEditor);
                } else {
                    _ppEditor.IsVisible = !_ppEditor.IsVisible;
                }
            };
            
            _mainMenu.OnConversationEditorClicked = () => {
                if (_conversationEditor == null) {
                    _conversationEditor = new IConversationEditor();
                    _conversationEditor.Position = new Vector2(Window.ClientSize.X / 2 - 450, Window.ClientSize.Y / 2 - 300);
                    _conversationEditor.ShowCloseButton = true;
                    UI.AddControl(_conversationEditor);
                } else {
                    _conversationEditor.IsVisible = !_conversationEditor.IsVisible;
                    _conversationEditor.IsEnabled = _conversationEditor.IsVisible;
                }
            };

            _mainMenu.OnBlendSpaceEditorClicked = () => {
                if (_blendSpaceEditor == null) {
                    _blendSpaceEditor = new IBlendSpaceEditor();
                    _blendSpaceEditor.Position = new Vector2(Window.ClientSize.X / 2 - 450, Window.ClientSize.Y / 2 - 300);
                    _blendSpaceEditor.ShowCloseButton = true;
                    UI.AddControl(_blendSpaceEditor);
                }                 else {
                    _blendSpaceEditor.IsVisible = !_blendSpaceEditor.IsVisible;
                    _blendSpaceEditor.IsEnabled = _blendSpaceEditor.IsVisible;
                    // Do not ReleasePreviewGpu on mere hide — teardown tanks SceneView FPS.
                }
            };

            _mainMenu.OnEventEditorClicked = () => {
                if (_eventEditor == null) {
                    _eventEditor = new IEventEditor();
                    _eventEditor.Position = new Vector2(Window.ClientSize.X / 2 - 450, Window.ClientSize.Y / 2 - 300);
                    _eventEditor.ShowCloseButton = true;
                    UI.AddControl(_eventEditor);
                } else {
                    _eventEditor.IsVisible = !_eventEditor.IsVisible;
                    _eventEditor.IsEnabled = _eventEditor.IsVisible;
                }
            };

            _mainMenu.OnCinematicEditorClicked = () => {
                if (_content != null) {
                    _content.ActiveDockIndex = 0; // Select the Cinematic Editor tab
                }
            };

            _mainMenu.OnAddPointLight = () => AddLightAtCenter(LightType.Point);
            _mainMenu.OnAddSpotLight = () => AddLightAtCenter(LightType.Spot);
            _mainMenu.OnSaveMap = () =>
            {
                string mapsDir = Path.GetFullPath(Path.Combine(ProjectInfo.CurrentProjectPath, "Assets/Maps"));
                if (!Directory.Exists(mapsDir)) Directory.CreateDirectory(mapsDir);

                FileBrowser.Show(UI, new FileBrowserOptions
                {
                    MemoryKey = "SMapEditor.Save",
                    Title = "Save Map",
                    Mode = FileBrowserMode.Save,
                    InitialDirectory = mapsDir,
                    Filter = "*.map",
                    FilterDisplayName = "Map Files",
                    SelectButtonText = "Save"
                }, path =>
                {
                    if (string.IsNullOrWhiteSpace(path) || _map == null || _camera == null)
                        return;
                    _map.Save(path, _camera);
                    SaveLastMapPath(path);
                    Console.WriteLine($"Saved map to {path}");
                });
            };
            _mainMenu.OnNewMap = () => {
                var dialog = new INewMapDialog();
                dialog.Position = new Vector2(Window.ClientSize.X / 2 - 150, Window.ClientSize.Y / 2 - 140);
                dialog.OnCreate = (w, h, d, tw, th) => {
                    _map = new GameMap(w, h, d, tw, th);
                    HistoryManager.Clear();
                    _pendingMapUpdate = true;
                    // Reset Last Path since it's a new unsaved map
                    SaveLastMapPath(""); 
                    Console.WriteLine($"[SMapEditor] Created new map: {w}x{h}x{d} at {tw}x{th} tile resolution.");
                };
                UI.AddControl(dialog);
            };
            _mainMenu.OnLoadMap = () =>
            {
                string mapsDir = Path.GetFullPath(Path.Combine(ProjectInfo.CurrentProjectPath, "Assets/Maps"));
                if (!Directory.Exists(mapsDir)) Directory.CreateDirectory(mapsDir);

                FileBrowser.Show(UI, new FileBrowserOptions
                {
                    MemoryKey = "SMapEditor.Load",
                    Title = "Load Map",
                    Mode = FileBrowserMode.Open,
                    InitialDirectory = mapsDir,
                    Filter = "*.map",
                    FilterDisplayName = "Map Files",
                    SelectButtonText = "Open"
                }, path =>
                {
                    if (string.IsNullOrWhiteSpace(path) || _camera == null)
                        return;

                    Virtual3D.World.GameMap.BeginLoadAsync(path, _camera).ContinueWith(t =>
                    {
                        if (t.IsCompletedSuccessfully)
                        {
                            _map = t.Result;
                            HistoryManager.Clear();
                            _pendingMapUpdate = true;
                            SaveLastMapPath(path);
                            Console.WriteLine($"[SMapEditor] Successfully background loaded map: {path}");
                        }
                        else
                        {
                            Console.WriteLine($"[SMapEditor] Failed to load map: {t.Exception?.Message}");
                        }
                    });
                });
            };

            _bgWindow = new IWindow
            {
                Title = "Y Map Editor",
                Size = new Vector2(Window.ClientSize.X, Window.ClientSize.Y),
                Position = Vector2.Zero,
                ShowTitleBar = true,
                ShowCloseButton = true,
                ShowMaximizeButton = true,
                ShowMinimizeButton = true,
                DragsOSWindow = true,
                IsDraggable = true,
                IsResizable = false,
                EnableScrollbar = false,
                GlassContent = false,
                GlassTitleBar = false,
                TDRotation = Vector3.Zero
            };
            _bgWindow.MainMenu = _mainMenu;

            // Setup ToolBar
            _toolBar = new IToolBar
            {
                Size = new Vector2(Window.ClientSize.X, 42)
            };
            _bgWindow.ToolBar = _toolBar;

            float contentY = _bgWindow.GetContentOffset();
            float availableHeight = _bgWindow.Size.Y - contentY;

            // Root Splitter (Vertical)
            _rootSplitter = new ISplitter
            {
                Size = new Vector2(_bgWindow.Size.X - 2, availableHeight),
                Position = Vector2.Zero,
                Orientation = SplitterOrientation.Vertical,
                SplitPoint = availableHeight - 200 // 200px from bottom initially
            };

            // Top Splitter (Horizontal)
            _topSplitter = new ISplitter
            {
                Size = new Vector2(_rootSplitter.Size.X, _rootSplitter.SplitPoint),
                Position = Vector2.Zero,
                Orientation = SplitterOrientation.Horizontal,
                SplitPoint = 250
            };

            // Viewport/Properties Splitter (Horizontal)
            _viewportSplitter = new ISplitter
            {
                Orientation = SplitterOrientation.Horizontal,
                SplitPoint = _topSplitter.Size.X - 250 - 380 // sidebar=250, props=380
            };

            _viewport = new IViewport();
            
            _btnViewportDebug = new IButton { Text = "Debug", Size = new Vector2(70, 24), Tooltip = "Debug Settings" };
            _btnViewportDebug.Color = new Vector4(0.2f, 0.2f, 0.2f, 0.5f);
            _btnViewportDebug.HoverColor = new Vector4(0.3f, 0.3f, 0.3f, 0.7f);
            _btnViewportDebug.BorderColor = new Vector4(1, 1, 1, 0.3f);
            _btnViewportDebug.OnClick = () => {
                if (_activeViewportMenu != null && _activeViewportMenu.IsVisible)
                {
                    _activeViewportMenu.Close();
                    _activeViewportMenu = null;
                    return;
                }

                _activeViewportMenu = new IVerticalMenu();
                _activeViewportMenu.AddItem(new IMenuItem("Force No Lighting", null) {
                    IsCheckable = true,
                    IsChecked = _viewport?.ForceNoLighting ?? false,
                    OnToggle = (val) => { if (_viewport != null) _viewport.ForceNoLighting = val; }
                });
                _activeViewportMenu.AddItem(new IMenuItem("Debug Physics", null) {
                    IsCheckable = true,
                    IsChecked = _map?.DebugPhysics ?? false,
                    OnToggle = (val) => { if (_map != null) _map.DebugPhysics = val; }
                });

                _activeViewportMenu.AddItem(new IMenuItem("--- Maps ---", null) { IsSeparator = true });
                _activeViewportMenu.AddItem(new IMenuItem("Color Map", null) {
                    IsCheckable = true,
                    IsChecked = _map?.DebugExportMode == 1,
                    OnToggle = (val) => { if (_map != null) { _map.DebugExportMode = val ? 1 : 0; _activeViewportMenu?.Close(); } }
                });
                _activeViewportMenu.AddItem(new IMenuItem("Normal Map", null) {
                    IsCheckable = true,
                    IsChecked = _map?.DebugExportMode == 2,
                    OnToggle = (val) => { if (_map != null) { _map.DebugExportMode = val ? 2 : 0; _activeViewportMenu?.Close(); } }
                });
                _activeViewportMenu.AddItem(new IMenuItem("Depth Map", null) {
                    IsCheckable = true,
                    IsChecked = _map?.DebugExportMode == 3,
                    OnToggle = (val) => { if (_map != null) { _map.DebugExportMode = val ? 3 : 0; _activeViewportMenu?.Close(); } }
                });
                _activeViewportMenu.AddItem(new IMenuItem("Shadow Map", null) {
                    IsCheckable = true,
                    IsChecked = _map?.DebugExportMode == 4,
                    OnToggle = (val) => { if (_map != null) { _map.DebugExportMode = val ? 4 : 0; _activeViewportMenu?.Close(); } }
                });
                _activeViewportMenu.AddItem(new IMenuItem("World Gradient", null) {
                    IsCheckable = true,
                    IsChecked = _map?.DebugExportMode == 5,
                    OnToggle = (val) => { if (_map != null) { _map.DebugExportMode = val ? 5 : 0; _activeViewportMenu?.Close(); } }
                });
                
                Vector2 pos = _btnViewportDebug.GetAbsolutePosition();
                _activeViewportMenu.Open(pos + new Vector2(0, _btnViewportDebug.Size.Y));
                _activeViewportMenu.CanFocus = true;
                UI.AddControl(_activeViewportMenu);
                _activeViewportMenu.Focus();
            };
            _viewport.OnRequestPaste = (x, y, z) => PerformPaste(x, y, z);
            _viewport.AddChild(_btnViewportDebug);

            _viewport.OnObjectDropped = (obj) => {
                if (_mapGraph != null && _map != null)
                {
                    var roots = _map.Objects.Concat<GameObject>(_map.ParticleEmitters);
                    _mapGraph.TreeView.SetRoots(roots);
                }
            };
            _mapGraph = new IMapGraph();
            _mapGraph.TreeView.OnItemSelected = (obj) => {
                EditorGlobals.SelectedObject = obj;
            };
            _mapGraph.TreeView.OnObjectDroppedOnRoot = (obj) => {
                if (_map != null)
                {
                    var oldParent = obj.Parent;
                    if (oldParent != null)
                    {
                        HistoryManager.Push(new ReparentCommand(_map, obj, oldParent, null));
                        oldParent.RemoveChild(obj);
                    }
                    else
                    {
                        HistoryManager.Push(new CreateObjectCommand(_map, obj));
                    }

                    if (obj is ParticleEmitter emitter)
                    {
                        if (!_map.ParticleEmitters.Contains(emitter)) _map.ParticleEmitters.Add(emitter);
                    }
                    else
                    {
                        if (!_map.Objects.Contains(obj)) _map.Objects.Add(obj);
                    }
                    
                    EditorGlobals.SelectedObject = obj;
                    var roots = _map.Objects.Concat<GameObject>(_map.ParticleEmitters);
                    _mapGraph.TreeView.SetRoots(roots);
                }
            };
            _mapGraph.TreeView.OnItemDoubleClicked = (obj) => {
                if (_viewport != null)
                {
                    _viewport.CenterCameraOn(obj.WorldPosition);
                }
            };
            _mapGraph.TreeView.OnObjectReparented += (obj, oldParent, newParent) => {
                if (_map == null) return;
                
                HistoryManager.Push(new ReparentCommand(_map, obj, oldParent, newParent));

                if (newParent == null)
                {
                    if (obj is ParticleEmitter emitter)
                    {
                        if (!_map.ParticleEmitters.Contains(emitter)) _map.ParticleEmitters.Add(emitter);
                    }
                    else
                    {
                        if (!_map.Objects.Contains(obj)) _map.Objects.Add(obj);
                    }
                }
                else
                {
                    if (obj is ParticleEmitter emitter) _map.ParticleEmitters.Remove(emitter);
                    else _map.Objects.Remove(obj);
                }
            };
            _properties = new IProperties();
            _content = new IContent();

            _cinematicEditor = new ICinematicEditor();
            _content.AddDocked(_cinematicEditor); // Makes it a tab next to Content Browser
                    
            // Nesting
            _viewportSplitter.Control1 = _viewport;
            _viewportSplitter.Control2 = _properties;

            _topSplitter.Control1 = _mapGraph;
            _topSplitter.Control2 = _viewportSplitter;

            _rootSplitter.Control1 = _topSplitter;
            _rootSplitter.Control2 = _content;

            _bgWindow.AddChild(_rootSplitter);
            UI.AddControl(_bgWindow);

            // Initialize Map System for Editor
            _camera = new GameCamera();
            _map = new GameMap(50, 50, 1, 64, 64); // Default blank map
            LoadLastMapFromInfo();
            
            Virtual3D.Core.GameManager.CurrentMap = _map;
            
            if (_viewport != null)
            {
                _viewport.Map = _map;
                _viewport.Camera = _camera;
                _cinematicEditor.TargetCamera = _camera; // Crucial for direct animation
                _viewport.CurrentMode = CurrentEditMode;
            }

            if (_mapGraph != null && _map != null)
            {
                var roots = _map.Objects.Concat<GameObject>(_map.ParticleEmitters);
                _mapGraph.TreeView.SetRoots(roots);
            }

            // Initialize Scripting (compiles all project .cs on boot; Update() hot-reloads every 2s)
            string scriptsDir = Virtual3D.Core.ProjectInfo.CurrentProjectPath;
            ScriptManager.Instance.Init(scriptsDir);
            ScriptManager.Instance.OnScriptsReloaded += OnScriptsReloaded;

// IToolBar was initialized above

            string editorDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "editor");

            _btnTranslate = new IButton { Icon = new Tex2D(Path.Combine(editorDir, "Translate.png")), IconOnly = true, Size = new Vector2(36, 30), Tooltip = "Translate Mode" };
            _btnTranslate.OnClick = () => { EditorGlobals.EditMode = ObjectEditMode.Translate; UpdateToolbarHighlights(); };
            _toolBar.AddTool(_btnTranslate);

            _btnRotate = new IButton { Icon = new Tex2D(Path.Combine(editorDir, "Rotate.png")), IconOnly = true, Size = new Vector2(36, 30), Tooltip = "Rotate Mode" };
            _btnRotate.OnClick = () => { EditorGlobals.EditMode = ObjectEditMode.Rotate; UpdateToolbarHighlights(); };
            _toolBar.AddTool(_btnRotate);

            _btnScale = new IButton { Icon = new Tex2D(Path.Combine(editorDir, "scale.png")), IconOnly = true, Size = new Vector2(36, 30), Tooltip = "Scale Mode" };
            _btnScale.OnClick = () => { EditorGlobals.EditMode = ObjectEditMode.Scale; UpdateToolbarHighlights(); };
            _toolBar.AddTool(_btnScale);

            var spaceSelector = new EnumSelector(typeof(GizmoSpace))
            {
                TextScale = 0.8f,
                Tooltip = "Toggle Gizmo Space (Local/World)",
                SelectedValue = EditorGlobals.GizmoSpace
            };
            spaceSelector.OnValueChanged = (val) => { if (val is GizmoSpace s) EditorGlobals.GizmoSpace = s; };
            _toolBar.AddTool(spaceSelector);

            _toolBar.AddSeparator(15);

            var modeSelector = new EnumSelector(typeof(EditMode))
            {
                TextScale = 0.9f,
                Tooltip = "Select Map Editing Tool",
                SelectedValue = CurrentEditMode
            };
            modeSelector.OnValueChanged = (val) => {
                if (val is EditMode mode)
                {
                    CurrentEditMode = mode;
                    if (_viewport != null) _viewport.CurrentMode = mode;
                }
            };
            _toolBar.AddTool(modeSelector);

            _toolBar.AddSeparator(20);

            _btnPlay = new IButton { Icon = new Tex2D(Path.Combine(editorDir, "RunIcon.png")), IconOnly = true, Size = new Vector2(60, 30), Tooltip = "Start the game simulation" };
            _btnPlay.HorizontalAnchor = UIAnchorX.Center;
            _btnPlay.OnClick = () => { 
                _map?.Play(); 
                if (_viewport != null) { _viewport.AllowEditing = false; _viewport.AllowTileEditing = false; }
                UpdateToolbarHighlights(); 
            };
            _toolBar.AddTool(_btnPlay);

            _btnStop = new IButton { Icon = new Tex2D(Path.Combine(editorDir, "StopIcon.png")), IconOnly = true, Size = new Vector2(60, 30), Tooltip = "Stop the simulation and restore objects" };
            _btnStop.HorizontalAnchor = UIAnchorX.Center;
            _btnStop.OnClick = () => { 
                _map?.Stop(); 
                GameUI.ClearStatics();
                UI?.ResetAllControls();
                _cinematicEditor?.StopPlayback();
                Virtual3D.World.CineAudioTrack.StopAllActive();
                Virtual3D.World.CineVideoTrack.StopAllActive();
                Virtual3D.World.CineTextTrack.StopAllActive();

                // Restore Camera which might have been hijacked by a cinematic event
                if (_viewport != null && _viewport.Camera != null)
                {
                    Virtual3D.Core.GameManager.Camera.Position = _viewport.Camera.Position;
                    Virtual3D.Core.GameManager.Camera.Scale = _viewport.Camera.Scale;
                    Virtual3D.Core.GameManager.Camera.Rotation = _viewport.Camera.Rotation;
                }

                if (_viewport != null) { _viewport.AllowEditing = true; _viewport.AllowTileEditing = true; }
                UpdateToolbarHighlights();
                if (_map != null && _mapGraph != null)
                {
                    EditorGlobals.SelectedObject = null;
                    var roots = _map.Objects.Concat<GameObject>(_map.ParticleEmitters).Where(r => !r.IsEditorTransient);
                    _mapGraph.TreeView.SetRoots(roots);
                }
            };
            _toolBar.AddTool(_btnStop);

            UpdateToolbarHighlights();
        }

        private void UpdateToolbarHighlights()
        {
            if (_btnTranslate != null) _btnTranslate.IsSelected = (EditorGlobals.EditMode == ObjectEditMode.Translate);
            if (_btnRotate != null) _btnRotate.IsSelected = (EditorGlobals.EditMode == ObjectEditMode.Rotate);
            if (_btnScale != null) _btnScale.IsSelected = (EditorGlobals.EditMode == ObjectEditMode.Scale);

            if (_btnPlay != null) _btnPlay.IsSelected = (ProjectInfo.CurrentRunMode == RunMode.Playing);
            if (_btnStop != null) _btnStop.IsSelected = (ProjectInfo.CurrentRunMode == RunMode.Stopped);
        }

        private void AddLightAtCenter(LightType type)
        {
            if (_map == null || _viewport == null || _camera == null) return;

            Vector2 worldPos = _camera.Position; // Center of viewport in world coords

            var light = new GameLight
            {
                Name = $"Light_{_map.Objects.OfType<GameLight>().Count() + 1}",
                Type = type,
                Position = worldPos,
                Color = OpenTK.Mathematics.Vector3.One,
                Intensity = 1.0f,
                CastShadows = true
            };

            _map.Objects.Add(light);
            HistoryManager.Push(new CreateObjectCommand(_map, light));
            var roots = _map.Objects;
            _mapGraph?.TreeView.SetRoots(roots);
            EditorGlobals.SelectedObject = light;
            Console.WriteLine($"Added {type} Light at {worldPos}");
        }

        private void OnScriptsReloaded()
        {
            if (_map == null) return;

            // Update existing scripts dynamically
            for (int i = 0; i < _map.Objects.Count; i++)
            {
                if (_map.Objects[i] is GameScriptObject scriptObject)
                {
                    var newInstance = ScriptManager.Instance.CloneScriptInstanceDynamic(scriptObject);
                    if (newInstance != null)
                    {
                        _map.Objects[i] = newInstance;
                        
                        // If selected, re-select
                        if (EditorGlobals.SelectedObject == scriptObject)
                        {
                            EditorGlobals.SelectedObject = newInstance;
                        }
                    }
                }
            }
            
            // Refresh TreeView roots
            var roots = _map.Objects;
            _mapGraph?.TreeView.SetRoots(roots);
        }

        private void PerformCopy()
        {
            if (_map == null || _map.SelectedTiles.Count == 0) return;

            // Find bounds
            int minX = int.MaxValue, minY = int.MaxValue;
            int maxX = int.MinValue, maxY = int.MinValue;
            int z = _map.SelectedTiles[0].Z;

            foreach (var tile in _map.SelectedTiles)
            {
                minX = Math.Min(minX, tile.X);
                minY = Math.Min(minY, tile.Y);
                maxX = Math.Max(maxX, tile.X);
                maxY = Math.Max(maxY, tile.Y);
            }

            int w = maxX - minX + 1;
            int h = maxY - minY + 1;
            TileClipboard.Tiles = new GameTile?[w, h];

            for (int x = 0; x < w; x++)
            {
                for (int y = 0; y < h; y++)
                {
                    TileClipboard.Tiles[x, y] = _map.GetTile(minX + x, minY + y, z);
                }
            }
            Console.WriteLine($"[SMapEditor] Copied {w}x{h} tiles to clipboard.");
        }

        private void PerformCut()
        {
            if (_map == null || _map.SelectedTiles.Count == 0) return;
            
            PerformCopy();
            
            var changes = new List<(int x, int y, int z, GameTile? oldTile, GameTile? newTile)>();
            foreach (var tile in _map.SelectedTiles)
            {
                var oldTile = _map.GetTile(tile.X, tile.Y, tile.Z);
                if (oldTile != null)
                {
                    changes.Add((tile.X, tile.Y, tile.Z, oldTile, null));
                    _map.SetTile(tile.X, tile.Y, tile.Z, null);
                }
            }
            
            if (changes.Count > 0)
            {
                HistoryManager.Push(new MapTileChangeCommand(_map, changes));
            }
            _map.SelectedTiles.Clear();
        }

        private void PerformPasteFromMenu()
        {
            // If we have a selection and a clipboard, paste at the top-left of the selection
            if (_map != null && _map.SelectedTiles.Count > 0 && TileClipboard.Tiles != null)
            {
                 int minX = _map.SelectedTiles.Min(t => t.X);
                 int minY = _map.SelectedTiles.Min(t => t.Y);
                 int minZ = _map.SelectedTiles.Min(t => t.Z);
                 PerformPaste(minX, minY, minZ);
            }
            else
            {
                Console.WriteLine("[SMapEditor] Select a tile in 'Select' mode to paste.");
            }
        }

        private void PerformPaste(int targetX, int targetY, int targetZ)
        {
            if (_map == null || TileClipboard.Tiles == null) return;

            var changes = new List<(int x, int y, int z, GameTile? oldTile, GameTile? newTile)>();
            int w = TileClipboard.Width;
            int h = TileClipboard.Height;

            for (int x = 0; x < w; x++)
            {
                for (int y = 0; y < h; y++)
                {
                    int tx = targetX + x;
                    int ty = targetY + y;
                    if (_map.IsValidCoordinate(tx, ty, targetZ))
                    {
                        var oldTile = _map.GetTile(tx, ty, targetZ);
                        var newTile = TileClipboard.Tiles[x, y];
                        if (oldTile != newTile)
                        {
                            changes.Add((tx, ty, targetZ, oldTile, newTile));
                            _map.SetTile(tx, ty, targetZ, newTile);
                        }
                    }
                }
            }

            if (changes.Count > 0)
            {
                HistoryManager.Push(new MapTileChangeCommand(_map, changes));
            }
        }

        private void LayoutViewportButtons()
        {
            if (_btnViewportDebug != null && _viewport != null)
            {
                _btnViewportDebug.Position = new Vector2(_viewport.Size.X - _btnViewportDebug.Size.X - 10, 5);
            }
        }

        private void SaveLastMapPath(string path)
        {
            try
            {
                string infoPath = Path.Combine(ProjectInfo.CurrentProjectPath, "mapeditor.info");
                File.WriteAllText(infoPath, path);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SMapEditor] Failed to save last map path: {ex.Message}");
            }
        }

        private void LoadLastMapFromInfo()
        {
            try
            {
                string infoPath = Path.Combine(ProjectInfo.CurrentProjectPath, "mapeditor.info");
                if (File.Exists(infoPath))
                {
                    string path = File.ReadAllText(infoPath);
                    if (File.Exists(path))
                    {
                        Console.WriteLine($"[SMapEditor] Resuming map from: {path}");
                        // Execute async load and wait for result for session resumption
                        _map = Virtual3D.World.GameMap.BeginLoadAsync(path, _camera!).Result;
                        _pendingMapUpdate = true;
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SMapEditor] Failed to load last map info: {ex.Message}");
            }
        }

        public override void UpdateState(FrameEventArgs args)
        {
            float dt = (float)args.Time;
            base.UpdateState(args);
            LayoutViewportButtons();

            ScriptManager.Instance.Update();

            // Handle Viewport Debug Menu auto-close on global click away
            if (_activeViewportMenu != null && _activeViewportMenu.IsVisible)
            {
                if (Virtual3D.Input.GameInput.IsButtonPressed((int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left))
                {
                    if (!_activeViewportMenu.IsMouseOver() && (!_btnViewportDebug?.IsMouseOver() ?? false))
                    {
                        _activeViewportMenu.Close();
                        _activeViewportMenu = null;
                    }
                }
            }

            if (_pendingMapUpdate && _map != null)
            {
                GameManager.CurrentMap = _map; // Ensure global reference is updated for UI sync
                var roots = _map.Objects.Concat<GameObject>(_map.ParticleEmitters);
                _mapGraph?.TreeView.SetRoots(roots);
                if (_viewport != null) _viewport.Map = _map;
                _pendingMapUpdate = false;
                Console.WriteLine("[SMapEditor] UI updated from pending map load.");
            }

            if (ProjectInfo.CurrentRunMode == RunMode.Playing && _viewport != null)
            {
                GameManager.ScreenSize = _viewport.Size - new Vector2(0, _viewport.ShowTitleBar ? _viewport.TitleBarHeight : 0);
                
                // If any cinematic is playing, sync LOCAL camera FROM GLOBAL
                if (GameCine.IsAnyPlaying)
                {
                    if (_camera != null)
                    {
                        _camera.Position = GameManager.Camera.Position;
                        _camera.Scale = GameManager.Camera.Scale;
                        _camera.Rotation = GameManager.Camera.Rotation;
                    }
                }
                else
                {
                    // Normal playing: Sync GLOBAL camera FROM LOCAL (for scripts)
                    if (_camera != null)
                    {
                        GameManager.Camera.Position = _camera.Position;
                        GameManager.Camera.Scale = _camera.Scale;
                        GameManager.Camera.Rotation = _camera.Rotation;
                    }
                }

                // --- Input Synchronization (IGamePreview pattern) ---
                Vector2 viewportPos = _viewport.GetAbsolutePosition() + new Vector2(0, _viewport.ShowTitleBar ? _viewport.TitleBarHeight : 0);
                
                // Backup state
                float oldMx = GameInput.MouseX;
                float oldMy = GameInput.MouseY;
                bool[] oldButtons = (bool[])GameInput.MouseButtons.Clone();

                // Translate mouse to viewport-local coordinates
                float localMx = oldMx - viewportPos.X;
                float localMy = oldMy - viewportPos.Y;
                GameInput.MouseX = localMx;
                GameInput.MouseY = localMy;

                // Mask mouse buttons if not over preview content, to prevent misclicks (e.g. clicking Stop button)
                bool isMouseOverPreview = localMx >= 0 && localMy >= 0 && localMx <= GameManager.ScreenSize.X && localMy <= GameManager.ScreenSize.Y;
                if (!isMouseOverPreview && Virtual3D.UI.GameUI.MouseLockedControl == null)
                {
                    Array.Clear(GameInput.MouseButtons, 0, GameInput.MouseButtons.Length);
                }

                // Update Map Logic with translated input via GameManager
                GameManager.Update(dt);

                // Restore global input state
                GameInput.MouseX = oldMx;
                GameInput.MouseY = oldMy;
                Array.Copy(oldButtons, GameInput.MouseButtons, oldButtons.Length);
            }
            else
            {
                // Normal Editor Update
                GameManager.Update(dt);

                // Keyboard Shortcuts
                if (GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftControl) || 
                    GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.RightControl))
                {
                    if (GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.C)) PerformCopy();
                    if (GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.X)) PerformCut();
                    if (GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.V)) PerformPasteFromMenu();
                    if (GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Z)) HistoryManager.Undo();
                    if (GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Y)) HistoryManager.Redo();
                }
                else
                {
                    // Global Shortcuts (When no Ctrl/Alt held)
                    if (GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.T)) { EditorGlobals.EditMode = ObjectEditMode.Translate; UpdateToolbarHighlights(); }
                    if (GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.R)) { EditorGlobals.EditMode = ObjectEditMode.Rotate; UpdateToolbarHighlights(); }
                    if (GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.S)) { EditorGlobals.EditMode = ObjectEditMode.Scale; UpdateToolbarHighlights(); }
                }
            }
        }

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
            if (_mainMenu != null)
            {
                _mainMenu.Size = new Vector2(e.Width, _mainMenu.Size.Y);
            }
            if (_bgWindow != null)
            {
                _bgWindow.Size = new Vector2(e.Width, e.Height);
                if (_rootSplitter != null)
                {
                    float contentY = _bgWindow.GetContentOffset() - 30;
                    float availableHeight = e.Height - contentY;
                    _rootSplitter.Size = new Vector2(e.Width - 2, availableHeight);
                    _rootSplitter.RecalculateLayout();
                }
            }

            if (_toolBar != null)
            {
                _toolBar.Size = new Vector2(e.Width, _toolBar.Size.Y);
            }

            LayoutViewportButtons();
        }

        public override void DestroyState()
        {
            _map?.Stop();
            _cinematicEditor?.StopPlayback();
            if (GameManager.CurrentMap == _map)
                GameManager.CurrentMap = null;

            _activeViewportMenu?.Close();
            _activeViewportMenu = null;

            _renderer?.Dispose();
            _renderer = null;

            if (UI.MainMenu == _mainMenu)
                UI.MainMenu = null;
            if (_bgWindow != null)
            {
                UI.RemoveControl(_bgWindow);
                _bgWindow = null;
            }

            _map = null;
            _viewport = null;

            base.DestroyState();
        }
    }
}
