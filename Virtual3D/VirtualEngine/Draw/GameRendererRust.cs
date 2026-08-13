using System;
using System.Runtime.InteropServices;
using Virtual3D.ECS;
using Virtual3D.World;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Rust-backed renderer with the same public surface as <see cref="GameRenderer"/>.
    /// Each instance method dispatches to VirtualRust.dll; heavy GPU work still runs through
    /// a host bridge until the pipeline is ported into Rust.
    /// </summary>
    public sealed class GameRendererRust : IGameRenderer
    {
        private readonly IntPtr _rust;
        private readonly GCHandle _selfHandle;
        private readonly GameRenderer _engine = new GameRenderer();

        /// <summary>
        /// Embedded C# renderer used for GPU work during the Rust migration.
        /// Gizmos and other code that still require <see cref="GameRenderer"/> should use this.
        /// </summary>
        internal GameRenderer LegacyEngine => _engine;

        private readonly VirtualRustIO.GameRendererHostFn _hostBake;
        private readonly VirtualRustIO.GameRendererHostFn _hostSyncFromGraph;
        private readonly VirtualRustIO.GameRendererHostSyncFrameFn _hostSyncFrameToHost;
        private readonly VirtualRustIO.GameRendererHostRenderFn _hostRender;
        private readonly VirtualRustIO.GameRendererHostFn _hostWait;
        private readonly VirtualRustIO.GameRendererHostFn _hostDispose;
        private readonly VirtualRustIO.GameRendererHostEnsureResourcesFn _hostEnsureResources;

        private GameGraph? _pendingGraph;
        private VulkanRTManager? _pendingRt;
        private CameraComponent? _pendingCamera;

        private static readonly System.Collections.Generic.List<GameRendererRust> _instances = new();
        private static int _hostRenderConfirmLogged;

        public static GameRendererRust? Current { get; private set; }

        public static void BindCurrent(GameRendererRust? instance) => Current = instance;

        public static GameRenderer? ResolveLegacy(IGameRenderer? renderer) =>
            renderer is GameRendererRust rust ? rust.LegacyEngine : renderer as GameRenderer;

        public GameRendererRust()
        {
            if (!VirtualRustIO.IsAvailable)
                throw new InvalidOperationException($"VirtualRustIO is not available. {VirtualRustIO.AvailabilityFailure}");

            _selfHandle = GCHandle.Alloc(this);
            IntPtr selfPtr = GCHandle.ToIntPtr(_selfHandle);

            _hostBake = HostBake;
            _hostSyncFromGraph = HostSyncFromGraph;
            _hostSyncFrameToHost = HostSyncFrameToHost;
            _hostRender = HostRender;
            _hostWait = HostWait;
            _hostDispose = HostDispose;
            _hostEnsureResources = HostEnsureResources;

            var vtable = new VirtualRustIO.GameRendererHostVtable
            {
                UserData = selfPtr,
                Bake = Marshal.GetFunctionPointerForDelegate(_hostBake),
                SyncFromGraph = Marshal.GetFunctionPointerForDelegate(_hostSyncFromGraph),
                SyncFrameToHost = Marshal.GetFunctionPointerForDelegate(_hostSyncFrameToHost),
                Render = Marshal.GetFunctionPointerForDelegate(_hostRender),
                Wait = Marshal.GetFunctionPointerForDelegate(_hostWait),
                Dispose = Marshal.GetFunctionPointerForDelegate(_hostDispose),
                EnsureResources = Marshal.GetFunctionPointerForDelegate(_hostEnsureResources),
            };

            _rust = VirtualRustIO.GameRenderer_Create(ref vtable);
            if (_rust == IntPtr.Zero)
                throw new InvalidOperationException("GameRenderer_Create returned null.");

            lock (_instances)
                _instances.Add(this);

            BindCurrent(this);
            VirtualRustIO.GameRenderer_SetCurrent(_rust);
            SyncStaticConfigToRust();
            _engine.UseRustFrameLifecycle = true;
        }

        public ECSWorld World => _engine.World;
        public bool HasAnyRTNodes => _engine.HasAnyRTNodes;
        public bool HasSkeletalNodes => _engine.HasSkeletalNodes;
        public System.Collections.Generic.List<PostProcess> InstancePostProcesses => _engine.InstancePostProcesses;
        public System.Collections.Generic.Dictionary<GameRenderer.UpScalingType, IUpscaler> Upscalers => _engine.Upscalers;
        public VulkanRasterManager? RasterManager => _engine.RasterManager;
        Virtual3D.Graphics.IRasterManager? IGameRenderer.RasterManager => _engine.RasterManager;
        public bool IsRustBackend => true;
        public string BackendName => "Rust";

        public GameRenderer.UpScalingType Upscaling
        {
            get => (GameRenderer.UpScalingType)VirtualRustIO.GameRenderer_GetUpscaling(_rust);
            set
            {
                VirtualRustIO.GameRenderer_SetUpscaling(_rust, (int)value);
                _engine.Upscaling = value;
            }
        }

        public int LastActiveTriangleCount => _engine.LastActiveTriangleCount;
        public int LastOdoFrontierTriangleCount => _engine.LastOdoFrontierTriangleCount;
        public int LastMaxActiveLodIndex => _engine.LastMaxActiveLodIndex;
        public int LastActiveUniqueLodCount => _engine.LastActiveUniqueLodCount;
        public int LastSceneMaxLodLevels => _engine.LastSceneMaxLodLevels;
        public int LastOdoCandidateCount => _engine.LastOdoCandidateCount;
        public int LastOdoRegisteredClusterCount => _engine.LastOdoRegisteredClusterCount;
        public string LastOdoSkipSummary => _engine.LastOdoSkipSummary;

        public float RenderScale
        {
            get => VirtualRustIO.GameRenderer_GetRenderScale(_rust);
            set => _engine.RenderScale = value;
        }

        public void Bake(GameGraph graph)
        {
            _pendingGraph = graph;
            VirtualRustIO.GameRenderer_Bake(_rust);
        }

        public void SyncFromGraph(GameGraph graph)
        {
            _pendingGraph = graph;
            VirtualRustIO.GameRenderer_SyncFromGraph(_rust);
        }

        public void Update(float dt)
        {
            _engine.Update(dt);
            VirtualRustIO.GameRenderer_Update(_rust, dt);
        }

        public void Wait()
        {
            VirtualRustIO.GameRenderer_Wait(_rust);
        }

        public void WaitForPresentationComplete() => _engine.WaitForPresentationComplete();

        public Virtual3D.Graphics.TimelineSemaphore? GetRenderFinishedSemaphore()
            => _engine.GetRenderFinishedSemaphore();

        public ulong GetRenderFinishedTimelineValue()
            => _engine.GetRenderFinishedTimelineValue();

        public void Render(Virtual3D.Graphics.IRenderContext ctx, CameraComponent camera, GameGraph graph)
        {
            if (ctx is not VulkanRTManager rt)
                throw new ArgumentException("Render currently requires a VulkanRTManager IRenderContext.", nameof(ctx));
            Render(rt, camera, graph);
        }

        public void Render(VulkanRTManager rt, CameraComponent camera, GameGraph graph)
        {
            _pendingRt = rt;
            _pendingCamera = camera;
            _pendingGraph = graph;

            VirtualRustIO.GameRenderer_SetCameraPlanes(_rust, camera.NearPlane, camera.FarPlane, camera.FieldOfView);
            VirtualRustIO.GameRenderer_SetJitter(_rust, GameRenderer.CurrentJitter.X, GameRenderer.CurrentJitter.Y);

            var parameters = new VirtualRustIO.GameRendererRenderParams
            {
                RtHandle = rt != null ? (ulong)rt.GetHashCode() : 0,
                CameraHandle = (ulong)camera.GetHashCode(),
                GraphHandle = graph != null ? (ulong)graph.GetHashCode() : 0,
            };

            VirtualRustIO.GameRenderer_Render(_rust, ref parameters);
        }

        public void InvalidateCache()
        {
            VirtualRustIO.GameRenderer_InvalidateCache(_rust);
            _engine.InvalidateCache();
        }

        public void SetRenderScale(float scale, int width, int height)
        {
            VirtualRustIO.GameRenderer_SetRenderScale(_rust, scale, width, height);
            _engine.SetRenderScale(scale, width, height);
        }

        public void ToggleUpscaling()
        {
            _engine.ToggleUpscaling();
            VirtualRustIO.GameRenderer_SetUpscaling(_rust, (int)_engine.Upscaling);
        }

        public void Dispose()
        {
            VirtualRustIO.GameRenderer_DisposeHost(_rust);
            VirtualRustIO.GameRenderer_Destroy(_rust);
            _engine.Dispose();

            if (_selfHandle.IsAllocated)
                _selfHandle.Free();

            lock (_instances)
                _instances.Remove(this);

            if (Current == this)
                Current = null;
        }

        private void SyncStaticConfigToRust()
        {
            var config = new VirtualRustIO.GameRendererConfig
            {
                DisableCommandCache = GameRenderer.DisableCommandCache ? 1u : 0u,
                EnableEditorGpuCull = GameRenderer.EnableEditorGpuCull ? 1u : 0u,
                EnableShadowMapCache = GameRenderer.EnableShadowMapCache ? 1u : 0u,
                HalfResShading = GameRenderer.HalfResShading ? 1u : 0u,
                HalfResResolve = GameRenderer.HalfResResolve ? 1u : 0u,
                ResolveTileSkip = GameRenderer.ResolveTileSkip ? 1u : 0u,
                GpuDrivenInstances = GameRenderer.GpuDrivenInstances ? 1u : 0u,
                MeshLodEnabled = GameRenderer.MeshLodEnabled ? 1u : 0u,
                EnableEmissiveBloom = GameRenderer.EnableEmissiveBloom ? 1u : 0u,
                EmissiveBloomIntensity = GameRenderer.EmissiveBloomIntensity,
                EmissiveBloomBlurRadius = GameRenderer.EmissiveBloomBlurRadius,
                EmissiveBloomBlurPasses = GameRenderer.EmissiveBloomBlurPasses,
                EmissiveBloomBoost = GameRenderer.EmissiveBloomBoost,
                EmissiveBloomThreshold = GameRenderer.EmissiveBloomThreshold,
            };
            VirtualRustIO.GameRenderer_SetConfig(ref config);
        }

        private void BridgeLegacyStatics()
        {
            GameRenderer.Current = _engine;
        }

        private static GameRendererRust FromHandle(IntPtr userData)
        {
            var handle = GCHandle.FromIntPtr(userData);
            return (GameRendererRust)handle.Target!;
        }

        private void HostSyncFrameToHost(IntPtr userData, int frameIndex, int frameCount)
        {
            var self = FromHandle(userData);
            self.BridgeLegacyStatics();
            GameRenderer.FrameIndex = frameIndex;
            GameRenderer.FrameCount = frameCount;
        }

        private void HostBake(IntPtr userData)
        {
            var self = FromHandle(userData);
            self.BridgeLegacyStatics();
            if (self._pendingGraph != null)
                self._engine.Bake(self._pendingGraph);
        }

        private void HostSyncFromGraph(IntPtr userData)
        {
            var self = FromHandle(userData);
            self.BridgeLegacyStatics();
            if (self._pendingGraph != null)
                self._engine.SyncFromGraph(self._pendingGraph);
        }

        private void HostRender(IntPtr userData, ref VirtualRustIO.GameRendererRenderParams parameters)
        {
            var self = FromHandle(userData);
            self.BridgeLegacyStatics();
            GameRendererRust.BindCurrent(self);
            if (System.Threading.Interlocked.CompareExchange(ref _hostRenderConfirmLogged, 1, 0) == 0)
                Console.WriteLine("[GameRendererRust] HostRender bridge active — GameRendererRust.Current set for Rust raster dispatch.");

            if (self._pendingRt != null && self._pendingCamera != null && self._pendingGraph != null)
            {
                self._engine.Render(self._pendingRt, self._pendingCamera, self._pendingGraph);
                VirtualRustIO.GameRenderer_SetHasAnyRtNodes(self._rust, self._engine.HasAnyRTNodes);
            }

            _ = parameters;
        }

        private void HostWait(IntPtr userData)
        {
            var self = FromHandle(userData);
            self._engine.Wait();
        }

        private void HostDispose(IntPtr userData)
        {
            _ = FromHandle(userData);
        }

        private void HostEnsureResources(IntPtr userData, int width, int height)
        {
            _ = FromHandle(userData);
            _ = width;
            _ = height;
        }
    }
}
