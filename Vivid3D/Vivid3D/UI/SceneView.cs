using Vivid3D.UI;
using Vivid3D.World;
using Vivid3D.Draw;
using Vivid3D.Draw.Particles;
using Vivid3D.Core;
using Vivid3D.Input;
using VirtualEditor.Gizmos;
using VirtualEditor.Navigation;
using VirtualEditor.Rendering;
using VirtualEditor;
using VirtualEditor.Localization;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using System;
using System.Collections.Generic;
using System.Linq;
using VirtualEditor.States;
using VirtualEditor.Docs;
using Font = Vivid3D.Draw.Font;
using Keys = OpenTK.Windowing.GraphicsLibraryFramework.Keys;

namespace VirtualEditor.UI
{
    public class SceneView : IWindow, IDisposable
    {
        /// <summary>
        /// Docked/tabbed scene view is square so the 3D blit covers the client.
        /// A rounded bottom leaves the parent gradient showing under the water.
        /// </summary>
        public override float VisualCornerRadius =>
            (IsTabbed || IsDocked || IsDockedGuest) ? 0f : base.VisualCornerRadius;

        private float _cameraPitch
        {
            get => EditorGlobals.EditorCameraPitch;
            set => EditorGlobals.EditorCameraPitch = value;
        }
        private float _cameraYaw
        {
            get => EditorGlobals.EditorCameraYaw;
            set => EditorGlobals.EditorCameraYaw = value;
        }
        private IBLTask? _iblTask;
        private float _totalTime = 0.0f;
        private bool _isDropTarget;
        private EditorSelectionOutline? _selectionOutline;
        private VulkanRTManager? _rt;
        private VulkanRTManager? _exportRt;
        private int _exportRtWidth;
        private int _exportRtHeight;
        private Vivid3D.Graphics.DX12.RenderContextDX12? _dxCtx;
        private TerrainBrushGizmo? _terrainBrushGizmo;
        private DecalBrushPreview? _decalBrushPreview;
        private bool _isBrushPainting;  // true while LMB held in terrain mode
        private bool _isSceneDrawing;   // true while LMB held in Scene Draw mode
        private bool _gizmoDragPausedOutside;
        private bool _middlePanActive;

        // RMB: click opens context menu; drag past slop looks (camera). Ctrl+RMB stays orbit.
        private bool _rmbContextPending;
        private bool _rmbLookArmed;
        private Vector2 _rmbDownScreen;
        /// <summary>OwnerUI-local cursor at RMB down (same space as <see cref="IVerticalMenu.Open"/>).</summary>
        private Vector2 _rmbMenuUiPos;
        private GraphNode? _rmbPickNode;
        private Vector3? _rmbHitWorld;
        private const float RmbClickSlopPx = 6f;
        /// <summary>RMB held longer than this is a look, never a context click.</summary>
        private const float RmbClickMaxHoldSec = 0.3f;
        private float _rmbDragAccum;
        private float _rmbHoldTime;

        private readonly SceneViewSelectionStrip _selectionStrip = new();
        private SceneViewRenderDropdown? _renderDropdown;
        private SceneViewToolOverlay? _toolOverlay;
        private int _cachedOverlayFps = int.MinValue;
        private int _cachedOverlayViewFps = int.MinValue;
        private int _cachedOverlayCulled = int.MinValue;
        private int _cachedOverlayNotCulled = int.MinValue;
        private bool _cachedOverlayHasCull;
        private int _cachedOverlayFluxOrig = int.MinValue;
        private int _cachedOverlayFluxAfter = int.MinValue;
        private bool _cachedOverlayHasFlux;
        private string? _cachedFpsOverlayText;
        private string? _cachedFluxOrigText;
        private string? _cachedFluxAfterText;

        /// <summary>Show the top-left transform / snap tool strip (scene editor only).</summary>
        public bool ShowToolOverlay { get; set; }
        private const float CameraAltSlowFactor = 2.5f;
        private const float WheelDollyUnits = 2.0f;
        private const float MiddlePanUnitsPerPixel = 0.022f;
        private bool _defer3dAfterPresent;
        private bool _useDx12Deferred;
        private CameraComponent? _deferred3dCamera;
        private GameGraph? _deferred3dGraph;

        /// <summary>WASD / middle-pan / orbit — sync present this pose before the blit.</summary>
        private bool _editorCamNavigating;
        /// <summary>RMB / AlwaysRotate look. Skips editor chrome; present matches WASD.</summary>
        private bool _editorRmbLooking;
        /// <summary>Cursor is pinned while looking. Delta is the travel away from that spot, then we put it back.</summary>
        private bool _lookCursorLocked;
        private Vector2 _lookLockScreen;
        /// <summary>Always Rotate: Esc released the cursor until it leaves the view and comes back.</summary>
        private bool _alwaysRotateSuspended;
        /// <summary>Pinned-look travel this poll. The window zeros the raw delta after the warp.</summary>
        private Vector2 _lookDeltaThisFrame;
        /// <summary>Last edit mode used to rebuild the active gizmo when the toolbar changes.</summary>
        private ObjectEditMode _lastGizmoEditMode = (ObjectEditMode)(-1);

        // Defer Vulkan RT recreate while docking / window-resizing (stretch last SDR).
        private bool _viewportResizeDeferred;
        private long _lastRtResizeCommitMs;
        private long _lastPendingViewportChangeMs;
        private int _pendingDisplayW;
        private int _pendingDisplayH;
        private const int ViewportResizeThrottleMs = 80;
        private const int ViewportResizeSettleMs = 40;

        // Infinite mouse while gizmo-dragging / orbiting (screen-edge wrap + virtual cursor)
        private bool _captureMouseActive;
        private Vector2 _captureLastScreenPos;
        private Vector2 _captureVirtualMouse;
        private bool _captureVirtualMouseValid;
        private const float CaptureRayNdcClamp = 3.0f;

        // Smooth double-click / tree frame camera tween.
        // Sublinear distance pacing: nearby hops keep a readable ease, long jumps stay snappy.
        private bool _frameAnimActive;
        private float _frameAnimElapsed;
        private float _frameAnimDuration = 0.45f;
        private const float FrameAnimMinDuration = 0.42f;
        private const float FrameAnimMaxDuration = 0.72f;
        private const float FrameAnimDistanceBias = 0.34f;
        private const float FrameAnimDistanceScale = 0.11f;
        private const float FrameAnimAngleBias = 0.34f;
        private const float FrameAnimAngleScale = 0.18f;
        private Vector3 _frameStartPos;
        private Vector3 _frameEndPos;
        private float _frameStartPitch;
        private float _frameEndPitch;
        private float _frameStartYaw;
        private float _frameEndYaw;
        private Vector3 _frameLookAt;
        private Vector3 _frameStartDirection;
        private Vector3 _frameEndDirection;
        private float _frameStartRadius;
        private float _frameEndRadius;
        private bool _frameUseOrbitPath;
        private const float FrameFitMargin = 1.1f;
        private const int FramePathSamples = 12;
        private static readonly float[] FrameYawCandidates =
        {
            0f, 15f, -15f, 30f, -30f, 45f, -45f, 60f, -60f, 90f, -90f, 180f
        };
        private static readonly float[] FramePitchCandidates =
        {
            0f, 15f, -15f, 30f, -30f
        };

        private readonly struct FrameTargetSnapshot
        {
            public GraphNode Target { get; }
            public BoundingBox Bounds { get; }
            public Vector3 Center { get; }
            public Vector3[] Corners { get; }
            public float Radius { get; }

            public FrameTargetSnapshot(GraphNode target, BoundingBox bounds)
            {
                Target = target;
                Bounds = bounds;
                Center = (bounds.Min + bounds.Max) * 0.5f;
                Corners = bounds.GetCorners();
                Radius = Math.Max((bounds.Max - bounds.Min).Length * 0.5f, 0.5f);
            }
        }

        private readonly struct FramePoseCandidate
        {
            public Vector3 Position { get; }
            public Vector3 Direction { get; }
            public float RequiredDistance { get; }
            public float AvailableDistance { get; }
            public float Score { get; }
            public bool Fits => AvailableDistance + 1e-3f >= RequiredDistance;

            public FramePoseCandidate(
                Vector3 position,
                Vector3 direction,
                float requiredDistance,
                float availableDistance,
                float score)
            {
                Position = position;
                Direction = direction;
                RequiredDistance = requiredDistance;
                AvailableDistance = availableDistance;
                Score = score;
            }
        }

        // Ctrl+RMB orbit around selection
        private enum OrbitCamState { Idle, Approaching, Orbiting }
        private OrbitCamState _orbitCamState = OrbitCamState.Idle;
        private GraphNode? _orbitTarget;
        private Vector3 _orbitPivot;
        /// <summary>Orbit distance locked when Ctrl+RMB orbit begins; occlusion may pull closer temporarily.</summary>
        private float _orbitDesiredRadius;
        /// <summary>Cached orbit occlusion radius (avoid multi-pass RayCast every mouse sample).</summary>
        private float _orbitOcclusionRadius = -1f;
        private float _orbitOcclusionYaw = float.NaN;
        private float _orbitOcclusionPitch = float.NaN;
        private long _orbitOcclusionLastMs;
        private const float OrbitOcclusionAngleEps = 0.015f; // ~0.86°
        private const int OrbitOcclusionMinIntervalMs = 32;
        private const float OrbitAlignDotMin = 0.9397f; // cos(20°)
        private const float OrbitFarDistanceFactor = 1.3f;
        private const float OrbitMouseSensitivity = 0.002f;

        private const float IconDisplaySize = 80f;
        /// <summary>Particle FX billboard size (25% of the previous 48px display size).</summary>
        private const float ParticleFxIconDisplaySize = 12f;
        private const float FrameOcclusionClearance = 0.1f;
        private const float AxisProbeMaxDistance = 100f;
        private const float AxisProbeLineThickness = 2.5f;
        private const float AxisProbeOriginEpsSq = 1e-6f;
        /// <summary>
        /// Axis guides (+/-X/Y/Z) from the dragged node to nearby meshes. OpenCL batch
        /// on the present thread after the GPU slot wait (cached static instances).
        /// </summary>
        private const bool EnableAxisProbeGuideLines = true;
        private static readonly Vector4 AxisProbeColorX = new(1.0f, 0.2f, 0.2f, 1.0f);
        private static readonly Vector4 AxisProbeColorY = new(0.2f, 1.0f, 0.2f, 1.0f);
        private static readonly Vector4 AxisProbeColorZ = new(0.2f, 0.45f, 1.0f, 1.0f);
        private static readonly Vector3[] AxisProbeDirections =
        {
            Vector3.UnitX, -Vector3.UnitX,
            Vector3.UnitY, -Vector3.UnitY,
            Vector3.UnitZ, -Vector3.UnitZ,
        };
        private static readonly Vector4[] AxisProbeColors =
        {
            AxisProbeColorX, AxisProbeColorX,
            AxisProbeColorY, AxisProbeColorY,
            AxisProbeColorZ, AxisProbeColorZ,
        };
        private GraphNode? _axisProbeCacheNode;
        private Vector3 _axisProbeCacheOrigin;
        private readonly bool[] _axisProbeHasHit = new bool[6];
        private readonly Vector3[] _axisProbeEnds = new Vector3[6];
        private readonly Vector3[] _axisProbeStarts = new Vector3[6];
        private readonly Vector3[] _axisProbeFarPoints = new Vector3[6];
        private readonly List<GraphNode> _axisProbeIgnore = new();
        private readonly List<TerrainData> _axisProbeTerrains = new();

        public IGameRenderer? GameRenderer { get; private set; }
        public GraphNode? EditorCameraNode { get; private set; }
        public CameraComponent? EditorCamera { get; private set; }
        private GameGraph? _deferredBakeGraph;

        public SceneView()
        {
            Title = Loc.T("3D Scene View");
            BackgroundColor = new Vector4(0.05f, 0.05f, 0.05f, 1.0f);
            EnableScrollbar = false;

            // Replace inherited _scrollContainer with a custom one that doesn't intercept input unless a child is hit
            base.RemoveChild(this._scrollContainer);
            this._scrollContainer = new OverlayContainer { ClipsContent = false, IsInternal = true, CanBeEdited = false };
            this._scrollContainer.SetContent(this._contentRoot);
            base.AddChild(this._scrollContainer);

            // Ensure scroll container is visible and enabled to act as an overlay layer
            this._scrollContainer.IsEnabled = true;
            this._scrollContainer.IsVisible = true;

            _renderDropdown = new SceneViewRenderDropdown(this);
            _toolOverlay = new SceneViewToolOverlay(this);

            LightWindow.AfterSwapchainPresent += PumpDeferred3dAfterPresent;
            GameInput.EditorLookTick = TickEditorLook;
        }

        private class OverlayContainer : IScrollContainer
        {
            public override bool ProcessInput(bool inputConsumed = false)
            {
                // We want to process input for children (overlays), but we don't want to BE the consumption point
                // if only the container itself is hit (which covers the entire viewport).
                
                bool anyChildConsumed = false;
                
                // Process children in reverse order (top-most first)
                for (int i = base.Children.Count - 1; i >= 0; i--)
                {
                    if (base.Children[i] is UIControl uiChild)
                    {
                        // Special handling for ContentRoot: 
                        // It should NOT automatically consume input unless one of ITS children did.
                        if (uiChild == Content)
                        {
                            // Manually process ContentRoot's children to see if they consume it
                            // Passing the existing 'inputConsumed || anyChildConsumed' down
                            for (int j = uiChild.Children.Count - 1; j >= 0; j--)
                            {
                                if (uiChild.Children[j].ProcessInput(inputConsumed || anyChildConsumed))
                                {
                                    anyChildConsumed = true;
                                }
                            }
                        }
                        else
                        {
                            // Standard children (like scrollbars) handle their own consumption
                            if (uiChild.ProcessInput(inputConsumed || anyChildConsumed))
                            {
                                anyChildConsumed = true;
                            }
                        }
                    }
                }

                // We return true ONLY if a child (overlay or scrollbar) consumed it. 
                // This allows SceneView's base logic (in IWindow/UIControl) to receive 
                // the event if NO overlay was hit.
                return anyChildConsumed;
            }
        }

        /// <summary>Sync scene graph → ECS each frame. Called from S3DEditor update (play and stopped).</summary>
        public void SyncSceneToRenderer()
        {
            if (GameRenderer == null || EditorGlobals.CurrentGraph == null)
                return;

            GameRenderer.SyncFromGraph(EditorGlobals.CurrentGraph);
        }

        /// <summary>Queue a GPU bake for the next scene-view render (after any in-flight frame has finished).</summary>
        public void RequestDeferredBake(GameGraph graph)
        {
            _deferredBakeGraph = graph;
        }

        private Vector3 ResolveDropSpawnPosition()
        {
            Vector3 spawnPos = Vector3.Zero;
            if (EditorCamera == null)
                return spawnPos;

            Vector2 viewportSize = Size;
            float titleHeight = 0;
            if (ShowTitleBar && !IsTabbed && !IsDockedGuest)
            {
                titleHeight = TitleBarHeight;
                viewportSize.Y -= TitleBarHeight;
            }
            float localMouseX = LocalMouseHit.X;
            float localMouseY = LocalMouseHit.Y - titleHeight;

            EditorCamera.ApplyToRenderer();
            var pickHit = EditorGlobals.CurrentGraph?.MousePick(localMouseX, localMouseY, EditorCamera, viewportSize, onlyGizmos: false);
            if (pickHit is { Hit: true })
                return pickHit.Position;
            if (EditorCameraNode != null)
                return EditorCameraNode.WorldPosition + EditorCameraNode.Forward * 5f;
            return spawnPos;
        }

        private ParticleSystemManager? TryGetParticleSystem()
        {
            try
            {
                var legacy = GameRendererRust.ResolveLegacy(GameRenderer);
                return legacy?.RasterManager?.ParticleSystem;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SceneView] Particle system resolve failed: {ex.Message}");
                return null;
            }
        }

        private void TryDropParticleFx(string filePath)
        {
            if (EditorGlobals.CurrentGraph == null || string.IsNullOrWhiteSpace(filePath))
                return;

            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] Spawning ParticleFXNode from: {filePath}");
            var node = new ParticleFXNode
            {
                Name = ParticleFXNode.SuggestNodeName(filePath),
                LocalPosition = ResolveDropSpawnPosition(),
                FxAssetPath = ResourceManager.NormalizePath(filePath)
            };
            node.BindParticleSystem(TryGetParticleSystem());
            EditorNodeCommands.AddCreatedNode(node);
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] ParticleFXNode '{node.Name}' at {node.LocalPosition} ({node.Effects.Count} FX layer(s))");
        }

        private void TryDropSound(string filePath)
        {
            if (EditorGlobals.CurrentGraph == null || string.IsNullOrWhiteSpace(filePath))
                return;

            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] Spawning SoundNode from: {filePath}");
            var node = new SoundNode
            {
                Name = SoundNode.SuggestNodeName(filePath),
                LocalPosition = ResolveDropSpawnPosition(),
                AudioPath = ResourceManager.NormalizePath(filePath)
            };
            EditorNodeCommands.AddCreatedNode(node);
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] SoundNode '{node.Name}' at {node.LocalPosition}");
        }

        private void TryDropSavedNode(string filePath)
        {
            if (EditorGlobals.CurrentGraph == null || string.IsNullOrWhiteSpace(filePath))
                return;

            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] Loading .node: {filePath}");
            var node = SceneSerializer.LoadNodeFromFile(filePath);
            if (node == null)
            {
                Console.WriteLine($"[SceneView] Failed to load .node: {filePath}");
                return;
            }

            node.LocalPosition = ResolveDropSpawnPosition();
            EditorNodeCommands.AddCreatedNode(node);

            // Bake creates the particle system; bind FX on next frame via deferred bake callback path.
            // Also bind immediately if a system already exists.
            ParticleFXNode.BindAllInGraph(EditorGlobals.CurrentGraph, TryGetParticleSystem());
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] Instantiated node '{node.Name}' from {filePath}");
        }

        private void FlushDeferredBake()
        {
            if (_deferredBakeGraph == null || GameRenderer == null)
                return;

            // Bake() no-ops while a SceneView record/submit is in flight. Keep the request
            // so FBX drops still GPU-prewarm on the next idle frame.
            if (GameRenderer is GameRenderer csharp && csharp.IsRenderTaskInFlight)
                return;

            var graph = _deferredBakeGraph;
            _deferredBakeGraph = null;
            GameRenderer.InvalidateCache();
            GameRenderer.Bake(graph);
            ParticleFXNode.BindAllInGraph(graph, TryGetParticleSystem());
        }

        /// <summary>
        /// Resolve HDR for IBL. Prefers <see cref="Vivid3D.Draw.GameRenderer.EnvironmentHdrPath"/> when set;
        /// otherwise falls back to project <c>test/test5.hdr</c> / <c>test/test.hdr</c>.
        /// </summary>
        private static string? ResolveHdrPath()
        {
            string authored = Vivid3D.Draw.GameRenderer.EnvironmentHdrPath ?? "";
            if (!string.IsNullOrWhiteSpace(authored))
            {
                string normalized = ResourceManager.NormalizePath(authored);
                string? physical = ResourceManager.ResolvePhysicalAssetPath(normalized);
                if (!string.IsNullOrEmpty(physical) && System.IO.File.Exists(physical))
                    return physical;
                if (System.IO.File.Exists(authored))
                    return authored;
                if (System.IO.File.Exists(normalized))
                    return normalized;
            }

            string[] roots =
            {
                GameManager.ProjectPath ?? "",
                ProjectInfo.CurrentProjectPath ?? "",
                @"c:\gameprojects\yproject",
            };
            foreach (string root in roots)
            {
                if (string.IsNullOrWhiteSpace(root)) continue;
                string candidate = System.IO.Path.Combine(root, "test", "test5.hdr");
                if (System.IO.File.Exists(candidate))
                    return candidate;
                candidate = System.IO.Path.Combine(root, "test", "test.hdr");
                if (System.IO.File.Exists(candidate))
                    return candidate;
            }
            return null;
        }

        /// <summary>Discard the current IBL bake so the next update picks up <see cref="Vivid3D.Draw.GameRenderer.EnvironmentHdrPath"/>.</summary>
        public void RequestEnvironmentHdrReload()
        {
            // Drop CPU refs first so nothing samples the cubes while we drain GPU / rebind.
            Vivid3D.Draw.GameRenderer.EnvironmentMap = null;
            Vivid3D.Draw.GameRenderer.IrradianceMap = null;
            Vivid3D.Draw.GameRenderer.PrefilterMap = null;
            if (_rt != null)
                _rt.EnvMapView = default;
            else if (Vivid3D.Draw.VulkanRTManager.Current != null)
                Vivid3D.Draw.VulkanRTManager.Current.EnvMapView = default;

            // Skybox / clustered descriptors still hold the old cube views until rebound.
            // Wait in-flight record+GPU, swap to DummyCubeView, then destroy IBL images.
            if (_rt != null)
                Vivid3D.Draw.GameRenderer.WaitForRenderTasksUsingRt(_rt);
            Vivid3D.Draw.VulkanRasterManager.RebindEnvironmentDescriptorsToDummy();

            try { _iblTask?.Dispose(); }
            catch { /* best effort */ }
            _iblTask = null;
            _iblResolvedPath = null;
            _loggedMissingHdr = false;
            _hdrLoadFailed = false;
        }

        /// <summary>
        /// After a scene load: restart IBL when the authored HDR path differs from the
        /// current bake (so we do not show the previous scene's environment).
        /// </summary>
        public void NotifySceneEnvironmentChanged()
        {
            string? desired = ResolveHdrPath();
            if (_iblTask != null
                && _iblTask.State == IBLState.Finished
                && desired != null
                && string.Equals(_iblResolvedPath, desired, StringComparison.OrdinalIgnoreCase))
                return;

            RequestEnvironmentHdrReload();
        }

        /// <summary>
        /// True when CubeMap + an authored scene HDR path is set and the IBL bake
        /// (env + irradiance) is not finished yet — SceneView should not draw the 3D scene.
        /// </summary>
        public bool IsWaitingForAuthoredHdrIbl
        {
            get
            {
                if (Vivid3D.Draw.GameRenderer.UsesPbrSky)
                    return false;
                if (string.IsNullOrWhiteSpace(Vivid3D.Draw.GameRenderer.EnvironmentHdrPath))
                    return false;
                if (_hdrLoadFailed)
                    return false;
                // Authored path that cannot be resolved is not "still loading" — stop the overlay.
                if (ResolveHdrPath() == null)
                    return false;
                if (_iblTask == null)
                    return true;
                if (_iblTask.HasFailed)
                    return false;
                if (_iblTask.State != IBLState.Finished)
                    return true;
                bool hasEnv = _iblTask.EnvMap != null || _iblTask.EnvMapHal != null;
                bool hasIrr = _iblTask.IrradianceMap != null || _iblTask.IrradianceMapHal != null;
                return !(hasEnv && hasIrr);
            }
        }

        private void EnsureIblTask(bool useDx12)
        {
            string? hdrPath = ResolveHdrPath();
            if (hdrPath == null)
            {
                if (_iblTask != null)
                    RequestEnvironmentHdrReload();

                // Prevent infinite "Loading HDR environment…" when EnvironmentHdrPath is set
                // but the file is missing (common after project switch / leftover statics).
                if (!string.IsNullOrWhiteSpace(Vivid3D.Draw.GameRenderer.EnvironmentHdrPath))
                    _hdrLoadFailed = true;

                if (!_loggedMissingHdr)
                {
                    _loggedMissingHdr = true;
                    global::Vivid3D.Core.EngineDiagnostics.LogVerbose(
                        $"[SceneView] No HDR found for IBL (EnvironmentHdrPath='{Vivid3D.Draw.GameRenderer.EnvironmentHdrPath}', " +
                        $"GameManager.ProjectPath='{GameManager.ProjectPath}', " +
                        $"ProjectInfo='{ProjectInfo.CurrentProjectPath}'). Skybox/IBL will stay empty until one is available.");
                }
                return;
            }

            if (_iblTask != null
                && string.Equals(_iblResolvedPath, hdrPath, StringComparison.OrdinalIgnoreCase))
                return;

            try { _iblTask?.Dispose(); }
            catch { /* best effort */ }
            _iblTask = null;

            _loggedMissingHdr = false;
            _hdrLoadFailed = false;
            _iblResolvedPath = hdrPath;
            _iblTask = useDx12
                ? IBLProcessorDX12.CreateTask(hdrPath)
                : IBLProcessor.CreateTask(hdrPath);
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] IBL task started ({(useDx12 ? "DX12" : "VK")}): {hdrPath}");
            Vivid3D.Draw.GameRenderer.InvalidateAllCaches();
        }

        private bool _loggedMissingHdr;
        private bool _hdrLoadFailed;
        private bool _wasPbrSkyOwnsIbl;
        private string? _iblResolvedPath;
        private GameUI? _playHudUi;
        private HudBase? _activeHud;
        private Vector2 _playHudViewportSize;

        public void OnEditorPlayStarted()
        {
            // Let Start Event cinematics activate/restore EditorGlobals.ActiveGameCamera.
            CinePlaybackContext.HostGetActiveCamera3D = () => EditorGlobals.ActiveGameCamera;
            CinePlaybackContext.HostSetActiveCamera3D = cam => EditorGlobals.ActiveGameCamera = cam;

            // Hard-forbid this orbit camera as the 3D audio listener while Playing.
            Vivid3D.Audio.GameAudio.ForbiddenEditorListenerCamera = EditorCamera;

            // Editor play honours the project's Game Cursor (Project Manager) like Test Project / GamePlayer.
            ProjectInfo.UseProjectGameCursor = true;
            SystemCursor.SceneViewPlayActive = true;
            GameCursorOverlay.Invalidate();

            GameInput.SetMouseMode(MouseMode.Game, OwnerUI?.Host ?? GameManager.StateHost);
            EditorGlobals.CurrentGizmo?.CancelDrag();
            EditorGlobals.CurrentGraph?.GizmoRoots.Clear();
            GameRenderer?.InvalidateCache();
            SyncSceneToRenderer();
            CurrentScene.SetParticleSystem(TryGetParticleSystem());
            UpdatePlayInputContext();
            // Project session object before HUD so quests/player exist for StartEvent scripts.
            GameGlobalRuntime.TryStart();
            StartPlayHud();
        }

        /// <summary>Rebind all scene <see cref="ParticleFXNode"/>s before graph Play/OnInit.</summary>
        public void BindParticleFxForPlay() => BindAllParticleFxNodes();

        private void BindAllParticleFxNodes()
        {
            if (EditorGlobals.CurrentGraph == null)
                return;
            var particles = TryGetParticleSystem();
            if (particles == null)
                return;

            void Walk(GraphNode node)
            {
                if (node is ParticleFXNode pfx)
                {
                    pfx.PrepareForScenePlay();
                    pfx.BindParticleSystem(particles);
                }
                foreach (var child in node.GraphChildren)
                    Walk(child);
            }

            foreach (var root in EditorGlobals.CurrentGraph.Roots)
                Walk(root);
        }

        public void OnEditorPlayStopped()
        {
            CinePlaybackContext.HostGetActiveCamera3D = null;
            CinePlaybackContext.HostSetActiveCamera3D = null;
            Vivid3D.Audio.GameAudio.ForbiddenEditorListenerCamera = null;

            CineAudioTrack.StopAllActive();
            CineVideoTrack.StopAllActive();
            CineScreenColorTrack.StopAllActive();
            CineTextTrack.StopAllActive();
            StopPlayHud();
            GameGlobalRuntime.Stop();
            ProjectInfo.UseProjectGameCursor = false;
            SystemCursor.SceneViewPlayActive = false;
            SystemCursor.SetHideOsPointer(false);
            GameInput.MouseMode = MouseMode.GUI;
            GameInput.SyncHostCursor(OwnerUI?.Host);
            EditorGlobals.CurrentGizmo?.CancelDrag();
            EditorGlobals.CurrentGraph?.GizmoRoots.Clear();
            GameRenderer?.InvalidateCache();
            if (EditorGlobals.CurrentGraph != null && GameRenderer != null)
            {
                GameRenderer.Bake(EditorGlobals.CurrentGraph);
                // Bake can recreate the particle system — rebind so scene FX render again.
                BindAllParticleFxNodes();
            }
        }

        /// <summary>
        /// Hide the OS pointer over the play viewport while the project Game Cursor is drawn there
        /// (same rule as the Test Project preview); give it back everywhere else.
        /// </summary>
        private void UpdatePlayHostCursor(IStateHost? host)
        {
            // The editor window's WM_SETCURSOR hook (SystemCursor) owns the pointer: tell it to blank the OS
            // pointer while the game cursor is drawn under it, and let editor cursors work everywhere else.
            bool overViewport = false;
            if (OwnerUI != null)
            {
                Vector2 m = OwnerUI.LocalMousePosition;
                Vector2 p = GetAbsolutePosition() + new Vector2(0f, GetPlayTitleHeight());
                Vector2 s = GetPlayViewportSize();
                overViewport = m.X >= p.X && m.Y >= p.Y && m.X < p.X + s.X && m.Y < p.Y + s.Y;
            }

            SystemCursor.SetHideOsPointer(overViewport
                && !GameInput.IsGameMouseLocked
                && GameCursorOverlay.IsActive);
        }

        private Vector2 GetPlayViewportSize()
        {
            Vector2 viewportSize = Size;
            if (ShowTitleBar && !IsTabbed && !IsDockedGuest)
                viewportSize.Y -= TitleBarHeight;
            return viewportSize;
        }

        private float GetPlayTitleHeight() =>
            (ShowTitleBar && !IsTabbed && !IsDockedGuest) ? TitleBarHeight : 0f;

        private void StartPlayHud()
        {
            StopPlayHud();

            Vector2 viewportSize = GetPlayViewportSize();
            if (viewportSize.X < 1f || viewportSize.Y < 1f)
                return;

            _playHudViewportSize = viewportSize;
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] Starting play HUD for viewport {viewportSize}");

            _playHudUi = new GameUI
            {
                Host = OwnerUI?.Host,
                HandleGlobalDragEnd = false,
                HandleInputInUpdate = true,
                HandleGlobalUndoRedo = false,
                AllowInputDuringPlay = true,
                UseGameChrome = true,
                ScreenOffset = GetAbsolutePosition() + new Vector2(0f, GetPlayTitleHeight()),
                FadeOverlaySize = viewportSize
            };

            // Always keep a play surface so Fade In/Out cover the scene viewport, not the editor.
            GameManager.PlayUI = _playHudUi;

            // Apply GUI font/theme even when no HudBase script is assigned (needed for DisplayText).
            SceneGuiSettings.Apply(EditorGlobals.CurrentGraph);
            _activeHud = SceneHudRuntime.TryStart(EditorGlobals.CurrentGraph, _playHudUi, viewportSize);
        }

        private void StopPlayHud()
        {
            GameManager.ClearActiveUI();
            if (ReferenceEquals(GameManager.PlayUI, _playHudUi))
                GameManager.PlayUI = null;

            _playHudUi?.ResetFade();
            GameDisplayText.Clear();
            SceneGuiSettings.Clear();
            SceneHudRuntime.Stop(ref _activeHud);
            _playHudUi = null;
            _playHudViewportSize = Vector2.Zero;
        }

        private void UpdatePlayHud(float dt)
        {
            if (ProjectInfo.CurrentRunMode != RunMode.Playing || _playHudUi == null)
                return;

            // Open Scene restarts HUD via SceneHudRuntime — keep SceneView's handle in sync.
            if (!ReferenceEquals(_activeHud, SceneHudRuntime.Current))
                _activeHud = SceneHudRuntime.Current;

            // If the play surface resized (e.g. Full play chrome, window resize), reload HUD scaled to the new size.
            Vector2 viewportSize = GetPlayViewportSize();
            if (_activeHud != null
                && viewportSize.X >= 1f && viewportSize.Y >= 1f
                && (MathF.Abs(viewportSize.X - _playHudViewportSize.X) > 1f
                    || MathF.Abs(viewportSize.Y - _playHudViewportSize.Y) > 1f))
            {
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] Play viewport changed {_playHudViewportSize} → {viewportSize}; reloading HUD");
                StartPlayHud();
                if (_playHudUi == null)
                    return;
            }
            else if (viewportSize.X >= 1f && viewportSize.Y >= 1f)
            {
                _playHudViewportSize = viewportSize;
                _playHudUi.FadeOverlaySize = viewportSize;
            }

            _playHudUi.Host = OwnerUI?.Host;
            UpdatePlayHostCursor(OwnerUI?.Host);
            _playHudUi.ScreenOffset = GetAbsolutePosition() + new Vector2(0f, GetPlayTitleHeight());
            GameManager.PlayUI = _playHudUi;
            if (_activeHud != null)
                _activeHud.TargetResolution = viewportSize;
            _activeHud?.UpdateFrame(dt);
            GameGlobalRuntime.Tick(dt);
            ConversationRuntime.Update(dt);
            _playHudUi.Update(new FrameEventArgs(dt));
        }

        // Last 3D frame recorded while playing. Reused while a play menu covers the world.
        private bool _playFrameValid;
        private int _playFrameW;
        private int _playFrameH;

        private void RenderPlayHud(Draw2D renderer)
        {
            if (CurrentScene.SuppressPlayUi || !EngineSettings.PlayHudEnabled)
                return;
            if (ProjectInfo.CurrentRunMode != RunMode.Playing || _playHudUi == null)
                return;

            Vivid3D.Core.GuiFrameProfiler.BeginFrame();
            long hudT0 = System.Diagnostics.Stopwatch.GetTimestamp();
            renderer.SetUiAtlas(GameUI.CurrentFont);
            float titleHeight = GetPlayTitleHeight();
            renderer.PushTransform(Matrix4.CreateTranslation(0f, titleHeight, 0f));
            // One GUI MSAA scope for play HUD + HudBase chrome (nested GameUI.Render shares it).
            bool guiMsaa = GuiMsaaPass.TryBegin(renderer, _playHudUi);
            long treeT0 = System.Diagnostics.Stopwatch.GetTimestamp();
            Vivid3D.Core.GuiFrameProfiler.InHudTree = true;
            try
            {
                _playHudUi.Render(renderer, includePlayOverlays: false);
                _activeHud?.DrawFrame(renderer);
                // Fade after HUD so Fade Out covers crosshair / HUD chrome too.
                _playHudUi.RenderPlayOverlays(renderer);
            }
            finally
            {
                Vivid3D.Core.GuiFrameProfiler.AddTimer("hud-tree", System.Diagnostics.Stopwatch.GetTimestamp() - treeT0);
                Vivid3D.Core.GuiFrameProfiler.InHudTree = false;
                if (guiMsaa)
                    GuiMsaaPass.End(renderer);
            }
            renderer.PopTransform();
            Vivid3D.Core.GuiFrameProfiler.NoteUi(
                System.Diagnostics.Stopwatch.GetTimestamp() - hudT0,
                Draw2D.LastFrameFlushCount,
                GameManager.ActiveInGameUI != null);
            Vivid3D.Core.GuiFrameProfiler.EndFrame();
        }

        private Mesh CreateFallbackCube()
        {
            float s = 0.5f;
            Vertex[] vertices = new Vertex[]
            {
                // Front
                new Vertex(new Vector3(-s, -s,  s), new Vector3(0, 0, 1), new Vector2(0,0), Vector3.UnitX, new Vector4(1,0,0,1)),
                new Vertex(new Vector3( s, -s,  s), new Vector3(0, 0, 1), new Vector2(1,0), Vector3.UnitX, new Vector4(0,1,0,1)),
                new Vertex(new Vector3( s,  s,  s), new Vector3(0, 0, 1), new Vector2(1,1), Vector3.UnitX, new Vector4(0,0,1,1)),
                new Vertex(new Vector3(-s,  s,  s), new Vector3(0, 0, 1), new Vector2(0,1), Vector3.UnitX, new Vector4(1,1,0,1)),
                // Back
                new Vertex(new Vector3(-s, -s, -s), new Vector3(0, 0, -1), new Vector2(1,0), -Vector3.UnitX, new Vector4(1,0,1,1)),
                new Vertex(new Vector3( s, -s, -s), new Vector3(0, 0, -1), new Vector2(0,0), -Vector3.UnitX, new Vector4(0,1,1,1)),
                new Vertex(new Vector3( s,  s, -s), new Vector3(0, 0, -1), new Vector2(0,1), -Vector3.UnitX, new Vector4(1,1,1,1)),
                new Vertex(new Vector3(-s,  s, -s), new Vector3(0, 0, -1), new Vector2(1,1), -Vector3.UnitX, new Vector4(0,0,0,1)),
                // Top
                new Vertex(new Vector3(-s,  s,  s), new Vector3(0, 1, 0), new Vector2(0,0), Vector3.UnitX, new Vector4(0.8f,0.8f,0.8f,1)),
                new Vertex(new Vector3( s,  s,  s), new Vector3(0, 1, 0), new Vector2(1,0), Vector3.UnitX, new Vector4(0.8f,0.8f,0.8f,1)),
                new Vertex(new Vector3( s,  s, -s), new Vector3(0, 1, 0), new Vector2(1,1), Vector3.UnitX, new Vector4(0.8f,0.8f,0.8f,1)),
                new Vertex(new Vector3(-s,  s, -s), new Vector3(0, 1, 0), new Vector2(0,1), Vector3.UnitX, new Vector4(0.8f,0.8f,0.8f,1)),
                // Bottom
                new Vertex(new Vector3(-s, -s,  s), new Vector3(0, -1, 0), new Vector2(0,1), Vector3.UnitX, new Vector4(0.5f,0.5f,0.5f,1)),
                new Vertex(new Vector3( s, -s,  s), new Vector3(0, -1, 0), new Vector2(1,1), Vector3.UnitX, new Vector4(0.5f,0.5f,0.5f,1)),
                new Vertex(new Vector3( s, -s, -s), new Vector3(0, -1, 0), new Vector2(1,0), Vector3.UnitX, new Vector4(0.5f,0.5f,0.5f,1)),
                new Vertex(new Vector3(-s, -s, -s), new Vector3(0, -1, 0), new Vector2(0,0), Vector3.UnitX, new Vector4(0.5f,0.5f,0.5f,1)),
                // Left
                new Vertex(new Vector3(-s, -s, -s), new Vector3(-1, 0, 0), new Vector2(0,0), Vector3.UnitZ, new Vector4(0.6f,0.6f,0.9f,1)),
                new Vertex(new Vector3(-s, -s,  s), new Vector3(-1, 0, 0), new Vector2(1,0), Vector3.UnitZ, new Vector4(0.6f,0.6f,0.9f,1)),
                new Vertex(new Vector3(-s,  s,  s), new Vector3(-1, 0, 0), new Vector2(1,1), Vector3.UnitZ, new Vector4(0.6f,0.6f,0.9f,1)),
                new Vertex(new Vector3(-s,  s, -s), new Vector3(-1, 0, 0), new Vector2(0,1), Vector3.UnitZ, new Vector4(0.6f,0.6f,0.9f,1)),
                // Right
                new Vertex(new Vector3( s, -s, -s), new Vector3(1, 0, 0), new Vector2(0,0), -Vector3.UnitZ, new Vector4(0.9f,0.6f,0.6f,1)),
                new Vertex(new Vector3( s, -s,  s), new Vector3(1, 0, 0), new Vector2(1,0), -Vector3.UnitZ, new Vector4(0.9f,0.6f,0.6f,1)),
                new Vertex(new Vector3( s,  s,  s), new Vector3(1, 0, 0), new Vector2(1,1), -Vector3.UnitZ, new Vector4(0.9f,0.6f,0.6f,1)),
                new Vertex(new Vector3( s,  s, -s), new Vector3(1, 0, 0), new Vector2(0,1), -Vector3.UnitZ, new Vector4(0.9f,0.6f,0.6f,1)),
            };

            uint[] indices = new uint[]
            {
                0, 1, 2,  0, 2, 3,
                4, 6, 5,  4, 7, 6,
                8, 9, 10,  8, 10, 11,
                12, 14, 13, 12, 15, 14,
                16, 17, 18, 16, 18, 19,
                20, 22, 21, 20, 23, 22
            };

            return new Mesh(vertices, indices);
        }

        private void InitRendering(int width, int height)
        {
            bool useDx12 = Vivid3D.Graphics.Graphics.IsInitialized
                && Vivid3D.Graphics.Graphics.Backend == Vivid3D.Graphics.GraphicsBackend.DX12;
            bool firstInit = EditorCameraNode == null;

            if (useDx12)
            {
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[SceneView] Initializing DX12 scene rendering.");
                GameRenderer = CreateSceneRenderer();
                // Create the DX12 render context BEFORE IBL bake. If IBL init/bake throws,
                // we still have a live viewport instead of a permanent black "uninitialized" screen.
                if (GameRenderer is GameRenderer csharpRendererEarly)
                    _dxCtx = csharpRendererEarly.EnsureDx12Context((uint)width, (uint)height);
                try
                {
                    IBLProcessorDX12.Init(Vivid3D.Graphics.Graphics.API);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[SceneView] IBLProcessorDX12.Init failed (viewport still live): {ex.Message}");
                }
            }
            else if (_rt == null)
            {
                var ctx = Vivid3D.Vulkan.VulkanEngine.Context;
                _rt = new VulkanRTManager(ctx, width, height);
                if (firstInit)
                    IBLProcessor.Init(ctx);
                GameRenderer = CreateSceneRenderer();
            }
            else
            {
                GameRenderer = CreateSceneRenderer();
            }

            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] Active renderer backend: {GameRenderer.BackendName} (IsRustBackend={GameRenderer.IsRustBackend}, Graphics={Vivid3D.Graphics.Graphics.Backend})");
            // 3D Vulkan post stack (editable via Tools → Post Processes). All off by default;
            // enable only via the list toggle beside each effect name.
            GameRenderer.InstancePostProcesses.Add(new CinematicSSR
            {
                Enabled = false,
                DebugMode = 0
            });
            GameRenderer.InstancePostProcesses.Add(new RainPuddlePostProcess { Enabled = false });
            GameRenderer.InstancePostProcesses.Add(new RainVolumePostProcess { Enabled = false });
            GameRenderer.InstancePostProcesses.Add(new RainLensPostProcess { Enabled = false });
            if (!useDx12)
            {
                GameRenderer.InstancePostProcesses.Add(new CinematicMotionBlur
                {
                    Enabled = false,
                    ShutterAngle = 0.5f,
                    SampleCount = 64,
                    Strength = 1.0f,
                    DebugMode = CinematicMotionBlur.CMBlurDebugMode.Off
                });
                GameRenderer.InstancePostProcesses.Add(new BloomPostProcess { Enabled = false });
                GameRenderer.InstancePostProcesses.Add(new LensFlarePostProcess { Enabled = false });
            }
            GameRenderer.InstancePostProcesses.Add(new AcesTonemapPostProcess { Enabled = false });
            // Ensure Bloom (and other standard effects) exist even on backends that skip
            // constructing them above, so scene save/load always round-trips settings.
            Vivid3D.Core.SceneSerializer.EnsureStandardPostProcesses(GameRenderer.InstancePostProcesses);
            Vivid3D.Core.SceneSerializer.ApplyPendingPostProcesses(GameRenderer.InstancePostProcesses);
            if (useDx12)
            {
                // GTAO/SSR are not parity-ready on DX12 — they only add noise/corruption over IBL.
                Vivid3D.Draw.GameRenderer.EnableGtao = false;
                Vivid3D.Draw.GameRenderer.EnableCinematicSSR = false;
                if (GameRenderer is GameRenderer csharpRenderer)
                    _dxCtx = csharpRenderer.EnsureDx12Context((uint)width, (uint)height);
            }
            // Vulkan: leave EnableGtao at the user's render-settings value. Forcing it on
            // made every empty SceneView frame pay a full-screen AO dispatch + deferred
            // lighting, which GPU-synced the editor UI to ~60 FPS.

            // 3D Rendering Initialization
            Renderer.Initialize(width, height);

            // Mid-play OpenScene applies HdrPath via SceneSerializer — restart IBL when it changes.
            Vivid3D.Draw.GameRenderer.OnSceneRenderSettingsApplied -= NotifySceneEnvironmentChanged;
            Vivid3D.Draw.GameRenderer.OnSceneRenderSettingsApplied += NotifySceneEnvironmentChanged;

            if (EditorGlobals.CurrentGraph == null)
            {
                EditorGlobals.CurrentGraph = new GameGraph();
            }
            // OpenCL static mesh picking (cached mesh buffers). Skeletal selection uses CPU posed triangles.
            EditorGlobals.CurrentGraph.PickingMode = PickingType.GPU;
            EditorGlobals.CurrentGraph.PreloadGpuPickMeshes();

            if (firstInit)
            {
                // Camera setup
                EditorCameraNode = new GraphNode { Name = "Editor Camera" };
                EditorCameraNode.LocalPosition = new Vector3(0, 3, 8);
                float pitch = MathHelper.DegreesToRadians(-20);
                EditorCameraNode.LocalRotation = Matrix4.CreateRotationX(pitch);
                EditorCamera = EditorCameraNode.AddComponent<CameraComponent>();
                EditorCamera.AspectRatio = (float)width / height;
                EditorGlobals.CurrentGraph.AddRoot(EditorCameraNode);

                // Track the editor camera in EditorGlobals
                EditorGlobals.EditorCamera = EditorCamera;

                // Upload scene-graph icons now while GPU memory is still free
                ProceduralIcons.PrewarmSceneGraphIcons();

                // Default Fallback Cube Setup
                var fallbackMaterial = new MaterialPBR { AlbedoColor = Vector4.One, Roughness = 0.5f, Metallic = 0.0f };
                var cubeMesh = CreateFallbackCube();
                var cubeNode = new GraphNode { Name = "Fallback Cube" };
                var meshComp = cubeNode.AddComponent<StaticMeshComponent>();
                meshComp.Mesh = cubeMesh;
                meshComp.Material = fallbackMaterial;
             //   EditorGlobals.CurrentGraph.AddRoot(cubeNode);

                // Environment IBL Setup — keep intensity on so metals get fill while probes bake
                Renderer.AmbientColor = new Vector3(0.12f, 0.13f, 0.16f);
                // Sun HDRIs can carry thousands of nits in a single texel. A restrained
                // indirect-light default keeps metals readable without turning every panel
                // into a clipped white reflection; the skybox remains independently visible.
                Renderer.EnvironmentIntensity = 0.35f;
                EnsureIblTask(useDx12);

                // Initialize translate gizmo
                EditorGlobals.CurrentGizmo = new TranslateGizmo();
                Vivid3D.Draw.VulkanRasterManager.GetGizmoRoots = () =>
                {
                    if (ProjectInfo.CurrentRunMode == RunMode.Playing)
                        return null;
                    return EditorGlobals.CurrentGraph?.GizmoRoots;
                };
                Vivid3D.Draw.VulkanRasterManager.GetParticleCollisionGraph = () =>
                    EditorGlobals.CurrentGraph ?? CurrentScene.Graph;
                Vivid3D.Draw.GameRenderer.GetEditorStateKeys = () => (
                    EditorGlobals.SelectedNode,
                    EditorGlobals.SelectedNode?.WorldPosition ?? Vector3.Zero,
                    (int)EditorGlobals.EditMode,
                    (int)EditorGlobals.SpaceMode
                );
            }
            else if (EditorCamera != null)
            {
                EditorCamera.AspectRatio = (float)width / height;
            }

            _selectionOutline ??= new EditorSelectionOutline();
            Vivid3D.Draw.VulkanRasterManager.GetGizmoRoots ??= () =>
            {
                if (ProjectInfo.CurrentRunMode == RunMode.Playing)
                    return null;
                return EditorGlobals.CurrentGraph?.GizmoRoots;
            };
            Vivid3D.Draw.VulkanRasterManager.CollectSelectionOutlineEntities = ids =>
                _selectionOutline?.CollectEntityIds(ids);
            Vivid3D.Draw.VulkanRasterManager.RecordSelectionOutlinePass = (cmd, view, proj, frameIdx, ids) =>
                _selectionOutline?.RecordInCommandBuffer(cmd, view, proj, frameIdx, ids);
            Vivid3D.Draw.VulkanRasterManager.CaptureEditorOverlayProbes = CaptureAxisProbesForFrame;

            GameRenderer.Bake(EditorGlobals.CurrentGraph);

            // Wait for textures to finish background loading
            VulkanRTManager.Current?.WaitForTexturesECS(GameRenderer.World);
        }

        private static IGameRenderer CreateSceneRenderer()
        {
            // HAL backends (Vulkan C# / DX12) — GameRenderer owns the frame. Rust is not used.
            var backend = Vivid3D.Graphics.Graphics.IsInitialized
                ? Vivid3D.Graphics.Graphics.Backend.ToString()
                : "uninitialized";
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] Using C# GameRenderer ({backend}).");
            return new GameRenderer();
        }

        private GameRenderer? LegacyGameRenderer => GameRendererRust.ResolveLegacy(GameRenderer);
        private bool _wasHiddenFromRender;

        /// <summary>
        /// Drop SceneView's GameRenderer / VulkanRTManager while keeping camera/editor state.
        /// Tool previews and SceneView cannot both own a deferred stack on the shared device —
        /// leaving SceneView GPU alive after a tab switch permanently tanks FPS (~4).
        /// </summary>
        public void ReleaseGpuResources()
        {
            try
            {
                GameRenderer?.Wait();
                if (LegacyGameRenderer != null)
                {
                    try { LegacyGameRenderer.WaitForGpuFrameComplete(); } catch { }
                }
            }
            catch { }

            // Tear down IBL before disposing the RT (same order as RequestEnvironmentHdrReload).
            try { DisposeIblResources(); } catch { }

            try { GameRenderer?.Dispose(); }
            catch (Exception ex) { global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] GameRenderer dispose: {ex.Message}"); }
            GameRenderer = null;

            if (_rt != null)
            {
                if (VulkanRTManager.Current == _rt)
                    VulkanRTManager.Current = null;
                try { _rt.Dispose(); }
                catch (Exception ex) { global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] RT dispose: {ex.Message}"); }
                _rt = null;
            }

            try { _dxCtx?.Dispose(); } catch { }
            _dxCtx = null;

            try
            {
                Vivid3D.Vulkan.VulkanEngine.Context?.FrameSync.ResetSlotBookkeeping();
            }
            catch { }

            global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[SceneView] Released GPU resources (tab hidden / mutual exclusion).");
        }

        /// <summary>Drop IBL bake + static env cubes safely (rain/GPU teardown callers).</summary>
        private void DisposeIblResources()
        {
            Vivid3D.Draw.GameRenderer.EnvironmentMap = null;
            Vivid3D.Draw.GameRenderer.IrradianceMap = null;
            Vivid3D.Draw.GameRenderer.PrefilterMap = null;
            if (_rt != null)
                _rt.EnvMapView = default;
            else if (Vivid3D.Draw.VulkanRTManager.Current != null)
                Vivid3D.Draw.VulkanRTManager.Current.EnvMapView = default;

            if (_rt != null)
            {
                try { Vivid3D.Draw.GameRenderer.WaitForRenderTasksUsingRt(_rt); }
                catch { }
            }
            // Skip descriptor rebind during editor exit — RT is already BeginDispose'd and
            // UpdateSkyboxDescriptors + DeviceWaitIdle raced VirtualRender (0xc0000409).
            if (_rt == null || !_rt.IsDisposing)
            {
                try { Vivid3D.Draw.VulkanRasterManager.RebindEnvironmentDescriptorsToDummy(); }
                catch { }
            }

            try { _iblTask?.Dispose(); }
            catch { }
            _iblTask = null;
            _iblResolvedPath = null;
            _loggedMissingHdr = false;
            _hdrLoadFailed = false;
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            if (!IsVisibleInHierarchy)
            {
                if (!_wasHiddenFromRender)
                {
                    _wasHiddenFromRender = true;
                    // Keep GPU during play — only tear down when switching editor tabs.
                    if (ProjectInfo.CurrentRunMode != RunMode.Playing
                        && (GameRenderer != null || _rt != null || _dxCtx != null))
                        ReleaseGpuResources();
                }
                return;
            }

            base.OnUpdate(args);
            float dt = (float)args.Time;
            _totalTime += dt;
            EditorGlobals.CurrentGizmo?.Update(dt);

            // Gizmo type changes (toolbar / hotkeys) must rebuild handles immediately.
            if (ProjectInfo.CurrentRunMode != RunMode.Playing
                && EditorGlobals.CurrentEditorMode != EditorMode.MeshEdit
                && EditorGlobals.CurrentEditorMode != EditorMode.SceneDraw
                && EditorGlobals.CurrentEditorMode != EditorMode.DecalPainter
                && EditorGlobals.CurrentEditorMode != EditorMode.Terrain
                && EditorGlobals.EditMode != _lastGizmoEditMode)
            {
                _lastGizmoEditMode = EditorGlobals.EditMode;
                UpdateActiveGizmo();
            }

            // Freeze traditional shadow rebuilds while any gizmo is dragging (edit only).
            bool gizmoDragging = ProjectInfo.CurrentRunMode != RunMode.Playing
                && (EditorGlobals.CurrentGizmo?.IsDragging ?? false);
            Vivid3D.Draw.GameRenderer.FreezeTraditionalShadowCache = gizmoDragging;

            if (_isSceneDrawing
                && (EditorGlobals.CurrentEditorMode != EditorMode.SceneDraw
                    || ProjectInfo.CurrentRunMode == RunMode.Playing
                    || !GameInput.IsButtonDown((int)MouseButton.Left)))
            {
                SceneNotes.EndStroke();
                _isSceneDrawing = false;
            }

            // GameRenderer is created lazily on first OnRender — skip until then.
            if (GameRenderer == null)
                return;

            if (GameInput.IsKeyPressed(Keys.F10))
            {
                Vivid3D.Draw.GameRenderer.OdoDebugWireframe = !Vivid3D.Draw.GameRenderer.OdoDebugWireframe;
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] ODO wireframe debug {(Vivid3D.Draw.GameRenderer.OdoDebugWireframe ? "enabled" : "disabled")} (F10).");
            }

            UpdatePlayInputContext();

            // Always keep CurrentScene viewport in sync so center-pick works in edit + play.
            {
                Vector2 vp = Size;
                float th = 0f;
                if (ShowTitleBar && !IsTabbed && !IsDockedGuest)
                    th = TitleBarHeight;
                vp.Y -= th;
                if (vp.X >= 1f && vp.Y >= 1f)
                    CurrentScene.ViewportSize = vp;
            }

            var sceneCam = GetActiveCamera();
            if (sceneCam != null)
                CurrentScene.SetActiveCamera(sceneCam);

            // Interaction aim runs after Graph.Update (S3DEditor) so WorldMatrix matches
            // opened lids / moving props. Do not pick here — UI.Update runs before sim.
            if (ProjectInfo.CurrentRunMode != RunMode.Playing && ProjectInfo.CurrentRunMode != RunMode.Paused)
            {
                NodeInteractionSystem.ResetEnteredState();
            }

            // While a scene file is loading or lightmaps are baking, skip IBL GPU work —
            // concurrent HDR / OpenCL + Vulkan submits cause ErrorDeviceLost / TDR.
            if (EditorGlobals.IsSceneLoading
                || Vivid3D.World.NGLightMapper.IsBakeActive
                || VirtualEditor.Navigation.NavigationEditor.IsBakeActive)
            {
                // fall through to camera update below
            }
            else
            {
            // IBL task is created at init, but ProjectPath may still be empty on the first
            // SceneView frame — retry until the HDR is found so we don't stay on white stubs.
            // Always re-check: mid-play OpenScene updates EnvironmentHdrPath without disposing
            // a Finished bake from the previous scene (EnsureIblTask recreates on path change).
            bool useDx12IblEarly = Vivid3D.Graphics.Graphics.IsInitialized
                && Vivid3D.Graphics.Graphics.Backend == Vivid3D.Graphics.GraphicsBackend.DX12;
            EnsureIblTask(useDx12IblEarly);

            if (_iblTask != null)
            {
                bool useDx12Ibl = useDx12IblEarly;
                // PBR Sky owns env/irr/pref probes — never stomp with the HDR studio IBL.
                // BRDF LUT is env-independent and may still come from the HDR bake.
                bool pbrSkyOwnsIbl = Renderer.UsesPbrSky;
                bool leavingPbrSky = _wasPbrSkyOwnsIbl && !pbrSkyOwnsIbl;
                bool wasFinished = _iblTask.State == IBLState.Finished;
                // DX12: always tick Update — Finished tasks may still need a soft-mip rebake
                // (SceneView used to skip Update once Finished, so epoch rebakes never ran).
                // Skip entirely under PBR sky so HDR bake cannot fight the procedural probes.
                if (!pbrSkyOwnsIbl && (useDx12Ibl || !wasFinished))
                {
                    try
                    {
                        if (useDx12Ibl)
                            IBLProcessorDX12.Update(_iblTask);
                        else
                            IBLProcessor.Update(_iblTask);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[SceneView] IBL Update failed (state={_iblTask.State}): {ex.Message}");
                        _hdrLoadFailed = true;
                    }

                    if (_iblTask.HasFailed)
                        _hdrLoadFailed = true;
                }
                bool justFinished = !wasFinished && _iblTask.State == IBLState.Finished;

                if (!pbrSkyOwnsIbl)
                {
                    // Progressive bind: use env cube as soon as it exists so metals aren't black mid-bake
                    if (_iblTask.EnvMapHal != null && Renderer.EnvironmentMap?.HalTexture != _iblTask.EnvMapHal)
                        Renderer.EnvironmentMap = TexCube.FromHal(_iblTask.EnvMapHal);
                    else if (_iblTask.EnvMap != null && Renderer.EnvironmentMap?.VulkanTexture != _iblTask.EnvMap)
                        Renderer.EnvironmentMap = _iblTask.EnvMap;

                    if (_iblTask.IrradianceMapHal != null && Renderer.IrradianceMap?.HalTexture != _iblTask.IrradianceMapHal)
                        Renderer.IrradianceMap = TexCube.FromHal(_iblTask.IrradianceMapHal);
                    else if (_iblTask.IrradianceMap != null && Renderer.IrradianceMap?.VulkanTexture != _iblTask.IrradianceMap)
                        Renderer.IrradianceMap = _iblTask.IrradianceMap;

                    if (_iblTask.PrefilterMapHal != null && Renderer.PrefilterMap?.HalTexture != _iblTask.PrefilterMapHal)
                        Renderer.PrefilterMap = TexCube.FromHal(_iblTask.PrefilterMapHal);
                    else if (_iblTask.PrefilterMap != null && Renderer.PrefilterMap?.VulkanTexture != _iblTask.PrefilterMap)
                        Renderer.PrefilterMap = _iblTask.PrefilterMap;

                    Renderer.EnvironmentIntensity = 0.35f;
                }

                // After PBR→CubeMap, HDR probes are restored above — invalidate so dual-buffered
                // skybox/IBL descriptors cannot keep alternating the clear-sky cube with HDR.
                if (leavingPbrSky)
                    Vivid3D.Draw.GameRenderer.InvalidateAllCaches();

                _wasPbrSkyOwnsIbl = pbrSkyOwnsIbl;

                if (_iblTask.BrdfLUTHal != null && Renderer.BrdfLUT?.HalTexture != _iblTask.BrdfLUTHal)
                    Renderer.BrdfLUT = Tex2D.FromHal(_iblTask.BrdfLUTHal);
                else if (_iblTask.BrdfLUT != null && Renderer.BrdfLUT?.VulkanTexture != _iblTask.BrdfLUT)
                    Renderer.BrdfLUT = _iblTask.BrdfLUT;

                if (justFinished && !pbrSkyOwnsIbl)
                {
                    // Keep the restrained editor default (see init comment). Bumping to 1.0
                    // after bake blew out VK IBL/sky contributions vs prior revisions.
                    Renderer.EnvironmentIntensity = 0.35f;
                    GameRenderer?.InvalidateCache();
                    global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[SceneView] IBL Task Completed Successfully.");
                }
            }
            } // end !IsSceneLoading IBL block

            if (EditorCameraNode != null && ProjectInfo.CurrentRunMode != RunMode.Playing && _cameraOverload != null)
            {
                UpdateCameraOverload(dt);
            }
            else if (EditorCameraNode != null && ProjectInfo.CurrentRunMode != RunMode.Playing)
            {
                var camNode = EditorCameraNode;
                bool ctrlHeld =GameInput.IsKeyDown(Keys.LeftControl) || GameInput.IsKeyDown(Keys.RightControl);
                bool rmbDown = GameInput.IsButtonDown((int)MouseButton.Right);
                if (_rmbContextPending && rmbDown)
                {
                    // Pinned look already consumed the travel, then the window cleared the raw delta.
                    Vector2 accum = _lookCursorLocked
                        ? _lookDeltaThisFrame
                        : GameInput.TrueMouseDelta;
                    _rmbDragAccum += MathF.Abs(accum.X) + MathF.Abs(accum.Y);
                    _rmbHoldTime += dt;
                    if (_rmbDragAccum > RmbClickSlopPx || _rmbHoldTime > RmbClickMaxHoldSec)
                    {
                        _rmbLookArmed = true;
                        _rmbContextPending = false;
                    }
                }
                // Look runs during the pending window too, so the camera turns from the first frame;
                // a quick click barely moves it before the menu opens.
                bool userLook = rmbDown;
                bool userFly = false;
                GraphNode? selected = EditorGlobals.SelectedNode;
                bool userPan = false;
                if (_middlePanActive)
                {
                    if (!GameInput.IsButtonDown((int)MouseButton.Middle))
                        _middlePanActive = false;
                    else
                        userPan = true;
                }
                bool wantOrbit = ctrlHeld && userLook && selected != null && !userPan;

                // Don't fly the camera while typing in a properties text/number field.
                if (!GameUI.FocusedControlIsTextInput())
                {
                    float moveSpeed = GameInput.IsKeyDown(Keys.LeftShift) || GameInput.IsKeyDown(Keys.RightShift) ? 25.0f : 10.0f;
                    moveSpeed *= GetEditorCameraSpeedScale();
                    Vector3 moveDir = Vector3.Zero;
                    if (GameInput.IsKeyDown(Keys.W)) moveDir += new Vector3(0, 0, -1);
                    if (GameInput.IsKeyDown(Keys.S)) moveDir += new Vector3(0, 0, 1);
                    if (GameInput.IsKeyDown(Keys.A)) moveDir += new Vector3(-1, 0, 0);
                    if (GameInput.IsKeyDown(Keys.D)) moveDir += new Vector3(1, 0, 0);
                    if (GameInput.IsKeyDown(Keys.E)) moveDir += new Vector3(0, 1, 0);
                    if (GameInput.IsKeyDown(Keys.Q)) moveDir += new Vector3(0, -1, 0);

                    if (moveDir.LengthSquared > 0)
                    {
                        userFly = true;
                        CancelOrbitCamera();
                        CancelFrameCameraAnimation();
                        moveDir.Normalize();
                        camNode.Move(moveDir * moveSpeed * dt, TransformSpace.Local);
                    }
                }

                if (userPan)
                {
                    CancelOrbitCamera();
                    CancelFrameCameraAnimation();
                    float pan = MiddlePanUnitsPerPixel * GetEditorCameraSpeedScale();
                    Vector2 panLook = GameInput.TrueMouseDelta;
                    Vector3 panDelta = new Vector3(
                        -panLook.X * pan,
                        panLook.Y * pan,
                        0f);
                    if (panDelta.LengthSquared > 0f)
                        camNode.Move(panDelta, TransformSpace.Local);
                }

                // Look itself is TickEditorLook, called from the mouse poll — same sample as
                // FPSController. This block only flies/pans and keeps the frame-camera anim.
                bool viewportGesture = _rmbContextPending || _rmbLookArmed;
                bool freeLook = userLook && viewportGesture && !wantOrbit && !userPan;

                if (!wantOrbit && !userPan)
                {
                    if (!userFly && _orbitCamState != OrbitCamState.Idle)
                        CancelOrbitCamera();

                    if (!freeLook && !userFly)
                        UpdateFrameCameraAnimation(dt);
                }
                else if (wantOrbit && userFly)
                {
                    // Flight already cancelled orbit above.
                }
                else if (!wantOrbit && _orbitCamState != OrbitCamState.Idle)
                {
                    CancelOrbitCamera();
                }

                // RMB look is only a camera rotation. TickEditorLook owns the flag.
                _editorCamNavigating = userFly || userPan || wantOrbit
                    || _orbitCamState != OrbitCamState.Idle;
                if (userFly || userPan || freeLook)
                    CommitEditorCameraPose();
            }
            else
            {
                CancelOrbitCamera();
                CancelFrameCameraAnimation();
                _editorCamNavigating = false;
                _editorRmbLooking = false;
                GameInput.EditorLookCursorGrabbed = false;
            }

            bool navigating = _editorCamNavigating && ProjectInfo.CurrentRunMode != RunMode.Playing;
            bool rmbHeld = GameInput.IsButtonDown((int)MouseButton.Right);
            bool ctrlOrbit = rmbHeld
                && (GameInput.IsKeyDown(Keys.LeftControl) || GameInput.IsKeyDown(Keys.RightControl))
                && EditorGlobals.SelectedNode != null;
            Vivid3D.Draw.GameRenderer.EditorViewportNavigating = navigating;
            Vivid3D.Draw.GameRenderer.EditorViewportFreeLook = false;
            // Keep RT / RT water / temporal on while flying — nav quality cut removed.
            Vivid3D.Draw.RtSettings.NavigationQualityCut = false;
            // RMB look hides the cursor but does not grab it (grab forces MouseState.Delta).
            GameInput.EditorLookCursorHidden = _editorRmbLooking
                || (!GameInput.EditorLookCursorGrabbed && navigating && rmbHeld && (_rmbLookArmed || ctrlOrbit));
            GameInput.SyncHostCursor(OwnerUI?.Host);

            if (!_editorRmbLooking)
                UpdateCapturedPointerInteractions(dt);

            if (!EditorGlobals.IsSceneLoading && GameRenderer != null)
            {
                GameRenderer.Update(dt);
            }

            UpdatePlayHud(dt);
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            // Draw window frame, title bar, etc.
            base.OnRender(renderer, font);

            Vector2 viewportSize = Size;
            float titleHeight = 0;
            if (ShowTitleBar && !IsTabbed && !IsDockedGuest)
            {
                titleHeight = TitleBarHeight;
                viewportSize.Y -= TitleBarHeight;
            }
            if (viewportSize.X <= 0 || viewportSize.Y <= 0) return;

            // Always paint after 3D/loading fills — early returns below must not skip the eye button.
            void DrawRenderDropdownOverlay()
            {
                try { _renderDropdown?.Draw(renderer, font, titleHeight); }
                catch (Exception ex) { global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] Render dropdown: {ex.Message}"); }
                if (ShowToolOverlay)
                {
                    try { _toolOverlay?.Draw(renderer, font, titleHeight); }
                    catch (Exception ex) { global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] Tool overlay: {ex.Message}"); }
                }
                try { DrawFpsVramOverlay(renderer, font, titleHeight, viewportSize); }
                catch (Exception ex) { global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] FPS overlay: {ex.Message}"); }
                try { DrawRtFailureOverlay(renderer, font, titleHeight, viewportSize); }
                catch (Exception ex) { Console.WriteLine($"[SceneView] RT failure overlay: {ex.Message}"); }
            }

            if (GameRenderer == null)
            {
                // Only tear down hidden tool previews — keep a visible Blend Space preview alive.
                I3DPreview.ReleaseHiddenGpuResources();
                try { Vivid3D.Vulkan.VulkanEngine.Context?.FrameSync.ResetSlotBookkeeping(); } catch { }
                InitRendering((int)viewportSize.X, (int)viewportSize.Y);
            }

            bool useDx12 = Vivid3D.Graphics.Graphics.IsInitialized
                && Vivid3D.Graphics.Graphics.Backend == Vivid3D.Graphics.GraphicsBackend.DX12;
            var rt = _rt;
            if (!useDx12 && rt != null)
            {
                VulkanRTManager.Current = rt;
                var sceneRm = VulkanRasterManager.FindForRt(rt);
                if (sceneRm != null)
                    VulkanRasterManager.PromoteInstance(sceneRm);

                if (_wasHiddenFromRender)
                {
                    I3DPreview.ReleaseHiddenGpuResources();
                    try { rt.Context.FrameSync.ResetSlotBookkeeping(); } catch { }
                    _wasHiddenFromRender = false;
                }

                float renderScale = GameRenderer is GameRenderer scaleSource ? scaleSource.RenderScale : 1.0f;
                TryCommitViewportResize(
                    (int)viewportSize.X, (int)viewportSize.Y, renderScale,
                    commit: (w, h, s) => rt.ResizeDisplay(w, h, s),
                    currentW: rt.Width, currentH: rt.Height);
            }
            else if (useDx12 && GameRenderer is GameRenderer csharpForResize)
            {
                try
                {
                    int curW = _dxCtx != null ? (int)_dxCtx.Deferred.Width : 0;
                    int curH = _dxCtx != null ? (int)_dxCtx.Deferred.Height : 0;
                    TryCommitViewportResize(
                        (int)viewportSize.X, (int)viewportSize.Y, 1f,
                        commit: (w, h, _) =>
                        {
                            _dxCtx = csharpForResize.EnsureDx12Context((uint)w, (uint)h);
                        },
                        currentW: curW, currentH: curH);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[SceneView] EnsureDx12Context failed: {ex.Message}");
                }
            }

            // Ensure the camera is registered to the active scene graph
            if (EditorGlobals.CurrentGraph != null && EditorCameraNode != null && !EditorGlobals.CurrentGraph.Roots.Contains(EditorCameraNode))
            {
                EditorGlobals.CurrentGraph.AddRoot(EditorCameraNode);
            }

            var activeCam = GetActiveCamera();
            GameGraph? drawGraph = CurrentScene.PreviewGraph ?? EditorGlobals.CurrentGraph;
            if (EditorGlobals.IsSceneLoading)
            {
                Vector2 origin = new Vector2(0, titleHeight);
                renderer.DrawRect(origin, viewportSize, new Vector4(0.04f, 0.045f, 0.06f, 1f), null);
                if (font != null)
                {
                    string msg = "Loading scene…";
                    Vector2 m = font.MeasureString(msg, 0.85f);
                    font.DrawString(renderer, msg,
                        origin + new Vector2((viewportSize.X - m.X) * 0.5f, viewportSize.Y * 0.5f - 8f),
                        0.85f, Vector4.One);
                }
                DrawRenderDropdownOverlay();
                return;
            }

            bool canRender = drawGraph != null && activeCam != null && GameRenderer != null
                && (useDx12 ? _dxCtx != null : rt != null);
            bool waitingHdr = IsWaitingForAuthoredHdrIbl;
            if (canRender && waitingHdr)
            {
                // Keep ticking IBL in OnUpdate; hold the viewport until env+irradiance exist.
                Vector2 origin = new Vector2(0, titleHeight);
                renderer.DrawRect(origin, viewportSize, new Vector4(0.04f, 0.045f, 0.06f, 1f), null);
                if (font != null)
                {
                    string msg = "Loading HDR environment…";
                    string sub = System.IO.Path.GetFileName(Vivid3D.Draw.GameRenderer.EnvironmentHdrPath);
                    if (string.IsNullOrWhiteSpace(sub)) sub = Vivid3D.Draw.GameRenderer.EnvironmentHdrPath;
                    Vector2 m = font.MeasureString(msg, 0.85f);
                    font.DrawString(renderer, msg,
                        origin + new Vector2((viewportSize.X - m.X) * 0.5f, viewportSize.Y * 0.5f - 14f),
                        0.85f, Vector4.One);
                    if (!string.IsNullOrWhiteSpace(sub))
                    {
                        Vector2 m2 = font.MeasureString(sub, 0.65f);
                        font.DrawString(renderer, sub,
                            origin + new Vector2((viewportSize.X - m2.X) * 0.5f, viewportSize.Y * 0.5f + 8f),
                            0.65f, new Vector4(0.7f, 0.75f, 0.85f, 1f));
                    }
                }
                DrawRenderDropdownOverlay();
                return;
            }

            if (canRender)
            {
                // Sync camera aspect ratio
                activeCam!.AspectRatio = viewportSize.X / viewportSize.Y;

                // RMB look only turns the camera. Frustums, gizmos, and icon walks stay
                // out of this frame — play-mode FPS look does not run them either.
                bool editorChrome = ProjectInfo.CurrentRunMode != RunMode.Playing && !_editorRmbLooking;

                // Update frustum meshes
                if (editorChrome)
                    UpdateCameraFrustums();
                else if (ProjectInfo.CurrentRunMode == RunMode.Playing)
                    EditorGlobals.CurrentGraph!.GizmoRoots.Clear();

                // Sync active gizmo (Scene Draw / Decal Painter hide transform gizmos so LMB is free to paint).
                if (editorChrome)
                {
                    if (EditorGlobals.CurrentEditorMode == EditorMode.SceneDraw
                        || EditorGlobals.CurrentEditorMode == EditorMode.DecalPainter)
                    {
                        if (EditorGlobals.CurrentGizmo?.RootNode != null && EditorGlobals.CurrentGraph != null)
                            EditorGlobals.CurrentGraph.GizmoRoots.Remove(EditorGlobals.CurrentGizmo.RootNode);
                        EditorGlobals.CurrentGizmo = null;
                    }
                    else if (EditorGlobals.CurrentEditorMode == EditorMode.MeshEdit
                             && MeshEditSession.SelectionCount == 0)
                    {
                        if (EditorGlobals.CurrentGizmo?.RootNode != null && EditorGlobals.CurrentGraph != null)
                            EditorGlobals.CurrentGraph.GizmoRoots.Remove(EditorGlobals.CurrentGizmo.RootNode);
                        EditorGlobals.CurrentGizmo = null;
                    }
                    else
                    {
                        UpdateActiveGizmo();
                    }
                }

                // Update gizmo transforms + register RootNode in GizmoRoots.
                // Mesh draw is in VulkanRasterManager / RasterManagerDX12 after tonemap.
                if (editorChrome)
                {
                    var gizmoRenderer = LegacyGameRenderer ?? (GameRenderer as GameRenderer);
                    if (gizmoRenderer != null && activeCam != null)
                    {
                        EditorGlobals.CurrentGizmo?.Render(gizmoRenderer, activeCam);

                        if (EditorGlobals.CurrentEditorMode == EditorMode.Terrain)
                        {
                            _terrainBrushGizmo ??= new TerrainBrushGizmo();
                            _terrainBrushGizmo.Render(gizmoRenderer, activeCam);
                        }
                        else if (_terrainBrushGizmo != null)
                        {
                            _terrainBrushGizmo.Remove();
                        }

                        if (EditorGlobals.CurrentEditorMode == EditorMode.DecalPainter)
                            UpdateDecalBrushPreview();
                        else
                            _decalBrushPreview?.Hide(EditorGlobals.CurrentGraph);
                    }
                }


                // Always render through GameRenderer — play and stopped modes
                FlushDeferredBake();
                if (GameRenderer is GameRendererRust rustBackend)
                    GameRendererRust.BindCurrent(rustBackend);

                // Lightmapper / mesh invalidations enqueue work that only drains inside Render.
                // Idle SceneView skips Render, so drain here first — otherwise baked lightmaps
                // stay invisible until the camera moves.
                if (!useDx12 && rt != null && rt.HasPendingMainThreadWork)
                {
                    try { rt.ProcessPendingMeshInvalidations(); }
                    catch (Exception ex) { global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] Pending GPU work: {ex.Message}"); }
                }

                // Blit last SDR during UI. Kick Vulkan 3D after swapchain present so
                // Content Browser / Scene Graph 2D cannot push 3D onto the graphics
                // queue before Acquire's in-flight fence (that was the ~60 FPS lock).
                // While viewport RT recreate is deferred, only stretch-blit — a 3D kick
                // would call EnsureResources→Resize and undo the deferral (13 FPS drag).
                // WASD/look used to call PresentNavigationFrame (wait GPU + UiStable, render,
                // wait again) and locked the editor at ~100 FPS. Idle deferred stays ~350 —
                // navigation uses the same after-present kick with the pose latched first.
                //
                // Play (incl. fullscreen) must use this path too. Sync Render+Wait during
                // OnRender called ApplyPendingResize while Draw2D was still recording, so the
                // fullscreen size never stuck — needsRebuild stayed true and the 80ms resize
                // throttle capped View FPS at ~12 while UI FPS stayed hundreds.
                bool useDeferred3d = !_viewportResizeDeferred
                    && ProjectInfo.Mode == EngineMode.Editor
                    && !GameManager.CineExportInProgress;
                if (useDeferred3d)
                {
                    if (_editorCamNavigating || _editorRmbLooking)
                        LatchEditorLookBeforePresent();
                    _defer3dAfterPresent = true;
                    _useDx12Deferred = useDx12;
                    _deferred3dCamera = activeCam;
                    _deferred3dGraph = drawGraph;
                }
                else if (!_viewportResizeDeferred && !GameManager.CineExportInProgress)
                {
                    if (useDx12 && _dxCtx != null)
                        GameRenderer!.Render(_dxCtx, activeCam, drawGraph);
                    else
                        GameRenderer!.Render(rt!, activeCam, drawGraph);
                    GameRenderer.Wait();
                    TryApplySelectionOutline(useDx12, rt, activeCam);
                }

                // Never fall back to live MainSdr (SdrOutputTex) during play/editor blit —
                // tonemap DontCares it while the next kick records, which flashed a previous
                // pose for one frame while translating. Hold last UiStable instead.
                Tex2D? sdrTex = useDx12
                    ? _dxCtx?.SdrOutputTex
                    : _rt?.UiStableSdrTex;
                if (sdrTex != null)
                {
                    renderer.DrawRect(
                        new Vector2(0, titleHeight),
                        viewportSize,
                        Vector4.One,
                        sdrTex,
                        new Vector2(0, 0),
                        new Vector2(1, 1),
                        BlendMode.Solid
                    );
                }

                if (editorChrome
                    && EditorGlobals.SelectedNode is CollisionBoxNode selectedBox)
                {
                    CollisionBoxResizeHandles.DrawSelectionHandles(selectedBox);
                }
                if (editorChrome)
                    DebugDraw.RenderOverlay(renderer, activeCam, viewportSize);

                if (!CurrentScene.SuppressPlayUi && !_editorRmbLooking)
                    NodeInteractionSystem.DrawPrompt(renderer, font, activeCam, viewportSize, titleHeight);

                // Render 2D overlays for Cameras & Lights
                if (editorChrome)
                {
                    if (EditorGlobals.ShowViewportCameraIcons)
                    {
                        _iconCamerasScratch.Clear();
                        FindCamerasInGraph(EditorGlobals.CurrentGraph, _iconCamerasScratch);
                        foreach (var cam in _iconCamerasScratch)
                        {
                            if (cam.Owner == null) continue;
                            Vector2 screenPos = ProjectToScreen(cam.Owner.WorldPosition, activeCam, viewportSize);
                            if (screenPos == Vector2.Zero) continue;

                            Vector4 tint = (EditorGlobals.SelectedNode == cam.Owner) ? new Vector4(1, 1, 0, 1) : Vector4.One;
                            DrawViewportIcon(renderer, screenPos, titleHeight, ProceduralIcons.Camera128, ProceduralIcons.Camera128Content, tint);
                        }
                    }

                    if (EditorGlobals.ShowViewportLightIcons)
                    {
                        _iconLightsScratch.Clear();
                        FindLightsInGraph(EditorGlobals.CurrentGraph, _iconLightsScratch);
                        foreach (var light in _iconLightsScratch)
                        {
                            if (light.Owner == null) continue;
                            Vector2 screenPos = ProjectToScreen(light.Owner.WorldPosition, activeCam, viewportSize);
                            if (screenPos == Vector2.Zero) continue;

                            Vector4 tint = (EditorGlobals.SelectedNode == light.Owner) ? new Vector4(1, 1, 0, 1) : Vector4.One;
                            DrawViewportIcon(renderer, screenPos, titleHeight, ProceduralIcons.Light128, ProceduralIcons.Light128Content, tint);
                        }
                    }

                    if (EditorGlobals.ShowViewportEmptyNodeIcons)
                    {
                        _iconTransformsScratch.Clear();
                        FindTransformNodesInGraph(EditorGlobals.CurrentGraph, _iconTransformsScratch);
                        foreach (var transform in _iconTransformsScratch)
                        {
                            Vector2 screenPos = ProjectToScreen(transform.WorldPosition, activeCam, viewportSize);
                            if (screenPos == Vector2.Zero) continue;

                            Vector4 tint = (EditorGlobals.SelectedNode == transform) ? new Vector4(1, 1, 0, 1) : Vector4.One;
                            DrawViewportIcon(renderer, screenPos, titleHeight, ProceduralIcons.Node128, ProceduralIcons.Node128Content, tint);
                        }
                    }

                    if (EditorGlobals.ShowViewportSoundIcons)
                    {
                        _iconSoundsScratch.Clear();
                        FindSoundNodesInGraph(EditorGlobals.CurrentGraph, _iconSoundsScratch);
                        foreach (var sound in _iconSoundsScratch)
                        {
                            Vector2 screenPos = ProjectToScreen(sound.WorldPosition, activeCam, viewportSize);
                            if (screenPos == Vector2.Zero) continue;

                            Vector4 tint = (EditorGlobals.SelectedNode == sound) ? new Vector4(1, 1, 0, 1) : Vector4.One;
                            DrawViewportIcon(renderer, screenPos, titleHeight, ProceduralIcons.Audio128, ProceduralIcons.Audio128Content, tint);
                        }
                    }

                    if (EditorGlobals.ShowViewportParticleFxIcons)
                    {
                        _iconParticlesScratch.Clear();
                        FindParticleFxNodesInGraph(EditorGlobals.CurrentGraph, _iconParticlesScratch);
                        foreach (var pfx in _iconParticlesScratch)
                        {
                            Vector2 screenPos = ProjectToScreen(pfx.WorldPosition, activeCam, viewportSize);
                            if (screenPos == Vector2.Zero) continue;

                            Vector4 tint = (EditorGlobals.SelectedNode == pfx) ? new Vector4(1, 1, 0, 1) : Vector4.One;
                            DrawViewportIcon(renderer, screenPos, titleHeight, ProceduralIcons.PFX32, ProceduralIcons.PFX32Content, tint, ParticleFxIconDisplaySize, 32f);
                        }
                    }

                    if (EditorGlobals.CurrentGizmo != null
                        && EditorGlobals.CurrentGizmo.IsDragging
                        && EditorGlobals.CurrentGizmo.DragVisual.IsActive)
                    {
                        GizmoOverlayRenderer.Draw(renderer, font, activeCam, viewportSize, titleHeight, EditorGlobals.CurrentGizmo.DragVisual);
                        var visual = EditorGlobals.CurrentGizmo.DragVisual;
                        if (!string.IsNullOrEmpty(visual.ValueText))
                            PointerReadout.Set(string.IsNullOrEmpty(visual.AxisLabel) ? visual.ValueText : visual.AxisLabel + "  " + visual.ValueText);
                    }

                    DrawSelectedLightCameraAxisProbes(renderer, activeCam, viewportSize, titleHeight);
                    DrawTranslateDragAxisProbes(renderer, activeCam, viewportSize, titleHeight);

                    // Selection action strip — proximity reveal (hold ` to force-show).
                    bool stripSuppress =
                        _rmbContextPending
                        || _rmbLookArmed
                        || GameInput.IsButtonDown((int)MouseButton.Right)
                        || _middlePanActive
                        || (EditorGlobals.CurrentGizmo?.IsDragging ?? false)
                        || CollisionBoxResizeHandles.IsDragging;
                    Vector2 stripMouse = TryGetViewportMouse(out Vector2 sm, out _) ? sm : new Vector2(-9999f, -9999f);
                    _selectionStrip.Draw(
                        renderer, font, this, activeCam, viewportSize, titleHeight, stripMouse, stripSuppress);
                }

                // Nav overlays stay visible in edit and play (agent paths fill DebugNavPath while Playing).
                if (activeCam != null && !_editorRmbLooking)
                {
                    NavigationEditor.RenderNavMeshWireOverlay(
                        renderer,
                        EditorGlobals.CurrentGraph,
                        activeCam,
                        viewportSize,
                        titleHeight);

                    NavigationEditor.RenderInfluenceOverlay(
                        renderer,
                        font,
                        EditorGlobals.CurrentGraph,
                        activeCam,
                        viewportSize,
                        titleHeight);

                    NavigationEditor.RenderNavPathOverlay(
                        renderer,
                        font,
                        EditorGlobals.CurrentGraph,
                        activeCam,
                        viewportSize,
                        titleHeight);
                }

                if (_isDropTarget)
                {
                    renderer.DrawRectOutline(new Vector2(0, titleHeight), viewportSize, new Vector4(1, 1, 0, 1), 3.0f);
                }
            }
            else
            {
                string reason;
                if (useDx12)
                {
                    reason = _dxCtx == null ? "no-dx12-ctx"
                        : EditorGlobals.CurrentGraph == null ? "no-scene"
                        : activeCam == null ? "no-camera"
                        : GameRenderer == null ? "no-renderer"
                        : "unknown";
                }
                else
                {
                    reason = rt == null ? "no-rt"
                        : EditorGlobals.CurrentGraph == null ? "no-scene"
                        : activeCam == null ? "no-camera"
                        : GameRenderer == null ? "no-renderer"
                        : "unknown";
                }
                renderer.DrawRect(new Vector2(0, titleHeight), viewportSize, new Vector4(0.08f, 0.08f, 0.09f, 1.0f), null);
                string msg = useDx12
                    ? $"DX12 scene context unavailable ({reason})"
                    : "Vulkan RT Context Uninitialized";
                font?.DrawString(renderer, msg, new Vector2(20, titleHeight + 20), 0.8f, new Vector4(0.6f, 0.6f, 0.6f, 1.0f));
            }

            RenderPlayHud(renderer);

            // Fullscreen cinematic overlays — hidden during offline export (frames are captured offscreen).
            if (!GameManager.CineExportInProgress && !CurrentScene.SuppressPlayUi)
            {
                if (CineVideoTrack.HasActiveOverlay)
                {
                    float titleH = (ShowTitleBar && !IsTabbed && !IsDockedGuest) ? TitleBarHeight : 0f;
                    Vector2 localPos = new Vector2(0, titleH);
                    Vector2 localSize = new Vector2(Size.X, Math.Max(1f, Size.Y - titleH));
                    renderer.Flush();
                    renderer.PushScissor(localPos, localSize);
                    renderer.Flush();
                    CineVideoTrack.RenderActiveOverlay(renderer, localPos, localSize);
                    renderer.PopScissor();
                }

                if (CineScreenColorTrack.HasActiveOverlay)
                {
                    float titleH = (ShowTitleBar && !IsTabbed && !IsDockedGuest) ? TitleBarHeight : 0f;
                    Vector2 localPos = new Vector2(0, titleH);
                    Vector2 localSize = new Vector2(Size.X, Math.Max(1f, Size.Y - titleH));
                    renderer.Flush();
                    renderer.PushScissor(localPos, localSize);
                    CineScreenColorTrack.RenderActiveOverlay(renderer, localPos, localSize);
                    renderer.PopScissor();
                }

                if (CineTextTrack.HasActiveOverlay)
                {
                    float titleH = (ShowTitleBar && !IsTabbed && !IsDockedGuest) ? TitleBarHeight : 0f;
                    Vector2 localPos = new Vector2(0, titleH);
                    Vector2 localSize = new Vector2(Size.X, Math.Max(1f, Size.Y - titleH));
                    renderer.Flush();
                    renderer.PushScissor(localPos, localSize);
                    CineTextTrack.RenderActiveOverlay(renderer, localSize);
                    renderer.PopScissor();
                }

                if (!string.IsNullOrEmpty(GameManager.ActiveNarrationText))
                {
                    renderer.Flush();
                    renderer.PushScissor(Vector2.Zero, Size);
                    GameMap.RenderNarration(renderer, Size);
                    renderer.PopScissor();
                }
            }

            // Above the 3D blit (normal child render runs before the viewport fill).
            DrawRenderDropdownOverlay();
        }

        /// <summary>FPS + VRAM plate in the bottom-left of the 3D content area.</summary>
        private void DrawRtFailureOverlay(Draw2D renderer, Font? font, float titleHeight, Vector2 viewportSize)
        {
            if (font == null || ProjectInfo.IsStandaloneGamePlayer)
                return;
            string? msg = _rt?.RtFailureMessage;
            if (string.IsNullOrEmpty(msg))
                return;

            const float textScale = 0.95f;
            const float padX = 14f;
            const float padY = 10f;
            const float margin = 12f;
            Vector2 textSize = font.MeasureString(msg, textScale);
            float boxW = MathF.Min(viewportSize.X - margin * 2f, textSize.X + padX * 2f);
            float boxH = textSize.Y + padY * 2f;
            float boxX = margin;
            float boxY = titleHeight + margin;
            bool building = _rt?.RtFailureIsBuilding == true;
            renderer.DrawRect(
                new Vector2(boxX, boxY),
                new Vector2(boxW, boxH),
                building
                    ? new Vector4(0.45f, 0.28f, 0.06f, 0.92f)
                    : new Vector4(0.55f, 0.08f, 0.08f, 0.92f),
                null,
                BlendMode.Alpha);
            float baseline = boxY + padY + font.Ascent * textScale;
            font.DrawString(renderer, msg, new Vector2(boxX + padX, baseline), textScale, new Vector4(1f, 0.92f, 0.92f, 1f));
        }

        private void DrawFpsVramOverlay(Draw2D renderer, Font? font, float titleHeight, Vector2 viewportSize)
        {
            if (font == null || ProjectInfo.IsStandaloneGamePlayer || !EditorGlobals.ShowViewportFpsOverlay)
                return;
            // In play the counter is hidden unless F3 turned it on (GameManager.ShowPlayFps).
            if (!GameManager.FpsCounterAllowed)
                return;

            int fps = GameManager.FPS;
            int viewFps = Vivid3D.Draw.GameRenderer.SampleViewportFramesPerSecond();
            bool hasCull = Vivid3D.Draw.GameRenderer.TryGetCullOverlayStats(out int culled, out int notCulled);
            bool hasFlux = Vivid3D.Draw.GameRenderer.TryGetFluxTriStats(out int fluxOrig, out int fluxAfter);
            if (_cachedOverlayFps != fps || _cachedOverlayViewFps != viewFps || _cachedFpsOverlayText == null
                || _cachedOverlayCulled != culled || _cachedOverlayNotCulled != notCulled || _cachedOverlayHasCull != hasCull
                || _cachedOverlayHasFlux != hasFlux || _cachedOverlayFluxOrig != fluxOrig || _cachedOverlayFluxAfter != fluxAfter)
            {
                _cachedOverlayFps = fps;
                _cachedOverlayViewFps = viewFps;
                _cachedOverlayCulled = culled;
                _cachedOverlayNotCulled = notCulled;
                _cachedOverlayHasCull = hasCull;
                _cachedOverlayHasFlux = hasFlux;
                _cachedOverlayFluxOrig = fluxOrig;
                _cachedOverlayFluxAfter = fluxAfter;
                _cachedFpsOverlayText = hasCull
                    ? string.Concat("FPS: ", fps.ToString(), "  View: ", viewFps.ToString(),
                        "  C:", culled.ToString(), " NC:", notCulled.ToString())
                    : string.Concat("FPS: ", fps.ToString(), "  View: ", viewFps.ToString());
                _cachedFluxOrigText = hasFlux ? string.Concat("Original Tris: ", fluxOrig.ToString()) : null;
                _cachedFluxAfterText = hasFlux ? string.Concat("After Flux Tris: ", fluxAfter.ToString()) : null;
            }
            string fpsText = _cachedFpsOverlayText;
            string? fluxOrigText = _cachedFluxOrigText;
            string? fluxAfterText = _cachedFluxAfterText;
            string? vramText = Vivid3D.Graphics.GpuVramMonitor.TryFormatOverlayLine();
            string vtuText = FormatSceneTextureVtuLine();
            const float textScale = 2.8f * 0.4f;
            const float lineGap = 2f;
            const float padX = 8f;
            const float padY = 5f;
            const float margin = 10f;
            Vector2 fpsSize = font.MeasureString(fpsText, textScale);
            Vector2 fluxOrigSize = fluxOrigText != null ? font.MeasureString(fluxOrigText, textScale) : Vector2.Zero;
            Vector2 fluxAfterSize = fluxAfterText != null ? font.MeasureString(fluxAfterText, textScale) : Vector2.Zero;
            Vector2 vramSize = vramText != null ? font.MeasureString(vramText, textScale) : Vector2.Zero;
            Vector2 vtuSize = font.MeasureString(vtuText, textScale);
            float contentW = MathF.Max(MathF.Max(fpsSize.X, MathF.Max(fluxOrigSize.X, MathF.Max(fluxAfterSize.X, vramSize.X))), vtuSize.X);
            float lineH = MathF.Max(font.Height * textScale, fpsSize.Y);
            float contentH = lineH
                + (fluxOrigText != null ? lineGap + lineH + lineGap + lineH : 0f)
                + (vramText != null ? lineGap + lineH : 0f)
                + lineGap + lineH;
            float boxW = contentW + padX * 2f;
            float boxH = contentH + padY * 2f;
            float boxX = margin;
            float boxY = titleHeight + viewportSize.Y - margin - boxH;
            float fpsBaseline = boxY + padY + font.Ascent * textScale;

            renderer.DrawRect(
                new Vector2(boxX, boxY),
                new Vector2(boxW, boxH),
                new Vector4(0.32f, 0.32f, 0.32f, 1f),
                null,
                BlendMode.Solid);
            font.DrawString(renderer, fpsText, new Vector2(boxX + padX, fpsBaseline), textScale, new Vector4(0, 1, 0, 1));
            float nextBaseline = fpsBaseline + lineH + lineGap;
            if (fluxOrigText != null && fluxAfterText != null)
            {
                var fluxColor = new Vector4(0.75f, 1f, 0.55f, 1f);
                font.DrawString(renderer, fluxOrigText, new Vector2(boxX + padX, nextBaseline), textScale, fluxColor);
                nextBaseline += lineH + lineGap;
                font.DrawString(renderer, fluxAfterText, new Vector2(boxX + padX, nextBaseline), textScale, fluxColor);
                nextBaseline += lineH + lineGap;
            }
            if (vramText != null)
            {
                font.DrawString(renderer, vramText, new Vector2(boxX + padX, nextBaseline), textScale, new Vector4(0.55f, 0.95f, 0.55f, 1f));
                nextBaseline += lineH + lineGap;
            }
            font.DrawString(renderer, vtuText, new Vector2(boxX + padX, nextBaseline), textScale, new Vector4(0.55f, 0.8f, 1f, 1f));
        }

        // Throttled live-texture VRAM (VTU) sample: the ledger walk is cheap but not free.
        private long _vtuBytesCached;
        private long _vtuNextSampleTick;
        private string _vtuTextCached = "VTU: --";

        /// <summary>"VTU: 812.4 MB" — GPU bytes of textures currently resident in the scene (excludes GUI previews).</summary>
        private string FormatSceneTextureVtuLine()
        {
            long now = Environment.TickCount64;
            if (now >= _vtuNextSampleTick)
            {
                _vtuNextSampleTick = now + 500;
                long bytes = Vivid3D.Core.ResourceLoadTrace.SumLiveSceneTextureGpuBytes();
                if (bytes != _vtuBytesCached || _vtuTextCached == "VTU: --")
                {
                    _vtuBytesCached = bytes;
                    _vtuTextCached = bytes >= 1024L * 1024 * 1024
                        ? "VTU: " + (bytes / (1024.0 * 1024 * 1024)).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " GB"
                        : "VTU: " + (bytes / (1024.0 * 1024)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " MB";
                }
            }
            return _vtuTextCached;
        }

        internal void UpdatePlayInputContext()
        {
            if (ProjectInfo.CurrentRunMode != RunMode.Playing)
            {
                GameInput.PlayViewportSize = Vector2.Zero;
                GameInput.PlayInputFromEditor = false;
                GameInput.SyncHostCursor(OwnerUI?.Host);
                return;
            }

            GameInput.PlayInputFromEditor = true;
            Vector2 viewportSize = Size;
            float titleHeight = 0f;
            if (ShowTitleBar && !IsTabbed && !IsDockedGuest)
                titleHeight = TitleBarHeight;
            viewportSize.Y -= titleHeight;

            GameInput.PlayViewportSize = viewportSize;
            CurrentScene.ViewportSize = viewportSize;

            if (GameInput.MouseMode == MouseMode.Game)
            {
                // Locked look: report viewport centre so picks/aim stay consistent with grab.
                // Do NOT warp host.MousePosition each frame — that cancels OpenTK Grabbed deltas
                // and breaks FPS look after returning from GUI (e.g. conversations).
                GameInput.PlayMousePosition = viewportSize * 0.5f;
            }
            else
            {
                Vector2 absPos = GetAbsolutePosition();
                float localX = GameInput.MouseX - absPos.X;
                float localY = GameInput.MouseY - absPos.Y - titleHeight;
                GameInput.PlayMousePosition = new Vector2(localX, localY);
            }

            GameInput.SyncHostCursor(OwnerUI?.Host);
        }

        /// <summary>
        /// True when <paramref name="cam"/> still belongs to a root in the live scene graph.
        /// <see cref="GameGraph.Roots"/>.<c>Clear()</c> during OpenScene does not null
        /// <see cref="GraphNode.Graph"/>, so Graph equality alone cannot detect dead cameras.
        /// </summary>
        private bool IsLiveSceneCamera(CameraComponent? cam)
        {
            if (cam?.Owner == null || CurrentScene.Graph == null)
                return false;

            GraphNode node = cam.Owner;
            // Inactive / hidden FPS (or any node) must not win the play camera.
            if (!GraphNode.IsEffectivelyVisible(node))
                return false;

            while (node.Parent is GraphNode parent)
                node = parent;

            return CurrentScene.Graph.Roots.Contains(node)
                && !string.Equals(node.Name, "Editor Camera", StringComparison.Ordinal)
                && !ReferenceEquals(cam, EditorCamera);
        }

        private CameraComponent? GetActiveCamera()
        {
            if (CurrentScene.PreviewCamera != null)
                return CurrentScene.PreviewCamera;

            if (GameManager.CineExportInProgress)
            {
                if (GameManager.ActiveCinematicContext?.ActiveCamera3DOverride is CameraComponent exportOverride)
                    return exportOverride;

                if (IsLiveSceneCamera(CurrentScene.ActiveCamera))
                    return CurrentScene.ActiveCamera;
            }

            // Play / Paused: prefer a live game/cinematic camera; fall back to the SceneView editor camera.
            if (ProjectInfo.IsPlaySession)
            {
                if (GameCine.IsAnyPlaying)
                {
                    // Cine override always wins — do not require IsLiveSceneCamera (inactive
                    // FPS / visibility gates must not reject Camera 1 mid-OpeningFull).
                    if (GameManager.ActiveCinematicContext?.ActiveCamera3DOverride is CameraComponent ctxOverride)
                        return ctxOverride;

                    if (GameManager.ActiveCinematic?.PlaybackContext is CinePlaybackContext ctx
                        && ctx.ActiveCamera3DOverride != null)
                        return ctx.ActiveCamera3DOverride;

                    if (CurrentScene.ActiveCamera != null)
                        return CurrentScene.ActiveCamera;

                    // Still in a cinematic — never fall through to host FPS / ActiveGameCamera.
                    return EditorCamera;
                }

                if (IsLiveSceneCamera(EditorGlobals.ActiveGameCamera))
                    return EditorGlobals.ActiveGameCamera;

                if (IsLiveSceneCamera(CurrentScene.ActiveCamera))
                {
                    // Heal stale host selection after mid-play scene change.
                    EditorGlobals.ActiveGameCamera = CurrentScene.ActiveCamera;
                    return CurrentScene.ActiveCamera;
                }

                // No game/cinematic camera in this scene — fall back to the SceneView editor camera.
                return EditorCamera;
            }

            // Cine editor: while a cinematic is playing, look through the cine camera even if
            // Preview Camera is on (that mode snaps the editor cam for scrubbing when stopped).
            if (GameCine.IsAnyPlaying)
            {
                if (GameManager.ActiveCinematicContext?.ActiveCamera3DOverride is CameraComponent editorOverride &&
                    IsLiveSceneCamera(editorOverride))
                    return editorOverride;

                if (GameManager.ActiveCinematic?.PlaybackContext is CinePlaybackContext editorCtx &&
                    IsLiveSceneCamera(editorCtx.ActiveCamera3DOverride))
                    return editorCtx.ActiveCamera3DOverride;

                if (IsLiveSceneCamera(CurrentScene.ActiveCamera))
                    return CurrentScene.ActiveCamera;
            }

            // Cine editor Preview Camera snaps the SceneView editor camera (stopped / scrub).
            if (EditorGlobals.CinematicPreviewCameraActive && EditorCamera != null)
                return EditorCamera;

            return EditorCamera;
        }

        private List<GraphNode> _cameraFrustumNodes = new List<GraphNode>();
        private readonly List<CameraComponent> _iconCamerasScratch = new(32);
        private readonly List<GameLight3D> _iconLightsScratch = new(64);
        private readonly List<TransformNode> _iconTransformsScratch = new(64);
        private readonly List<SoundNode> _iconSoundsScratch = new(32);
        private readonly List<ParticleFXNode> _iconParticlesScratch = new(32);
        private CameraComponent? _frustumSourceCam;
        private float _frustumCachedFov, _frustumCachedAspect, _frustumCachedNear, _frustumCachedFar;
        private static readonly List<Vertex> s_frustumVertsScratch = new(256);
        private static readonly List<uint> s_frustumIdxScratch = new(512);

        private void ClearFrustumGizmos()
        {
            if (EditorGlobals.CurrentGraph == null) return;
            foreach (var node in _cameraFrustumNodes)
                EditorGlobals.CurrentGraph.GizmoRoots.Remove(node);
            _cameraFrustumNodes.Clear();
            _frustumSourceCam = null;
        }

        private void UpdateCameraFrustums()
        {
            if (EditorGlobals.CurrentGraph == null) return;

            if (ProjectInfo.CurrentRunMode == RunMode.Playing)
            {
                ClearFrustumGizmos();
                return;
            }

            CameraComponent? selectedCam = null;
            if (EditorGlobals.SelectedNode != null)
                selectedCam = EditorGlobals.SelectedNode.GetComponent<CameraComponent>();

            if (selectedCam == null || selectedCam.Owner == null)
            {
                ClearFrustumGizmos();
                return;
            }

            bool meshDirty = _frustumSourceCam != selectedCam
                || _cameraFrustumNodes.Count == 0
                || Math.Abs(_frustumCachedFov - selectedCam.FieldOfView) > 1e-4f
                || Math.Abs(_frustumCachedAspect - selectedCam.AspectRatio) > 1e-5f
                || Math.Abs(_frustumCachedNear - selectedCam.NearPlane) > 1e-5f
                || Math.Abs(_frustumCachedFar - selectedCam.FarPlane) > 1e-3f;

            GraphNode frustumNode;
            if (_cameraFrustumNodes.Count == 0)
            {
                frustumNode = new GraphNode
                {
                    Name = "Frustum_SelectedCam",
                    IsEditorTransient = true
                };
                var meshComp = frustumNode.AddComponent<StaticMeshComponent>();
                meshComp.Material = new MaterialPBR
                {
                    AlbedoColor = new Vector4(0.2f, 0.8f, 0.2f, 1.0f),
                    Roughness = 0.5f,
                    Metallic = 0.0f
                };
                _cameraFrustumNodes.Add(frustumNode);
                EditorGlobals.CurrentGraph.GizmoRoots.Add(frustumNode);
            }
            else
            {
                frustumNode = _cameraFrustumNodes[0];
                if (!EditorGlobals.CurrentGraph.GizmoRoots.Contains(frustumNode))
                    EditorGlobals.CurrentGraph.GizmoRoots.Add(frustumNode);
            }

            if (meshDirty)
            {
                var meshComp = frustumNode.GetComponent<StaticMeshComponent>();
                if (meshComp != null)
                    meshComp.Mesh = CreateFrustumMesh(selectedCam);
                _frustumSourceCam = selectedCam;
                _frustumCachedFov = selectedCam.FieldOfView;
                _frustumCachedAspect = selectedCam.AspectRatio;
                _frustumCachedNear = selectedCam.NearPlane;
                _frustumCachedFar = selectedCam.FarPlane;
            }

            frustumNode.LocalPosition = selectedCam.Owner.WorldPosition;
            frustumNode.LocalRotation = selectedCam.Owner.WorldRotation;
            frustumNode.UpdateWorldTransform(Matrix4.Identity);
        }

        private void FindCamerasInGraph(GameGraph graph, List<CameraComponent> list)
        {
            foreach (var root in graph.Roots)
            {
                if (root.Name == "Editor Camera" || root.IsEditorTransient) continue;
                FindCamerasInNode(root, list);
            }
        }

        private void FindCamerasInNode(GraphNode node, List<CameraComponent> list)
        {
            var cam = node.GetComponent<CameraComponent>();
            if (cam != null)
            {
                list.Add(cam);
            }
            foreach (var child in node.GraphChildren)
            {
                FindCamerasInNode(child, list);
            }
        }

        private static Mesh CreateFrustumMesh(CameraComponent cam)
        {
            var vertices = s_frustumVertsScratch;
            var indices = s_frustumIdxScratch;
            vertices.Clear();
            indices.Clear();

            float fovRad = MathHelper.DegreesToRadians(cam.FieldOfView);
            float nearHeight = 2.0f * cam.NearPlane * (float)Math.Tan(fovRad * 0.5f);
            float nearWidth = nearHeight * cam.AspectRatio;
            float nhh = nearHeight * 0.5f;
            float nwh = nearWidth * 0.5f;

            Vector3 nTR = new Vector3(nwh, nhh, -cam.NearPlane);
            Vector3 nTL = new Vector3(-nwh, nhh, -cam.NearPlane);
            Vector3 nBR = new Vector3(nwh, -nhh, -cam.NearPlane);
            Vector3 nBL = new Vector3(-nwh, -nhh, -cam.NearPlane);

            float farDist = cam.FarPlane;
            float farHeight = 2.0f * farDist * (float)Math.Tan(fovRad * 0.5f);
            float farWidth = farHeight * cam.AspectRatio;
            float fhh = farHeight * 0.5f;
            float fwh = farWidth * 0.5f;

            Vector3 fTR = new Vector3(fwh, fhh, -farDist);
            Vector3 fTL = new Vector3(-fwh, fhh, -farDist);
            Vector3 fBR = new Vector3(fwh, -fhh, -farDist);
            Vector3 fBL = new Vector3(-fwh, -fhh, -farDist);

            float thickness = 0.02f;
            Vector4 color = new Vector4(0.2f, 0.8f, 0.2f, 1.0f); // Green for frustum
            Vector4 dirColor = new Vector4(0.2f, 0.6f, 1.0f, 1.0f); // Cyan/Blue for direction

            // Near rectangle
            AddLine(vertices, indices, nTR, nTL, thickness, color);
            AddLine(vertices, indices, nTL, nBL, thickness, color);
            AddLine(vertices, indices, nBL, nBR, thickness, color);
            AddLine(vertices, indices, nBR, nTR, thickness, color);

            // Far rectangle
            AddLine(vertices, indices, fTR, fTL, thickness, color);
            AddLine(vertices, indices, fTL, fBL, thickness, color);
            AddLine(vertices, indices, fBL, fBR, thickness, color);
            AddLine(vertices, indices, fBR, fTR, thickness, color);

            // Sides
            AddLine(vertices, indices, nTR, fTR, thickness, color);
            AddLine(vertices, indices, nTL, fTL, thickness, color);
            AddLine(vertices, indices, nBR, fBR, thickness, color);
            AddLine(vertices, indices, nBL, fBL, thickness, color);

            // Apex to near plane
            AddLine(vertices, indices, Vector3.Zero, nTR, thickness, color);
            AddLine(vertices, indices, Vector3.Zero, nTL, thickness, color);
            AddLine(vertices, indices, Vector3.Zero, nBR, thickness, color);
            AddLine(vertices, indices, Vector3.Zero, nBL, thickness, color);

            // Direction vector
            Vector3 dirEnd = new Vector3(0, 0, -cam.NearPlane - 2.0f);
            AddLine(vertices, indices, Vector3.Zero, dirEnd, thickness * 2.0f, dirColor);

            return new Mesh(vertices.ToArray(), indices.ToArray());
        }

        private static void AddLine(List<Vertex> vertices, List<uint> indices, Vector3 start, Vector3 end, float thickness, Vector4 color)
        {
            Vector3 dir = end - start;
            float length = dir.Length;
            if (length < 0.0001f) return;

            Vector3 u = Vector3.Cross(dir, Vector3.UnitY);
            if (u.LengthSquared < 0.0001f)
            {
                u = Vector3.Cross(dir, Vector3.UnitX);
            }
            u.Normalize();
            Vector3 v = Vector3.Cross(dir, u);
            v.Normalize();

            float halfThick = thickness * 0.5f;
            Vector3 offsetU = u * halfThick;
            Vector3 offsetV = v * halfThick;

            uint baseIndex = (uint)vertices.Count;

            vertices.Add(new Vertex(start - offsetU - offsetV, Vector3.UnitY, Vector2.Zero, Vector3.UnitX, color));
            vertices.Add(new Vertex(start + offsetU - offsetV, Vector3.UnitY, Vector2.Zero, Vector3.UnitX, color));
            vertices.Add(new Vertex(start + offsetU + offsetV, Vector3.UnitY, Vector2.Zero, Vector3.UnitX, color));
            vertices.Add(new Vertex(start - offsetU + offsetV, Vector3.UnitY, Vector2.Zero, Vector3.UnitX, color));

            vertices.Add(new Vertex(end - offsetU - offsetV, Vector3.UnitY, Vector2.Zero, Vector3.UnitX, color));
            vertices.Add(new Vertex(end + offsetU - offsetV, Vector3.UnitY, Vector2.Zero, Vector3.UnitX, color));
            vertices.Add(new Vertex(end + offsetU + offsetV, Vector3.UnitY, Vector2.Zero, Vector3.UnitX, color));
            vertices.Add(new Vertex(end - offsetU + offsetV, Vector3.UnitY, Vector2.Zero, Vector3.UnitX, color));

            uint[] boxIndices = new uint[]
            {
                0, 1, 2, 2, 3, 0, // Front
                4, 5, 6, 6, 7, 4, // Back
                3, 2, 6, 6, 5, 3, // Top
                0, 4, 7, 7, 1, 0, // Bottom
                1, 7, 6, 6, 2, 1, // Right
                4, 0, 3, 3, 5, 4  // Left
            };

            foreach (var idx in boxIndices)
            {
                indices.Add(baseIndex + idx);
            }
        }

        public override void OnMouseDown(MouseButton button)
        {
            base.OnMouseDown(button);
            // Match IRaycastViewport: scene clicks commit/deactivate property text fields.
            // (Non-focusable clicks also clear focus in UIControl.ProcessInput.)
            if (OwnerUI != null) GameUI.FocusedControl = null;
            if (ProjectInfo.CurrentRunMode == RunMode.Playing) return;

            if (button == MouseButton.Middle)
            {
                if (TryGetViewportMouse(out _, out _))
                    _middlePanActive = true;
                return;
            }

            if (button == MouseButton.Right)
            {
                bool ctrlHeld = GameInput.IsKeyDown(Keys.LeftControl) || GameInput.IsKeyDown(Keys.RightControl);
                _rmbDownScreen = GameInput.ScreenMousePosition;
                _rmbDragAccum = 0f;
                _rmbHoldTime = 0f;
                // IVerticalMenu.Open expects OwnerUI-local coords (see IGenericTreeView OnRightClick).
                _rmbMenuUiPos = OwnerUI != null ? OwnerUI.LocalMousePosition : GameInput.MousePosition;
                _rmbLookArmed = false;
                _rmbPickNode = null;
                _rmbHitWorld = null;

                // Ctrl+RMB = orbit; do not arm the context menu.
                // Pick on release when the gesture stays a click. A bridge raycast on
                // press stalled the first pixels of a look.
                if (!ctrlHeld && TryGetViewportMouse(out _, out _))
                {
                    _rmbContextPending = true;
                    _rmbPickNode = null;
                    _rmbHitWorld = null;
                }
                else
                {
                    _rmbContextPending = false;
                    if (ctrlHeld)
                        _rmbLookArmed = true;
                }
                return;
            }

            // Arm on press; menu opens on mouse-up so ProcessActiveContextMenu
            // does not flash-dismiss the same left-click as an "outside" click.
            if (button == MouseButton.Left && _renderDropdown != null && _renderDropdown.TryPress())
                return;

            if (button == MouseButton.Left && ShowToolOverlay && _toolOverlay != null && _toolOverlay.TryPress())
                return;

            if (button == MouseButton.Left && _selectionStrip.IsInteractable && _selectionStrip.TryClick(this))
                return;

            if (button == MouseButton.Left && EditorGlobals.CurrentEditorMode == EditorMode.SceneDraw)
            {
                if (EditorCamera != null && TryGetViewportMouse(out _, out _))
                {
                    _isSceneDrawing = true;
                    SceneNotes.BeginStroke();
                    SampleSceneDrawAtMouse();
                }
                return;
            }

            // ── Mesh Edit Mode ─────────────────────────────────────────────────
            if (button == MouseButton.Left && EditorGlobals.CurrentEditorMode == EditorMode.MeshEdit)
            {
                if (EditorCamera != null && TryGetViewportMouse(out Vector2 localMouse, out Vector2 vpSize))
                {
                    EditorCamera.ApplyToRenderer();
                    if (EditorGlobals.CurrentGizmo != null)
                    {
                        if (EditorGlobals.CurrentGizmo.OnMouseDown(button, localMouse, EditorCamera, vpSize))
                            return;
                        if (EditorGlobals.CurrentGizmo.BlocksScenePick(localMouse, EditorCamera, vpSize))
                            return;
                    }

                    MeshEditPicker.TryPick(localMouse.X, localMouse.Y, EditorCamera, vpSize, additive: IsShiftHeld());
                }
                return;
            }

            // ── Decal painter mode ─────────────────────────────────────────────
            if (button == MouseButton.Left && EditorGlobals.CurrentEditorMode == EditorMode.DecalPainter)
            {
                PaintDecalAtMouse();
                return;
            }

            // ── Terrain editing mode ───────────────────────────────────────────
            if (button == MouseButton.Left && EditorGlobals.CurrentEditorMode == EditorMode.Terrain)
            {
                var terrain = EditorGlobals.ActiveTerrain;
                if (terrain != null && EditorCamera != null)
                {
                    _isBrushPainting = true;
                    ApplyTerrainBrushAtMouse(terrain);
                }
                return;
            }

            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] OnMouseDown: button={button}, OwnerUI={(OwnerUI != null ? "Not Null" : "Null")}, CurrentGraph={(EditorGlobals.CurrentGraph != null ? "Not Null" : "Null")}, Camera={(EditorCamera != null ? "Not Null" : "Null")}");

            if (button == MouseButton.Left && OwnerUI != null)
            {
                if (EditorGlobals.CurrentGraph != null && EditorCamera != null)
                {
                    // Compute viewport size and title height offset
                    Vector2 viewportSize = Size;
                    float titleHeight = 0;
                    if (ShowTitleBar && !IsTabbed && !IsDockedGuest)
                    {
                        titleHeight = TitleBarHeight;
                        viewportSize.Y -= TitleBarHeight;
                    }

                    // Find viewport-relative local coordinates from UI framework
                    float localMouseX = LocalMouseHit.X;
                    float localMouseY = LocalMouseHit.Y - titleHeight;
                    global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] Click coords: X={localMouseX}, Y={localMouseY}, Viewport={viewportSize}, TitleHeight={titleHeight}, LocalMouseHit={LocalMouseHit}");

                    // Only pick if inside the actual 3D viewport bounds
                    if (localMouseX >= 0 && localMouseX <= viewportSize.X && localMouseY >= 0 && localMouseY <= viewportSize.Y)
                    {
                        global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] Inside bounds check passed. Executing raycast...");
                        EditorCamera.ApplyToRenderer();

                        var activeCam = GetActiveCamera();
                        Vector2 viewportMouse = new Vector2(localMouseX, localMouseY);

                        // 1. Collision-box face resize handles (do not steal from TRS unless hit).
                        if (CollisionBoxResizeHandles.OnMouseDown(button, viewportMouse, EditorCamera, viewportSize))
                        {
                            return;
                        }

                        if (CollisionBoxResizeHandles.BlocksScenePick(viewportMouse, EditorCamera, viewportSize))
                        {
                            return;
                        }

                        // 2. TRS gizmo handles beat collision wires so axis/plane grips stay draggable.
                        if (EditorGlobals.CurrentGizmo != null
                            && EditorGlobals.CurrentGizmo.OnMouseDown(button, viewportMouse, EditorCamera, viewportSize))
                        {
                            return;
                        }

                        if (EditorGlobals.CurrentGizmo != null
                            && EditorGlobals.CurrentGizmo.BlocksScenePick(viewportMouse, EditorCamera, viewportSize))
                        {
                            return;
                        }

                        // 3. Collision-box outline edges — after gizmos, before meshes.
                        if (TryPickCollisionBoxEdge(viewportMouse, EditorCamera, viewportSize, out CollisionBoxNode? edgeBox)
                            && edgeBox != null)
                        {
                            EditorGlobals.SetSelection(edgeBox, edgeBox, pinPropertyTarget: false);
                            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] Picked Collision Box edge: {edgeBox.Name}");
                            return;
                        }

                        GraphNode? iconTarget = activeCam != null
                            ? FindIconHoverTarget(localMouseX, localMouseY, activeCam, viewportSize)
                            : null;

                        // 4. Light / camera billboard icons beat meshes underneath (unless a gizmo handle was hit above).
                        if (iconTarget != null)
                        {
                            CommitIconSelection(iconTarget);
                            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] Selected {iconTarget.Name} via 2D Icon click");
                            return;
                        }

                        // 5. 3D mesh pick for scene nodes (no icon overlap).
                        var sceneHit = EditorGlobals.CurrentGraph.MousePick(localMouseX, localMouseY, EditorCamera, viewportSize, onlyGizmos: false);
                        if (sceneHit.Hit && IsUnselectableBackground(sceneHit.HitNode))
                            sceneHit = RayCastHit.Miss;
                        if (sceneHit.Hit && sceneHit.HitNode != null)
                        {
                            if (IsGizmoPickNode(sceneHit.HitNode))
                                return;

                            if (sceneHit.HitNode.Name == "Editor Camera")
                            {
                                EditorGlobals.ClearSelection();
                                global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[SceneView] Clicked Editor Camera, deselecting.");
                                return;
                            }

                            if (!IsLightOrCameraNode(sceneHit.HitNode))
                            {
                                ApplySelectionFromSceneHit(sceneHit);
                                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] Picked Object: {sceneHit.HitNode.Name}");
                                return;
                            }
                        }

                        // 6. Fallback: full OBB volume pick when clicking inside the box silhouette.
                        if (TryPickCollisionBox(localMouseX, localMouseY, EditorCamera, viewportSize, out CollisionBoxNode? boxHit)
                            && boxHit != null)
                        {
                            EditorGlobals.SetSelection(boxHit, boxHit, pinPropertyTarget: false);
                            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] Picked Collision Box: {boxHit.Name}");
                            return;
                        }

                        if (activeCam != null && TryCommitLightCameraGizmoClick(localMouseX, localMouseY, activeCam, viewportSize))
                            return;

                        if (!sceneHit.Hit || sceneHit.HitNode == null)
                        {
                            if (!IsShiftHeld())
                            {
                                EditorGlobals.ClearSelection();
                                global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[SceneView] Clicked empty space, deselecting.");
                            }
                        }
                    }
                }
            }
        }

        public override void OnDoubleClick(MouseButton button)
        {
            base.OnDoubleClick(button);
            if (button != MouseButton.Left)
                return;
            if (ProjectInfo.CurrentRunMode == RunMode.Playing)
                return;
            if (EditorGlobals.CurrentEditorMode == EditorMode.Terrain)
                return;
            if (EditorGlobals.CurrentEditorMode == EditorMode.SceneDraw)
                return;
            if (EditorGlobals.CurrentEditorMode == EditorMode.DecalPainter)
                return;
            if (EditorGlobals.CurrentEditorMode == EditorMode.MeshEdit)
                return;
            if (EditorGlobals.CurrentGraph == null || EditorCamera == null)
                return;

            if (!TryGetViewportMouse(out Vector2 localMouse, out Vector2 viewportSize))
                return;

            EditorCamera.ApplyToRenderer();
            var activeCam = GetActiveCamera();
            GraphNode? iconTarget = activeCam != null
                ? FindIconHoverTarget(localMouse.X, localMouse.Y, activeCam, viewportSize)
                : null;
            if (iconTarget != null)
            {
                CommitIconSelection(iconTarget);
                GlobalWindows.Properties?.ForceRefresh();
                FrameOnNode(iconTarget);
                return;
            }

            var sceneHit = EditorGlobals.CurrentGraph.MousePick(
                localMouse.X, localMouse.Y, EditorCamera, viewportSize, onlyGizmos: false);
            if (sceneHit.Hit && IsUnselectableBackground(sceneHit.HitNode))
                sceneHit = RayCastHit.Miss;
            if (!sceneHit.Hit || sceneHit.HitNode == null)
                return;
            if (IsGizmoPickNode(sceneHit.HitNode))
                return;
            if (sceneHit.HitNode.Name == "Editor Camera")
                return;

            ApplySelectionFromSceneHit(sceneHit);
            GlobalWindows.Properties?.ForceRefresh();
            FrameOnNode(sceneHit.HitNode);
        }

        public override void OnMouseMove(Vector2 position)
        {
            base.OnMouseMove(position);

            // ── Scene Draw: connected red stroke while LMB is held ─────────────
            if (EditorGlobals.CurrentEditorMode == EditorMode.SceneDraw)
            {
                if (_isSceneDrawing && GameInput.IsButtonDown((int)MouseButton.Left))
                    SampleSceneDrawAtMouse();
                return;
            }

            if (EditorGlobals.CurrentEditorMode == EditorMode.DecalPainter)
            {
                UpdateDecalBrushPreview();
                return;
            }

            // ── Terrain mode: keep brush gizmo centred on mouse ────────────────
            if (EditorGlobals.CurrentEditorMode == EditorMode.Terrain)
            {
                var terrain = EditorGlobals.ActiveTerrain;
                if (terrain != null && EditorCamera != null)
                {
                    Vector3 hit = GetTerrainMouseHit(terrain);
                    if (_terrainBrushGizmo != null)
                        _terrainBrushGizmo.Center = hit;

                    if (_isBrushPainting && GameInput.IsButtonDown((int)MouseButton.Left))
                        ApplyTerrainBrushAtMouse(terrain);
                }
                return;
            }

            if (CollisionBoxResizeHandles.IsDragging && EditorCamera != null
                && GameInput.IsButtonDown((int)MouseButton.Left)
                && TryGetViewportMouse(out Vector2 boxMouse, out Vector2 boxVp))
            {
                CollisionBoxResizeHandles.OnMouseMove(boxMouse, EditorCamera, boxVp);
            }
            else if (EditorGlobals.CurrentGizmo != null && EditorCamera != null)
            {
                var gizmo = EditorGlobals.CurrentGizmo;
                // Drag / orbit capture is driven from OnUpdate so it keeps working off-viewport.
                // Here only handle hover feedback while not dragging.
                if (!gizmo.IsDragging && GameInput.IsButtonDown((int)MouseButton.Left)
                    && TryGetViewportMouse(out Vector2 localMouse, out Vector2 viewportSize))
                {
                    Vector2 delta = GameInput.TrueMouseDelta;
                    gizmo.OnMouseMove(localMouse, delta, EditorCamera, viewportSize);
                }
            }
        }

        /// <summary>
        /// Gizmo axis drag and Ctrl+RMB orbit: keep receiving motion outside the SceneView,
        /// and wrap the OS cursor at monitor edges without applying the teleport as input.
        /// </summary>
        private void UpdateCapturedPointerInteractions(float dt)
        {
            bool boxResizeDragging = CollisionBoxResizeHandles.IsDragging
                && GameInput.IsButtonDown((int)MouseButton.Left);

            bool gizmoDragging = EditorGlobals.CurrentGizmo != null
                && EditorGlobals.CurrentGizmo.IsDragging
                && GameInput.IsButtonDown((int)MouseButton.Left);

            bool wantOrbit = EditorCameraNode != null
                && ProjectInfo.CurrentRunMode != RunMode.Playing
                && !_middlePanActive
                && _cameraOverload == null
                && GameInput.IsKeyDown(Keys.LeftControl)
                && GameInput.IsButtonDown((int)MouseButton.Right)
                && EditorGlobals.SelectedNode != null;

            if (!gizmoDragging && !boxResizeDragging && !wantOrbit)
            {
                // LMB released outside the view — still commit an in-flight gizmo drag.
                if (CollisionBoxResizeHandles.IsDragging
                    && !GameInput.IsButtonDown((int)MouseButton.Left))
                {
                    CollisionBoxResizeHandles.OnMouseUp(MouseButton.Left);
                }
                if (EditorGlobals.CurrentGizmo != null
                    && EditorGlobals.CurrentGizmo.IsDragging
                    && !GameInput.IsButtonDown((int)MouseButton.Left))
                {
                    EditorGlobals.CurrentGizmo.OnMouseUp(MouseButton.Left);
                }

                EndPointerCapture();
                _gizmoDragPausedOutside = false;
                return;
            }

            Vector2 screenDelta = BeginOrSamplePointerCapture(out _);

            if (wantOrbit && EditorGlobals.SelectedNode != null)
                UpdateSelectionOrbitCamera(EditorGlobals.SelectedNode, dt, screenDelta);

            if ((gizmoDragging || boxResizeDragging) && EditorCamera != null)
            {
                GetViewportMetrics(out Vector2 viewportSize, out _);
                if (!_captureVirtualMouseValid)
                {
                    if (TryGetViewportMouse(out Vector2 localMouse, out _))
                        _captureVirtualMouse = localMouse;
                    else
                        _captureVirtualMouse = viewportSize * 0.5f;
                    _captureVirtualMouseValid = true;
                }

                // Only accumulate real motion — wrap teleports never enter screenDelta.
                _captureVirtualMouse += screenDelta;

                float prevClamp = GizmoDragMath.RayNdcClamp;
                GizmoDragMath.RayNdcClamp = CaptureRayNdcClamp;
                try
                {
                    // Soft-recenter when the virtual cursor is far outside so translate rays stay stable.
                    if (IsVirtualMouseFarOutside(viewportSize, _captureVirtualMouse))
                    {
                        Vector2 recentered = ClampToViewport(viewportSize, _captureVirtualMouse);
                        if (boxResizeDragging)
                            CollisionBoxResizeHandles.ReanchorDrag(recentered, EditorCamera, viewportSize);
                        else
                            EditorGlobals.CurrentGizmo?.ReanchorDrag(recentered, EditorCamera, viewportSize);
                        _captureVirtualMouse = recentered;
                    }

                    if (boxResizeDragging)
                        CollisionBoxResizeHandles.OnMouseMove(_captureVirtualMouse, EditorCamera, viewportSize);
                    else
                        EditorGlobals.CurrentGizmo?.OnMouseMove(
                            _captureVirtualMouse, screenDelta, EditorCamera, viewportSize);
                }
                finally
                {
                    GizmoDragMath.RayNdcClamp = prevClamp;
                }
            }
        }

        private Vector2 BeginOrSamplePointerCapture(out bool wrapped)
        {
            Vector2 screen = UiCoordinates.GetCursorScreenPosition();
            Vector2 delta;
            if (_captureMouseActive)
                delta = screen - _captureLastScreenPos;
            else
            {
                _captureMouseActive = true;
                delta = GameInput.TrueMouseDelta;
            }

            _captureLastScreenPos = screen;
            wrapped = UiCoordinates.TryWrapCursorAtMonitorEdges(delta);
            if (wrapped)
            {
                // Discard the teleport; keep tracking from the post-wrap position.
                // Real movement in `delta` still applies — only the SetCursorPos jump is ignored.
                _captureLastScreenPos = UiCoordinates.GetCursorScreenPosition();
            }

            return delta;
        }

        private void EndPointerCapture()
        {
            _captureMouseActive = false;
            _captureVirtualMouseValid = false;
            GizmoDragMath.RayNdcClamp = 1.05f;
        }

        private void GetViewportMetrics(out Vector2 viewportSize, out float titleHeight)
        {
            viewportSize = Size;
            titleHeight = 0f;
            if (ShowTitleBar && !IsTabbed && !IsDockedGuest)
            {
                titleHeight = TitleBarHeight;
                viewportSize.Y -= TitleBarHeight;
            }
        }

        private static Vector2 ClampToViewport(Vector2 viewportSize, Vector2 mouse)
        {
            return new Vector2(
                Math.Clamp(mouse.X, 0f, Math.Max(viewportSize.X, 1f)),
                Math.Clamp(mouse.Y, 0f, Math.Max(viewportSize.Y, 1f)));
        }

        private static bool IsVirtualMouseFarOutside(Vector2 viewportSize, Vector2 mouse)
        {
            float slackX = Math.Max(viewportSize.X, 1f);
            float slackY = Math.Max(viewportSize.Y, 1f);
            return mouse.X < -slackX || mouse.X > viewportSize.X + slackX
                || mouse.Y < -slackY || mouse.Y > viewportSize.Y + slackY;
        }

        /// <summary>
        /// Viewport-local mouse (title bar excluded). False when the cursor is outside the 3D view.
        /// </summary>
        private bool TryGetViewportMouse(out Vector2 localMouse, out Vector2 viewportSize)
        {
            viewportSize = Size;
            float titleHeight = 0;
            if (ShowTitleBar && !IsTabbed && !IsDockedGuest)
            {
                titleHeight = TitleBarHeight;
                viewportSize.Y -= TitleBarHeight;
            }

            float localMouseX = LocalMouseHit.X;
            float localMouseY = LocalMouseHit.Y - titleHeight;
            localMouse = new Vector2(localMouseX, localMouseY);

            return localMouseX >= 0f && localMouseX <= viewportSize.X
                && localMouseY >= 0f && localMouseY <= viewportSize.Y
                && viewportSize.X > 1f && viewportSize.Y > 1f;
        }

        public override bool OnMouseWheel(Vector2 offset)
        {
            if (ProjectInfo.CurrentRunMode == RunMode.Playing
                || EditorCameraNode == null
                || MathF.Abs(offset.Y) < 1e-6f
                || !TryGetViewportMouse(out _, out _))
                return false;

            if (_cameraOverload != null)
            {
                bool handled = false;
                try { handled = _cameraOverload.OnMouseWheel(offset.Y); }
                catch (Exception ex) { Console.WriteLine($"[CameraOverload] OnMouseWheel failed: {ex.Message}"); }
                if (handled)
                {
                    ApplyCameraOverloadPose(_cameraOverload);
                    _editorCamNavigating = true;
                    Vivid3D.Draw.GameRenderer.EditorViewportNavigating = true;
                }
                return handled;
            }

            float step = WheelDollyUnits * GetEditorCameraSpeedScale();
            EditorCameraNode.Move(new Vector3(0f, 0f, -offset.Y * step), TransformSpace.Local);
            // Same commit as WASD / pan / look. Wheel runs in ProcessInput after OnUpdate,
            // so without this WorldMatrix stays stale until the next Render's
            // UpdateAnimationMatrices — clipmap OriginD/scroll then sample the old pose
            // against a new view and paint black depth slabs.
            CommitEditorCameraPose();
            _editorCamNavigating = true;
            Vivid3D.Draw.GameRenderer.EditorViewportNavigating = true;
            CancelOrbitCamera();
            CancelFrameCameraAnimation();
            return true;
        }

        /// <summary>
        /// Once per window poll, before the UI walk. The cursor is pinned to the spot
        /// where the look started, so rotation never hits a screen edge. The camera
        /// gets the travel away from that spot; the warp back is not a second delta.
        /// </summary>
        private void TickEditorLook()
        {
            bool playing = ProjectInfo.CurrentRunMode == RunMode.Playing;
            if (playing || EditorCameraNode == null || _cameraOverload != null)
            {
                EndEditorLook();
                return;
            }

            bool rmb =GameInput.IsButtonDown((int)MouseButton.Right);
            bool ctrl = GameInput.IsKeyDown(Keys.LeftControl) || GameInput.IsKeyDown(Keys.RightControl);
            bool pan = _middlePanActive && GameInput.IsButtonDown((int)MouseButton.Middle);
            bool orbit = ctrl && rmb && EditorGlobals.SelectedNode != null && !pan;
            bool always = EditorGlobals.CameraMode == CameraMode.AlwaysRotate;
            if (always && GameInput.IsKeyPressed(Keys.Escape))
                _alwaysRotateSuspended = true;
            if (always && _alwaysRotateSuspended && !IsPointerOverSceneView())
                _alwaysRotateSuspended = false;
            if (!always)
                _alwaysRotateSuspended = false;

            bool freeLook = rmb && (_rmbContextPending || _rmbLookArmed) && !orbit && !pan;
            bool alwaysLook = always && !_alwaysRotateSuspended && !orbit && !pan
                && (_lookCursorLocked || IsPointerOverSceneView());
            bool looking = freeLook || alwaysLook;
            _editorRmbLooking = looking;
            Vivid3D.Draw.GameRenderer.EditorCameraLooking = looking;
            if (!looking)
            {
                EndEditorLook();
                return;
            }

            // Do not grab. Grabbed mode reports MouseState.Delta, which is often 0 here.
            GameInput.EditorLookCursorGrabbed = false;
            GameInput.EditorLookCursorHidden = true;
            GameInput.SyncHostCursor(OwnerUI?.Host ?? GameManager.StateHost);
            CancelFrameCameraAnimation();
            _lookDeltaThisFrame = ConsumePinnedLookDelta();
            ApplyEditorLookDelta(EditorCameraNode, _lookDeltaThisFrame);
            CommitEditorCameraPose();
        }

        private void EndEditorLook()
        {
            _lookCursorLocked = false;
            _lookDeltaThisFrame = Vector2.Zero;
            _editorRmbLooking = false;
            Vivid3D.Draw.GameRenderer.EditorCameraLooking = false;
            GameInput.EditorLookCursorGrabbed = false;
            GameInput.EditorLookCursorHidden = false;
        }

        private bool IsPointerOverSceneView()
        {
            Vector2 origin = GetAbsolutePosition();
            float x = GameInput.MouseX;
            float y = GameInput.MouseY;
            return x >= origin.X && y >= origin.Y
                && x <= origin.X + Size.X && y <= origin.Y + Size.Y
                && Size.X > 1f && Size.Y > 1f;
        }

        /// <summary>
        /// Pixel travel since the cursor was pinned. The cursor is put back on that spot
        /// so a turn can continue past the monitor edge. The put-back is not motion.
        /// </summary>
        private Vector2 ConsumePinnedLookDelta()
        {
            Vector2 now = UiCoordinates.GetCursorScreenPosition();
            if (!_lookCursorLocked)
            {
                _lookLockScreen = now;
                _lookCursorLocked = true;
                return Vector2.Zero;
            }

            Vector2 delta = now - _lookLockScreen;
            if (MathF.Abs(delta.X) >= 1f || MathF.Abs(delta.Y) >= 1f)
                UiCoordinates.SetCursorScreenPosition(_lookLockScreen);
            return delta;
        }

        /// <summary>Same gain as FPSController.LookSensitivity. One delta, applied once.</summary>
        private void ApplyEditorLookDelta(GraphNode camNode, Vector2 delta)
        {
            if (delta.X == 0f && delta.Y == 0f)
                return;

            const float lookSensitivity = 0.0025f;
            _cameraYaw -= delta.X * lookSensitivity;
            _cameraPitch -= delta.Y * lookSensitivity;
            _cameraPitch = MathHelper.Clamp(_cameraPitch, -MathHelper.PiOver2 + 0.1f, MathHelper.PiOver2 - 0.1f);
            camNode.LocalRotation = Matrix4.CreateRotationX(_cameraPitch) * Matrix4.CreateRotationY(_cameraYaw);
        }

        /// <summary>StarsBG (and everything under it) is background: clicking it behaves like clicking empty space.</summary>
        private static bool IsUnselectableBackground(GraphNode? node)
        {
            // StarsBG is an RL *component* on a plain node (its quads are transient children of that node),
            // but also accept an RlGameNode script of the same class.
            for (var n = node; n != null; n = n.Parent as GraphNode)
            {
                if (n is RlGameNode rl && string.Equals(rl.ClassName, "StarsBG", StringComparison.Ordinal))
                    return true;
                foreach (var comp in n.Components)
                    if (comp is RlGameComponent rc && string.Equals(rc.ClassName, "StarsBG", StringComparison.Ordinal))
                        return true;
            }
            return false;
        }

        private CameraOverload? _cameraOverload;
        // Mirrored into SceneSerializer so saving writes the camera's own FOV / far plane, not the overload's.
        private float? _fovBeforeOverload
        {
            get => Vivid3D.Core.SceneSerializer.EditorCameraFovBeforeOverload;
            set => Vivid3D.Core.SceneSerializer.EditorCameraFovBeforeOverload = value;
        }
        private float? _farBeforeOverload
        {
            get => Vivid3D.Core.SceneSerializer.EditorCameraFarBeforeOverload;
            set => Vivid3D.Core.SceneSerializer.EditorCameraFarBeforeOverload = value;
        }

        /// <summary>Active project camera overload, or null for the natural editor camera.</summary>
        public CameraOverload? ActiveCameraOverload => _cameraOverload;

        /// <summary>Switch the editor camera to <paramref name="overload"/>, or back to Normal with null.</summary>
        public void SetCameraOverload(CameraOverload? overload)
        {
            if (ReferenceEquals(_cameraOverload, overload))
                return;

            Vivid3D.Core.SceneSerializer.CurrentEditorCameraOverload = overload?.GetType().FullName;
            var old = _cameraOverload;
            _cameraOverload = null;
            // Leaving an overload: the camera stays exactly where the overload left it (position + look).
            if (old != null && EditorCameraNode != null)
                ApplyCameraOverloadPose(old);
            if (old != null)
            {
                try { old.OnDeactivate(); }
                catch (Exception ex) { Console.WriteLine($"[CameraOverload] {old.GetType().Name}.OnDeactivate failed: {ex.Message}"); }
            }

            if (old?.FieldOfView != null && EditorCamera != null && _fovBeforeOverload.HasValue)
                EditorCamera.FieldOfView = _fovBeforeOverload.Value;
            _fovBeforeOverload = null;
            // Keep the overload's render distance (never shrink below it): the camera may be far from the scene, and
            // restoring a shorter far plane clipped the whole scene away when switching back to Normal.
            if (old?.FarPlane != null && EditorCamera != null)
                EditorCamera.FarPlane = MathF.Max(_farBeforeOverload ?? 0f, old.FarPlane.Value);
            _farBeforeOverload = null;

            EndEditorLook();
            CancelOrbitCamera();
            CancelFrameCameraAnimation();
            _middlePanActive = false;
            _rmbLookArmed = false;

            if (overload == null || EditorCameraNode == null)
                return;

            _cameraOverload = overload;
            if (overload.FieldOfView != null && EditorCamera != null)
            {
                _fovBeforeOverload = EditorCamera.FieldOfView;
                EditorCamera.FieldOfView = overload.FieldOfView.Value;
            }
            if (overload.FarPlane != null && EditorCamera != null)
            {
                _farBeforeOverload = EditorCamera.FarPlane;
                EditorCamera.FarPlane = overload.FarPlane.Value;
            }
            overload.Position = EditorCameraNode.LocalPosition;
            overload.Yaw = _cameraYaw;
            overload.Pitch = _cameraPitch;
            try { overload.OnActivate(); }
            catch (Exception ex)
            {
                Console.WriteLine($"[CameraOverload] {overload.GetType().Name}.OnActivate failed: {ex.Message}");
                _cameraOverload = null;
                return;
            }
            ApplyCameraOverloadPose(overload);
        }

        private void ApplyCameraOverloadPose(CameraOverload overload)
        {
            if (EditorCameraNode == null)
                return;
            _cameraYaw = overload.Yaw;
            _cameraPitch = overload.Pitch;
            EditorCameraNode.LocalPosition = overload.Position;
            EditorCameraNode.LocalRotation = Matrix4.CreateRotationX(_cameraPitch) * Matrix4.CreateRotationY(_cameraYaw);
            CommitEditorCameraPose();
        }

        private void UpdateCameraOverload(float dt)
        {
            var overload = _cameraOverload;
            var camNode = EditorCameraNode;
            if (overload == null || camNode == null)
                return;

            CancelOrbitCamera();
            CancelFrameCameraAnimation();

            // Keep the overload's FOV even if a scene load reset the camera settings.
            if (overload.FieldOfView is float fov && EditorCamera != null && EditorCamera.FieldOfView != fov)
            {
                _fovBeforeOverload ??= EditorCamera.FieldOfView;
                EditorCamera.FieldOfView = fov;
            }

            if (overload.FarPlane is float far && EditorCamera != null && EditorCamera.FarPlane != far)
            {
                _farBeforeOverload ??= EditorCamera.FarPlane;
                EditorCamera.FarPlane = far;
            }

            // Re-read the real pose first so scene loads / play-stop restores are respected.
            overload.Position = camNode.LocalPosition;
            overload.Yaw = _cameraYaw;
            overload.Pitch = _cameraPitch;
            Vector3 before = overload.Position;
            float yawBefore = overload.Yaw, pitchBefore = overload.Pitch;

            bool ctrl = GameInput.IsKeyDown(Keys.LeftControl) || GameInput.IsKeyDown(Keys.RightControl);
            bool inputEnabled = !GameUI.FocusedControlIsTextInput() && !ctrl;
            try
            {
                overload.OnUpdate(dt, inputEnabled);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CameraOverload] {overload.GetType().Name}.OnUpdate failed: {ex.Message}");
                SetCameraOverload(null);
                return;
            }

            bool moved = overload.Position != before || overload.Yaw != yawBefore || overload.Pitch != pitchBefore;
            if (moved)
                ApplyCameraOverloadPose(overload);
            _editorCamNavigating = moved;
            _editorRmbLooking = false;
        }

        private void CommitEditorCameraPose()
        {
            if (EditorCameraNode == null)
                return;
            EditorCameraNode.UpdateWorldTransform(
                EditorCameraNode.Parent is GraphNode p ? p.WorldMatrix : Matrix4.Identity);
        }

        /// <summary>Fold cursor motion since <see cref="OnUpdate"/> into the pose this present will draw.</summary>
        private void LatchEditorLookBeforePresent()
        {
            if (EditorCameraNode == null || ProjectInfo.CurrentRunMode == RunMode.Playing || _cameraOverload != null)
                return;

            bool rmb = GameInput.IsButtonDown((int)MouseButton.Right);
            bool ctrl = GameInput.IsKeyDown(Keys.LeftControl) || GameInput.IsKeyDown(Keys.RightControl);
            bool pan = _middlePanActive && GameInput.IsButtonDown((int)MouseButton.Middle);
            if (rmb && ctrl && EditorGlobals.SelectedNode != null && !pan)
            {
                UpdateCapturedPointerInteractions(0f);
                CommitEditorCameraPose();
                return;
            }

            if (_editorRmbLooking)
            {
                ApplyEditorLookDelta(EditorCameraNode, ConsumePinnedLookDelta());
                CommitEditorCameraPose();
            }
        }

        private static float GetEditorCameraSpeedScale()
        {
            float user = EditorSettings.Current.CameraSpeed;
            float alt = GameInput.IsKeyDown(Keys.LeftAlt) ? 1f / CameraAltSlowFactor : 1f;
            return user * alt;
        }

        public override void OnMouseUp(MouseButton button)
        {
            base.OnMouseUp(button);
            if (button == MouseButton.Middle)
                _middlePanActive = false;

            if (button == MouseButton.Left && _renderDropdown != null && _renderDropdown.TryRelease())
                return;

            if (button == MouseButton.Left && ShowToolOverlay && _toolOverlay != null && _toolOverlay.TryRelease())
                return;

            if (button == MouseButton.Right)
            {
                bool openMenu = _rmbContextPending && !_rmbLookArmed
                    && ProjectInfo.CurrentRunMode != RunMode.Playing
                    && OwnerUI != null;
                GraphNode? pick = _rmbPickNode;
                Vector3? hitPos = _rmbHitWorld;
                // Prefer live UI-local mouse; fall back to RMB-down sample if input was cleared on up.
                Vector2 menuPos = OwnerUI != null ? OwnerUI.LocalMousePosition : _rmbMenuUiPos;
                if (menuPos.X <= 0f && menuPos.Y <= 0f && (_rmbMenuUiPos.X > 0f || _rmbMenuUiPos.Y > 0f))
                    menuPos = _rmbMenuUiPos;
                _rmbContextPending = false;
                _rmbLookArmed = false;
                _rmbPickNode = null;
                _rmbHitWorld = null;

                if (openMenu)
                {
                    if (TryGetViewportMouse(out Vector2 upMouse, out Vector2 upSize))
                        TryPickContextTarget(upMouse, upSize, out pick, out hitPos);
                    var priorSelection = EditorGlobals.SelectedNodes.ToList();
                    if (pick != null && EditorNodeCommands.CanDeleteNode(pick))
                    {
                        EditorGlobals.SetSelection(pick, pick, pinPropertyTarget: false);
                        GlobalWindows.Properties?.ForceRefresh();
                    }
                    SceneViewContextMenu.Show(OwnerUI!, menuPos, pick, hitPos, this, priorSelection);
                }
                return;
            }

            _isBrushPainting = false;
            if (button == MouseButton.Left && _isSceneDrawing)
            {
                SampleSceneDrawAtMouse();
                SceneNotes.EndStroke();
                _isSceneDrawing = false;
            }
            _gizmoDragPausedOutside = false;
            if (CollisionBoxResizeHandles.IsDragging)
                CollisionBoxResizeHandles.OnMouseUp(button);
            if (EditorGlobals.CurrentGizmo != null)
            {
                EditorGlobals.CurrentGizmo.OnMouseUp(button);
            }
        }

        /// <summary>
        /// Pick the scene node / icon under the cursor for the RMB context menu.
        /// Prefers billboard icons, then mesh hit (skipping gizmos / editor camera).
        /// </summary>
        private void TryPickContextTarget(Vector2 viewportMouse, Vector2 viewportSize, out GraphNode? node, out Vector3? hitWorld)
        {
            node = null;
            hitWorld = null;
            if (EditorGlobals.CurrentGraph == null || EditorCamera == null)
                return;

            EditorCamera.ApplyToRenderer();
            var activeCam = GetActiveCamera();

            if (activeCam != null)
            {
                GraphNode? iconTarget = FindIconHoverTarget(viewportMouse.X, viewportMouse.Y, activeCam, viewportSize);
                if (iconTarget != null && EditorNodeCommands.CanDeleteNode(iconTarget))
                {
                    node = iconTarget;
                    hitWorld = iconTarget.WorldPosition;
                    return;
                }
            }

            var sceneHit = EditorGlobals.CurrentGraph.MousePick(
                viewportMouse.X, viewportMouse.Y, EditorCamera, viewportSize, onlyGizmos: false);
            if (sceneHit.Hit && IsUnselectableBackground(sceneHit.HitNode))
                sceneHit = RayCastHit.Miss;
            if (sceneHit.Hit && sceneHit.HitNode != null
                && !IsGizmoPickNode(sceneHit.HitNode)
                && sceneHit.HitNode.Name != "Editor Camera"
                && !sceneHit.HitNode.Name.StartsWith("Frustum_", StringComparison.Ordinal)
                && EditorNodeCommands.CanDeleteNode(sceneHit.HitNode))
            {
                node = sceneHit.HitNode;
                hitWorld = sceneHit.Position;
                return;
            }

            if (TryPickCollisionBox(viewportMouse.X, viewportMouse.Y, EditorCamera, viewportSize, out CollisionBoxNode? boxHit)
                && boxHit != null && EditorNodeCommands.CanDeleteNode(boxHit))
            {
                node = boxHit;
                hitWorld = boxHit.WorldPosition;
            }
        }

        // ── Scene Draw helpers ───────────────────────────────────────────────

        private void SampleSceneDrawAtMouse()
        {
            if (EditorCamera == null || EditorGlobals.CurrentGraph == null)
                return;
            if (!TryGetViewportMouse(out Vector2 localMouse, out Vector2 viewportSize))
                return;

            EditorCamera.ApplyToRenderer();
            if (!GameGraph.TryScreenToWorldRay(EditorCamera, localMouse, viewportSize, out Vector3 rayOrigin, out Vector3 rayEnd))
                return;

            Vector3 rayDir = rayEnd - rayOrigin;
            if (rayDir.LengthSquared < 1e-12f)
                return;
            rayDir.Normalize();

            Vector3 camPos = EditorCamera.Owner?.WorldPosition ?? rayOrigin;
            Vector3 camForward = EditorCamera.Owner?.Forward ?? -Vector3.UnitZ;
            if (camForward.LengthSquared < 1e-12f)
                camForward = -Vector3.UnitZ;
            camForward.Normalize();

            Vector3 position;
            Vector3 normal;
            bool onSurface = false;

            var hit = EditorGlobals.CurrentGraph.MousePick(
                localMouse.X, localMouse.Y, EditorCamera, viewportSize, onlyGizmos: false);
            if (hit.Hit && hit.HitNode != null
                && !IsGizmoPickNode(hit.HitNode)
                && !IsLightOrCameraNode(hit.HitNode)
                && !hit.HitNode.Name.StartsWith("Frustum_", StringComparison.Ordinal)
                && (hit.Position - camPos).Length < SceneNotes.SurfaceMaxDistance)
            {
                position = hit.Position;
                normal = hit.Normal.LengthSquared > 1e-8f ? hit.Normal : -camForward;
                onSurface = true;
            }
            else
            {
                Vector3 planePoint = camPos + camForward * SceneNotes.CameraPlaneDistance;
                Vector3 planeNormal = -camForward;
                float denom = Vector3.Dot(rayDir, planeNormal);
                if (MathF.Abs(denom) < 1e-6f)
                    return;
                float t = Vector3.Dot(planePoint - rayOrigin, planeNormal) / denom;
                if (t < 0f)
                    return;
                position = rayOrigin + rayDir * t;
                normal = planeNormal;
            }

            if (normal.LengthSquared < 1e-10f)
                normal = -camForward;
            else
                normal.Normalize();

            if (!onSurface && Vector3.Dot(normal, -camForward) < 0f)
                normal = -normal;

            float distance = (position - camPos).Length;
            float halfWidth = SceneNotes.WorldHalfWidth(EditorCamera, distance, viewportSize.Y);
            SceneNotes.AddSample(position, normal, halfWidth);
        }

        // ── Terrain brush helpers ─────────────────────────────────────────────

        private void PaintDecalAtMouse()
        {
            if (EditorGlobals.CurrentGraph == null || EditorCamera == null)
                return;
            if (string.IsNullOrWhiteSpace(EditorGlobals.DecalAlbedoPath))
                return;

            float titleHeight = (ShowTitleBar && !IsTabbed && !IsDockedGuest) ? TitleBarHeight : 0f;
            float mx = LocalMouseHit.X;
            float my = LocalMouseHit.Y - titleHeight;
            Vector2 viewportSize = new Vector2(Size.X, Size.Y - titleHeight);
            if (mx < 0 || my < 0 || mx > viewportSize.X || my > viewportSize.Y)
                return;

            EditorCamera.ApplyToRenderer();

            var ignore = BuildDecalIgnoreList(EditorGlobals.CurrentGraph);
            var centerScreen = new Vector2(mx, my);

            var node = Vivid3D.World.DecalComponent.CreatePaintedDecal(
                EditorGlobals.CurrentGraph,
                EditorCamera,
                viewportSize,
                centerScreen,
                EditorGlobals.DecalAlbedoPath,
                string.IsNullOrWhiteSpace(EditorGlobals.DecalNormalPath) ? null : EditorGlobals.DecalNormalPath,
                EditorGlobals.DecalBrushSize,
                ignore);
            if (node == null)
                return;

            EditorNodeCommands.AddCreatedNode(node);
        }

        private void UpdateDecalBrushPreview()
        {
            if (EditorGlobals.CurrentGraph == null || EditorCamera == null)
            {
                _decalBrushPreview?.Hide(EditorGlobals.CurrentGraph);
                return;
            }
            if (string.IsNullOrWhiteSpace(EditorGlobals.DecalAlbedoPath))
            {
                _decalBrushPreview?.Hide(EditorGlobals.CurrentGraph);
                return;
            }

            float titleHeight = (ShowTitleBar && !IsTabbed && !IsDockedGuest) ? TitleBarHeight : 0f;
            float mx = LocalMouseHit.X;
            float my = LocalMouseHit.Y - titleHeight;
            Vector2 viewportSize = new Vector2(Size.X, Size.Y - titleHeight);
            if (mx < 0 || my < 0 || mx > viewportSize.X || my > viewportSize.Y)
            {
                _decalBrushPreview?.Hide(EditorGlobals.CurrentGraph);
                return;
            }

            var ignore = BuildDecalIgnoreList(EditorGlobals.CurrentGraph);
            _decalBrushPreview ??= new DecalBrushPreview();
            _decalBrushPreview.Update(
                EditorGlobals.CurrentGraph,
                EditorCamera,
                viewportSize,
                new Vector2(mx, my),
                EditorGlobals.DecalAlbedoPath,
                string.IsNullOrWhiteSpace(EditorGlobals.DecalNormalPath) ? null : EditorGlobals.DecalNormalPath,
                EditorGlobals.DecalBrushSize,
                ignore);
        }

        private static List<GraphNode> BuildDecalIgnoreList(GameGraph graph)
        {
            var ignore = new List<GraphNode>();
            CollectDecalNodes(graph.Roots, ignore);
            foreach (var root in graph.Roots)
            {
                if (root.IsEditorTransient && root.Name == "Decal Preview")
                    ignore.Add(root);
            }
            return ignore;
        }

        private static void CollectDecalNodes(IEnumerable<GraphNode> roots, List<GraphNode> into)
        {
            foreach (var root in roots)
                CollectDecalNodesRecursive(root, into);
        }

        private static void CollectDecalNodesRecursive(GraphNode node, List<GraphNode> into)
        {
            if (node.GetComponent<Vivid3D.World.DecalComponent>() != null)
                into.Add(node);
            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                    CollectDecalNodesRecursive(gn, into);
            }
        }

        private Vector3 GetTerrainMouseHit(TerrainData terrain)
        {
            float titleHeight = (ShowTitleBar && !IsTabbed && !IsDockedGuest) ? TitleBarHeight : 0f;
            float mx = LocalMouseHit.X;
            float my = LocalMouseHit.Y - titleHeight;
            Vector2 viewportSize = new Vector2(Size.X, Size.Y - titleHeight);

            if (EditorCamera == null) return terrain.CentrePosition;

            var (rayOrigin, rayDir) = BuildMouseRay(mx, my, viewportSize, EditorCamera);

            if (terrain.RayIntersect(rayOrigin, rayDir, out Vector3 hit))
                return hit;

            // Fall back: project onto flat terrain plane
            float terrainY = terrain.CentrePosition.Y + terrain.LocalPosition.Y;
            if (MathF.Abs(rayDir.Y) > 1e-4f)
            {
                float t = (terrainY - rayOrigin.Y) / rayDir.Y;
                if (t > 0f) return rayOrigin + rayDir * t;
            }
            return terrain.CentrePosition;
        }

        private void ApplyTerrainBrushAtMouse(TerrainData terrain)
        {
            Vector3 hit = GetTerrainMouseHit(terrain);
            float radius   = EditorGlobals.TerrainBrushRadius;
            float strength = EditorGlobals.TerrainBrushStrength;

            if (EditorGlobals.TerrainBrushMode == TerrainEditMode.Sculpt)
                terrain.Sculpt(hit.X, hit.Z, strength, radius);
            else
                terrain.Paint(hit.X, hit.Z, EditorGlobals.TerrainActivePaintLayer, strength, radius);

            if (_terrainBrushGizmo != null)
                _terrainBrushGizmo.Center = hit;
        }

        private static (Vector3 origin, Vector3 dir) BuildMouseRay(float mx, float my, Vector2 viewportSize, CameraComponent camera)
        {
            float ndcX =  (2f * (mx + 0.5f)) / viewportSize.X - 1f;
            float ndcY = -(2f * (my + 0.5f)) / viewportSize.Y + 1f;

            Matrix4 view = camera.GetViewMatrix();
            Matrix4 proj = camera.GetProjectionMatrix();
            Matrix4 invVP = Matrix4.Invert(view * proj);

            Vector4 nearW = new Vector4(ndcX, ndcY, -1f, 1f) * invVP;
            Vector4 farW  = new Vector4(ndcX, ndcY,  1f, 1f) * invVP;

            Vector3 near3 = nearW.Xyz / nearW.W;
            Vector3 far3  = farW.Xyz  / farW.W;
            return (near3, (far3 - near3).Normalized());
        }

        public override void OnDragEnter(object data)
        {
            base.OnDragEnter(data);
            if (data is Vivid3D.UI.DragContent dragContent)
            {
                if (dragContent.Extension == ".fbx" || dragContent.Extension == ".v3d" || dragContent.Extension == ".cs" || dragContent.Extension == ".rl" || dragContent.Extension == ".pk3"
                    || dragContent.Extension == ".node"
                    || ParticleFXNode.IsParticleFxPath(dragContent.FilePath)
                    || string.Equals(dragContent.Extension, ".particlefx.json", StringComparison.OrdinalIgnoreCase)
                    || SoundNode.IsAudioPath(dragContent.FilePath)
                    || dragContent.Extension == ".wav" || dragContent.Extension == ".mp3")
                {
                    _isDropTarget = true;
                }
            }
        }

        public override void OnDragLeave(object data)
        {
            base.OnDragLeave(data);
            _isDropTarget = false;
        }

        public override void OnDrop(object data)
        {
            base.OnDrop(data);
            _isDropTarget = false;

            if (data is Vivid3D.UI.DragContent dragContent && EditorGlobals.CurrentGraph != null)
            {
                if (dragContent.Extension == ".fbx")
                {
                    global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] Loading model: {dragContent.FilePath}");
                    var model = ResourceManager.LoadModel(dragContent.FilePath);
                    if (model != null && model.RootNode != null)
                    {
                        global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] Loaded model successfully: {dragContent.FilePath}");
                        string nameNoExt = System.IO.Path.GetFileNameWithoutExtension(dragContent.FilePath);
                        model.RootNode.Name = nameNoExt;

                        Vector3 spawnPos = Vector3.Zero;
                        if (EditorCamera != null)
                        {
                            Vector2 viewportSize = Size;
                            float titleHeight = 0;
                            if (ShowTitleBar && !IsTabbed && !IsDockedGuest)
                            {
                                titleHeight = TitleBarHeight;
                                viewportSize.Y -= TitleBarHeight;
                            }
                            float localMouseX = LocalMouseHit.X;
                            float localMouseY = LocalMouseHit.Y - titleHeight;
                            
                            EditorCamera.ApplyToRenderer();
                            var pickHit = EditorGlobals.CurrentGraph.MousePick(localMouseX, localMouseY, EditorCamera, viewportSize, onlyGizmos: false);
                            if (pickHit.Hit)
                            {
                                spawnPos = pickHit.Position;
                            }
                            else if (EditorCameraNode != null)
                            {
                                spawnPos = EditorCameraNode.WorldPosition + EditorCameraNode.Forward * 5f;
                            }
                        }
                        model.RootNode.LocalPosition = spawnPos;
                        model.RootNode.EnvironmentMapping = true;
                        if (string.IsNullOrWhiteSpace(model.RootNode.Name) ||
                            model.RootNode.Name.StartsWith("tripo_", StringComparison.OrdinalIgnoreCase) ||
                            model.RootNode.Name.StartsWith("RootNode", StringComparison.OrdinalIgnoreCase))
                        {
                            model.RootNode.Name = System.IO.Path.GetFileNameWithoutExtension(dragContent.FilePath);
                        }

                        EditorNodeCommands.AddCreatedNode(model.RootNode);
                    }
                    else
                    {
                        Console.WriteLine($"[SceneView] Failed to load model: {dragContent.FilePath}");
                    }
                }
                else if (dragContent.Extension == ".v3d")
                {
                    global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] Loading V3D scene: {dragContent.FilePath}");
                    var scene = ResourceManager.LoadV3d(dragContent.FilePath);
                    if (scene != null && scene.Roots.Count > 0)
                    {
                        Vector3 spawnPos = Vector3.Zero;
                        if (EditorCamera != null)
                        {
                            Vector2 viewportSize = Size;
                            float titleHeight = 0;
                            if (ShowTitleBar && !IsTabbed && !IsDockedGuest)
                            {
                                titleHeight = TitleBarHeight;
                                viewportSize.Y -= TitleBarHeight;
                            }
                            float localMouseX = LocalMouseHit.X;
                            float localMouseY = LocalMouseHit.Y - titleHeight;

                            EditorCamera.ApplyToRenderer();
                            var pickHit = EditorGlobals.CurrentGraph.MousePick(localMouseX, localMouseY, EditorCamera, viewportSize, onlyGizmos: false);
                            if (pickHit.Hit)
                            {
                                spawnPos = pickHit.Position;
                            }
                            else if (EditorCameraNode != null)
                            {
                                spawnPos = EditorCameraNode.WorldPosition + EditorCameraNode.Forward * 5f;
                            }
                        }

                        GraphNode? firstRoot = null;
                        foreach (var root in scene.Roots)
                        {
                            root.LocalPosition += spawnPos;
                            root.EnvironmentMapping = true;
                            EditorNodeCommands.AddCreatedNode(root, select: firstRoot == null);
                            firstRoot ??= root;
                        }

                        EditorGlobals.SelectedNode = firstRoot;
                        EditorGlobals.SelectedObject = firstRoot;

                        RequestDeferredBake(EditorGlobals.CurrentGraph);
                    }
                    else
                    {
                        Console.WriteLine($"[SceneView] Failed to load V3D scene: {dragContent.FilePath}");
                    }
                }
                else if (dragContent.Extension == ".cs" || dragContent.Extension == ".rl")
                {
                    Vector3 spawnPos = Vector3.Zero;
                    if (EditorCamera != null)
                    {
                        Vector2 viewportSize = Size;
                        float titleHeight = 0;
                        if (ShowTitleBar && !IsTabbed && !IsDockedGuest)
                        {
                            titleHeight = TitleBarHeight;
                            viewportSize.Y -= TitleBarHeight;
                        }
                        float localMouseX = LocalMouseHit.X;
                        float localMouseY = LocalMouseHit.Y - titleHeight;

                        EditorCamera.ApplyToRenderer();
                        var pickHit = EditorGlobals.CurrentGraph.MousePick(localMouseX, localMouseY, EditorCamera, viewportSize, onlyGizmos: false);
                        if (pickHit.Hit)
                            spawnPos = pickHit.Position;
                        else if (EditorCameraNode != null)
                            spawnPos = EditorCameraNode.WorldPosition + EditorCameraNode.Forward * 5f;
                    }

                    var result = GameNodeDropHelper.TryCreateGraphNodeFromScript(dragContent.FilePath);
                    if (!result.Success)
                    {
                        GameNodeDropHelper.ShowError(OwnerUI, result.Error);
                        return;
                    }

                    var nodeInstance = result.Node!;
                    nodeInstance.LocalPosition = spawnPos;
                    // Now that it has its drop position, let it align itself (e.g. a craft onto the play plane).
                    if (nodeInstance is GameNode droppedGameNode)
                        droppedGameNode.OnPositionedInEditor();
                    EditorNodeCommands.AddCreatedNode(nodeInstance);
                    global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] Successfully dropped GameNode script: {nodeInstance.Name} at {spawnPos}");
                }
                else if (dragContent.Extension == ".node")
                {
                    TryDropSavedNode(dragContent.FilePath);
                }
                else if (ParticleFXNode.IsParticleFxPath(dragContent.FilePath)
                    || string.Equals(dragContent.Extension, ".particlefx.json", StringComparison.OrdinalIgnoreCase))
                {
                    TryDropParticleFx(dragContent.FilePath);
                }
                else if (SoundNode.IsAudioPath(dragContent.FilePath)
                    || dragContent.Extension == ".wav" || dragContent.Extension == ".mp3")
                {
                    TryDropSound(dragContent.FilePath);
                }
                else if (dragContent.Extension == ".pk3")
                {
                    global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] Loading map archive: {dragContent.FilePath}");
                    try
                    {
                        using (var zipFile = new ICSharpCode.SharpZipLib.Zip.ZipFile(dragContent.FilePath))
                        {
                            ICSharpCode.SharpZipLib.Zip.ZipEntry? bspEntry = null;
                            foreach (ICSharpCode.SharpZipLib.Zip.ZipEntry entry in zipFile)
                            {
                                if (entry.IsFile && entry.Name.EndsWith(".bsp", StringComparison.OrdinalIgnoreCase))
                                {
                                    bspEntry = entry;
                                    break;
                                }
                            }

                            if (bspEntry != null)
                            {
                                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] Found BSP map: {bspEntry.Name}");
                                byte[] bspData;
                                using (var bspStream = zipFile.GetInputStream(bspEntry))
                                using (var ms = new MemoryStream())
                                {
                                    bspStream.CopyTo(ms);
                                    bspData = ms.ToArray();
                                }

                                Func<string, byte[]?> getFileBytes = (path) =>
                                {
                                    foreach (ICSharpCode.SharpZipLib.Zip.ZipEntry entry in zipFile)
                                    {
                                        if (entry.IsFile && string.Equals(entry.Name, path, StringComparison.OrdinalIgnoreCase))
                                        {
                                            using (var s = zipFile.GetInputStream(entry))
                                            using (var ms = new MemoryStream())
                                            {
                                                s.CopyTo(ms);
                                                return ms.ToArray();
                                            }
                                        }
                                    }
                                    return null;
                                };

                                var mapNode = Vivid3D.IO.BSPLoader.LoadMap(bspData, getFileBytes, out var failedTextures, out var entityString);
                                mapNode.Name = System.IO.Path.GetFileNameWithoutExtension(dragContent.FilePath);

                                // Generate a file in the project root, <mapname>.txt containing every entity and its parameters/values
                                try
                                {
                                    string projectRoot = Directory.GetCurrentDirectory();
                                    while (projectRoot != null && !File.Exists(Path.Combine(projectRoot, "YGame.slnx")) && Directory.GetParent(projectRoot) != null)
                                    {
                                        projectRoot = Directory.GetParent(projectRoot).FullName;
                                    }
                                    if (string.IsNullOrEmpty(projectRoot) || !File.Exists(Path.Combine(projectRoot, "YGame.slnx")))
                                    {
                                        projectRoot = Directory.GetCurrentDirectory();
                                    }
                                    string outputFilePath = Path.Combine(projectRoot, $"{mapNode.Name}.txt");
                                    File.WriteAllText(outputFilePath, entityString);
                                    global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] Generated entity export file: {outputFilePath}");
                                }
                                catch (Exception fileEx)
                                {
                                    Console.WriteLine($"[SceneView] Failed to write entity log: {fileEx.Message}");
                                }

                                EditorNodeCommands.AddCreatedNode(mapNode);
                                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] Successfully loaded BSP Map: {mapNode.Name}");

                                if (failedTextures.Count > 0)
                                {
                                    string errMsg = "Failed to load the following textures from PK3:\n\n" + string.Join("\n", failedTextures.Take(25));
                                    if (failedTextures.Count > 25) errMsg += $"\n... and {failedTextures.Count - 25} more.";
                                    Vivid3D.UI.IMessageBox.Show(OwnerUI, "Texture Load Failures", errMsg);
                                }
                            }
                            else
                            {
                                global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[SceneView] No .bsp file found in the archive.");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[SceneView] Error loading pk3 file: {ex.Message}");
                    }
                }
            }
        }

        private void CollectSelectableNodes(System.Collections.Generic.IEnumerable<GraphNode> currentNodes, System.Collections.Generic.List<GraphNode> list)
        {
            foreach (var node in currentNodes)
            {
                if (node.Name != "Editor Camera" && 
                    node.Name != "Translation Gizmo" && node.Name != "Gizmo_X" && node.Name != "Gizmo_Y" && node.Name != "Gizmo_Z" &&
                    node.Name != "Rotation Gizmo" && node.Name != "Gizmo_RotX" && node.Name != "Gizmo_RotY" && node.Name != "Gizmo_RotZ" &&
                    node.Name != "Omni Gizmo" && node.Name != "Align Gizmo" &&
                    node.Name != "Gizmo_XP" && node.Name != "Gizmo_XN" &&
                    node.Name != "Gizmo_YP" && node.Name != "Gizmo_YN" &&
                    node.Name != "Gizmo_ZP" && node.Name != "Gizmo_ZN")
                {
                    list.Add(node);
                }
                CollectSelectableNodes(node.GraphChildren, list);
            }
        }

        private void UpdateActiveGizmo()
        {
            ObjectEditMode mode = EditorGlobals.EditMode;
            if (EditorGlobals.CurrentEditorMode == EditorMode.MeshEdit && mode == ObjectEditMode.Align)
                mode = ObjectEditMode.Translate;

            bool replace = mode switch
            {
                ObjectEditMode.Omni => EditorGlobals.CurrentGizmo is not OmniGizmo,
                ObjectEditMode.Translate => EditorGlobals.CurrentGizmo is not TranslateGizmo,
                ObjectEditMode.Rotate => EditorGlobals.CurrentGizmo is not RotateGizmo,
                ObjectEditMode.Scale => EditorGlobals.CurrentGizmo is not ScaleGizmo,
                ObjectEditMode.Align => EditorGlobals.CurrentGizmo is not AlignGizmo,
                _ => EditorGlobals.CurrentGizmo != null
            };
            if (replace)
                EditorGlobals.CurrentGizmo?.CancelDrag();

            if (mode == ObjectEditMode.Omni)
            {
                if (EditorGlobals.CurrentGizmo == null || !(EditorGlobals.CurrentGizmo is OmniGizmo))
                {
                    if (EditorGlobals.CurrentGizmo != null && EditorGlobals.CurrentGizmo.RootNode != null && EditorGlobals.CurrentGraph != null)
                    {
                        EditorGlobals.CurrentGraph.GizmoRoots.Remove(EditorGlobals.CurrentGizmo.RootNode);
                    }
                    EditorGlobals.CurrentGizmo = new OmniGizmo();
                }
            }
            else if (mode == ObjectEditMode.Translate)
            {
                if (EditorGlobals.CurrentGizmo == null || !(EditorGlobals.CurrentGizmo is TranslateGizmo))
                {
                    if (EditorGlobals.CurrentGizmo != null && EditorGlobals.CurrentGizmo.RootNode != null && EditorGlobals.CurrentGraph != null)
                    {
                        EditorGlobals.CurrentGraph.GizmoRoots.Remove(EditorGlobals.CurrentGizmo.RootNode);
                    }
                    EditorGlobals.CurrentGizmo = new TranslateGizmo();
                }
            }
            else if (mode == ObjectEditMode.Rotate)
            {
                if (EditorGlobals.CurrentGizmo == null || !(EditorGlobals.CurrentGizmo is RotateGizmo))
                {
                    if (EditorGlobals.CurrentGizmo != null && EditorGlobals.CurrentGizmo.RootNode != null && EditorGlobals.CurrentGraph != null)
                    {
                        EditorGlobals.CurrentGraph.GizmoRoots.Remove(EditorGlobals.CurrentGizmo.RootNode);
                    }
                    EditorGlobals.CurrentGizmo = new RotateGizmo();
                }
            }
            else if (mode == ObjectEditMode.Scale)
            {
                if (EditorGlobals.CurrentGizmo == null || !(EditorGlobals.CurrentGizmo is ScaleGizmo))
                {
                    if (EditorGlobals.CurrentGizmo != null && EditorGlobals.CurrentGizmo.RootNode != null && EditorGlobals.CurrentGraph != null)
                    {
                        EditorGlobals.CurrentGraph.GizmoRoots.Remove(EditorGlobals.CurrentGizmo.RootNode);
                    }
                    EditorGlobals.CurrentGizmo = new ScaleGizmo();
                }
            }
            else if (mode == ObjectEditMode.Align)
            {
                if (EditorGlobals.CurrentGizmo == null || !(EditorGlobals.CurrentGizmo is AlignGizmo))
                {
                    if (EditorGlobals.CurrentGizmo != null && EditorGlobals.CurrentGizmo.RootNode != null && EditorGlobals.CurrentGraph != null)
                    {
                        EditorGlobals.CurrentGraph.GizmoRoots.Remove(EditorGlobals.CurrentGizmo.RootNode);
                    }
                    EditorGlobals.CurrentGizmo = new AlignGizmo();
                }
            }
            else
            {
                if (EditorGlobals.CurrentGizmo != null && EditorGlobals.CurrentGizmo.RootNode != null && EditorGlobals.CurrentGraph != null)
                {
                    EditorGlobals.CurrentGraph.GizmoRoots.Remove(EditorGlobals.CurrentGizmo.RootNode);
                }
                EditorGlobals.CurrentGizmo = null;
            }
        }

        private void CommitIconSelection(GraphNode node)
        {
            if (IsShiftHeld() && EditorGlobals.CurrentSelectMode == SelectMode.Node)
            {
                EditorGlobals.ToggleNodeInSelection(node);
                return;
            }

            EditorGlobals.SetSelection(node, node, pinPropertyTarget: false);
        }

        private static bool IsShiftHeld()
        {
            return GameInput.IsKeyDown(Keys.LeftShift) || GameInput.IsKeyDown(Keys.RightShift);
        }

        private static bool IsGizmoAxisNode(GraphNode node)
        {
            return node.Name is "Gizmo_X" or "Gizmo_Y" or "Gizmo_Z"
                or "Gizmo_XY" or "Gizmo_YZ" or "Gizmo_XZ"
                or "Gizmo_RotX" or "Gizmo_RotY" or "Gizmo_RotZ"
                or "Gizmo_Center"
                or "Gizmo_XP" or "Gizmo_XN"
                or "Gizmo_YP" or "Gizmo_YN"
                or "Gizmo_ZP" or "Gizmo_ZN";
        }

        private static bool IsGizmoPickNode(GraphNode node)
        {
            if (IsGizmoAxisNode(node)) return true;
            return node.Name is "Translation Gizmo" or "Rotation Gizmo" or "Omni Gizmo" or "Scale Gizmo" or "Align Gizmo";
        }

        private static bool IsLightOrCameraNode(GraphNode node)
        {
            if (node.Name == "Editor Camera") return true;
            if (node is SoundNode) return true;
            if (node is ParticleFXNode) return true;
            if (node is TransformNode) return true;
            if (node.GetComponent<GameLight3D>() != null) return true;
            if (node.GetComponent<CameraComponent>() != null) return true;
            return false;
        }

        private void ApplySelectionFromSceneHit(RayCastHit sceneHit)
        {
            var hitNode = sceneHit.HitNode!;
            if (EditorGlobals.CurrentSelectMode == SelectMode.Node)
            {
                if (IsShiftHeld())
                    EditorGlobals.ToggleNodeInSelection(hitNode);
                else
                    EditorGlobals.SetSelection(hitNode, hitNode, pinPropertyTarget: false);
            }
            else if (EditorGlobals.CurrentSelectMode == SelectMode.Mesh)
            {
                NodeComponent? comp = null;
                if (sceneHit.HitComponent is StaticMeshComponent || sceneHit.HitComponent is SkeletalMeshComponent)
                    comp = sceneHit.HitComponent;
                else
                {
                    comp = hitNode.GetComponent<StaticMeshComponent>() as NodeComponent
                        ?? hitNode.GetComponent<SkeletalMeshComponent>() as NodeComponent;
                }

                if (comp != null)
                    EditorGlobals.SetSelection(hitNode, comp, pinPropertyTarget: true);
            }
            else if (EditorGlobals.CurrentSelectMode == SelectMode.Material)
            {
                // All mesh materials on the node, in child order (not just the first / hit).
                var materials = new List<object>();
                void AddMaterial(Material? m)
                {
                    if (m == null) return;
                    for (int i = 0; i < materials.Count; i++)
                    {
                        if (ReferenceEquals(materials[i], m))
                            return;
                    }
                    materials.Add(m);
                }

                var children = hitNode.Children;
                for (int i = 0; i < children.Count; i++)
                {
                    if (children[i] is StaticMeshComponent sm)
                        AddMaterial(sm.Material);
                    else if (children[i] is SkeletalMeshComponent sk)
                        AddMaterial(sk.Material);
                }

                Material? primary = null;
                if (sceneHit.HitComponent is StaticMeshComponent hitSm)
                    primary = hitSm.Material;
                else if (sceneHit.HitComponent is SkeletalMeshComponent hitSk)
                    primary = hitSk.Material;
                if (primary == null && materials.Count > 0)
                    primary = materials[0] as Material;

                if (primary != null)
                    AddMaterial(primary);

                if (materials.Count > 0)
                {
                    MaterialEditNotify.HintOwnerNode = hitNode;
                    EditorGlobals.SetSelection(hitNode, primary ?? materials[0], pinPropertyTarget: true);
                    EditorGlobals.SetPropertyTargets(materials, primary ?? materials[0], pinPropertyTarget: true);
                }
            }
        }

        private bool IsOverSelectedNodeGizmo(
            float localMouseX,
            float localMouseY,
            Vector2 viewportSize,
            GraphNode node,
            CameraComponent camera)
        {
            EditorCamera!.ApplyToRenderer();
            var hit = EditorGlobals.CurrentGraph!.MousePick(localMouseX, localMouseY, EditorCamera, viewportSize, onlyGizmos: true);
            if (hit.Hit && hit.HitNode != null && IsGizmoPickNode(hit.HitNode))
                return true;

            // Billboard icons (light / camera / sound): use opaque content rect only —
            // not the old distance-based gizmo halo that blocked empty-space deselect.
            if (!TryGetBillboardIconContent(node, out ProceduralIcons.OpaqueContentBounds content))
                return false;

            Vector2 screenPos = ProjectToScreen(node.WorldPosition, camera, viewportSize);
            if (screenPos == Vector2.Zero)
                return false;

            Vector2 size = node is ParticleFXNode
                ? ProceduralIcons.ViewportIconDisplaySize(content, ParticleFxIconDisplaySize, 32f)
                : ProceduralIcons.ViewportIconDisplaySize(content, IconDisplaySize);
            float dx = localMouseX - screenPos.X;
            float dy = localMouseY - screenPos.Y;
            return MathF.Abs(dx) <= size.X * 0.5f && MathF.Abs(dy) <= size.Y * 0.5f;
        }

        private static bool TryGetBillboardIconContent(GraphNode node, out ProceduralIcons.OpaqueContentBounds content)
        {
            if (node is SoundNode)
            {
                content = ProceduralIcons.Audio128Content;
                return EditorGlobals.ShowViewportSoundIcons;
            }

            if (node is ParticleFXNode)
            {
                content = ProceduralIcons.PFX32Content;
                return EditorGlobals.ShowViewportParticleFxIcons;
            }

            if (node.GetComponent<GameLight3D>() != null)
            {
                content = ProceduralIcons.Light128Content;
                return EditorGlobals.ShowViewportLightIcons;
            }

            if (node.GetComponent<CameraComponent>() != null && node.Name != "Editor Camera")
            {
                content = ProceduralIcons.Camera128Content;
                return EditorGlobals.ShowViewportCameraIcons;
            }

            if (node is TransformNode)
            {
                content = ProceduralIcons.Node128Content;
                return EditorGlobals.ShowViewportEmptyNodeIcons;
            }

            content = default;
            return false;
        }

        private bool TryPickCollisionBoxEdge(
            Vector2 mousePos,
            CameraComponent camera,
            Vector2 viewportSize,
            out CollisionBoxNode? hitBox)
        {
            hitBox = null;
            if (EditorGlobals.CurrentGraph == null)
                return false;

            // Match thicker wire (~3× old 1.5px DebugDraw) with a comfortable click halo.
            const float maxPixels = 12f;
            float bestPixels = maxPixels;
            float bestWorld = float.MaxValue;
            CollisionBoxNode? best = null;

            void Walk(GraphNode node)
            {
                if (node is CollisionBoxNode box
                    && box.IsActive
                    && box.IsVisible
                    && box.TryPickEdge(mousePos, camera, viewportSize, maxPixels, out float px, out float world))
                {
                    // Prefer nearer edges when several wires fall under the cursor.
                    if (px < bestPixels - 0.25f
                        || (MathF.Abs(px - bestPixels) <= 0.25f && world < bestWorld))
                    {
                        bestPixels = px;
                        bestWorld = world;
                        best = box;
                    }
                }

                foreach (var child in node.Children)
                {
                    if (child is GraphNode gn)
                        Walk(gn);
                }
            }

            foreach (var root in EditorGlobals.CurrentGraph.Roots)
                Walk(root);

            hitBox = best;
            return hitBox != null;
        }

        private bool TryPickCollisionBox(
            float mouseX,
            float mouseY,
            CameraComponent camera,
            Vector2 viewportSize,
            out CollisionBoxNode? hitBox)
        {
            hitBox = null;
            if (EditorGlobals.CurrentGraph == null)
                return false;
            if (!GameGraph.TryScreenToWorldRay(camera, new Vector2(mouseX, mouseY), viewportSize, out Vector3 rayStart, out Vector3 rayEnd))
                return false;

            Vector3 dir = rayEnd - rayStart;
            float maxDist = dir.Length;
            if (maxDist < 1e-8f)
                return false;
            dir /= maxDist;

            float best = maxDist;
            CollisionBoxNode? bestBox = null;

            void Walk(GraphNode node)
            {
                if (node is CollisionBoxNode box
                    && box.TryRaycast(rayStart, dir, best, out float dist, out _)
                    && dist < best)
                {
                    best = dist;
                    bestBox = box;
                }
                foreach (var child in node.Children)
                {
                    if (child is GraphNode gn)
                        Walk(gn);
                }
            }

            foreach (var root in EditorGlobals.CurrentGraph.Roots)
                Walk(root);

            hitBox = bestBox;
            return hitBox != null;
        }

        private bool TryCommitLightCameraGizmoClick(float localMouseX, float localMouseY, CameraComponent activeCam, Vector2 viewportSize)
        {
            GraphNode? target = EditorGlobals.SelectedNode;
            if (target == null || !IsLightOrCameraNode(target))
                return false;

            if (!IsOverSelectedNodeGizmo(localMouseX, localMouseY, viewportSize, target, activeCam))
                return false;

            EditorGlobals.PropertyTargetPinned = false;
            EditorGlobals.SelectedNode = target;
            EditorGlobals.SelectedObject = target;
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] Selected {target.Name} via gizmo click.");
            return true;
        }

        /// <summary>
        /// Hit-test light / camera / sound billboard icons against the opaque content
        /// rectangle (same size/UV crop as draw) — not the full padded 128×128 square.
        /// </summary>
        private GraphNode? FindIconHoverTarget(float localMouseX, float localMouseY, CameraComponent activeCam, Vector2 viewportSize)
        {
            GraphNode? bestNode = null;
            float bestDistSq = float.MaxValue;

            void Consider(GraphNode node, Vector3 worldPos, in ProceduralIcons.OpaqueContentBounds content, float fullDisplaySize = IconDisplaySize, float sourcePixels = 128f)
            {
                Vector2 screenPos = ProjectToScreen(worldPos, activeCam, viewportSize);
                if (screenPos == Vector2.Zero) return;

                Vector2 size = ProceduralIcons.ViewportIconDisplaySize(content, fullDisplaySize, sourcePixels);
                float halfW = size.X * 0.5f;
                float halfH = size.Y * 0.5f;
                float dx = localMouseX - screenPos.X;
                float dy = localMouseY - screenPos.Y;
                if (MathF.Abs(dx) > halfW || MathF.Abs(dy) > halfH)
                    return;

                float distSq = dx * dx + dy * dy;
                if (distSq < bestDistSq)
                {
                    bestDistSq = distSq;
                    bestNode = node;
                }
            }

            if (EditorGlobals.ShowViewportLightIcons)
            {
                var lights = new List<GameLight3D>();
                FindLightsInGraph(EditorGlobals.CurrentGraph!, lights);
                foreach (var light in lights)
                {
                    if (light.Owner == null) continue;
                    Consider(light.Owner, light.Owner.WorldPosition, ProceduralIcons.Light128Content);
                }
            }

            if (EditorGlobals.ShowViewportCameraIcons)
            {
                var cameras = new List<CameraComponent>();
                FindCamerasInGraph(EditorGlobals.CurrentGraph!, cameras);
                foreach (var cam in cameras)
                {
                    if (cam.Owner == null) continue;
                    Consider(cam.Owner, cam.Owner.WorldPosition, ProceduralIcons.Camera128Content);
                }
            }

            if (EditorGlobals.ShowViewportSoundIcons)
            {
                var sounds = new List<SoundNode>();
                FindSoundNodesInGraph(EditorGlobals.CurrentGraph!, sounds);
                foreach (var sound in sounds)
                    Consider(sound, sound.WorldPosition, ProceduralIcons.Audio128Content);
            }

            if (EditorGlobals.ShowViewportParticleFxIcons)
            {
                var particles = new List<ParticleFXNode>();
                FindParticleFxNodesInGraph(EditorGlobals.CurrentGraph!, particles);
                foreach (var pfx in particles)
                    Consider(pfx, pfx.WorldPosition, ProceduralIcons.PFX32Content, ParticleFxIconDisplaySize, 32f);
            }

            if (EditorGlobals.ShowViewportEmptyNodeIcons)
            {
                var transforms = new List<TransformNode>();
                FindTransformNodesInGraph(EditorGlobals.CurrentGraph!, transforms);
                foreach (var transform in transforms)
                    Consider(transform, transform.WorldPosition, ProceduralIcons.Node128Content);
            }

            return bestNode;
        }

        private static void DrawViewportIcon(
            Draw2D renderer,
            Vector2 screenPos,
            float titleHeight,
            Tex2D texture,
            in ProceduralIcons.OpaqueContentBounds content,
            Vector4 tint,
            float fullDisplaySize = IconDisplaySize,
            float sourcePixels = 128f)
        {
            Vector2 size = ProceduralIcons.ViewportIconDisplaySize(content, fullDisplaySize, sourcePixels);
            Vector2 iconPos = screenPos + new Vector2(0, titleHeight) - size * 0.5f;
            renderer.DrawRect(iconPos, size, tint, texture, content.UvMin, content.UvMax);
        }

        private void DrawSelectedLightCameraAxisProbes(Draw2D renderer, CameraComponent activeCam, Vector2 viewportSize, float titleHeight)
        {
            var selected = EditorGlobals.SelectedNode;
            if (selected == null || !IsLightOrCameraNode(selected) || EditorGlobals.CurrentGraph == null)
                return;

            if (selected.Name == "Editor Camera")
                return;

            DrawAxisProbesAt(renderer, activeCam, viewportSize, titleHeight, selected.WorldPosition, selected);
        }

        private void DrawTranslateDragAxisProbes(Draw2D renderer, CameraComponent activeCam, Vector2 viewportSize, float titleHeight)
        {
            var gizmo = EditorGlobals.CurrentGizmo;
            if (gizmo == null || !gizmo.IsDragging || gizmo.DragVisual.Kind != GizmoDragKind.Translate)
                return;

            var selected = EditorGlobals.SelectedNode;
            if (selected == null || EditorGlobals.CurrentGraph == null)
                return;

            Vector3 origin = GizmoDragMath.ComposeWorldTranslation(selected);
            DrawAxisProbesAt(renderer, activeCam, viewportSize, titleHeight, origin, selected);
        }

        private void DrawAxisProbesAt(
            Draw2D renderer,
            CameraComponent activeCam,
            Vector2 viewportSize,
            float titleHeight,
            Vector3 origin,
            GraphNode excludeNode)
        {
            if (!EnableAxisProbeGuideLines)
                return;

            for (int i = 0; i < AxisProbeDirections.Length; i++)
            {
                if (!_axisProbeHasHit[i])
                    continue;
                DrawAxisProbeSegment(renderer, activeCam, viewportSize, titleHeight, origin, _axisProbeEnds[i], AxisProbeColors[i]);
            }
        }

        private void CaptureAxisProbesForFrame()
        {
            if (!EnableAxisProbeGuideLines)
            {
                ClearAxisProbeHits();
                return;
            }

            var graph = EditorGlobals.CurrentGraph;
            var selected = EditorGlobals.SelectedNode;
            if (graph == null || selected == null)
            {
                ClearAxisProbeHits();
                return;
            }

            var gizmo = EditorGlobals.CurrentGizmo;
            bool dragTranslate = gizmo != null && gizmo.IsDragging && gizmo.DragVisual.Kind == GizmoDragKind.Translate;
            bool lightOrCamera = IsLightOrCameraNode(selected) && selected.Name != "Editor Camera";
            if (!dragTranslate && !lightOrCamera)
            {
                ClearAxisProbeHits();
                return;
            }

            // Translate drag: Vulkan RayCastBatch waits per mesh and stalls the editor every move.
            // Freeze the last probe result (usually empty until drag) — guides are not worth the hitch.
            if (dragTranslate)
                return;

            Vector3 origin = selected.WorldPosition;
            ResolveAxisProbeHits(graph, origin, selected);
        }

        private void ClearAxisProbeHits()
        {
            _axisProbeCacheNode = null;
            Array.Clear(_axisProbeHasHit, 0, _axisProbeHasHit.Length);
        }

        private void ResolveAxisProbeHits(GameGraph graph, Vector3 origin, GraphNode selectedNode)
        {
            if (_axisProbeCacheNode == selectedNode
                && (_axisProbeCacheOrigin - origin).LengthSquared < AxisProbeOriginEpsSq)
                return;

            _axisProbeCacheNode = selectedNode;
            _axisProbeCacheOrigin = origin;
            Array.Clear(_axisProbeHasHit, 0, _axisProbeHasHit.Length);

            CollectTerrainNodes(graph, _axisProbeTerrains);

            _axisProbeIgnore.Clear();
            _axisProbeIgnore.Add(selectedNode);
            for (int t = 0; t < _axisProbeTerrains.Count; t++)
                _axisProbeIgnore.Add(_axisProbeTerrains[t]);

            for (int i = 0; i < AxisProbeDirections.Length; i++)
            {
                _axisProbeStarts[i] = origin;
                _axisProbeFarPoints[i] = origin + AxisProbeDirections[i] * AxisProbeMaxDistance;
            }

            // Meshes only (terrain is ignored). Heightfield handles the floor line.
            RayCastHit[] meshHits = graph.RayCastBatch(
                _axisProbeStarts, _axisProbeFarPoints, _axisProbeIgnore,
                ignoreSubtrees: true, RayCastQuery.EditorOverlayGpu);
            for (int i = 0; i < meshHits.Length && i < _axisProbeHasHit.Length; i++)
            {
                if (meshHits[i] == null || !meshHits[i].Hit || !IsValidAxisProbeHit(meshHits[i], selectedNode))
                    continue;
                _axisProbeHasHit[i] = true;
                _axisProbeEnds[i] = meshHits[i].Position;
            }

            MergeTerrainAxisProbes(origin, selectedNode);
        }

        private void MergeTerrainAxisProbes(Vector3 origin, GraphNode selectedNode)
        {
            const int downIndex = 3; // -Y
            for (int t = 0; t < _axisProbeTerrains.Count; t++)
            {
                TerrainData terrain = _axisProbeTerrains[t];
                if (terrain == selectedNode || !terrain.IsActive)
                    continue;

                if (terrain.TryGetHeightAtWorld(origin.X, origin.Z, out float floorY))
                {
                    float drop = origin.Y - floorY;
                    if (drop > 0.05f && drop <= AxisProbeMaxDistance)
                        ConsiderAxisProbeHit(downIndex, new Vector3(origin.X, floorY, origin.Z), origin);
                }

                for (int i = 0; i < AxisProbeDirections.Length; i++)
                {
                    if (i == downIndex)
                        continue;
                    if (!terrain.RayIntersect(origin, AxisProbeDirections[i], out Vector3 hitPoint, steps: 64, maxDist: AxisProbeMaxDistance))
                        continue;
                    float dist = (hitPoint - origin).Length;
                    if (dist <= 0.05f)
                        continue;
                    ConsiderAxisProbeHit(i, hitPoint, origin);
                }
            }
        }

        private void ConsiderAxisProbeHit(int index, Vector3 hitPosition, Vector3 origin)
        {
            float dist = (hitPosition - origin).Length;
            if (dist <= 0.05f || dist > AxisProbeMaxDistance)
                return;

            if (_axisProbeHasHit[index])
            {
                float existing = (_axisProbeEnds[index] - origin).Length;
                if (dist >= existing)
                    return;
            }

            _axisProbeHasHit[index] = true;
            _axisProbeEnds[index] = hitPosition;
        }

        private static void CollectTerrainNodes(GameGraph graph, List<TerrainData> terrains)
        {
            terrains.Clear();
            foreach (var root in graph.Roots)
                CollectTerrainNodes(root, terrains);
        }

        private static void CollectTerrainNodes(GraphNode node, List<TerrainData> terrains)
        {
            if (node is TerrainData terrain)
                terrains.Add(terrain);
            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                    CollectTerrainNodes(gn, terrains);
            }
        }

        private void DrawAxisProbeSegment(
            Draw2D renderer,
            CameraComponent activeCam,
            Vector2 viewportSize,
            float titleHeight,
            Vector3 origin,
            Vector3 end,
            Vector4 color)
        {
            Matrix4 view = activeCam.GetViewMatrix();
            Matrix4 proj = activeCam.GetProjectionMatrix();
            Vector4 clipStart = new Vector4(origin, 1.0f) * view * proj;
            Vector4 clipEnd = new Vector4(end, 1.0f) * view * proj;

            if (!ClipHomogeneousSegmentToNearPlane(ref clipStart, ref clipEnd))
                return;

            Vector2 screenStart = ClipSpaceToScreen(clipStart, viewportSize);
            Vector2 screenEnd = ClipSpaceToScreen(clipEnd, viewportSize);
            screenStart.Y += titleHeight;
            screenEnd.Y += titleHeight;

            var clipMin = new Vector2(0f, titleHeight);
            var clipMax = new Vector2(viewportSize.X, titleHeight + viewportSize.Y);
            if (!ClipLineToRect(ref screenStart, ref screenEnd, clipMin, clipMax))
                return;

            if ((screenEnd - screenStart).LengthSquared < 0.25f)
                return;

            renderer.DrawLine(screenStart, screenEnd, color, AxisProbeLineThickness);
        }

        private static Vector2 ClipSpaceToScreen(Vector4 clip, Vector2 viewportSize)
        {
            Vector3 ndc = clip.Xyz / clip.W;
            return new Vector2(
                (ndc.X + 1.0f) * 0.5f * viewportSize.X,
                (1.0f - ndc.Y) * 0.5f * viewportSize.Y);
        }

        private static bool ClipHomogeneousSegmentToNearPlane(ref Vector4 a, ref Vector4 b, float minW = 1e-4f)
        {
            if (a.W >= minW && b.W >= minW)
                return true;
            if (a.W < minW && b.W < minW)
                return false;

            float t = (minW - a.W) / (b.W - a.W);
            Vector4 clipped = a + (b - a) * t;
            if (a.W < minW)
                a = clipped;
            else
                b = clipped;
            return true;
        }

        private static bool ClipLineToRect(ref Vector2 p0, ref Vector2 p1, Vector2 min, Vector2 max)
        {
            const int Inside = 0, Left = 1, Right = 2, Bottom = 4, Top = 8;

            static int OutCode(Vector2 p, Vector2 rectMin, Vector2 rectMax)
            {
                int code = Inside;
                if (p.X < rectMin.X) code |= Left;
                else if (p.X > rectMax.X) code |= Right;
                if (p.Y < rectMin.Y) code |= Bottom;
                else if (p.Y > rectMax.Y) code |= Top;
                return code;
            }

            int code0 = OutCode(p0, min, max);
            int code1 = OutCode(p1, min, max);

            while (true)
            {
                if ((code0 | code1) == 0)
                    return true;
                if ((code0 & code1) != 0)
                    return false;

                int outCodeOut = code0 != 0 ? code0 : code1;
                Vector2 p = Vector2.Zero;
                float dx = p1.X - p0.X;
                float dy = p1.Y - p0.Y;

                if ((outCodeOut & Top) != 0)
                {
                    if (Math.Abs(dy) < 1e-8f) return false;
                    p.X = p0.X + dx * (max.Y - p0.Y) / dy;
                    p.Y = max.Y;
                }
                else if ((outCodeOut & Bottom) != 0)
                {
                    if (Math.Abs(dy) < 1e-8f) return false;
                    p.X = p0.X + dx * (min.Y - p0.Y) / dy;
                    p.Y = min.Y;
                }
                else if ((outCodeOut & Right) != 0)
                {
                    if (Math.Abs(dx) < 1e-8f) return false;
                    p.Y = p0.Y + dy * (max.X - p0.X) / dx;
                    p.X = max.X;
                }
                else if ((outCodeOut & Left) != 0)
                {
                    if (Math.Abs(dx) < 1e-8f) return false;
                    p.Y = p0.Y + dy * (min.X - p0.X) / dx;
                    p.X = min.X;
                }

                if (outCodeOut == code0)
                {
                    p0 = p;
                    code0 = OutCode(p0, min, max);
                }
                else
                {
                    p1 = p;
                    code1 = OutCode(p1, min, max);
                }
            }
        }

        private static bool IsValidAxisProbeHit(RayCastHit hit, GraphNode selectedNode)
        {
            if (hit.HitNode == null)
                return false;

            if (hit.HitNode == selectedNode)
                return false;

            if (hit.HitNode.IsEditorTransient)
                return false;

            if (IsGizmoPickNode(hit.HitNode) || hit.HitNode.Name.StartsWith("Frustum_", StringComparison.Ordinal))
                return false;

            return hit.Distance > 0.05f;
        }

        private Vector2 ProjectToScreen(Vector3 worldPos, CameraComponent camera, Vector2 viewportSize)
        {
            Matrix4 view = camera.GetViewMatrix();
            Matrix4 proj = camera.GetProjectionMatrix();
            Vector4 clip = new Vector4(worldPos, 1.0f) * view * proj;
            if (clip.W <= 0f) return Vector2.Zero;
            Vector3 ndc = clip.Xyz / clip.W;
            return new Vector2(
                (ndc.X + 1.0f) * 0.5f * viewportSize.X,
                (1.0f - ndc.Y) * 0.5f * viewportSize.Y
            );
        }

        private void FindLightsInGraph(GameGraph graph, List<GameLight3D> list)
        {
            foreach (var root in graph.Roots)
            {
                if (root.IsEditorTransient) continue;
                FindLightsInNode(root, list);
            }
        }

        private void FindLightsInNode(GraphNode node, List<GameLight3D> list)
        {
            var light = node.GetComponent<GameLight3D>();
            if (light != null)
            {
                list.Add(light);
            }
            foreach (var child in node.GraphChildren)
            {
                FindLightsInNode(child, list);
            }
        }

        private void FindTransformNodesInGraph(GameGraph graph, List<TransformNode> list)
        {
            foreach (var root in graph.Roots)
            {
                if (root.IsEditorTransient) continue;
                FindTransformNodesInNode(root, list);
            }
        }

        private void FindTransformNodesInNode(GraphNode node, List<TransformNode> list)
        {
            if (node is TransformNode transform)
                list.Add(transform);
            foreach (var child in node.GraphChildren)
                FindTransformNodesInNode(child, list);
        }

        private void FindSoundNodesInGraph(GameGraph graph, List<SoundNode> list)
        {
            foreach (var root in graph.Roots)
            {
                if (root.IsEditorTransient) continue;
                FindSoundNodesInNode(root, list);
            }
        }

        private void FindSoundNodesInNode(GraphNode node, List<SoundNode> list)
        {
            if (node is SoundNode sound)
                list.Add(sound);
            foreach (var child in node.GraphChildren)
                FindSoundNodesInNode(child, list);
        }

        private void FindParticleFxNodesInGraph(GameGraph graph, List<ParticleFXNode> list)
        {
            foreach (var root in graph.Roots)
            {
                if (root.IsEditorTransient) continue;
                FindParticleFxNodesInNode(root, list);
            }
        }

        private void FindParticleFxNodesInNode(GraphNode node, List<ParticleFXNode> list)
        {
            if (node is ParticleFXNode pfx)
                list.Add(pfx);
            foreach (var child in node.GraphChildren)
                FindParticleFxNodesInNode(child, list);
        }

        /// <summary>
        /// Smoothly move the editor camera so <paramref name="node"/> (and mesh-bearing descendants)
        /// fill the view, looking along the current view direction toward the bounds center.
        /// </summary>
        public void FrameOnNode(GraphNode node)
        {
            if (node == null || EditorCameraNode == null || EditorCamera == null)
                return;
            if (ProjectInfo.CurrentRunMode == RunMode.Playing)
                return;

            // Frame tween owns the camera; drop any Ctrl+RMB orbit session.
            if (_orbitCamState != OrbitCamState.Idle)
            {
                _orbitCamState = OrbitCamState.Idle;
                _orbitTarget = null;
                _orbitDesiredRadius = 0f;
            }

            if (!TryComputeFramePose(node, out Vector3 endPos, out float endPitch, out float endYaw))
                return;

            BeginFrameCameraAnimation(endPos, endPitch, endYaw);
        }

        private void UpdateSelectionOrbitCamera(GraphNode selected, float dt, Vector2 mouseDelta)
        {
            if (EditorCameraNode == null || EditorCamera == null)
                return;

            if (_orbitCamState == OrbitCamState.Idle || !ReferenceEquals(_orbitTarget, selected))
            {
                if (!TryGetNodeFocus(selected, out Vector3 pivot, out float idealDistance))
                    return;

                _orbitTarget = selected;
                _orbitPivot = pivot;
                _orbitDesiredRadius = CaptureOrbitDesiredRadius(pivot);

                if (NeedsOrbitApproach(pivot, idealDistance))
                {
                    _orbitCamState = OrbitCamState.Approaching;
                    if (TryComputeFramePose(selected, out Vector3 endPos, out float endPitch, out float endYaw))
                        BeginFrameCameraAnimation(endPos, endPitch, endYaw);
                    else
                        EnterOrbitAround(pivot);
                }
                else
                {
                    EnterOrbitAround(pivot);
                }
            }

            if (_orbitCamState == OrbitCamState.Approaching)
            {
                UpdateFrameCameraAnimation(dt);
                if (!_frameAnimActive)
                {
                    if (TryGetNodeFocus(selected, out Vector3 pivot, out _))
                        EnterOrbitAround(pivot);
                    else
                        CancelOrbitCamera();
                }
                return;
            }

            if (_orbitCamState != OrbitCamState.Orbiting)
                return;

            _cameraYaw -= mouseDelta.X * OrbitMouseSensitivity;
            _cameraPitch -= mouseDelta.Y * OrbitMouseSensitivity;
            _cameraPitch = MathHelper.Clamp(_cameraPitch, -MathHelper.PiOver2 + 0.1f, MathHelper.PiOver2 - 0.1f);

            ApplyOrbitCameraPose();
        }

        private void EnterOrbitAround(Vector3 pivot)
        {
            if (EditorCameraNode == null)
                return;

            _orbitPivot = pivot;
            if (_orbitDesiredRadius < 1e-3f)
                _orbitDesiredRadius = CaptureOrbitDesiredRadius(pivot);

            // Lock look-at so the orbit sphere stays centered on the pivot.
            Vector3 camPos = EditorCameraNode.WorldPosition;
            Vector3 look = pivot - camPos;
            if (look.LengthSquared > 1e-8f)
            {
                look.Normalize();
                float pitch = MathF.Asin(Math.Clamp(look.Y, -1f, 1f));
                float yaw = MathF.Atan2(-look.X, -look.Z);
                _cameraPitch = MathHelper.Clamp(pitch, -MathHelper.PiOver2 + 0.1f, MathHelper.PiOver2 - 0.1f);
                _cameraYaw = yaw;
            }

            _orbitCamState = OrbitCamState.Orbiting;
            _orbitOcclusionRadius = -1f;
            _orbitOcclusionYaw = float.NaN;
            _orbitOcclusionPitch = float.NaN;
            // Warm GPU pick so Ctrl+RMB occlusion does not rebuild CPU BVH every mouse sample.
            if (EditorGlobals.CurrentGraph != null)
            {
                CurrentScene.PreferGpuPicking();
                EditorGlobals.CurrentGraph.PreloadGpuPickMeshes();
            }
            CancelFrameCameraAnimation();
            ApplyOrbitCameraPose();
        }

        private void ApplyOrbitCameraPose()
        {
            if (EditorCameraNode == null)
                return;

            EditorCameraNode.LocalRotation =
                Matrix4.CreateRotationX(_cameraPitch) * Matrix4.CreateRotationY(_cameraYaw);
            EditorCameraNode.UpdateWorldTransform(
                EditorCameraNode.Parent is GraphNode p ? p.WorldMatrix : Matrix4.Identity);

            Vector3 forward = EditorCameraNode.Forward;
            if (forward.LengthSquared < 1e-8f)
                forward = -Vector3.UnitZ;
            else
                forward.Normalize();

            float radius = _orbitDesiredRadius;
            if (_orbitTarget != null && EditorGlobals.CurrentGraph != null)
            {
                Vector3 outwardDir = -forward;
                radius = GetOrbitOcclusionLimitedDistanceCached(
                    _orbitTarget,
                    _orbitPivot,
                    outwardDir,
                    _orbitDesiredRadius);
            }

            EditorCameraNode.LocalPosition = _orbitPivot - forward * radius;
            EditorCameraNode.UpdateWorldTransform(
                EditorCameraNode.Parent is GraphNode parent ? parent.WorldMatrix : Matrix4.Identity);
        }

        private void CancelOrbitCamera()
        {
            if (_orbitCamState == OrbitCamState.Approaching)
                CancelFrameCameraAnimation();

            _orbitCamState = OrbitCamState.Idle;
            _orbitTarget = null;
            _orbitDesiredRadius = 0f;
            _orbitOcclusionRadius = -1f;
            _orbitOcclusionYaw = float.NaN;
            _orbitOcclusionPitch = float.NaN;
        }

        /// <summary>
        /// Orbit occlusion with angle/time cache. Full multi-pass RayCast+EditorPick (rebuild)
        /// every mouse sample was tanking FPS during Ctrl+RMB.
        /// </summary>
        private float GetOrbitOcclusionLimitedDistanceCached(
            GraphNode orbitTarget,
            Vector3 pivot,
            Vector3 outwardDir,
            float maxDistance)
        {
            long now = Environment.TickCount64;
            bool angleChanged = float.IsNaN(_orbitOcclusionYaw)
                || MathF.Abs(_cameraYaw - _orbitOcclusionYaw) > OrbitOcclusionAngleEps
                || MathF.Abs(_cameraPitch - _orbitOcclusionPitch) > OrbitOcclusionAngleEps;
            bool intervalElapsed = (now - _orbitOcclusionLastMs) >= OrbitOcclusionMinIntervalMs;

            if (_orbitOcclusionRadius > 0f && !angleChanged && !intervalElapsed)
                return Math.Min(maxDistance, _orbitOcclusionRadius);

            float radius = ComputeOrbitOcclusionLimitedDistance(
                orbitTarget, pivot, outwardDir, maxDistance);
            _orbitOcclusionRadius = radius;
            _orbitOcclusionYaw = _cameraYaw;
            _orbitOcclusionPitch = _cameraPitch;
            _orbitOcclusionLastMs = now;
            return radius;
        }

        private float CaptureOrbitDesiredRadius(Vector3 pivot)
        {
            if (EditorCameraNode == null)
                return Math.Max(EditorCamera?.NearPlane * 8f ?? 1f, 1f);

            float radius = (EditorCameraNode.WorldPosition - pivot).Length;
            if (radius < 1e-3f)
                radius = Math.Max(EditorCamera?.NearPlane * 8f ?? 1f, 1f);
            return radius;
        }

        private bool NeedsOrbitApproach(Vector3 pivot, float idealDistance)
        {
            if (EditorCameraNode == null)
                return true;

            Vector3 camPos = EditorCameraNode.WorldPosition;
            float dist = (camPos - pivot).Length;
            if (dist > idealDistance * OrbitFarDistanceFactor)
                return true;

            Vector3 toPivot = pivot - camPos;
            if (toPivot.LengthSquared < 1e-8f)
                return false;

            toPivot.Normalize();
            Vector3 forward = EditorCameraNode.Forward;
            if (forward.LengthSquared < 1e-8f)
                return true;
            forward.Normalize();

            return Vector3.Dot(forward, toPivot) < OrbitAlignDotMin;
        }

        private bool TryGetNodeFocus(GraphNode node, out Vector3 center, out float idealDistance)
        {
            center = default;
            idealDistance = 1f;
            if (node == null || EditorCamera == null)
                return false;

            EnsureNodeWorldTransforms(node);
            return VirtualEditor.Audit.EditorMeshFraming.TryGetFocus(
                node,
                EditorCamera.FieldOfView,
                EditorCamera.AspectRatio,
                EditorCamera.NearPlane,
                out center,
                out idealDistance);
        }

        private bool TryComputeFramePose(GraphNode node, out Vector3 endPos, out float endPitch, out float endYaw)
        {
            endPos = default;
            endPitch = _cameraPitch;
            endYaw = _cameraYaw;
            if (EditorCameraNode == null || !TryGetNodeFocus(node, out Vector3 center, out float distance))
                return false;

            // Place on the viewer side of the target (target → editor camera), at the ideal
            // framing distance. Occlusion may pull that closer; do not cap to currentDist
            // or the camera never moves when already nearer than the ideal frame distance.
            Vector3 camPos = EditorCameraNode.WorldPosition;
            Vector3 awayFromTarget = camPos - center;
            float currentViewerDistance = awayFromTarget.Length;
            Vector3 frameDir;
            if (awayFromTarget.LengthSquared > 1e-8f)
                frameDir = awayFromTarget.Normalized();
            else
            {
                Vector3 forward = EditorCameraNode.Forward;
                if (forward.LengthSquared < 1e-8f)
                    forward = -Vector3.UnitZ;
                else
                    forward.Normalize();
                frameDir = -forward;
            }

            // Always frame from the side or above — never from under the focus point.
            frameDir = ClampFrameDirectionAboveOrSide(frameDir);

            endPos = center + frameDir * distance;

            TryAdjustFramePositionForOcclusion(node, center, currentViewerDistance, ref endPos);

            // Occlusion only shortens along frameDir; keep the final pose from dipping below.
            if (endPos.Y < center.Y)
                endPos.Y = center.Y;

            Vector3 look = center - endPos;
            if (look.LengthSquared > 1e-8f)
            {
                look.Normalize();
                float pitch = MathF.Asin(Math.Clamp(look.Y, -1f, 1f));
                float yaw = MathF.Atan2(-look.X, -look.Z);
                endPitch = MathHelper.Clamp(pitch, -MathHelper.PiOver2 + 0.1f, MathHelper.PiOver2 - 0.1f);
                endYaw = yaw;
            }

            return true;
        }

        /// <summary>
        /// Keeps framing approaches side-on or elevated. A worm's-eye offset (negative Y)
        /// is flattened to the horizon; if that collapses (camera was directly below),
        /// fall back to the current yaw's horizontal opposite.
        /// </summary>
        private Vector3 ClampFrameDirectionAboveOrSide(Vector3 frameDir)
        {
            if (frameDir.Y >= 0f)
            {
                if (frameDir.LengthSquared > 1e-8f)
                    return frameDir.Normalized();
            }
            else
            {
                frameDir.Y = 0f;
                if (frameDir.LengthSquared > 1e-8f)
                    return frameDir.Normalized();
            }

            // Degenerate: use yaw so we still get a side-on approach.
            float yaw = _cameraYaw;
            Vector3 flat = new Vector3(MathF.Sin(yaw), 0f, MathF.Cos(yaw));
            if (flat.LengthSquared < 1e-8f)
                flat = Vector3.UnitZ;
            return flat.Normalized();
        }

        /// <summary>
        /// Walk from the target toward the proposed camera pose. The target's own geometry is
        /// included: surfaces the ray leaves (back faces — the target's shell, or a wall whose
        /// slab the focus centre sits inside) are stepped through, and the first surface the ray
        /// runs into stops the camera <see cref="FrameOcclusionClearance"/> world units short.
        /// </summary>
        private void TryAdjustFramePositionForOcclusion(
            GraphNode target,
            Vector3 lookAtCenter,
            float currentViewerDistance,
            ref Vector3 cameraPos)
        {
            Vector3 outward = cameraPos - lookAtCenter;
            float idealDist = outward.Length;
            if (idealDist < 1e-4f)
                return;

            Vector3 outwardDir = outward / idealDist;
            float allowedDist = ComputeOcclusionLimitedDistance(
                target, lookAtCenter, outwardDir, idealDist, currentViewerDistance);
            cameraPos = lookAtCenter + outwardDir * allowedDist;
        }

        /// <summary>
        /// Maximum distance from <paramref name="pivot"/> along <paramref name="outwardDir"/>
        /// before external geometry blocks the path. Target-shell back faces and target
        /// surfaces on the viewer side are walked through.
        /// </summary>
        private float ComputeOcclusionLimitedDistance(
            GraphNode target,
            Vector3 pivot,
            Vector3 outwardDir,
            float maxDistance,
            float currentViewerDistance)
        {
            GameGraph? graph = EditorGlobals.CurrentGraph;
            if (graph == null || maxDistance < 1e-4f)
                return maxDistance;

            EnsureNodeWorldTransforms(target);

            float allowedDist = maxDistance;

            var ignore = new HashSet<GraphNode>();
            if (EditorCameraNode != null)
                ignore.Add(EditorCameraNode);

            const float advance = 1e-3f;
            float traveled = 0f;

            const int maxPasses = 32;
            for (int pass = 0; pass < maxPasses; pass++)
            {
                float remaining = maxDistance - traveled;
                if (remaining <= advance)
                    break;

                Vector3 rayStart = pivot + outwardDir * traveled;
                RayCastHit hit = graph.RayCast(
                    rayStart,
                    rayStart + outwardDir * remaining,
                    onlyGizmos: false,
                    ignoreNodes: ignore,
                    ignoreSubtrees: true,
                    query: pass == 0 ? RayCastQuery.EditorPick : RayCastQuery.EditorFrameProbe);

                if (!hit.Hit)
                    break;

                if (hit.HitNode != null
                    && (IsGizmoPickNode(hit.HitNode) || hit.HitNode.Name == "Editor Camera"))
                {
                    AddFrameRayIgnore(ignore, hit);
                    continue;
                }

                float hitDistanceFromCenter = traveled + hit.Distance;
                if (IsFrameTargetHit(target, hit)
                    && hitDistanceFromCenter <= currentViewerDistance + advance)
                {
                    traveled = hitDistanceFromCenter + advance;
                    continue;
                }

                if (hit.BackFacing)
                {
                    traveled += hit.Distance + advance;
                    continue;
                }

                allowedDist = Math.Min(maxDistance, traveled + hit.Distance - FrameOcclusionClearance);
                if (allowedDist <= 1e-4f)
                    allowedDist = FrameOcclusionClearance;
                break;
            }

            return allowedDist;
        }

        /// <summary>
        /// Orbit occlusion: only external geometry can shorten radius. The orbit target subtree
        /// is ignored entirely so the selected object never pulls the camera inward.
        /// </summary>
        private float ComputeOrbitOcclusionLimitedDistance(
            GraphNode orbitTarget,
            Vector3 pivot,
            Vector3 outwardDir,
            float maxDistance)
        {
            GameGraph? graph = EditorGlobals.CurrentGraph;
            if (graph == null || maxDistance < 1e-4f)
                return maxDistance;

            float allowedDist = maxDistance;

            var ignore = new HashSet<GraphNode> { orbitTarget };
            if (EditorCameraNode != null)
                ignore.Add(EditorCameraNode);

            const float advance = 1e-3f;
            float traveled = 0f;

            const int maxPasses = 32;
            for (int pass = 0; pass < maxPasses; pass++)
            {
                float remaining = maxDistance - traveled;
                if (remaining <= advance)
                    break;

                Vector3 rayStart = pivot + outwardDir * traveled;
                // EditorFrameProbe: GPU mesh tris, no per-cast accel rebuild (EditorPick was).
                RayCastHit hit = graph.RayCast(
                    rayStart,
                    rayStart + outwardDir * remaining,
                    onlyGizmos: false,
                    ignoreNodes: ignore,
                    ignoreSubtrees: true,
                    query: RayCastQuery.EditorFrameProbe);

                if (!hit.Hit)
                    break;

                if (hit.HitNode != null
                    && (IsGizmoPickNode(hit.HitNode) || hit.HitNode.Name == "Editor Camera"))
                {
                    AddFrameRayIgnore(ignore, hit);
                    continue;
                }

                if (hit.BackFacing)
                {
                    traveled += hit.Distance + advance;
                    continue;
                }

                allowedDist = Math.Min(maxDistance, traveled + hit.Distance - FrameOcclusionClearance);
                if (allowedDist <= 1e-4f)
                    allowedDist = FrameOcclusionClearance;
                break;
            }

            return allowedDist;
        }

        private static bool IsFrameTargetHit(GraphNode target, RayCastHit hit)
        {
            GraphNode? node = hit.HitComponent?.Owner ?? hit.HitNode;
            while (node != null)
            {
                if (ReferenceEquals(node, target))
                    return true;
                node = node.Parent as GraphNode;
            }
            return false;
        }

        private static void AddFrameRayIgnore(HashSet<GraphNode> ignore, RayCastHit hit)
        {
            if (hit.HitComponent != null)
                ignore.Add(MeshPickUtility.ResolveSelectionNode(hit.HitComponent));
            if (hit.HitNode != null)
                ignore.Add(hit.HitNode);
        }

        private void EnsureNodeWorldTransforms(GraphNode node)
        {
            if (EditorGlobals.CurrentGraph != null)
            {
                foreach (var root in EditorGlobals.CurrentGraph.Roots)
                    root.UpdateWorldTransform(Matrix4.Identity);
            }
            else
            {
                GraphNode root = node;
                while (root.Parent is GraphNode parent)
                    root = parent;
                root.UpdateWorldTransform(Matrix4.Identity);
            }
        }

        private void BeginFrameCameraAnimation(Vector3 endPos, float endPitch, float endYaw)
        {
            if (EditorCameraNode == null)
                return;

            _frameStartPos = EditorCameraNode.LocalPosition;
            _frameStartPitch = _cameraPitch;
            _frameStartYaw = _cameraYaw;
            _frameEndPos = endPos;
            _frameEndPitch = endPitch;
            _frameEndYaw = UnwrapAngleToward(_frameStartYaw, endYaw);
            _frameAnimDuration = ComputeFrameAnimDuration(
                _frameStartPos, _frameEndPos, _frameStartPitch, _frameEndPitch, _frameStartYaw, _frameEndYaw);
            _frameAnimElapsed = 0f;
            _frameAnimActive = true;

            // Apply first sample immediately so a zero-dt frame still shows motion start.
            ApplyFrameCameraPose(0f);
        }

        /// <summary>
        /// Duration uses a floor plus compressed sqrt(distance)/angle terms so short hops
        /// stay readable while long jumps do not stretch toward a long fixed max.
        /// </summary>
        private static float ComputeFrameAnimDuration(
            Vector3 startPos,
            Vector3 endPos,
            float startPitch,
            float endPitch,
            float startYaw,
            float endYaw)
        {
            float travel = (endPos - startPos).Length;
            float yawDelta = MathF.Abs(endYaw - startYaw);
            float pitchDelta = MathF.Abs(endPitch - startPitch);
            float angle = MathF.Max(yawDelta, pitchDelta);

            float byDistance = FrameAnimDistanceBias + FrameAnimDistanceScale * MathF.Sqrt(travel);
            float byAngle = FrameAnimAngleBias + FrameAnimAngleScale * MathF.Sqrt(angle);
            float duration = MathF.Max(byDistance, byAngle);
            return Math.Clamp(duration, FrameAnimMinDuration, FrameAnimMaxDuration);
        }

        private void CancelFrameCameraAnimation()
        {
            _frameAnimActive = false;
            _frameAnimElapsed = 0f;
        }

        private void UpdateFrameCameraAnimation(float dt)
        {
            if (!_frameAnimActive || EditorCameraNode == null)
                return;

            float duration = Math.Max(_frameAnimDuration, 1e-3f);
            _frameAnimElapsed += Math.Max(dt, 0f);
            float u = Math.Clamp(_frameAnimElapsed / duration, 0f, 1f);
            // Smoothstep ease: softer than cubic ease-in-out so far moves don't linger mid-path.
            float t = u * u * (3f - 2f * u);
            ApplyFrameCameraPose(t);

            if (u >= 1f)
            {
                _cameraPitch = _frameEndPitch;
                _cameraYaw = _frameEndYaw;
                CancelFrameCameraAnimation();
            }
        }

        private void ApplyFrameCameraPose(float t)
        {
            if (EditorCameraNode == null)
                return;

            Vector3 pos = Vector3.Lerp(_frameStartPos, _frameEndPos, t);
            float pitch = _frameStartPitch + (_frameEndPitch - _frameStartPitch) * t;
            float yaw = _frameStartYaw + (_frameEndYaw - _frameStartYaw) * t;

            _cameraPitch = pitch;
            _cameraYaw = yaw;
            EditorCameraNode.LocalPosition = pos;
            EditorCameraNode.LocalRotation =
                Matrix4.CreateRotationX(_cameraPitch) * Matrix4.CreateRotationY(_cameraYaw);
            EditorCameraNode.UpdateWorldTransform(
                EditorCameraNode.Parent is GraphNode p ? p.WorldMatrix : Matrix4.Identity);
        }

        /// <summary>Adjust <paramref name="to"/> by ±2π so lerp takes the short arc from <paramref name="from"/>.</summary>
        private static float UnwrapAngleToward(float from, float to)
        {
            float delta = to - from;
            while (delta > MathF.PI) delta -= MathHelper.TwoPi;
            while (delta < -MathF.PI) delta += MathHelper.TwoPi;
            return from + delta;
        }

        private static bool TryCollectMeshWorldBounds(GraphNode node, out BoundingBox bounds)
            => VirtualEditor.Audit.EditorMeshFraming.TryCollectMeshWorldBounds(node, out bounds);

        private void PumpDeferred3dAfterPresent()
        {
            if (!_defer3dAfterPresent || GameManager.CineExportInProgress)
                return;
            if (GameRenderer == null || (EditorGlobals.CurrentGraph == null && CurrentScene.PreviewGraph == null))
            {
                _defer3dAfterPresent = false;
                return;
            }
            var cam = _deferred3dCamera ?? GetActiveCamera();
            GameGraph? graph = _deferred3dGraph ?? CurrentScene.PreviewGraph ?? EditorGlobals.CurrentGraph;
            if (cam == null || graph == null)
            {
                _defer3dAfterPresent = false;
                return;
            }
            // Land resizes queued during OnRender (Draw2D recording) even if the prior
            // record is still in flight — otherwise fullscreen Play never matches display
            // size and View FPS sticks at the ~80ms resize throttle.
            try { _rt?.ApplyPendingResize(); }
            catch (Exception ex) { global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] ApplyPendingResize: {ex.Message}"); }

            // Keep the pending flag if the previous record is still running so the next
            // present retries the kick (clearing early dropped frames when the GPU is light).
            if (GameRenderer is GameRenderer csharpBusy && csharpBusy.IsRenderTaskInFlight)
                return;

            // A play menu covers the world: keep the last 3D frame instead of re-rendering it.
            // Re-render once after a resize, or when no play frame exists yet.
            if (ProjectInfo.CurrentRunMode == RunMode.Playing && GameManager.ActiveInGameUI != null
                && _playFrameValid && _rt != null && _rt.Width == _playFrameW && _rt.Height == _playFrameH)
            {
                _defer3dAfterPresent = false;
                return;
            }

            _defer3dAfterPresent = false;

            if (GameRenderer is GameRendererRust rustBackend)
                GameRendererRust.BindCurrent(rustBackend);

            GraphNode? selectionAtKick = EditorGlobals.SelectedNode;
            try
            {
                TryApplySelectionOutline(_useDx12Deferred, _rt, cam);
                bool kicked;
                // Wait/bake/cull samples live inside GameRenderer when F9 capture is active.
                if (_useDx12Deferred && _dxCtx != null)
                {
                    GameRenderer.Render(_dxCtx, cam, graph);
                    kicked = true;
                }
                else if (_rt != null && GameRenderer is GameRenderer gr)
                    kicked = gr.TryRender(_rt, cam, graph);
                else if (_rt != null)
                {
                    GameRenderer.Render(_rt, cam, graph);
                    kicked = true;
                }
                else
                    kicked = false;

                if (kicked)
                {
                    if (ProjectInfo.CurrentRunMode == RunMode.Playing && _rt != null)
                    {
                        _playFrameValid = true;
                        _playFrameW = _rt.Width;
                        _playFrameH = _rt.Height;
                    }
                    // Selection may have advanced while this frame was queued — kick again.
                    if (!ReferenceEquals(EditorGlobals.SelectedNode, selectionAtKick))
                        _defer3dAfterPresent = true;
                }
                else
                {
                    // Skipped — keep deferring until a record actually starts.
                    _defer3dAfterPresent = true;
                }
            }
            catch (Exception ex)
            {
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] Deferred 3D: {ex.Message}");
                _defer3dAfterPresent = true;
            }
        }

        /// <summary>
        /// UE/Unity-style: during continuous resize, present a stretched last frame and only
        /// rebuild GPU targets when the splitter is released or the size has settled/throttled.
        /// </summary>
        private void TryCommitViewportResize(
            int width,
            int height,
            float renderScale,
            Action<int, int, float> commit,
            int currentW,
            int currentH)
        {
            if (width <= 0 || height <= 0)
                return;

            long now = Environment.TickCount64;
            bool sizeChanged = width != _pendingDisplayW || height != _pendingDisplayH;
            if (sizeChanged)
            {
                _pendingDisplayW = width;
                _pendingDisplayH = height;
                _lastPendingViewportChangeMs = now;
            }

            bool needsRebuild = width != currentW || height != currentH || currentW <= 0 || currentH <= 0;
            if (!needsRebuild)
            {
                _viewportResizeDeferred = false;
                return;
            }

            bool splitterDrag = ISplitter.AnyDragging || ISplitter.LayoutAnimating;
            bool throttled = (now - _lastRtResizeCommitMs) < ViewportResizeThrottleMs;
            bool unsettled = (now - _lastPendingViewportChangeMs) < ViewportResizeSettleMs;

            // First allocation must happen immediately; afterward defer while dragging / churning.
            bool allowCommit = currentW <= 0 || currentH <= 0
                || (!splitterDrag && !throttled && !unsettled);

            if (!allowCommit)
            {
                _viewportResizeDeferred = true;
                return;
            }

            commit(width, height, renderScale);
            _lastRtResizeCommitMs = now;
            _viewportResizeDeferred = false;
        }

        /// <summary>
        /// Kept for call sites that used to invalidate the idle cache. The viewport now
        /// re-records every frame, so this is a no-op.
        /// </summary>
        public void RequestViewportRefresh() { }

        private void TryApplySelectionOutline(bool useDx12, VulkanRTManager? rt, CameraComponent activeCam)
        {
            // Outline is recorded in the main Vulkan frame after ACES (see VulkanRasterManager).
        }

        /// <summary>
        /// Release the dedicated cinematic export render target and isolated raster manager.
        /// Safe to call mid-export when recreating the RT (does not tear down Scene View).
        /// </summary>
        public void ReleaseCinematicExportTarget()
        {
            // Dispose the export RasterManager *before* the RT it was bound to.
            if (GameRenderer is GameRenderer csharpRenderer)
                csharpRenderer.ReleaseIsolatedRasterManager(EditorGlobals.CurrentGraph);

            if (_exportRt == null)
                return;

            try
            {
                _exportRt.WaitIdle();
            }
            catch { }

            _exportRt.Dispose();
            _exportRt = null;
            _exportRtWidth = 0;
            _exportRtHeight = 0;
        }

        /// <summary>
        /// End-of-export cleanup: drop the export RT, then recreate Scene View GPU the same
        /// way a tab hide/show does. Export leaves FrameSync/fences in a state where deferred
        /// 3D only completes a few times/sec; ReleaseGpuResources is the proven heal.
        /// </summary>
        public void FinishCinematicExportSession()
        {
            ReleaseCinematicExportTarget();

            if (GameRenderer != null || _rt != null || _dxCtx != null)
            {
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[SceneView] Recreating Scene View GPU after cinematic export (FrameSync heal).");
                ReleaseGpuResources();
                _wasHiddenFromRender = false;
            }
        }

        /// <summary>
        /// Renders one export frame at the given resolution (3D + cinematic overlays) for MP4 export.
        /// Uses a dedicated offscreen target — never resizes or drives the visible Scene View.
        /// </summary>
        public bool TryCaptureCinematicExportFrame(int width, int height, out byte[] bgra, out int outW, out int outH)
        {
            bgra = Array.Empty<byte>();
            outW = outH = 0;

            if (GameRenderer == null || EditorGlobals.CurrentGraph == null)
                return false;

            if (GameManager.CineExportOverlayOnly)
            {
                return Vivid3D.Video.CineExportFrameCapture.TryCaptureOverlaysOnly(
                    width, height, out bgra, out outW, out outH);
            }

            var cam = GetActiveCamera();
            if (cam == null)
                return false;

            var graph = EditorGlobals.CurrentGraph;
            if (graph != null)
            {
                // ApplyTracksAtTime already Sought skeletal locals; force a bone-matrix pass so
                // BakeToECS / export skinning cannot draw bind pose for the first frames.
                graph.InvalidateTransformCache();
                graph.IsDirty = true;
                graph.UpdateAnimationMatrices();
            }

            float savedAspect = cam.AspectRatio;

            try
            {
                cam.AspectRatio = width / (float)Math.Max(1, height);
                var exportRt = EnsureExportRenderTarget(width, height);
                if (exportRt == null)
                    return false;

                if (GameRenderer is GameRendererRust rustBackend)
                {
                    GameRendererRust.BindCurrent(rustBackend);
                    GameRenderer.Wait();
                    _defer3dAfterPresent = false;
                    GameRenderer.Render(exportRt, cam, EditorGlobals.CurrentGraph);
                    GameRenderer.Wait();
                }
                else if (GameRenderer is GameRenderer csharpRenderer)
                {
                    RainWeatherSystem.SyncPostProcesses();
                    RainWeatherGpu.Activate(csharpRenderer.RasterManager?.RainGpu);
                    csharpRenderer.Wait();
                    _defer3dAfterPresent = false;
                    csharpRenderer.RenderIsolated(exportRt, cam, EditorGlobals.CurrentGraph);
                }
                else
                {
                    return false;
                }

                var sdr = exportRt.SdrOutputTex ?? exportRt.UiStableSdrTex ?? exportRt.RasterColorOutputTex;
                if (sdr == null)
                    return false;

                exportRt.CopySdrToUiStable();

                return Vivid3D.Video.CineExportFrameCapture.TryCaptureComposite(
                    exportRt.UiStableSdrTex ?? sdr, width, height, out bgra, out outW, out outH);
            }
            finally
            {
                cam.AspectRatio = savedAspect;
            }
        }

        private VulkanRTManager? EnsureExportRenderTarget(int width, int height)
        {
            if (_rt?.Context == null)
                return null;

            if (_exportRt != null && _exportRtWidth == width && _exportRtHeight == height)
                return _exportRt;

            // Only the export RT — never ReleaseGpuResources here (that nulls _rt).
            ReleaseCinematicExportTarget();
            if (_rt?.Context == null)
                return null;

            // toolPreview: private texture imports — must not steal Tex2D.VulkanTexture from
            // Scene View (that DestroyImage-on-dispose path permanently breaks rain/materials).
            _exportRt = new VulkanRTManager(_rt.Context, width, height, ownsContext: false, toolPreview: true);
            _exportRtWidth = width;
            _exportRtHeight = height;
            return _exportRt;
        }

        /// <summary>
        /// Stop deferred 3D / env callbacks and drain in-flight frames before GPU teardown.
        /// Call from S3DEditor.DestroyState before ReleaseSceneGpuResources / Dispose.
        /// </summary>
        public void BeginEditorTeardown()
        {
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[SceneView] BeginEditorTeardown");
            Vivid3D.Draw.GameRenderer.OnSceneRenderSettingsApplied -= NotifySceneEnvironmentChanged;
            LightWindow.AfterSwapchainPresent -= PumpDeferred3dAfterPresent;
            Vivid3D.Draw.VulkanRasterManager.CollectSelectionOutlineEntities = null;
            Vivid3D.Draw.VulkanRasterManager.RecordSelectionOutlinePass = null;
            Vivid3D.Draw.VulkanRasterManager.CaptureEditorOverlayProbes = null;
            Vivid3D.Draw.Particles.ParticleTextureGpu.ResolveIndex = null;
            Vivid3D.Draw.Particles.ParticleTextureGpu.DefaultGpuIndex = 0;
            try { Vivid3D.Draw.VulkanRasterManager.SuspendNativeRasterForTeardown(); } catch { }

            // Finish any in-flight frame while the RT is still fully valid.
            try { GameRenderer?.Wait(); }
            catch (Exception ex) { global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] Wait during teardown: {ex.Message}"); }
            try { LegacyGameRenderer?.WaitForGpuFrameComplete(); }
            catch { }

            // Then freeze bindless imports so dispose cannot LoadTexture (particle.png → 0xc0000409).
            try { _rt?.BeginDispose(); } catch { }
        }

        public void Dispose()
        {
            if (GameInput.EditorLookTick == TickEditorLook)
                GameInput.EditorLookTick = null;
            Vivid3D.Draw.GameRenderer.EditorCameraLooking = false;
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[SceneView] Dispose begin");
            ReleaseCinematicExportTarget();
            BeginEditorTeardown();

            try { _renderDropdown?.Dispose(); } catch { }
            _renderDropdown = null;

            // Block bindless imports before IBL rebind / GameRenderer dispose (was loading particle.png).
            try { _rt?.BeginDispose(); } catch { }

            try { DisposeIblResources(); }
            catch (Exception ex) { global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] DisposeIbl: {ex.Message}"); }

            try { _selectionOutline?.Dispose(); } catch { }
            _selectionOutline = null;

            global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[SceneView] disposing GameRenderer");
            try { GameRenderer?.Dispose(); }
            catch (Exception ex) { global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] GameRenderer dispose: {ex.Message}"); }
            GameRenderer = null;

            if (_rt != null)
            {
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[SceneView] disposing VulkanRTManager");
                if (VulkanRTManager.Current == _rt)
                    VulkanRTManager.Current = null;
                try { _rt.Dispose(); }
                catch (Exception ex) { global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneView] RT dispose: {ex.Message}"); }
                _rt = null;
            }

            try { _dxCtx?.Dispose(); } catch { }
            _dxCtx = null;
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[SceneView] Dispose done");
        }
    }
}
