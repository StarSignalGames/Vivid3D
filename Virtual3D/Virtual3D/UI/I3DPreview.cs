using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.Input;
using Virtual3D.UI;
using Virtual3D.World;
using VirtualEditor;
using VirtualEditor.Gizmos;
using VirtualEditor.UI;
using Font = Virtual3D.Draw.Font;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Self-contained embedded 3D viewport for editor tools (blend space, material preview, etc.).
    /// Uses the same Vulkan render + blit path as <see cref="SceneView"/>.
    /// </summary>
    public class I3DPreview : UIControl, IDisposable
    {
        private static readonly object _liveLock = new();
        private static readonly List<I3DPreview> _live = new();

        private VulkanRTManager? _rt;

        protected GraphNode? _cameraNode;
        protected GraphNode? _floorNode;
        protected GraphNode[]? _previewLights;
        private GraphNode? _targetNode;

        private float _orbitYaw = -90.0f;
        private float _orbitPitch = 20.0f;
        private float _orbitRadius = 12.0f; // default farther back for FX preview
        private Vector2 _lastMousePos;
        private bool _isOrbiting;

        /// <summary>Degrees swept by dragging the full width/height of the viewport.</summary>
        public float OrbitDegreesPerViewport { get; set; } = 180f;

        /// <summary>
        /// Lower pitch limit. Previews with a floor plane should keep this above zero — the
        /// floor is single sided, so orbiting underneath renders an empty (black) image.
        /// </summary>
        public float MinOrbitPitch { get; set; } = -89f;

        public float MaxOrbitPitch { get; set; } = 89f;

        /// <summary>
        /// When true, Omni/Translate/Rotate gizmos from <see cref="EditorGlobals"/> are rendered
        /// and receive mouse input before orbit camera (same classes as SceneView / S3DEditor).
        /// </summary>
        public bool EnableEditorGizmos { get; set; }

        /// <summary>Optional hook while a gizmo is dragging (e.g. sync FX instance from proxy node).</summary>
        public Action? OnGizmoTransformed { get; set; }

        /// <summary>
        /// Fired on LMB in empty space / floor when gizmos are enabled and no gizmo handle was hit.
        /// Used by the FX editor to clear the current selection.
        /// </summary>
        public Action? OnBackgroundClicked { get; set; }

        /// <summary>
        /// Viewport-local click. Return true to select an overlay (FX icon) and skip
        /// background-clear / orbit.
        /// </summary>
        public Func<Vector2, bool>? TryConsumeViewportClick { get; set; }

        public GraphNode? FloorNode => _floorNode;

        public GameGraph Graph { get; } = new GameGraph();
        public IGameRenderer? GameRenderer { get; private set; }
        public VulkanRTManager? RenderTarget => _rt;
        public CameraComponent? Camera { get; protected set; }
        public GraphNode? TargetNode => _targetNode;

        public float FOV { get; set; } = 45.0f;
        public float Near { get; set; } = 0.1f;
        public float Far { get; set; } = 100.0f;
        public Vector3 CameraTarget { get; set; } = Vector3.Zero;
        public bool ShowTriangleCount { get; set; }

        /// <summary>
        /// When false, never creates a GameRenderer / VulkanRTManager. Use for tools that must
        /// not fight the SceneView on the shared Vulkan device (Blend Space editor).
        /// </summary>
        public bool EnableGpuRendering { get; set; } = true;

        /// <summary>
        /// When true, the isolated preview renderer creates a GPU particle system
        /// (required for the Particle FX editor; off for mesh-only tool previews).
        /// </summary>
        public bool EnableParticles { get; set; }

        /// <summary>
        /// When true, preview frames stay at display rate even without orbit / LMB.
        /// Particle FX needs this so GPU sim and gizmos do not drop to the idle 12 Hz throttle.
        /// </summary>
        public bool LockDisplayRate { get; set; }

        private GameRenderer? LegacyGameRenderer => GameRendererRust.ResolveLegacy(GameRenderer);

        /// <summary>
        /// When true, embedded preview runs the ray-tracing + hybrid compose path instead of
        /// raster-only (required for <see cref="IPreviewView"/> RT material preview).
        /// </summary>
        protected bool EnableRaytracePass { get; set; }

        public I3DPreview()
        {
            ManagesOwnSize = true;
            BackgroundColor = new Vector4(0.05f, 0.05f, 0.06f, 1.0f);
            ClipsContent = true;
            lock (_liveLock) { _live.Add(this); }
            SetupDefaultScene();
        }

        /// <summary>
        /// Tear down GPU for tool previews that are not on-screen. Visible previews are kept so
        /// Blend Space (etc.) can stay live beside Scene View.
        /// </summary>
        public static void ReleaseAllGpuResources()
        {
            ReleaseHiddenGpuResources();
        }

        /// <summary>Release GPU only for previews whose window is hidden.</summary>
        public static void ReleaseHiddenGpuResources()
        {
            I3DPreview[] snap;
            lock (_liveLock) { snap = _live.ToArray(); }
            foreach (var p in snap)
            {
                if (p.IsVisibleInHierarchy)
                    continue;
                try { p.ReleaseGpuResources(); }
                catch (Exception ex) { Console.WriteLine($"[I3DPreview] ReleaseHidden: {ex.Message}"); }
            }
        }

        protected virtual void SetupDefaultScene()
        {
            _cameraNode = new GraphNode { Name = "PreviewCamera" };
            Camera = _cameraNode.AddComponent<CameraComponent>();
            Graph.AddRoot(_cameraNode);

            _floorNode = PrefabGen.CreateCube(10.0f);
            _floorNode.Name = "Floor";
            _floorNode.LocalScale = new Vector3(1, 0.01f, 1);
            _floorNode.LocalPosition = new Vector3(0, 0, 0);
            Graph.AddRoot(_floorNode);

            CreatePreviewLights();
            SetTargetNode(PrefabGen.CreateSphere(1.0f), fitCamera: true);
        }

        /// <summary>
        /// Default single key light for generic tool previews (blend space, FX, etc.).
        /// CastShadows=true forced traditional 1024³ cubemaps on the shared queue and tanked SceneView to ~4 FPS.
        /// </summary>
        protected virtual void CreatePreviewLights()
        {
            _previewLights = new GraphNode[1];
            var lightNode = new GraphNode { Name = "PreviewLight_0" };
            lightNode.AddComponent(new GameLight3D
            {
                Color = new Vector3(1.0f, 0.96f, 0.90f),
                Intensity = 8.0f,
                Range = 40.0f,
                CastShadows = false,
                EnableVolumetric = false
            });
            Graph.AddRoot(lightNode);
            _previewLights[0] = lightNode;
        }

        /// <summary>Reposition preview lights after the target mesh bounds change.</summary>
        protected virtual void LayoutPreviewLights(Vector3 center, float modelRadius)
        {
            if (_previewLights == null || _previewLights.Length == 0)
                return;

            float lightDistance = Math.Max(5.0f, modelRadius * 3.0f);
            float lightHeight = center.Y + modelRadius * 1.2f;

            // Key light above-front of the subject.
            _previewLights[0].LocalPosition = new Vector3(
                center.X + lightDistance * 0.55f,
                lightHeight,
                center.Z + lightDistance * 0.55f);

            var lightComponent = _previewLights[0].GetComponent<GameLight3D>();
            if (lightComponent != null)
                lightComponent.Range = lightDistance * 3.0f;
        }

        private float _previewRenderAccumulator;
        private const float PreviewRenderIntervalIdle = 1f / 12f;
        private const float PreviewRenderIntervalInteract = 1f / 60f;
        private bool _hasPreviewColor;
        private bool _previewCameraDirty;
        private bool _pendingPreviewRender;
        private bool _subscribedAfterPresent;
        private double _lastResizeSeconds;
        private int _lastRtW, _lastRtH;
        private double _continuousPreviewUntil;

        /// <summary>Invoked on the UI thread immediately before an isolated preview render.</summary>
        public Action? BeforePreviewRender { get; set; }

        /// <summary>
        /// Tear down the secondary GameRenderer / VulkanRTManager so SceneView is not left
        /// sharing the device with a dormant preview (and so RasterManager.Instance stays correct).
        /// </summary>
        public void ReleaseGpuResources()
        {
            try
            {
                GameRenderer?.Dispose();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[I3DPreview] GameRenderer dispose: {ex.Message}");
            }
            GameRenderer = null;

            try
            {
                _rt?.Dispose();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[I3DPreview] RT dispose: {ex.Message}");
            }
            _rt = null;
            _hasPreviewColor = false;
            _previewRenderAccumulator = 0f;
            _previewCameraDirty = false;
            _pendingPreviewRender = false;
            _lastRtW = _lastRtH = 0;

            if (_subscribedAfterPresent)
            {
                LightWindow.AfterSwapchainPresent -= PumpPreviewAfterPresent;
                _subscribedAfterPresent = false;
            }

            // Promote any surviving SceneView RasterManager after tool teardown.
            var surviving = VulkanRasterManager.FindForRt(VulkanRTManager.Current);
            if (surviving != null)
                VulkanRasterManager.PromoteInstance(surviving);
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            // Hidden tool windows must NOT ReleaseGpuResources here — teardown on the shared
            // device races SceneView. Release on window close / host explicit release only.
            if (!IsVisibleInHierarchy)
                return;

            base.OnUpdate(args);

            if (!EnableGpuRendering)
                return;

            EnsureAfterPresentHook();

            float dt = (float)args.Time;
            _previewRenderAccumulator += dt;
            EditorGlobals.CurrentGizmo?.Update(dt);

            // Absolute cursor orbit (MouseState.Delta is often 0 at uncapped editor update rates).
            UpdateOrbitFromInput();

            // Isolated preview records on a worker (SkipRaytracePass). Mutating the graph
            // while that task is in-flight races UpdateWorldTransform / BakeToECS (NRE).
            if (!IsPreviewRenderInFlight)
            {
                // This preview owns a private GameGraph, so nothing else starts its simulation tick.
                // Without this, _animationMatricesFresh latches true after the first bake and every
                // later UpdateAnimationMatrices() early-returns — world transforms (floor, FX, target)
                // stay frozen and the viewport renders empty until some other path forces a rebuild.
                Graph.BeginSimulationFrame();
                Graph.Update(GameManager.ScaledDeltaTime(dt));
                Graph.UpdateAnimationMatrices();
            }
            GameRenderer?.Update(dt);

            // Rate-limit by elapsed time only. Gating on "camera dirty / orbiting" re-armed every
            // frame, so an unchanged scene still cost 1000+ full preview renders per second.
            // LockDisplayRate (Particle FX) and continuous sim windows stay at display rate so
            // GPU particle steps and gizmo redraws do not fall to the idle 12 Hz throttle.
            bool interacting = LockDisplayRate || _isOrbiting || _previewCameraDirty;
            float interval = interacting ? PreviewRenderIntervalInteract : PreviewRenderIntervalIdle;
            double nowSec = Environment.TickCount64 / 1000.0;
            if (nowSec < _continuousPreviewUntil)
                _pendingPreviewRender = true;
            else if (!_hasPreviewColor || _previewRenderAccumulator >= interval)
                _pendingPreviewRender = true;
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            base.OnRender(renderer, font);

            if (!IsVisibleInHierarchy)
                return;

            if (Size.X <= 0 || Size.Y <= 0)
                return;

            if (!EnableGpuRendering)
            {
                renderer.DrawRect(Vector2.Zero, Size, new Vector4(0.08f, 0.08f, 0.1f, 1f), null);
                if (font != null)
                {
                    string label = _targetNode != null
                        ? $"Mesh: {_targetNode.Name}\n(3D preview disabled)"
                        : "3D preview disabled";
                    font.DrawString(renderer, label, new Vector2(12, 12), 0.7f, new Vector4(0.75f, 0.75f, 0.8f, 1f));
                }
                return;
            }

            if (GameRenderer == null)
                InitRendering((int)Size.X, (int)Size.Y);

            EnsureAfterPresentHook();

            var rt = _rt;
            if (rt == null || Camera == null || GameRenderer == null)
                return;

            int rw = Math.Max(1, (int)Size.X);
            int rh = Math.Max(1, (int)Size.Y);
            // Dock layout thrash used to Rebuild RTs every few seconds (feels like 0.2 FPS orbit).
            // Never resize mid-orbit — Size flicker + Resize fence waits destroy in-flight SDR.
            double now = Environment.TickCount64 / 1000.0;
            if (!_isOrbiting
                && (Math.Abs(rw - _lastRtW) >= 8 || Math.Abs(rh - _lastRtH) >= 8)
                && (now - _lastResizeSeconds) > 0.25)
            {
                if (GameRenderer is Virtual3D.Draw.GameRenderer csharpResize && !csharpResize.IsRenderTaskInFlight)
                {
                    csharpResize.WaitForPresentationComplete();
                    rt.Resize(rw, rh);
                    _lastRtW = rw;
                    _lastRtH = rh;
                    _lastResizeSeconds = now;
                    _hasPreviewColor = false;
                    _previewCameraDirty = true;
                    _pendingPreviewRender = true;
                }
            }

            if (!IsPreviewRenderInFlight)
            {
                if (_cameraNode != null && !Graph.Roots.Contains(_cameraNode))
                    Graph.AddRoot(_cameraNode);

                UpdateOrbitCamera();
            }
            if (Camera != null)
                Camera.AspectRatio = Size.X / Math.Max(1f, Size.Y);

            // SceneView pattern: blit last SDR during UI. Never record/submit Vulkan 3D here —
            // that shared the graphics queue with swapchain layout and made orbit appear ~1 FPS
            // while the editor Update loop still reported 1000+ FPS.
            Tex2D? previewTex = rt.SdrOutputTex ?? rt.UiStableSdrTex ?? rt.RasterColorOutputTex ?? rt.ColorOutputTex;
            if (_hasPreviewColor && previewTex != null)
            {
                renderer.DrawRect(
                    Vector2.Zero,
                    Size,
                    Vector4.One,
                    previewTex,
                    new Vector2(0, 0),
                    new Vector2(1, 1));
            }
            else
            {
                renderer.DrawRect(Vector2.Zero, Size, new Vector4(0.06f, 0.06f, 0.07f, 1f), null);
                _pendingPreviewRender = true;
            }

            if (ShowTriangleCount && font != null)
            {
                int tris = GameRenderer.LastActiveTriangleCount;
                if (tris > 0)
                {
                    font.DrawString(renderer, $"Preview tris: {tris:N0}", new Vector2(10, Size.Y - 22), 0.65f, new Vector4(0.3f, 1f, 0.5f, 1f));
                }
            }
        }

        private void EnsureAfterPresentHook()
        {
            if (_subscribedAfterPresent)
                return;
            LightWindow.AfterSwapchainPresent += PumpPreviewAfterPresent;
            _subscribedAfterPresent = true;
        }

        private void PumpPreviewAfterPresent()
        {
            if (!EnableGpuRendering || !IsVisibleInHierarchy)
                return;

            if (!_pendingPreviewRender)
                return;
            if (_rt == null || Camera == null || GameRenderer == null)
                return;
            if (Size.X <= 1f || Size.Y <= 1f)
                return;

            if (GameRenderer is Virtual3D.Draw.GameRenderer csharp && csharp.IsRenderTaskInFlight)
                return;

            _previewRenderAccumulator = 0f;
            if (!_isOrbiting)
                _previewCameraDirty = false;

            UpdateOrbitCamera();

            if (EnableEditorGizmos)
            {
                EnsureGizmoHooks();
                UpdateActiveGizmo();
                // Gizmo.Render does not use the GameRenderer instance — only Camera + SelectedNode.
                if (Camera != null && EditorGlobals.CurrentGizmo != null)
                    EditorGlobals.CurrentGizmo.Render(LegacyGameRenderer!, Camera);
            }

            try
            {
                BeforePreviewRender?.Invoke();

                if (GameRenderer is Virtual3D.Draw.GameRenderer csharpRenderer)
                    csharpRenderer.RenderIsolated(_rt, Camera, Graph);
                else
                {
                    GameRenderer.Render(_rt, Camera, Graph);
                    GameRenderer.Wait();
                }
                _hasPreviewColor = true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[I3DPreview] AfterPresent render failed: {ex.Message}");
            }

            // OnUpdate re-arms this on its own cadence (60 Hz interacting / 12 Hz idle).
            _pendingPreviewRender = false;
        }

        public virtual void SetTargetNode(GraphNode node, bool fitCamera = true)
        {
            if (_targetNode != null)
                Graph.RemoveRoot(_targetNode);

            _targetNode = node;
            _targetNode.LocalPosition = new Vector3(0, 1.0f, 0);
            NormalizeNodeScale(_targetNode);
            Graph.AddRoot(_targetNode);
            Graph.StructureDirty = true;
            Graph.IsDirty = true;

            if (fitCamera)
                UpdateSceneLayout();

            // Force the next preview frame to rebuild even if GameRenderer was null during load
            // (SceneView mutual-exclusion may have torn it down mid-edit).
            _hasPreviewColor = false;
            _previewCameraDirty = true;
            _pendingPreviewRender = true;
            GameRenderer?.InvalidateCache();
            Bake();
        }

        public void InvalidateRenderCache()
        {
            GameRenderer?.InvalidateCache();
            Graph.IsDirty = true;
            Graph.StructureDirty = true;
            _hasPreviewColor = false;
            _previewCameraDirty = true;
            _pendingPreviewRender = true;
        }

        /// <summary>
        /// Schedules another preview frame without invalidating the last blit (use while FX sim runs).
        /// </summary>
        public void RequestContinuousRender()
        {
            _pendingPreviewRender = true;
        }

        /// <summary>
        /// Keep preview renders at display rate while FX simulates (bypass idle 12 Hz throttle).
        /// </summary>
        public void BeginContinuousPreview(double untilUnixSeconds)
        {
            _continuousPreviewUntil = Math.Max(_continuousPreviewUntil, untilUnixSeconds);
            _pendingPreviewRender = true;
        }

        /// <summary>
        /// Ensure the active EditMode gizmo exists, is parented under this preview graph,
        /// and a redraw is scheduled (toolbar mode changes / FX selection).
        /// </summary>
        public void SyncEditorGizmos()
        {
            if (!EnableEditorGizmos || !IsVisibleInHierarchy)
                return;

            EnsureGizmoHooks();
            UpdateActiveGizmo();
            if (EditorGlobals.CurrentGizmo != null
                && EditorGlobals.SelectedNode != null
                && Camera != null)
            {
                // Gizmo.Render builds meshes + registers GizmoRoots; the GameRenderer arg is unused.
                var legacy = LegacyGameRenderer;
                EditorGlobals.CurrentGizmo.Render(legacy!, Camera);
            }

            _pendingPreviewRender = true;
            _previewCameraDirty = true;
        }

        /// <summary>
        /// Ensures the isolated preview renderer exists before GPU particle registration.
        /// </summary>
        public void EnsureRenderingInitialized()
        {
            if (!EnableGpuRendering || Size.X <= 1 || Size.Y <= 1)
                return;
            if (GameRenderer == null)
                InitRendering((int)Size.X, (int)Size.Y);
        }

        /// <summary>
        /// Drop the default preview mesh (sphere) and stage the camera/light for an origin-centered
        /// FX floor without re-running <see cref="UpdateSceneLayout"/> against a detached target.
        /// </summary>
        public void ClearTargetForFloorStage()
        {
            if (_targetNode != null)
            {
                Graph.RemoveRoot(_targetNode);
                _targetNode = null;
            }

            CameraTarget = Vector3.Zero;
            _orbitRadius = 12.0f;
            _orbitYaw = -90.0f;
            _orbitPitch = 20.0f;

            if (_previewLights != null && _previewLights.Length > 0)
            {
                _previewLights[0].LocalPosition = new Vector3(6f, 10f, 6f);
                var lightComponent = _previewLights[0].GetComponent<GameLight3D>();
                if (lightComponent != null)
                {
                    lightComponent.Range = 40f;
                    lightComponent.Intensity = 8f;
                    lightComponent.CastShadows = false;
                    lightComponent.EnableVolumetric = false;
                }
            }

            Graph.StructureDirty = true;
            Graph.IsDirty = true;
            InvalidateRenderCache();
        }

        public override void OnMouseDown(MouseButton button)
        {
            base.OnMouseDown(button);
            if (button != MouseButton.Left)
                return;

            // Template drags from the FX browser share LMB — do not start orbit.
            if (GameUI.DragData != null)
                return;

            if (EnableEditorGizmos && TryGizmoMouseDown(button))
            {
                _isOrbiting = false;
                return;
            }

            if (TryConsumeViewportClick?.Invoke(LocalMouseHit) == true)
            {
                _isOrbiting = false;
                return;
            }

            if (EnableEditorGizmos && IsBackgroundOrFloorClick())
                OnBackgroundClicked?.Invoke();

            _isOrbiting = true;
            _lastMousePos = LocalMouseHit;
            _pendingPreviewRender = true;
        }

        public override void OnMouseUp(MouseButton button)
        {
            base.OnMouseUp(button);
            if (button == MouseButton.Left)
            {
                _gizmoDragPausedOutside = false;
                if (EnableEditorGizmos && EditorGlobals.CurrentGizmo != null)
                {
                    bool wasDragging = EditorGlobals.CurrentGizmo.IsDragging;
                    EditorGlobals.CurrentGizmo.OnMouseUp(button);
                    if (wasDragging)
                        OnGizmoTransformed?.Invoke();
                }
                _isOrbiting = false;
            }
        }

        public override void OnMouseMove(Vector2 position)
        {
            base.OnMouseMove(position);

            if (EnableEditorGizmos && TryGizmoMouseMove())
            {
                OnGizmoTransformed?.Invoke();
                _previewCameraDirty = true;
                _pendingPreviewRender = true;
                return;
            }

            if (_isOrbiting)
                ApplyOrbitFromLocalMouse();
        }

        /// <summary>
        /// Cancels an orbit drag when the button was released outside this control.
        /// Must not apply rotation: <see cref="OnMouseMove"/> already consumes the movement
        /// once per frame, and applying here too spent the same delta twice.
        /// </summary>
        private void UpdateOrbitFromInput()
        {
            if (!GameInput.IsButtonDown((int)MouseButton.Left) && _isOrbiting)
                _isOrbiting = false;
        }

        /// <summary>
        /// LMB orbit from control-local cursor movement. Screen-space deltas were both
        /// double-counted and viewport-independent, which spun the camera several
        /// revolutions per second at editor frame rates.
        /// </summary>
        private void ApplyOrbitFromLocalMouse()
        {
            if (EnableEditorGizmos && EditorGlobals.CurrentGizmo?.IsDragging == true)
            {
                _lastMousePos = LocalMouseHit;
                return;
            }

            Vector2 current = LocalMouseHit;
            Vector2 delta = current - _lastMousePos;
            _lastMousePos = current;

            if (MathF.Abs(delta.X) < 1e-5f && MathF.Abs(delta.Y) < 1e-5f)
                return;

            // Re-entering the viewport or a cursor warp produces a single huge jump.
            float maxStep = MathF.Max(Size.X, Size.Y) * 0.5f;
            if (MathF.Abs(delta.X) > maxStep || MathF.Abs(delta.Y) > maxStep)
                return;

            // A full drag across the viewport sweeps a fixed arc, independent of size/frame rate.
            float yawPerPixel = OrbitDegreesPerViewport / MathF.Max(1f, Size.X);
            float pitchPerPixel = OrbitDegreesPerViewport / MathF.Max(1f, Size.Y);

            _orbitYaw += delta.X * yawPerPixel;
            _orbitPitch += delta.Y * pitchPerPixel;
            _orbitPitch = MathHelper.Clamp(_orbitPitch, MinOrbitPitch, MaxOrbitPitch);
            _previewCameraDirty = true;
            _pendingPreviewRender = true;
        }

        public override bool OnMouseWheel(Vector2 offset)
        {
            base.OnMouseWheel(offset);
            _orbitRadius -= offset.Y * 0.5f;
            _orbitRadius = Math.Max(0.5f, _orbitRadius);
            _previewCameraDirty = true;
            return true;
        }

        public override void Dispose()
        {
            if (_subscribedAfterPresent)
            {
                LightWindow.AfterSwapchainPresent -= PumpPreviewAfterPresent;
                _subscribedAfterPresent = false;
            }
            if (EnableEditorGizmos)
                ClearGizmoFromGraph();
            ReleaseGpuResources();
            lock (_liveLock) { _live.Remove(this); }
            base.Dispose();
        }

        private void EnsureGizmoHooks()
        {
            // Pin gizmo capture to THIS preview graph (not CurrentGraph, which SceneView may steal).
            if (!IsVisibleInHierarchy)
                return;
            EditorGlobals.CurrentGraph = Graph;
            var gizmoGraph = Graph;
            VulkanRasterManager.GetGizmoRoots = () => gizmoGraph.GizmoRoots;
        }

        private void ClearGizmoFromGraph()
        {
            if (EditorGlobals.CurrentGizmo?.RootNode != null)
                Graph.GizmoRoots.Remove(EditorGlobals.CurrentGizmo.RootNode);
            EditorGlobals.CurrentGizmo?.CancelDrag();
            EditorGlobals.CurrentGizmo = null;
            Graph.GizmoRoots.Clear();
        }

        private void UpdateActiveGizmo()
        {
            bool replace = EditorGlobals.EditMode switch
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

            if (EditorGlobals.EditMode == ObjectEditMode.Omni)
            {
                if (EditorGlobals.CurrentGizmo is not OmniGizmo)
                {
                    RemoveCurrentGizmoRoot();
                    EditorGlobals.CurrentGizmo = new OmniGizmo();
                }
            }
            else if (EditorGlobals.EditMode == ObjectEditMode.Translate)
            {
                if (EditorGlobals.CurrentGizmo is not TranslateGizmo)
                {
                    RemoveCurrentGizmoRoot();
                    EditorGlobals.CurrentGizmo = new TranslateGizmo();
                }
            }
            else if (EditorGlobals.EditMode == ObjectEditMode.Rotate)
            {
                if (EditorGlobals.CurrentGizmo is not RotateGizmo)
                {
                    RemoveCurrentGizmoRoot();
                    EditorGlobals.CurrentGizmo = new RotateGizmo();
                }
            }
            else if (EditorGlobals.EditMode == ObjectEditMode.Scale)
            {
                if (EditorGlobals.CurrentGizmo is not ScaleGizmo)
                {
                    RemoveCurrentGizmoRoot();
                    EditorGlobals.CurrentGizmo = new ScaleGizmo();
                }
            }
            else if (EditorGlobals.EditMode == ObjectEditMode.Align)
            {
                if (EditorGlobals.CurrentGizmo is not AlignGizmo)
                {
                    RemoveCurrentGizmoRoot();
                    EditorGlobals.CurrentGizmo = new AlignGizmo();
                }
            }
            else
            {
                RemoveCurrentGizmoRoot();
                EditorGlobals.CurrentGizmo = null;
            }
        }

        private void RemoveCurrentGizmoRoot()
        {
            if (EditorGlobals.CurrentGizmo?.RootNode != null)
                Graph.GizmoRoots.Remove(EditorGlobals.CurrentGizmo.RootNode);
        }

        private bool TryGizmoMouseDown(MouseButton button)
        {
            if (Camera == null || EditorGlobals.CurrentGizmo == null || EditorGlobals.SelectedNode == null)
                return false;

            EnsureGizmoHooks();
            UpdateActiveGizmo();
            if (EditorGlobals.CurrentGizmo == null)
                return false;

            // Gizmo may read Renderer statics; restore SceneView values afterwards.
            var prevView = Virtual3D.Draw.GameRenderer.ViewMatrix;
            var prevProj = Virtual3D.Draw.GameRenderer.ProjectionMatrix;
            var prevPos = Virtual3D.Draw.GameRenderer.CameraPosition;
            float prevNear = Virtual3D.Draw.GameRenderer.NearPlane;
            float prevFar = Virtual3D.Draw.GameRenderer.FarPlane;
            Camera.ApplyToRenderer();
            try
            {
                Vector2 viewportMouse = LocalMouseHit;
                Vector2 viewportSize = Size;
                return EditorGlobals.CurrentGizmo.OnMouseDown(button, viewportMouse, Camera, viewportSize);
            }
            finally
            {
                Virtual3D.Draw.GameRenderer.ViewMatrix = prevView;
                Virtual3D.Draw.GameRenderer.ProjectionMatrix = prevProj;
                Virtual3D.Draw.GameRenderer.CameraPosition = prevPos;
                Virtual3D.Draw.GameRenderer.NearPlane = prevNear;
                Virtual3D.Draw.GameRenderer.FarPlane = prevFar;
            }
        }

        private bool _gizmoDragPausedOutside;

        private bool TryGizmoMouseMove()
        {
            if (Camera == null || EditorGlobals.CurrentGizmo == null)
                return false;

            var gizmo = EditorGlobals.CurrentGizmo;
            if (!gizmo.IsDragging && !GameInput.IsButtonDown((int)MouseButton.Left))
            {
                _gizmoDragPausedOutside = false;
                return false;
            }

            if (gizmo.IsDragging && !GameInput.IsButtonDown((int)MouseButton.Left))
            {
                gizmo.OnMouseUp(MouseButton.Left);
                _gizmoDragPausedOutside = false;
                return false;
            }

            Vector2 localMouse = LocalMouseHit;
            Vector2 viewportSize = Size;
            bool inside = localMouse.X >= 0f && localMouse.X <= viewportSize.X
                && localMouse.Y >= 0f && localMouse.Y <= viewportSize.Y
                && viewportSize.X > 1f && viewportSize.Y > 1f;

            if (!inside)
            {
                if (gizmo.IsDragging)
                    _gizmoDragPausedOutside = true;
                return gizmo.IsDragging;
            }

            if (gizmo.IsDragging && _gizmoDragPausedOutside)
            {
                gizmo.ReanchorDrag(localMouse, Camera, viewportSize);
                _gizmoDragPausedOutside = false;
            }

            Vector2 delta = new Vector2(GameInput.MouseDeltaX, GameInput.MouseDeltaY);
            gizmo.OnMouseMove(localMouse, delta, Camera, viewportSize);
            return gizmo.IsDragging;
        }

        /// <summary>
        /// True when the click is empty space or the floor plane (not a selectable scene object).
        /// </summary>
        private bool IsBackgroundOrFloorClick()
        {
            if (Camera == null)
                return true;

            // MousePick takes Camera — do not ApplyToRenderer (pollutes SceneView statics).
            var hit = Graph.MousePick(LocalMouseHit.X, LocalMouseHit.Y, Camera, Size, onlyGizmos: false);
            if (!hit.Hit || hit.HitNode == null)
                return true;

            if (ReferenceEquals(hit.HitNode, _floorNode) ||
                string.Equals(hit.HitNode.Name, "Floor", StringComparison.Ordinal))
                return true;

            // Lights / camera / gizmos are not FX selection targets — treat as background clear.
            if (hit.HitNode.Name.StartsWith("PreviewLight_", StringComparison.Ordinal) ||
                hit.HitNode.Name == "PreviewCamera" ||
                hit.HitNode.Name.Contains("Gizmo", StringComparison.Ordinal))
                return true;

            return false;
        }

        private void InitRendering(int width, int height)
        {
            var prevRenderer = Virtual3D.Draw.GameRenderer.Current;
            var prevRT = VulkanRTManager.Current;
            var prevRaster = VulkanRasterManager.FindForRt(prevRT)
                ?? prevRenderer?.RasterManager;

            if (_rt == null)
            {
                var ctx = Virtual3D.Vulkan.VulkanEngine.Context;
                // toolPreview: private texture slots — never overwrite shared Tex2D.VulkanTexture.
                _rt = new VulkanRTManager(ctx, width, height, ownsContext: false, toolPreview: true);
            }

            GameRenderer = CreateSceneRenderer();
            Renderer.Initialize(width, height);

            if (GameRenderer is Virtual3D.Draw.GameRenderer csharp)
            {
                // Critical: preview must not run full PP/raytrace on the shared FrameSync,
                // and must Bake against THIS RT — ambient Current is usually SceneView.
                // MinimalToolPreview: no PBR sky / clouds / god rays (SceneView globals).
                csharp.SkipRaytracePass = !EnableRaytracePass;
                csharp.MinimalToolPreview = true;
                Console.WriteLine($"[I3DPreview] Isolated preview renderer (SkipRaytracePass={csharp.SkipRaytracePass}).");
                csharp.EnableParticles = EnableParticles;
                csharp.Upscaling = Virtual3D.Draw.GameRenderer.UpScalingType.None;
                csharp.WithRenderContext(_rt, () =>
                {
                    csharp.Bake(Graph, _rt);
                    _rt.WaitForTexturesECS(csharp.World);
                });
            }
            else
            {
                Bake();
            }

            // Restore SceneView globals — CreateSceneRenderer() sets GameRenderer.Current = this.
            Virtual3D.Draw.GameRenderer.Current = prevRenderer;
            VulkanRTManager.Current = prevRT;
            if (prevRaster != null)
                VulkanRasterManager.PromoteInstance(prevRaster);

            // No IBL for tool previews — SceneView owns the environment.

            if (_cameraNode != null && Camera != null)
                Camera.AspectRatio = (float)width / height;
        }

        private static IGameRenderer CreateSceneRenderer()
        {
            return new Virtual3D.Draw.GameRenderer();
        }

        public void Bake()
        {
            if (GameRenderer == null || _rt == null)
                return;

            if (GameRenderer is Virtual3D.Draw.GameRenderer csharp)
            {
                csharp.WithRenderContext(_rt, () =>
                {
                    csharp.Bake(Graph, _rt);
                    _rt.WaitForTexturesECS(csharp.World);
                });
            }
            else
            {
                GameRenderer.Bake(Graph);
                _rt.WaitForTexturesECS(GameRenderer.World);
            }
        }

        private bool IsPreviewRenderInFlight =>
            GameRenderer is Virtual3D.Draw.GameRenderer csharp && csharp.IsRenderTaskInFlight;

        private void UpdateOrbitCamera()
        {
            var cameraNode = _cameraNode;
            var camera = Camera;
            if (cameraNode == null || camera == null)
                return;

            float rX = MathHelper.DegreesToRadians(_orbitYaw);
            float rY = MathHelper.DegreesToRadians(_orbitPitch);
            Vector3 cameraPosition = CameraTarget + new Vector3(
                (float)(_orbitRadius * Math.Cos(rY) * Math.Cos(rX)),
                (float)(_orbitRadius * Math.Sin(rY)),
                (float)(_orbitRadius * Math.Cos(rY) * Math.Sin(rX)));

            cameraNode.LocalPosition = cameraPosition;
            var view = Matrix4.LookAt(cameraPosition, CameraTarget, Vector3.UnitY);
            cameraNode.LocalRotation = Matrix4.Invert(view).ClearTranslation();
            camera.FieldOfView = FOV;
            camera.NearPlane = Near;
            camera.FarPlane = Far;
            // Do NOT ApplyToRenderer() here — that writes GameRenderer statics / Current
            // (SceneView) and permanently pollutes the main viewport while this tool is open.
            //
            // UpdateAnimationMatrices() early-returns once the graph is marked fresh for the
            // frame, which left GetViewMatrix() reading a world matrix baked before this orbit
            // step. Refresh the camera root directly so the view matches the pose we just set.
            cameraNode.UpdateWorldTransform(Matrix4.Identity);
            Graph.UpdateAnimationMatrices();
        }

        private void UpdateSceneLayout()
        {
            if (_targetNode == null)
                return;

            // Layout runs outside the simulation tick, so the fresh flag may already be set for
            // this frame; clear it or the bounds below are read from pre-bake world matrices.
            Graph.BeginSimulationFrame();
            Graph.UpdateAnimationMatrices();

            BoundingBox bounds = CalculateBounds(_targetNode);
            Vector3 center = (bounds.Max + bounds.Min) * 0.5f;
            Vector3 size = bounds.Max - bounds.Min;

            CameraTarget = center;
            float modelRadius = size.Length * 0.5f;
            _orbitRadius = Math.Max(9.5f, modelRadius * 2.5f + 7.0f);

            if (_floorNode != null)
            {
                float floorSize = Math.Max(15.0f, Math.Max(size.X, size.Z) * 4.0f);
                _floorNode.LocalScale = new Vector3(floorSize / 10.0f, 0.01f, floorSize / 10.0f);
                _floorNode.LocalPosition = new Vector3(center.X, bounds.Min.Y - 1.5f - 0.05f, center.Z);
            }

            LayoutPreviewLights(center, modelRadius);

            Graph.BeginSimulationFrame();
            Graph.UpdateAnimationMatrices();
        }

        private static void NormalizeNodeScale(GraphNode node)
        {
            if (node.Name == "ImportedRoot" && node.LocalScale.X > 50.0f)
                node.LocalScale = new Vector3(0.01f);
        }

        private static BoundingBox CalculateBounds(GraphNode node)
        {
            Vector3 min = new Vector3(float.MaxValue);
            Vector3 max = new Vector3(float.MinValue);
            bool hasAnyPoints = false;

            void Traverse(GraphNode current)
            {
                foreach (var component in current.Components)
                {
                    Mesh? mesh = component switch
                    {
                        StaticMeshComponent smc => smc.Mesh,
                        SkeletalMeshComponent skmc => skmc.Mesh,
                        _ => null
                    };

                    if (mesh == null)
                        continue;

                    BoundingBox worldAABB = mesh.LocalAABB.Transform(current.WorldMatrix);
                    min = Vector3.ComponentMin(min, worldAABB.Min);
                    max = Vector3.ComponentMax(max, worldAABB.Max);
                    hasAnyPoints = true;
                }

                foreach (var child in current.Children.OfType<GraphNode>())
                    Traverse(child);
            }

            Traverse(node);
            return hasAnyPoints
                ? new BoundingBox(min, max)
                : new BoundingBox(new Vector3(-0.5f), new Vector3(0.5f));
        }
    }
}
