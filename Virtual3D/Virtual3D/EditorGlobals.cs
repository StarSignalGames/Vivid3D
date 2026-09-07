using Virtual3D.World;
using Virtual3D.Core;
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
        DecalPainter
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
        public bool ShowViewportGrid { get; set; }

        // Display HDR (editor-global, Vulkan)
        public bool EnableDisplayHdr { get; set; }
        public string HdrOutputMode { get; set; } = "Auto";
        public float HdrPaperWhiteNits { get; set; } = 200f;
        public float HdrMaxNits { get; set; } = 1000f;
        public float HdrUiBrightness { get; set; } = 1f;

        public string UiLanguage { get; set; } = "en";
    }

    public static class EditorGlobals
    {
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
            _propertyTarget = propertyTarget;
            _propertyTargetPinned = pinPropertyTarget;
            SyncPropertyTargetsListFromPrimary();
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
            _propertyTargetPinned = pinPropertyTarget;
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
            _propertyTargetPinned = false;
            SetPropertyTargets(_selectedNodes, _selectedNode, pinPropertyTarget: false);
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
        public static TerrainEditMode TerrainBrushMode { get; set; } = TerrainEditMode.Paint;
        public static float TerrainBrushRadius { get; set; } = 1f;
        public static float TerrainBrushStrength { get; set; } = 0.3f;
        public static int TerrainActivePaintLayer { get; set; } = 0;
        /// <summary>The terrain currently being edited. Set when entering Terrain mode.</summary>
        public static Virtual3D.World.TerrainData? ActiveTerrain { get; set; }

        // -----------------------------------------------------------------------
        // Decal painter state
        public static float DecalBrushSize { get; set; } = 1f;
        public static string DecalAlbedoPath { get; set; } = "";
        public static string DecalNormalPath { get; set; } = "";
        public static Virtual3D.Draw.Tex2D? DecalAlbedoPreview { get; set; }
        public static Virtual3D.Draw.Tex2D? DecalNormalPreview { get; set; }

        /// <summary>
        /// Legacy: previously selected GameRendererRust. Always false — Scene View / tests use C# GameRenderer.
        /// </summary>
        public static bool UseRustGameRenderer { get; set; } = false;

        // From former EditorGlobals
        public static GizmoSpace SpaceMode { get; set; } = GizmoSpace.Local;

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

        public static Virtual3D.Draw.Mesh? GetViewportGridMesh() =>
            ShowViewportGrid ? Grid.GetMesh() : null;

        private static string ConfigFilePath =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "editor_config.json");

        public static void SaveEditorConfig()
        {
            try
            {
                var config = new EditorConfig
                {
                    ProjectPath = ProjectInfo.CurrentProjectPath,
                    ShowViewportGrid = ShowViewportGrid,
                    EnableDisplayHdr = Virtual3D.Draw.HdrDisplay.Enable,
                    HdrOutputMode = Virtual3D.Draw.HdrDisplay.PreferredMode.ToString(),
                    HdrPaperWhiteNits = Virtual3D.Draw.HdrDisplay.PaperWhiteNits,
                    HdrMaxNits = Virtual3D.Draw.HdrDisplay.MaxNits,
                    HdrUiBrightness = Virtual3D.Draw.HdrDisplay.UiBrightness,
                    UiLanguage = Loc.Current.ToIsoCode()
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
                if (File.Exists(ConfigFilePath))
                {
                    string json = File.ReadAllText(ConfigFilePath);
                    var config = JsonSerializer.Deserialize<EditorConfig>(json);
                    if (config != null)
                    {
                        ShowViewportGrid = config.ShowViewportGrid;
                        // Always restore a saved project path when present. CurrentProjectPath has a
                        // non-empty default (YProject), so an "only if empty" check never applied the
                        // hub selection after restart.
                        if (!string.IsNullOrWhiteSpace(config.ProjectPath)
                            && Directory.Exists(config.ProjectPath))
                        {
                            ProjectInfo.CurrentProjectPath = config.ProjectPath;
                        }

                        Virtual3D.Draw.HdrDisplay.Enable = config.EnableDisplayHdr;
                        if (Enum.TryParse<Virtual3D.Draw.HdrOutputMode>(config.HdrOutputMode ?? "Auto", out var hdrMode))
                            Virtual3D.Draw.HdrDisplay.PreferredMode = hdrMode;
                        Virtual3D.Draw.HdrDisplay.PaperWhiteNits = config.HdrPaperWhiteNits > 1f ? config.HdrPaperWhiteNits : 200f;
                        Virtual3D.Draw.HdrDisplay.MaxNits = config.HdrMaxNits > 1f ? config.HdrMaxNits : 1000f;
                        Virtual3D.Draw.HdrDisplay.UiBrightness = config.HdrUiBrightness > 0.01f ? config.HdrUiBrightness : 1f;
                        Virtual3D.Draw.HdrDisplay.ClampSettings();

                        Loc.SetLanguage(AppLanguageCodes.FromIsoCode(config.UiLanguage));
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Failed to load editor config: {ex.Message}");
            }

            if (!string.IsNullOrWhiteSpace(ProjectInfo.CurrentProjectPath))
                ResourceManager.InitVFS(ProjectInfo.CurrentProjectPath);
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

            int fixedFiles = Utils.VSProjectGenerator.FixProjectScripts(path);
            if (fixedFiles > 0)
                Console.WriteLine($"[EditorGlobals] Updated {fixedFiles} project file(s) with legacy namespace references.");

            Utils.VSProjectGenerator.Generate(path);
        }
    }
}
