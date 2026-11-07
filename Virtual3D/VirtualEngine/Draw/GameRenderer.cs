global using Renderer = Virtual3D.Draw.GameRenderer;
using Virtual3D.World;
using System.Collections.Generic;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using System;
using Virtual3D.ECS;
using Virtual3D.Core;
using Virtual3D.Draw.Particles;

namespace Virtual3D.Draw
{
    /// <summary>Whole-scene viewport shading chosen from the editor Render menu.</summary>
    public enum ViewportRenderMode
    {
        Wireframe = 0,
        Shaded = 1,
        TexturedLit = 2,
        NormalCheck = 3
    }

    /// <summary>Tools → Settings → Flux LOD. Each value fixes the cook and the on-screen error.</summary>
    public enum FluxLodQuality
    {
        HighPerformance = 0,
        Performance = 1,
        Quality = 2,
        HighQuality = 3
    }

    /// <summary>
    /// Modern renderer that manages the ECS-driven rasterization pipeline.
    /// Replaces the legacy HyRenderer with an optimized ECS architecture.
    /// </summary>
    public class GameRenderer : IGameRenderer
    {
        private ECSWorld _ecsWorld = new ECSWorld();
        private int _width, _height;
        private int _renderWidth, _renderHeight;

        // --- Backing fields for instance state ---
        private float _nearPlane = 0.1f;
        private float _farPlane = 1000.0f;
        private float _currentFOV = 60.0f;
        private volatile int _frameCount = 0;
        private float _renderScale = 1.0f;
        private Vector2 _currentJitter = Vector2.Zero;
        /// <summary>Halton sub-pixel offset in render pixels [−0.5, +0.5] — FSR dispatch jitterOffset.</summary>
        private Vector2 _currentJitterPixels = Vector2.Zero;
        private IUpscaler? _currentUpscaler;
        private System.Threading.Tasks.Task? _activeRenderTask = null;
        /// <summary>Set at the start of Dispose so no new frame is kicked while teardown runs.</summary>
        private volatile bool _disposing;
        // Overlaps GPU fence waits with CPU setup; must be awaited before RenderECS/DispatchPostProcessing reset those fences.
        private System.Threading.Tasks.Task? _framePreWaitTask;
        private readonly RenderFrameSnapshot?[] _cachedSnapshots = new RenderFrameSnapshot?[2];
        private volatile int _dirtyBakeFrames = 0;
        private volatile int _cacheReuseAllowedAfterFrame = 0;
        private VulkanRasterManager? _rasterManager;
        private VulkanRasterManager? _isolatedRasterManager;
        /// <summary>Raster manager bound to the RT being rendered this frame (scene vs export).</summary>
        private VulkanRasterManager? _renderRasterManager;
        private VulkanRasterManager? Rm => _renderRasterManager ?? _rasterManager;

        /// <summary>Rewrite material CombinedImageSamplers after FSR mip-bias sampler recreate.</summary>
        public void RefreshMaterialSamplersForFsrBias() => Rm?.RefreshMaterialSamplersForFsrBias();

        /// <summary>Concrete Vulkan raster manager (particles / custom resolve still Vulkan-bound).</summary>
        public VulkanRasterManager? RasterManager => _renderRasterManager ?? _rasterManager;
        private Virtual3D.Graphics.DX12.RasterManagerDX12? _rasterManagerDx12;
        private Virtual3D.Graphics.DX12.RenderContextDX12? _renderContextDx12;
        Virtual3D.Graphics.IRasterManager? Virtual3D.Draw.IGameRenderer.RasterManager =>
            (Virtual3D.Graphics.IRasterManager?)_rasterManagerDx12 ?? _rasterManager;
        public bool IsRustBackend => false;
        public string BackendName => "C#";

        /// <summary>When true, frame index/count are owned by GameRendererRust (VirtualRust.dll).</summary>
        internal bool UseRustFrameLifecycle { get; set; }

        private static readonly List<GameRenderer> _instances = new List<GameRenderer>();

        /// <summary>
        /// Bumped on <see cref="InvalidateCache"/> / <see cref="InvalidateAllCaches"/>.
        /// SceneView uses this to know a re-record is required even when the camera is idle.
        /// </summary>
        private static long _contentEpoch;
        public static long ContentEpoch => System.Threading.Volatile.Read(ref _contentEpoch);

        public static void InvalidateAllCaches()
        {
            lock (_instances)
            {
                foreach (var r in _instances)
                {
                    r.InvalidateCache();
                }
            }
        }

        /// <summary>
        /// RenderKind flip: rebuild deferred pool / RT BLAS on the next frames without joining
        /// the in-flight render task (InvalidateAllCaches waits and freezes the editor when RT
        /// fence waits are slow).
        /// </summary>
        public static void NotifyRenderKindChanged()
        {
            lock (_instances)
            {
                foreach (var r in _instances)
                {
                    System.Threading.Interlocked.Increment(ref _contentEpoch);
                    System.Threading.Volatile.Write(ref r._cachedSnapshots[0], null);
                    System.Threading.Volatile.Write(ref r._cachedSnapshots[1], null);
                    r._cacheReuseAllowedAfterFrame = r._frameCount + 4;
                    r._dirtyBakeFrames = Math.Max(r._dirtyBakeFrames, 4);
                    // Flag-only: do not ClearResolveInstancePool on the UI thread (races the
                    // render task). UpdateResolveBuffers rebuilds on the next record.
                    r.Rm?.RequestResolveRebuild();
                }
            }
        }

        /// <summary>Force SceneView / play renderers to re-bake GPU resources for a few frames (e.g. after lightmap bake).</summary>
        public static void ForceDirtyBakeFramesAll(int frames)
        {
            lock (_instances)
            {
                foreach (var r in _instances)
                    r.ForceDirtyBakeFrames(frames);
            }
        }

        public void ForceDirtyBakeFrames(int frames)
        {
            if (frames < 1)
                return;
            _dirtyBakeFrames = Math.Max(_dirtyBakeFrames, frames);
            InvalidateCache();
        }

        /// <summary>
        /// Drop GPU mesh atlases and per-mesh buffers after a scene is cleared or replaced
        /// so reloads do not leak packed geometry until the atlas overflows.
        /// </summary>
        /// <summary>1.5s — infinite raster fence waits froze AMD drivers on Depot→NYBridge reload.</summary>
        private const ulong SceneReloadFenceTimeoutNs = 1_500_000_000UL;

        public static void ReleaseSceneGpuResources()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[GameRenderer] ReleaseSceneGpuResources: begin (drain + teardown)");
            lock (_instances)
            {
                foreach (var r in _instances)
                {
                    r.WaitForActiveRenderTask();
                    try
                    {
                        // Bounded — ulong.MaxValue hung until TDR when a Depot fence never signaled.
                        if (r.RasterManager != null)
                        {
                            if (!r.RasterManager.WaitForFrameGpuComplete(0, SceneReloadFenceTimeoutNs))
                                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[GameRenderer] ReleaseSceneGpuResources: raster fence 0 timed out");
                            if (!r.RasterManager.WaitForFrameGpuComplete(1, SceneReloadFenceTimeoutNs))
                                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[GameRenderer] ReleaseSceneGpuResources: raster fence 1 timed out");
                        }
                    }
                    catch (Exception ex)
                    {
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[GameRenderer] ReleaseSceneGpuResources fence wait: {ex.Message}");
                    }
                }
            }

            var rt = VulkanRTManager.Current;
            bool drained = false;
            if (rt != null)
            {
                try { WaitForRenderTasksUsingRt(rt); }
                catch (Exception ex)
                {
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[GameRenderer] ReleaseSceneGpuResources WaitForRenderTasks: {ex.Message}");
                }

                // Force device idle — skipping teardown on busy RT left AS/atlases across LoadScene (Shift+Esc TDR).
                try { drained = rt.DrainForSceneReload(forceDeviceIdle: true); }
                catch (Exception ex)
                {
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[GameRenderer] ReleaseSceneGpuResources RT drain: {ex.Message}");
                }

                if (!drained)
                {
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose(
                        "[GameRenderer] ReleaseSceneGpuResources: RT still busy after force idle — forcing AS/texture teardown.");
                }

                // alreadyDrained: avoid a second DeviceWaitIdle inside ClearMeshCache.
                try { rt.ClearMeshCache(alreadyDrained: drained); }
                catch (Exception ex)
                {
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[GameRenderer] ReleaseSceneGpuResources ClearMeshCache: {ex.Message}");
                }
                // Scene reload disposes IBL cubes; never leave a freed view in the RT descriptor cache.
                rt.EnvMapView = default;
            }

            // GPU already drained above — skip per-atlas WaitForGpuIdle (was 3× DeviceWaitIdle).
            VulkanRasterManager.ResetAllGlobalMeshAtlases(assumeGpuIdle: true);
            VulkanRasterManager.ResetAllParticleSystems();
            try { VulkanRasterManager.ResetAllShadowMaps(assumeGpuIdle: true); }
            catch (Exception ex)
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[GameRenderer] ReleaseSceneGpuResources shadows: {ex.Message}");
            }

            // Skip Hi-Z for a few frames after reload — prev-frame depth is gone.
            VulkanRasterManager.BumpHiZBypassAll(12);
            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[GameRenderer] ReleaseSceneGpuResources: done in {sw.ElapsedMilliseconds} ms (drained={drained})");
        }

        /// <summary>
        /// Restores per-scene render / environment settings to engine defaults.
        /// Used by File → New Scene and the Render Settings "Reset Defaults" button so a
        /// previous scene's PBR sky / clouds / fog cannot ghost into an empty viewport.
        /// </summary>
        public static void ResetSceneRenderSettingsToDefaults()
        {
            EnableVirtualShadowMapsPref = false;
            EnableShadowMapCache = true;
            HalfResShading = false;
            HalfResResolve = false;
            ResolveTileSkip = true;
            SceneMsaaQuality = MsaaQuality.Off;
            OverlayMsaaQuality = MsaaQuality.Off;
            EditorGuiMsaaQuality = MsaaQuality.Off;
            GameGuiMsaaQuality = MsaaQuality.Off;
            GpuDrivenInstances = true;
            CullMode = InstanceCullMode.GpuBvhCull;
            EnableOcclusionCulling = true;
            MeshletsEnabled = true;
            LodQuality = FluxLodQuality.Quality;
            EnableVolumetricFog = false;
            VolumetricShadowContrast = 1.85f;
            VolumetricShadowSoftness = 0.72f;
            VolumetricShadowFloor = 0.04f;
            VolumetricScatteringScale = 1.0f;
            EnableVolumetricTemporal = true;
            VolumetricTemporalBlend = 0.07f;
            EnableGtao = false;
            GtaoRadius = 1.25f;
            GtaoIntensity = 1.0f;
            GtaoQuality = 1;
            EnableEmissiveBloom = true;
            EmissiveBloomIntensity = 1.35f;
            EmissiveBloomBlurRadius = 3.5f;
            EmissiveBloomBlurPasses = 3;
            EmissiveBloomBoost = 1.8f;
            EmissiveBloomThreshold = 0.05f;
            EnableCinematicSSR = false;
            ActiveEnvironmentType = EnvironmentType.CubeMap;
            EnableIBL = true;
            EnvironmentColor = new Vector3(0.12f, 0.13f, 0.16f);
            EnvironmentHdrPath = "";
            EnvironmentHdrBrightness = 1f;
            EnvironmentIntensity = DefaultEnvironmentIntensity;
            PbrSkySettings.ResetToDefaults();
            CloudSettings.ResetToDefaults();
            RainWeatherSettings.ResetToDefaults();
            RtSettings.Reset();

            if (Current != null)
            {
                Current.Upscaling = UpScalingType.None;
                Current.RenderScale = 1f;
            }
        }

        public static GameRenderer? Current { get; set; }

        public ECSWorld World => _ecsWorld;
        public bool HasAnyRTNodes { get; private set; }
        public bool HasSkeletalNodes { get; private set; }
        /// <summary>
        /// When true, the preview/editor defers the ray-tracing + hybrid compose path and
        /// displays the raster deferred color buffer instead (used by embedded previews).
        /// </summary>
        public bool SkipRaytracePass { get; set; }

        /// <summary>
        /// Tool viewport (Blend Space, etc.): floor + subject only. Skips PBR sky, clouds,
        /// god rays, GTAO, bloom, VSM, volumetrics, and particles — those are SceneView globals
        /// that otherwise run on the shared environment settings and tank FPS.
        /// </summary>
        public bool MinimalToolPreview { get; set; }

        /// <summary>
        /// When true with <see cref="MinimalToolPreview"/>, still creates and draws
        /// <see cref="VulkanRasterManager.ParticleSystem"/> (Particle FX editor preview).
        /// </summary>
        public bool EnableParticles { get; set; }

        /// <summary>Cached default particle sprite — must not allocate a new Tex2D every preview frame.</summary>
        private Tex2D? _toolPreviewDefaultParticleTex;

        /// <summary>True while an embedded minimal tool preview is the active <see cref="Current"/>.</summary>
        public static bool IsMinimalToolPreview => Current?.MinimalToolPreview == true;

        /// <summary>
        /// When true, present-resolve / gizmos run on the post-process CB (enabled ACES, HDR PP,
        /// DoF, or RT hybrid). When false, raster does a linear present-resolve in-place.
        /// ACES film curve runs only when the ACES Tone Mapping PP is enabled.
        /// </summary>
        public bool NeedsSeparatePostProcessPass { get; private set; }

        public static bool ComputeNeedsSeparatePostProcessPass(
            CameraComponent? camera, IReadOnlyList<PostProcess>? postProcesses)
        {
            if (camera != null && camera.EnableDepthOfField && camera.DoFIntensity > 0.001f)
                return true;
            if (postProcesses == null)
                return false;
            for (int i = 0; i < postProcesses.Count; i++)
            {
                var pp = postProcesses[i];
                if (pp is AcesTonemapPostProcess aces)
                {
                    if (aces.Enabled)
                        return true;
                    continue;
                }
                if (pp.Enabled)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Main-thread hook for embedded previews with GPU particles. Queued bindless imports
        /// must run here — the preview render worker cannot call
        /// <see cref="VulkanRTManager.ProcessPendingTextureImports"/>.
        /// </summary>
        public void PrepareToolPreviewParticleTextures(VulkanRTManager? rt)
        {
            if (!EnableParticles || rt == null)
                return;

            ParticleTextureGpu.ResolveIndex = tex => rt.GetOrImportTexture(tex);
            try
            {
                _toolPreviewDefaultParticleTex ??= ResourceManager.LoadTexture(ParticleTextureGpu.DefaultPath);
            }
            catch (Exception ex)
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose(
                    $"[GameRenderer] Default particle sprite unavailable ({ex.Message}); using white fallback.");
                _toolPreviewDefaultParticleTex = Tex2D.WhiteTexture;
            }
            int defaultIdx = rt.GetOrImportTexture(_toolPreviewDefaultParticleTex);
            if (defaultIdx >= 0)
                ParticleTextureGpu.DefaultGpuIndex = (uint)defaultIdx;

            rt.ProcessPendingTextureImports();
            if (rt.DescriptorDirty)
                rt.UpdateDescriptors();
        }

        public List<PostProcess> InstancePostProcesses { get; } = new List<PostProcess>();
        public static List<PostProcess>? PostProcesses => Current?.InstancePostProcesses;

        public Dictionary<UpScalingType, IUpscaler> Upscalers { get; } = new Dictionary<UpScalingType, IUpscaler>();

        public enum UpScalingType { TSR3, FSR3, None }

        private UpScalingType _upscaling = UpScalingType.None;
        private FsrLifecycleState _fsrLifecycle = FsrLifecycleState.Off;
        private int _fsrScaleSettleFrames;
        /// <summary>Native Init finished; apply Upscaling=FSR3 on the next kick (not same AfterPresent).</summary>
        private bool _fsrApplyUpscalingNextKick;
        /// <summary>Half-Res TraceRays value captured when entering FSR (restored on leave).</summary>
        private bool? _halfResTracingBeforeFsr;
        /// <summary>Render scale before FSR Quality enable (restored on leave).</summary>
        private float? _renderScaleBeforeFsr;

        /// <summary>True while Quality enable is waiting for resize + idle FSR_Init.</summary>
        public bool FsrNativeInitPending => _fsrLifecycle == FsrLifecycleState.Resizing;

        public FsrLifecycleState FsrLifecycle => _fsrLifecycle;

        /// <summary>Force lifecycle Off (AI Scaling=None / user cancel during Resizing).</summary>
        public void CancelFsrLifecycle()
        {
            // Prefer Upscaling setter so Ready/Dispatching get full RestoreState (scale, half-RT, mip).
            if (_upscaling == UpScalingType.FSR3)
            {
                Upscaling = UpScalingType.None;
                return;
            }

            bool wasActive = _fsrLifecycle != FsrLifecycleState.Off;
            if (wasActive)
                EnterFsrLifecycle(FsrLifecycleState.Off);
            _renderScaleBeforeFsr = null;
            _halfResTracingBeforeFsr = null;
            _jitterPhase = 0;
            _currentJitter = Vector2.Zero;
            _currentJitterPixels = Vector2.Zero;
            PrevJitter = Vector2.Zero;
            // Only refresh samplers when we actually left Resizing/Ready — not on every
            // ApplyUpscaling(None) while already Off (sampler recreate thrash).
            if (wasActive)
                VulkanRTManager.Current?.ApplyFsrMipLodBias();
        }

        public UpScalingType Upscaling
        {
            get => _upscaling;
            set
            {
                if (value != UpScalingType.FSR3)
                    _fsrApplyUpscalingNextKick = false;

                if (_upscaling != value)
                {
                    var prev = _upscaling;
                    _upscaling = value;
                    if (Upscalers.TryGetValue(value, out var u))
                        _currentUpscaler = u;
                    else
                        _currentUpscaler = null;

                    // Upscaling cleared first so ReleaseUpscaleOutput sees native mode.
                    if (prev == UpScalingType.FSR3 && value != UpScalingType.FSR3)
                        RestoreStateAfterLeavingFsr3();
                    else if (value == UpScalingType.FSR3)
                        VulkanRTManager.Current?.ApplyFsrMipLodBias();

                    InvalidateCache();
                }
            }
        }

        private void EnterFsrLifecycle(FsrLifecycleState next)
        {
            if (_fsrLifecycle == next)
                return;
            var prev = _fsrLifecycle;
            _fsrLifecycle = next;
            Console.WriteLine($"[FSR3] Lifecycle {prev} → {next}");

            if (next == FsrLifecycleState.Off)
            {
                _fsrApplyUpscalingNextKick = false;
                _fsrScaleSettleFrames = 0;
                if (VulkanRTManager.Current != null)
                {
                    VulkanRTManager.Current.UpscalePresentWritten = false;
                    // Only free when not on TSR (shares the same display buffer).
                    if (_upscaling != UpScalingType.TSR3)
                        VulkanRTManager.Current.ReleaseUpscaleOutputIfUnused();
                }
                if (Upscalers.TryGetValue(UpScalingType.FSR3, out var u) && u is FSR3Upscaler fsr)
                    fsr.ShutdownNative();
            }
        }

        /// <summary>
        /// Undo side effects from entering FSR so native (None) matches the pre-FSR baseline.
        /// </summary>
        private void RestoreStateAfterLeavingFsr3()
        {
            EnterFsrLifecycle(FsrLifecycleState.Off);

            // TraceResolutionScale is independent of FSR (1.0 already matches FSR render size).
            _halfResTracingBeforeFsr = null;

            if (_renderScaleBeforeFsr.HasValue)
            {
                float s = _renderScaleBeforeFsr.Value;
                _renderScaleBeforeFsr = null;
                if (Math.Abs(_renderScale - s) > 0.0001f)
                {
                    _renderScale = s;
                    EngineSettings.Current.RenderScale = s;
                }
            }

            _loggedFsrScaleChain = false;
            if (VulkanRTManager.Current != null)
            {
                VulkanRTManager.Current.UpscalePresentWritten = false;
                // Clear FSR mip bias from the live bindless sampler (bias was 0 at create for
                // textures already loaded; sticky bias on disable was a prior FPS/quality bug).
                VulkanRTManager.Current.ApplyFsrMipLodBias();
            }
        }

        /// <summary>
        /// Legacy no-op: TraceResolutionScale is independent of FSR (1.0 = FSR render size).
        /// </summary>
        public void CaptureHalfResTracingBeforeFsr()
        {
        }

        /// <summary>
        /// Enable FSR3 at Quality (~67%): resize first while Upscaling stays None, then
        /// <see cref="TryCompletePendingFsrNativeInit"/> runs FSR_Init only when the GPU is idle.
        /// </summary>
        public void EnableFsr3Quality()
        {
            // Already settling / live — do not restart (would wipe Ready via Upscaling=None).
            if (_fsrLifecycle == FsrLifecycleState.Resizing
                || _fsrLifecycle == FsrLifecycleState.Ready
                || _fsrLifecycle == FsrLifecycleState.Dispatching)
                return;

            // Mark Resizing BEFORE RenderScale notify — ApplyUpscaling must not force Upscaling=FSR3
            // before native Init (Release freeze).
            _renderScaleBeforeFsr ??= _renderScale;
            EnterFsrLifecycle(FsrLifecycleState.Resizing);
            _fsrApplyUpscalingNextKick = false;
            _fsrScaleSettleFrames = 2;

            // Clear Upscaling without RestoreStateAfterLeavingFsr3 (that would force lifecycle Off).
            if (_upscaling == UpScalingType.FSR3)
            {
                _upscaling = UpScalingType.None;
                _currentUpscaler = null;
            }

            // Restart Halton phase; jitter itself only applies once Ready/Dispatching.
            _jitterPhase = 0;
            _currentJitter = Vector2.Zero;
            _currentJitterPixels = Vector2.Zero;
            PrevJitter = Vector2.Zero;

            CaptureHalfResTracingBeforeFsr();

            if (_renderScale >= 0.999f)
            {
                _renderScale = 0.67f;
                EngineSettings.Current.RenderScale = 0.67f;
            }

            _loggedFsrScaleChain = false;
            Console.WriteLine("[FSR3] Quality enable: scale applied; native init when GPU idle");
            InvalidateCache();
        }

        /// <summary>
        /// Call after <see cref="EnsureResources"/> when the previous render task has finished.
        /// Performs FSR_Init only with bounded GPU waits.
        /// </summary>
        public void TryCompletePendingFsrNativeInit(VulkanRTManager rt)
        {
            if (rt == null || SkipRaytracePass)
                return;

            // Arm Upscaling=FSR3 one kick after Init (not same AfterPresent as Init).
            if (_fsrApplyUpscalingNextKick && _fsrLifecycle == FsrLifecycleState.Resizing)
            {
                _fsrApplyUpscalingNextKick = false;
                if (!Upscalers.ContainsKey(UpScalingType.FSR3))
                    Upscalers[UpScalingType.FSR3] = new FSR3Upscaler();
                rt.EnsureUpscaleOutput();
                Upscaling = UpScalingType.FSR3;
                if (EngineSettings.Current.AiScaling != AiScalingMode.FSR3)
                    EngineSettings.Current.AiScaling = AiScalingMode.FSR3;
                EnterFsrLifecycle(FsrLifecycleState.Ready);
                if (Upscalers.TryGetValue(UpScalingType.FSR3, out var readyU)
                    && readyU is FSR3Upscaler readyFsr)
                    readyFsr.RequestHistoryReset();
                DrainGpuBeforeFsrTransition(rt);
                Console.WriteLine("[FSR3] Ready — PP owns present until first successful dispatch");
                return;
            }

            if (_fsrLifecycle != FsrLifecycleState.Resizing)
                return;

            float scale = Math.Clamp(_renderScale, 0.25f, 2f);
            int wantW = Math.Max(1, (int)(rt.Width * scale));
            int wantH = Math.Max(1, (int)(rt.Height * scale));
            if (rt.RenderWidth != wantW || rt.RenderHeight != wantH)
                return;

            if (_fsrScaleSettleFrames > 0)
            {
                _fsrScaleSettleFrames--;
                return;
            }

            DrainGpuBeforeFsrTransition(rt);

            if (!Upscalers.ContainsKey(UpScalingType.FSR3))
                Upscalers[UpScalingType.FSR3] = new FSR3Upscaler();

            var fsr = (FSR3Upscaler)Upscalers[UpScalingType.FSR3];
            rt.EnsureUpscaleOutput();
            fsr.Initialize(rt.Width, rt.Height);
            fsr.Resize(rt.Width, rt.Height, rt.RenderWidth, rt.RenderHeight);
            fsr.Initialize(rt.Context);

            if (!fsr.IsNativeReady)
            {
                Console.WriteLine("[FSR3] Native Init failed — staying Off");
                EngineSettings.Current.AiScaling = AiScalingMode.None;
                EnterFsrLifecycle(FsrLifecycleState.Off);
                return;
            }

            // Stay Resizing with Upscaling=None this kick; next kick → Ready.
            _fsrApplyUpscalingNextKick = true;
            Console.WriteLine("[FSR3] Native Init complete — will enter Ready next kick");
        }

        /// <summary>Bounded fence drain before Init / first Ready transition.</summary>
        private void DrainGpuBeforeFsrTransition(VulkanRTManager rt)
        {
            const ulong drainTimeoutNs = 2_000_000_000UL;
            try
            {
                WaitForActiveRenderTaskAndUiStable();
                if (_rasterManager != null)
                {
                    _rasterManager.WaitForFrameGpuComplete(0, drainTimeoutNs);
                    _rasterManager.WaitForFrameGpuComplete(1, drainTimeoutNs);
                }
                if (_isolatedRasterManager != null)
                {
                    _isolatedRasterManager.WaitForFrameGpuComplete(0, drainTimeoutNs);
                    _isolatedRasterManager.WaitForFrameGpuComplete(1, drainTimeoutNs);
                }
                rt.WaitForPostProcessGpuComplete(0);
                rt.WaitForPostProcessGpuComplete(1);
                if (Upscalers.TryGetValue(UpScalingType.FSR3, out var existing) && existing is FSR3Upscaler fsrWait
                    && fsrWait.IsNativeReady)
                {
                    fsrWait.WaitForGpuComplete(0, drainTimeoutNs);
                    fsrWait.WaitForGpuComplete(1, drainTimeoutNs);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[FSR3] Transition drain: {ex.Message}");
            }
        }

        // --- MIGRATED LEGACY STATIC PROPERTIES (Bridged to GameRenderer) ---
        public static bool DisableCommandCache { get; set; } = false;

        /// <summary>
        /// Editor instance visibility path. Default <see cref="InstanceCullMode.GpuBvhCull"/>.
        /// </summary>
        public enum InstanceCullMode
        {
            /// <summary>CPU fills indirect draws / no GPU cull pass.</summary>
            CpuNoCull = 0,
            /// <summary>Flat per-instance GPU cull (<c>instance_cull.comp</c>) + Hi-Z.</summary>
            InstanceCull = 1,
            /// <summary>Hierarchical GPU BVH frustum cull + <c>vkCmdDrawIndexedIndirectCount</c>.</summary>
            GpuBvhCull = 2
        }

        private static InstanceCullMode _instanceCullMode = InstanceCullMode.GpuBvhCull;

        /// <summary>Editor cull path: CPU, flat GPU instance cull, or hierarchical GPU BVH (default).</summary>
        public static InstanceCullMode CullMode
        {
            get => _instanceCullMode;
            set
            {
                if (_instanceCullMode == value)
                    return;
                _instanceCullMode = value;
                // Resolve/instance rebuild only — never InvalidateAllCaches here (destroys UI
                // samplers mid-frame when toggled from Settings → DeviceLost on Draw2D).
                NotifyCullModeChanged();
            }
        }

        /// <summary>
        /// Marks resolve pools dirty after a cull-mode switch without tearing down RTs / samplers.
        /// </summary>
        public static void NotifyCullModeChanged()
        {
            BenchGpuTiming.NotifyCullModeChanged();
            lock (_instances)
            {
                foreach (var r in _instances)
                {
                    System.Threading.Interlocked.Increment(ref _contentEpoch);
                    r._cacheReuseAllowedAfterFrame = r._frameCount + 2;
                    r.Rm?.NotifyCullModeChanged();
                }
            }
        }

        /// <summary>
        /// Latest cull overlay counts (1–2 frames lag). Returns false when no raster stats yet.
        /// </summary>
        public static bool TryGetCullOverlayStats(out int culled, out int notCulled)
        {
            culled = 0;
            notCulled = 0;
            var rm = Current?.RasterManager;
            if (rm == null || rm.LastCullTotal <= 0 && rm.LastCullNotCulled <= 0 && rm.LastCullCulled <= 0)
                return false;
            culled = rm.LastCullCulled;
            notCulled = rm.LastCullNotCulled;
            return true;
        }

        /// <summary>Source triangle count and the Flux cut's triangle count for the last cluster dispatch (drawn count lags a frame or two).</summary>
        public static bool TryGetFluxTriStats(out int originalTris, out int afterTris)
        {
            originalTris = 0;
            afterTris = 0;
            if (!MeshletsEnabled || !MeshletFlux)
                return false;
            var rm = Current?.RasterManager;
            if (rm == null || rm.LastFluxOriginalTris <= 0)
                return false;
            originalTris = rm.LastFluxOriginalTris;
            afterTris = Math.Max(0, rm.LastFluxDrawnTris);
            return true;
        }

        /// <summary>When true, editor Scene View uses a GPU cull pass instead of CPU-filled indirect draws.</summary>
        public static bool EnableEditorGpuCull
        {
            get => _instanceCullMode != InstanceCullMode.CpuNoCull;
            set
            {
                if (!value)
                    _instanceCullMode = InstanceCullMode.CpuNoCull;
                else if (_instanceCullMode == InstanceCullMode.CpuNoCull)
                    _instanceCullMode = InstanceCullMode.GpuBvhCull;
            }
        }

        /// <summary>
        /// When true, hierarchical GPU BVH frustum culling is selected
        /// (<see cref="InstanceCullMode.GpuBvhCull"/>). Clearing selects flat instance cull.
        /// </summary>
        public static bool EnableGpuBvhCull
        {
            get => _instanceCullMode == InstanceCullMode.GpuBvhCull;
            set
            {
                if (value)
                    _instanceCullMode = InstanceCullMode.GpuBvhCull;
                else if (_instanceCullMode == InstanceCullMode.GpuBvhCull)
                    _instanceCullMode = InstanceCullMode.InstanceCull;
            }
        }
        /// <summary>Skip shadow map re-render when light parameters and casters are unchanged.</summary>
        /// <summary>When false, traditional shadow maps are rebuilt every frame for moving lights/casters.</summary>
        public static bool EnableShadowMapCache { get; set; } = true;

        private static bool _debugBindPoseNoSkinning = true;

        /// <summary>
        /// Debug: freeze blend-space and run GPU skin once into rest pose, then reuse that SSBO
        /// (no per-frame skin). Isolates ongoing skin cost. Raw atlas bind verts are NOT used —
        /// Tripo/Assimp rest mesh is crumpled until skinned with bind bone matrices.
        /// Currently ON for skin-cost verification — set false to restore live animation.
        /// </summary>
        public static bool DebugBindPoseNoSkinning
        {
            get => _debugBindPoseNoSkinning;
            set
            {
                if (_debugBindPoseNoSkinning == value)
                    return;
                _debugBindPoseNoSkinning = value;
                VulkanRTManager.Current?.InvalidateFrozenBindPoseSkin();
            }
        }

        /// <summary>
        /// Editor gizmo drag: keep last traditional shadow maps (skip caster-move invalidation).
        /// Cleared on mouse-up so the next frame rebuilds once.
        /// </summary>
        public static bool FreezeTraditionalShadowCache { get; set; }

        /// <summary>
        /// Point lights always use traditional depth(+color) cubemaps. VSM is permanently off.
        /// </summary>
        public static bool ForceTraditionalPointShadowCubes
        {
            get => true;
            set { /* ignored — cubemaps are mandatory for point lights */ }
        }

        /// <summary>
        /// Serialized scene preference only. Runtime VSM is permanently disabled
        /// (<see cref="EnableVirtualShadowMaps"/> always false). Round-trips as false.
        /// </summary>
        public static bool EnableVirtualShadowMapsPref { get; set; } = false;

        /// <summary>
        /// Atlas VSM permanently disabled. Always false; setter is a no-op (cannot re-enable).
        /// Point lights use cubemaps; directional uses CSM; spot uses 2D maps.
        /// </summary>
        public static bool EnableVirtualShadowMaps
        {
            get => false;
            set => EnableVirtualShadowMapsPref = false;
        }

        /// <summary>
        /// When true, VSM is used only for point lights; directional and spot lights fall back to
        /// traditional ortho/perspective shadow maps. This gives sharper directional terrain shadows
        /// and simpler shadow filtering while retaining VSM's sparse-page benefits for point lights.
        /// Requires <see cref="EnableVirtualShadowMaps"/> to be true.
        /// </summary>
        public static bool VsmPointLightsOnly { get; set; } = true;

        /// <summary>
        /// Four-cascade PSSM for directional lights on the traditional shadow-map path.
        /// Enabled by default with <see cref="VsmPointLightsOnly"/>.
        /// </summary>
        public static bool EnableDirectionalCSM { get; set; } = true;

        public const int DirectionalCascadeCount = 4;

        /// <summary>
        /// Phase 2: after main-camera BVH cull, also cull into per-cascade indirect buffers.
        /// Default <c>false</c> — CSM currently draws via CPU frustum / caster BVH and does not
        /// consume these buffers; enabling would burn 1–4 extra BVH dispatches per frame with
        /// no shadow win (and today's CSM stores four identical VPs). Opt-in only when a
        /// cascade-consume shadow path lands with distinct PSSM matrices.
        /// </summary>
        public static bool EnableGpuBvhMultiViewCull { get; set; } = false;

        /// <summary>
        /// Phase 3: after BVH cull, radix-sort indirect draws by
        /// <c>(materialIndex&lt;&lt;16)|meshIndex</c> so like materials/meshes draw back-to-back.
        /// Uses fixed A→B / B→A descriptor sets (no mid-CB descriptor rewrite).
        /// </summary>
        public static bool EnableGpuBvhMaterialSort { get; set; } = true;

        /// <summary>
        /// Phase 4: 8×8 tile compute resolve. Default off — frag resolve remains until
        /// MSAA / ODO / custom-material parity is complete.
        /// </summary>
        public static bool EnableComputeTileResolve { get; set; } = false;

        /// <summary>Phase 5: opt-in sub-pixel leaf reject in BVH cull (flags bit0). Default off.</summary>
        public static bool EnableGpuBvhSubpixelReject { get; set; } = false;

        /// <summary>
        /// GPU BVH normal-cone backface prune. Default off — frustum AABB cull is the win;
        /// cones need CPU build/upload and were re-scanning mesh verts on every dynamic move.
        /// </summary>
        public static bool EnableGpuBvhNormalCones { get; set; } = false;

        /// <summary>
        /// Prev-frame Hi-Z occlusion on GPU BVH leaves and flat instance_cull depth reject.
        /// Toggle off (Tools → Settings → Culling) to diagnose pop-in / disappearing meshes.
        /// </summary>
        private static bool _enableOcclusionCulling = true;
        public static bool EnableGpuBvhHzb
        {
            get => _enableOcclusionCulling;
            set => EnableOcclusionCulling = value;
        }

        /// <summary>Same as <see cref="EnableGpuBvhHzb"/> — Hi-Z occlusion for cull paths.</summary>
        public static bool EnableOcclusionCulling
        {
            get => _enableOcclusionCulling;
            set
            {
                if (_enableOcclusionCulling == value)
                    return;
                _enableOcclusionCulling = value;
                // Force a few frames of bypass so toggling mid-session cannot leave a stale reject.
                VulkanRasterManager.BumpHiZBypassAll(8);
            }
        }

        /// <summary>
        /// Fallback atlas size for directional CSM when a light has no ShadowResolution
        /// (e.g. PBR sky celestial). Scene lights use their per-light Shadow Quality instead.
        /// </summary>
        public static int DirectionalCsmAtlasResolution { get; set; } = 4096;

        /// <summary>
        /// Max view-space distance for directional CSM cascades.
        /// Zero = use camera far (uncapped). Default 500 keeps PSSM stable on large
        /// outdoor fars (e.g. NYBridge FarPlane 10000).
        /// </summary>
        public static float DirectionalCsmMaxDistance { get; set; } = 500f;

        /// <summary>
        /// Applies renderer defaults for standalone game builds.
        /// Keep this aligned with Test Project / editor play: scene RenderSettings own
        /// ResolveTileSkip and related flags after SetScene — do not force Game-only values
        /// that diverge from GameRunner (Mode stays Editor there and never calls this).
        /// Atlas VSM pref stays off; CSM remains the directional shadow path.
        /// </summary>
        public static void ApplyGameBuildDefaults()
        {
            EnableVirtualShadowMapsPref = false;
            EnableDirectionalCSM = true;
            // Do NOT set ResolveTileSkip here — Test Project never forces it; the scene does.
        }

        /// <summary>When true, deferred shading exaggerates VSM shadow factor (hard 0/1) for debugging.</summary>
        public static bool VsmDebugVisualize { get; set; } = false;

        public static uint VsmDebugPad0
        {
            get
            {
                if (!VsmDebugVisualize) return 0u;
                uint pad = 1u; // hard shadow compare
                if (VsmDebugShowAtlasDepth) pad |= 4u;
                if (VsmDebugShowReceiverDepth) pad |= 2u;
                return pad;
            }
        }

        /// <summary>Debug: visualize stored atlas depth (white=far/cleared).</summary>
        public static bool VsmDebugShowAtlasDepth { get; set; }

        /// <summary>Debug: visualize receiver linear depth.</summary>
        public static bool VsmDebugShowReceiverDepth { get; set; }

        /// <summary>Runtime VSM tuning (atlas size, virtual resolutions, max lights).</summary>
        public static VsmSettingsAccessor Vsm => VsmSettingsAccessor.Instance;

        public sealed class VsmSettingsAccessor
        {
            internal static readonly VsmSettingsAccessor Instance = new();
            public uint PhysicalAtlasRes { get => VsmSettings.PhysicalAtlasRes; set => VsmSettings.PhysicalAtlasRes = value; }
            public uint MaxLights => VsmSettings.MaxLights;
            public uint VirtualResDirectional { get => VsmSettings.VirtualResDirectional; set => VsmSettings.VirtualResDirectional = value; }
            public uint VirtualResSpot { get => VsmSettings.VirtualResSpot; set => VsmSettings.VirtualResSpot = value; }
            public uint VirtualResPointFace
            {
                get => VsmSettings.VirtualResPointFace;
                set => VsmSettings.VirtualResPointFace = VsmSettings.SnapPointFaceVirtualRes(value);
            }
            public void AutoConfigureAtlas(int w, int h) => VsmSettings.AutoConfigureAtlas(w, h);
            public void AutoConfigureAtlas(int w, int h, int shadowLights, uint pagesPerLight) =>
                VsmSettings.AutoConfigureAtlas(w, h, shadowLights, pagesPerLight);
        }

        /// <summary>Hardware MSAA sample count for scene vis-buffer / overlay passes.</summary>
        public enum MsaaQuality
        {
            Off = 0,
            X2 = 2,
            X4 = 4,
            X8 = 8
        }

        /// <summary>
        /// Device-supported MSAA sample counts as a bit mask (bit N set ⇒ N samples OK).
        /// Intersection of color + depth framebuffer sample counts; updated at Vulkan init.
        /// </summary>
        public static int SupportedMsaaSampleMask { get; set; } = 1 | 2 | 4 | 8;

        /// <summary>Geometric MSAA on the vis-buffer opaque path (Off until validated on the device).</summary>
        public static MsaaQuality SceneMsaaQuality { get; set; } = MsaaQuality.Off;

        /// <summary>Independent MSAA for editor grid / gizmo overlays.</summary>
        public static MsaaQuality OverlayMsaaQuality { get; set; } = MsaaQuality.Off;

        /// <summary>
        /// Default GUI MSAA for editor chrome GameUI hosts (<see cref="UI.GameUI.UseGameChrome"/> false).
        /// Vulkan-only; DX12 has been deprecated for this path.
        /// </summary>
        public static MsaaQuality EditorGuiMsaaQuality { get; set; } = MsaaQuality.Off;

        /// <summary>
        /// Default GUI MSAA for play/game chrome GameUI hosts (<see cref="UI.GameUI.UseGameChrome"/> true).
        /// Vulkan-only; DX12 has been deprecated for this path. Off by default (X2/X4/X8 selectable).
        /// </summary>
        public static MsaaQuality GameGuiMsaaQuality { get; set; } = MsaaQuality.Off;

        /// <summary>Resolved sample count for scene MSAA (1 when Off or unsupported).</summary>
        public static int SceneMsaaSampleCount => GetMsaaSampleCount(SceneMsaaQuality);

        /// <summary>Resolved sample count for overlay MSAA (1 when Off or unsupported).</summary>
        public static int OverlayMsaaSampleCount => GetMsaaSampleCount(OverlayMsaaQuality);

        /// <summary>Resolved sample count for editor GUI MSAA (1 when Off or unsupported).</summary>
        public static int EditorGuiMsaaSampleCount => GetMsaaSampleCount(EditorGuiMsaaQuality);

        /// <summary>Resolved sample count for game GUI MSAA (1 when Off or unsupported).</summary>
        public static int GameGuiMsaaSampleCount => GetMsaaSampleCount(GameGuiMsaaQuality);

        public static int GetMsaaSampleCount(MsaaQuality quality)
        {
            int requested = quality == MsaaQuality.Off ? 1 : (int)quality;
            return ClampMsaaSampleCount(requested);
        }

        public static int ClampMsaaSampleCount(int samples)
        {
            if (samples <= 1)
                return 1;
            int mask = SupportedMsaaSampleMask;
            if (mask <= 0)
                mask = 1;
            // Prefer the highest supported power-of-two at or below the request.
            foreach (int candidate in new[] { 8, 4, 2 })
            {
                if (candidate <= samples && (mask & candidate) != 0)
                    return candidate;
            }
            return 1;
        }

        /// <summary>Half-res deferred shading with edge-aware upsample (Phase 4).</summary>
        public static bool HalfResShading { get; set; } = false;

        /// <summary>Half-res visibility resolve + G-buffer upsample (Phase 4.1). Requires HalfResShading.</summary>
        public static bool HalfResResolve { get; set; } = false;

        /// <summary>Skip resolve pixels in 8×8 vis tiles with no corner hits (Phase 4.4).</summary>
        public static bool ResolveTileSkip { get; set; } = true;

        /// <summary>Enable the Vulkan cinematic screen-space-reflection post-process.</summary>
        public static bool EnableCinematicSSR { get; set; } = false;

        /// <summary>Enable screen-space ground-truth ambient occlusion in deferred ambient lighting.</summary>
        public static bool EnableGtao { get; set; } = false;

        /// <summary>World-space GTAO sampling radius in metres.</summary>
        public static float GtaoRadius { get; set; } = 1.25f;

        /// <summary>Artistic multiplier applied to GTAO before it modulates ambient light.</summary>
        public static float GtaoIntensity { get; set; } = 1.0f;

        /// <summary>GTAO quality tier: 0 = low, 1 = medium, 2 = high.</summary>
        public static int GtaoQuality { get; set; } = 1;

        /// <summary>Phase 5.4a — persistent instance pool: patch transforms instead of full resolve-buffer rebuild when scene structure is unchanged.</summary>
        public static bool GpuDrivenInstances { get; set; } = true;

        /// <summary>
        /// Build the resolve instance pool from every active raster entity, not just frustum-visible ones.
        /// Camera motion then only patches transforms + GPU frustum cull — no visibility-driven pool growth.
        /// </summary>
        public static bool StaticInstancePool { get; set; } = false;

        /// <summary>
        /// Legacy mesh LOD is globally retired. Retain the setter for scene/UI compatibility,
        /// but never permit an imported or serialized scene to re-enable it.
        /// </summary>
        public static bool MeshLodEnabled
        {
            get => false;
            set { }
        }

        /// <summary>
        /// ODO continuous cluster LOD is globally retired. The setter is intentionally a no-op
        /// so legacy render settings cannot reactivate it.
        /// </summary>
        public static bool OdoEnabled
        {
            get => false;
            set { }
        }

        /// <summary>Effective ODO runtime toggle (same as <see cref="OdoEnabled"/>).</summary>
        public static bool OdoRuntimeEnabled => false;

        static bool _meshletsEnabled = true;
        static bool _meshletFlux = true;
        static int _meshletThreshold = 2048;
        static float _meshletCollapsePercent = 5f;
        static int _meshletRevision;
        static int _meshletCookStamp;

        /// <summary>Draw rigid meshes above <see cref="MeshletTriangleThreshold"/> as meshlets. Skeletal meshes stay on the hardware path.</summary>
        public static bool MeshletsEnabled
        {
            get => _meshletsEnabled;
            set
            {
                if (_meshletsEnabled == value)
                    return;
                _meshletsEnabled = value;
                _meshletRevision++;
            }
        }

        /// <summary>When set, coarse cluster levels replace detail that is under a pixel. Off draws the original meshlets only.</summary>
        public static bool MeshletFlux
        {
            get => _meshletFlux;
            set => _meshletFlux = value;
        }

        /// <summary>Meshes with fewer triangles stay on the normal draw.</summary>
        public static int MeshletTriangleThreshold
        {
            get => _meshletThreshold;
            set
            {
                int clamped = Math.Clamp(value, 64, 5_000_000);
                if (clamped == _meshletThreshold)
                    return;
                _meshletThreshold = clamped;
                _meshletRevision++;
            }
        }

        public static int MeshletStructureRevision => _meshletRevision;

        /// <summary>Bumps when <see cref="MeshletCollapsePercent"/> changes so cooked clusters are rebuilt.</summary>
        public static int MeshletCookStamp => _meshletCookStamp;

        /// <summary>Flux cut: parent error above this many pixels, cluster error at or under it.</summary>
        public static float MeshletErrorPixels { get; set; } = 1f;

        static FluxLodQuality _lodQuality = FluxLodQuality.Quality;

        /// <summary>
        /// High Performance is 4 px / 20% / 8192 tris. Performance is 2 px / 10% / 4096.
        /// Quality is 1 px / 5% / 2048. High Quality is 0.5 px / 2% / 1024.
        /// </summary>
        public static FluxLodQuality LodQuality
        {
            get => _lodQuality;
            set
            {
                _lodQuality = value;
                var preset = FluxLodPreset(value);
                MeshletFlux = true;
                MeshletErrorPixels = preset.ErrorPx;
                MeshletTriangleThreshold = preset.TriangleThreshold;
                MeshletCollapsePercent = preset.CollapsePercent;
            }
        }

        /// <summary>Error in pixels, cook collapse percent, triangle threshold.</summary>
        public readonly record struct FluxLodNumbers(float ErrorPx, float CollapsePercent, int TriangleThreshold);

        public static FluxLodNumbers FluxLodPreset(FluxLodQuality quality) => quality switch
        {
            FluxLodQuality.HighPerformance => new(4f, 20f, 8192),
            FluxLodQuality.Performance => new(2f, 10f, 4096),
            FluxLodQuality.HighQuality => new(0.5f, 2f, 1024),
            _ => new(1f, 5f, 2048)
        };

        /// <summary>Legacy scenes stored the three numbers. Snap them onto a preset.</summary>
        public static void AdoptLodQualityFromValues()
        {
            foreach (FluxLodQuality quality in Enum.GetValues<FluxLodQuality>())
            {
                var preset = FluxLodPreset(quality);
                if (_meshletFlux
                    && _meshletThreshold == preset.TriangleThreshold
                    && Math.Abs(_meshletCollapsePercent - preset.CollapsePercent) < 0.05f
                    && Math.Abs(MeshletErrorPixels - preset.ErrorPx) < 0.01f)
                {
                    _lodQuality = quality;
                    return;
                }
            }
            LodQuality = FluxLodQuality.Quality;
        }

        /// <summary>Largest surface move during the cook, as a percent of the mesh size. Higher builds a cruder far mesh.</summary>
        public static float MeshletCollapsePercent
        {
            get => _meshletCollapsePercent;
            set
            {
                float clamped = MathF.Round(Math.Clamp(value, 1f, 40f));
                if (Math.Abs(clamped - _meshletCollapsePercent) < 0.05f)
                    return;
                _meshletCollapsePercent = clamped;
                _meshletCookStamp++;
                _meshletRevision++;
            }
        }

        /// <summary>Target on-screen geometric error in pixels before a cluster refines.</summary>
        public static float OdoTargetErrorPixels { get; set; } = 0.5f;

        /// <summary>Extra pixels required before the next finer representation is preferred.</summary>
        public static float OdoRefineHysteresisPixels { get; set; } = 0.125f;

        /// <summary>Safety cap for ODO visible cluster draws emitted per frame.</summary>
        public static uint OdoMaxVisibleClusters { get; set; } = 16384;

        /// <summary>Editor-only debug view: render only ODO triangle edges in resolve.</summary>
        public static bool OdoDebugWireframe { get; set; } = false;

        /// <summary>Resolve push bit: full-scene viewport wireframe tint (Render menu).</summary>
        public const uint ViewportWireframeResolveBit = 4u;

        /// <summary>Resolve push bit: color the view by where the cable normal comes from.</summary>
        public const uint ViewportNormalCheckResolveBit = 8u;

        private static ViewportRenderMode _viewportRenderMode = ViewportRenderMode.TexturedLit;

        /// <summary>Whole-scene viewport shading. Changing this rebuilds vis material caches.</summary>
        public static ViewportRenderMode ViewportRenderMode
        {
            get => _viewportRenderMode;
            set
            {
                if (_viewportRenderMode == value)
                    return;
                _viewportRenderMode = value;
                lock (_instances)
                {
                    foreach (var r in _instances)
                    {
                        r.RasterManager?.InvalidateResolveCaches();
                        r._rasterManagerDx12?.InvalidateResolveCaches();
                    }
                }
            }
        }

        /// <summary>Clay/gray untextured albedo used by <see cref="ViewportRenderMode.Shaded"/>.</summary>
        public static readonly Vector4 ViewportClayAlbedo = new(0.72f, 0.72f, 0.74f, 1f);

        /// <summary>Strips maps and forces clay albedo when Shaded mode is active.</summary>
        public static void ApplyViewportShading(ref RTMaterialData data)
        {
            if (_viewportRenderMode != ViewportRenderMode.Shaded)
                return;

            data.AlbedoColor = ViewportClayAlbedo;
            data.EmissiveColor = Vector3.Zero;
            data.Metallic = 0.02f;
            data.Roughness = 0.5f;
            data.AO = 1f;
            data.AlbedoMapIdx = -1;
            data.NormalMapIdx = -1;
            data.MetallicMapIdx = -1;
            data.RoughnessMapIdx = -1;
            data.AOMapIdx = -1;
            data.EmissiveMapIdx = -1;
            data.HeightMapIdx = -1;
            data.LightmapMapIdx = -1;
        }

        /// <summary>
        /// Experimental Phase 2 mesh/task vis-buffer raster path.
        /// Keep this off by default until the new fast path matches classic ODO raster correctness.
        /// </summary>
        public static bool EnableOdoMeshShaderFastPath { get; set; } = true;

        public int LastActiveTriangleCount =>
            _rasterManagerDx12?.LastActiveTriangleCount ?? _rasterManager?.LastActiveTriangleCount ?? 0;
        public int LastOdoFrontierTriangleCount => _rasterManager?.LastOdoFrontierTriangleCount ?? 0;
        public int LastMaxActiveLodIndex => _rasterManager?.LastMaxActiveLodIndex ?? 0;
        public int LastActiveUniqueLodCount => _rasterManager?.LastActiveUniqueLodCount ?? 0;
        public int LastSceneMaxLodLevels => _rasterManager?.LastSceneMaxLodLevels ?? 1;
        public int LastOdoCandidateCount => _rasterManager?.LastOdoCandidateCount ?? 0;
        public int LastOdoRegisteredClusterCount => _rasterManager?.LastOdoRegisteredClusterCount ?? 0;
        public string LastOdoSkipSummary =>
            _rasterManagerDx12 != null
                ? $"ODO skip: DX12 GBuffer+textures (tris={_rasterManagerDx12.LastActiveTriangleCount})"
                : (_rasterManager?.LastOdoSkipSummary ?? "ODO skip: no raster manager");
        public static bool IsVulkan => true;
        public static bool IsShadowPass { get; set; } = false;
        public static bool IsReflectionPass { get; set; } = false;
        public static Matrix4 ViewMatrix { get; set; } = Matrix4.Identity;
        public static Matrix4 ProjectionMatrix { get; set; } = Matrix4.Identity;
        public static Vector3 CameraPosition { get; set; } = Vector3.Zero;

        public static float NearPlane 
        { 
            get => Current != null ? Current._nearPlane : 0.1f;
            set { if (Current != null) Current._nearPlane = value; }
        }

        public static float FarPlane 
        { 
            get => Current != null ? Current._farPlane : 1000.0f;
            set { if (Current != null) Current._farPlane = value; }
        }

        public static float CurrentFOV 
        { 
            get => Current != null ? Current._currentFOV : 60.0f;
            set { if (Current != null) Current._currentFOV = value; }
        }

        public static long FrameCount 
        { 
            get => Current != null ? Current._frameCount : 0;
            set { if (Current != null) Current._frameCount = (int)value; }
        }

        public float RenderScale 
        {
            get => _renderScale;
            set => _renderScale = value;
        }

        /// <summary>
        /// AMD FSR sampler bias: log2(renderScale) − 1 while FSR is active below native.
        /// Applied when new VulkanTexture samplers are created.
        /// </summary>
        public static float FsrRecommendedMipLodBias
        {
            get
            {
                var cur = Current;
                if (cur == null || cur.Upscaling != UpScalingType.FSR3)
                    return 0f;
                float scale = Math.Clamp(cur._renderScale, 0.25f, 1f);
                if (scale >= 0.999f)
                    return 0f;
                return MathF.Log2(scale) - 1f;
            }
        }

        public static Vector2 CurrentJitter
        {
            get => Current != null ? Current._currentJitter : Vector2.Zero;
            set { if (Current != null) Current._currentJitter = value; }
        }

        private int _jitterPhase;

        private static float Halton(int index, int radix)
        {
            float result = 0f;
            float fraction = 1f / radix;
            while (index > 0)
            {
                result += (index % radix) * fraction;
                index /= radix;
                fraction /= radix;
            }
            return result;
        }

        /// <summary>
        /// Next sub-pixel camera offset in NDC (added to clip.xy), from a Halton(2,3) sequence.
        /// Also updates <see cref="_currentJitterPixels"/> for FSR (render-pixel units, AMD range).
        /// Phase count follows ffxFsr3UpscalerGetJitterPhaseCount ≈ 8·(display/render)².
        /// </summary>
        private Vector2 NextHaltonJitter(int renderW, int renderH, int displayW, int displayH)
        {
            if (renderW <= 0 || renderH <= 0)
            {
                _currentJitterPixels = Vector2.Zero;
                return Vector2.Zero;
            }

            // AMD: basePhaseCount * (displayWidth/renderWidth)^2 — more phases at lower scale.
            float scaleX = displayW > 0 ? (float)displayW / renderW : 1f;
            int phaseCount = Math.Clamp((int)MathF.Round(8f * scaleX * scaleX), 8, 32);
            _jitterPhase = (_jitterPhase + 1) % phaseCount;
            // Same units as ffxQueryDescUpscaleGetJitterOffset (render pixels, ~[−0.5,+0.5]).
            float px = Halton(_jitterPhase + 1, 2) - 0.5f;
            float py = Halton(_jitterPhase + 1, 3) - 0.5f;
            _currentJitterPixels = new Vector2(px, py);

            // Cauldron FSR sample: NDC = (−2·jx/W, +2·jy/H), then FSR gets (−jx, −jy).
            // Matching that pair is required — mismatched signs make history miss and far
            // edges shimmer while near surfaces still look stable.
            return new Vector2(-2f * px / renderW, 2f * py / renderH);
        }

        /// <summary>
        /// Offsets a projection by a sub-pixel NDC amount: <c>clip.xy += jitter * clip.w</c>.
        /// Matrices are uploaded row-major into GLSL column-major (implicit transpose), so
        /// shaders effectively do row-vector clips (<c>eye * Proj</c>). That means we offset
        /// <b>columns</b> 0/1 by jitter × column 3 — not OpenTK rows.
        /// </summary>
        public static Matrix4 ApplyProjectionJitter(Matrix4 proj, Vector2 jitterNdc)
        {
            if (jitterNdc == Vector2.Zero)
                return proj;
            float jx = jitterNdc.X, jy = jitterNdc.Y;
            float c30 = proj.M14, c31 = proj.M24, c32 = proj.M34, c33 = proj.M44;
            proj.M11 += jx * c30; proj.M21 += jx * c31; proj.M31 += jx * c32; proj.M41 += jx * c33;
            proj.M12 += jy * c30; proj.M22 += jy * c31; proj.M32 += jy * c32; proj.M42 += jy * c33;
            return proj;
        }

        /// <summary>
        /// Inverse of <see cref="ApplyProjectionJitter"/>. Motion vectors must be built against
        /// an unjittered previous frame, or the jitter sequence itself shows up as camera motion.
        /// </summary>
        public static Matrix4 RemoveProjectionJitter(Matrix4 proj, Vector2 jitterNdc)
        {
            if (jitterNdc == Vector2.Zero)
                return proj;
            float jx = jitterNdc.X, jy = jitterNdc.Y;
            float c30 = proj.M14, c31 = proj.M24, c32 = proj.M34, c33 = proj.M44;
            proj.M11 -= jx * c30; proj.M21 -= jx * c31; proj.M31 -= jx * c32; proj.M41 -= jx * c33;
            proj.M12 -= jy * c30; proj.M22 -= jy * c31; proj.M32 -= jy * c32; proj.M42 -= jy * c33;
            return proj;
        }

        private static bool _enableVolumetricFog = false;
        public static bool EnableVolumetricFog
        {
            get => _enableVolumetricFog;
            set
            {
                if (_enableVolumetricFog == value) return;
                _enableVolumetricFog = value;
                // Resize already sizes froxels; this covers settings UI / scene load toggles.
                try { VulkanRTManager.SyncFroxelsOnAllRtsForVolumetricSetting(); }
                catch (Exception ex)
                {
                    Console.WriteLine($"[GameRenderer] Froxel sync after volumetric toggle failed: {ex.Message}");
                }
            }
        }

        /// <summary>Darkens mid-occlusion in froxel shafts (&gt;1 = deeper shafts). Typical 1–4.</summary>
        public static float VolumetricShadowContrast { get; set; } = 1.85f;

        /// <summary>0 = hard volumetric shadows, 1 = soft PCF (reduces froxel banding).</summary>
        public static float VolumetricShadowSoftness { get; set; } = 0.72f;

        /// <summary>Scales σs in froxel inject (beam brightness). 1 = default.</summary>
        public static float VolumetricScatteringScale { get; set; } = 1.0f;

        /// <summary>Residual scatter in full shadow (0–0.15). Tiny values avoid pure black holes.</summary>
        public static float VolumetricShadowFloor { get; set; } = 0.04f;

        /// <summary>Current-frame weight for froxel temporal EMA (Frostbite/Flax ~0.05–0.07).</summary>
        public static float VolumetricTemporalBlend { get; set; } = 0.07f;

        /// <summary>Enable froxel history reprojection + variance clip.</summary>
        private static bool _enableVolumetricTemporal = true;
        public static bool EnableVolumetricTemporal
        {
            get => _enableVolumetricTemporal;
            set
            {
                if (_enableVolumetricTemporal == value) return;
                _enableVolumetricTemporal = value;
                // Temporal toggles froxel Z density — rebuild volumes when fog is on.
                try { VulkanRTManager.SyncFroxelsOnAllRtsForVolumetricSetting(); }
                catch (Exception ex)
                {
                    Console.WriteLine($"[GameRenderer] Froxel sync after volumetric temporal toggle failed: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// HDR emissive bloom. Prefilter runs post-resolve; composite is after sky/water (or after hybrid RT).
        /// </summary>
        public static bool EnableEmissiveBloom { get; set; } = true;

        /// <summary>Strength of bloomed emissive added onto the lit scene.</summary>
        public static float EmissiveBloomIntensity { get; set; } = 1.35f;

        /// <summary>Separable blur tap offset in pixels (wider = softer halo).</summary>
        public static float EmissiveBloomBlurRadius { get; set; } = 3.5f;

        /// <summary>Number of separable H/V blur iterations (more = wider glow).</summary>
        public static int EmissiveBloomBlurPasses { get; set; } = 3;

        /// <summary>HDR multiplier applied to captured emissive before blur.</summary>
        public static float EmissiveBloomBoost { get; set; } = 1.8f;

        /// <summary>Soft luminance knee — keeps dark gaps between panels out of the bloom chain.</summary>
        public static float EmissiveBloomThreshold { get; set; } = 0.05f;

        /// <summary>Debug: bloom apply pass replaces the whole framebuffer with solid green.</summary>
        public static bool EmissiveBloomDebugSolidGreen { get; set; } = false;

        /// <summary>Debug: show only the blurred bloom buffer (no scene). Black = emissive never reached prefilter.</summary>
        public static bool EmissiveBloomDebugShowBloomOnly { get; set; } = false;

        /// <summary>True when a bloom debug view is active (skips skybox/gizmo overlay).</summary>
        public static bool EmissiveBloomDebugViewActive => EmissiveBloomDebugSolidGreen || EmissiveBloomDebugShowBloomOnly;

        internal static string BloomProfilerLabel()
        {
            if (!EnableEmissiveBloom)
                return "off";
            if (Current?.RasterManager?.SceneHasEmissive != true)
                return "skip(no emissive)";
            return "on";
        }

        internal static string VolumetricFogProfilerLabel()
        {
            if (!EnableVolumetricFog)
                return "off";
            if (Current?.RasterManager is VulkanRasterManager rm && !rm.VolumetricFogActiveThisFrame)
                return "skip(no vol lights)";
            return "on";
        }

        public static IUpscaler? CurrentUpscaler
        {
            get => Current != null ? Current._currentUpscaler : null;
            set { if (Current != null) Current._currentUpscaler = value; }
        }

        /// <summary>
        /// When true, post-processing must not signal the presentation semaphore — the active
        /// upscaler is the final pass and signals it after writing <c>MainUpscaleOutputImage</c>.
        /// Native (FSR Off): always false — zero FSR tax on the hot path.
        /// </summary>
        public static bool DeferPresentationSemaphoreSignal()
        {
            if (Current == null || Current.Upscaling == UpScalingType.None || Current._currentUpscaler == null)
                return false;
            // FSR owns present only in Dispatching (after first successful submit).
            if (Current.Upscaling == UpScalingType.FSR3)
                return FsrFrameGraph.ShouldDeferPpPresent(Current._fsrLifecycle);
            if (Current.Upscaling == UpScalingType.TSR3)
                return true;
            return false;
        }

        /// <summary>
        /// When FSR/TSR was supposed to signal presentation but skipped (init defer, failure),
        /// alias PresentationReady to Pp/RasterComplete so LightWindow/SceneView do not hang.
        /// </summary>
        private static void EnsurePresentationReadyAfterUpscaleSkip(VulkanRTManager rt)
        {
            if (rt?.Context?.FrameSync == null)
                return;
            // FSR already submitted a GPU signal for the reserved value — do not HostSignal again.
            if (rt.UpscalePresentWritten)
                return;
            int fIdx = FrameIndex;
            var sync = rt.Context.FrameSync;
            // FromFsr is set only immediately before a successful FSR SafeSubmit. The GPU
            // will signal that value — HostSignal here double-signals and wedges AMD.
            if (sync.IsPresentationReserved(fIdx))
                return;
            ulong ready = sync.PpComplete(fIdx);
            if (ready == 0)
                ready = sync.RasterComplete(fIdx);
            if (ready != 0)
                sync.SetPresentationReady(fIdx, ready);
        }

        public class GBufferData 
        { 
            public int DepthHandle { get; set; } = 0; 
            public int DepthBufferHandle { get; set; } = 0;
            public int Width { get; set; } = 1920;
            public int Height { get; set; } = 1080;
            public int GetAttachmentHandle(object attachmentType) => 0;
        }
        public static GBufferData? GBuffer { get; set; } = new GBufferData();

        public static Tex2D? FinalResult => VulkanRTManager.Current != null ? VulkanRTManager.Current.ColorOutputTex : null;

        public enum UpscaleMethod { None, TSR, FSR3, DLSS }
        public static UpscaleMethod CurrentMethod 
        { 
            get 
            {
                if (Current == null) return UpscaleMethod.None;
                if (Current.Upscaling == UpScalingType.TSR3) return UpscaleMethod.TSR;
                if (Current.Upscaling == UpScalingType.FSR3) return UpscaleMethod.FSR3;
                return UpscaleMethod.None;
            }
            set 
            {
                if (Current != null)
                {
                    if (value == UpscaleMethod.TSR) Current.Upscaling = UpScalingType.TSR3;
                    else if (value == UpscaleMethod.FSR3) Current.Upscaling = UpScalingType.FSR3;
                    else Current.Upscaling = UpScalingType.None;
                }
            }
        }

        public static Shader? ShadowShader { get; set; }
        public static Vector4 GlobalClipPlane { get; set; } = new Vector4(0, 0, 0, 1);
        public static int FrameIndex { get; internal set; } = 0;
        public static Matrix4 PrevViewMatrix { get; set; } = Matrix4.Identity;
        public static Matrix4 PrevProjectionMatrix { get; set; } = Matrix4.Identity;
        public static bool IsAdditivePass { get; set; } = false;
        public static bool IsInstancedPass { get; set; } = false;
        public static RenderTarget2D? RefractionTarget { get; set; }
        public static RenderTarget2D? ReflectionTarget { get; set; }
        public static GameLight3D? CurrentLight { get; set; }
        public static TexCube? IrradianceMap { get; set; }
        public static TexCube? PrefilterMap { get; set; }
        public static Tex2D? BrdfLUT { get; set; }
        public static Vector3 AmbientColor { get; set; } = Vector3.One;
        /// <summary>Editor/scene default matches historical SceneView exposure (was 1.0 and blew out IBL).</summary>
        public static float EnvironmentIntensity { get; set; } = DefaultEnvironmentIntensity;
        /// <summary>
        /// Extra gain on env/irr/pref when <see cref="UsesPbrSky"/> — procedural sky probes are dimmer
        /// than studio HDRs at the same EnvironmentIntensity.
        /// </summary>
        public static float PbrSkyIblIntensityScale { get; set; } = 2f;
        /// <summary>Background / sky mode. IBL is independent via <see cref="EnableIBL"/>.</summary>
        public static EnvironmentType ActiveEnvironmentType { get; set; } = EnvironmentType.CubeMap;
        /// <summary>When false, meshes skip image-based lighting (irradiance / specular env) regardless of environment type.</summary>
        public static bool EnableIBL { get; set; } = true;

        /// <summary>
        /// When true, deep umbras keep ~12% of the light (old soft fill). Off by default —
        /// fully occluded receivers go black unless another light / IBL hits them.
        /// </summary>
        public static bool SoftShadowUmbraFloor { get; set; } = false;
        /// <summary>Solid background color when <see cref="ActiveEnvironmentType"/> is <see cref="EnvironmentType.Color"/>.</summary>
        public static Vector3 EnvironmentColor { get; set; } = new Vector3(0.12f, 0.13f, 0.16f);
        /// <summary>
        /// Project-relative path to the HDR equirect used for CubeMap sky / IBL
        /// (e.g. <c>content/sky/studio.hdr</c>). Empty = engine fallback search.
        /// </summary>
        public static string EnvironmentHdrPath { get; set; } = "";
        /// <summary>
        /// Raised after a <c>.scene</c> load applies <see cref="EnvironmentHdrPath"/> /
        /// environment type (editor open, mid-play <c>OpenScene</c>, etc.).
        /// Hosts that own the IBL bake (SceneView) should restart probes when the path changes.
        /// </summary>
        public static Action? OnSceneRenderSettingsApplied { get; set; }
        /// <summary>
        /// Multiplier on CubeMap IBL (irradiance / specular env) relative to the engine
        /// exposure base. 1 = default; up to 8 for dim space / nebula HDRs.
        /// Does not apply under PBR sky (that uses <see cref="PbrSkyIblIntensityScale"/>).
        /// </summary>
        public static float EnvironmentHdrBrightness
        {
            get => _environmentHdrBrightness;
            set => _environmentHdrBrightness = Math.Clamp(value, 0.05f, 8f);
        }
        private static float _environmentHdrBrightness = 1f;
        /// <summary>
        /// Authored ambient / sky strength (EnvironmentIntensity × HDR/PBR scale).
        /// Used by the skybox pass always. Deferred geometry lighting uses
        /// <see cref="LightingEnvironmentIntensityPush"/> instead (0 when IBL off).
        /// </summary>
        public static float EffectiveEnvironmentIntensity =>
            Math.Max(0f, EnvironmentIntensity)
                * (UsesPbrSky
                    ? PbrSkyIblIntensityScale
                    : EnvironmentHdrBrightness);

        /// <summary>Default EnvironmentIntensity when unset (editor SceneView also forces this).</summary>
        public const float DefaultEnvironmentIntensity = 0.35f;

        /// <summary>
        /// Deferred lighting push for hemi + probe IBL. Positive when <see cref="EnableIBL"/>
        /// is on; zero when off so geometry is black without lights. The CubeMap/PBR skybox
        /// pass is independent and stays bright (does not use this push).
        /// </summary>
        public static float LightingEnvironmentIntensityPush =>
            EnableIBL ? EffectiveEnvironmentIntensity : 0f;
        /// <summary>True when the skybox should sample the environment cubemap.</summary>
        public static bool UsesCubeMapSky => ActiveEnvironmentType == EnvironmentType.CubeMap;
        /// <summary>True when procedural Bruneton / Hillaire PBR sky is active.</summary>
        public static bool UsesPbrSky => ActiveEnvironmentType == EnvironmentType.PbrSky;
        public static bool IsDeferredPass { get; set; } = false;
        public static Vector2 PrevJitter { get; set; } = Vector2.Zero;
        public static TexCube? EnvironmentMap { get; set; }

        /// <summary>
        /// Live clear-sky atmosphere LUTs + SH buffer when PBR sky is active.
        /// Volumetric clouds should read this and <see cref="PbrSkySettings.Current"/> — not trigger IBL rebakes.
        /// </summary>
        public static IAtmosphereProvider? Atmosphere { get; set; }

        /// <summary>True when deferred should prefer sky SH over the irradiance cubemap.</summary>
        public static bool UsesPbrSkySh => UsesPbrSky && Atmosphere is { SkyShReady: true };

        public static Func<(GraphNode? selectedNode, Vector3 position, int editMode, int spaceMode)>? GetEditorStateKeys;

        public static void UpdateCurrentUpscaler() {}
        public static void Initialize(int w, int h) {}
        public static void Resize(int w, int h) {}
        public static void Present(Draw2D uiRenderer, Vector2 pos, Vector2 size) {}
        public static void Shutdown() { Current?.Dispose(); Current = null; }
        public static void RenderScene(GameGraph graph)
        {
            if (Current != null && VulkanRTManager.Current != null)
            {
                RenderScene(graph, VulkanRTManager.Current);
            }
        }
        public static void RenderScene(GameGraph graph, RenderTarget2D rt)
        {
            if (Current != null && VulkanRTManager.Current != null)
            {
                RenderScene(graph, VulkanRTManager.Current);
            }
        }
        public static void RenderScene(GameGraph graph, VulkanRTManager rt) 
        {
            if (Current != null && rt != null)
            {
                VulkanRTManager.Current = rt;
                CameraComponent? cam = null;
                foreach (var r in graph.AllRenderables)
                {
                    cam = r.Owner?.GetComponent<CameraComponent>();
                    if (cam != null) break;
                }
                if (cam != null)
                {
                    Current.Render(rt, cam, graph);
                }
            }
        }

        public GameRenderer()
        {
            lock (_instances)
            {
                _instances.Add(this);
            }
            Current = this;
        }

        public void Bake(GameGraph graph)
        {
            Bake(graph, VulkanRTManager.Current);
        }

        /// <summary>
        /// Bake against an explicit RT. Embedded previews must pass their own RT — relying on
        /// ambient <see cref="VulkanRTManager.Current"/> binds a second RasterManager to SceneView.
        /// </summary>
        public void Bake(GameGraph graph, VulkanRTManager? rt)
        {
            // Finish CPU record/submit. Do not GPU-stall the editor UI thread — that WaitFence
            // chain is a solid ~60 FPS lock whenever a real scene is in the viewport.
            if (ProjectInfo.Mode != EngineMode.Editor)
                Wait();
            else if (IsRenderTaskInFlight)
            {
                // Scene replace must not skip Bake (Depot frame may still be finishing).
                // Wait it out instead of returning with an empty ECS / atlas.
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[GameRenderer] Bake: waiting for in-flight render before scene bake");
                WaitForActiveRenderTask();
            }
            // Never DeviceWaitIdle here — on a shared device with tool previews / FrameSync live
            // it permanently tanks editor cadence to ~4–8 FPS. Fence-wait our own submits only.
            if (rt != null && !SkipRaytracePass && ProjectInfo.Mode != EngineMode.Editor)
            {
                try
                {
                    _rasterManager?.WaitForFrameGpuComplete(0);
                    _rasterManager?.WaitForFrameGpuComplete(1);
                    rt.WaitForPostProcessGpuComplete(0);
                    rt.WaitForPostProcessGpuComplete(1);
                    rt.Context.FrameSync.ResetSlotBookkeeping();
                }
                catch (Exception ex)
                {
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[GameRenderer] Bake fence wait: {ex.Message}");
                }
            }

            graph.UpdateAnimationMatrices();
            graph.BakeToECS(_ecsWorld.Registry);
            PrewarmGpuMeshes(_ecsWorld.Registry);

            if (rt != null)
            {
                EnsureResources(rt, rt.Width, rt.Height);
                PrewarmRenderGpuResources(_ecsWorld.Registry, graph);
                rt.PrewarmMaterialTexturesForRegistry(_ecsWorld.Registry);
                PrewarmEditorDrawMeshes(rt);
                rt.WaitForTexturesECS(_ecsWorld);
                rt.PrewarmMaterialTexturesForRegistry(_ecsWorld.Registry);
                rt.ProcessPendingTextureImports();
                if (rt.ConsumeMaterialTexturesBecameReady())
                    RasterManager?.InvalidateResolveCaches();
                if (rt.DescriptorDirty)
                    rt.UpdateDescriptors();
            }
        }

        /// <summary>
        /// Incrementally syncs scene-graph transforms/materials into the ECS registry.
        /// Call each editor frame (play or stopped) before <see cref="Render"/>.
        /// </summary>
        public void SyncFromGraph(GameGraph graph)
        {
            if (graph == null) return;
            graph.BakeToECS(_ecsWorld.Registry);
            PrewarmRenderGpuResources(_ecsWorld.Registry, graph);
        }

        /// <summary>
        /// Main-thread GPU upload for skeletal instances and global mesh atlas entries.
        /// Must run after <see cref="GameGraph.BakeToECS"/> so new renderables are in the registry.
        /// </summary>
        private int _prewarmStructureVersion = int.MinValue;
        private int _prewarmSkeletalCount = -1;

        private void PrewarmRenderGpuResources(ECSRegistry registry, GameGraph? graph = null)
        {
            var rt = VulkanRTManager.Current;
            if (rt == null) return;

            int skeletalCount = CountSkeletalRenderables(registry);
            int structureVersion = graph?.StructureVersion ?? -1;
            // Same structure + same skeletal count → mesh GPU imports already done.
            // Still nudge Full-RT BLAS every frame so post-reload hold can see builds.
            PrewarmRtBlas(registry, rt);
            if (structureVersion == _prewarmStructureVersion && skeletalCount == _prewarmSkeletalCount)
                return;

            int skeletalBefore = _prewarmSkeletalCount < 0 ? 0 : _prewarmSkeletalCount;
            rt.PrewarmSkeletalInstancesForRegistry(registry);
            RasterManager?.PrewarmGlobalMeshes(registry);
            if (skeletalCount > 0 && skeletalBefore == 0)
                RasterManager?.InvalidateResolveCaches();

            _prewarmStructureVersion = structureVersion;
            _prewarmSkeletalCount = skeletalCount;
        }

        private static void PrewarmRtBlas(ECSRegistry registry, VulkanRTManager rt)
        {
            for (int i = 0; i < registry.EntityCount; i++)
            {
                if (!registry.EntityActive[i] || (registry.ComponentMask[i] & ECSRegistry.MaskRenderable) == 0)
                    continue;
                var kind = registry.Renderables[i].RenderKind;
                if (kind != RenderKind.Raytraced && kind != RenderKind.RasterizerRT)
                    continue;
                var mesh = registry.Renderables[i].Mesh;
                if (mesh == null)
                    continue;
                rt.GetOrImportMesh(mesh);
                rt.EnsureMeshBlas(mesh, highPriority: kind == RenderKind.Raytraced);
            }
        }

        private static int CountSkeletalRenderables(ECSRegistry registry)
        {
            int count = 0;
            for (int i = 0; i < registry.EntityCount; i++)
            {
                if (registry.EntityActive[i]
                    && (registry.ComponentMask[i] & ECSRegistry.MaskRenderable) != 0
                    && registry.Renderables[i].IsSkeletal)
                {
                    count++;
                }
            }
            return count;
        }

        /// <summary>
        /// Upload meshes to the GPU on the main thread during Bake, so the render thread
        /// never submits one-off BLAS builds mid command-buffer recording (which can hang
        /// the queue and trigger ErrorDeviceLost on the next submit).
        /// </summary>
            private static void PrewarmGpuMeshes(ECSRegistry registry)
        {
            var rt = VulkanRTManager.Current;
            if (rt == null) return;

            for (int i = 0; i < registry.EntityCount; i++)
            {
                if (!registry.EntityActive[i] || (registry.ComponentMask[i] & ECSRegistry.MaskRenderable) == 0)
                    continue;

                var mesh = registry.Renderables[i].Mesh;
                if (mesh != null)
                {
                    rt.GetOrImportMesh(mesh);
                    var kind = registry.Renderables[i].RenderKind;
                    if (kind == RenderKind.Raytraced || kind == RenderKind.RasterizerRT)
                        rt.EnsureMeshBlas(mesh, highPriority: kind == RenderKind.Raytraced);
                    if (mesh.LodGroup != null)
                    {
                        foreach (var lodMesh in mesh.LodGroup.Levels)
                        {
                            if (lodMesh != mesh)
                            {
                                rt.GetOrImportMesh(lodMesh);
                                if (kind == RenderKind.Raytraced || kind == RenderKind.RasterizerRT)
                                    rt.EnsureMeshBlas(lodMesh, highPriority: kind == RenderKind.Raytraced);
                            }
                        }
                    }
                }
            }
        }

        private static void PrewarmEditorDrawMeshes(VulkanRTManager rt)
        {
            var gridMesh = VulkanRasterManager.GetGridMesh?.Invoke();
            if (gridMesh != null)
                rt.GetOrImportMesh(gridMesh);

            var notesMesh = VulkanRasterManager.GetSceneNotesMesh?.Invoke();
            if (notesMesh != null)
                rt.GetOrImportMesh(notesMesh);

            // Collision-box wires: main-thread capture + upsert (record thread must not rebuild).
            VulkanRasterManager.CaptureCollisionBoxOverlay?.Invoke();
            var collisionMesh = VulkanRasterManager.GetCollisionBoxOverlayMesh?.Invoke();
            if (collisionMesh != null)
                rt.UpsertImportedMesh(collisionMesh);

            VulkanRasterManager.CaptureMeshEditOverlay?.Invoke();
            VulkanRasterManager.EnumerateMeshEditOverlayMeshes(m => rt.UpsertImportedMesh(m));

            var gizmoRoots = VulkanRasterManager.GetGizmoRoots?.Invoke();
            if (gizmoRoots == null) return;

            for (int i = 0; i < gizmoRoots.Count; i++)
                PrewarmGizmoMeshesRecursive(gizmoRoots[i], rt);
        }

        private static void PrewarmGizmoMeshesRecursive(GraphNode node, VulkanRTManager rt)
        {
            if (!node.IsActive || !node.IsVisible) return;
            var kids = node.Children;
            int count = kids.Count;
            for (int i = 0; i < count; i++)
            {
                var child = kids[i];
                if (child is StaticMeshComponent sm && sm.Mesh != null)
                    rt.GetOrImportMesh(sm.Mesh);
                else if (child is SkeletalMeshComponent sk && sk.Mesh != null)
                    rt.GetOrImportMesh(sk.Mesh);
            }
            for (int i = 0; i < count; i++)
            {
                if (kids[i] is GraphNode gn)
                    PrewarmGizmoMeshesRecursive(gn, rt);
            }
        }

        public void Update(float dt)
        {
            _ecsWorld.Update(dt);
            if (!MinimalToolPreview)
                Virtual3D.Audio.RainWeatherAudio.Tick(dt);
        }

        /// <summary>
        /// Waits only for the CPU-side render task to finish (i.e. all GPU work has been
        /// <em>submitted</em>). Does NOT block on GPU fence completion — the caller must
        /// either use <see cref="GetRenderFinishedSemaphore"/> to chain GPU work or call
        /// <see cref="WaitForGpuFrameComplete"/> directly when a CPU-side sync point is
        /// unavoidable.
        /// </summary>
        /// <summary>
        /// Game builds overlap CPU presentation with GPU scene recording: the main thread does not
        /// wait on render-thread fence waits; swapchain/UI work chains via semaphores instead.
        /// </summary>
        private static bool UseOverlappedGameRendering =>
            ProjectInfo.Mode == EngineMode.Game || ProjectInfo.Mode == EngineMode.Editor;

        /// <summary>
        /// True while the background record/submit task is still inside GPU fence waits.
        /// SceneView must not join that task on the UI thread — that is what pins the editor to ~60 FPS.
        /// Navigation present is the exception: it joins on purpose so the blit matches the mouse.
        /// </summary>
        public bool IsRenderTaskInFlight =>
            _activeRenderTask != null && !_activeRenderTask.IsCompleted;

        /// <summary>
        /// Editor camera look, fly, or pan. Lighting uses a cheaper cascade/RT path, and
        /// SceneView presents the frame it just recorded instead of the previous one.
        /// </summary>
        public static bool EditorViewportNavigating { get; set; }

        /// <summary>
        /// RMB editor look. Stays on the deferred present used by play-in-editor so mouse
        /// samples are not stalled behind a synchronous viewport wait. Fly/pan keep
        /// <see cref="EditorViewportNavigating"/>'s immediate present.
        /// </summary>
        public static bool EditorViewportFreeLook { get; set; }

        /// <summary>
        /// RMB is rotating the editor camera. Skips graph/scene-graph work for the hold.
        /// Present/input only — does not cut RT shading.
        /// </summary>
        public static bool EditorCameraLooking { get; set; }

        /// <summary>Completed viewport images per second (UiStable copies), separate from the UI loop.</summary>
        public static int ViewportFramesPerSecond { get; private set; }

        private static int _viewportImageCount;
        private static long _viewportFpsWindowStart;
        private static float _viewportFpsEma = -1f;

        /// <summary>Count one finished viewport image. The overlay samples this about once a second.</summary>
        public static void NoteViewportImage()
        {
            _viewportImageCount++;
        }

        /// <summary>Refresh <see cref="ViewportFramesPerSecond"/> from images finished since the last sample.</summary>
        public static int SampleViewportFramesPerSecond()
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (_viewportFpsWindowStart == 0)
                _viewportFpsWindowStart = now;
            double seconds = (now - _viewportFpsWindowStart) / (double)System.Diagnostics.Stopwatch.Frequency;
            if (seconds >= 0.35)
            {
                float instant = (float)(_viewportImageCount / seconds);
                // EMA so uncapped Mailbox micro-variance does not thrash the overlay 280↔340.
                _viewportFpsEma = _viewportFpsEma < 0f
                    ? instant
                    : _viewportFpsEma * 0.65f + instant * 0.35f;
                ViewportFramesPerSecond = (int)Math.Round(_viewportFpsEma);
                _viewportImageCount = 0;
                _viewportFpsWindowStart = now;
            }
            return ViewportFramesPerSecond;
        }

        /// <summary>
        /// Kick a navigation frame without draining GPU slots. SceneView now uses the
        /// deferred after-present path for WASD/look; this remains for callers that still
        /// want a non-blocking kick with the latest camera pose.
        /// </summary>
        public void PresentNavigationFrame(VulkanRTManager rt, CameraComponent camera, GameGraph graph)
        {
            TryRender(rt, camera, graph);
        }

        public void Wait() => Wait(System.Threading.Timeout.InfiniteTimeSpan);

        /// <summary>
        /// Wait for the in-flight render task. Use a finite timeout for StopPlay / scene
        /// reload — infinite Wait hung Shift+Esc when a play frame never completed.
        /// </summary>
        public void Wait(TimeSpan timeout)
        {
            if (_activeRenderTask == null)
                return;

            try
            {
                if (timeout == System.Threading.Timeout.InfiniteTimeSpan)
                {
                    _activeRenderTask.Wait();
                }
                else if (!_activeRenderTask.Wait(timeout))
                {
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose(
                        $"[GameRenderer] Wait: render task timed out after {timeout.TotalMilliseconds:0} ms");
                }
            }
            catch (Exception ex)
            {
                var root = ex is AggregateException ae ? ae.GetBaseException() : ex;
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[GameRenderer] Wait: {root.GetType().Name}: {root.Message}");
            }

            VulkanRTManager.Current?.ProcessPendingMeshInvalidations();
        }

        /// <summary>
        /// Returns the frame timeline semaphore used for GPU chaining after rendering.
        /// Pair with <see cref="GetRenderFinishedTimelineValue"/> for the wait value.
        /// </summary>
        public Virtual3D.Graphics.TimelineSemaphore? GetRenderFinishedSemaphore()
        {
            var rt = VulkanRTManager.Current;
            if (rt == null) return null;
            return ((Virtual3D.Graphics.IRenderContext)rt).FrameTimelineSemaphore;
        }

        public ulong GetRenderFinishedTimelineValue()
            => VulkanRTManager.Current?.RenderFinishedTimelineValue(_lastSubmitFrameIndex) ?? 0;

        /// <summary>
        /// Blocks the calling CPU thread until the GPU has finished the current frame.
        /// Prefer <see cref="GetRenderFinishedSemaphore"/> for normal rendering; only use
        /// this when a hard CPU sync is required (e.g. readback, screenshot).
        /// </summary>
        public void WaitForGpuFrameComplete()
        {
            int fIdx = _lastSubmitFrameIndex;
            _rasterManager?.WaitForFrameGpuComplete(fIdx);
            VulkanRTManager.Current?.WaitForPostProcessGpuComplete(fIdx);
        }

        /// <summary>
        /// Both ping-pong slots can still be executing (graphics + async compute).
        /// Shared host-visible resources (bone SSBO, particle poses, mesh cache) must
        /// not be overwritten until every in-flight 3D submit has finished.
        /// </summary>
        public void WaitForAllGpuSlotsComplete()
        {
            for (int i = 0; i < 2; i++)
            {
                _rasterManager?.WaitForFrameGpuComplete(i);
                VulkanRTManager.Current?.WaitForPostProcessGpuComplete(i);
                // Native hot path: never wait FSR fences when lifecycle is Off.
                if (FsrFrameGraph.MayTouchFsrGpu(_fsrLifecycle)
                    && Upscaling == UpScalingType.FSR3
                    && _currentUpscaler is FSR3Upscaler fsr
                    && fsr.IsNativeReady)
                {
                    fsr.WaitForGpuComplete(i);
                }
            }
        }

        /// <summary>Wait FSR fence for a ping-pong slot only while FSR is actively dispatching.</summary>
        private void WaitForFsrSlotIfNeeded(int frameIdx)
        {
            if (!FsrFrameGraph.MayTouchFsrGpu(_fsrLifecycle)
                || Upscaling != UpScalingType.FSR3
                || _currentUpscaler is not FSR3Upscaler fsr
                || !fsr.IsNativeReady)
                return;
            fsr.WaitForGpuComplete(frameIdx);
        }

        /// <summary>
        /// True when the last submitted raster/PP GPU work is already finished.
        /// Does not block — used by editor outline so present-thread waits cannot
        /// overlap the next overlapped record's vkResetFences.
        /// </summary>
        public bool IsGpuFrameComplete()
        {
            int fIdx = _lastSubmitFrameIndex;
            if (_rasterManager != null && !_rasterManager.IsFrameGpuComplete(fIdx))
                return false;
            var rt = VulkanRTManager.Current;
            if (rt != null && !rt.IsPostProcessGpuComplete(fIdx))
                return false;
            return true;
        }

        /// <summary>
        /// Waits until the color buffer is safe to sample for UI blit.
        /// Embedded previews (<see cref="SkipRaytracePass"/>) only submit the raster path and
        /// must not wait on the shared post-process semaphore chain.
        /// Uses <see cref="_lastSubmitFrameIndex"/> — prefer the overload with an explicit
        /// frame slot from overlapped ContinuWith so a late slot-0 copy does not wait on slot 1.
        /// </summary>
        public void WaitForPresentationComplete()
            => WaitForPresentationComplete(_lastSubmitFrameIndex);

        /// <summary>
        /// Waits until the given ping-pong slot's raster/PP (and FSR if active) GPU work is done.
        /// </summary>
        public void WaitForPresentationComplete(int frameIdx)
        {
            Profiler.BeginSampleIfCapturing("VK: WaitForPresentation");
            int fIdx = frameIdx < 0 ? 0 : (frameIdx & 1);
            if (_rasterManager != null && !_rasterManager.WaitForFrameGpuComplete(fIdx, 2_000_000_000UL))
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[GameRenderer] Raster fence wait timed out (frame {fIdx}).");
                RtHangDiag.OnRasterTimeout(fIdx);
            }
            if (!SkipRaytracePass)
                VulkanRTManager.Current?.WaitForPostProcessGpuComplete(fIdx);
            if (DeferPresentationSemaphoreSignal()
                && FsrFrameGraph.MayTouchFsrGpu(_fsrLifecycle)
                && _currentUpscaler is FSR3Upscaler fsrWait)
            {
                fsrWait.WaitForGpuComplete(fIdx);
                if (fsrWait.IsGpuComplete(fIdx) && VulkanRTManager.Current != null)
                    VulkanRTManager.Current.UpscalePresentWritten = true;
            }
            else if (DeferPresentationSemaphoreSignal() && Upscaling == UpScalingType.TSR3)
            {
                _currentUpscaler?.WaitForGpuComplete(fIdx);
            }
            Profiler.EndSampleIfCapturing("VK: WaitForPresentation");
        }

        private int _lastSubmitFrameIndex;
        public int LastSubmitFrameIndex => _lastSubmitFrameIndex;
        private readonly System.Threading.Tasks.Task?[] _frameSlotTasks = new System.Threading.Tasks.Task?[2];
        /// <summary>Monotonic id per overlapped kick — UiStable publish must not go backwards.</summary>
        private long _uiStableKickGen;
        private long _uiStablePublishedGen;
        private readonly object _uiStablePublishGate = new();

        private static bool _lodDiagnosticSessionStarted;

        /// <summary>
        /// Renders using this GameRenderer instance without permanently overwriting the static
        /// <see cref="Current"/> and <see cref="VulkanRTManager.Current"/> slots.
        /// Use this for secondary/preview renderers (e.g. blend space editor, material preview)
        /// so the main scene renderer is not displaced as the active Current renderer.
        /// </summary>
        public bool RenderIsolated(VulkanRTManager rt, CameraComponent camera, GameGraph graph)
        {
            // Never stack isolated frames. Tool previews kick async and return immediately so the
            // AfterSwapchainPresent callback cannot GPU-stall the editor.
            if (IsRenderTaskInFlight)
                return false;

            var prevRenderer = Current;
            var prevRT       = VulkanRTManager.Current;
            int prevFrameIndex = FrameIndex;
            var prevRasterInstance = VulkanRasterManager.FindForRt(prevRT)
                ?? prevRenderer?.RasterManager;
            try
            {
                Render(rt, camera, graph);
                // Full scene path must finish before restoring globals. Tool previews
                // (SkipRaytracePass) own Current inside their worker task — do not Wait here.
                if (!SkipRaytracePass)
                    Wait();
                return true;
            }
            finally
            {
                FrameIndex              = prevFrameIndex;
                Current                 = prevRenderer;
                VulkanRTManager.Current = prevRT;
                if (prevRasterInstance != null)
                    VulkanRasterManager.PromoteInstance(prevRasterInstance);
            }
        }

        /// <summary>
        /// Temporarily binds this renderer and RT as <see cref="Current"/> /
        /// <see cref="VulkanRTManager.Current"/> so callers can safely read
        /// <see cref="VulkanRTManager.ColorOutputTex"/> or run GPU sync after
        /// <see cref="RenderIsolated"/>.
        /// </summary>
        public void WithRenderContext(VulkanRTManager rt, Action action)
        {
            var prevRenderer = Current;
            var prevRT       = VulkanRTManager.Current;
            try
            {
                Current                 = this;
                VulkanRTManager.Current = rt;
                action();
            }
            finally
            {
                Current                 = prevRenderer;
                VulkanRTManager.Current = prevRT;
            }
        }

        public void Render(Virtual3D.Graphics.IRenderContext ctx, CameraComponent camera, GameGraph graph)
        {
            if (ctx is Virtual3D.Graphics.DX12.RenderContextDX12 dxCtx)
            {
                RenderDx12(dxCtx, camera, graph);
                return;
            }
            if (ctx is not VulkanRTManager rt)
                throw new ArgumentException("Render requires VulkanRTManager or RenderContextDX12.", nameof(ctx));
            Render(rt, camera, graph);
        }

        /// <summary>DX12 deferred frame: mesh pass + GTAO + cinematic SSR via <see cref="RasterManagerDX12"/>.</summary>
        public void RenderDx12(Virtual3D.Graphics.DX12.RenderContextDX12 ctx, CameraComponent camera, GameGraph graph)
        {
            _renderContextDx12 = ctx;
            try
            {
                if (_rasterManagerDx12 == null)
                    _rasterManagerDx12 = new Virtual3D.Graphics.DX12.RasterManagerDX12((Virtual3D.Graphics.DX12.GraphicsAPIDX12)ctx.Graphics, ctx);

                if (graph != null)
                    SyncFromGraph(graph);

                var view = camera.GetViewMatrix();
                var proj = camera.GetProjectionMatrix();
                // Match Vulkan: CamPos from Invert(view); near/far from the camera lens.
                var camPos = Matrix4.Invert(view).ExtractTranslation();
                float near = camera.NearPlane;
                float far = camera.FarPlane;
                // DX12: never run GTAO/SSR until those passes match Vulkan depth/normal space.
                bool enableSsr = false;
                bool enableGtao = false;
                if (Virtual3D.Graphics.Graphics.Backend != Virtual3D.Graphics.GraphicsBackend.DX12)
                {
                    enableSsr = EnableCinematicSSR
                        || InstancePostProcesses.Exists(p => p is Virtual3D.World.CinematicSSR { Enabled: true });
                    enableGtao = EnableGtao;
                }

                // Inject/remove Sun+Moon on the live ECS before lighting upload.
                // Always sync: leaving PBR sky must deactivate celestial lights (and their shadows).
                _rasterManagerDx12.SyncPbrSkyCelestialLightsToRegistry(_ecsWorld.Registry);

                // Bake LUTs/IBL outside the frame command list (nested ExecuteImmediate is unsafe).
                _rasterManagerDx12.PreparePbrSky();

                ctx.Graphics.ExecuteImmediate(Virtual3D.Graphics.QueueKind.Graphics, cmd =>
                {
                    _rasterManagerDx12.RenderFrame(
                        cmd, _ecsWorld.Registry, in view, in proj, camPos, near, far,
                        enableGtao: enableGtao,
                        enableSsr: enableSsr);
                });
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GameRenderer.RenderDx12] {ex.GetType().Name}: {ex.Message}");
                if (ctx.Graphics is Virtual3D.Graphics.DX12.GraphicsAPIDX12 dx)
                    dx.DumpDebugMessages("RenderDx12");
                throw;
            }
        }

        /// <summary>Ensure a DX12 render context exists when the graphics backend is DX12.</summary>
        public Virtual3D.Graphics.DX12.RenderContextDX12 EnsureDx12Context(uint width, uint height)
        {
            if (_renderContextDx12 == null)
            {
                var api = (Virtual3D.Graphics.DX12.GraphicsAPIDX12)Virtual3D.Graphics.Graphics.API;
                _renderContextDx12 = new Virtual3D.Graphics.DX12.RenderContextDX12(api, width, height);
            }
            else
            {
                _renderContextDx12.Resize(width, height);
            }
            return _renderContextDx12;
        }

            public void Render(VulkanRTManager rt, CameraComponent camera, GameGraph graph)
            {
                TryRender(rt, camera, graph);
            }

            /// <summary>
            /// Same as <see cref="Render(VulkanRTManager, CameraComponent, GameGraph)"/> but returns
            /// false when the editor skip path no-ops because a prior task is still in flight.
            /// </summary>
            public bool TryRender(VulkanRTManager rt, CameraComponent camera, GameGraph graph)
            {
                if (_disposing)
                    return false;

                // Editor SceneView: never join the GPU fence wait on this thread (60 Hz lock).
                // Skip the kick if the previous record/submit is still running.
                // Embedded tool previews (SkipRaytracePass) call Wait()/WaitForPresentationComplete
                // after Render — skipping here leaves the blit on a black/stale SDR buffer.
                if (ProjectInfo.Mode == EngineMode.Editor && IsRenderTaskInFlight && !SkipRaytracePass && !GameManager.CineExportInProgress)
                    return false;

                RenderAfterInFlightGate(rt, camera, graph);
                return true;
            }

            private void RenderAfterInFlightGate(VulkanRTManager rt, CameraComponent camera, GameGraph graph)
            {
                if (Profiler.CaptureActive)
                {
                    Profiler.SetContext("Mode", ProjectInfo.IsPlaySession ? "Playing" : "Editor");
                    Profiler.SetContext("SceneView", "active");
                }

                if (_activeRenderTask != null)
                {
                    Profiler.BeginSampleIfCapturing("CPU: WaitPrevRenderTask");
                    try
                    {
                        _activeRenderTask.Wait();
                    }
                    catch (Exception ex)
                    {
                        // A faulted overlapped task must not poison every later Present.
                        // Wait() rethrows AggregateException forever if we leave it uncleared.
                        var root = ex is AggregateException ae ? ae.GetBaseException() : ex;
                        Console.WriteLine($"[GameRenderer] Previous render task failed: {root.GetType().Name}: {root.Message}");
                    }
                    Profiler.EndSampleIfCapturing("CPU: WaitPrevRenderTask");
                    _activeRenderTask = null;
                    // Execute finished (FSR submitted) but GPU may still sample MainSdr — drain
                    // that slot's FSR fence before resize / next record rewrites shared inputs.
                    if (FsrFrameGraph.MayTouchFsrGpu(_fsrLifecycle))
                        WaitForFsrSlotIfNeeded(_lastSubmitFrameIndex);
                }

                int fbW = rt.Width;
                int fbH = rt.Height;
                // Scale changes deferred mid-UI Draw2D land here (AfterPresent / next kick).
                rt.ApplyPendingResize();
                EnsureResources(rt, fbW, fbH);
                // FSR_Init only when resize is done and no record/submit is in flight.
                TryCompletePendingFsrNativeInit(rt);
                _renderRasterManager = EnsureRasterManagerForRenderTarget(rt);
                VirtualRenderNative.NotifyFrame(rt.Context);

                // Shared GPU resources (bone SSBO, particle poses) are not fully ping-ponged.
                // Pipelined frames wait only the slot we are about to reuse; skeletal scenes
                // still drain both slots so skinned SSBO uploads cannot race the GPU.
                if (!SkipRaytracePass && !GameManager.CineExportInProgress)
                {
                    Profiler.BeginSampleIfCapturing("CPU: WaitGpuSlot");
                    try
                    {
                        // Wait the slot we reuse. While FSR is live, also wait the *other*
                        // slot's FSR fence: MainSdr/velocity/depth are single-buffered and FSR
                        // samples them — RMB / settings UI churn used to let slot N+1 rewrite
                        // those images while slot N's FSR was still reading (AMD queue hang).
                        if (EngineSettings.RenderJobsEnabled
                            && UseOverlappedGameRendering
                            && !HasSkeletalNodes)
                        {
                            int upcoming = UseRustFrameLifecycle
                                ? FrameIndex
                                : (int)((_frameCount + 1) % 2);
                            Rm?.WaitForFrameGpuComplete(upcoming);
                            rt?.WaitForPostProcessGpuComplete(upcoming);
                            WaitForFsrSlotIfNeeded(upcoming);
                            if (FsrFrameGraph.MayTouchFsrGpu(_fsrLifecycle))
                                WaitForFsrSlotIfNeeded(1 - upcoming);
                        }
                        else
                        {
                            WaitForAllGpuSlotsComplete();
                        }
                    }
                    catch (Exception ex)
                    {
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[GameRenderer] GPU wait: {ex.Message}");
                    }
                    Profiler.EndSampleIfCapturing("CPU: WaitGpuSlot");
                }

            // Kick the GPU-fence wait for the upcoming frame index in parallel with CPU setup below.
            // vkWaitForFences is thread-safe, but vkResetFences is not — RenderECS resets the same
            // fences, so ExecuteRenderPipeline must await this task before recording starts.
            // For C# frame lifecycle, next FrameIndex = (_frameCount+1) % 2.
            // With UseRustFrameLifecycle, FrameIndex is already set by Rust before HostRender runs.
            if (Rm != null)
                Rm.SignalRasterFinishedSemaphore = !SkipRaytracePass && !GameManager.CineExportInProgress;
            bool waitPostProcessFence = !SkipRaytracePass;
            // Tool previews: do not kick a background pre-wait. That wait used to block on compute
            // fences stuck behind SceneView FrameSync, and RenderIsolated.Wait() joined it.
            if (!UseOverlappedGameRendering && !SkipRaytracePass && !GameManager.CineExportInProgress)
            {
                int preWaitIdx = UseRustFrameLifecycle
                    ? FrameIndex
                    : (int)((_frameCount + 1) % 2);
                var rm  = Rm;
                var rtm = rt;
                var fsrWait = Upscaling == UpScalingType.FSR3 ? _currentUpscaler as FSR3Upscaler : null;
                _framePreWaitTask = System.Threading.Tasks.Task.Run(() =>
                {
                    rm?.WaitForFrameGpuComplete(preWaitIdx);
                    if (waitPostProcessFence)
                        rtm?.WaitForPostProcessGpuComplete(preWaitIdx);
                    // Only the slot we reuse — not the other (keeps frame overlap).
                    fsrWait?.WaitForGpuComplete(preWaitIdx);
                });
            }
            else
            {
                _framePreWaitTask = null;
            }

            if (!_lodDiagnosticSessionStarted && MeshLodDiagnostics.Enabled)
            {
                MeshLodDiagnostics.BeginSession();
                _lodDiagnosticSessionStarted = true;
                if (!string.IsNullOrEmpty(MeshLodDiagnostics.LogFilePath))
                    EngineDiagnostics.LogVerbose($"[MeshLod] Diagnostic log: {MeshLodDiagnostics.LogFilePath}");
            }

            if (!SkipRaytracePass)
            {
                EnsureUserMaterialTexturesImported(_ecsWorld.Registry);
                rt?.PrewarmMaterialTexturesForRegistry(_ecsWorld.Registry);
                rt?.ProcessPendingTextureImports();
                rt?.ProcessPendingMeshInvalidations();
                if (rt != null) PrewarmEditorDrawMeshes(rt);
                rt?.WaitForTexturesECS(_ecsWorld);
                rt?.PrewarmMaterialTexturesForRegistry(_ecsWorld.Registry);
                rt?.ProcessPendingTextureImports();
                // Maps that finished VFS→GPU upload must rebuild resolve materials so
                // Normal/Metallic leave the -1 (scalar) path and bind real indices.
                if (rt != null && rt.ConsumeMaterialTexturesBecameReady())
                {
                    Rm?.InvalidateResolveCaches();
                    // Bindless lightmaps just left Dummy2D — force another record so idle
                    // SceneView does not keep presenting the first post-bake wrong frame.
                    ForceDirtyBakeFrames(1);
                }
                if (rt != null && rt.DescriptorDirty)
                    rt.UpdateDescriptors();
            }
            else
            {
                // Tool preview: skip SceneView-heavy prewarm, but gizmo meshes + particle
                // sprites still need this RT's cache / bindless slots on the main thread.
                rt?.ProcessPendingMeshInvalidations();
                if (rt != null)
                    PrewarmEditorDrawMeshes(rt);
                PrepareToolPreviewParticleTextures(rt);
                if (!EnableParticles && rt != null && rt.DescriptorDirty)
                    rt.UpdateDescriptors();
            }

            if (!UseRustFrameLifecycle)
            {
                _frameCount++;
                // Embedded previews must not flip the shared static FrameIndex — SceneView's
                // FrameSync slots / PP waits / temporal god-ray history all key off it.
                if (!SkipRaytracePass)
                    FrameIndex = (int)(_frameCount % 2);
            }

            Current = this;
            VulkanRTManager.Current = rt;
            if (!SkipRaytracePass && Rm != null)
                VulkanRasterManager.PromoteInstance(Rm);
            _nearPlane = camera.NearPlane;
            _farPlane = camera.FarPlane;
            _currentFOV = camera.FieldOfView;

            if (EngineSettings.RenderJobsEnabled || EngineSettings.GraphJobsEnabled)
                _ = EngineJobSystem.WorkerCount;

            if (graph != null)
            {
                Profiler.BeginSampleIfCapturing("CPU: UpdateAnimationMatrices");
                graph.UpdateAnimationMatrices();
                Profiler.EndSampleIfCapturing("CPU: UpdateAnimationMatrices");

                bool structureDirty = graph.StructureDirty;
                bool graphDirty = graph.IsDirty;
                if (graphDirty)
                    graph.IsDirty = false;

                // Sync animated transforms / skeletal state into ECS every frame (cheap).
                Profiler.BeginSampleIfCapturing("CPU: BakeToECS");
                graph.BakeToECS(_ecsWorld.Registry);
                Profiler.EndSampleIfCapturing("CPU: BakeToECS");

                // Gizmo-dragged meshes leave large object motion that FSR/TAA reprojects as a
                // current↔previous ghost on that node only. Discard history while dragging.
                if (FreezeTraditionalShadowCache
                    && Upscaling == UpScalingType.FSR3
                    && _currentUpscaler is FSR3Upscaler fsrDrag)
                    fsrDrag.RequestHistoryReset(1);

                if (structureDirty)
                {
                    _dirtyBakeFrames = 3;
                    InvalidateCache();
                }
                else if (graphDirty)
                {
                    _dirtyBakeFrames = Math.Max(_dirtyBakeFrames, 1);
                }

                if (_dirtyBakeFrames > 0)
                {
                    Profiler.BeginSampleIfCapturing("CPU: Prewarm/BakeGpu");
                    if (ProjectInfo.Mode == EngineMode.Editor)
                    {
                        // BakeToECS already ran this frame. A full Bake() GPU-stalls both
                        // in-flight 3D slots and locks the editor to display refresh.
                        PrewarmRenderGpuResources(_ecsWorld.Registry, graph);
                    }
                    else
                    {
                        Bake(graph);
                    }
                    Profiler.EndSampleIfCapturing("CPU: Prewarm/BakeGpu");
                    _dirtyBakeFrames--;
                }
            }

            Profiler.BeginSampleIfCapturing("CPU: PrewarmRenderGpu");
            PrewarmRenderGpuResources(_ecsWorld.Registry, graph);
            Profiler.EndSampleIfCapturing("CPU: PrewarmRenderGpu");

            // 1. Perform ECS culling and updates synchronously on Gameplay/Main thread
            Profiler.BeginSampleIfCapturing("CPU: ECSWorld.Render");
            _ecsWorld.Render(camera);
            Profiler.EndSampleIfCapturing("CPU: ECSWorld.Render");

            // Update bone matrices (must be done after waiting because bone buffer is shared)
            Profiler.BeginSampleIfCapturing("CPU: UpdateBoneMatrices");
            rt.UpdateBoneMatrices(_ecsWorld.Registry);
            Profiler.EndSampleIfCapturing("CPU: UpdateBoneMatrices");

            // After raster manager exists: freeze VFX to the same graph pose BakeToECS just
            // copied into ECS. The render task must not re-read the live graph.
            Rm?.CaptureParticlePosesForFrame(graph);

            HasAnyRTNodes = false;
            HasSkeletalNodes = false;
            bool hasSkeletal = false;
            var reg = _ecsWorld.Registry;
            for (int i = 0; i < reg.EntityCount; i++)
            {
                if (reg.EntityActive[i] && (reg.ComponentMask[i] & ECSRegistry.MaskRenderable) != 0)
                {
                    var rKind = reg.Renderables[i].RenderKind;
                    if (rKind == RenderKind.Raytraced || rKind == RenderKind.RasterizerRT)
                    {
                        HasAnyRTNodes = true;
                    }
                    if (reg.Renderables[i].IsSkeletal)
                    {
                        hasSkeletal = true;
                    }
                }
            }
            // Graph backup: if a GraphNode is Raytraced but ECS lagged a frame, still run the RT path.
            if (!HasAnyRTNodes && graph != null && graph.HasRaytracedOrRasterizerRtNodes())
                HasAnyRTNodes = true;
            HasSkeletalNodes = hasSkeletal;

            var viewMatrix = camera.GetViewMatrix();
            var invViewMatrix = Matrix4.Invert(viewMatrix);
            // Match GraphNode.Forward (-Row2). Column2 diverges under pitch and breaks
            // celestial / volume paths when looking nearly straight up.
            var camForward = camera.Owner?.Forward
                ?? Vector3.Normalize(-invViewMatrix.Row2.Xyz);
            Renderer.CameraPosition = camera.Owner?.WorldPosition ?? invViewMatrix.ExtractTranslation();

            // Sync celestial Sun/Moon into the live ECS before cache matching / snapshot copy.
            // Always run so switching away from PBR sky deactivates the injected sun/moon (+ shadows).
            Rm?.SyncPbrSkyCelestialLightsToRegistry(_ecsWorld.Registry);
            _rasterManagerDx12?.SyncPbrSkyCelestialLightsToRegistry(_ecsWorld.Registry);

            var editorKeys = GetEditorStateKeys?.Invoke() ?? (null, Vector3.Zero, 0, 0);

            // Sub-pixel jitter when a temporal accumulator will resolve it (FSR Ready/Dispatching).
            // Do NOT jitter during Resizing: Upscaling is still None — unresoluted Halton
            // produces white silhouette fringes and costs FPS if cancel leaves Resizing stuck.
            PrevJitter = _currentJitter;
            bool temporalUpscale = _currentUpscaler != null
                && !SkipRaytracePass
                && ((Upscaling == UpScalingType.TSR3)
                    || (Upscaling == UpScalingType.FSR3 && FsrFrameGraph.MayTouchFsrGpu(_fsrLifecycle)));
            if (temporalUpscale)
                _currentJitter = NextHaltonJitter(_renderWidth, _renderHeight, _width, _height);
            else
            {
                _currentJitter = Vector2.Zero;
                _currentJitterPixels = Vector2.Zero;
            }

            // Always re-record. Command buffers use OneTimeSubmitBit; setting record=false to
            // replay a parked-camera CB is illegal Vulkan usage and on some drivers leaves the
            // buffer permanently un-beginable (black 3D + Begin spam while UI still draws).
            var cached = System.Threading.Volatile.Read(ref _cachedSnapshots[FrameIndex]);
            bool record = true;

            if (record)
            {
                if (cached == null)
                {
                    cached = new RenderFrameSnapshot
                    {
                        RegistrySnapshot = new ECSRegistry(),
                        VisibleEntitiesSnapshot = new List<int>(),
                        PostProcesses = new List<PostProcess>()
                    };
                    System.Threading.Volatile.Write(ref _cachedSnapshots[FrameIndex], cached);
                }

                // Copy state into cached snapshot (completely allocation-free!)
                if (cached.RegistrySnapshot.StructureMatches(_ecsWorld.Registry))
                    cached.RegistrySnapshot.CopyDynamicFrom(_ecsWorld.Registry);
                else
                    cached.RegistrySnapshot.CopyFrom(_ecsWorld.Registry);
                
                cached.VisibleEntitiesSnapshot.Clear();
                cached.VisibleEntitiesSnapshot.AddRange(_ecsWorld.VisibleEntities);
                
                cached.ViewMatrix = viewMatrix;
                // Keep the lens unjittered in the snapshot; RasterManager applies Halton after
                // the Vulkan Z remap so Apply/Remove stay symmetric on the same matrix.
                cached.ProjMatrix = camera.GetProjectionMatrix();
                cached.Near = camera.NearPlane;
                cached.Far = camera.FarPlane;
                cached.FOV = camera.FieldOfView;
                cached.CamPos = camera.Owner.WorldPosition;
                cached.CamForward = camForward;
                cached.Jitter = _currentJitter;
                cached.JitterPixels = _currentJitterPixels;
                cached.HasAnyRTNodes = HasAnyRTNodes;
                cached.HasSkeletalNodes = hasSkeletal;
                cached.SelectedNode = editorKeys.selectedNode;
                cached.SelectedNodePosition = editorKeys.position;
                cached.EditMode = editorKeys.editMode;
                cached.SpaceMode = editorKeys.spaceMode;
                
                cached.PostProcesses.Clear();
                cached.PostProcesses.AddRange(InstancePostProcesses);
            }

            bool gpuCullActive = GpuDrivenInstances && ProjectInfo.Mode == EngineMode.Editor && EnableEditorGpuCull;

            // Previews always use slot 0 so a single fence gates in-flight work (no ping-pong stalls).
            int submitFrameIdx = SkipRaytracePass
                ? 0
                : FrameIndex;
            _lastSubmitFrameIndex = submitFrameIdx;

            // Cinematic export must not touch the shared SceneView FrameSync timeline.
            // Export used to BeginFrameSlot / signal RasterComplete for thousands of frames, then
            // leave stale waits that pin deferred 3D to ~3–5 Hz while UI blit stays at 280 FPS.
            bool cineExport = GameManager.CineExportInProgress;
            if (Rm != null)
                Rm.SignalRasterFinishedSemaphore = !SkipRaytracePass && !cineExport;

            // Previews / export must not clear shared FrameSync slots — that races SceneView.
            if (!SkipRaytracePass && !cineExport)
            {
                rt?.Context.FrameSync.BeginFrameSlot(submitFrameIdx);
                // Do NOT ReservePresentationReady here. AllocateSignalValue at BeginFrameSlot
                // then Raster/PP allocate higher values and signal them first; FSR later signaling
                // the older reserved value violates timeline monotonicity and wedges AMD
                // (log: presentSig=5708 < pp=5712 → Raster/PresentSrc/FSR timeouts on frame 2).
                // FSR allocates Present at submit (after PP). CPU serializes Execute so the
                // other slot's Raster can wait on the previous frame's FSR-owned Present.
            }

            if (UseOverlappedGameRendering)
            {
                var slotTask = _frameSlotTasks[submitFrameIdx];
                if (slotTask != null && !slotTask.IsCompleted)
                    slotTask.Wait();
            }

            Rm?.CaptureGizmoDrawsForFrame(submitFrameIdx);

            // Offline export: full raster + tonemap on this thread, then CPU readback.
            if (GameManager.CineExportInProgress)
            {
                ExecuteRenderPipeline(rt, cached!, camera, record, submitFrameIdx);
                Rm?.WaitForFrameGpuComplete(submitFrameIdx);
                rt.WaitForPostProcessGpuComplete(submitFrameIdx);
                _activeRenderTask = null;
                _renderRasterManager = null;
                return;
            }

            // Tool previews: fire-and-forget like SceneView's deferred 3D. Never GPU-wait on the
            // UI / AfterSwapchainPresent thread — that is what made orbit feel like 1 FPS while
            // UpdateFrame still reported 1000+ FPS.
            if (SkipRaytracePass)
            {
                var capturedRt = rt;
                var capturedSnap = cached!;
                var capturedCam = camera;
                var capturedRecord = record;
                int pinnedFrame = submitFrameIdx;
                _activeRenderTask = System.Threading.Tasks.Task.Run(() =>
                {
                    var prevRenderer = Current;
                    var prevRT = VulkanRTManager.Current;
                    var prevRaster = VulkanRasterManager.FindForRt(prevRT) ?? prevRenderer?.RasterManager;
                    try
                    {
                        Current = this;
                        VulkanRTManager.Current = capturedRt;
                        ExecuteRenderPipeline(capturedRt, capturedSnap, capturedCam, capturedRecord, pinnedFrame);
                        // Submit returns before the GPU finishes. Keep the task in-flight until
                        // this preview's fences signal so AfterPresent / Resize cannot treat
                        // "CPU submit done" as "GPU idle" and stomp in-flight SDR targets.
                        Rm?.WaitForFrameGpuComplete(pinnedFrame);
                    }
                    catch (Exception ex)
                    {
                        var root = ex is AggregateException ae ? ae.GetBaseException() : ex;
                        Console.WriteLine($"[GameRenderer] Preview render task failed: {root.GetType().Name}: {root.Message}");
                    }
                    finally
                    {
                        Current = prevRenderer;
                        VulkanRTManager.Current = prevRT;
                        if (prevRaster != null)
                            VulkanRasterManager.PromoteInstance(prevRaster);
                    }
                });
                _frameSlotTasks[submitFrameIdx] = _activeRenderTask;
                return;
            }

            _activeRenderTask = System.Threading.Tasks.Task.Run(() =>
            {
                // Pin the frame index for the whole submit chain — RT skinning / PP use FrameIndex internally.
                int pinnedFrame = submitFrameIdx;
                int prevFrameIndex = FrameIndex;
                FrameIndex = pinnedFrame;
                try
                {
                    ExecuteRenderPipeline(rt, cached!, camera, record, pinnedFrame);
                }
                catch (Exception ex)
                {
                    var root = ex is AggregateException ae ? ae.GetBaseException() : ex;
                    Console.WriteLine($"[GameRenderer] Render task failed: {root.GetType().Name}: {root.Message}");
                    Console.WriteLine(root.StackTrace);
                    // Do not rethrow: SceneView Wait() on a Faulted task would freeze 3D
                    // (error every Present, never kick a new record).
                }
                finally
                {
                    // Reserve happens before Task.Run. Any throw / early path that skipped
                    // TryDispatchUpscaler left PresentationReady reserved → other slot Raster
                    // waits forever (frozen 3D, UI icons still move). Always unblock.
                    try { EnsurePresentationReadyAfterUpscaleSkip(rt); }
                    catch (Exception ensureEx)
                    {
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[GameRenderer] Present unblock after render: {ensureEx.Message}");
                    }
                    FrameIndex = prevFrameIndex;
                }
            });

            // UiStable: prefer in-CB copy (BeginUiStableFramePublish + RecordUiStablePublishIfPending)
            // so ContinuWith only flips the ring read index after the frame fence — no separate
            // one-time graphics submit racing Present/Acquire. Fallback CopySdrToUiStable for FSR.
            // Gate publish on kick generation so a late older ContinuWith cannot rewind the blit.
            var submitDone = _activeRenderTask;
            var uiStableRt = rt;
            int uiStableFrameIdx = submitFrameIdx;
            long uiStableGen = System.Threading.Interlocked.Increment(ref _uiStableKickGen);
            _frameSlotTasks[submitFrameIdx] = submitDone.ContinueWith(
                t =>
                {
                    if (ProjectInfo.Mode == EngineMode.Editor && !SkipRaytracePass && !GameManager.CineExportInProgress)
                    {
                        try
                        {
                            WaitForPresentationComplete(uiStableFrameIdx);
                            lock (_uiStablePublishGate)
                            {
                                long latestKick = System.Threading.Volatile.Read(ref _uiStableKickGen);
                                if (uiStableGen == latestKick && uiStableGen >= _uiStablePublishedGen)
                                {
                                    if (!uiStableRt.TryPublishPendingUiStable(uiStableFrameIdx))
                                        uiStableRt.CopySdrToUiStable();
                                    _uiStablePublishedGen = uiStableGen;
                                }
                            }
                        }
                        catch (Exception copyEx)
                        {
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[GameRenderer] UiStable SDR copy: {copyEx.Message}");
                        }
                    }

                    if (t.IsFaulted && t.Exception != null)
                        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(t.Exception.Flatten()).Throw();
                },
                System.Threading.CancellationToken.None,
                System.Threading.Tasks.TaskContinuationOptions.None,
                System.Threading.Tasks.TaskScheduler.Default);
        }

        private void ExecuteRenderPipeline(VulkanRTManager rt, RenderFrameSnapshot snapshot, CameraComponent camera, bool record, int submitFrameIdx)
        {
            Profiler.BeginSampleIfCapturing("VK: ExecuteRenderPipeline");
            try
            {
            // Pre-wait may still be blocking on the raster/PP fences from a background thread.
            // Await it here so RenderECS/DispatchPostProcessing can safely Wait+Reset those fences.
            if (_framePreWaitTask != null)
            {
                Profiler.BeginSampleIfCapturing("VK: PreWaitFences");
                _framePreWaitTask.Wait();
                _framePreWaitTask = null;
                Profiler.EndSampleIfCapturing("VK: PreWaitFences");
            }

            bool wantsRtWater = !SkipRaytracePass
                && RtSettings.UseRtWater
                && Rm != null
                && Rm.WantsRtWater;
            bool needsFullRtPass = (snapshot.HasAnyRTNodes || wantsRtWater) && !SkipRaytracePass;
            bool needsRtSubmit = needsFullRtPass;
            // Always advance post-reload BLAS hold — if Full-RT is skipped, hold must not stick
            // with TraceRays suspended forever (all Raytraced nodes look like Rasterizer).
            if (!SkipRaytracePass)
                rt.TickRtReloadHold();
            // Cleared each frame; RenderECS sets hybrid when TraceRays ran, or error-HDR when
            // Full-RT failed (no silent raster fallback for Raytraced nodes).
            rt.LastOutputIsHybrid = false;
            // Without an RT pass, sticky HadHybrid/failure never clears inside RenderECS.
            // That kept NeedsSeparatePostProcessPass true after deleting the last RT node:
            // raster deferred tonemap → PP early-out (no hasRTNodes) → MainSdr frozen while UI moved.
            if (!needsFullRtPass)
                rt.NotifyNoFullRtPassThisFrame();
            // Full-RT has no raster underlay — HybridHdr must present whenever Raytraced nodes
            // exist (TraceRays hits or sky holes), plus water / hard RT failure.
            bool expectHybridPresent = wantsRtWater
                || snapshot.HasAnyRTNodes
                || rt.HadHybridWorkLastFrame
                || rt.HasRtPresentFailure;
            NeedsSeparatePostProcessPass = ComputeNeedsSeparatePostProcessPass(camera, snapshot.PostProcesses)
                || expectHybridPresent;

            // Passes read Renderer.CurrentJitter while recording. Pin it to the snapshot so the
            // pushed offsets always describe the projection this frame was actually drawn with.
            _currentJitter = snapshot.Jitter;
            _currentJitterPixels = snapshot.JitterPixels;

            // Editor play/viewport: copy Present→UiStable inside the frame CB (Upscale=None).
            // ContinuWith then only publishes the ring index after the fence — avoids a second
            // graphics QueueSubmit that contended with swapchain Acquire (~prev-frame holds).
            if (ProjectInfo.Mode == EngineMode.Editor
                && !SkipRaytracePass
                && !GameManager.CineExportInProgress
                && Upscaling == UpScalingType.None)
            {
                rt.BeginUiStableFramePublish(submitFrameIdx);
            }

            if (!record)
            {
                // We are not recording! Simply wait for fences and submit the pre-recorded command buffers directly on this thread.
                // 1. Wait for Rasterizer fence & submit
                Rm?.RenderECS(snapshot.RegistrySnapshot, snapshot.VisibleEntitiesSnapshot, snapshot.ViewMatrix, snapshot.ProjMatrix, snapshot.Near, snapshot.Far, submit: true, record: false, frameIdx: submitFrameIdx);

                if (!SkipRaytracePass)
                {
                    // 2. Wait for Raytracing fence & submit
                    if (needsFullRtPass)
                    {
                        rt.RenderECS(null!, snapshot.ViewMatrix, snapshot.ProjMatrix, snapshot.CamPos, snapshot.Near, snapshot.Far, snapshot.PostProcesses, camera, submit: true, record: false, frameIdx: submitFrameIdx);
                    }

                    // 3. Post-Processing — skip idle CB when raster already tonemapped.
                    if (NeedsSeparatePostProcessPass)
                    {
                        rt.DispatchPostProcessing(snapshot.PostProcesses, camera, needsFullRtPass, snapshot.ViewMatrix, snapshot.ProjMatrix, snapshot.CamPos, snapshot.CamForward, submit: true, record: false, frameIdx: submitFrameIdx);
                    }
                    else
                    {
                        // Raster already submitted above; alias PpComplete to RasterComplete.
                        rt.MarkPostProcessSkippedAsRasterComplete(needsFullRtPass, submitFrameIdx);
                    }
                }
                
                // 4. Upscaling Dispatch (Native Vulkan: TSR3 or FSR3)
                TryDispatchUpscaler(rt, snapshot.Jitter, snapshot.JitterPixels, allowNativeUpscalers: true, submitFrameIdx);
                return;
            }

            // Record serially on the render worker. Raster + RT share VulkanRTManager
            // (textures/meshes/pipelines) — parallel Task.Run recording races descriptors.
            // Overlap is frame pipelining (update N+1 vs record N) + EngineJobSystem inside
            // resolve/cull, not concurrent CB writers on one device object.
            bool recordedRaster = false;
            Profiler.BeginSampleIfCapturing("VK: RecordPass");
            recordedRaster = Rm?.RenderECS(snapshot.RegistrySnapshot, snapshot.VisibleEntitiesSnapshot, snapshot.ViewMatrix, snapshot.ProjMatrix, snapshot.Near, snapshot.Far, submit: false, record: true, frameIdx: submitFrameIdx) ?? false;

            // Raster skip leaves RasterComplete unset — do not record/submit RT or PP on this slot.
            if (!recordedRaster)
            {
                Profiler.EndSampleIfCapturing("VK: RecordPass");
                // Unblock any other slot waiting on a pre-reserved FSR present value.
                EnsurePresentationReadyAfterUpscaleSkip(rt);
                return;
            }

            if (needsFullRtPass)
            {
                var tempWorld = new ECSWorld(snapshot.RegistrySnapshot, snapshot.VisibleEntitiesSnapshot);
                rt.RenderECS(tempWorld, snapshot.ViewMatrix, snapshot.ProjMatrix, snapshot.CamPos, snapshot.Near, snapshot.Far, snapshot.PostProcesses, camera, submit: false, record: true, frameIdx: submitFrameIdx);
            }

            bool runPostProcess = NeedsSeparatePostProcessPass;
            if (!SkipRaytracePass && runPostProcess)
            {
                // Separate PP CB must wait on the raster timeline before signaling PP complete.
                rt.DispatchPostProcessing(snapshot.PostProcesses, camera, needsFullRtPass, snapshot.ViewMatrix, snapshot.ProjMatrix, snapshot.CamPos, snapshot.CamForward, submit: false, record: true, frameIdx: submitFrameIdx);
            }
            Profiler.EndSampleIfCapturing("VK: RecordPass");

            if (SkipRaytracePass)
            {
                Rm?.SubmitECS();
                EnsurePresentationReadyAfterUpscaleSkip(rt);
                return;
            }

            Profiler.BeginSampleIfCapturing("VK: Submit");
            // Sequentially submit recorded command buffers in strict Vulkan semaphore sequence
            // 1. Submit Rasterizer
            RtHangDiag.Note($"PIPELINE submit begin frame={submitFrameIdx} needsRt={needsRtSubmit} needsFullRt={needsFullRtPass} hybridFlag={rt.LastOutputIsHybrid}");
            Rm?.SubmitECS();
            RtHangDiag.NoteRasterSubmit(submitFrameIdx, recordedRaster);

            // 2. Submit Raytracing (if active)
            if (needsRtSubmit)
            {
                rt.SubmitRenderECS(submitFrameIdx);
            }
            else
            {
                RtHangDiag.Note($"RT SUBMIT skipped frame={submitFrameIdx} (needsRtSubmit=false)");
            }

            // 3. Submit Post-Processing, or alias PpComplete → RasterComplete when idle.
            if (runPostProcess)
                rt.SubmitPostProcessing(needsFullRtPass, submitFrameIdx);
            else
                rt.MarkPostProcessSkippedAsRasterComplete(needsFullRtPass, submitFrameIdx);

            // 4. Upscaling Dispatch — pass pinned slot (shared FrameIndex races overlapped tasks).
            TryDispatchUpscaler(rt, snapshot.Jitter, snapshot.JitterPixels, allowNativeUpscalers: true, submitFrameIdx);
            Profiler.EndSampleIfCapturing("VK: Submit");
            }
            finally
            {
                Profiler.EndSampleIfCapturing("VK: ExecuteRenderPipeline");
            }
        }

        private static bool _warnedTsrPresentFormat;
        private static bool _loggedFsrScaleChain;

        /// <summary>
        /// Runs the active upscaler and keeps <see cref="VulkanRTManager.UpscalePresentWritten"/>
        /// in step, so presentation falls back to the tone-mapped render-resolution target
        /// whenever the upscale pass is skipped.
        /// </summary>
        private void TryDispatchUpscaler(VulkanRTManager rt, Vector2 jitterNdc, Vector2 jitterPixels, bool allowNativeUpscalers, int submitFrameIdx)
        {
            // Native hot path — no FSR/TSR work, no present defer side effects.
            if (Upscaling == UpScalingType.None || _currentUpscaler == null)
            {
                rt.UpscalePresentWritten = false;
                return;
            }

            if (Upscaling == UpScalingType.FSR3
                && !FsrFrameGraph.MayTouchFsrGpu(_fsrLifecycle))
            {
                rt.UpscalePresentWritten = false;
                return;
            }

            if (!allowNativeUpscalers && Upscaling != UpScalingType.TSR3)
            {
                rt.UpscalePresentWritten = false;
                EnsurePresentationReadyAfterUpscaleSkip(rt);
                return;
            }

            if ((Upscaling == UpScalingType.TSR3 || Upscaling == UpScalingType.FSR3) &&
                (rt.MainUpscaleOutputImage.Handle == 0 || HdrDisplay.PresentColorFormat != Silk.NET.Vulkan.Format.R8G8B8A8Unorm))
            {
                if (!_warnedTsrPresentFormat)
                {
                    _warnedTsrPresentFormat = true;
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[GameRenderer] Upscaler disabled — present format {HdrDisplay.PresentColorFormat} is not UNORM8 (HDR output).");
                }
                rt.UpscalePresentWritten = false;
                EnsurePresentationReadyAfterUpscaleSkip(rt);
                return;
            }

            if (Upscaling == UpScalingType.FSR3 && _renderScale >= 0.999f)
            {
                if (GameRenderer.FrameCount % 120 == 0)
                {
                    EngineDiagnostics.PrintEditor(
                        "[FSR3] Skipped — RenderScale is 100%. Use ~67%/50% (Quality/Balanced) or FSR adds cost only.");
                }
                rt.UpscalePresentWritten = false;
                EnsurePresentationReadyAfterUpscaleSkip(rt);
                return;
            }

            Vector2 upscaleJitter = Upscaling == UpScalingType.FSR3 ? jitterPixels : jitterNdc;
            if (_currentUpscaler is FSR3Upscaler fsrDispatch)
                fsrDispatch.SetDispatchSlot(submitFrameIdx);
            if (!_currentUpscaler.Upscale(null, null, null, null, upscaleJitter))
            {
                rt.UpscalePresentWritten = false;
                EnsurePresentationReadyAfterUpscaleSkip(rt);
            }
            else if (Upscaling == UpScalingType.FSR3)
            {
                // First successful submit: enter Dispatching (FSR owns present).
                if (_fsrLifecycle == FsrLifecycleState.Ready)
                {
                    if (_currentUpscaler is FSR3Upscaler fsrArm)
                    {
                        fsrArm.WaitForGpuComplete(submitFrameIdx, 2_000_000_000UL);
                        if (!fsrArm.IsGpuComplete(submitFrameIdx))
                        {
                            Console.WriteLine("[FSR3] First dispatch did not retire — staying Ready (PP present)");
                            rt.UpscalePresentWritten = false;
                            EnsurePresentationReadyAfterUpscaleSkip(rt);
                            return;
                        }
                    }
                    EnterFsrLifecycle(FsrLifecycleState.Dispatching);
                    if (!_loggedFsrScaleChain)
                    {
                        _loggedFsrScaleChain = true;
                        RtSettings.GetTraceExtent(rt.RenderWidth, rt.RenderHeight, out int tw, out int th);
                        Console.WriteLine(
                            $"[FSR3] Scale chain: display {rt.Width}x{rt.Height} | render(scale={_renderScale:0.###}) {rt.RenderWidth}x{rt.RenderHeight} | RT trace(scale={RtSettings.TraceResolutionScale:0.###}) {tw}x{th} | FSR {rt.RenderWidth}x{rt.RenderHeight}->{rt.Width}x{rt.Height} | {FsrFrameGraph.PostSplitNotes}");
                    }
                }
            }
            else
            {
                rt.UpscalePresentWritten = true;
            }
        }

        public void InvalidateCache()
        {
            System.Threading.Interlocked.Increment(ref _contentEpoch);
            // Property edits (e.g. RenderKind → Raytraced) call InvalidateAllCaches from the UI
            // thread while the previous frame's render task may still be reading ODO / resolve lists.
            // Never join the active task from inside itself — ProcessPendingPipelineBuilds can call
            // InvalidateAllCaches mid-record and would deadlock the preview worker forever.
            WaitForActiveRenderTask();

            System.Threading.Volatile.Write(ref _cachedSnapshots[0], null);
            System.Threading.Volatile.Write(ref _cachedSnapshots[1], null);
            // Both FrameIndex slots must re-record before replay is safe (e.g. after custom material pipelines build).
            _cacheReuseAllowedAfterFrame = _frameCount + 4;
            Rm?.InvalidateResolveCaches();
        }

        /// <summary>
        /// Blocks until the in-flight render task finishes so resolve/ODO/raster CPU state
        /// is not mutated concurrently (InvalidateAllCaches runs from the UI thread).
        /// Does not wait UiStable ContinueWith — that stalls Bake/Invalidate against
        /// WaitForPresentationComplete and left SceneView black.
        /// </summary>
        private void WaitForActiveRenderTask()
        {
            WaitRenderRelatedTask(_activeRenderTask, "cache invalidation");
        }

        /// <summary>
        /// Like <see cref="WaitForActiveRenderTask"/> plus frame-slot UiStable copies.
        /// Call before destroying PresentImage (resize / present-format recreate).
        /// </summary>
        private void WaitForActiveRenderTaskAndUiStable()
        {
            WaitRenderRelatedTask(_activeRenderTask, "resize");
            WaitRenderRelatedTask(_frameSlotTasks[0], "frame-slot UiStable");
            WaitRenderRelatedTask(_frameSlotTasks[1], "frame-slot UiStable");
        }

        private static void WaitRenderRelatedTask(System.Threading.Tasks.Task? task, string context)
        {
            if (task == null || task.IsCompleted)
                return;

            // Joining the task that is currently executing this call is a permanent deadlock.
            if (System.Threading.Tasks.Task.CurrentId is int id && id == task.Id)
                return;

            try
            {
                task.Wait();
            }
            catch (AggregateException ex)
            {
                var root = ex.GetBaseException();
                Console.WriteLine($"[GameRenderer] Render task failed during {context}: {root.GetType().Name}: {root.Message}");
                if (context.Contains("UiStable", StringComparison.Ordinal))
                    return;
                throw;
            }
        }

        /// <summary>
        /// Drain overlapped record/submit tasks that may still be writing into
        /// <paramref name="rt"/> before that RT destroys images (resize / recreate).
        /// Includes UiStable ContinueWith so CopySdrToUiStable cannot barrier a freed MainSdr.
        /// </summary>
        public static void WaitForRenderTasksUsingRt(VulkanRTManager rt)
        {
            if (rt == null) return;

            List<GameRenderer>? toWait = null;
            lock (_instances)
            {
                foreach (var r in _instances)
                {
                    bool usesRt =
                        ReferenceEquals(r._rasterManager?.BoundRt, rt)
                        || ReferenceEquals(r._isolatedRasterManager?.BoundRt, rt)
                        || ReferenceEquals(r._renderRasterManager?.BoundRt, rt);
                    if (!usesRt)
                        continue;

                    toWait ??= new List<GameRenderer>(2);
                    toWait.Add(r);
                }
            }

            if (toWait == null)
                return;

            for (int i = 0; i < toWait.Count; i++)
                toWait[i].WaitForActiveRenderTaskAndUiStable();
        }

        /// <summary>
        /// FSR/TSR submit their own CBs after PP — Resize must drain those fences before
        /// destroying MainSdr/velocity/depth/upscale images or the GPU hangs (scale 0.25→0.5 freeze).
        /// </summary>
        public static void WaitForUpscalersUsingRt(VulkanRTManager rt)
        {
            if (rt == null) return;

            List<GameRenderer>? toWait = null;
            lock (_instances)
            {
                foreach (var r in _instances)
                {
                    bool usesRt =
                        ReferenceEquals(r._rasterManager?.BoundRt, rt)
                        || ReferenceEquals(r._isolatedRasterManager?.BoundRt, rt)
                        || ReferenceEquals(r._renderRasterManager?.BoundRt, rt);
                    if (!usesRt || r._currentUpscaler == null)
                        continue;

                    toWait ??= new List<GameRenderer>(2);
                    toWait.Add(r);
                }
            }

            if (toWait == null)
                return;

            for (int i = 0; i < toWait.Count; i++)
            {
                var u = toWait[i]._currentUpscaler;
                if (u == null) continue;
                try
                {
                    u.WaitForGpuComplete(0);
                    u.WaitForGpuComplete(1);
                }
                catch { /* fences may not exist yet */ }
            }
        }

        private static void EnsureUserMaterialTexturesImported(ECSRegistry registry)
        {
            var rt = VulkanRTManager.Current;
            if (rt == null) return;

            for (int i = 0; i < registry.EntityCount; i++)
            {
                if (!registry.EntityActive[i] || (registry.ComponentMask[i] & ECSRegistry.MaskRenderable) == 0)
                    continue;

                if (registry.Renderables[i].Material is UserMaterial userMat)
                {
                    ResourceManager.EnsureUserMaterialTexturesReady(userMat);
                }
            }
        }

        public void SetRenderScale(float scale, int width, int height)
        {
            if (_renderScale != scale)
            {
                _renderScale = scale;
                EngineDiagnostics.LogVerbose($"[GameRenderer] RenderScale set to {scale * 100}%");
                InvalidateCache();
            }
        }

        public void ToggleUpscaling()
        {
            if (Upscaling == UpScalingType.None) Upscaling = UpScalingType.TSR3;
            else if (Upscaling == UpScalingType.TSR3) Upscaling = UpScalingType.FSR3;
            else Upscaling = UpScalingType.None;

            EngineDiagnostics.LogVerbose($"[GameRenderer] Upscaling Method: {Upscaling}");
        }

        private void EnsureResources(VulkanRTManager rt, int w, int h)
        {
            if (Upscalers.Count == 0)
            {
                // Embedded previews skip upscalers entirely — allocating TSR/FSR for a 420²
                // tool viewport is waste and can fight the SceneView upscaler on the device.
                if (!SkipRaytracePass)
                {
                    Upscalers[UpScalingType.TSR3] = new TSRUpscaler();
                    Upscalers[UpScalingType.FSR3] = new FSR3Upscaler();
                    // TSR only — FSR native context is created on first Upscale after settle.
                    Upscalers[UpScalingType.TSR3].Initialize(w, h);
                    if (Upscalers.TryGetValue(Upscaling, out var curU))
                        _currentUpscaler = curU;
                }
                else
                {
                    Upscaling = UpScalingType.None;
                }
            }

            // Scale applies with or without an upscaler: the whole post-raster chain (tone map,
            // outline, overlays) runs at render resolution and the present step resamples.
            // Tool previews stay 1:1 — they share the ambient Current renderer that the Render
            // Settings dialog writes to, and a scaled preview would just thrash its targets.
            float scale = (SkipRaytracePass || MinimalToolPreview)
                ? 1.0f
                : Math.Clamp(_renderScale, 0.25f, 2.0f);
            int renderW = Math.Max(1, (int)(w * scale));
            int renderH = Math.Max(1, (int)(h * scale));

            if (rt != null)
            {
                rt.ApplyPendingResize();

                bool sizeChanging = _width != w || _height != h || _renderWidth != renderW || _renderHeight != renderH
                    || rt.Width != w || rt.Height != h || rt.RenderWidth != renderW || rt.RenderHeight != renderH;
                if (sizeChanging)
                {
                    // FSR native res change: settle before Init/dispatch touches new images.
                    if (Upscaling == UpScalingType.FSR3 || FsrNativeInitPending)
                        _fsrScaleSettleFrames = Math.Max(_fsrScaleSettleFrames, 2);
                }

                rt.Resize(w, h, renderW, renderH);
                // Trace Scale can change without a display/render resize (Performance preset / UI).
                // Rebuild outside RecordRtPass so we never one-time-submit mid-CB.
                rt.EnsureRtScaleImages();

                // If Draw2D was recording, Resize deferred — keep GameRenderer sizes in sync with
                // the live RT until the pending rebuild applies (avoids double-mismatch thrash).
                int liveW = rt.Width;
                int liveH = rt.Height;
                int liveRW = rt.RenderWidth;
                int liveRH = rt.RenderHeight;
                if (_width != liveW || _height != liveH || _renderWidth != liveRW || _renderHeight != liveRH)
                {
                    _width = liveW; _height = liveH;
                    _renderWidth = liveRW; _renderHeight = liveRH;
                    InvalidateCache();
                }
            }

            // Never keep a RasterManager that was accidentally baked against a foreign RT
            // (I3DPreview Bake used to attach to SceneView's RT via ambient Current).
            _ = EnsureRasterManagerForRenderTarget(rt);

            // Do not resize the SceneView upscaler for an isolated export/preview RT — that
            // SafeDeviceWaitIdle mid-export clears FrameSync while export is still submitting.
            bool isolatedRt = _rasterManager != null
                && !ReferenceEquals(_rasterManager.BoundRt, rt);
            if (_currentUpscaler != null && !isolatedRt && !GameManager.CineExportInProgress)
            {
                _currentUpscaler.Resize(w, h, renderW, renderH);
            }
        }

        private VulkanRasterManager EnsureRasterManagerForRenderTarget(VulkanRTManager rt)
        {
            if (_rasterManager != null && ReferenceEquals(_rasterManager.BoundRt, rt))
                return _rasterManager;

            if (_isolatedRasterManager != null && ReferenceEquals(_isolatedRasterManager.BoundRt, rt))
                return _isolatedRasterManager;

            if (_rasterManager == null)
            {
                _rasterManager = new VulkanRasterManager(rt, MinimalToolPreview, EnableParticles);
                return _rasterManager;
            }

            // Offscreen targets (cinematic export, embedded previews): keep the scene manager.
            if (_isolatedRasterManager != null && !ReferenceEquals(_isolatedRasterManager.BoundRt, rt))
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[GameRenderer] Rebinding isolated RasterManager for a different offscreen RT.");
                try { _isolatedRasterManager.Dispose(); }
                catch (Exception ex) { global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[GameRenderer] Isolated RasterManager dispose: {ex.Message}"); }
                _isolatedRasterManager = null;
            }

            if (_isolatedRasterManager == null)
            {
                _isolatedRasterManager = new VulkanRasterManager(rt, MinimalToolPreview, EnableParticles);
                if (_rasterManager.RainGpu != null)
                    _isolatedRasterManager.ShareRainGpu(_rasterManager.RainGpu);
            }

            return _isolatedRasterManager;
        }

        /// <summary>
        /// Tear down the offscreen RasterManager created for cinematic MP4 export (or other
        /// isolated RTs). Also restores particle bindless texture resolve and rebuilds rain —
        /// export stomps <see cref="ParticleTextureGpu.ResolveIndex"/> onto the export RT, which
        /// leaves Scene View rain as untextured thick billboards updating at a few Hz.
        /// </summary>
        public void ReleaseIsolatedRasterManager(GameGraph? graph = null)
        {
            if (_isolatedRasterManager == null)
            {
                // Export may have been overlay-only (no isolated manager) but still stomped
                // ResolveIndex if a prior export left state around — heal Scene View rain.
                RestoreSceneParticleStateAfterExport();
                return;
            }

            WaitForActiveRenderTask();
            try { Wait(); }
            catch { }

            // Export registers scene FX onto the isolated pool; point them back at Scene View
            // before destroying that pool so BindGpuPool is not left on a disposed manager.
            if (graph != null && _rasterManager?.ParticleSystem != null)
            {
                try { ParticleFXNode.RegisterAllEmittersInGraph(graph, _rasterManager.ParticleSystem); }
                catch (Exception ex) { global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[GameRenderer] Rebind FX after export: {ex.Message}"); }
            }

            // Drop rain emitters on the export manager so Dispose does not race a late Sync.
            try { _isolatedRasterManager.ParticleSystem?.ResetForSceneChange(); }
            catch { }

            try { _isolatedRasterManager.Dispose(); }
            catch (Exception ex) { global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[GameRenderer] Isolated RasterManager dispose: {ex.Message}"); }
            _isolatedRasterManager = null;
            _renderRasterManager = null;

            RestoreSceneParticleStateAfterExport();
        }

        private void RestoreSceneParticleStateAfterExport()
        {
            if (_rasterManager != null)
                VulkanRasterManager.PromoteInstance(_rasterManager);

            // Drain any overlapped SceneView record still sitting on poisoned timeline waits.
            WaitForActiveRenderTask();
            try { Wait(); } catch { }
            _activeRenderTask = null;
            _framePreWaitTask = null;
            _frameSlotTasks[0] = null;
            _frameSlotTasks[1] = null;

            // Export touched the shared timeline heavily — clear slot waits so Scene View
            // does not stall on pre-idle signals (permanent low 3D cadence, high UI FPS).
            var ctx = _rasterManager?.BoundRt?.Context;
            try { ctx?.SafeDeviceWaitIdle(); }
            catch
            {
                try { ctx?.FrameSync.ResetSlotBookkeeping(); } catch { }
            }

            // Ensure bookkeeping is clear even if SafeDeviceWaitIdle's reset was skipped.
            try { ctx?.FrameSync.ResetSlotBookkeeping(); } catch { }

            RainWeatherGpu.Activate(_rasterManager?.RainGpu);
            _rasterManager?.RainGpu?.InvalidateWetHistory();
            _rasterManager?.ResetWeatherParticlesAfterExport();
            // Drop OneTimeSubmit CBs recorded before/during export so rain is not stuck
            // on invalid command-buffer replay until something else dirties the cache.
            InvalidateCache();
            GameManager.ResetTimeScale();
        }

        public void Dispose()
        {
            global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[GameRenderer] Dispose begin");
            _disposing = true;
            try { _framePreWaitTask?.Wait(); } catch { }
            try { _activeRenderTask?.Wait(); } catch { }
            // Fire-and-forget render tasks are tracked per frame slot; they must finish before
            // the raster manager and its Vulkan device are destroyed below.
            try { _frameSlotTasks[0]?.Wait(); } catch { }
            try { _frameSlotTasks[1]?.Wait(); } catch { }
            try
            {
                // Preview renderers must not wait on VulkanRTManager.Current's post-process fence
                // (usually SceneView) — that stalls/desyncs the main viewport on tool close.
                if (SkipRaytracePass || MinimalToolPreview)
                {
                    _rasterManager?.WaitForFrameGpuComplete(0);
                    _rasterManager?.WaitForFrameGpuComplete(1);
                }
                else
                {
                    WaitForGpuFrameComplete();
                }
            }
            catch { }

            if (Current == this)
                Current = null;

            lock (_instances)
            {
                _instances.Remove(this);
            }

            // Freeze RT imports before raster dispose (may still touch bindless resolve).
            try { _rasterManager?.BoundRt?.BeginDispose(); } catch { }
            try { _isolatedRasterManager?.BoundRt?.BeginDispose(); } catch { }

            global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[GameRenderer] disposing raster managers");
            try { _rasterManager?.Dispose(); } catch (Exception ex) { global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[GameRenderer] raster dispose: {ex.Message}"); }
            try { _isolatedRasterManager?.Dispose(); } catch { }
            _isolatedRasterManager = null;
            try { _rasterManagerDx12?.Dispose(); } catch { }
            try { _renderContextDx12?.Dispose(); } catch { }
            _rasterManager = null;
            _rasterManagerDx12 = null;
            _renderContextDx12 = null;
            global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[GameRenderer] Dispose done");
        }
    }

    public class RenderFrameSnapshot
    {
        public ECSRegistry RegistrySnapshot;
        public List<int> VisibleEntitiesSnapshot;
        public Matrix4 ViewMatrix;
        public Matrix4 ProjMatrix;
        public float Near;
        public float Far;
        public float FOV;
        public Vector3 CamPos;
        public Vector3 CamForward;
        public Vector2 Jitter;
        /// <summary>Render-pixel Halton [−0.5,+0.5] for FSR jitterOffset (not NDC).</summary>
        public Vector2 JitterPixels;
        public bool HasAnyRTNodes;
        public bool HasSkeletalNodes;
        public List<PostProcess> PostProcesses;
        public GraphNode? SelectedNode;
        public Vector3 SelectedNodePosition;
        public int EditMode;
        public int SpaceMode;

        public bool Matches(RenderFrameSnapshot other)
        {
            if (other == null) return false;
            if (SelectedNode != other.SelectedNode) return false;
            if (SelectedNodePosition != other.SelectedNodePosition) return false;
            if (EditMode != other.EditMode) return false;
            if (SpaceMode != other.SpaceMode) return false;
            if (ViewMatrix != other.ViewMatrix) return false;
            if (ProjMatrix != other.ProjMatrix) return false;
            if (Near != other.Near) return false;
            if (Far != other.Far) return false;
            if (FOV != other.FOV) return false;
            if (CamPos != other.CamPos) return false;
            if (CamForward != other.CamForward) return false;
            if (Jitter != other.Jitter) return false;
            if (HasAnyRTNodes != other.HasAnyRTNodes) return false;
            if (HasSkeletalNodes != other.HasSkeletalNodes) return false;

            if (VisibleEntitiesSnapshot.Count != other.VisibleEntitiesSnapshot.Count) return false;
            for (int i = 0; i < VisibleEntitiesSnapshot.Count; i++)
            {
                if (VisibleEntitiesSnapshot[i] != other.VisibleEntitiesSnapshot[i]) return false;
            }

            if (PostProcesses.Count != other.PostProcesses.Count) return false;
            for (int i = 0; i < PostProcesses.Count; i++)
            {
                if (PostProcesses[i] != other.PostProcesses[i]) return false;
            }

            if (!RegistrySnapshot.Matches(other.RegistrySnapshot)) return false;

            return true;
        }
    }
}
