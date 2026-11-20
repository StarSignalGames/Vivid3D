using Vivid3D.World;
using Vivid3D.Core;
using Vivid3D.UI;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using VirtualEditor.Gizmos;
using VirtualEditor.Localization;

namespace VirtualEditor
{
    public enum ObjectEditMode
    {
        Omni,
        Translate,
        Rotate,
        Scale,
        Align
    }

    public enum GizmoSpace
    {
        Local,
        World,
        Camera
    }

    public enum SelectMode
    {
        Node,
        Mesh,
        Material
    }

    /// <summary>Boolean CSG operation applied between two scene nodes.</summary>
    public enum CsgOperation
    {
        Cut,
        Add,
        Intersect,
        Split,
        Carve
    }

    public enum EditorMode
    {
        Scene,
        Terrain,
        SceneDraw,
        DecalPainter,
        MeshEdit
    }

    /// <summary>Component sub-mode while <see cref="EditorMode.MeshEdit"/> is active.</summary>
    public enum MeshEditComponentMode
    {
        Vertex,
        Lines,
        Triangles
    }

    /// <summary>Scene View mouse look. Freelook needs RMB. AlwaysRotate follows the mouse.</summary>
    public enum CameraMode
    {
        Freelook,
        AlwaysRotate
    }

    /// <summary>How the editor presents the viewport while playing.</summary>
    public enum PlayDisplayMode
    {
        Full,
        Editor
    }

    public enum TerrainEditMode
    {
        Sculpt,
        Paint
    }

    public static class TileClipboard
    {
        public static GameTile?[,] Tiles { get; set; }
        public static int Width => Tiles?.GetLength(0) ?? 0;
        public static int Height => Tiles?.GetLength(1) ?? 0;
    }

    public class EditorConfig
    {
        public string ProjectPath { get; set; } = "";
        public bool ShowViewportGrid { get; set; } = true;

        /// <summary>Scene View billboard icons (lights / cameras / sounds / empty nodes / particle FX).</summary>
        public bool ShowViewportLightIcons { get; set; } = true;
        public bool ShowViewportCameraIcons { get; set; } = true;
        public bool ShowViewportSoundIcons { get; set; } = true;
        public bool ShowViewportEmptyNodeIcons { get; set; } = true;
        public bool ShowViewportParticleFxIcons { get; set; } = true;

        /// <summary>Scene View bottom-left FPS / View / VRAM plate.</summary>
        public bool ShowViewportFpsOverlay { get; set; } = true;

        // Display HDR (editor-global, Vulkan)
        public bool EnableDisplayHdr { get; set; }
        public string HdrOutputMode { get; set; } = "Auto";
        public float HdrPaperWhiteNits { get; set; } = 200f;
        public float HdrMaxNits { get; set; } = 1000f;
        public float HdrUiBrightness { get; set; } = 1f;

        public string UiLanguage { get; set; } = "en";

        /// <summary>Play toolbar: Full vs Editor viewport chrome.</summary>
        public string PlayDisplayMode { get; set; } = "Editor";

        /// <summary>
        /// Last .scene opened or saved in S3DEditor per project: project folder (full path) → absolute .scene path.
        /// Restored when the editor opens that project.
        /// </summary>
        public Dictionary<string, string> LastScenePaths { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Legacy global value. Read once and migrated into <see cref="LastScenePaths"/>; no longer written.</summary>
        public string LastScenePath { get; set; } = "";

        /// <summary>Scene View tool strip edge: 0 left, 1 right, 2 top, 3 bottom.</summary>
        public int SceneToolEdge { get; set; }
        public bool SceneToolCollapsed { get; set; }

        /// <summary>Main editor toolbar edge: 0 top, 1 left, 2 right, 3 bottom.</summary>
        public int ToolBarDock { get; set; }
    }

    public static class EditorGlobals
    {
        static EditorGlobals()
        {
            WindowDockManager.CaptureEditorLayoutState = CaptureLayoutEditorState;
            WindowDockManager.ApplyEditorLayoutState = ApplyLayoutEditorState;
        }

        public static LayoutEditorStateDto CaptureLayoutEditorState()
        {
            return new LayoutEditorStateDto
            {
                EditMode = EditMode.ToString(),
                GizmoSpace = GizmoSpace.ToString(),
                SelectMode = SelectMode.Node.ToString(),
                EditorMode = CurrentEditorMode.ToString(),
                TerrainBrushMode = TerrainBrushMode.ToString(),
                TerrainBrushRadius = TerrainBrushRadius,
                TerrainBrushStrength = TerrainBrushStrength,
                TerrainActivePaintLayer = TerrainActivePaintLayer,
                TranslateStepMode = GizmoGlobals.TranslateStepMode,
                RotateStepMode = GizmoGlobals.RotateStepMode,
                TranslateStep = GizmoGlobals.TranslateStepDegrees,
                RotateStep = GizmoGlobals.RotateStepDegrees,
                AlignToNormal = GizmoGlobals.AlignToNormal,
                SmartAlign = GizmoGlobals.SmartAlign
            };
        }

        public static void ApplyLayoutEditorState(LayoutEditorStateDto state)
        {
            if (state == null)
                return;

            TrySetEnum<ObjectEditMode>(state.EditMode, v => EditMode = v);
            TrySetEnum<GizmoSpace>(state.GizmoSpace, v =>
            {
                GizmoSpace = v;
                SpaceMode = v;
            });
            // Select mode always starts at Node — do not restore Material/Mesh from layout.
            CurrentSelectMode = SelectMode.Node;
            TrySetEnum<EditorMode>(state.EditorMode, v => CurrentEditorMode = v);
            TrySetEnum<TerrainEditMode>(state.TerrainBrushMode, v => TerrainBrushMode = v);

            if (state.TerrainBrushRadius.HasValue)
                TerrainBrushRadius = state.TerrainBrushRadius.Value;
            if (state.TerrainBrushStrength.HasValue)
                TerrainBrushStrength = state.TerrainBrushStrength.Value;
            if (state.TerrainActivePaintLayer.HasValue)
                TerrainActivePaintLayer = state.TerrainActivePaintLayer.Value;
            if (state.TranslateStepMode.HasValue)
                GizmoGlobals.TranslateStepMode = state.TranslateStepMode.Value;
            if (state.RotateStepMode.HasValue)
                GizmoGlobals.RotateStepMode = state.RotateStepMode.Value;
            if (state.TranslateStep.HasValue)
                GizmoGlobals.TranslateStepDegrees = state.TranslateStep.Value;
            if (state.RotateStep.HasValue)
                GizmoGlobals.RotateStepDegrees = state.RotateStep.Value;
            if (state.AlignToNormal.HasValue)
                GizmoGlobals.AlignToNormal = state.AlignToNormal.Value;
            if (state.SmartAlign.HasValue)
                GizmoGlobals.SmartAlign = state.SmartAlign.Value;
        }

        private static void TrySetEnum<T>(string? name, Action<T> set) where T : struct, Enum
        {
            if (!string.IsNullOrWhiteSpace(name) && Enum.TryParse(name, ignoreCase: true, out T value))
                set(value);
        }

        /// <summary>
        /// True when startup args (Manager Open, DocsCapture --project, etc.) already chose a project.
        /// <see cref="LoadEditorConfig"/> must not overwrite that with the last saved hub path.
        /// </summary>
        public static bool ProjectPathFromCommandLine { get; set; }

        /// <summary>
        /// Hub “Run With New Scene”: the next S3DEditor start skips last-scene restore and opens blank.
        /// Does not erase the remembered scene, so a later normal Run still reopens it.
        /// </summary>
        public static bool SkipNextSceneRestore { get; set; }

        /// <summary>
        /// With <see cref="SkipNextSceneRestore"/>: scene file the next 3D Scene Editor should open instead of the remembered one
        /// (set by the MCP bridge's open_editor). Cleared once consumed.
        /// </summary>
        public static string? OpenSceneOnStart { get; set; }

        /// <summary>MCP open_editor with a blank scene: turn the floor reference grid (Tools → Settings → Show Floor Grid) on once the scene starts.</summary>
        public static bool GridOnNextStart { get; set; }

        /// <summary>Remembered last scene per project (normalized project folder → .scene path). Kept across config saves.</summary>
        private static readonly Dictionary<string, string> _lastScenePaths = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Scene View tool strip edge: 0 left, 1 right, 2 top, 3 bottom.</summary>
        public static int SceneToolEdge { get; set; }
        public static bool SceneToolCollapsed { get; set; }

        /// <summary>Main editor toolbar edge: 0 top, 1 left, 2 right, 3 bottom.</summary>
        public static int ToolBarDock { get; set; }

        public static SelectMode CurrentSelectMode { get; set; } = SelectMode.Node;
        public static GameTile? ActiveEditTile { get; set; }
        private static GameObject? _selectedObject;
        private static object? _propertyTarget;
        private static bool _propertyTargetPinned;
        private static readonly List<object> _propertyTargets = new();
        private static readonly List<GraphNode> _selectedNodes = new();

        /// <summary>All scene nodes in the current multi-selection (primary last-clicked is <see cref="SelectedNode"/>).</summary>
        public static IReadOnlyList<GraphNode> SelectedNodes => _selectedNodes;

        public static bool PropertyTargetPinned
        {
            get => _propertyTargetPinned;
            set => _propertyTargetPinned = value;
        }

        public static object? PropertyTarget
        {
            get => _propertyTarget;
            set
            {
                if (MeshEditSession.IsActive)
                {
                    _propertyTarget = MeshEditingProperties.Instance;
                    _propertyTargetPinned = true;
                }
                else
                    _propertyTarget = value;
                SyncPropertyTargetsListFromPrimary();
            }
        }

        /// <summary>
        /// All objects currently bound for Properties multi-edit.
        /// When Count &lt;= 1, behavior matches a single <see cref="PropertyTarget"/>.
        /// </summary>
        public static IReadOnlyList<object> PropertyTargets => _propertyTargets;

        public static GameObject? SelectedObject 
        { 
            get => _selectedObject; 
            set
            {
                _selectedObject = value;
                if (!_propertyTargetPinned)
                {
                    _propertyTarget = value;
                    SyncPropertyTargetsListFromPrimary();
                }
            }
        }

        public static void SetSelection(GraphNode? node, object? propertyTarget, bool pinPropertyTarget)
        {
            if (!ReferenceEquals(_selectedNode, node))
            {
                CurrentGizmo?.CancelDrag();
                CollisionBoxResizeHandles.CancelDrag();
            }

            _selectedNode = node;
            _selectedNodes.Clear();
            if (node != null)
                _selectedNodes.Add(node);

            _selectedObject = node;
            AssignPropertyTarget(propertyTarget, pinPropertyTarget);
        }

        /// <summary>
        /// Replace the scene-node multi-selection. <paramref name="primary"/> is the active
        /// node (gizmo orientation / Properties primary).
        /// </summary>
        public static void SetNodeSelection(IEnumerable<GraphNode?> nodes, GraphNode? primary, bool pinPropertyTarget = false)
        {
            CurrentGizmo?.CancelDrag();
            CollisionBoxResizeHandles.CancelDrag();
            _selectedNodes.Clear();
            foreach (var n in nodes)
            {
                if (n == null) continue;
                if (_selectedNodes.Exists(x => ReferenceEquals(x, n))) continue;
                _selectedNodes.Add(n);
            }

            if (primary != null && !_selectedNodes.Exists(x => ReferenceEquals(x, primary)))
                _selectedNodes.Add(primary);

            _selectedNode = primary ?? (_selectedNodes.Count > 0 ? _selectedNodes[_selectedNodes.Count - 1] : null);
            _selectedObject = _selectedNode;
            if (MeshEditSession.IsActive)
                AssignPropertyTarget(MeshEditingProperties.Instance, pinPropertyTarget: true);
            else
                SetPropertyTargets(_selectedNodes, _selectedNode, pinPropertyTarget);
        }

        /// <summary>Shift-click: add or remove a node from the scene selection.</summary>
        public static void ToggleNodeInSelection(GraphNode node)
        {
            if (node == null) return;
            CurrentGizmo?.CancelDrag();
            CollisionBoxResizeHandles.CancelDrag();

            int idx = _selectedNodes.FindIndex(x => ReferenceEquals(x, node));
            if (idx >= 0)
            {
                _selectedNodes.RemoveAt(idx);
                if (ReferenceEquals(_selectedNode, node))
                    _selectedNode = _selectedNodes.Count > 0 ? _selectedNodes[_selectedNodes.Count - 1] : null;
            }
            else
            {
                _selectedNodes.Add(node);
                _selectedNode = node;
            }

            _selectedObject = _selectedNode;
            if (MeshEditSession.IsActive)
                AssignPropertyTarget(MeshEditingProperties.Instance, pinPropertyTarget: true);
            else
            {
                _propertyTargetPinned = false;
                SetPropertyTargets(_selectedNodes, _selectedNode, pinPropertyTarget: false);
            }
        }

        public static bool IsNodeSelected(GraphNode? node)
        {
            if (node == null) return false;
            return _selectedNodes.Exists(x => ReferenceEquals(x, node));
        }

        /// <summary>
        /// Nodes the gizmo should transform. Drops descendants of other selected nodes
        /// so a parent+child pair is not double-moved.
        /// </summary>
        public static IReadOnlyList<GraphNode> GetGizmoTransformTargets()
        {
            if (_selectedNodes.Count <= 1)
                return _selectedNodes;

            var result = new List<GraphNode>(_selectedNodes.Count);
            foreach (var n in _selectedNodes)
            {
                bool childOfSelected = false;
                for (GraphNode? p = n.Parent as GraphNode; p != null; p = p.Parent as GraphNode)
                {
                    if (_selectedNodes.Exists(x => ReferenceEquals(x, p)))
                    {
                        childOfSelected = true;
                        break;
                    }
                }
                if (!childOfSelected)
                    result.Add(n);
            }
            return result;
        }

        public static void ClearSelection()
        {
            if (_selectedNode != null || _selectedNodes.Count > 0)
            {
                CurrentGizmo?.CancelDrag();
                CollisionBoxResizeHandles.CancelDrag();
            }

            _selectedNode = null;
            _selectedNodes.Clear();
            _selectedObject = null;
            _propertyTarget = null;
            _propertyTargetPinned = false;
            _propertyTargets.Clear();
        }

        /// <summary>
        /// Bind Properties to one or more targets. <paramref name="primary"/> is shown as the
        /// main target; shared editable properties apply to every entry in <paramref name="targets"/>.
        /// </summary>
        public static void SetPropertyTargets(IEnumerable<object?> targets, object? primary, bool pinPropertyTarget)
        {
            if (MeshEditSession.IsActive)
            {
                _propertyTargets.Clear();
                _propertyTargets.Add(MeshEditingProperties.Instance);
                _propertyTarget = MeshEditingProperties.Instance;
                _propertyTargetPinned = true;
                return;
            }

            _propertyTargets.Clear();
            foreach (var t in targets)
            {
                if (t == null) continue;
                if (_propertyTargets.Exists(x => ReferenceEquals(x, t))) continue;
                _propertyTargets.Add(t);
            }

            if (primary != null && !_propertyTargets.Exists(x => ReferenceEquals(x, primary)))
                _propertyTargets.Insert(0, primary);

            if (_propertyTargets.Count == 0)
            {
                _propertyTarget = null;
                _propertyTargetPinned = false;
                return;
            }

            _propertyTarget = primary ?? _propertyTargets[0];
            if (_propertyTarget != null && !ReferenceEquals(_propertyTargets[0], _propertyTarget))
            {
                _propertyTargets.RemoveAll(x => ReferenceEquals(x, _propertyTarget));
                _propertyTargets.Insert(0, _propertyTarget);
            }

            _propertyTargetPinned = pinPropertyTarget;
        }

        private static void AssignPropertyTarget(object? propertyTarget, bool pinPropertyTarget)
        {
            if (MeshEditSession.IsActive)
            {
                _propertyTarget = MeshEditingProperties.Instance;
                _propertyTargetPinned = true;
            }
            else
            {
                _propertyTarget = propertyTarget;
                _propertyTargetPinned = pinPropertyTarget;
            }

            SyncPropertyTargetsListFromPrimary();
        }

        private static void SyncPropertyTargetsListFromPrimary()
        {
            _propertyTargets.Clear();
            if (_propertyTarget != null)
                _propertyTargets.Add(_propertyTarget);
        }
        public static ObjectEditMode EditMode { get; set; } = ObjectEditMode.Translate;
        public static GizmoSpace GizmoSpace { get; set; } = GizmoSpace.Local;
        public static GameGraph? CurrentGraph
        {
            get => _currentGraph;
            set
            {
                _currentGraph = value;
                CurrentScene.Bind(value, ActiveGameCamera ?? EditorCamera);
            }
        }
        private static GameGraph? _currentGraph;
        public static string? CurrentScenePath { get; set; }
        /// <summary>True while a scene is loading off-thread; Scene View skips 3D GPU work.</summary>
        public static bool IsSceneLoading { get; set; }
        public static CameraComponent? EditorCamera
        {
            get => _editorCamera;
            set
            {
                _editorCamera = value;
                // Never install the orbit camera as ActiveCamera while Playing/Paused.
                if (_activeGameCamera == null && !ProjectInfo.IsPlaySession)
                    CurrentScene.SetActiveCamera(value);
            }
        }
        private static CameraComponent? _editorCamera;
        public static CameraComponent? ActiveGameCamera
        {
            get => _activeGameCamera;
            set
            {
                _activeGameCamera = value;

                // During Play/Paused + cinematic, never stomp the cine camera with editor/FPS selection.
                if (ProjectInfo.IsPlaySession)
                {
                    if (GameCine.IsAnyPlaying &&
                        GameManager.ActiveCinematic?.PlaybackContext is CinePlaybackContext ctx &&
                        ctx.ActiveCamera3DOverride != null)
                    {
                        CurrentScene.SetActiveCamera(ctx.ActiveCamera3DOverride);
                        return;
                    }

                    if (value != null)
                        CurrentScene.SetActiveCamera(value);
                    // Do NOT fall back to EditorCamera during Play/Paused.
                    return;
                }

                CurrentScene.SetActiveCamera(value ?? _editorCamera);
            }
        }
        private static CameraComponent? _activeGameCamera;
        public static float EditorCameraYaw { get; set; }
        public static float EditorCameraPitch { get; set; } = OpenTK.Mathematics.MathHelper.DegreesToRadians(-20);

        /// <summary>
        /// When true, the cinematic editor's Preview Camera is driving the SceneView editor camera.
        /// Rendering and 3D audio listener should follow <see cref="EditorCamera"/>, not the
        /// activated game/cine track camera node.
        /// </summary>
        public static bool CinematicPreviewCameraActive { get; set; }

        public static GizmoBase? CurrentGizmo { get; set; }

        // -----------------------------------------------------------------------
        // Terrain editor state
        public static EditorMode CurrentEditorMode { get; set; } = EditorMode.Scene;

        /// <summary>Whole-scene viewport shading (Render menu). Forwards to <see cref="Vivid3D.Draw.GameRenderer.ViewportRenderMode"/>.</summary>
        public static Vivid3D.Draw.ViewportRenderMode ViewportRenderMode
        {
            get => Vivid3D.Draw.GameRenderer.ViewportRenderMode;
            set => Vivid3D.Draw.GameRenderer.ViewportRenderMode = value;
        }
        public static TerrainEditMode TerrainBrushMode { get; set; } = TerrainEditMode.Paint;
        public static float TerrainBrushRadius { get; set; } = 1f;
        public static float TerrainBrushStrength { get; set; } = 0.3f;
        public static int TerrainActivePaintLayer { get; set; } = 0;
        /// <summary>The terrain currently being edited. Set when entering Terrain mode.</summary>
        public static Vivid3D.World.TerrainData? ActiveTerrain { get; set; }

        // -----------------------------------------------------------------------
        // Decal painter state
        public static float DecalBrushSize { get; set; } = 1f;
        public static string DecalAlbedoPath { get; set; } = "";
        public static string DecalNormalPath { get; set; } = "";
        public static Vivid3D.Draw.Tex2D? DecalAlbedoPreview { get; set; }
        public static Vivid3D.Draw.Tex2D? DecalNormalPreview { get; set; }

        /// <summary>
        /// Legacy: previously selected GameRendererRust. Always false — Scene View / tests use C# GameRenderer.
        /// </summary>
        public static bool UseRustGameRenderer { get; set; } = false;

        // From former EditorGlobals
        public static GizmoSpace SpaceMode { get; set; } = GizmoSpace.Local;

        /// <summary>Scene View camera mouse mode. Not saved; Freelook is the default each session.</summary>
        public static CameraMode CameraMode { get; set; } = CameraMode.Freelook;

        private static GraphNode? _selectedNode;
        public static GraphNode? SelectedNode
        {
            get => _selectedNode;
            set
            {
                if (ReferenceEquals(_selectedNode, value)
                    && _selectedNodes.Count <= 1
                    && (_selectedNodes.Count == 0 || ReferenceEquals(_selectedNodes[0], value)))
                    return;

                _selectedNode = value;
                CurrentGizmo?.CancelDrag();
                CollisionBoxResizeHandles.CancelDrag();
                _selectedNodes.Clear();
                if (value != null)
                    _selectedNodes.Add(value);
            }
        }

        public static EditorGrid Grid { get; } = new EditorGrid();

        /// <summary>Show the floor reference grid in the 3D scene view (overlay only).</summary>
        public static bool ShowViewportGrid { get; set; } = true;

        /// <summary>Scene View billboard icons for lights / cameras / sounds / empty transform nodes / particle FX.</summary>
        public static bool ShowViewportLightIcons { get; set; } = true;
        public static bool ShowViewportCameraIcons { get; set; } = true;
        public static bool ShowViewportSoundIcons { get; set; } = true;
        public static bool ShowViewportEmptyNodeIcons { get; set; } = true;
        public static bool ShowViewportParticleFxIcons { get; set; } = true;

        /// <summary>Scene View bottom-left FPS / View / VRAM plate.</summary>
        public static bool ShowViewportFpsOverlay { get; set; } = true;

        /// <summary>Fired when <see cref="ViewportRenderMode"/> changes (menu bar + Scene View dropdown).</summary>
        public static event Action? ViewportRenderModeChanged;

        public static void SetViewportRenderMode(Vivid3D.Draw.ViewportRenderMode mode)
        {
            if (ViewportRenderMode == mode)
            {
                ViewportRenderModeChanged?.Invoke();
                return;
            }
            ViewportRenderMode = mode;
            ViewportRenderModeChanged?.Invoke();
            // Idle Scene View otherwise keeps the last SDR until the camera moves.
            GlobalWindows.SceneView?.RequestViewportRefresh();
        }

        /// <summary>Persisted play chrome mode (Full / Editor). Used by the S3DEditor play toolbar.</summary>
        public static PlayDisplayMode PreferredPlayDisplayMode { get; set; } = PlayDisplayMode.Editor;

        public static Vivid3D.Draw.Mesh? GetViewportGridMesh() =>
            ShowViewportGrid ? Grid.GetMesh() : null;

        private static string ConfigFilePath =>
            VirtualInstall.ResolveWritableFilePath(
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "editor_config.json"));

        /// <summary>Beside-exe config used before LocalAppData overlay existed (installed layouts).</summary>
        private static string LegacyConfigFilePath =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "editor_config.json");

        public static void SaveEditorConfig()
        {
            try
            {
                var config = new EditorConfig
                {
                    ProjectPath = ProjectInfo.CurrentProjectPath,
                    ShowViewportGrid = ShowViewportGrid,
                    ShowViewportLightIcons = ShowViewportLightIcons,
                    ShowViewportCameraIcons = ShowViewportCameraIcons,
                    ShowViewportSoundIcons = ShowViewportSoundIcons,
                    ShowViewportEmptyNodeIcons = ShowViewportEmptyNodeIcons,
                    ShowViewportParticleFxIcons = ShowViewportParticleFxIcons,
                    ShowViewportFpsOverlay = ShowViewportFpsOverlay,
                    EnableDisplayHdr = Vivid3D.Draw.HdrDisplay.Enable,
                    HdrOutputMode = Vivid3D.Draw.HdrDisplay.PreferredMode.ToString(),
                    HdrPaperWhiteNits = Vivid3D.Draw.HdrDisplay.PaperWhiteNits,
                    HdrMaxNits = Vivid3D.Draw.HdrDisplay.MaxNits,
                    HdrUiBrightness = Vivid3D.Draw.HdrDisplay.UiBrightness,
                    UiLanguage = Loc.Current.ToIsoCode(),
                    PlayDisplayMode = PreferredPlayDisplayMode.ToString(),
                    LastScenePaths = GetLastScenePathsForSave(),
                    SceneToolEdge = SceneToolEdge,
                    SceneToolCollapsed = SceneToolCollapsed,
                    ToolBarDock = ToolBarDock
                };
                string json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(ConfigFilePath, json);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Failed to save editor config: {ex.Message}");
            }
        }

        public static void LoadEditorConfig()
        {
            try
            {
                string path = ConfigFilePath;
                if (!File.Exists(path)
                    && !string.Equals(path, LegacyConfigFilePath, StringComparison.OrdinalIgnoreCase)
                    && File.Exists(LegacyConfigFilePath))
                {
                    path = LegacyConfigFilePath;
                }

                if (File.Exists(path))
                {
                    string json = File.ReadAllText(path);
                    var config = JsonSerializer.Deserialize<EditorConfig>(json);
                    if (config != null)
                    {
                        ShowViewportGrid = config.ShowViewportGrid;
                        SceneToolEdge = Math.Clamp(config.SceneToolEdge, 0, 3);
                        SceneToolCollapsed = config.SceneToolCollapsed;
                        ToolBarDock = Math.Clamp(config.ToolBarDock, 0, 3);
                        ShowViewportLightIcons = config.ShowViewportLightIcons;
                        ShowViewportCameraIcons = config.ShowViewportCameraIcons;
                        ShowViewportSoundIcons = config.ShowViewportSoundIcons;
                        ShowViewportEmptyNodeIcons = config.ShowViewportEmptyNodeIcons;
                        ShowViewportParticleFxIcons = config.ShowViewportParticleFxIcons;
                        ShowViewportFpsOverlay = config.ShowViewportFpsOverlay;
                        // Restore last hub project only when nothing was passed on the command line.
                        // Manager Open / CLI paths set ProjectPathFromCommandLine first; overwriting
                        // them here made VirtualEditor always reopen the previous project.
                        if (!ProjectPathFromCommandLine
                            && !string.IsNullOrWhiteSpace(config.ProjectPath)
                            && Directory.Exists(config.ProjectPath))
                        {
                            ProjectInfo.CurrentProjectPath = config.ProjectPath;
                        }
                        else if (ProjectPathFromCommandLine)
                        {
                            Console.WriteLine(
                                $"[EditorConfig] Keeping command-line project: {ProjectInfo.CurrentProjectPath}");
                            // Persist Manager/CLI selection so a later editor restart without args matches.
                            SaveEditorConfig();
                        }

                        Vivid3D.Draw.HdrDisplay.Enable = config.EnableDisplayHdr;
                        if (Enum.TryParse<Vivid3D.Draw.HdrOutputMode>(config.HdrOutputMode ?? "Auto", out var hdrMode))
                            Vivid3D.Draw.HdrDisplay.PreferredMode = hdrMode;
                        Vivid3D.Draw.HdrDisplay.PaperWhiteNits = config.HdrPaperWhiteNits > 1f ? config.HdrPaperWhiteNits : 200f;
                        Vivid3D.Draw.HdrDisplay.MaxNits = config.HdrMaxNits > 1f ? config.HdrMaxNits : 1000f;
                        Vivid3D.Draw.HdrDisplay.UiBrightness = config.HdrUiBrightness > 0.01f ? config.HdrUiBrightness : 1f;
                        Vivid3D.Draw.HdrDisplay.ClampSettings();

                        Loc.SetLanguage(AppLanguageCodes.FromIsoCode(config.UiLanguage));

                        if (!string.IsNullOrWhiteSpace(config.PlayDisplayMode)
                            && Enum.TryParse(config.PlayDisplayMode, ignoreCase: true, out PlayDisplayMode playMode))
                            PreferredPlayDisplayMode = playMode;

                        _lastScenePaths.Clear();
                        if (config.LastScenePaths != null)
                        {
                            foreach (var kv in config.LastScenePaths)
                            {
                                string key = NormalizeProjectKey(kv.Key);
                                if (key.Length > 0 && !string.IsNullOrWhiteSpace(kv.Value))
                                    _lastScenePaths[key] = kv.Value.Trim();
                            }
                        }
                        // Migrate the old global LastScenePath to the project it was saved with.
                        if (!string.IsNullOrWhiteSpace(config.LastScenePath) && !string.IsNullOrWhiteSpace(config.ProjectPath))
                        {
                            string legacyKey = NormalizeProjectKey(config.ProjectPath);
                            if (legacyKey.Length > 0 && !_lastScenePaths.ContainsKey(legacyKey))
                                _lastScenePaths[legacyKey] = config.LastScenePath.Trim();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Failed to load editor config: {ex.Message}");
            }

            EditorSettings.Load();

            if (!string.IsNullOrWhiteSpace(ProjectInfo.CurrentProjectPath))
                ResourceManager.InitVFS(ProjectInfo.CurrentProjectPath);
        }

        /// <summary>Normalized project folder key used for per-project last-scene lookup. Empty when no project.</summary>
        private static string NormalizeProjectKey(string? projectPath)
        {
            if (string.IsNullOrWhiteSpace(projectPath))
                return "";
            try
            {
                string full = Path.GetFullPath(projectPath.Trim());
                return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch
            {
                return "";
            }
        }

        private static string CurrentProjectKey() => NormalizeProjectKey(ProjectInfo.CurrentProjectPath);

        /// <summary>Last .scene for the currently open project, or null if none is remembered.</summary>
        public static string? GetLastScenePathForCurrentProject()
        {
            string key = CurrentProjectKey();
            if (key.Length == 0)
                return null;
            if (!_lastScenePaths.TryGetValue(key, out var path) || string.IsNullOrWhiteSpace(path))
                return null;
            return ResolveScenePathAgainstProject(path, key);
        }

        /// <summary>
        /// Map written to editor_config. The current project's entry follows the open scene; a blank scene
        /// keeps the previous entry so the next normal Run still restores it. File → New Scene removes it.
        /// </summary>
        private static Dictionary<string, string> GetLastScenePathsForSave()
        {
            string key = CurrentProjectKey();
            if (key.Length > 0 && !string.IsNullOrWhiteSpace(CurrentScenePath))
            {
                string? absolute = ResolveScenePathAgainstProject(CurrentScenePath, key);
                // Only remember scenes that belong to this project folder.
                if (!string.IsNullOrWhiteSpace(absolute)
                    && (absolute.StartsWith(key + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                        || absolute.StartsWith(key + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                {
                    _lastScenePaths[key] = absolute;
                }
            }

            return new Dictionary<string, string>(_lastScenePaths, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Turn a project-relative or absolute scene path into an absolute disk path under
        /// <paramref name="projectKey"/>. Returns null when the path cannot be resolved.
        /// </summary>
        private static string? ResolveScenePathAgainstProject(string path, string projectKey)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;

            try
            {
                string trimmed = path.Trim();
                string full;
                if (Path.IsPathRooted(trimmed))
                {
                    full = Path.GetFullPath(trimmed);
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(projectKey))
                        return null;
                    full = Path.GetFullPath(Path.Combine(projectKey, trimmed));
                }

                return full;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Remember the last opened/saved scene and flush editor_config.json.</summary>
        public static void RememberOpenScene(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                CurrentScenePath = null;
                string key = CurrentProjectKey();
                if (key.Length > 0)
                    _lastScenePaths.Remove(key);
                SaveEditorConfig();
                return;
            }

            try
            {
                string key = CurrentProjectKey();
                string? absolute = ResolveScenePathAgainstProject(path, key);
                if (string.IsNullOrWhiteSpace(absolute))
                {
                    Console.WriteLine($"[EditorConfig] RememberOpenScene: could not resolve '{path}'.");
                    return;
                }

                // Editor title / Save use the project-relative form.
                CurrentScenePath = ResourceManager.NormalizePath(absolute);

                // Persist the absolute path so restore survives NormalizePath + restart.
                if (key.Length > 0
                    && (absolute.StartsWith(key + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                        || absolute.StartsWith(key + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                {
                    _lastScenePaths[key] = absolute;
                }

                SaveEditorConfig();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[EditorConfig] RememberOpenScene failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Fixes legacy script references and regenerates Game + Editor .csproj files and the .sln for Visual Studio IntelliSense.
        /// </summary>
        public static void RefreshGameProject(string? projectPath = null)
        {
            string path = projectPath ?? ProjectInfo.CurrentProjectPath;
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            {
                Console.WriteLine("[EditorGlobals] RefreshGameProject skipped: invalid project path.");
                return;
            }

            ProjectInfo.CurrentProjectPath = path;
            ResourceManager.InitVFS(path);

            // Resonance: scan project for *.mod packages, preload engine+project mods for .rl
            try
            {
                VirtualEngine.Resonance.ResonanceSession.Current.BindProject(path);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[EditorGlobals] Resonance BindProject failed: {ex.Message}");
            }

            int fixedFiles = Utils.VSProjectGenerator.FixProjectScripts(path);
            if (fixedFiles > 0)
                Console.WriteLine($"[EditorGlobals] Updated {fixedFiles} project file(s) with legacy namespace references.");

            Utils.VSProjectGenerator.Generate(path);
        }
    }
}
