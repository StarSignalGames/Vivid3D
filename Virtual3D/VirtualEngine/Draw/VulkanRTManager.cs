using System; // Refresh
using System.Collections.Generic;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Silk.NET.Shaderc;
using Silk.NET.Core.Native;
using Virtual3D.World;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using OpenTK.Graphics.OpenGL4;
using System.Linq;
using Semaphore = Silk.NET.Vulkan.Semaphore;
using System.IO;
using Virtual3D.Core;
using OpenTK.Mathematics;
using Virtual3D.ECS;
using Virtual3D.Vulkan;
using GraphicsHal = Virtual3D.Graphics.Graphics;

namespace Virtual3D.Draw
{
    [StructLayout(LayoutKind.Explicit, Size = 224)]
    public struct RTLight
    {
        [FieldOffset(0)] public Matrix4 ShadowView;
        [FieldOffset(64)] public Matrix4 ShadowProj;
        [FieldOffset(128)] public Vector3 Position;
        [FieldOffset(140)] public float Intensity;
        [FieldOffset(144)] public Vector3 Color;
        [FieldOffset(156)] public float Range;
        [FieldOffset(160)] public Vector3 Direction;
        [FieldOffset(172)] public int Type;
        /// <summary>cos(inner cone angle). Degrees are converted at upload time.</summary>
        [FieldOffset(176)] public float InnerAngle;
        /// <summary>cos(outer cone angle). Degrees are converted at upload time.</summary>
        [FieldOffset(180)] public float OuterAngle;
        [FieldOffset(184)] public int ShadowMapIdx;
        [FieldOffset(188)] public int IsVolumetric;
        [FieldOffset(192)] public int HasSpecular;
        [FieldOffset(196)] public float ShadowTexelSizeX;  // 1.0 / shadow_map_width
        [FieldOffset(200)] public float ShadowTexelSizeY;  // 1.0 / shadow_map_height
        [FieldOffset(204)] public int Pad2;
        /// <summary>World-space light radius for PCSS / contact-hardening penumbra.</summary>
        [FieldOffset(208)] public float SourceRadius;
        [FieldOffset(212)] public float PadRadius;
        [FieldOffset(216)] public float PadRadius2;
        [FieldOffset(220)] public float PadRadius3;
    }

    [StructLayout(LayoutKind.Sequential, Size = 256, Pack = 8)]
    public struct RTConstants
    {
        public Matrix4 InvView;
        public Matrix4 InvProj;
        public Vector4 CamPos;
        public int LightCount;
        /// <summary>
        /// Packed flags (was alignment pad — must stay here so the push block remains
        /// exactly 256 bytes; Vulkan max range is 256):
        /// bit0 = cubemap sky reflections, bit1 = RT anti-aliasing, bit2 = distance RT AA.
        /// </summary>
        public int EnableSkyboxReflections;
        public ulong LightBufferAddress;
        public ulong MaterialBufferAddress;
        public ulong GeometryBufferAddress;
        public ulong BoneBufferAddress;
        public float RoughnessScale;
        public float RoughnessBias;
        public float MetallicScale;
        public float MetallicBias;
        public float ReflectionSoftness;
        public float EnvIntensity;
        public float MaxRayDistance;
        public float ShadowRayBias;
        public int BounceCount;
        public int EnableReflections;
        public int EnableShadows;
        public int EnableTemporal;
        public float ReflectionMetallicMin;
        public float IndirectScale;
        public int EnableDielectricReflections;
        public int FrameIndex;
        public int EnableBillboardReflections;
        public int GeometryCount;

        public void ApplyRtSettings()
        {
            RtSettings.Clamp();
            RoughnessScale = RtSettings.RoughnessScale;
            RoughnessBias = RtSettings.RoughnessBias;
            MetallicScale = RtSettings.MetallicScale;
            MetallicBias = RtSettings.MetallicBias;
            ReflectionSoftness = RtSettings.ReflectionSoftness;
            EnvIntensity = RtSettings.EnvIntensity;
            MaxRayDistance = RtSettings.MaxRayDistance;
            ShadowRayBias = RtSettings.ShadowRayBias;
            BounceCount = RtSettings.BounceCount;
            EnableReflections = RtSettings.UseReflections ? 1 : 0;
            EnableShadows = (RtSettings.EnableShadows ? 1 : 0) | (RtSettings.EnableFillLights ? 2 : 0);
            EnableTemporal = RtSettings.UseTemporal ? 1 : 0;
            ReflectionMetallicMin = RtSettings.ReflectionMetallicMin;
            IndirectScale = RtSettings.IndirectScale;
            EnableDielectricReflections = RtSettings.EnableDielectricReflections ? 1 : 0;
            FrameIndex = (int)GameRenderer.FrameCount;
            EnableBillboardReflections = RtSettings.EnableBillboardReflections ? 1 : 0;
            // Cubemap sky only — PBR procedural sky is not a cube face atlas for misses.
            // Bits 1–2: RT AA toggles (no spare push ints under the 256-byte limit).
            EnableSkyboxReflections =
                ((RtSettings.EnableSkyboxReflections && GameRenderer.UsesCubeMapSky) ? 1 : 0)
                | (RtSettings.UseRtAntiAliasing ? 2 : 0)
                | (RtSettings.UseDistanceRtAa ? 4 : 0);
            GeometryCount = 0;
        }
    }


    public struct SkinningPushConstants
    {
        public uint VertexCount;
        public uint BoneOffset;
    }

    public unsafe partial class VulkanRTManager : IDisposable
    {
        /// <summary>HAL facade when the engine has already attached Graphics.</summary>
        public Virtual3D.Graphics.GraphicsAPI? Graphics { get; private set; }
        private VulkanRTContext _ctx;
        private readonly bool _ownsContext;
        /// <summary>
        /// Embedded tool viewport (Blend Space, etc.). Must not steal <see cref="Current"/>,
        /// must not overwrite shared <see cref="Tex2D.VulkanTexture"/> (SceneView owns those),
        /// and must not DeviceWaitIdle the shared device on dispose.
        /// </summary>
        private readonly bool _toolPreview;
        private VulkanASManager _asManager;
        
        private PipelineLayout _pipelineLayout;
        private Pipeline _rtPipeline;
        /// <summary>True when the live RT pipeline was built with rt_gen_ser (hitObject SER).</summary>
        private bool _rtPipelineUsesSer;
        private DescriptorSetLayout _rtDescriptorLayout;
        private DescriptorSet[] _rtDescriptorSets = new DescriptorSet[2];
        /// <summary>
        /// TraceRays scaled outputs (lit / normal / albedo at <see cref="RtSettings.TraceResolutionScale"/>).
        /// Separate from <see cref="_rtDescriptorSets"/> so we never UpdateDescriptorSets on the
        /// bound set mid-record (GPU would see full-res bindings by execute time → empty city after blit).
        /// </summary>
        private DescriptorSet[] _rtHalfTraceDescriptorSets = new DescriptorSet[2];
        private Image _rtScaleLitImage, _rtScaleNormalImage, _rtScaleAlbedoImage;
        private DeviceMemory _rtScaleLitMemory, _rtScaleNormalMemory, _rtScaleAlbedoMemory;
        private ImageView _rtScaleLitView, _rtScaleNormalView, _rtScaleAlbedoView;
        private int _rtScaleW, _rtScaleH;
        public DescriptorSetLayout TextureDescriptorSetLayout => _textureDescriptorLayout;
        public DescriptorSet TextureDescriptorSet => _textureDescriptorSet;
        private DescriptorSetLayout _textureDescriptorLayout; // Shared texture array (Set 1)
        private DescriptorSet _textureDescriptorSet;

        private DescriptorSetLayout _composeDescriptorLayout;
        private PipelineLayout _composePipelineLayout;
        private Pipeline _composePipeline;
        private DescriptorSet[] _composeDescriptorSets = new DescriptorSet[2];
        /// <summary>
        /// When true, compose uses VK_KHR_push_descriptor instead of allocated descriptor sets.
        /// </summary>
        private bool _composeUsePushDescriptors;

        private Image _rayResultImage;
        private DeviceMemory _rayResultMemory;
        private ulong _rayResultSize;
        private ImageView _rayResultView;

        private Pipeline _denoisePipeline;
        private PipelineLayout _denoisePipelineLayout;
        private DescriptorSetLayout _denoiseDescriptorLayout;
        private DescriptorSet[] _denoiseDescriptorSets = new DescriptorSet[2];

        private Pipeline _temporalPipeline;
        private PipelineLayout _temporalPipelineLayout;
        private DescriptorSetLayout _temporalDescriptorLayout;
        private DescriptorSet[] _temporalDescriptorSets = new DescriptorSet[2];

        private DescriptorPool _descriptorPool;

        [StructLayout(LayoutKind.Sequential)]
        public struct DenoiseConstants
        {
            public int StepSize;
            public int DebugMode;
            public float FireflyThreshold;
            public float FireflyMix;
            public float PhiDepthScale;
            public float PhiNormalScale;
            public float PhiLumaScale;
            public float SpatialStrength;
            public int EnableFirefly;
            public int RestoreAlbedo;
            /// <summary>1 = use SVGF variance from temporal; 0 = ignore leftover history variance.</summary>
            public int UseVariance;
            /// <summary>1 = widen à-trous for far hits (Distance RT AA).</summary>
            public int EnableDistanceAa;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct TemporalConstants
        {
            public Matrix4 PrevViewProj;
            public Matrix4 InvView;
            public Matrix4 InvProj;
            public Vector3 PrevCamPos;
            public float HistoryAlpha;
            public Vector3 PrevCamForward;
            public int FrameCount;
            /// <summary>1 = far-hit temporal stabilize (Distance RT AA).</summary>
            public int EnableDistanceAa;
            public int Pad0;
            public int Pad1;
            public int Pad2;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HybridComposePush
        {
            public Matrix4 InvProj;
            public int EnableRtAa;
            public int Pad0;
            public int Pad1;
            public int Pad2;
        }

        private Pipeline _skinningPipeline;
        private PipelineLayout _skinningPipelineLayout;
        private DescriptorSetLayout _skinningDescriptorLayout;


        // Denoise (Ping-pong) Image
        private Image _denoiseImage;
        private DeviceMemory _denoiseMemory;
        private ImageView _denoiseImageView;

        // History Image (Temporal)
        private Image _historyImage;
        private DeviceMemory _historyMemory;
        private ImageView _historyImageView;

        private Image _historyNormalImage;
        private DeviceMemory _historyNormalMemory;
        private ImageView _historyNormalView;
        
        private Image _historyVarianceImage;
        private DeviceMemory _historyVarianceMemory;
        private ImageView _historyVarianceView;

        private Image _renderVarianceImage;
        private DeviceMemory _renderVarianceMemory;
        private ImageView _renderVarianceView;
        public Matrix4 PrevViewProj = Matrix4.Identity;
        public Matrix4 PrevView = Matrix4.Identity;
        public Vector3 PrevCamPos = Vector3.Zero;
        private Vector3 _prevCamForward = Vector3.UnitZ;
        private int _frameCount = 0;
        /// <summary>False until a temporal pass has written history/variance this session (or after temporal is turned off).</summary>
        private bool _rtHistoryValid;
        private float _lastRtSoftness = float.NaN;


        // Upscale Output Image (for FSR3)
        private Image _mainUpscaleOutputImage;
        private DeviceMemory _mainUpscaleOutputMemory;
        private ulong _mainUpscaleOutputSize;
        private ImageView _mainUpscaleOutputView;

        // Linear Depth Image (for FSR3 & Hi-Z Culling)
        private Image _renderLinearDepthImage;
        private DeviceMemory _renderLinearDepthMemory;
        private ulong _renderLinearDepthSize;
        private ImageView _renderLinearDepthView;
        private ImageView _renderLinearDepthFullView;
        private uint _renderLinearDepthMipLevels = 1;
        private Sampler _hiZSampler;
        private ImageView[] _renderLinearDepthMipViews = new ImageView[16];

        // G-Buffer Render Targets (Managed via ResizeRenderTargets)
        private Image _renderColorImage;
        private DeviceMemory _renderColorMemory;
        private ulong _renderColorSize;
        private ImageView _renderColorView;

        public const int BloomMipCount = 5;
        private readonly Image[] _bloomMipImages = new Image[BloomMipCount];
        private readonly DeviceMemory[] _bloomMipMemories = new DeviceMemory[BloomMipCount];
        private readonly ImageView[] _bloomMipViews = new ImageView[BloomMipCount];
        private readonly int[] _bloomMipWidths = new int[BloomMipCount];
        private readonly int[] _bloomMipHeights = new int[BloomMipCount];

        public ImageView GetBloomMipView(int level) => _bloomMipViews[level];
        public Image GetBloomMipImage(int level) => _bloomMipImages[level];
        public (int Width, int Height) GetBloomMipSize(int level) => (_bloomMipWidths[level], _bloomMipHeights[level]);

        private Image _bloomTempImage;
        private DeviceMemory _bloomTempMemory;
        private ImageView _bloomTempView;
        public ImageView BloomTempView => _bloomTempView;
        public Image BloomTempImage => _bloomTempImage;

        private Image _hybridHdrImage;
        private DeviceMemory _hybridHdrMemory;
        private ImageView _hybridHdrView;

        private Image[] _postProcessImages = new Image[2];
        private CameraDepthOfFieldPass? _cameraDepthOfFieldPass;
        private DeviceMemory[] _postProcessMemories = new DeviceMemory[2];
        private ImageView[] _postProcessViews = new ImageView[2];
        private int _postProcessW, _postProcessH;

        // Dual-buffered mip0 linear-depth copies for PP (Bloom sky reject). MainLinearDepth is
        // single-buffered and the next overlapped raster clears it while the previous PP still samples.
        private readonly Image[] _ppLinearDepth = new Image[2];
        private readonly DeviceMemory[] _ppLinearDepthMem = new DeviceMemory[2];
        private readonly ImageView[] _ppLinearDepthView = new ImageView[2];
        private readonly bool[] _ppLinearDepthValid = new bool[2];
        private int _ppLinearDepthW, _ppLinearDepthH;

        // Visibility Image
        private Image _renderVisImage;
        private DeviceMemory _renderVisMemory;
        private ulong _renderVisSize;
        private ImageView _renderVisView;

        // Scene MSAA vis + depth (when SceneMsaaSampleCount > 1); 1× MainVis/MainDepth stay for lighting.
        private Image _renderVisMsaaImage;
        private DeviceMemory _renderVisMsaaMemory;
        private ImageView _renderVisMsaaView;
        private Image _renderDepthMsaaImage;
        private DeviceMemory _renderDepthMsaaMemory;
        private ImageView _renderDepthMsaaView;
        private int _sceneMsaaSamples = 1;

        // VRS Image
        private Image _vrsImage;
        private DeviceMemory _vrsMemory;
        private ImageView _vrsView;

        private Image _renderVelocityImage;
        private DeviceMemory _renderVelocityMemory;
        private ulong _renderVelocitySize;
        private ImageView _renderVelocityView;

        private Image _renderDepthImage;
        private DeviceMemory _renderDepthMemory;
        private ulong _renderDepthSize;
        private ImageView _renderDepthView;

        private Image _renderNormalImage;
        private DeviceMemory _renderNormalMemory;
        private ulong _renderNormalSize;
        private ImageView _renderNormalView;

        // Half-resolution GTAO result, bilinearly sampled by deferred lighting.
        private Image _gtaoImage;
        private DeviceMemory _gtaoMemory;
        private ImageView _gtaoView;

        private Image _renderAlbedoImage;
        private DeviceMemory _renderAlbedoMemory;
        private ulong _renderAlbedoSize;
        private ImageView _renderAlbedoView;

        // Half-res resolve / deferred targets (Phase 4)
        private Image _halfAlbedoImage;
        private DeviceMemory _halfAlbedoMemory;
        private ImageView _halfAlbedoView;
        private Image _halfNormalImage;
        private DeviceMemory _halfNormalMemory;
        private ImageView _halfNormalView;
        private Image _halfVelocityImage;
        private DeviceMemory _halfVelocityMemory;
        private ImageView _halfVelocityView;
        private Image _halfLinearDepthImage;
        private DeviceMemory _halfLinearDepthMemory;
        private ImageView _halfLinearDepthView;
        private Image _halfResolveColorImage;
        private DeviceMemory _halfResolveColorMemory;
        private ImageView _halfResolveColorView;
        private Image _halfLitImage;
        private DeviceMemory _halfLitMemory;
        private ImageView _halfLitView;

        // SDR Color Image (for FSR3 / UI blit)
        private Image _mainSdrColorImage;
        private DeviceMemory _mainSdrColorMemory;
        private ulong _mainSdrColorSize;
        private ImageView _mainSdrColorView;
        private Format _mainSdrPresentFormat = Format.R8G8B8A8Unorm;
        // Stable copies for editor Game Preview: tonemap DontCares MainSdr every frame, but the
        // editor Draw2D submit that samples the last blit may still be in flight. Ring of
        // MaxFramesInFlight+1 so ContinuWith can write a free buffer while UI samples another
        // (single-buffer + Undefined dst used to flash/rewind one frame while moving).
        private const int UiStableBufferCount = 4;
        private readonly Image[] _uiStableSdrImages = new Image[UiStableBufferCount];
        private readonly DeviceMemory[] _uiStableSdrMemories = new DeviceMemory[UiStableBufferCount];
        private readonly ImageView[] _uiStableSdrViews = new ImageView[UiStableBufferCount];
        private readonly Tex2D?[] _uiStableSdrTexes = new Tex2D?[UiStableBufferCount];
        private readonly int[] _uiStablePendingRingIdx = { -1, -1 };
        private int _uiStableReadIdx;
        private int _uiStableWriteSerial;
        private int _uiStableRecordRingIdx = -1;
        private int _uiStableRecordFrameIdx;
        private int _uiStableAllocW;
        private int _uiStableAllocH;
        private Tex2D? _colorOutputTex;
        private Tex2D? _normalOutputTex;
        private Tex2D? _albedoOutputTex;
        private Tex2D? _velocityOutputTex;
        private Tex2D? _sdrOutputTex;
        private Tex2D? _upscaleOutputTex;
        private Tex2D? _rayResultTex;

        private int _width;
        private int _height;
        private int _renderWidth;
        private int _renderHeight;
        public uint RenderTargetEpoch { get; private set; }
        
        public int Width => _width;
        public int Height => _height;
        public int RenderWidth => _renderWidth;
        public int RenderHeight => _renderHeight;
        public int HalfRenderWidth => Math.Max(1, _renderWidth / 2);
        public int HalfRenderHeight => Math.Max(1, _renderHeight / 2);

        /// <summary>Current TraceRays launch width (raster render × TraceResolutionScale).</summary>
        public int TraceRenderWidth
        {
            get
            {
                RtSettings.GetTraceExtent(_renderWidth, _renderHeight, out int w, out _);
                return w;
            }
        }

        /// <summary>Current TraceRays launch height (raster render × TraceResolutionScale).</summary>
        public int TraceRenderHeight
        {
            get
            {
                RtSettings.GetTraceExtent(_renderWidth, _renderHeight, out _, out int h);
                return h;
            }
        }
        
        private VulkanBuffer? _sbtBuffer;
        private StridedDeviceAddressRegionKHR _raygenRegion;
        private StridedDeviceAddressRegionKHR _missRegion;
        private StridedDeviceAddressRegionKHR _hitRegion;
        private StridedDeviceAddressRegionKHR _callableRegion;

        private CommandPool _renderCommandPool;
        private CommandBuffer[] _commandBuffers = new CommandBuffer[2];
        public CommandBuffer RenderCommandBuffer => _commandBuffers[GameRenderer.FrameIndex];
        private Fence[] _renderFences = new Fence[2];
        private readonly bool[] _rtFenceSubmitted = new bool[2];
        /// <summary>After a TraceRays GPU hang, skip further TraceRays until mesh cache clear / remount.</summary>
        private bool _rtTraceSuspended;
        /// <summary>
        /// Set with <see cref="_rtTraceSuspended"/> on RT fence timeout. Unlike StopPlay suspend,
        /// BLAS may still pump and TraceRays auto-resumes once fences are idle — otherwise Full-RT
        /// stays invisible forever with no failure banner.
        /// </summary>
        private bool _rtSuspendedByFenceTimeout;
        /// <summary>Geometry buffer entries this frame. Pushed so chit can reject a bad InstanceCustomIndex.</summary>
        private int _rtGeometryCount;
        private bool _rtSubmitEver;
        private int _lastSubmittedRtFrameIdx;
        private int _lastRasterSkinningFrameIdx = -1;

        /// <summary>
        /// When false (default), skeletal picking uses CPU bone matrices on click — avoids per-frame
        /// ~3 MB GPU readback and 50k-vertex CPU cache refresh. Set true to match viewport via GPU readback.
        /// </summary>
        public static bool EnableSkeletalPickGpuReadback { get; set; }
        public Fence RenderFence => _renderFences[GameRenderer.FrameIndex];

        private CommandPool _postProcessCommandPool;
        private CommandBuffer[] _postProcessCommandBuffers = new CommandBuffer[2];
        private QueryPool[] _ppGpuQueryPools = new QueryPool[2];
        private bool _ppGpuTimestampsReady;
        private float _ppGpuTimestampPeriodNs;
        private bool[] _ppGpuQueryPending = new bool[2];
        private Fence[] _postProcessFences = new Fence[2];
        public Fence[] PostProcessFences => _postProcessFences;
        private Fence _oneTimeCommandFence;
        /// <summary>
        /// Serializes all host use of <see cref="_oneTimeCommandFence"/> (wait/reset/submit).
        /// Must not hold <see cref="VulkanRTContext.QueueLock"/> across the long waits.
        /// </summary>
        private readonly object _oneTimeCommandLock = new();
        /// <summary>Pool/CB held after a timed-out one-time submit until the fence signals.</summary>
        private CommandPool _oneTimePendingPool;
        private CommandBuffer _oneTimePendingCmd;
        [ThreadStatic] private static CommandBuffer? t_recordingOneTimeCmd;

        /// <summary>Frame timeline semaphore — UI and upscalers wait on monotonic values, not binary re-signals.</summary>
        public Semaphore TimelineSemaphore => _ctx.FrameSync.TimelineSemaphore;

        public Semaphore GetPPReadySemaphore(int frameIdx) => TimelineSemaphore;

        public ulong RenderFinishedTimelineValue(int frameIdx)
        {
            ulong presentation = _ctx.FrameSync.PresentationReady(frameIdx);
            return presentation != 0 ? presentation : _ctx.FrameSync.PpComplete(frameIdx);
        }

        // PBR Resources
        private readonly object _textureLock = new object();
        private readonly object _meshLock = new object();
        private int _mainThreadId;
        /// <summary>Set before GPU teardown — blocks new bindless imports (exit/teardown).</summary>
        public bool IsDisposing { get; private set; }

        /// <summary>Mark this RT dead for imports before waits/rebinds during SceneView exit.</summary>
        public void BeginDispose()
        {
            IsDisposing = true;
            _pendingImports.Clear();
            while (_pendingMainThreadActions.TryDequeue(out _)) { }
        }
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Tex2D, int> _pendingImports = new System.Collections.Concurrent.ConcurrentDictionary<Tex2D, int>();
        private readonly System.Collections.Concurrent.ConcurrentQueue<Mesh> _pendingMeshInvalidations = new System.Collections.Concurrent.ConcurrentQueue<Mesh>();
        private readonly System.Collections.Concurrent.ConcurrentQueue<Action> _pendingMainThreadActions = new System.Collections.Concurrent.ConcurrentQueue<Action>();
        private VulkanMeshResource? _emptyMeshResource;
        public void EnqueueMainThreadAction(Action action)
        {
            _pendingMainThreadActions.Enqueue(action);
        }

        /// <summary>
        /// Extra SceneView 3D kicks after load / history reset so temporal + distance RT AA
        /// can settle. Idle skip otherwise freezes the first raw TraceRays frame until orbit.
        /// </summary>
        private int _rtQualitySettleFrames;
        private bool _hadRtGeometryLastRecord;
        /// <summary>
        /// Previous RT record produced TraceRays and/or RT water (HybridHdr path). Used so
        /// bloom/PP do not flip solely because a Raytraced node exists (far underlay / cull).
        /// </summary>
        public bool HadHybridWorkLastFrame => _hadRtGeometryLastRecord;

        /// <summary>
        /// Call when this frame will not run Full-RT / RT-water. Sticky hybrid/failure flags are
        /// only cleared inside <see cref="RenderECS"/>; after deleting the last Raytraced node
        /// that path never runs and PP stays forced while raster skips tonemap → frozen SDR.
        /// </summary>
        public void NotifyNoFullRtPassThisFrame()
        {
            _hadRtGeometryLastRecord = false;
            LastOutputIsHybrid = false;
            RtFailureMessage = null;
            RtFailureIsBuilding = false;
            _rtFullRtWaitFrames = 0;
            _rtFailureLogged = null;
        }
        /// <summary>
        /// After StopPlay / ClearMeshCache: keep TraceRays off until BLAS queue/quarantine
        /// stays idle for several frames. BLAS pumping still runs so this can clear.
        /// </summary>
        private bool _rtPostReloadHold;
        private int _rtPostReloadHoldAge;
        private int _rtPostReloadHoldIdleStreak;
        private bool _rtPostReloadSawBlasWork;
        private const int PostReloadHoldMinAgeFrames = 20;
        private const int PostReloadHoldIdleStreakRequired = 10;
        private System.Diagnostics.Stopwatch? _postReloadHoldClock;
        public const int DefaultRtQualitySettleFrames = 16;
        private readonly Frustum _rtTlasFrustum = new();

        /// <summary>
        /// Keep the editor rendering until RT history / BLAS / imports catch up.
        /// </summary>
        public void RequestRtQualitySettle(int frames = DefaultRtQualitySettleFrames)
        {
            if (frames < 0) frames = 0;
            _rtQualitySettleFrames = Math.Max(_rtQualitySettleFrames, frames);
        }

        /// <summary>
        /// True when bake/import work is waiting for the main-thread drain (idle SceneView must kick).
        /// Includes deferred bindless texture imports — lightmaps queue Dummy2D on first draw and
        /// only become real in the next <see cref="ProcessPendingTextureImports"/>; without this,
        /// idle SceneView never schedules that second frame (LM looks wrong until the camera moves).
        /// Also covers BLAS queue + RT quality settle (temporal/AA need multiple frames at rest).
        /// </summary>
        public bool HasPendingMainThreadWork =>
            !_pendingMainThreadActions.IsEmpty
            || !_pendingMeshInvalidations.IsEmpty
            || !_pendingImports.IsEmpty
            || _blasPending.Count > 0
            || (_asManager != null && _asManager.HasQuarantinedBlas)
            || _rtQualitySettleFrames > 0
            || (LastOutputIsHybrid && RtSettings.UseTemporal && !_rtHistoryValid);
        /// <summary>
        /// Deformation fast path: write positions straight into a dynamic mesh's mapped vertex buffer, skipping the
        /// CPU <c>Vertices</c> copy. Main thread only; the mesh must already be uploaded (DynamicVertexStream).
        /// </summary>
        public unsafe bool TryWriteDynamicPositions(Mesh mesh, Vector3[] positions)
        {
            if (System.Threading.Thread.CurrentThread.ManagedThreadId != _mainThreadId)
                return false;
            lock (_meshLock)
            {
                if (!_meshCache.TryGetValue((mesh, false), out var res) || res.VertexBuffer.MappedData == null)
                    return false;
                if (positions.Length != mesh.Vertices.Length || res.IndexCount != (uint)mesh.Indices.Length)
                    return false;
                var mapped = (RTVertex*)res.VertexBuffer.MappedData;
                for (int i = 0; i < positions.Length; i++)
                    mapped[i].Pos = positions[i];
                return true;
            }
        }

        /// <summary>
        /// Copy the GPU positions of a dynamic mesh back into its CPU <c>Vertices</c> (the reverse of
        /// <see cref="TryWriteDynamicPositions"/>), so a later static upload does not revert to stale data.
        /// </summary>
        public unsafe bool TryReadDynamicPositions(Mesh mesh)
        {
            if (System.Threading.Thread.CurrentThread.ManagedThreadId != _mainThreadId)
                return false;
            lock (_meshLock)
            {
                if (!_meshCache.TryGetValue((mesh, false), out var res) || res.VertexBuffer.MappedData == null)
                    return false;
                var mapped = (RTVertex*)res.VertexBuffer.MappedData;
                var verts = mesh.Vertices;
                int n = Math.Min(verts.Length, (int)Math.Min((ulong)int.MaxValue, res.VertexBuffer.Size / (ulong)sizeof(RTVertex)));
                for (int i = 0; i < n; i++)
                    verts[i].Position = mapped[i].Pos;
                mesh.RecomputeBounds();
                return true;
            }
        }

        private Dictionary<(Mesh, bool), VulkanMeshResource> _meshCache = new Dictionary<(Mesh, bool), VulkanMeshResource>();
        private readonly List<Mesh> _blasPending = new List<Mesh>();
        /// <summary>Meshes that must jump the BLAS queue (Full RT / Raytraced).</summary>
        private readonly HashSet<Mesh> _blasPriority = new HashSet<Mesh>();
        private Dictionary<Tex2D, int> _textureCache = new Dictionary<Tex2D, int>();
        private List<VulkanTextureResource> _vulkanTextures = new List<VulkanTextureResource>();
        public List<VulkanTextureResource> VulkanTextures => _vulkanTextures;
        private Sampler _sampler;
        private Sampler _bloomSampler;
        private Sampler _nearestSampler;
        public Sampler Sampler => _sampler;
        public Sampler BloomSampler => _bloomSampler;
        public Sampler NearestSampler => _nearestSampler;
        
        private VulkanBuffer? _materialBuffer;
        private VulkanBuffer? _geometryBuffer;
        private VulkanBuffer? _boneBuffer;
        private Matrix4[] _boneMatrices = new Matrix4[MAX_BONES];
        private VulkanBuffer? _lightBuffer;
        private RTLight[] _lightArray = new RTLight[16];
        private int _fallbackTextureIdx = -1;
        private ImageView _dummyView;
        public ImageView DummyView => _dummyView;
        private ImageView _dummyCubeView;
        public ImageView DummyCubeView => _dummyCubeView;
        private Image _dummyImage;
        public Image DummyImage => _dummyImage;
        private DeviceMemory _dummyMemory;
        // A plain 1x1 RGBA sampler2D-safe dummy (NOT cube-compatible). Used as fallback
        // for custom material sampler2D descriptors while textures are loading.
        private Image _dummy2DImage;
        private DeviceMemory _dummy2DMemory;
        private ImageView _dummy2DView;
        public ImageView Dummy2DView => _dummy2DView;
        private readonly object _descriptorLock = new object();
        private bool[] _descriptorsDirty = new bool[2] { true, true };
        public bool DescriptorDirty => _descriptorsDirty[0] || _descriptorsDirty[1];
        private ulong[] _lastTlasHandles = new ulong[2];
        private Dictionary<SkeletalMeshComponent, VulkanSkeletalInstance> _skeletalInstanceCache = new Dictionary<SkeletalMeshComponent, VulkanSkeletalInstance>();
        private readonly Dictionary<SkeletalMeshComponent, Vector3[]> _skeletalPickPositions = new();
        private readonly object _skeletalPickCacheLock = new();

        private const int MAX_TEXTURES = 1024;
        private const int MAX_BONES = 4096;
        private const int MaxBoneSlotsPerRenderable = 100;

        private Matrix4[] _prevBoneMatrices = new Matrix4[MAX_BONES];

        public static VulkanRTManager? Current { get; set; }
        public VulkanRTContext Context => _ctx;
        
        private ImageView _envMapView;
        public ImageView EnvMapView
        {
            get => _envMapView;
            set
            {
                if (_envMapView.Handle != value.Handle)
                {
                    _envMapView = value;
                    _descriptorsDirty[0] = true;
                    _descriptorsDirty[1] = true;
                }
            }
        }

        public const int FroxelMinWidth = 320;
        public const int FroxelMinHeight = 180;
        public const int FroxelMaxWidth = 960;
        public const int FroxelMaxHeight = 540;
        public const int FroxelDepthHigh = 128;
        public const int FroxelDepthMedium = 64;
        /// <summary>
        /// Active froxel Z slices. Always use the dense grid — temporal EMA needs
        /// enough Z samples for Halton to dissolve slice banding (Hillaire / Godot).
        /// </summary>
        public static int FroxelDepth => FroxelDepthHigh;

        public const float VolNear = 0.5f;
        /// <summary>
        /// Froxel far plane (meters). Was 145 — long outdoor scenes (bridges) lost IBL
        /// past that because ambient is multiplied by froxel transmittance.
        /// </summary>
        public const float VolFar = 800.0f;

        private int _froxelWidth = FroxelMinWidth;
        private int _froxelHeight = FroxelMinHeight;
        private int _froxelAllocatedDepth;
        /// <summary>True when full froxel volumes are allocated (volumetric fog on).</summary>
        private bool _froxelsFullSize;

        public int FroxelWidth => _froxelWidth;
        public int FroxelHeight => _froxelHeight;

        public static void ComputeFroxelDimensions(int renderWidth, int renderHeight, out int width, out int height)
        {
            // ÷2 for smooth cone edges (÷4 looked blocky even with blur/temporal).
            // Caps keep 4K from allocating a full half-res volume.
            const int div = 2;
            width = Math.Clamp((renderWidth + div - 1) / div, FroxelMinWidth, FroxelMaxWidth);
            height = Math.Clamp((renderHeight + div - 1) / div, FroxelMinHeight, FroxelMaxHeight);
        }

        private Image _froxelImage;
        private DeviceMemory _froxelMemory;
        private ImageView _froxelView;

        private Image _froxelBlurredImage;
        private DeviceMemory _froxelBlurredMemory;
        private ImageView _froxelBlurredView;

        private Image _froxelHistoryImage;
        private DeviceMemory _froxelHistoryMemory;
        private ImageView _froxelHistoryView;

        private Image _volBlueNoiseImage;
        private DeviceMemory _volBlueNoiseMemory;
        private ImageView _volBlueNoiseView;

        public Image FroxelImage => _froxelImage;
        public ImageView FroxelView => _froxelView;

        public Image FroxelBlurredImage => _froxelBlurredImage;
        public ImageView FroxelBlurredView => _froxelBlurredView;

        public Image FroxelHistoryImage => _froxelHistoryImage;
        public ImageView FroxelHistoryView => _froxelHistoryView;
        public ImageView VolBlueNoiseView => _volBlueNoiseView;
        public const int VolBlueNoiseSize = 64;

        /// <summary>True when full-size froxel volumes are resident (volumetric fog enabled).</summary>
        public bool HasFullFroxels => _froxelsFullSize && _froxelImage.Handle != 0;

        // The final HDR target after composition
        public Image MainColorImage => _renderColorImage; 
        public Image MainOutputImage => (_hybridHdrImage.Handle != 0 && LastOutputIsHybrid) ? _hybridHdrImage : _renderColorImage;
        public ImageView MainColorView => (_hybridHdrView.Handle != 0 && LastOutputIsHybrid) ? _hybridHdrView : _renderColorView;
        public Image MainDepthImage => _renderDepthImage;
        public ImageView MainDepthView => _renderDepthView;
        /// <summary>
        /// Dual-buffer slot for the PP command buffer currently being recorded.
        /// Bloom/LensFlare/MotionBlur must use this — not <see cref="GameRenderer.FrameIndex"/>,
        /// which overlapped record tasks pin/restore and can flip mid-pass.
        /// </summary>
        public int PostProcessFrameIndex { get; private set; }

        /// <summary>Stable linear-depth mip0 for the current PP slot (Bloom sky reject).</summary>
        /// <remarks>
        /// Never falls back to live <see cref="MainLinearDepthView"/> — overlapped raster can
        /// clear that image under the PP CB and make bloom/sky-reject flicker on/off.
        /// </remarks>
        public ImageView PostProcessLinearDepthView
        {
            get
            {
                int i = PostProcessFrameIndex & 1;
                return _ppLinearDepthValid[i] ? _ppLinearDepthView[i] : default;
            }
        }

        /// <summary>True when <see cref="PostProcessLinearDepthView"/> holds a frozen mip0 for this PP slot.</summary>
        public bool HasPostProcessLinearDepthSnapshot
        {
            get
            {
                int i = PostProcessFrameIndex & 1;
                return _ppLinearDepthValid[i] && _ppLinearDepthView[i].Handle != 0;
            }
        }
        public Image MainNormalImage => _renderNormalImage;
        public ImageView MainNormalView => _renderNormalView;
        public Image GtaoImage => _gtaoImage;
        public ImageView GtaoView => _gtaoView;
        public Image MainAlbedoImage => _renderAlbedoImage;
        public ImageView MainAlbedoView => _renderAlbedoView;
        public Image MainSdrColorImage => _mainSdrColorImage;
        public ImageView MainSdrColorView => _mainSdrColorView;
        public Image MainVelocityImage => _renderVelocityImage;
        public Image MainLinearDepthImage => _renderLinearDepthImage;
        public ImageView MainLinearDepthView => _renderLinearDepthView;
        public ImageView MainLinearDepthFullView => _renderLinearDepthFullView;
        public uint MainLinearDepthMipLevels => _renderLinearDepthMipLevels;
        public Sampler HiZSampler => _hiZSampler;
        public ImageView[] MainLinearDepthMipViews => _renderLinearDepthMipViews;
        public Image MainUpscaleOutputImage => _mainUpscaleOutputImage;
        public ImageView MainUpscaleOutputView => _mainUpscaleOutputView;
        public Image MainVisImage => _renderVisImage;
        public ImageView MainVisView => _renderVisView;
        public Image MainVisMsaaImage => _renderVisMsaaImage;
        public ImageView MainVisMsaaView => _renderVisMsaaView;
        public Image MainDepthMsaaImage => _renderDepthMsaaImage;
        public ImageView MainDepthMsaaView => _renderDepthMsaaView;
        /// <summary>Actual sample count of the MSAA vis/depth images (1 when Off).</summary>
        public int SceneMsaaSamples => _sceneMsaaSamples;
        public bool HasSceneMsaa => _sceneMsaaSamples > 1 && _renderVisMsaaView.Handle != 0;
        public ImageView MainVelocityView => _renderVelocityView;
        public Image HalfAlbedoImage => _halfAlbedoImage;
        public ImageView HalfAlbedoView => _halfAlbedoView;
        public Image HalfNormalImage => _halfNormalImage;
        public ImageView HalfNormalView => _halfNormalView;
        public Image HalfVelocityImage => _halfVelocityImage;
        public ImageView HalfVelocityView => _halfVelocityView;
        public Image HalfLinearDepthImage => _halfLinearDepthImage;
        public ImageView HalfLinearDepthView => _halfLinearDepthView;
        public Image HalfResolveColorImage => _halfResolveColorImage;
        public ImageView HalfResolveColorView => _halfResolveColorView;
        public Image HalfLitImage => _halfLitImage;
        public ImageView HalfLitView => _halfLitView;
        public Image VRSImage => _vrsImage;
        public ImageView VRSView => _vrsView;

        public DescriptorSetLayout RTDescriptorSetLayout => _rtDescriptorLayout;
        public DescriptorSet RTDescriptorSet => _rtDescriptorSets[GameRenderer.FrameIndex];
        public VulkanBuffer? LightBuffer => _lightBuffer;
        public VulkanBuffer? BoneBuffer => _boneBuffer;
        public Vector3 CurrentCamPos { get; set; }

        public DescriptorPool DescriptorPool => _descriptorPool;
        public Image HybridHdrImage => _hybridHdrImage;
        public ImageView HybridHdrView => _hybridHdrView;
        public ImageView RenderLinearDepthView => _renderLinearDepthView;
        public (Image image, DeviceMemory memory, ulong size) CreatePublicInternalImage(uint width, uint height, Format format, ImageUsageFlags usage, SampleCountFlags samples = SampleCountFlags.Count1Bit)
            => CreateInternalImage(width, height, format, usage, samples);
        public ImageView CreatePublicView(Image image, Format format) => CreateView(image, format);
        public void TransitionPublicImageLayout(CommandBuffer cmd, Image image, Format format, ImageLayout oldLayout, ImageLayout newLayout) => TransitionImageLayout(cmd, image, format, oldLayout, newLayout);
        public void TransitionPublicMipImageLayout(CommandBuffer cmd, Image image, Format format, ImageLayout oldLayout, ImageLayout newLayout, uint mipLevels) => TransitionImageLayout(cmd, image, format, oldLayout, newLayout, ImageAspectFlags.ColorBit, mipLevels, 1);
        public DescriptorSet AllocatePublicSet(DescriptorSetLayout layout) => AllocateSet(layout);
        public ShaderModule CreatePublicShaderModule(byte[] code) => CreateShaderModule(code);
        public string ResolvePublicShaderPath(string filename) => ResolveShaderPath(filename);
        public void DestroyPublicImage(Image image, DeviceMemory memory, ImageView view)
        {
            if (view.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, view, null);
            if (image.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, image, null);
            if (memory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, memory, null);
        }

        public Image RenderColorImage => _renderColorImage;
        public ImageView RenderColorView => _renderColorView;
        public Image RenderVelocityImage => _renderVelocityImage;
        public ImageView RenderVelocityView => _renderVelocityView;
        public Image RenderDepthImage => _renderDepthImage;
        public ImageView RenderDepthView => _renderDepthView;
        private GameRenderer.UpScalingType _lastUpscaleMethod = GameRenderer.UpScalingType.None;
        private bool _lastUsesHybridOutput = false;
        /// <summary>Set each frame by <see cref="GameRenderer"/> to indicate whether the UI should sample hybrid HDR or raster color.</summary>
        public bool LastOutputIsHybrid { get; set; }

        /// <summary>
        /// When Full-RT nodes are present but TraceRays is not producing the frame,
        /// the viewport shows this instead of silently falling back to raster.
        /// </summary>
        public string? RtFailureMessage { get; private set; }

        /// <summary>True while message is a temporary BLAS/hold wait (amber), not a hard fail (red).</summary>
        public bool RtFailureIsBuilding { get; private set; }

        public bool HasRtPresentFailure => !string.IsNullOrEmpty(RtFailureMessage);

        private string? _rtFailureLogged;
        private int _rtFullRtWaitFrames;
        private const int RtBuildingBannerFrames = 1;
        private const int RtBlasStallFailFrames = 360;
        public Tex2D ColorOutputTex
        {
            get
            {
                bool useHybrid = LastOutputIsHybrid && _hybridHdrImage.Handle != 0;
                bool useUpscaled = UpscalePresentActive;

                // Prefer the hybrid composition result when RT or skeletal content was composed into HDR.
                // Otherwise, bypass the compositor and use the rasterizer output directly.
                var img = (_hybridHdrImage.Handle != 0 && useHybrid) ? _hybridHdrImage : _renderColorImage;
                var view = (_hybridHdrView.Handle != 0 && useHybrid) ? _hybridHdrView : _renderColorView;
                var format = Format.R16G16B16A16Sfloat;
                // HDR targets live at render resolution; the upscale output is display sized.
                int texW = _renderWidth, texH = _renderHeight;

                // Only sample the upscale target after a successful dispatch wrote it.
                // Keying off Upscaling=FSR3 alone pointed UI at an unwritten MainUpscaleOutput
                // during skip/settle frames and wedged the AMD queue in Release.
                if (useUpscaled)
                {
                    img = _mainUpscaleOutputImage;
                    view = _mainUpscaleOutputView;
                    format = Format.R8G8B8A8Unorm;
                    texW = _width; texH = _height;
                }

                var curMethod = useUpscaled
                    ? (GameRenderer.Current?.Upscaling ?? GameRenderer.UpScalingType.None)
                    : GameRenderer.UpScalingType.None;
                if (_colorOutputTex == null || _colorOutputTex.Width != texW || _colorOutputTex.Height != texH || _lastUpscaleMethod != curMethod || _lastUsesHybridOutput != useHybrid)
                {
                    _colorOutputTex?.Dispose();
                    _lastUpscaleMethod = curMethod;
                    _lastUsesHybridOutput = useHybrid;
                    var vkTex = new Virtual3D.Vulkan.VulkanTexture(_ctx, (uint)texW, (uint)texH, img, view, _sampler, format);
                    vkTex.PreferredLayout = ImageLayout.General;
                    _colorOutputTex = new Tex2D(vkTex);
                }
                return _colorOutputTex;
            }
        }

        public Tex2D RasterColorOutputTex
        {
            get
            {
                if (_rasterColorOutputTex == null || _rasterColorOutputTex.Width != _renderWidth || _rasterColorOutputTex.Height != _renderHeight)
                {
                    _rasterColorOutputTex?.Dispose();
                    var vkTex = new Virtual3D.Vulkan.VulkanTexture(_ctx, (uint)_renderWidth, (uint)_renderHeight, _renderColorImage, _renderColorView, _sampler, Format.R16G16B16A16Sfloat);
                    vkTex.PreferredLayout = ImageLayout.General;
                    _rasterColorOutputTex = new Tex2D(vkTex);
                }
                return _rasterColorOutputTex;
            }
        }
        private Tex2D? _rasterColorOutputTex;

        public Tex2D RayResultTex
        {
            get
            {
                if (_rayResultTex == null || _rayResultTex.Width != _renderWidth || _rayResultTex.Height != _renderHeight)
                {
                    _rayResultTex?.Dispose();
                    var vkTex = new Virtual3D.Vulkan.VulkanTexture(_ctx, (uint)_renderWidth, (uint)_renderHeight, _rayResultImage, _rayResultView, _sampler, Format.R16G16B16A16Sfloat);
                    vkTex.PreferredLayout = ImageLayout.General;
                    _rayResultTex = new Tex2D(vkTex);
                }
                return _rayResultTex;
            }
        }
        public Image RenderNormalImage => _renderNormalImage;
        public ImageView RenderNormalView => _renderNormalView;
        public Tex2D? NormalOutputTex
        {
            get
            {
                if (_normalOutputTex == null || _normalOutputTex.Width != _renderWidth || _normalOutputTex.Height != _renderHeight)
                {
                    _normalOutputTex?.Dispose();
                    var vkTex = new Virtual3D.Vulkan.VulkanTexture(_ctx, (uint)_renderWidth, (uint)_renderHeight, _renderNormalImage, _renderNormalView, _sampler, Format.R16G16B16A16Sfloat);
                    vkTex.PreferredLayout = ImageLayout.General;
                    _normalOutputTex = new Tex2D(vkTex);
                }
                return _normalOutputTex;
            }
        }
        public Image RenderAlbedoImage => _renderAlbedoImage;
        public ImageView RenderAlbedoView => _renderAlbedoView;
        public Tex2D? AlbedoOutputTex
        {
            get
            {
                if (_albedoOutputTex == null || _albedoOutputTex.Width != _renderWidth || _albedoOutputTex.Height != _renderHeight)
                {
                    _albedoOutputTex?.Dispose();
                    var vkTex = new Virtual3D.Vulkan.VulkanTexture(_ctx, (uint)_renderWidth, (uint)_renderHeight, _renderAlbedoImage, _renderAlbedoView, _sampler, Format.R16G16B16A16Sfloat);
                    vkTex.PreferredLayout = ImageLayout.General;
                    _albedoOutputTex = new Tex2D(vkTex);
                }
                return _albedoOutputTex;
            }
        }
        public Tex2D? VelocityOutputTex
        {
            get
            {
                if (_velocityOutputTex == null || _velocityOutputTex.Width != _renderWidth || _velocityOutputTex.Height != _renderHeight)
                {
                    _velocityOutputTex?.Dispose();
                    var vkTex = new Virtual3D.Vulkan.VulkanTexture(_ctx, (uint)_renderWidth, (uint)_renderHeight, _renderVelocityImage, _renderVelocityView, _sampler, Format.R16G16B16A16Sfloat);
                    vkTex.PreferredLayout = ImageLayout.General;
                    _velocityOutputTex = new Tex2D(vkTex);
                }
                return _velocityOutputTex;
            }
        }
        public Tex2D? UpscaleOutputTex
        {
            get
            {
                if (_upscaleOutputTex == null || _upscaleOutputTex.Width != _width || _upscaleOutputTex.Height != _height)
                {
                    _upscaleOutputTex?.Dispose();
                    var vkTex = new Virtual3D.Vulkan.VulkanTexture(_ctx, (uint)_width, (uint)_height, _mainUpscaleOutputImage, _mainUpscaleOutputView, _sampler, Format.R8G8B8A8Unorm);
                    vkTex.PreferredLayout = ImageLayout.General;
                    _upscaleOutputTex = new Tex2D(vkTex);
                }
                return _upscaleOutputTex;
            }
        }
        /// <summary>
        /// Set by the upscaler once it has written <see cref="MainUpscaleOutputImage"/>, cleared
        /// when the frame presents the tone-mapped target directly. Latched rather than derived
        /// from the ambient renderer so a tool preview cannot flip the Scene View's present source.
        /// </summary>
        public bool UpscalePresentWritten { get; set; }

        /// <summary>
        /// True when the upscaler owns the presented image. The tone-mapped SDR target lives at
        /// render resolution; the upscaler reconstructs it into <see cref="MainUpscaleOutputImage"/>
        /// at display resolution.
        /// </summary>
        public bool UpscalePresentActive => UpscalePresentWritten && _mainUpscaleOutputImage.Handle != 0;

        /// <summary>Image the UI must sample this frame — TSR output when upscaling, else the SDR target.</summary>
        public Image PresentImage => UpscalePresentActive ? _mainUpscaleOutputImage : _mainSdrColorImage;
        public int PresentWidth => UpscalePresentActive ? _width : _renderWidth;
        public int PresentHeight => UpscalePresentActive ? _height : _renderHeight;
        public Format PresentImageFormat => UpscalePresentActive ? Format.R8G8B8A8Unorm : _mainSdrPresentFormat;

        public Tex2D? SdrOutputTex
        {
            get
            {
                EnsurePresentTargetFormat();
                bool upscaled = UpscalePresentActive;
                int w = PresentWidth;
                int h = PresentHeight;
                if (_sdrOutputTex == null || _sdrOutputTexUpscaled != upscaled || _sdrOutputTex.Width != w || _sdrOutputTex.Height != h)
                {
                    _sdrOutputTex?.Dispose();
                    var img = upscaled ? _mainUpscaleOutputImage : _mainSdrColorImage;
                    var view = upscaled ? _mainUpscaleOutputView : _mainSdrColorView;
                    var vkTex = new Virtual3D.Vulkan.VulkanTexture(_ctx, (uint)w, (uint)h, img, view, _sampler, PresentImageFormat);
                    vkTex.PreferredLayout = ImageLayout.General;
                    _sdrOutputTex = new Tex2D(vkTex);
                    _sdrOutputTexUpscaled = upscaled;
                }
                return _sdrOutputTex;
            }
        }
        private bool _sdrOutputTexUpscaled;

        /// <summary>Recreate the SceneView present target when HDR mode changes format.</summary>
        public void EnsurePresentTargetFormat()
        {
            Format want = HdrDisplay.PresentColorFormat;
            if (_mainSdrColorImage.Handle != 0 && _mainSdrPresentFormat == want)
                return;
            if (_width <= 0 || _height <= 0)
                return;

            GameRenderer.WaitForRenderTasksUsingRt(this);
            try { WaitForPostProcessGpuComplete(0); WaitForPostProcessGpuComplete(1); } catch { }
            lock (_oneTimeCommandLock)
            {
                if (_mainSdrColorImage.Handle != 0 && _mainSdrPresentFormat == want)
                    return;
                if (_mainSdrColorView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _mainSdrColorView, null);
                if (_mainSdrColorImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _mainSdrColorImage, null);
                if (_mainSdrColorMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _mainSdrColorMemory, null);
                _mainSdrColorView = default; _mainSdrColorImage = default; _mainSdrColorMemory = default;
                _sdrOutputTex?.Dispose();
                _sdrOutputTex = null;
                DestroyUiStableSdrUnlocked();
            }
            CreateMainSdrColorImage();
        }

        /// <summary>
        /// Last successful <see cref="CopySdrToUiStable"/> result — safe for async editor UI sampling.
        /// Null until a copy completes so SceneView does not blit an empty post-resize buffer.
        /// </summary>
        public Tex2D? UiStableSdrTex
        {
            get
            {
                if (!_uiStableCopyValid)
                    return null;
                int idx = System.Threading.Volatile.Read(ref _uiStableReadIdx);
                if ((uint)idx >= (uint)UiStableBufferCount)
                    return null;
                return _uiStableSdrTexes[idx];
            }
        }

        /// <summary>
        /// Reserve a UiStable ring slot for this frame. Raster/PP records the copy into the
        /// frame CB via <see cref="RecordUiStablePublishIfPending"/>; ContinuWith only flips
        /// the read index after the frame fence (no separate one-time graphics submit).
        /// </summary>
        public void BeginUiStableFramePublish(int frameIdx)
        {
            _uiStableRecordRingIdx = -1;
            if (_mainSdrColorImage.Handle == 0 || _width <= 0 || _height <= 0)
                return;

            uint dstW = (uint)Math.Max(1, _width);
            uint dstH = (uint)Math.Max(1, _height);
            Format uiFmt = _mainSdrPresentFormat != default
                ? _mainSdrPresentFormat
                : HdrDisplay.PresentColorFormat;
            lock (_oneTimeCommandLock)
                EnsureUiStableSdrImages(dstW, dstH, uiFmt);

            int writeIdx = _uiStableWriteSerial % UiStableBufferCount;
            if (_uiStableSdrImages[writeIdx].Handle == 0)
                return;
            _uiStableWriteSerial++;
            _uiStableRecordRingIdx = writeIdx;
            _uiStableRecordFrameIdx = frameIdx & 1;
        }

        /// <summary>
        /// Append PresentImage → reserved UiStable ring copy to the frame CB (after tonemap).
        /// </summary>
        public unsafe void RecordUiStablePublishIfPending(CommandBuffer cmd)
        {
            int ringIdx = _uiStableRecordRingIdx;
            if (ringIdx < 0 || cmd.Handle == 0)
                return;

            var srcImage = PresentImage;
            if (srcImage.Handle == 0)
                return;

            var dstImage = _uiStableSdrImages[ringIdx];
            if (dstImage.Handle == 0)
                return;

            uint dstW = (uint)Math.Max(1, _width);
            uint dstH = (uint)Math.Max(1, _height);
            uint srcW = (uint)Math.Max(1, PresentWidth);
            uint srcH = (uint)Math.Max(1, PresentHeight);
            RecordCopyPresentToRing(cmd, srcImage, dstImage, srcW, srcH, dstW, dstH, srcW == dstW && srcH == dstH);

            var dstTex = _uiStableSdrTexes[ringIdx];
            if (dstTex?.VulkanTexture != null)
            {
                dstTex.VulkanTexture.CachedLayout = ImageLayout.General;
                dstTex.VulkanTexture.PreferredLayout = ImageLayout.General;
            }

            _uiStablePendingRingIdx[_uiStableRecordFrameIdx] = ringIdx;
            _uiStableRecordRingIdx = -1;
        }

        /// <summary>
        /// After the frame fence signals, point SceneView at the ring slot this frame wrote.
        /// </summary>
        public bool TryPublishPendingUiStable(int frameIdx)
        {
            int slot = frameIdx & 1;
            int ringIdx = _uiStablePendingRingIdx[slot];
            if (ringIdx < 0)
                return false;
            _uiStablePendingRingIdx[slot] = -1;
            if ((uint)ringIdx >= (uint)UiStableBufferCount || _uiStableSdrImages[ringIdx].Handle == 0)
                return false;
            System.Threading.Volatile.Write(ref _uiStableReadIdx, ringIdx);
            _uiStableCopyValid = true;
            GameRenderer.NoteViewportImage();
            return true;
        }

        /// <summary>
        /// Fallback copy when the frame CB did not record a UiStable blit (e.g. FSR present path).
        /// Call after <see cref="GameRenderer.WaitForPresentationComplete"/>.
        /// </summary>
        public unsafe void CopySdrToUiStable()
        {
            if (_mainSdrColorImage.Handle == 0 || _width <= 0 || _height <= 0)
                return;

            lock (_oneTimeCommandLock)
            {
                if (_mainSdrColorImage.Handle == 0 || _width <= 0 || _height <= 0)
                    return;

                var srcImage = PresentImage;
                if (srcImage.Handle == 0)
                    return;

                uint dstW = (uint)Math.Max(1, _width);
                uint dstH = (uint)Math.Max(1, _height);
                uint srcW = (uint)Math.Max(1, PresentWidth);
                uint srcH = (uint)Math.Max(1, PresentHeight);
                Format uiFmt = _mainSdrPresentFormat != default
                    ? _mainSdrPresentFormat
                    : HdrDisplay.PresentColorFormat;
                EnsureUiStableSdrImages(dstW, dstH, uiFmt);

                int writeIdx = _uiStableWriteSerial % UiStableBufferCount;
                if (_uiStableSdrImages[writeIdx].Handle == 0 || _uiStableSdrTexes[writeIdx] == null)
                    return;

                var dstImage = _uiStableSdrImages[writeIdx];
                var dstTex = _uiStableSdrTexes[writeIdx]!;
                bool sameSize = srcW == dstW && srcH == dstH;
                bool copied = ExecuteOneTimeCommands(cmd =>
                {
                    RecordCopyPresentToRing(cmd, srcImage, dstImage, srcW, srcH, dstW, dstH, sameSize);
                });

                if (!copied)
                    return;

                if (dstTex.VulkanTexture != null)
                {
                    dstTex.VulkanTexture.CachedLayout = ImageLayout.General;
                    dstTex.VulkanTexture.PreferredLayout = ImageLayout.General;
                }
                _uiStableWriteSerial++;
                System.Threading.Volatile.Write(ref _uiStableReadIdx, writeIdx);
                _uiStableCopyValid = true;
                GameRenderer.NoteViewportImage();
            }
        }

        private unsafe void RecordCopyPresentToRing(
            CommandBuffer cmd,
            Image srcImage,
            Image dstImage,
            uint srcW,
            uint srcH,
            uint dstW,
            uint dstH,
            bool sameSize)
        {
            var range = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
            var barriers = stackalloc ImageMemoryBarrier[2];
            barriers[0] = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = ImageLayout.General,
                NewLayout = ImageLayout.General,
                Image = srcImage,
                SubresourceRange = range,
                SrcAccessMask = AccessFlags.ColorAttachmentWriteBit | AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.TransferReadBit
            };
            barriers[1] = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = ImageLayout.Undefined,
                NewLayout = ImageLayout.General,
                Image = dstImage,
                SubresourceRange = range,
                SrcAccessMask = AccessFlags.None,
                DstAccessMask = AccessFlags.TransferWriteBit
            };
            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 2, barriers);

            if (sameSize)
            {
                var region = new ImageCopy
                {
                    SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                    DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                    Extent = new Extent3D(srcW, srcH, 1)
                };
                _ctx.Vk.CmdCopyImage(cmd, srcImage, ImageLayout.General,
                    dstImage, ImageLayout.General, 1, &region);
            }
            else
            {
                var blit = new ImageBlit
                {
                    SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                    DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                    SrcOffsets = new ImageBlit.SrcOffsetsBuffer
                    {
                        Element0 = new Offset3D(0, 0, 0),
                        Element1 = new Offset3D((int)srcW, (int)srcH, 1)
                    },
                    DstOffsets = new ImageBlit.DstOffsetsBuffer
                    {
                        Element0 = new Offset3D(0, 0, 0),
                        Element1 = new Offset3D((int)dstW, (int)dstH, 1)
                    }
                };
                _ctx.Vk.CmdBlitImage(cmd, srcImage, ImageLayout.General,
                    dstImage, ImageLayout.General, 1, &blit, Filter.Linear);
            }

            barriers[0] = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = ImageLayout.General,
                NewLayout = ImageLayout.General,
                Image = srcImage,
                SubresourceRange = range,
                SrcAccessMask = AccessFlags.TransferReadBit,
                DstAccessMask = AccessFlags.ColorAttachmentWriteBit | AccessFlags.ShaderWriteBit | AccessFlags.ShaderReadBit
            };
            barriers[1] = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = ImageLayout.General,
                NewLayout = ImageLayout.General,
                Image = dstImage,
                SubresourceRange = range,
                SrcAccessMask = AccessFlags.TransferWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit
            };
            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 2, barriers);
        }

        private unsafe void EnsureUiStableSdrImages(uint width, uint height, Format format)
        {
            Format fmt = format != default ? format : HdrDisplay.PresentColorFormat;
            if (_uiStableSdrImages[0].Handle != 0
                && _uiStableAllocW == (int)width
                && _uiStableAllocH == (int)height
                && _uiStableSdrFormat == fmt
                && _uiStableSdrTexes[0] != null)
                return;

            // Draw2D may still be sampling a previous UiStable (descriptor set on an in-flight
            // or just-submitted UI CB). Drain UI slots before DestroyImageView.
            Draw2D.WaitAllSlotsIdle();
            DestroyUiStableSdrUnlocked();
            _uiStableCopyValid = false;
            _uiStableSdrFormat = fmt;
            _uiStableAllocW = (int)width;
            _uiStableAllocH = (int)height;
            _uiStableWriteSerial = 0;
            _uiStableReadIdx = 0;

            for (int i = 0; i < UiStableBufferCount; i++)
            {
                (_uiStableSdrImages[i], _uiStableSdrMemories[i], _) = CreateInternalImage(
                    width, height, fmt,
                    ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit);
                var viewInfo = new ImageViewCreateInfo
                {
                    SType = StructureType.ImageViewCreateInfo,
                    Image = _uiStableSdrImages[i],
                    ViewType = ImageViewType.Type2D,
                    Format = fmt,
                    SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
                };
                _ctx.Vk.CreateImageView(_ctx.Device, &viewInfo, null, out _uiStableSdrViews[i]);
                var vkTex = new Virtual3D.Vulkan.VulkanTexture(
                    _ctx, width, height, _uiStableSdrImages[i], _uiStableSdrViews[i], _sampler, fmt);
                vkTex.PreferredLayout = ImageLayout.General;
                vkTex.CachedLayout = ImageLayout.Undefined;
                _uiStableSdrTexes[i] = new Tex2D(vkTex);
            }
        }

        private void DestroyUiStableSdr()
        {
            lock (_oneTimeCommandLock)
                DestroyUiStableSdrUnlocked();
        }

        private void DestroyUiStableSdrUnlocked()
        {
            _uiStableCopyValid = false;
            for (int i = 0; i < UiStableBufferCount; i++)
            {
                _uiStableSdrTexes[i]?.Dispose();
                _uiStableSdrTexes[i] = null;
                if (_uiStableSdrViews[i].Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _uiStableSdrViews[i], null);
                if (_uiStableSdrImages[i].Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _uiStableSdrImages[i], null);
                if (_uiStableSdrMemories[i].Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _uiStableSdrMemories[i], null);
                _uiStableSdrViews[i] = default;
                _uiStableSdrImages[i] = default;
                _uiStableSdrMemories[i] = default;
            }
            _uiStableSdrFormat = default;
            _uiStableAllocW = 0;
            _uiStableAllocH = 0;
            _uiStableWriteSerial = 0;
            _uiStableReadIdx = 0;
            _uiStableRecordRingIdx = -1;
            _uiStablePendingRingIdx[0] = -1;
            _uiStablePendingRingIdx[1] = -1;
        }
        private Format _uiStableSdrFormat;
        private bool _uiStableCopyValid;

        // Defer RT rebuild when editor Draw2D is mid-record (scale change used to DestroyImageView
        // while SceneView's UiStable was still bound → vkCmdPushConstants invalid CB crash).
        private bool _hasPendingResize;
        private int _pendingResizeW, _pendingResizeH, _pendingResizeRW, _pendingResizeRH;

        public int DenoiserDebugMode { get; set; } = 0;

        public VulkanRTManager(int width, int height) : this(new VulkanRTContext(), width, height, ownsContext: true) { }

        public VulkanRTManager(VulkanRTContext ctx, int width, int height, bool ownsContext = false, bool toolPreview = false)
        {
            Graphics = GraphicsHal.IsInitialized ? GraphicsHal.API : null;
            _ctx = ctx;
            _ownsContext = ownsContext;
            _toolPreview = toolPreview;
            _mainThreadId = System.Threading.Thread.CurrentThread.ManagedThreadId;
            _width = width;
            _height = height;
            _renderWidth = width;
            _renderHeight = height;
            _asManager = new VulkanASManager(_ctx);
            // Tool previews must never become the ambient Current — that steals SceneView's RT.
            if (!_toolPreview)
                Current = this;
            CreateEmptyMeshResource();

            // Initialize Light Buffer with default size
            _lightBuffer = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, (ulong)(16 * sizeof(RTLight)), BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

            CreateMainImage();
            CreateFroxelImage();
            CreateMainDepthImage();
            CreateMainLinearDepthImage();
            CreateMainSdrColorImage();
            CreateMainNormalImage();
            CreateMainAlbedoImage();
            CreateMainVelocityImage();
            CreateGtaoImage();
            // Upscale output: EnsureUpscaleOutput() only while FSR/TSR enabled.
            CreateMainVisImage();
            CreateSceneMsaaImages();
            CreateHalfResImages();
            EnsureRtScaleImages(gpuAlreadyIdle: true);
            CreateVRSImage();
            CreateDenoiseImage();
            CreateHistoryImage();
            CreateHistoryNormalImage();
            CreateHistoryVarianceImage();
            CreateRenderVarianceImage();
            CreateRayResultImage();
            CreateHybridHdrImage();
            CreateBloomImages();
            
            EngineDiagnostics.PrintEditor($"[VulkanRTManager] Main Color: {_renderColorImage.Handle:X}");
            EngineDiagnostics.PrintEditor($"[VulkanRTManager] Main Normal: {_renderNormalImage.Handle:X}");
            EngineDiagnostics.PrintEditor($"[VulkanRTManager] Main Albedo: {_renderAlbedoImage.Handle:X}");
            EngineDiagnostics.PrintEditor($"[VulkanRTManager] Main Ray Result: {_rayResultImage.Handle:X}");
            EngineDiagnostics.PrintEditor($"[VulkanRTManager] Main Hybrid HDR: {_hybridHdrImage.Handle:X}");
            EngineDiagnostics.PrintEditor($"[VulkanRTManager] Main SDR Color: {_mainSdrColorImage.Handle:X}");
            EngineDiagnostics.PrintEditor($"[VulkanRTManager] Main Velocity: {_renderVelocityImage.Handle:X}");
            EngineDiagnostics.PrintEditor($"[VulkanRTManager] Main Linear Depth: {_renderLinearDepthImage.Handle:X}");
            
            InitSampler();
            
            
            InitSkinningPipeline();
            InitPipeline();
            
            CreateDummySampledImage();

            // Render Command Buffer
            var poolInfo = new CommandPoolCreateInfo { SType = StructureType.CommandPoolCreateInfo, QueueFamilyIndex = _ctx.QueueFamilyIndex, Flags = CommandPoolCreateFlags.ResetCommandBufferBit };
            _ctx.Vk.CreateCommandPool(_ctx.Device, &poolInfo, null, out _renderCommandPool);
            _ctx.Vk.CreateCommandPool(_ctx.Device, &poolInfo, null, out _postProcessCommandPool);

            var allocInfo = new CommandBufferAllocateInfo { SType = StructureType.CommandBufferAllocateInfo, CommandPool = _renderCommandPool, Level = CommandBufferLevel.Primary, CommandBufferCount = 2 };
            fixed (CommandBuffer* pCB = _commandBuffers) _ctx.Vk.AllocateCommandBuffers(_ctx.Device, &allocInfo, pCB);

            var allocInfoPP = new CommandBufferAllocateInfo { SType = StructureType.CommandBufferAllocateInfo, CommandPool = _postProcessCommandPool, Level = CommandBufferLevel.Primary, CommandBufferCount = 2 };
            fixed (CommandBuffer* pCB = _postProcessCommandBuffers) _ctx.Vk.AllocateCommandBuffers(_ctx.Device, &allocInfoPP, pCB);

            var fenceInfo = new FenceCreateInfo { SType = StructureType.FenceCreateInfo, Flags = FenceCreateFlags.SignaledBit };
            _ctx.Vk.CreateFence(_ctx.Device, &fenceInfo, null, out _renderFences[0]);
            _ctx.Vk.CreateFence(_ctx.Device, &fenceInfo, null, out _renderFences[1]);
            _ctx.Vk.CreateFence(_ctx.Device, &fenceInfo, null, out _postProcessFences[0]);
            _ctx.Vk.CreateFence(_ctx.Device, &fenceInfo, null, out _postProcessFences[1]);
        }

        public void WaitIdle() => _ctx.SafeDeviceWaitIdle();

        /// <summary>
        /// Display-size resize for the owning view, called every frame. Render resolution belongs
        /// to <see cref="GameRenderer"/> (Internal Render Scale); forcing it to the display size
        /// here would disagree with EnsureResources and rebuild every render target twice a frame.
        /// </summary>
        /// <summary>
        /// Resizes the presented (display) size, e.g. when the Scene View panel is dragged.
        /// Render targets are rebuilt at <paramref name="renderScale"/> of it so the owning
        /// renderer's EnsureResources agrees with the new size instead of rebuilding again.
        /// </summary>
        public void ResizeDisplay(int width, int height, float renderScale = 1.0f)
        {
            float s = Math.Clamp(renderScale, 0.25f, 2.0f);
            int rw = Math.Max(1, (int)(width * s));
            int rh = Math.Max(1, (int)(height * s));
            // Include render scale — display-only early-out used to skip FSR native-res changes.
            if (width == _width && height == _height && rw == _renderWidth && rh == _renderHeight
                && _renderColorImage.Handle != 0)
                return;
            Resize(width, height, rw, rh);
        }

        /// <summary>
        /// Apply a Resize that was deferred because editor Draw2D was recording.
        /// Safe to call from AfterPresent / EnsureResources (UI not recording).
        /// </summary>
        public void ApplyPendingResize()
        {
            if (!_hasPendingResize)
                return;
            _hasPendingResize = false;
            Resize(_pendingResizeW, _pendingResizeH, _pendingResizeRW, _pendingResizeRH);
        }

        public void Resize(int width, int height, int renderW = 0, int renderH = 0)
        {
            if (renderW == 0) renderW = width;
            if (renderH == 0) renderH = height;

            // --- DIAGNOSTIC: log exactly which condition bypassed the early-return guard ---
            bool sameW  = width    == _width;
            bool sameH  = height   == _height;
            bool sameRW = renderW  == _renderWidth;
            bool sameRH = renderH  == _renderHeight;
            if (sameW && sameH && sameRW && sameRH && _renderColorImage.Handle != 0)
            {
                _hasPendingResize = false;
                return;
            }

            // Never DestroyImageView while the editor UI CB still has SceneView SDR bound.
            if (Draw2D.Current != null && Draw2D.Current.IsRecording)
            {
                // Same request already waiting: keep it quiet (this path runs every UI frame).
                bool alreadyPending = _hasPendingResize
                    && _pendingResizeW == width && _pendingResizeH == height
                    && _pendingResizeRW == renderW && _pendingResizeRH == renderH;
                _pendingResizeW = width;
                _pendingResizeH = height;
                _pendingResizeRW = renderW;
                _pendingResizeRH = renderH;
                _hasPendingResize = true;
                if (!alreadyPending)
                {
                    EngineDiagnostics.PrintEditor(
                        $"[VulkanRTManager.Resize] Deferred while Draw2D recording — {width}x{height} render {renderW}x{renderH}");
                }
                return;
            }

            if (EngineDiagnostics.EnableVerboseConsole)
            {
                EngineDiagnostics.PrintEditor($"[VulkanRTManager.Resize] REBUILD — sameW:{sameW}({_width}->{width}) sameH:{sameH}({_height}->{height}) sameRW:{sameRW}({_renderWidth}->{renderW}) sameRH:{sameRH}({_renderHeight}->{renderH}) colorOk:{_renderColorImage.Handle != 0} toolPreview:{_toolPreview}");
                EngineDiagnostics.PrintEditor($"  CALLER: {new System.Diagnostics.StackTrace(true).GetFrame(1)}");
                EngineDiagnostics.PrintEditor($"  CALLER2: {new System.Diagnostics.StackTrace(true).GetFrame(2)}");
                EngineDiagnostics.PrintEditor($"  CALLER3: {new System.Diagnostics.StackTrace(true).GetFrame(3)}");
            }

            bool displayChanged = !sameW || !sameH;

            // Always wait THIS RT's raster fences before destroying images — tool previews used
            // to skip this and could free SDR/HDR targets while a SubmitECS was still in flight,
            // which freezes the blit ("over-rendering lock") while the UI FPS stays high.
            // Never DeviceWaitIdle for tool previews / editor SceneView (shared swapchain stall).
            //
            // Also drain CPU record/submit tasks first: SceneView.ResizeDisplay can run on the
            // UI thread while Task.Run is mid-RenderECS. Destroying images then invalidates the
            // recording command buffer (VUID-vkCmdPipelineBarrier2-commandBuffer-recording).
            GameRenderer.WaitForRenderTasksUsingRt(this);
            // Upscalers (FSR) submit after PP on their own fences — must drain before DisposeMainResources.
            GameRenderer.WaitForUpscalersUsingRt(this);
            try
            {
                var rm = VulkanRasterManager.FindForRt(this);
                rm?.WaitForFrameGpuComplete(0);
                rm?.WaitForFrameGpuComplete(1);
                if (!_toolPreview)
                {
                    WaitForPostProcessGpuComplete(0);
                    WaitForPostProcessGpuComplete(1);
                }
            }
            catch { /* fences may not exist yet on first resize */ }
            // Editor used to skip all idle waits; FSR in-flight then raced image free (scale change freeze).
            // Queue idle, then clear FrameSync slots — resize can abandon PP/raster signals that
            // FSR would wait on forever (freeze right after Native Init Success).
            if (!_toolPreview)
            {
                try { _ctx.SafeWaitIdle(); }
                catch { /* best-effort */ }
                try { _ctx.FrameSync.ResetSlotBookkeeping(); }
                catch { /* best-effort */ }
            }
            if (!_toolPreview && ProjectInfo.Mode != EngineMode.Editor)
                _ctx.SafeDeviceWaitIdle();
            // WaitForRenderTasksUsingRt above already drained UiStable ContinueWith.
            // Hold the one-time lock only around the destroy so a late copy cannot start
            // mid-free — do not hold it across Create* (those use ExecuteOneTimeCommands).
            lock (_oneTimeCommandLock)
            {
                _width = width; _height = height;
                _renderWidth = renderW; _renderHeight = renderH;
                // Keep editor UiStable across render-scale-only rebuilds so an in-flight Draw2D
                // bind (or the next blit) never samples a destroyed ImageView.
                DisposeMainResources(preserveUiStable: !displayChanged && !_toolPreview
                    && ProjectInfo.Mode == EngineMode.Editor);
            }
            _hasPendingResize = false;
            CreateMainImage();
            CreateFroxelImage();
            CreateMainDepthImage();
            CreateMainNormalImage();
            CreateMainAlbedoImage();
            CreateMainLinearDepthImage();
            CreateMainSdrColorImage();
            CreateMainVelocityImage();
            CreateGtaoImage();
            if (_mainUpscaleOutputImage.Handle != 0)
                CreateMainUpscaleOutputImage();
            CreateMainVisImage();
            CreateSceneMsaaImages();
            CreateHalfResImages();
            // Scale images were freed with half-res; rebuild after Resize GPU drain (never mid-RecordRtPass).
            EnsureRtScaleImages(gpuAlreadyIdle: true);
            CreateVRSImage();
            CreateDenoiseImage();
            CreateHistoryImage();
            CreateHistoryNormalImage();
            CreateHistoryVarianceImage();
            CreateRenderVarianceImage();
            CreateRayResultImage();
            CreateHybridHdrImage();
            CreateBloomImages();
            _descriptorsDirty[0] = true;
            _descriptorsDirty[1] = true;
            RenderTargetEpoch++;
            EngineDiagnostics.PrintEditor($"[VulkanRTManager] Render targets recreated (epoch {RenderTargetEpoch}).");
            EnsureDeferredGBufferSynced();
            VulkanRasterManager.NotifyRenderTargetsRecreated(this);
        }

        private void DisposeMainResources(bool preserveUiStable = false)
        {
            // Drop stale rt.* memtrace rows before recreating targets (resize left ghosts).
            try { ResourceLoadTrace.ClearGpuResourcesByNamePrefix("rt."); } catch { /* ignore */ }

            if (_mainSdrColorView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _mainSdrColorView, null);
            if (_mainSdrColorImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _mainSdrColorImage, null);
            if (_mainSdrColorMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _mainSdrColorMemory, null);
            _mainSdrColorView = default; _mainSdrColorImage = default; _mainSdrColorMemory = default;

            if (_renderDepthView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _renderDepthView, null);
            if (_renderDepthImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _renderDepthImage, null);
            if (_renderDepthMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _renderDepthMemory, null);
            _renderDepthView = default; _renderDepthImage = default; _renderDepthMemory = default;

            if (_renderNormalView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _renderNormalView, null);
            if (_renderNormalImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _renderNormalImage, null);
            if (_renderNormalMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _renderNormalMemory, null);
            _renderNormalView = default; _renderNormalImage = default; _renderNormalMemory = default;

            if (_gtaoView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _gtaoView, null);
            if (_gtaoImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _gtaoImage, null);
            if (_gtaoMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _gtaoMemory, null);
            _gtaoView = default; _gtaoImage = default; _gtaoMemory = default;

            DisposeFroxelResources();

            if (_volBlueNoiseView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _volBlueNoiseView, null);
            if (_volBlueNoiseImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _volBlueNoiseImage, null);
            if (_volBlueNoiseMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _volBlueNoiseMemory, null);
            _volBlueNoiseView = default; _volBlueNoiseImage = default; _volBlueNoiseMemory = default;

            if (_renderAlbedoView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _renderAlbedoView, null);
            if (_renderAlbedoImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _renderAlbedoImage, null);
            if (_renderAlbedoMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _renderAlbedoMemory, null);
            _renderAlbedoView = default; _renderAlbedoImage = default; _renderAlbedoMemory = default;

            DestroyHalfResImages();

            if (_renderVelocityView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _renderVelocityView, null);
            if (_renderVelocityImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _renderVelocityImage, null);
            if (_renderVelocityMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _renderVelocityMemory, null);
            _renderVelocityView = default; _renderVelocityImage = default; _renderVelocityMemory = default;

            DestroyUpscaleOutputImages();

            if (_renderLinearDepthView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _renderLinearDepthView, null);
            if (_renderLinearDepthFullView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _renderLinearDepthFullView, null);
            if (_renderLinearDepthImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _renderLinearDepthImage, null);
            if (_renderLinearDepthMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _renderLinearDepthMemory, null);
            _renderLinearDepthView = default; _renderLinearDepthFullView = default; _renderLinearDepthImage = default; _renderLinearDepthMemory = default;

            if (_renderColorView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _renderColorView, null);
            if (_renderColorImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _renderColorImage, null);
            if (_renderColorMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _renderColorMemory, null);
            _renderColorView = default; _renderColorImage = default; _renderColorMemory = default;

            DisposeBloomImages();

            if (_renderVisView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _renderVisView, null);
            if (_renderVisImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _renderVisImage, null);
            if (_renderVisMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _renderVisMemory, null);
            _renderVisView = default; _renderVisImage = default; _renderVisMemory = default;

            DisposeSceneMsaaImages();

            if (_denoiseImageView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _denoiseImageView, null);
            if (_denoiseImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _denoiseImage, null);
            if (_denoiseMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _denoiseMemory, null);
            _denoiseImageView = default; _denoiseImage = default; _denoiseMemory = default;

            if (_historyImageView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _historyImageView, null);
            if (_historyImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _historyImage, null);
            if (_historyMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _historyMemory, null);
            _historyImageView = default; _historyImage = default; _historyMemory = default;

            if (_historyNormalView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _historyNormalView, null);
            if (_historyNormalImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _historyNormalImage, null);
            if (_historyNormalMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _historyNormalMemory, null);
            _historyNormalView = default; _historyNormalImage = default; _historyNormalMemory = default;

            if (_historyVarianceView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _historyVarianceView, null);
            if (_historyVarianceImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _historyVarianceImage, null);
            if (_historyVarianceMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _historyVarianceMemory, null);
            _historyVarianceView = default; _historyVarianceImage = default; _historyVarianceMemory = default;

            if (_renderVarianceView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _renderVarianceView, null);
            if (_renderVarianceImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _renderVarianceImage, null);
            if (_renderVarianceMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _renderVarianceMemory, null);
            _renderVarianceView = default; _renderVarianceImage = default; _renderVarianceMemory = default;

            if (_hybridHdrView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _hybridHdrView, null);
            if (_hybridHdrImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _hybridHdrImage, null);
            if (_hybridHdrMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _hybridHdrMemory, null);
            _hybridHdrView = default; _hybridHdrImage = default; _hybridHdrMemory = default;
            if (_particleOverlayView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _particleOverlayView, null);
            if (_particleOverlayLinearDepthView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _particleOverlayLinearDepthView, null);
            if (_particleOverlayImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _particleOverlayImage, null);
            if (_particleOverlayLinearDepthImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _particleOverlayLinearDepthImage, null);
            if (_particleOverlayMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _particleOverlayMemory, null);
            if (_particleOverlayLinearDepthMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _particleOverlayLinearDepthMemory, null);
            _particleOverlayView = default; _particleOverlayLinearDepthView = default;
            _particleOverlayImage = default; _particleOverlayLinearDepthImage = default;
            _particleOverlayMemory = default; _particleOverlayLinearDepthMemory = default;
            DestroyParticleReflectionResources();

            if (_rayResultView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _rayResultView, null);
            if (_rayResultImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _rayResultImage, null);
            if (_rayResultMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _rayResultMemory, null);
            _rayResultView = default; _rayResultImage = default; _rayResultMemory = default;

            for (int i = 0; i < 2; i++)
            {
                if (_postProcessViews[i].Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _postProcessViews[i], null);
                if (_postProcessImages[i].Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _postProcessImages[i], null);
                if (_postProcessMemories[i].Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _postProcessMemories[i], null);
                _postProcessViews[i] = default; _postProcessImages[i] = default; _postProcessMemories[i] = default;

                if (_ppLinearDepthView[i].Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _ppLinearDepthView[i], null);
                if (_ppLinearDepth[i].Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _ppLinearDepth[i], null);
                if (_ppLinearDepthMem[i].Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _ppLinearDepthMem[i], null);
                _ppLinearDepthView[i] = default; _ppLinearDepth[i] = default; _ppLinearDepthMem[i] = default;
                _ppLinearDepthValid[i] = false;
            }
            _ppLinearDepthW = _ppLinearDepthH = 0;

            _colorOutputTex?.Dispose(); _colorOutputTex = null;
            _rasterColorOutputTex?.Dispose(); _rasterColorOutputTex = null;
            _rayResultTex?.Dispose(); _rayResultTex = null;
            _normalOutputTex?.Dispose(); _normalOutputTex = null;
            _albedoOutputTex?.Dispose(); _albedoOutputTex = null;
            _velocityOutputTex?.Dispose(); _velocityOutputTex = null;
            _upscaleOutputTex?.Dispose(); _upscaleOutputTex = null;
            _sdrOutputTex?.Dispose(); _sdrOutputTex = null;
            if (preserveUiStable)
            {
                // Keep last blitable frame; next CopySdrToUiStable refreshes at same display size.
                int idx = System.Threading.Volatile.Read(ref _uiStableReadIdx);
                _uiStableCopyValid = (uint)idx < (uint)UiStableBufferCount
                    && _uiStableSdrImages[idx].Handle != 0
                    && _uiStableSdrTexes[idx] != null;
            }
            else
            {
                Draw2D.WaitAllSlotsIdle();
                DestroyUiStableSdr();
            }

            if (_vrsView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _vrsView, null);
            if (_vrsImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _vrsImage, null);
            if (_vrsMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _vrsMemory, null);
            _vrsView = default; _vrsImage = default; _vrsMemory = default;
        }

        private float _samplerMipLodBias;

        /// <summary>
        /// Recreate the bindless material sampler with AMD FSR mip bias (log2(scale)−1 while
        /// FSR is below native; 0 when Off). Call when Upscaling enters/leaves FSR3.
        /// </summary>
        public void ApplyFsrMipLodBias()
        {
            if (_ctx.Device.Handle == 0)
                return;
            float bias = GameRenderer.FsrRecommendedMipLodBias;
            if (Math.Abs(bias - _samplerMipLodBias) < 1e-4f && _sampler.Handle != 0)
                return;

            var old = _sampler;
            var samplerInfo = new SamplerCreateInfo
            {
                SType = StructureType.SamplerCreateInfo,
                MagFilter = Filter.Linear,
                MinFilter = Filter.Linear,
                MipmapMode = SamplerMipmapMode.Linear,
                AddressModeU = SamplerAddressMode.Repeat,
                AddressModeV = SamplerAddressMode.Repeat,
                AddressModeW = SamplerAddressMode.Repeat,
                AnisotropyEnable = true,
                MaxAnisotropy = 16.0f,
                BorderColor = BorderColor.IntOpaqueBlack,
                UnnormalizedCoordinates = false,
                MipLodBias = bias,
                MinLod = 0.0f,
                MaxLod = 16.0f
            };
            _ctx.Vk.CreateSampler(_ctx.Device, &samplerInfo, null, out _sampler);
            _samplerMipLodBias = bias;
            // Point bindless descriptors at the new sampler before destroying the old handle.
            UpdateTextureDescriptors();
            if (old.Handle != 0)
                _ctx.Vk.DestroySampler(_ctx.Device, old, null);

            // Raster materials sample via per-texture samplers — refresh those + rewrite descriptors.
            Virtual3D.Core.ResourceManager.RefreshCachedTextureFsrMipBias();
            GameRenderer.Current?.RefreshMaterialSamplersForFsrBias();

            Console.WriteLine($"[FSR3] Bindless sampler MipLodBias={bias:F3}");
        }

        private void InitSampler()
        {
            _samplerMipLodBias = 0f;
            var samplerInfo = new SamplerCreateInfo
            {
                SType = StructureType.SamplerCreateInfo,
                MagFilter = Filter.Linear,
                MinFilter = Filter.Linear,
                MipmapMode = SamplerMipmapMode.Linear,
                AddressModeU = SamplerAddressMode.Repeat,
                AddressModeV = SamplerAddressMode.Repeat,
                AddressModeW = SamplerAddressMode.Repeat,
                AnisotropyEnable = true,
                MaxAnisotropy = 16.0f,
                BorderColor = BorderColor.IntOpaqueBlack,
                UnnormalizedCoordinates = false,
                MipLodBias = 0.0f,
                MinLod = 0.0f,
                MaxLod = 16.0f
            };
            _ctx.Vk.CreateSampler(_ctx.Device, &samplerInfo, null, out _sampler);

            var bloomInfo = samplerInfo;
            bloomInfo.AddressModeU = SamplerAddressMode.ClampToEdge;
            bloomInfo.AddressModeV = SamplerAddressMode.ClampToEdge;
            bloomInfo.AddressModeW = SamplerAddressMode.ClampToEdge;
            bloomInfo.AnisotropyEnable = false;
            _ctx.Vk.CreateSampler(_ctx.Device, &bloomInfo, null, out _bloomSampler);

            var nearestInfo = samplerInfo;
            nearestInfo.MagFilter = Filter.Nearest;
            nearestInfo.MinFilter = Filter.Nearest;
            nearestInfo.MipmapMode = SamplerMipmapMode.Nearest;
            nearestInfo.AnisotropyEnable = false;
            _ctx.Vk.CreateSampler(_ctx.Device, &nearestInfo, null, out _nearestSampler);

            var hiZInfo = nearestInfo;
            hiZInfo.AddressModeU = SamplerAddressMode.ClampToEdge;
            hiZInfo.AddressModeV = SamplerAddressMode.ClampToEdge;
            hiZInfo.AddressModeW = SamplerAddressMode.ClampToEdge;
            hiZInfo.MipmapMode = SamplerMipmapMode.Nearest;
            hiZInfo.MinLod = 0.0f;
            hiZInfo.MaxLod = 16.0f;
            _ctx.Vk.CreateSampler(_ctx.Device, &hiZInfo, null, out _hiZSampler);
        }

        private string ResolveShaderPath(string filename) => VulkanShaderCompiler.GetShaderPath(filename);

        private DescriptorSet[] _skinningDescriptorSets = Array.Empty<DescriptorSet>();
        private DescriptorPool _skinningDescriptorPool;
        private int _skinningSetIndex = 0;
        private const int SkinningSetsPerFrame = 64;

        private void InitSkinningPipeline()
        {
            var bindings = new DescriptorSetLayoutBinding[]
            {
                new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 2, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit }
            };

            fixed (DescriptorSetLayoutBinding* pBindings = bindings)
            {
                var layoutInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = (uint)bindings.Length, PBindings = pBindings };
                _ctx.Vk.CreateDescriptorSetLayout(_ctx.Device, &layoutInfo, null, out _skinningDescriptorLayout);
            }

            var pushRange = new PushConstantRange { StageFlags = ShaderStageFlags.ComputeBit, Offset = 0, Size = (uint)sizeof(SkinningPushConstants) };
            var layout = _skinningDescriptorLayout;
            var pipelineLayoutInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &layout, PushConstantRangeCount = 1, PPushConstantRanges = &pushRange };
            _ctx.Vk.CreatePipelineLayout(_ctx.Device, &pipelineLayoutInfo, null, out _skinningPipelineLayout);

            // Pool & Sets — 64 unique skinning dispatches per frame slot (128 total for double-buffering).
            const int skinningSetsPerFrame = 64;
            const int totalSkinningSets = skinningSetsPerFrame * 2;
            var poolSize = new DescriptorPoolSize { Type = DescriptorType.StorageBuffer, DescriptorCount = (uint)(totalSkinningSets * 3) };
            var poolInfo = new DescriptorPoolCreateInfo { SType = StructureType.DescriptorPoolCreateInfo, MaxSets = (uint)totalSkinningSets, PoolSizeCount = 1, PPoolSizes = &poolSize };
            _ctx.Vk.CreateDescriptorPool(_ctx.Device, &poolInfo, null, out _skinningDescriptorPool);

            _skinningDescriptorSets = new DescriptorSet[totalSkinningSets];
            var layouts = stackalloc DescriptorSetLayout[totalSkinningSets];
            for (int i = 0; i < totalSkinningSets; i++) layouts[i] = _skinningDescriptorLayout;
            var allocInfo = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _skinningDescriptorPool, DescriptorSetCount = (uint)totalSkinningSets, PSetLayouts = layouts };
            fixed (DescriptorSet* pSets = _skinningDescriptorSets) _ctx.Vk.AllocateDescriptorSets(_ctx.Device, &allocInfo, pSets);

            var code = VulkanShaderCompiler.LoadShaderBytes("skinning.comp.spv");
            var module = CreateShaderModule(code);
            var stageInfo = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ComputeBit, Module = module, PName = (byte*)SilkMarshal.StringToPtr("main") };
            var pipelineInfo = new ComputePipelineCreateInfo { SType = StructureType.ComputePipelineCreateInfo, Stage = stageInfo, Layout = _skinningPipelineLayout };
            _ctx.Vk.CreateComputePipelines(_ctx.Device, default, 1, &pipelineInfo, null, out _skinningPipeline);
            _ctx.Vk.DestroyShaderModule(_ctx.Device, module, null);
        }

        private void InitPipeline()
        {
            var bindings = new DescriptorSetLayoutBinding[]
            {
                new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.AccelerationStructureKhr, DescriptorCount = 1, StageFlags = ShaderStageFlags.RaygenBitKhr | ShaderStageFlags.ClosestHitBitKhr },
                new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.RaygenBitKhr | ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 2, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.RaygenBitKhr | ShaderStageFlags.ClosestHitBitKhr | ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 3, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.RaygenBitKhr | ShaderStageFlags.ComputeBit },
                // Binding 4 (textures) moved to Set 1
                new DescriptorSetLayoutBinding { Binding = 5, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.RaygenBitKhr | ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 6, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.RaygenBitKhr | ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 7, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.RaygenBitKhr | ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 8, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.RaygenBitKhr | ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 9, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.RaygenBitKhr | ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 10, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.RaygenBitKhr | ShaderStageFlags.ComputeBit | ShaderStageFlags.FragmentBit },
                new DescriptorSetLayoutBinding { Binding = 11, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.RaygenBitKhr | ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 12, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.RaygenBitKhr | ShaderStageFlags.ClosestHitBitKhr | ShaderStageFlags.MissBitKhr }
            };

            fixed (DescriptorSetLayoutBinding* pBindings = bindings)
            {
                var layoutInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, PNext = null, BindingCount = (uint)bindings.Length, PBindings = pBindings };
                _ctx.Vk.CreateDescriptorSetLayout(_ctx.Device, &layoutInfo, null, out _rtDescriptorLayout);
            }

            // Shared Texture Array Layout (Set 1) — raygen needs water normal-map samples.
            var texBindings = new DescriptorSetLayoutBinding[]
            {
                new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = MAX_TEXTURES, StageFlags = ShaderStageFlags.ClosestHitBitKhr | ShaderStageFlags.RaygenBitKhr | ShaderStageFlags.FragmentBit }
            };

            fixed (DescriptorSetLayoutBinding* pTexBindings = texBindings)
            {
                var flags = DescriptorBindingFlags.UpdateAfterBindBit | DescriptorBindingFlags.PartiallyBoundBit;
                var bindingFlagsInfo = new DescriptorSetLayoutBindingFlagsCreateInfo
                {
                    SType = StructureType.DescriptorSetLayoutBindingFlagsCreateInfo,
                    BindingCount = 1,
                    PBindingFlags = &flags
                };

                var texLayoutInfo = new DescriptorSetLayoutCreateInfo 
                { 
                    SType = StructureType.DescriptorSetLayoutCreateInfo, 
                    PNext = &bindingFlagsInfo,
                    Flags = DescriptorSetLayoutCreateFlags.UpdateAfterBindPoolBit,
                    BindingCount = (uint)texBindings.Length, 
                    PBindings = pTexBindings 
                };
                _ctx.Vk.CreateDescriptorSetLayout(_ctx.Device, &texLayoutInfo, null, out _textureDescriptorLayout);
            }

            var pushRange = new PushConstantRange { StageFlags = ShaderStageFlags.RaygenBitKhr | ShaderStageFlags.ClosestHitBitKhr | ShaderStageFlags.MissBitKhr, Offset = 0, Size = 256 };
            var layouts = stackalloc DescriptorSetLayout[2] { _rtDescriptorLayout, _textureDescriptorLayout };

            var pipelineLayoutInfo = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 2,
                PSetLayouts = layouts,
                PushConstantRangeCount = 1,
                PPushConstantRanges = &pushRange
            };
            _ctx.Vk.CreatePipelineLayout(_ctx.Device, &pipelineLayoutInfo, null, out _pipelineLayout);

            bool useSer = TryDescribeSerRaygen(out string serReason);
            var rGenCode = VulkanShaderCompiler.LoadShaderBytes(useSer ? "rt_gen_ser.rgen.spv" : "rt_gen.rgen.spv");
            var rMissCode = VulkanShaderCompiler.LoadShaderBytes("rt_miss.rmiss.spv");
            var shadowMissCode = VulkanShaderCompiler.LoadShaderBytes("rt_shadow.rmiss.spv");
            var rChitCode = VulkanShaderCompiler.LoadShaderBytes("rt_chit.rchit.spv");
            var rSkelChitCode = VulkanShaderCompiler.LoadShaderBytes("rt_skel.rchit.spv");
            var rParticleChitCode = VulkanShaderCompiler.LoadShaderBytes("rt_particle.rchit.spv");
            
            var rGenModule = CreateShaderModule(rGenCode);
            var rMissModule = CreateShaderModule(rMissCode);
            var shadowMissModule = CreateShaderModule(shadowMissCode);
            var rChitModule = CreateShaderModule(rChitCode);
            var rSkelChitModule = CreateShaderModule(rSkelChitCode);
            var rParticleChitModule = CreateShaderModule(rParticleChitCode);

            var stages = new PipelineShaderStageCreateInfo[]
            {
                new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.RaygenBitKhr, Module = rGenModule, PName = (byte*)SilkMarshal.StringToPtr("main") },
                new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.MissBitKhr, Module = rMissModule, PName = (byte*)SilkMarshal.StringToPtr("main") },
                new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.MissBitKhr, Module = shadowMissModule, PName = (byte*)SilkMarshal.StringToPtr("main") },
                new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ClosestHitBitKhr, Module = rChitModule, PName = (byte*)SilkMarshal.StringToPtr("main") },
                new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ClosestHitBitKhr, Module = rSkelChitModule, PName = (byte*)SilkMarshal.StringToPtr("main") },
                new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ClosestHitBitKhr, Module = rParticleChitModule, PName = (byte*)SilkMarshal.StringToPtr("main") }
            };

            var groups = new RayTracingShaderGroupCreateInfoKHR[]
            {
                new RayTracingShaderGroupCreateInfoKHR { SType = StructureType.RayTracingShaderGroupCreateInfoKhr, Type = RayTracingShaderGroupTypeKHR.GeneralKhr, GeneralShader = 0, ClosestHitShader = Vk.ShaderUnusedKhr, AnyHitShader = Vk.ShaderUnusedKhr, IntersectionShader = Vk.ShaderUnusedKhr },
                new RayTracingShaderGroupCreateInfoKHR { SType = StructureType.RayTracingShaderGroupCreateInfoKhr, Type = RayTracingShaderGroupTypeKHR.GeneralKhr, GeneralShader = 1, ClosestHitShader = Vk.ShaderUnusedKhr, AnyHitShader = Vk.ShaderUnusedKhr, IntersectionShader = Vk.ShaderUnusedKhr },
                new RayTracingShaderGroupCreateInfoKHR { SType = StructureType.RayTracingShaderGroupCreateInfoKhr, Type = RayTracingShaderGroupTypeKHR.GeneralKhr, GeneralShader = 2, ClosestHitShader = Vk.ShaderUnusedKhr, AnyHitShader = Vk.ShaderUnusedKhr, IntersectionShader = Vk.ShaderUnusedKhr },
                new RayTracingShaderGroupCreateInfoKHR { SType = StructureType.RayTracingShaderGroupCreateInfoKhr, Type = RayTracingShaderGroupTypeKHR.TrianglesHitGroupKhr, GeneralShader = Vk.ShaderUnusedKhr, ClosestHitShader = 3, AnyHitShader = Vk.ShaderUnusedKhr, IntersectionShader = Vk.ShaderUnusedKhr },
                new RayTracingShaderGroupCreateInfoKHR { SType = StructureType.RayTracingShaderGroupCreateInfoKhr, Type = RayTracingShaderGroupTypeKHR.TrianglesHitGroupKhr, GeneralShader = Vk.ShaderUnusedKhr, ClosestHitShader = 4, AnyHitShader = Vk.ShaderUnusedKhr, IntersectionShader = Vk.ShaderUnusedKhr },
                new RayTracingShaderGroupCreateInfoKHR { SType = StructureType.RayTracingShaderGroupCreateInfoKhr, Type = RayTracingShaderGroupTypeKHR.TrianglesHitGroupKhr, GeneralShader = Vk.ShaderUnusedKhr, ClosestHitShader = 5, AnyHitShader = Vk.ShaderUnusedKhr, IntersectionShader = Vk.ShaderUnusedKhr }
            };

            fixed (PipelineShaderStageCreateInfo* pStages = stages)
            fixed (RayTracingShaderGroupCreateInfoKHR* pGroups = groups)
            {
                if (!_toolPreview)
                {
                    var rtPipelineInfo = new RayTracingPipelineCreateInfoKHR { SType = StructureType.RayTracingPipelineCreateInfoKhr, StageCount = (uint)stages.Length, PStages = pStages, GroupCount = (uint)groups.Length, PGroups = pGroups, MaxPipelineRayRecursionDepth = 3, Layout = _pipelineLayout };
                    var res = _ctx.RTPipeline.CreateRayTracingPipelines(_ctx.Device, default, default, 1, &rtPipelineInfo, null, out _rtPipeline);
                    if (res != Result.Success) throw new Exception($"Failed to create RT pipeline: {res}");
                    if (_rtPipeline.Handle == 0) throw new Exception("CreateRayTracingPipelines returned a null pipeline handle.");
                }
                // Tool previews defer RT pipeline creation until custom material chit shaders
                // are registered — avoids create-then-destroy-recreate on the shared device.
            }

            _ctx.Vk.DestroyShaderModule(_ctx.Device, rGenModule, null); 
            _ctx.Vk.DestroyShaderModule(_ctx.Device, rMissModule, null); 
            _ctx.Vk.DestroyShaderModule(_ctx.Device, shadowMissModule, null); 
            _ctx.Vk.DestroyShaderModule(_ctx.Device, rChitModule, null); 
            _ctx.Vk.DestroyShaderModule(_ctx.Device, rSkelChitModule, null);
            _ctx.Vk.DestroyShaderModule(_ctx.Device, rParticleChitModule, null);
            
            foreach (var s in stages) SilkMarshal.Free((IntPtr)s.PName);
            _rtShaderGroupCount = (uint)groups.Length;
            _rtPipelineUsesSer = useSer;
            LogSerRaygenChoice(useSer, serReason);
            if (!_toolPreview)
                BuildSBT();

            var poolSizes = new DescriptorPoolSize[] { 
                // One AS descriptor per RT frame slot. Count 1 made the second slot's TLAS binding invalid and TraceRays hung.
                // Full RT ×2 frames + half-trace ×2 + water / extras.
                new DescriptorPoolSize { Type = DescriptorType.AccelerationStructureKhr, DescriptorCount = 24 }, 
                // Bloom/MBlur/compose allocate many storage images from this pool; 128 was too tight
                // once Bloom was on and LensFlare also tried to allocate (ErrorOutOfPoolMemory spam).
                new DescriptorPoolSize { Type = DescriptorType.StorageImage, DescriptorCount = 512 }, 
                new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, DescriptorCount = MAX_TEXTURES + 256 } 
            };
            fixed (DescriptorPoolSize* pSizes = poolSizes) 
            { 
                var poolInfo = new DescriptorPoolCreateInfo
                {
                    SType = StructureType.DescriptorPoolCreateInfo,
                    Flags = DescriptorPoolCreateFlags.UpdateAfterBindBit | DescriptorPoolCreateFlags.FreeDescriptorSetBit,
                    MaxSets = 1024,
                    PoolSizeCount = (uint)poolSizes.Length,
                    PPoolSizes = pSizes
                }; 
                _ctx.Vk.CreateDescriptorPool(_ctx.Device, &poolInfo, null, out _descriptorPool); 
            }
            
            InitDenoisePipeline();
            InitTemporalPipeline();
            InitComposePipeline();

            // Allocate Sets
            for (int i = 0; i < 2; i++)
            {
                _rtDescriptorSets[i] = AllocateSet(_rtDescriptorLayout);
                _rtHalfTraceDescriptorSets[i] = AllocateSet(_rtDescriptorLayout);
                _denoiseDescriptorSets[i] = AllocateSet(_denoiseDescriptorLayout);
                _temporalDescriptorSets[i] = AllocateSet(_temporalDescriptorLayout);
            }
        }

        private DescriptorSet AllocateSet(DescriptorSetLayout layout)
        {
            var allocInfo = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _descriptorPool, DescriptorSetCount = 1, PSetLayouts = &layout };
            DescriptorSet set;
            var res = _ctx.Vk.AllocateDescriptorSets(_ctx.Device, &allocInfo, out set);
            if (res != Result.Success) throw new Exception($"Failed to allocate descriptor set: {res}");
            return set;
        }

        private ShaderModule CreateShaderModule(byte[] code) { fixed (byte* pCode = code) { var createInfo = new ShaderModuleCreateInfo { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)code.Length, PCode = (uint*)pCode }; _ctx.Vk.CreateShaderModule(_ctx.Device, &createInfo, null, out var module); return module; } }

        private void InitDenoisePipeline()
        {
            var code = VulkanShaderCompiler.LoadShaderBytes("denoise.comp.spv");
            var module = CreateShaderModule(code);
            var stageInfo = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ComputeBit, Module = module, PName = (byte*)SilkMarshal.StringToPtr("main") };
            
            var bindings = new DescriptorSetLayoutBinding[]
            {
                new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 2, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 3, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 5, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 6, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 7, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 10, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit }
            };

            fixed (DescriptorSetLayoutBinding* pBindings = bindings)
            {
                var layoutInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = (uint)bindings.Length, PBindings = pBindings };
                _ctx.Vk.CreateDescriptorSetLayout(_ctx.Device, &layoutInfo, null, out _denoiseDescriptorLayout);
            }

            var pushRange = new PushConstantRange { StageFlags = ShaderStageFlags.ComputeBit, Offset = 0, Size = (uint)sizeof(DenoiseConstants) };
            var layout = _denoiseDescriptorLayout;
            var pipelineLayoutInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &layout, PushConstantRangeCount = 1, PPushConstantRanges = &pushRange };
            _ctx.Vk.CreatePipelineLayout(_ctx.Device, &pipelineLayoutInfo, null, out _denoisePipelineLayout);

            var pipelineInfo = new ComputePipelineCreateInfo { SType = StructureType.ComputePipelineCreateInfo, Stage = stageInfo, Layout = _denoisePipelineLayout };
            _ctx.Vk.CreateComputePipelines(_ctx.Device, default, 1, &pipelineInfo, null, out _denoisePipeline);
            _ctx.Vk.DestroyShaderModule(_ctx.Device, module, null);
        }

        private void InitTemporalPipeline()
        {
            var code = VulkanShaderCompiler.LoadShaderBytes("temporal_accumulate.comp.spv");
            var module = CreateShaderModule(code);
            var stageInfo = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ComputeBit, Module = module, PName = (byte*)SilkMarshal.StringToPtr("main") };

            var bindings = new DescriptorSetLayoutBinding[]
            {
                new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 2, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 3, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 7, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 8, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 9, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 10, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 11, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit }
            };

            fixed (DescriptorSetLayoutBinding* pBindings = bindings)
            {
                var layoutInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = (uint)bindings.Length, PBindings = pBindings };
                _ctx.Vk.CreateDescriptorSetLayout(_ctx.Device, &layoutInfo, null, out _temporalDescriptorLayout);
            }

            var pushRange = new PushConstantRange { StageFlags = ShaderStageFlags.ComputeBit, Offset = 0, Size = (uint)sizeof(TemporalConstants) };
            var dsLayout = _temporalDescriptorLayout;
            var pipelineLayoutInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &dsLayout, PushConstantRangeCount = 1, PPushConstantRanges = &pushRange };
            _ctx.Vk.CreatePipelineLayout(_ctx.Device, &pipelineLayoutInfo, null, out _temporalPipelineLayout);
            var pipelineInfo = new ComputePipelineCreateInfo { SType = StructureType.ComputePipelineCreateInfo, Stage = stageInfo, Layout = _temporalPipelineLayout };
            _ctx.Vk.CreateComputePipelines(_ctx.Device, default, 1, &pipelineInfo, null, out _temporalPipeline);
            _ctx.Vk.DestroyShaderModule(_ctx.Device, module, null);
        }

        private void InitComposePipeline()
        {
            _composeUsePushDescriptors = _ctx.PushDescriptor != null;

            var code = VulkanShaderCompiler.LoadShaderBytes("hybrid_compose.comp.spv");
            var module = CreateShaderModule(code);
            var stageInfo = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ComputeBit, Module = module, PName = (byte*)SilkMarshal.StringToPtr("main") };

            var bindings = new DescriptorSetLayoutBinding[]
            {
                new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 2, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 3, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit }
            };

            fixed (DescriptorSetLayoutBinding* pBindings = bindings)
            {
                var layoutInfo = new DescriptorSetLayoutCreateInfo
                {
                    SType = StructureType.DescriptorSetLayoutCreateInfo,
                    // VK_DESCRIPTOR_SET_LAYOUT_CREATE_PUSH_DESCRIPTOR_BIT_KHR = 0x00000001
                    Flags = _composeUsePushDescriptors ? (DescriptorSetLayoutCreateFlags)0x00000001 : 0,
                    BindingCount = (uint)bindings.Length,
                    PBindings = pBindings
                };
                _ctx.Vk.CreateDescriptorSetLayout(_ctx.Device, &layoutInfo, null, out _composeDescriptorLayout);
            }

            var pushRange = new PushConstantRange { StageFlags = ShaderStageFlags.ComputeBit, Offset = 0, Size = (uint)sizeof(HybridComposePush) };
            var dsLayout = _composeDescriptorLayout;
            var pipelineLayoutInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &dsLayout, PushConstantRangeCount = 1, PPushConstantRanges = &pushRange };
            _ctx.Vk.CreatePipelineLayout(_ctx.Device, &pipelineLayoutInfo, null, out _composePipelineLayout);
            var pipelineInfo = new ComputePipelineCreateInfo { SType = StructureType.ComputePipelineCreateInfo, Stage = stageInfo, Layout = _composePipelineLayout };
            _ctx.Vk.CreateComputePipelines(_ctx.Device, default, 1, &pipelineInfo, null, out _composePipeline);
            _ctx.Vk.DestroyShaderModule(_ctx.Device, module, null);

            if (_composeUsePushDescriptors)
            {
                EngineDiagnostics.PrintEditor("[Vulkan] Compose pass: using VK_KHR_push_descriptor.");
            }
            else
            {
                for (int i = 0; i < 2; i++)
                {
                    var dsLayoutAlloc = _composeDescriptorLayout;
                    var allocInfo = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _descriptorPool, DescriptorSetCount = 1, PSetLayouts = &dsLayoutAlloc };
                    _ctx.Vk.AllocateDescriptorSets(_ctx.Device, &allocInfo, out _composeDescriptorSets[i]);
                }
            }
        }

        private int WriteComposeDescriptorUpdates(int fIdx, Span<WriteDescriptorSet> writes, Span<DescriptorImageInfo> imageInfos)
        {
            if (_renderColorView.Handle == 0 || _hybridHdrView.Handle == 0)
                return 0;

            // binding 0: rasterColor, binding 1: rasterLinearDepth, binding 2: rayColor, binding 3: finalOutput
            imageInfos[0] = new DescriptorImageInfo { Sampler = _sampler, ImageView = _renderColorView,       ImageLayout = ImageLayout.General };
            imageInfos[1] = new DescriptorImageInfo { Sampler = _sampler, ImageView = _renderLinearDepthView, ImageLayout = ImageLayout.General };
            imageInfos[2] = new DescriptorImageInfo { Sampler = _sampler, ImageView = _rayResultView,         ImageLayout = ImageLayout.General };
            imageInfos[3] = new DescriptorImageInfo {                     ImageView = _hybridHdrView,         ImageLayout = ImageLayout.General };

            writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler };
            writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler };
            writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler };
            writes[3] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstBinding = 3, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage };
            return 4;
        }

        public void UpdateComposeDescriptors(int fIdx)
        {
            // Push descriptors are recorded at dispatch time; no pool-side update needed.
            if (_composeUsePushDescriptors) return;

            var ds = _composeDescriptorSets[fIdx];
            if (ds.Handle == 0) return;

            Span<DescriptorImageInfo> imageInfos = stackalloc DescriptorImageInfo[4];
            Span<WriteDescriptorSet> writes = stackalloc WriteDescriptorSet[4];
            int count = WriteComposeDescriptorUpdates(fIdx, writes, imageInfos);
            if (count == 0) return;

            fixed (DescriptorImageInfo* pImageInfos = imageInfos)
            fixed (WriteDescriptorSet* pWrites = writes)
            {
                for (int i = 0; i < count; i++)
                {
                    pWrites[i].DstSet = ds;
                    pWrites[i].PImageInfo = pImageInfos + i;
                }

                _ctx.Vk.UpdateDescriptorSets(_ctx.Device, (uint)count, pWrites, 0, null);
            }
        }

        /// <summary>
        /// Pushes compose bindings inline into the command buffer (no pool alloc).
        /// Requires <c>VK_KHR_push_descriptor</c> and a layout created with the push flag.
        /// </summary>
        private void PushComposeDescriptors(CommandBuffer cmd)
        {
            var push = _ctx.PushDescriptor;
            if (push == null) return;

            Span<DescriptorImageInfo> imageInfos = stackalloc DescriptorImageInfo[4];
            Span<WriteDescriptorSet> writes = stackalloc WriteDescriptorSet[4];
            int count = WriteComposeDescriptorUpdates(0, writes, imageInfos);
            if (count == 0) return;

            fixed (DescriptorImageInfo* pImageInfos = imageInfos)
            fixed (WriteDescriptorSet* pWrites = writes)
            {
                for (int i = 0; i < count; i++)
                    pWrites[i].PImageInfo = pImageInfos + i;

                push.CmdPushDescriptorSet(
                    cmd,
                    PipelineBindPoint.Compute,
                    _composePipelineLayout,
                    0,
                    (uint)count,
                    pWrites);
            }
        }

        private List<string> _customChitShaders = new List<string>();
        private readonly Dictionary<string, uint> _customChitSbtOffsets = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        private uint _rtShaderGroupCount;
        private readonly object _rtPipelineLock = new();

        private uint ResolveCustomChitSbtOffset(string? spvPath)
        {
            if (string.IsNullOrEmpty(spvPath))
                return 0;
            if (_customChitSbtOffsets.TryGetValue(spvPath, out var offset))
                return offset;
            string resolved = ResourceManager.GetPath(spvPath);
            return _customChitSbtOffsets.TryGetValue(resolved, out offset) ? offset : 0;
        }

        /// Ensures the RT pipeline + SBT exist before recording TraceRays (first Raytraced entity, or after recreate).
        private void EnsureRtPipelineReady()
        {
            if (_rtPipeline.Handle != 0)
                return;
            lock (_rtPipelineLock)
            {
                if (_rtPipeline.Handle != 0)
                    return;
                try
                {
                    RecreateRTPipelineCore();
                }
                catch (Exception ex)
                {
                    EngineDiagnostics.PrintEditor($"[VulkanRTManager] EnsureRtPipelineReady failed (toolPreview={_toolPreview}): {ex.Message}");
                    if (!_toolPreview)
                        throw;
                }
            }
        }

        private void RecreateRTPipeline()
        {
            lock (_rtPipelineLock)
            {
                try
                {
                    RecreateRTPipelineCore();
                }
                catch (Exception ex)
                {
                    EngineDiagnostics.PrintEditor($"[VulkanRTManager] RecreateRTPipeline failed (toolPreview={_toolPreview}): {ex.Message}");
                    if (!_toolPreview)
                        throw;
                }
            }
        }

        /// <summary>
        /// Tool previews share the Vulkan device with SceneView — never call
        /// <see cref="VulkanRTContext.SafeDeviceWaitIdle"/> during pipeline rebuild.
        /// </summary>
        private void WaitForToolPreviewRtIdle()
        {
            try
            {
                var rm = VulkanRasterManager.FindForRt(this);
                rm?.WaitForFrameGpuComplete(0);
                rm?.WaitForFrameGpuComplete(1);
                WaitForPostProcessGpuComplete(0);
                WaitForPostProcessGpuComplete(1);
                for (int i = 0; i < _renderFences.Length; i++)
                {
                    var fence = _renderFences[i];
                    if (fence.Handle != 0)
                        _ctx.Vk.WaitForFences(_ctx.Device, 1, ref fence, true, ulong.MaxValue);
                }
            }
            catch (Exception ex)
            {
                EngineDiagnostics.PrintEditor($"[VulkanRTManager] WaitForToolPreviewRtIdle: {ex.Message}");
            }
        }

        private static bool TryLoadSpirvBytes(string path, out byte[] code)
        {
            code = Array.Empty<byte>();
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return false;

            code = File.ReadAllBytes(path);
            if (code.Length < 4)
                return false;

            return BitConverter.ToUInt32(code, 0) == 0x07230203u;
        }

        private bool WantSerRaygen()
        {
            return TryDescribeSerRaygen(out _);
        }

        /// <summary>Whether SER raygen should be used; <paramref name="reason"/> always filled for logging.</summary>
        private bool TryDescribeSerRaygen(out string reason)
        {
            if (!RtSettings.UseSer)
            {
                reason = "disabled in RtSettings";
                return false;
            }
            if (!_ctx.SupportsInvocationReorder)
            {
                reason = "GPU/driver has no invocation-reorder feature";
                return false;
            }
            if (!IsSerSpirvAvailable())
            {
                reason = "rt_gen_ser.rgen.spv not found";
                return false;
            }
            reason = _ctx.SupportsInvocationReorderNv ? "NV extension" : "EXT extension";
            return true;
        }

        private static bool IsSerSpirvAvailable()
        {
            try
            {
                string path = VulkanShaderCompiler.GetShaderPath("rt_gen_ser.rgen.spv");
                if (File.Exists(path))
                    return true;
                return ResourceManager.EngineFileExists("ShadersVK/rt_gen_ser.rgen.spv");
            }
            catch
            {
                return ResourceManager.EngineFileExists("ShadersVK/rt_gen_ser.rgen.spv");
            }
        }

        private void LogSerRaygenChoice(bool useSer, string reason)
        {
            if (useSer)
                EngineDiagnostics.PrintEditor($"[VulkanRTManager] RT pipeline raygen: SER ({reason})");
            else
                EngineDiagnostics.PrintEditor($"[VulkanRTManager] RT pipeline raygen: baseline ({reason})");
        }

        private void RecreateRTPipelineCore()
        {
            if (_toolPreview)
                WaitForToolPreviewRtIdle();
            else
                _ctx.SafeDeviceWaitIdle();

            if (_rtPipeline.Handle != 0) _ctx.Vk.DestroyPipeline(_ctx.Device, _rtPipeline, null);

            ComputeCustomMaterialLayoutRequirements(out int customTextureBindings, out bool customHasUniform);
            RebuildRtPipelineLayout(customTextureBindings, customHasUniform);

            bool useSer = TryDescribeSerRaygen(out string serReason);
            var rGenCode = VulkanShaderCompiler.LoadShaderBytes(useSer ? "rt_gen_ser.rgen.spv" : "rt_gen.rgen.spv");
            var rMissCode = VulkanShaderCompiler.LoadShaderBytes("rt_miss.rmiss.spv");
            var shadowMissCode = VulkanShaderCompiler.LoadShaderBytes("rt_shadow.rmiss.spv");
            var rChitCode = VulkanShaderCompiler.LoadShaderBytes("rt_chit.rchit.spv");
            var rSkelChitCode = VulkanShaderCompiler.LoadShaderBytes("rt_skel.rchit.spv");
            var rParticleChitCode = VulkanShaderCompiler.LoadShaderBytes("rt_particle.rchit.spv");

            var rGenModule = CreateShaderModule(rGenCode);
            var rMissModule = CreateShaderModule(rMissCode);
            var shadowMissModule = CreateShaderModule(shadowMissCode);
            var rChitModule = CreateShaderModule(rChitCode);
            var rSkelChitModule = CreateShaderModule(rSkelChitCode);
            var rParticleChitModule = CreateShaderModule(rParticleChitCode);

            var stagesList = new List<PipelineShaderStageCreateInfo>
            {
                new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.RaygenBitKhr, Module = rGenModule, PName = (byte*)SilkMarshal.StringToPtr("main") },
                new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.MissBitKhr, Module = rMissModule, PName = (byte*)SilkMarshal.StringToPtr("main") },
                new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.MissBitKhr, Module = shadowMissModule, PName = (byte*)SilkMarshal.StringToPtr("main") },
                new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ClosestHitBitKhr, Module = rChitModule, PName = (byte*)SilkMarshal.StringToPtr("main") },
                new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ClosestHitBitKhr, Module = rSkelChitModule, PName = (byte*)SilkMarshal.StringToPtr("main") },
                new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ClosestHitBitKhr, Module = rParticleChitModule, PName = (byte*)SilkMarshal.StringToPtr("main") }
            };

            var groupsList = new List<RayTracingShaderGroupCreateInfoKHR>
            {
                new RayTracingShaderGroupCreateInfoKHR { SType = StructureType.RayTracingShaderGroupCreateInfoKhr, Type = RayTracingShaderGroupTypeKHR.GeneralKhr, GeneralShader = 0, ClosestHitShader = Vk.ShaderUnusedKhr, AnyHitShader = Vk.ShaderUnusedKhr, IntersectionShader = Vk.ShaderUnusedKhr },
                new RayTracingShaderGroupCreateInfoKHR { SType = StructureType.RayTracingShaderGroupCreateInfoKhr, Type = RayTracingShaderGroupTypeKHR.GeneralKhr, GeneralShader = 1, ClosestHitShader = Vk.ShaderUnusedKhr, AnyHitShader = Vk.ShaderUnusedKhr, IntersectionShader = Vk.ShaderUnusedKhr },
                new RayTracingShaderGroupCreateInfoKHR { SType = StructureType.RayTracingShaderGroupCreateInfoKhr, Type = RayTracingShaderGroupTypeKHR.GeneralKhr, GeneralShader = 2, ClosestHitShader = Vk.ShaderUnusedKhr, AnyHitShader = Vk.ShaderUnusedKhr, IntersectionShader = Vk.ShaderUnusedKhr },
                new RayTracingShaderGroupCreateInfoKHR { SType = StructureType.RayTracingShaderGroupCreateInfoKhr, Type = RayTracingShaderGroupTypeKHR.TrianglesHitGroupKhr, GeneralShader = Vk.ShaderUnusedKhr, ClosestHitShader = 3, AnyHitShader = Vk.ShaderUnusedKhr, IntersectionShader = Vk.ShaderUnusedKhr },
                new RayTracingShaderGroupCreateInfoKHR { SType = StructureType.RayTracingShaderGroupCreateInfoKhr, Type = RayTracingShaderGroupTypeKHR.TrianglesHitGroupKhr, GeneralShader = Vk.ShaderUnusedKhr, ClosestHitShader = 4, AnyHitShader = Vk.ShaderUnusedKhr, IntersectionShader = Vk.ShaderUnusedKhr },
                new RayTracingShaderGroupCreateInfoKHR { SType = StructureType.RayTracingShaderGroupCreateInfoKhr, Type = RayTracingShaderGroupTypeKHR.TrianglesHitGroupKhr, GeneralShader = Vk.ShaderUnusedKhr, ClosestHitShader = 5, AnyHitShader = Vk.ShaderUnusedKhr, IntersectionShader = Vk.ShaderUnusedKhr }
            };

            _customChitSbtOffsets.Clear();
            var customModules = new List<ShaderModule>();
            for (int i = 0; i < _customChitShaders.Count; i++)
            {
                string path = ResourceManager.GetPath(_customChitShaders[i]);
                if (!TryLoadSpirvBytes(path, out var code))
                {
                    EngineDiagnostics.PrintEditor($"[VulkanRTManager] Skipping invalid custom chit SPIR-V: {path}");
                    continue;
                }

                var mod = CreateShaderModule(code);
                customModules.Add(mod);

                uint stageIndex = (uint)stagesList.Count;
                stagesList.Add(new PipelineShaderStageCreateInfo
                {
                    SType = StructureType.PipelineShaderStageCreateInfo,
                    Stage = ShaderStageFlags.ClosestHitBitKhr,
                    Module = mod,
                    PName = (byte*)SilkMarshal.StringToPtr("main")
                });

                // Hit-group region offsets: 0=default chit, 1=skeletal chit, 2=particle billboards, 3+=custom chits.
                _customChitSbtOffsets[path] = (uint)(3 + _customChitSbtOffsets.Count);

                groupsList.Add(new RayTracingShaderGroupCreateInfoKHR
                {
                    SType = StructureType.RayTracingShaderGroupCreateInfoKhr,
                    Type = RayTracingShaderGroupTypeKHR.TrianglesHitGroupKhr,
                    GeneralShader = Vk.ShaderUnusedKhr,
                    ClosestHitShader = stageIndex,
                    AnyHitShader = Vk.ShaderUnusedKhr,
                    IntersectionShader = Vk.ShaderUnusedKhr
                });
            }

            var stages = stagesList.ToArray();
            var groups = groupsList.ToArray();
            _rtShaderGroupCount = (uint)groups.Length;

            fixed (PipelineShaderStageCreateInfo* pStages = stages)
            fixed (RayTracingShaderGroupCreateInfoKHR* pGroups = groups)
            {
                if (_pipelineLayout.Handle == 0)
                    throw new InvalidOperationException("RT pipeline layout is not initialized.");

                var rtPipelineInfo = new RayTracingPipelineCreateInfoKHR { SType = StructureType.RayTracingPipelineCreateInfoKhr, StageCount = (uint)stages.Length, PStages = pStages, GroupCount = (uint)groups.Length, PGroups = pGroups, MaxPipelineRayRecursionDepth = 3, Layout = _pipelineLayout };
                var res = _ctx.RTPipeline.CreateRayTracingPipelines(_ctx.Device, default, default, 1, &rtPipelineInfo, null, out _rtPipeline);
                if (res != Result.Success)
                    throw new Exception($"Failed to create RT pipeline (stages={stages.Length}, groups={groups.Length}, toolPreview={_toolPreview}): {res}");
                if (_rtPipeline.Handle == 0) throw new Exception("CreateRayTracingPipelines returned a null pipeline handle.");
            }

            _ctx.Vk.DestroyShaderModule(_ctx.Device, rGenModule, null);
            _ctx.Vk.DestroyShaderModule(_ctx.Device, rMissModule, null);
            _ctx.Vk.DestroyShaderModule(_ctx.Device, shadowMissModule, null);
            _ctx.Vk.DestroyShaderModule(_ctx.Device, rChitModule, null);
            _ctx.Vk.DestroyShaderModule(_ctx.Device, rSkelChitModule, null);
            _ctx.Vk.DestroyShaderModule(_ctx.Device, rParticleChitModule, null);
            foreach (var mod in customModules)
            {
                _ctx.Vk.DestroyShaderModule(_ctx.Device, mod, null);
            }

            foreach (var s in stages) SilkMarshal.Free((IntPtr)s.PName);
            _rtPipelineUsesSer = useSer;
            LogSerRaygenChoice(useSer, serReason);
            BuildSBT();
        }

        private void CollectCustomChitPathsRecursive(GameObject node, List<string> customPaths)
        {
            if (node is GraphNode gn)
            {
                if (!gn.IsActive) return;
                if (gn.RenderKind == RenderKind.Raytraced)
                {
                    foreach (var comp in gn.Components)
                    {
                        if (!comp.IsEnabled) continue;
                        // For Raytraced nodes, prefer RaytracedMaterial; fall back to Material
                        // so materials assigned via SetMaterial() are also registered in the RT pipeline.
                        Material? mat = comp is StaticMeshComponent smc
                            ? (smc.RaytracedMaterial ?? smc.Material)
                            : comp is SkeletalMeshComponent skmc
                                ? (skmc.RaytracedMaterial ?? skmc.Material)
                                : null;
                        if (mat is UserMaterial userMat && !string.IsNullOrEmpty(userMat.VulkanChitSpvPath))
                        {
                            if (!customPaths.Contains(userMat.VulkanChitSpvPath))
                                customPaths.Add(userMat.VulkanChitSpvPath);
                        }
                    }
                }
                foreach (var child in gn.Children)
                {
                    CollectCustomChitPathsRecursive(child, customPaths);
                }
            }
        }

        private void BuildSBT()
        {
            var props = new PhysicalDeviceRayTracingPipelinePropertiesKHR { SType = StructureType.PhysicalDeviceRayTracingPipelinePropertiesKhr };
            var devProps = new PhysicalDeviceProperties2 { SType = StructureType.PhysicalDeviceProperties2, PNext = &props };
            _ctx.Vk.GetPhysicalDeviceProperties2(_ctx.PhysicalDevice, &devProps);
            uint handleSize = props.ShaderGroupHandleSize; uint handleAlignment = props.ShaderGroupBaseAlignment; 
            uint groupCount = _rtShaderGroupCount > 0 ? _rtShaderGroupCount : 5u;
            uint alignedSize = (handleSize + handleAlignment - 1) & ~(handleAlignment - 1); ulong sbtSize = (ulong)alignedSize * groupCount;
            _sbtBuffer?.Dispose(); _sbtBuffer = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, sbtSize, BufferUsageFlags.ShaderBindingTableBitKhr | BufferUsageFlags.ShaderDeviceAddressBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            byte[] handles = new byte[handleSize * groupCount]; fixed (byte* pHandles = handles) { _ctx.RTPipeline.GetRayTracingShaderGroupHandles(_ctx.Device, _rtPipeline, 0, groupCount, (nuint)handles.Length, pHandles); }
            byte[] alignedHandles = new byte[sbtSize]; for (int i = 0; i < (int)groupCount; i++) { Array.Copy(handles, i * (int)handleSize, alignedHandles, i * (int)alignedSize, (int)handleSize); }
            fixed (void* pAH = alignedHandles) _sbtBuffer.CopyFrom(pAH, sbtSize);
            ulong baseAddr = _sbtBuffer.GetDeviceAddress();
            _raygenRegion = new StridedDeviceAddressRegionKHR { DeviceAddress = baseAddr, Stride = alignedSize, Size = alignedSize };
            _missRegion = new StridedDeviceAddressRegionKHR { DeviceAddress = baseAddr + alignedSize, Stride = alignedSize, Size = alignedSize * 2 };
            _hitRegion = new StridedDeviceAddressRegionKHR { DeviceAddress = baseAddr + alignedSize * 3, Stride = alignedSize, Size = alignedSize * (groupCount - 3) };
        }

        public bool UpdateDescriptors(int frameIdx = -1)
        {
            int fIdx = frameIdx < 0 ? GameRenderer.FrameIndex : frameIdx;
            lock (_descriptorLock)
            {
                var tlas = _asManager.GetTLAS(fIdx);
                if (!_descriptorsDirty[fIdx] && _textureDescriptorSet.Handle != 0 && tlas.Handle == _lastTlasHandles[fIdx]) return false;
                
                UpdateRTDescriptors(fIdx);
                UpdateTextureDescriptors();
                UpdateDenoiseDescriptors(fIdx);
                UpdateTemporalDescriptors(fIdx);
                UpdateComposeDescriptors(fIdx);
                _lastTlasHandles[fIdx] = tlas.Handle;
                _descriptorsDirty[fIdx] = false;
                return true;
            }
        }

        public void UpdateRTDescriptors(int fIdx)
        {
            UpdateRTDescriptorsForSet(fIdx, _rtDescriptorSets[fIdx], scaledTraceOutputs: false);
            // Keep scaled TraceRays set in sync (same TLAS / env / history; scaled storage outs).
            if (_rtScaleLitView.Handle != 0 && _rtScaleNormalView.Handle != 0 && _rtScaleAlbedoView.Handle != 0)
                UpdateRTDescriptorsForSet(fIdx, _rtHalfTraceDescriptorSets[fIdx], scaledTraceOutputs: true);
        }

        private void UpdateRTDescriptorsForSet(int fIdx, DescriptorSet ds, bool scaledTraceOutputs)
        {
            if (ds.Handle == 0) return;
            if (_rayResultView.Handle == 0) return; // Safety check

            ImageView resultView = scaledTraceOutputs ? _rtScaleLitView : _rayResultView;
            ImageView normalView = scaledTraceOutputs ? _rtScaleNormalView : _renderNormalView;
            ImageView albedoView = scaledTraceOutputs ? _rtScaleAlbedoView : _renderAlbedoView;
            if (resultView.Handle == 0 || normalView.Handle == 0 || albedoView.Handle == 0)
                return;

            var tlas = _asManager.GetTLAS(fIdx);

            var storageImageInfo = new DescriptorImageInfo { ImageView = resultView, ImageLayout = ImageLayout.General };
            // Binding 2 is an unused sampler2D. A depth view here faults some drivers at TraceRays with no validation error.
            var depthInfo = new DescriptorImageInfo { Sampler = _sampler, ImageView = _dummy2DView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            var normalStorageInfo = new DescriptorImageInfo { ImageView = normalView, ImageLayout = ImageLayout.General };
            var denoiseInfo = new DescriptorImageInfo { ImageView = _denoiseImageView, ImageLayout = ImageLayout.General };
            var albedoInfo = new DescriptorImageInfo { ImageView = albedoView, ImageLayout = ImageLayout.General };
            var historyInfo = new DescriptorImageInfo { ImageView = _historyImageView, ImageLayout = ImageLayout.General };
            var historyNormalInfo = new DescriptorImageInfo { ImageView = _historyNormalView, ImageLayout = ImageLayout.General };
            var historyVarInfo = new DescriptorImageInfo { ImageLayout = ImageLayout.General, ImageView = _historyVarianceView };

            var writes = new List<WriteDescriptorSet>();
            
            writes.Add(new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &storageImageInfo });
            writes.Add(new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &depthInfo });
            writes.Add(new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 3, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &normalStorageInfo });
            
            // Texture array Binding 4 removed (moved to UpdateTextureDescriptors)
                
            writes.Add(new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 5, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &denoiseInfo });
            writes.Add(new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 6, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &normalStorageInfo });
            writes.Add(new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 7, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &albedoInfo });
            writes.Add(new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 8, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &historyInfo });
            writes.Add(new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 9, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &historyNormalInfo });
            writes.Add(new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 10, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &historyVarInfo });
            writes.Add(new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 11, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &albedoInfo });
            
            // Prefer the live EnvironmentMap view. Cached EnvMapView can outlive IBL dispose
            // on scene reload (non-zero handle that is no longer a valid VkImageView).
            // Bind the cube when IBL (EnvIntensity) or CubeMap-sky reflection misses need it.
            ImageView envView = _dummyCubeView;
            bool needEnvCube = RtSettings.EnvIntensity > 0f
                || (RtSettings.EnableSkyboxReflections && GameRenderer.UsesCubeMapSky);
            if (needEnvCube)
            {
                var envTex = GameRenderer.EnvironmentMap?.VulkanTexture;
                if (envTex != null && envTex.IsCube && envTex.ImageView.Handle != 0)
                    envView = envTex.ImageView;
            }
            if (_envMapView.Handle != envView.Handle)
                EnvMapView = envView;
            var envInfo = new DescriptorImageInfo { Sampler = _sampler, ImageView = envView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            writes.Add(new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 12, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &envInfo });

            if (tlas.Handle != 0)
            {
                var asHandles = stackalloc AccelerationStructureKHR[1] { tlas };
                var asWriteInfo = new WriteDescriptorSetAccelerationStructureKHR { SType = StructureType.WriteDescriptorSetAccelerationStructureKhr, AccelerationStructureCount = 1, PAccelerationStructures = asHandles };
                var asWrite = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.AccelerationStructureKhr, PNext = &asWriteInfo };
                writes.Add(asWrite);
            }

            var writeArray = writes.ToArray();
            fixed (WriteDescriptorSet* pWrites = writeArray) { _ctx.Vk.UpdateDescriptorSets(_ctx.Device, (uint)writeArray.Length, pWrites, 0, null); }
        }

        public void UpdateTextureDescriptors()
        {
            if (_textureDescriptorSet.Handle == 0)
            {
                var layout = _textureDescriptorLayout;
                var allocInfo = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _descriptorPool, DescriptorSetCount = 1, PSetLayouts = &layout };
                _ctx.Vk.AllocateDescriptorSets(_ctx.Device, &allocInfo, out _textureDescriptorSet);
            }

            var textureInfos = new DescriptorImageInfo[MAX_TEXTURES];
            lock (_textureLock)
            {
                for (int i = 0; i < MAX_TEXTURES; i++)
                {
                    ImageView view = _dummy2DView;
                    ImageLayout layout = ImageLayout.ShaderReadOnlyOptimal;
                    if (i < _vulkanTextures.Count)
                    {
                        var res = _vulkanTextures[i];
                        if (res.ImageView.Handle != 0)
                        {
                            view = res.ImageView;
                            layout = res.PreferredLayout;
                        }
                    }
                    textureInfos[i] = new DescriptorImageInfo { Sampler = _sampler, ImageView = view, ImageLayout = layout };
                }
            }

            fixed (DescriptorImageInfo* pTextures = textureInfos)
            {
                var write = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _textureDescriptorSet, DstBinding = 0, DescriptorCount = MAX_TEXTURES, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = pTextures };
                _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 1, &write, 0, null);
            }
        }

        public void UpdateDenoiseDescriptors(int fIdx)
        {
            var ds = _denoiseDescriptorSets[fIdx];
            if (ds.Handle == 0) return;
            if (_rayResultView.Handle == 0 || _denoiseImageView.Handle == 0) return;

            var storageImageInfo = new DescriptorImageInfo { ImageView = _rayResultView, ImageLayout = ImageLayout.General };
            // Binding 2 is an unused sampler2D. A depth view here faults some drivers at TraceRays with no validation error.
            var depthInfo = new DescriptorImageInfo { Sampler = _sampler, ImageView = _dummy2DView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            var normalStorageInfo = new DescriptorImageInfo { ImageView = _renderNormalView, ImageLayout = ImageLayout.General };
            var denoiseOutputInfo = new DescriptorImageInfo { ImageView = _denoiseImageView, ImageLayout = ImageLayout.General };
            var albedoInfo = new DescriptorImageInfo { ImageView = _renderAlbedoView, ImageLayout = ImageLayout.General };
            var historyVarInfo = new DescriptorImageInfo { ImageLayout = ImageLayout.General, ImageView = _renderVarianceView };

            var writes = stackalloc WriteDescriptorSet[7];
            writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &storageImageInfo };
            writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &depthInfo };
            writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 3, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &normalStorageInfo };
            writes[3] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 5, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &denoiseOutputInfo };
            writes[4] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 6, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &normalStorageInfo };
            writes[5] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 7, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &albedoInfo };
            writes[6] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 10, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &historyVarInfo };

            _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 7, writes, 0, null);
        }

        public void UpdateTemporalDescriptors(int fIdx)
        {
            var ds = _temporalDescriptorSets[fIdx];
            if (ds.Handle == 0) return;
            if (_rayResultView.Handle == 0 || _historyImageView.Handle == 0) return;

            var storageImageInfo = new DescriptorImageInfo { ImageView = _rayResultView, ImageLayout = ImageLayout.General };
            // Binding 2 is an unused sampler2D. A depth view here faults some drivers at TraceRays with no validation error.
            var depthInfo = new DescriptorImageInfo { Sampler = _sampler, ImageView = _dummy2DView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            var normalStorageInfo = new DescriptorImageInfo { ImageView = _renderNormalView, ImageLayout = ImageLayout.General };
            var albedoInfo = new DescriptorImageInfo { ImageView = _renderAlbedoView, ImageLayout = ImageLayout.General };
            var historyInfo = new DescriptorImageInfo { ImageView = _historyImageView, ImageLayout = ImageLayout.General };
            var historyNormalInfo = new DescriptorImageInfo { ImageView = _historyNormalView, ImageLayout = ImageLayout.General };
            var historyVarInfo = new DescriptorImageInfo { ImageLayout = ImageLayout.General, ImageView = _historyVarianceView };
            var renderVarInfo = new DescriptorImageInfo { ImageLayout = ImageLayout.General, ImageView = _renderVarianceView };

            var writes = stackalloc WriteDescriptorSet[8];
            writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &storageImageInfo };
            writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &depthInfo };
            writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 3, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &normalStorageInfo };
            writes[3] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 7, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &albedoInfo };
            writes[4] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 8, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &historyInfo };
            writes[5] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 9, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &historyNormalInfo };
            writes[6] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 10, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &historyVarInfo };
            writes[7] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 11, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &renderVarInfo };

            _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 8, writes, 0, null);
        }
    



        private void CreateDenoiseImage()
        {
            var info = new ImageCreateInfo { SType = StructureType.ImageCreateInfo, ImageType = ImageType.Type2D, Format = Format.R16G16B16A16Sfloat, Extent = new Extent3D((uint)_renderWidth, (uint)_renderHeight, 1), MipLevels = 1, ArrayLayers = 1, Samples = SampleCountFlags.Count1Bit, Tiling = ImageTiling.Optimal, Usage = ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit, SharingMode = SharingMode.Exclusive, InitialLayout = ImageLayout.Undefined };
            _ctx.Vk.CreateImage(_ctx.Device, &info, null, out _denoiseImage);
            MemoryRequirements reqs; _ctx.Vk.GetImageMemoryRequirements(_ctx.Device, _denoiseImage, out reqs);
            var allocInfo = new MemoryAllocateInfo { SType = StructureType.MemoryAllocateInfo, AllocationSize = reqs.Size, MemoryTypeIndex = FindMemoryType(reqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit) };
            _ctx.Vk.AllocateMemory(_ctx.Device, &allocInfo, null, out _denoiseMemory);
            _ctx.Vk.BindImageMemory(_ctx.Device, _denoiseImage, _denoiseMemory, 0);
            try { ResourceLoadTrace.NoteGpuResource($"rt.Denoise {_renderWidth}x{_renderHeight}", (long)reqs.Size); } catch { }
            var viewInfo = new ImageViewCreateInfo { SType = StructureType.ImageViewCreateInfo, Image = _denoiseImage, ViewType = ImageViewType.Type2D, Format = Format.R16G16B16A16Sfloat, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1) };
            _ctx.Vk.CreateImageView(_ctx.Device, &viewInfo, null, out _denoiseImageView);
            ExecuteOneTimeCommands(cmd => { var barrier = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.Undefined, NewLayout = ImageLayout.General, Image = _denoiseImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit }; VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &barrier); });
        }

        private void CreateHistoryImage()
        {
            var info = new ImageCreateInfo { SType = StructureType.ImageCreateInfo, ImageType = ImageType.Type2D, Format = Format.R16G16B16A16Sfloat, Extent = new Extent3D((uint)_renderWidth, (uint)_renderHeight, 1), MipLevels = 1, ArrayLayers = 1, Samples = SampleCountFlags.Count1Bit, Tiling = ImageTiling.Optimal, Usage = ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit, SharingMode = SharingMode.Exclusive, InitialLayout = ImageLayout.Undefined };
            _ctx.Vk.CreateImage(_ctx.Device, &info, null, out _historyImage);
            MemoryRequirements reqs; _ctx.Vk.GetImageMemoryRequirements(_ctx.Device, _historyImage, out reqs);
            var allocInfo = new MemoryAllocateInfo { SType = StructureType.MemoryAllocateInfo, AllocationSize = reqs.Size, MemoryTypeIndex = FindMemoryType(reqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit) };
            _ctx.Vk.AllocateMemory(_ctx.Device, &allocInfo, null, out _historyMemory);
            _ctx.Vk.BindImageMemory(_ctx.Device, _historyImage, _historyMemory, 0);
            try { ResourceLoadTrace.NoteGpuResource($"rt.History {_renderWidth}x{_renderHeight}", (long)reqs.Size); } catch { }
            var viewInfo = new ImageViewCreateInfo { SType = StructureType.ImageViewCreateInfo, Image = _historyImage, ViewType = ImageViewType.Type2D, Format = Format.R16G16B16A16Sfloat, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1) };
            _ctx.Vk.CreateImageView(_ctx.Device, &viewInfo, null, out _historyImageView);
            ExecuteOneTimeCommands(cmd => { var barrier = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.Undefined, NewLayout = ImageLayout.General, Image = _historyImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit }; VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &barrier); });
            _rtHistoryValid = false;
            RequestRtQualitySettle();
        }

        private void CreateHistoryNormalImage()
        {
            var info = new ImageCreateInfo { SType = StructureType.ImageCreateInfo, ImageType = ImageType.Type2D, Format = Format.R16G16B16A16Sfloat, Extent = new Extent3D((uint)_renderWidth, (uint)_renderHeight, 1), MipLevels = 1, ArrayLayers = 1, Samples = SampleCountFlags.Count1Bit, Tiling = ImageTiling.Optimal, Usage = ImageUsageFlags.StorageBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit, SharingMode = SharingMode.Exclusive, InitialLayout = ImageLayout.Undefined };
            _ctx.Vk.CreateImage(_ctx.Device, &info, null, out _historyNormalImage);
            MemoryRequirements reqs; _ctx.Vk.GetImageMemoryRequirements(_ctx.Device, _historyNormalImage, out reqs);
            var allocInfo = new MemoryAllocateInfo { SType = StructureType.MemoryAllocateInfo, AllocationSize = reqs.Size, MemoryTypeIndex = FindMemoryType(reqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit) };
            _ctx.Vk.AllocateMemory(_ctx.Device, &allocInfo, null, out _historyNormalMemory);
            _ctx.Vk.BindImageMemory(_ctx.Device, _historyNormalImage, _historyNormalMemory, 0);
            try { ResourceLoadTrace.NoteGpuResource($"rt.HistoryNormal {_renderWidth}x{_renderHeight}", (long)reqs.Size); } catch { }
            var viewInfo = new ImageViewCreateInfo { SType = StructureType.ImageViewCreateInfo, Image = _historyNormalImage, ViewType = ImageViewType.Type2D, Format = Format.R16G16B16A16Sfloat, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1) };
            _ctx.Vk.CreateImageView(_ctx.Device, &viewInfo, null, out _historyNormalView);
            ExecuteOneTimeCommands(cmd => { var barrier = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.Undefined, NewLayout = ImageLayout.General, Image = _historyNormalImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit }; VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &barrier); });
        }

        private void CreateHistoryVarianceImage()
        {
            var info = new ImageCreateInfo { SType = StructureType.ImageCreateInfo, ImageType = ImageType.Type2D, Format = Format.R16G16B16A16Sfloat, Extent = new Extent3D((uint)_renderWidth, (uint)_renderHeight, 1), MipLevels = 1, ArrayLayers = 1, Samples = SampleCountFlags.Count1Bit, Tiling = ImageTiling.Optimal, Usage = ImageUsageFlags.StorageBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit, SharingMode = SharingMode.Exclusive, InitialLayout = ImageLayout.Undefined };
            _ctx.Vk.CreateImage(_ctx.Device, &info, null, out _historyVarianceImage);
            MemoryRequirements reqs; _ctx.Vk.GetImageMemoryRequirements(_ctx.Device, _historyVarianceImage, out reqs);
            var allocInfo = new MemoryAllocateInfo { SType = StructureType.MemoryAllocateInfo, AllocationSize = reqs.Size, MemoryTypeIndex = FindMemoryType(reqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit) };
            _ctx.Vk.AllocateMemory(_ctx.Device, &allocInfo, null, out _historyVarianceMemory);
            _ctx.Vk.BindImageMemory(_ctx.Device, _historyVarianceImage, _historyVarianceMemory, 0);
            try { ResourceLoadTrace.NoteGpuResource($"rt.HistoryVariance {_renderWidth}x{_renderHeight}", (long)reqs.Size); } catch { }
            var viewInfo = new ImageViewCreateInfo { SType = StructureType.ImageViewCreateInfo, Image = _historyVarianceImage, ViewType = ImageViewType.Type2D, Format = Format.R16G16B16A16Sfloat, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1) };
            _ctx.Vk.CreateImageView(_ctx.Device, &viewInfo, null, out _historyVarianceView);
            ExecuteOneTimeCommands(cmd => { var barrier = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.Undefined, NewLayout = ImageLayout.General, Image = _historyVarianceImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit }; VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &barrier); });
        }

        private void CreateRenderVarianceImage()
        {
            var info = new ImageCreateInfo { SType = StructureType.ImageCreateInfo, ImageType = ImageType.Type2D, Format = Format.R16G16B16A16Sfloat, Extent = new Extent3D((uint)_renderWidth, (uint)_renderHeight, 1), MipLevels = 1, ArrayLayers = 1, Samples = SampleCountFlags.Count1Bit, Tiling = ImageTiling.Optimal, Usage = ImageUsageFlags.StorageBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit, SharingMode = SharingMode.Exclusive, InitialLayout = ImageLayout.Undefined };
            _ctx.Vk.CreateImage(_ctx.Device, &info, null, out _renderVarianceImage);
            MemoryRequirements reqs; _ctx.Vk.GetImageMemoryRequirements(_ctx.Device, _renderVarianceImage, out reqs);
            var allocInfo = new MemoryAllocateInfo { SType = StructureType.MemoryAllocateInfo, AllocationSize = reqs.Size, MemoryTypeIndex = FindMemoryType(reqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit) };
            _ctx.Vk.AllocateMemory(_ctx.Device, &allocInfo, null, out _renderVarianceMemory);
            _ctx.Vk.BindImageMemory(_ctx.Device, _renderVarianceImage, _renderVarianceMemory, 0);
            try { ResourceLoadTrace.NoteGpuResource($"rt.RenderVariance {_renderWidth}x{_renderHeight}", (long)reqs.Size); } catch { }
            var viewInfo = new ImageViewCreateInfo { SType = StructureType.ImageViewCreateInfo, Image = _renderVarianceImage, ViewType = ImageViewType.Type2D, Format = Format.R16G16B16A16Sfloat, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1) };
            _ctx.Vk.CreateImageView(_ctx.Device, &viewInfo, null, out _renderVarianceView);
            ExecuteOneTimeCommands(cmd => { var barrier = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.Undefined, NewLayout = ImageLayout.General, Image = _renderVarianceImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit }; VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &barrier); });
        }

        private (Image image, DeviceMemory memory, ulong size) CreateInternalImage(
            uint width, uint height, Format format, ImageUsageFlags usage,
            SampleCountFlags samples = SampleCountFlags.Count1Bit)
        {
            bool isConcurrent = _ctx.QueueFamilyIndex != _ctx.ComputeQueueFamilyIndex;
            uint* queueFamilyIndices = stackalloc uint[2];
            if (isConcurrent)
            {
                queueFamilyIndices[0] = _ctx.QueueFamilyIndex;
                queueFamilyIndices[1] = _ctx.ComputeQueueFamilyIndex;
            }

            var imageInfo = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                ImageType = ImageType.Type2D,
                Format = format,
                Extent = new Extent3D(width, height, 1),
                MipLevels = 1,
                ArrayLayers = 1,
                Samples = samples,
                Tiling = ImageTiling.Optimal,
                Usage = usage,
                SharingMode = isConcurrent ? SharingMode.Concurrent : SharingMode.Exclusive,
                QueueFamilyIndexCount = isConcurrent ? 2u : 0u,
                PQueueFamilyIndices = isConcurrent ? queueFamilyIndices : null,
                InitialLayout = ImageLayout.Undefined
            };

            if (_ctx.Vk.CreateImage(_ctx.Device, &imageInfo, null, out var image) != Result.Success)
                throw new Exception("Failed to create Vulkan image.");

            MemoryRequirements memReqs;
            _ctx.Vk.GetImageMemoryRequirements(_ctx.Device, image, out memReqs);

            var allocInfo = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                AllocationSize = memReqs.Size,
                MemoryTypeIndex = FindMemoryType(memReqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
            };

            if (_ctx.Vk.AllocateMemory(_ctx.Device, &allocInfo, null, out var memory) != Result.Success)
                throw new Exception("Failed to allocate Vulkan memory.");

            _ctx.Vk.BindImageMemory(_ctx.Device, image, memory, 0);

            try
            {
                ResourceLoadTrace.NoteGpuResource(
                    $"rt.Image {width}x{height} {format}",
                    (long)memReqs.Size,
                    samples == SampleCountFlags.Count1Bit ? null : $"samples={samples}");
            }
            catch { /* ignore */ }

            return (image, memory, memReqs.Size);
        }

        private (Image image, DeviceMemory memory, ulong size) CreateInternalMipImage(uint width, uint height, uint mipLevels, Format format, ImageUsageFlags usage)
        {
            bool isConcurrent = _ctx.QueueFamilyIndex != _ctx.ComputeQueueFamilyIndex;
            uint* queueFamilyIndices = stackalloc uint[2];
            if (isConcurrent)
            {
                queueFamilyIndices[0] = _ctx.QueueFamilyIndex;
                queueFamilyIndices[1] = _ctx.ComputeQueueFamilyIndex;
            }

            var imageInfo = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                ImageType = ImageType.Type2D,
                Format = format,
                Extent = new Extent3D(width, height, 1),
                MipLevels = mipLevels,
                ArrayLayers = 1,
                Samples = SampleCountFlags.Count1Bit,
                Tiling = ImageTiling.Optimal,
                Usage = usage,
                SharingMode = isConcurrent ? SharingMode.Concurrent : SharingMode.Exclusive,
                QueueFamilyIndexCount = isConcurrent ? 2u : 0u,
                PQueueFamilyIndices = isConcurrent ? queueFamilyIndices : null,
                InitialLayout = ImageLayout.Undefined
            };

            if (_ctx.Vk.CreateImage(_ctx.Device, &imageInfo, null, out var image) != Result.Success)
                throw new Exception("Failed to create Vulkan mip image.");

            MemoryRequirements memReqs;
            _ctx.Vk.GetImageMemoryRequirements(_ctx.Device, image, out memReqs);

            var allocInfo = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                AllocationSize = memReqs.Size,
                MemoryTypeIndex = FindMemoryType(memReqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
            };

            if (_ctx.Vk.AllocateMemory(_ctx.Device, &allocInfo, null, out var memory) != Result.Success)
                throw new Exception("Failed to allocate Vulkan memory.");

            _ctx.Vk.BindImageMemory(_ctx.Device, image, memory, 0);

            try
            {
                ResourceLoadTrace.NoteGpuResource(
                    $"rt.MipImage {width}x{height} mips={mipLevels} {format}",
                    (long)memReqs.Size);
            }
            catch { /* ignore */ }

            return (image, memory, memReqs.Size);
        }

        private (Image image, DeviceMemory memory, ulong size) CreateInternalImage3D(uint width, uint height, uint depth, Format format, ImageUsageFlags usage, string? liveName = null)
        {
            bool isConcurrent = _ctx.QueueFamilyIndex != _ctx.ComputeQueueFamilyIndex;
            uint* queueFamilyIndices = stackalloc uint[2];
            if (isConcurrent)
            {
                queueFamilyIndices[0] = _ctx.QueueFamilyIndex;
                queueFamilyIndices[1] = _ctx.ComputeQueueFamilyIndex;
            }

            var imageInfo = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                ImageType = ImageType.Type3D,
                Format = format,
                Extent = new Extent3D(width, height, depth),
                MipLevels = 1,
                ArrayLayers = 1,
                Samples = SampleCountFlags.Count1Bit,
                Tiling = ImageTiling.Optimal,
                Usage = usage,
                SharingMode = isConcurrent ? SharingMode.Concurrent : SharingMode.Exclusive,
                QueueFamilyIndexCount = isConcurrent ? 2u : 0u,
                PQueueFamilyIndices = isConcurrent ? queueFamilyIndices : null,
                InitialLayout = ImageLayout.Undefined
            };

            if (_ctx.Vk.CreateImage(_ctx.Device, &imageInfo, null, out var image) != Result.Success)
                throw new Exception("Failed to create Vulkan 3D image.");

            MemoryRequirements memReqs;
            _ctx.Vk.GetImageMemoryRequirements(_ctx.Device, image, out memReqs);

            var allocInfo = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                AllocationSize = memReqs.Size,
                MemoryTypeIndex = FindMemoryType(memReqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
            };

            if (_ctx.Vk.AllocateMemory(_ctx.Device, &allocInfo, null, out var memory) != Result.Success)
                throw new Exception("Failed to allocate Vulkan memory for 3D image.");

            _ctx.Vk.BindImageMemory(_ctx.Device, image, memory, 0);

            try
            {
                string name = liveName ?? $"rt.Image3D {width}x{height}x{depth} {format}";
                ResourceLoadTrace.NoteGpuResource(name, (long)memReqs.Size, "froxel/volume", replaceLive: liveName != null);
            }
            catch { /* ignore */ }

            return (image, memory, memReqs.Size);
        }

        private ImageView CreateView3D(Image image, Format format)
        {
            var viewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = image,
                ViewType = ImageViewType.Type3D,
                Format = format,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };

            if (_ctx.Vk.CreateImageView(_ctx.Device, &viewInfo, null, out var view) != Result.Success)
                throw new Exception("Failed to create Vulkan 3D image view.");

            return view;
        }

        private void CreateFroxelImage()
        {
            // Full volumes only while volumetric fog is on (~180 MB). When off, keep 1×1×1
            // placeholders so deferred/skybox sampler3D bindings stay valid (upgrading mid-frame
            // used to free views already written into descriptor sets → black Scene View).
            AllocateFroxelImages(GameRenderer.EnableVolumetricFog);
        }

        /// <summary>
        /// Sync froxel residency to <see cref="GameRenderer.EnableVolumetricFog"/>.
        /// Call from the setting toggle or after scene load — not every render frame.
        /// Resize already allocates the correct size via <see cref="CreateFroxelImage"/>.
        /// </summary>
        public void EnsureFroxelsMatchVolumetricSetting()
        {
            bool wantFull = GameRenderer.EnableVolumetricFog;
            if (_froxelImage.Handle != 0 && _froxelsFullSize == wantFull)
            {
                if (!wantFull)
                    return;

                ComputeFroxelDimensions(_renderWidth, _renderHeight, out int wantW, out int wantH);
                int wantD = FroxelDepth;
                if (wantW == _froxelWidth && wantH == _froxelHeight && wantD == _froxelAllocatedDepth)
                    return;
            }

            // Must drain GPU before destroying views that deferred/skybox sets still sample.
            // WaitForRenderTasksUsingRt alone is not enough when called on the render thread
            // (it no-ops for the in-flight task) — wait this RT's frame fences explicitly.
            GameRenderer.WaitForRenderTasksUsingRt(this);
            try
            {
                var rm = VulkanRasterManager.FindForRt(this);
                rm?.WaitForFrameGpuComplete(0);
                rm?.WaitForFrameGpuComplete(1);
                WaitForPostProcessGpuComplete(0);
                WaitForPostProcessGpuComplete(1);
            }
            catch { /* fences may not exist yet */ }

            AllocateFroxelImages(wantFull);
            _descriptorsDirty[0] = true;
            _descriptorsDirty[1] = true;
            RenderTargetEpoch++;
            VulkanRasterManager.NotifyRenderTargetsRecreated(this);
        }

        /// <summary>Queue a froxel size sync for all RTs bound to live raster managers.</summary>
        public static void SyncFroxelsOnAllRtsForVolumetricSetting()
        {
            VulkanRasterManager.SyncFroxelsForVolumetricSetting();
        }

        private void AllocateFroxelImages(bool fullSize)
        {
            DisposeFroxelResources();

            uint w;
            uint h;
            uint d;
            if (fullSize)
            {
                ComputeFroxelDimensions(_renderWidth, _renderHeight, out _froxelWidth, out _froxelHeight);
                w = (uint)_froxelWidth;
                h = (uint)_froxelHeight;
                d = (uint)FroxelDepth;
                _froxelAllocatedDepth = (int)d;
            }
            else
            {
                // Tiny valid Type3D images for sampler3D / storage bindings while fog is off.
                _froxelWidth = 1;
                _froxelHeight = 1;
                _froxelAllocatedDepth = 1;
                w = 1;
                h = 1;
                d = 1;
            }

            var froxelUsage = ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit;

            (_froxelImage, _froxelMemory, _) = CreateInternalImage3D(w, h, d, Format.R16G16B16A16Sfloat, froxelUsage, "froxel.Current");
            _froxelView = CreateView3D(_froxelImage, Format.R16G16B16A16Sfloat);
            ExecuteOneTimeCommands(cmd => { TransitionImageLayout(cmd, _froxelImage, Format.R16G16B16A16Sfloat, ImageLayout.Undefined, ImageLayout.General); });

            (_froxelBlurredImage, _froxelBlurredMemory, _) = CreateInternalImage3D(w, h, d, Format.R16G16B16A16Sfloat, froxelUsage, "froxel.Blurred");
            _froxelBlurredView = CreateView3D(_froxelBlurredImage, Format.R16G16B16A16Sfloat);
            ExecuteOneTimeCommands(cmd => { TransitionImageLayout(cmd, _froxelBlurredImage, Format.R16G16B16A16Sfloat, ImageLayout.Undefined, ImageLayout.ShaderReadOnlyOptimal); });

            (_froxelHistoryImage, _froxelHistoryMemory, _) = CreateInternalImage3D(w, h, d, Format.R16G16B16A16Sfloat, froxelUsage, "froxel.History");
            _froxelHistoryView = CreateView3D(_froxelHistoryImage, Format.R16G16B16A16Sfloat);
            ExecuteOneTimeCommands(cmd => { TransitionImageLayout(cmd, _froxelHistoryImage, Format.R16G16B16A16Sfloat, ImageLayout.Undefined, ImageLayout.ShaderReadOnlyOptimal); });

            _froxelsFullSize = fullSize;
            EngineDiagnostics.PrintEditor(fullSize
                ? $"[VulkanRTManager] FroxelImages {w}x{h}x{d} (volumetric on)"
                : "[VulkanRTManager] FroxelImages 1x1x1 placeholders (volumetric off)");
            // Always keep blue noise — DisposeMainResources frees it on every resize, and
            // UpdateVolumetricIntegrateDescriptorSet writes it every frame. A null ImageView
            // there permanently blacks the viewport after Scene View resize / fullscreen play.
            EnsureVolBlueNoise();
        }

        private void DisposeFroxelResources()
        {
            if (_froxelView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _froxelView, null);
            if (_froxelImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _froxelImage, null);
            if (_froxelMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _froxelMemory, null);
            _froxelView = default; _froxelImage = default; _froxelMemory = default;

            if (_froxelBlurredView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _froxelBlurredView, null);
            if (_froxelBlurredImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _froxelBlurredImage, null);
            if (_froxelBlurredMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _froxelBlurredMemory, null);
            _froxelBlurredView = default; _froxelBlurredImage = default; _froxelBlurredMemory = default;

            if (_froxelHistoryView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _froxelHistoryView, null);
            if (_froxelHistoryImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _froxelHistoryImage, null);
            if (_froxelHistoryMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _froxelHistoryMemory, null);
            _froxelHistoryView = default; _froxelHistoryImage = default; _froxelHistoryMemory = default;

            _froxelsFullSize = false;
            try
            {
                ResourceLoadTrace.ClearGpuResourceLive("froxel.Current");
                ResourceLoadTrace.ClearGpuResourceLive("froxel.Blurred");
                ResourceLoadTrace.ClearGpuResourceLive("froxel.History");
            }
            catch { /* ignore */ }
        }

        private void EnsureVolBlueNoise()
        {
            if (_volBlueNoiseView.Handle != 0) return;

            const int n = VolBlueNoiseSize;
            byte[] data = new byte[n * n];
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    float v = Fract(52.9829189f * Fract(0.06711056f * x + 0.00583715f * y));
                    uint h = (uint)(x * 374761393 + y * 668265263 + 1013904223);
                    h = (h ^ (h >> 13)) * 1274126177u;
                    float h01 = (h & 0xFFFF) / 65535f;
                    v = Fract(v + h01 * 0.37f);
                    data[y * n + x] = (byte)(v * 255f);
                }
            }

            (_volBlueNoiseImage, _volBlueNoiseMemory, _) = CreateInternalImage(
                (uint)n, (uint)n, Format.R8Unorm,
                ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit);
            _volBlueNoiseView = CreateView(_volBlueNoiseImage, Format.R8Unorm);

            ulong size = (ulong)data.Length;
            using var staging = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, size,
                BufferUsageFlags.TransferSrcBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            fixed (byte* p = data)
                staging.CopyFrom(p, size);

            ExecuteOneTimeCommands(cmd =>
            {
                TransitionImageLayout(cmd, _volBlueNoiseImage, Format.R8Unorm, ImageLayout.Undefined, ImageLayout.TransferDstOptimal);
                var region = new BufferImageCopy
                {
                    BufferOffset = 0,
                    BufferRowLength = 0,
                    BufferImageHeight = 0,
                    ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                    ImageOffset = new Offset3D(0, 0, 0),
                    ImageExtent = new Extent3D((uint)n, (uint)n, 1)
                };
                _ctx.Vk.CmdCopyBufferToImage(cmd, staging.Buffer, _volBlueNoiseImage, ImageLayout.TransferDstOptimal, 1, &region);
                TransitionImageLayout(cmd, _volBlueNoiseImage, Format.R8Unorm, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal);
            });
        }

        private static float Fract(float x) => x - MathF.Floor(x);

        private void CreateMainImage()
        {
            (_renderColorImage, _renderColorMemory, _renderColorSize) = CreateInternalImage((uint)_renderWidth, (uint)_renderHeight, Format.R16G16B16A16Sfloat, ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.ColorAttachmentBit);
            EngineDiagnostics.PrintEditor($"[VulkanRTManager] MainColorImage handle: 0x{_renderColorImage.Handle:x}");
            var viewInfo = new ImageViewCreateInfo { SType = StructureType.ImageViewCreateInfo, Image = _renderColorImage, ViewType = ImageViewType.Type2D, Format = Format.R16G16B16A16Sfloat, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1) };
            _ctx.Vk.CreateImageView(_ctx.Device, &viewInfo, null, out _renderColorView);
            ExecuteOneTimeCommands(cmd => { var barrier = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.Undefined, NewLayout = ImageLayout.General, Image = _renderColorImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), DstAccessMask = AccessFlags.ShaderWriteBit }; VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &barrier); });
        }

        private void CreateMainNormalImage()
        {
            (_renderNormalImage, _renderNormalMemory, _renderNormalSize) = CreateInternalImage((uint)_renderWidth, (uint)_renderHeight, Format.R16G16B16A16Sfloat, ImageUsageFlags.StorageBit | ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit);
            EngineDiagnostics.PrintEditor($"[VulkanRTManager] MainNormalImage handle: 0x{_renderNormalImage.Handle:x}");
            var viewInfo = new ImageViewCreateInfo { SType = StructureType.ImageViewCreateInfo, Image = _renderNormalImage, ViewType = ImageViewType.Type2D, Format = Format.R16G16B16A16Sfloat, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1) };
            _ctx.Vk.CreateImageView(_ctx.Device, &viewInfo, null, out _renderNormalView);
            ExecuteOneTimeCommands(cmd => { var barrier = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.Undefined, NewLayout = ImageLayout.General, Image = _renderNormalImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), DstAccessMask = AccessFlags.ShaderWriteBit }; VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &barrier); });
        }

        private void CreateMainAlbedoImage()
        {
            (_renderAlbedoImage, _renderAlbedoMemory, _renderAlbedoSize) = CreateInternalImage((uint)_renderWidth, (uint)_renderHeight, Format.R16G16B16A16Sfloat, ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.ColorAttachmentBit);
            EngineDiagnostics.PrintEditor($"[VulkanRTManager] MainAlbedoImage handle: 0x{_renderAlbedoImage.Handle:x}");
            var viewInfo = new ImageViewCreateInfo { SType = StructureType.ImageViewCreateInfo, Image = _renderAlbedoImage, ViewType = ImageViewType.Type2D, Format = Format.R16G16B16A16Sfloat, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1) };
            _ctx.Vk.CreateImageView(_ctx.Device, &viewInfo, null, out _renderAlbedoView);
            ExecuteOneTimeCommands(cmd => { var barrier = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.Undefined, NewLayout = ImageLayout.General, Image = _renderAlbedoImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), DstAccessMask = AccessFlags.ShaderWriteBit }; VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &barrier); });
        }

        private void CreateGtaoImage()
        {
            uint width = (uint)Math.Max(1, _renderWidth / 2);
            uint height = (uint)Math.Max(1, _renderHeight / 2);
            (_gtaoImage, _gtaoMemory, _) = CreateInternalImage(
                width, height, Format.R16Sfloat,
                ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit);
            _gtaoView = CreateView(_gtaoImage, Format.R16Sfloat);
            ExecuteOneTimeCommands(cmd =>
            {
                TransitionImageLayout(cmd, _gtaoImage, Format.R16Sfloat, ImageLayout.Undefined, ImageLayout.TransferDstOptimal);
                var range = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
                var clear = new ClearColorValue(1f, 0f, 0f, 0f);
                _ctx.Vk.CmdClearColorImage(cmd, _gtaoImage, ImageLayout.TransferDstOptimal, &clear, 1, &range);
                TransitionImageLayout(cmd, _gtaoImage, Format.R16Sfloat, ImageLayout.TransferDstOptimal, ImageLayout.General);
            });
        }

        private void DestroyRtScaleImages()
        {
            void Kill(ref Image img, ref DeviceMemory mem, ref ImageView view)
            {
                if (view.Handle != 0) { _ctx.Vk.DestroyImageView(_ctx.Device, view, null); view = default; }
                if (img.Handle != 0) { _ctx.Vk.DestroyImage(_ctx.Device, img, null); img = default; }
                if (mem.Handle != 0) { _ctx.Vk.FreeMemory(_ctx.Device, mem, null); mem = default; }
            }
            Kill(ref _rtScaleLitImage, ref _rtScaleLitMemory, ref _rtScaleLitView);
            Kill(ref _rtScaleNormalImage, ref _rtScaleNormalMemory, ref _rtScaleNormalView);
            Kill(ref _rtScaleAlbedoImage, ref _rtScaleAlbedoMemory, ref _rtScaleAlbedoView);
            _rtScaleW = 0;
            _rtScaleH = 0;
        }

        /// <summary>
        /// True when TraceRays scale outputs need allocate / destroy / resize.
        /// </summary>
        private bool RtScaleImagesNeedRebuild()
        {
            if (!RtSettings.UseScaledTracing)
                return _rtScaleLitView.Handle != 0;
            RtSettings.GetTraceExtent(_renderWidth, _renderHeight, out int tw, out int th);
            return _rtScaleLitView.Handle == 0 || tw != _rtScaleW || th != _rtScaleH;
        }

        /// <summary>
        /// Drain GPU work that may still sample TraceRays scale images before destroy/recreate.
        /// Call only outside an open RecordRtPass command buffer.
        /// </summary>
        private void WaitGpuBeforeRtScaleRebuild()
        {
            GameRenderer.WaitForRenderTasksUsingRt(this);
            try
            {
                var rm = VulkanRasterManager.FindForRt(this);
                rm?.WaitForFrameGpuComplete(0);
                rm?.WaitForFrameGpuComplete(1);
                if (!_toolPreview)
                {
                    WaitForPostProcessGpuComplete(0);
                    WaitForPostProcessGpuComplete(1);
                }
            }
            catch { /* fences may not exist yet */ }
        }

        /// <summary>
        /// Allocates TraceRays output images at TraceResolutionScale × render size.
        /// Separate from deferred half-res G-buffer (always W/2).
        /// Must not run mid-<see cref="RecordRtPass"/> — destroy/create + one-time submit
        /// during an open CB caused play DeviceLost (Performance / Trace Scale &lt; 1).
        /// Safe from Resize / EnsureResources (after GPU drain).
        /// </summary>
        public void EnsureRtScaleImages(bool gpuAlreadyIdle = false)
        {
            if (!RtScaleImagesNeedRebuild())
                return;

            if (!gpuAlreadyIdle && (_rtScaleLitView.Handle != 0 || RtSettings.UseScaledTracing))
                WaitGpuBeforeRtScaleRebuild();

            if (!RtSettings.UseScaledTracing)
            {
                DestroyRtScaleImages();
                return;
            }

            RtSettings.GetTraceExtent(_renderWidth, _renderHeight, out int tw, out int th);
            DestroyRtScaleImages();
            uint w = (uint)tw, h = (uint)th;
            var usage = ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit
                | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit;
            (_rtScaleLitImage, _rtScaleLitMemory, _) = CreateInternalImage(w, h, Format.R16G16B16A16Sfloat, usage);
            _rtScaleLitView = CreateView(_rtScaleLitImage, Format.R16G16B16A16Sfloat);
            (_rtScaleNormalImage, _rtScaleNormalMemory, _) = CreateInternalImage(w, h, Format.R16G16B16A16Sfloat, usage);
            _rtScaleNormalView = CreateView(_rtScaleNormalImage, Format.R16G16B16A16Sfloat);
            (_rtScaleAlbedoImage, _rtScaleAlbedoMemory, _) = CreateInternalImage(w, h, Format.R16G16B16A16Sfloat, usage);
            _rtScaleAlbedoView = CreateView(_rtScaleAlbedoImage, Format.R16G16B16A16Sfloat);
            _rtScaleW = tw;
            _rtScaleH = th;

            ExecuteOneTimeCommands(cmd =>
            {
                var images = stackalloc Image[3] { _rtScaleLitImage, _rtScaleNormalImage, _rtScaleAlbedoImage };
                for (int i = 0; i < 3; i++)
                {
                    var barrier = new ImageMemoryBarrier
                    {
                        SType = StructureType.ImageMemoryBarrier,
                        OldLayout = ImageLayout.Undefined,
                        NewLayout = ImageLayout.General,
                        Image = images[i],
                        SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                        DstAccessMask = AccessFlags.ShaderWriteBit
                    };
                    VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &barrier);
                }
            });

            // Refresh scaled TraceRays descriptor sets with new views.
            for (int i = 0; i < _rtHalfTraceDescriptorSets.Length; i++)
            {
                if (_rtHalfTraceDescriptorSets[i].Handle != 0)
                    UpdateRTDescriptorsForSet(i, _rtHalfTraceDescriptorSets[i], scaledTraceOutputs: true);
            }
        }

        private void DestroyHalfResImages()
        {
            DestroyRtScaleImages();
            if (_halfLitView.Handle != 0) { _ctx.Vk.DestroyImageView(_ctx.Device, _halfLitView, null); _halfLitView = default; }
            if (_halfLitImage.Handle != 0) { _ctx.Vk.DestroyImage(_ctx.Device, _halfLitImage, null); _halfLitImage = default; }
            if (_halfLitMemory.Handle != 0) { _ctx.Vk.FreeMemory(_ctx.Device, _halfLitMemory, null); _halfLitMemory = default; }

            if (_halfResolveColorView.Handle != 0) { _ctx.Vk.DestroyImageView(_ctx.Device, _halfResolveColorView, null); _halfResolveColorView = default; }
            if (_halfResolveColorImage.Handle != 0) { _ctx.Vk.DestroyImage(_ctx.Device, _halfResolveColorImage, null); _halfResolveColorImage = default; }
            if (_halfResolveColorMemory.Handle != 0) { _ctx.Vk.FreeMemory(_ctx.Device, _halfResolveColorMemory, null); _halfResolveColorMemory = default; }

            if (_halfLinearDepthView.Handle != 0) { _ctx.Vk.DestroyImageView(_ctx.Device, _halfLinearDepthView, null); _halfLinearDepthView = default; }
            if (_halfLinearDepthImage.Handle != 0) { _ctx.Vk.DestroyImage(_ctx.Device, _halfLinearDepthImage, null); _halfLinearDepthImage = default; }
            if (_halfLinearDepthMemory.Handle != 0) { _ctx.Vk.FreeMemory(_ctx.Device, _halfLinearDepthMemory, null); _halfLinearDepthMemory = default; }

            if (_halfVelocityView.Handle != 0) { _ctx.Vk.DestroyImageView(_ctx.Device, _halfVelocityView, null); _halfVelocityView = default; }
            if (_halfVelocityImage.Handle != 0) { _ctx.Vk.DestroyImage(_ctx.Device, _halfVelocityImage, null); _halfVelocityImage = default; }
            if (_halfVelocityMemory.Handle != 0) { _ctx.Vk.FreeMemory(_ctx.Device, _halfVelocityMemory, null); _halfVelocityMemory = default; }

            if (_halfNormalView.Handle != 0) { _ctx.Vk.DestroyImageView(_ctx.Device, _halfNormalView, null); _halfNormalView = default; }
            if (_halfNormalImage.Handle != 0) { _ctx.Vk.DestroyImage(_ctx.Device, _halfNormalImage, null); _halfNormalImage = default; }
            if (_halfNormalMemory.Handle != 0) { _ctx.Vk.FreeMemory(_ctx.Device, _halfNormalMemory, null); _halfNormalMemory = default; }

            if (_halfAlbedoView.Handle != 0) { _ctx.Vk.DestroyImageView(_ctx.Device, _halfAlbedoView, null); _halfAlbedoView = default; }
            if (_halfAlbedoImage.Handle != 0) { _ctx.Vk.DestroyImage(_ctx.Device, _halfAlbedoImage, null); _halfAlbedoImage = default; }
            if (_halfAlbedoMemory.Handle != 0) { _ctx.Vk.FreeMemory(_ctx.Device, _halfAlbedoMemory, null); _halfAlbedoMemory = default; }
        }

        private void CreateHalfResImages()
        {
            DestroyHalfResImages();
            uint hw = (uint)HalfRenderWidth;
            uint hh = (uint)HalfRenderHeight;
            var colorUsage = ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.ColorAttachmentBit;
            var gbufUsage = ImageUsageFlags.StorageBit | ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit;

            (_halfAlbedoImage, _halfAlbedoMemory, _) = CreateInternalImage(hw, hh, Format.R16G16B16A16Sfloat, gbufUsage);
            _halfAlbedoView = CreateView(_halfAlbedoImage, Format.R16G16B16A16Sfloat);
            (_halfNormalImage, _halfNormalMemory, _) = CreateInternalImage(hw, hh, Format.R16G16B16A16Sfloat, gbufUsage);
            _halfNormalView = CreateView(_halfNormalImage, Format.R16G16B16A16Sfloat);
            (_halfVelocityImage, _halfVelocityMemory, _) = CreateInternalImage(hw, hh, Format.R16G16B16A16Sfloat, gbufUsage);
            _halfVelocityView = CreateView(_halfVelocityImage, Format.R16G16B16A16Sfloat);
            (_halfLinearDepthImage, _halfLinearDepthMemory, _) = CreateInternalImage(hw, hh, Format.R32Sfloat, gbufUsage);
            _halfLinearDepthView = CreateView(_halfLinearDepthImage, Format.R32Sfloat);
            (_halfResolveColorImage, _halfResolveColorMemory, _) = CreateInternalImage(hw, hh, Format.R16G16B16A16Sfloat, colorUsage);
            _halfResolveColorView = CreateView(_halfResolveColorImage, Format.R16G16B16A16Sfloat);
            (_halfLitImage, _halfLitMemory, _) = CreateInternalImage(hw, hh, Format.R16G16B16A16Sfloat, colorUsage);
            _halfLitView = CreateView(_halfLitImage, Format.R16G16B16A16Sfloat);

            ExecuteOneTimeCommands(cmd =>
            {
                var images = stackalloc Image[6];
                images[0] = _halfAlbedoImage; images[1] = _halfNormalImage; images[2] = _halfVelocityImage;
                images[3] = _halfLinearDepthImage; images[4] = _halfResolveColorImage; images[5] = _halfLitImage;
                for (int i = 0; i < 6; i++)
                {
                    var barrier = new ImageMemoryBarrier
                    {
                        SType = StructureType.ImageMemoryBarrier,
                        OldLayout = ImageLayout.Undefined,
                        NewLayout = ImageLayout.General,
                        Image = images[i],
                        SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                        DstAccessMask = AccessFlags.ShaderWriteBit | AccessFlags.ColorAttachmentWriteBit
                    };
                    VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &barrier);
                }
            });
        }
        private void CreateMainVisImage()
        {
            (_renderVisImage, _renderVisMemory, _renderVisSize) = CreateInternalImage((uint)_renderWidth, (uint)_renderHeight, Format.R32G32Uint, ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.StorageBit);
            EngineDiagnostics.PrintEditor($"[VulkanRTManager] MainVisImage handle: 0x{_renderVisImage.Handle:x}");
            var viewInfo = new ImageViewCreateInfo { SType = StructureType.ImageViewCreateInfo, Image = _renderVisImage, ViewType = ImageViewType.Type2D, Format = Format.R32G32Uint, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1) };
            _ctx.Vk.CreateImageView(_ctx.Device, &viewInfo, null, out _renderVisView);
            ExecuteOneTimeCommands(cmd => { var barrier = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.Undefined, NewLayout = ImageLayout.General, Image = _renderVisImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), DstAccessMask = AccessFlags.ShaderWriteBit }; VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &barrier); });
        }

        private void DisposeSceneMsaaImages()
        {
            if (_renderVisMsaaView.Handle != 0) { _ctx.Vk.DestroyImageView(_ctx.Device, _renderVisMsaaView, null); _renderVisMsaaView = default; }
            if (_renderVisMsaaImage.Handle != 0) { _ctx.Vk.DestroyImage(_ctx.Device, _renderVisMsaaImage, null); _renderVisMsaaImage = default; }
            if (_renderVisMsaaMemory.Handle != 0) { _ctx.Vk.FreeMemory(_ctx.Device, _renderVisMsaaMemory, null); _renderVisMsaaMemory = default; }
            if (_renderDepthMsaaView.Handle != 0) { _ctx.Vk.DestroyImageView(_ctx.Device, _renderDepthMsaaView, null); _renderDepthMsaaView = default; }
            if (_renderDepthMsaaImage.Handle != 0) { _ctx.Vk.DestroyImage(_ctx.Device, _renderDepthMsaaImage, null); _renderDepthMsaaImage = default; }
            if (_renderDepthMsaaMemory.Handle != 0) { _ctx.Vk.FreeMemory(_ctx.Device, _renderDepthMsaaMemory, null); _renderDepthMsaaMemory = default; }
            _sceneMsaaSamples = 1;
        }

        /// <summary>
        /// Allocates MSAA vis + depth when Scene MSAA &gt; 1×. Safe to call after 1× MainVis/MainDepth exist.
        /// </summary>
        public void EnsureSceneMsaaImages()
        {
            int samples = GameRenderer.SceneMsaaSampleCount;
            if (samples <= 1)
            {
                if (_sceneMsaaSamples > 1)
                    DisposeSceneMsaaImages();
                return;
            }

            if (_sceneMsaaSamples == samples
                && _renderVisMsaaView.Handle != 0
                && _renderDepthMsaaView.Handle != 0)
                return;

            DisposeSceneMsaaImages();
            CreateSceneMsaaImages(samples);
        }

        private void CreateSceneMsaaImages(int samples = -1)
        {
            if (samples < 0)
                samples = GameRenderer.SceneMsaaSampleCount;
            if (samples <= 1)
            {
                _sceneMsaaSamples = 1;
                return;
            }

            var sampleFlags = Virtual3D.Graphics.Vulkan.VulkanConversions.ToVkSampleCount(samples);
            // Sampled for usampler2DMS resolve; TransferSrc for optional SAMPLE_ZERO resolve into 1× vis.
            (_renderVisMsaaImage, _renderVisMsaaMemory, _) = CreateInternalImage(
                (uint)_renderWidth, (uint)_renderHeight, Format.R32G32Uint,
                ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit,
                sampleFlags);
            var visViewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = _renderVisMsaaImage,
                ViewType = ImageViewType.Type2D,
                Format = Format.R32G32Uint,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };
            _ctx.Vk.CreateImageView(_ctx.Device, &visViewInfo, null, out _renderVisMsaaView);

            (_renderDepthMsaaImage, _renderDepthMsaaMemory, _) = CreateInternalImage(
                (uint)_renderWidth, (uint)_renderHeight, Format.D32Sfloat,
                ImageUsageFlags.DepthStencilAttachmentBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit,
                sampleFlags);
            var depthViewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = _renderDepthMsaaImage,
                ViewType = ImageViewType.Type2D,
                Format = Format.D32Sfloat,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, 1)
            };
            _ctx.Vk.CreateImageView(_ctx.Device, &depthViewInfo, null, out _renderDepthMsaaView);

            _sceneMsaaSamples = samples;
            EngineDiagnostics.PrintEditor($"[VulkanRTManager] Scene MSAA {samples}× vis/depth allocated ({_renderWidth}x{_renderHeight}).");
        }

        private void CreateHybridHdrImage()
        {
            if (_hybridHdrView.Handle != 0) { _ctx.Vk.DestroyImageView(_ctx.Device, _hybridHdrView, null); _hybridHdrView = default; }
            if (_hybridHdrImage.Handle != 0) { _ctx.Vk.DestroyImage(_ctx.Device, _hybridHdrImage, null); _hybridHdrImage = default; }
            if (_hybridHdrMemory.Handle != 0) { _ctx.Vk.FreeMemory(_ctx.Device, _hybridHdrMemory, null); _hybridHdrMemory = default; }

            (_hybridHdrImage, _hybridHdrMemory, _) = CreateInternalImage((uint)_renderWidth, (uint)_renderHeight, Format.R16G16B16A16Sfloat, ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.ColorAttachmentBit);
            _hybridHdrView = CreateView(_hybridHdrImage, Format.R16G16B16A16Sfloat);
            ExecuteOneTimeCommands(cmd => { TransitionImageLayout(cmd, _hybridHdrImage, Format.R16G16B16A16Sfloat, ImageLayout.Undefined, ImageLayout.General); });
            CreateParticleOverlayImage();
        }

        private void CreateMainDepthImage()
        {
            (_renderDepthImage, _renderDepthMemory, _renderDepthSize) = CreateInternalImage((uint)_renderWidth, (uint)_renderHeight, Format.D32Sfloat, ImageUsageFlags.DepthStencilAttachmentBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit);
            EngineDiagnostics.PrintEditor($"[VulkanRTManager] MainDepthImage handle: 0x{_renderDepthImage.Handle:x}");
            var viewInfo = new ImageViewCreateInfo { SType = StructureType.ImageViewCreateInfo, Image = _renderDepthImage, ViewType = ImageViewType.Type2D, Format = Format.D32Sfloat, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, 1) };
            _ctx.Vk.CreateImageView(_ctx.Device, &viewInfo, null, out _renderDepthView);
            ExecuteOneTimeCommands(cmd => { var barrier = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.Undefined, NewLayout = ImageLayout.ShaderReadOnlyOptimal, Image = _renderDepthImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, 1), DstAccessMask = AccessFlags.ShaderReadBit }; VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &barrier); });
        }

        private void CreateRayResultImage()
        {
            if (_rayResultView.Handle != 0) { _ctx.Vk.DestroyImageView(_ctx.Device, _rayResultView, null); _rayResultView = default; }
            if (_rayResultImage.Handle != 0) { _ctx.Vk.DestroyImage(_ctx.Device, _rayResultImage, null); _rayResultImage = default; }
            if (_rayResultMemory.Handle != 0) { _ctx.Vk.FreeMemory(_ctx.Device, _rayResultMemory, null); _rayResultMemory = default; }

            (_rayResultImage, _rayResultMemory, _rayResultSize) = CreateInternalImage((uint)_renderWidth, (uint)_renderHeight, Format.R16G16B16A16Sfloat, ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit);
            _rayResultView = CreateView(_rayResultImage, Format.R16G16B16A16Sfloat);
            ExecuteOneTimeCommands(cmd => { TransitionImageLayout(cmd, _rayResultImage, Format.R16G16B16A16Sfloat, ImageLayout.Undefined, ImageLayout.General); });
        }

        private void CreateMainLinearDepthImage()
        {
            if (_renderLinearDepthView.Handle != 0) { _ctx.Vk.DestroyImageView(_ctx.Device, _renderLinearDepthView, null); _renderLinearDepthView = default; }
            if (_renderLinearDepthFullView.Handle != 0) { _ctx.Vk.DestroyImageView(_ctx.Device, _renderLinearDepthFullView, null); _renderLinearDepthFullView = default; }
            if (_renderLinearDepthMipViews != null)
            {
                for (int i = 0; i < _renderLinearDepthMipViews.Length; i++)
                {
                    if (_renderLinearDepthMipViews[i].Handle != 0) { _ctx.Vk.DestroyImageView(_ctx.Device, _renderLinearDepthMipViews[i], null); _renderLinearDepthMipViews[i] = default; }
                }
            }
            if (_renderLinearDepthImage.Handle != 0) { _ctx.Vk.DestroyImage(_ctx.Device, _renderLinearDepthImage, null); _renderLinearDepthImage = default; }
            if (_renderLinearDepthMemory.Handle != 0) { _ctx.Vk.FreeMemory(_ctx.Device, _renderLinearDepthMemory, null); _renderLinearDepthMemory = default; }

            _renderLinearDepthMipLevels = (uint)Math.Floor(Math.Log2(Math.Max(_renderWidth, _renderHeight))) + 1;
            (_renderLinearDepthImage, _renderLinearDepthMemory, _renderLinearDepthSize) = CreateInternalMipImage((uint)_renderWidth, (uint)_renderHeight, _renderLinearDepthMipLevels, Format.R32Sfloat, ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.ColorAttachmentBit);
            EngineDiagnostics.PrintEditor($"[VulkanRTManager] MainLinearDepthImage handle: 0x{_renderLinearDepthImage.Handle:x} (Mips: {_renderLinearDepthMipLevels})");
            var viewInfo = new ImageViewCreateInfo { SType = StructureType.ImageViewCreateInfo, Image = _renderLinearDepthImage, ViewType = ImageViewType.Type2D, Format = Format.R32Sfloat, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1) };
            _ctx.Vk.CreateImageView(_ctx.Device, &viewInfo, null, out _renderLinearDepthView);

            var fullViewInfo = new ImageViewCreateInfo { SType = StructureType.ImageViewCreateInfo, Image = _renderLinearDepthImage, ViewType = ImageViewType.Type2D, Format = Format.R32Sfloat, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, _renderLinearDepthMipLevels, 0, 1) };
            _ctx.Vk.CreateImageView(_ctx.Device, &fullViewInfo, null, out _renderLinearDepthFullView);

            _renderLinearDepthMipViews = new ImageView[_renderLinearDepthMipLevels];
            for (uint i = 0; i < _renderLinearDepthMipLevels; i++)
            {
                var mipViewInfo = new ImageViewCreateInfo { SType = StructureType.ImageViewCreateInfo, Image = _renderLinearDepthImage, ViewType = ImageViewType.Type2D, Format = Format.R32Sfloat, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, i, 1, 0, 1) };
                _ctx.Vk.CreateImageView(_ctx.Device, &mipViewInfo, null, out _renderLinearDepthMipViews[i]);
            }

            ExecuteOneTimeCommands(cmd => { var barrier = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.Undefined, NewLayout = ImageLayout.General, Image = _renderLinearDepthImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, _renderLinearDepthMipLevels, 0, 1), DstAccessMask = AccessFlags.ShaderWriteBit }; VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &barrier); });
        }

        private void CreateMainVelocityImage()
        {
            if (_renderVelocityView.Handle != 0) { _ctx.Vk.DestroyImageView(_ctx.Device, _renderVelocityView, null); _renderVelocityView = default; }
            if (_renderVelocityImage.Handle != 0) { _ctx.Vk.DestroyImage(_ctx.Device, _renderVelocityImage, null); _renderVelocityImage = default; }
            if (_renderVelocityMemory.Handle != 0) { _ctx.Vk.FreeMemory(_ctx.Device, _renderVelocityMemory, null); _renderVelocityMemory = default; }

            (_renderVelocityImage, _renderVelocityMemory, _renderVelocitySize) = CreateInternalImage((uint)_renderWidth, (uint)_renderHeight, Format.R16G16B16A16Sfloat, ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.ColorAttachmentBit);
            EngineDiagnostics.PrintEditor($"[VulkanRTManager] MainVelocityImage handle: 0x{_renderVelocityImage.Handle:x}");
            var viewInfo = new ImageViewCreateInfo { SType = StructureType.ImageViewCreateInfo, Image = _renderVelocityImage, ViewType = ImageViewType.Type2D, Format = Format.R16G16B16A16Sfloat, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1) };
            _ctx.Vk.CreateImageView(_ctx.Device, &viewInfo, null, out _renderVelocityView);
            ExecuteOneTimeCommands(cmd => { var barrier = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.Undefined, NewLayout = ImageLayout.General, Image = _renderVelocityImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), DstAccessMask = AccessFlags.ShaderWriteBit }; VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &barrier); });
        }

        private void CreateVRSImage()
        {
            if (!_ctx.VRSSupported) return;

            uint texelSize = _ctx.VRSTexelSize.Width;
            uint vrsWidth = ((uint)_renderWidth + texelSize - 1) / texelSize;
            uint vrsHeight = ((uint)_renderHeight + texelSize - 1) / texelSize;

            (_vrsImage, _vrsMemory, _) = CreateInternalImage(vrsWidth, vrsHeight, Format.R8Uint, ImageUsageFlags.StorageBit | ImageUsageFlags.FragmentShadingRateAttachmentBitKhr);
            EngineDiagnostics.PrintEditor($"[VulkanRTManager] VRSImage handle: 0x{_vrsImage.Handle:x} ({vrsWidth}x{vrsHeight})");
            var viewInfo = new ImageViewCreateInfo { SType = StructureType.ImageViewCreateInfo, Image = _vrsImage, ViewType = ImageViewType.Type2D, Format = Format.R8Uint, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1) };
            _ctx.Vk.CreateImageView(_ctx.Device, &viewInfo, null, out _vrsView);
            ExecuteOneTimeCommands(cmd => { var barrier = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.Undefined, NewLayout = ImageLayout.General, Image = _vrsImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), DstAccessMask = AccessFlags.ShaderWriteBit | AccessFlags.ShaderReadBit }; VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &barrier); });
        }

        private void CreateMainUpscaleOutputImage()
        {
            DestroyUpscaleOutputImages();
            (_mainUpscaleOutputImage, _mainUpscaleOutputMemory, _mainUpscaleOutputSize) = CreateInternalImage((uint)_width, (uint)_height, Format.R8G8B8A8Unorm, ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.ColorAttachmentBit);
            EngineDiagnostics.PrintEditor($"[VulkanRTManager] MainUpscaleOutputImage handle: 0x{_mainUpscaleOutputImage.Handle:x}");
            var viewInfo = new ImageViewCreateInfo { SType = StructureType.ImageViewCreateInfo, Image = _mainUpscaleOutputImage, ViewType = ImageViewType.Type2D, Format = Format.R8G8B8A8Unorm, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1) };
            _ctx.Vk.CreateImageView(_ctx.Device, &viewInfo, null, out _mainUpscaleOutputView);
            ExecuteOneTimeCommands(cmd => { var barrier = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.Undefined, NewLayout = ImageLayout.General, Image = _mainUpscaleOutputImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), DstAccessMask = AccessFlags.ShaderWriteBit }; VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &barrier); });
            _upscaleOutputTex?.Dispose();
            _upscaleOutputTex = null;
        }

        /// <summary>Allocate display-sized FSR/TSR output. No-op if already present.</summary>
        public void EnsureUpscaleOutput()
        {
            if (_width <= 0 || _height <= 0)
                return;
            if (_mainUpscaleOutputImage.Handle == 0)
                CreateMainUpscaleOutputImage();
        }

        /// <summary>Free upscale target when leaving FSR/TSR (native VRAM path).</summary>
        public void ReleaseUpscaleOutputIfUnused()
        {
            if (_mainUpscaleOutputImage.Handle == 0)
                return;
            DestroyUpscaleOutputImages();
            EngineDiagnostics.PrintEditor("[VulkanRTManager] Released upscale output (native path)");
        }

        private void DestroyUpscaleOutputImages()
        {
            _upscaleOutputTex?.Dispose();
            _upscaleOutputTex = null;
            _colorOutputTex?.Dispose();
            _colorOutputTex = null;
            if (_mainUpscaleOutputView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _mainUpscaleOutputView, null);
            if (_mainUpscaleOutputImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _mainUpscaleOutputImage, null);
            if (_mainUpscaleOutputMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _mainUpscaleOutputMemory, null);
            _mainUpscaleOutputView = default;
            _mainUpscaleOutputImage = default;
            _mainUpscaleOutputMemory = default;
            UpscalePresentWritten = false;
        }

        private void CreateMainSdrColorImage()
        {
            Format presentFormat = HdrDisplay.PresentColorFormat;
            // Render resolution, not display: tone map, selection outline, grid and gizmos all
            // draw here with the render-res viewport. An upscaler lifts it to display size.
            (_mainSdrColorImage, _mainSdrColorMemory, _mainSdrColorSize) = CreateInternalImage((uint)_renderWidth, (uint)_renderHeight, presentFormat, ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.ColorAttachmentBit);
            EngineDiagnostics.PrintEditor($"[VulkanRTManager] MainSdrColorImage handle: 0x{_mainSdrColorImage.Handle:x} format={presentFormat} {_renderWidth}x{_renderHeight}");
            var viewInfo = new ImageViewCreateInfo { SType = StructureType.ImageViewCreateInfo, Image = _mainSdrColorImage, ViewType = ImageViewType.Type2D, Format = presentFormat, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1) };
            _ctx.Vk.CreateImageView(_ctx.Device, &viewInfo, null, out _mainSdrColorView);
            _mainSdrPresentFormat = presentFormat;
            _sdrOutputTex?.Dispose();
            _sdrOutputTex = null;
            ExecuteOneTimeCommands(cmd => { var barrier = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.Undefined, NewLayout = ImageLayout.General, Image = _mainSdrColorImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), DstAccessMask = AccessFlags.ShaderWriteBit }; VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &barrier); });
        }

        private void RenderHybridParticleOverlay(CommandBuffer cmd, Matrix4 view, Matrix4 proj)
        {
            if (_hybridHdrImage.Handle == 0 || _particleOverlayView.Handle == 0)
                return;
            CompositeParticleOverlay(cmd, GameRenderer.FrameIndex);
        }

        public void ComposeHybrid(CommandBuffer cmd, Matrix4 proj, float near, float far, int frameIdx = -1)
        {
            if (_renderColorView.Handle == 0 || _hybridHdrView.Handle == 0) 
            {
                EngineDiagnostics.PrintEditor($"[VulkanRT] ComposeHybrid SKIPPED: ColorView={_renderColorView.Handle:X}, HdrView={_hybridHdrView.Handle:X}");
                return;
            }
           //EngineDiagnostics.PrintEditor($"[VulkanRT] Composing Hybrid: {near} to {far}");
            if (frameIdx < 0)
                frameIdx = GameRenderer.FrameIndex;

            // Consolidated Input Barrier: Ensure all inputs are in GENERAL and synchronized
            var barriers = stackalloc ImageMemoryBarrier[4];
            // 1. Raster Color: Wait for Rasterizer (ColorAttachment)
            barriers[0] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = _renderColorImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.ColorAttachmentWriteBit | AccessFlags.ShaderWriteBit, DstAccessMask = AccessFlags.ShaderReadBit };
            // 2. Ray Result: Wait for Raytracer / Denoise (Compute/RT)
            barriers[1] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = _rayResultImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.ShaderWriteBit | AccessFlags.TransferWriteBit, DstAccessMask = AccessFlags.ShaderReadBit };
            // 3. Raster Linear Depth: Wait for Resolve Pass
            barriers[2] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = _renderLinearDepthImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.ColorAttachmentWriteBit | AccessFlags.ShaderWriteBit, DstAccessMask = AccessFlags.ShaderReadBit };
            // Hybrid HDR is created in General and stays there. Undefined→General every frame
            // is an illegal transition and hangs the GPU as soon as TraceRays/compose runs.
            barriers[3] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = _hybridHdrImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.ShaderWriteBit | AccessFlags.ShaderReadBit, DstAccessMask = AccessFlags.ShaderWriteBit };
            
            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 4, barriers);

            _ctx.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _composePipeline);
            if (_composeUsePushDescriptors)
            {
                PushComposeDescriptors(cmd);
            }
            else
            {
                var ds = _composeDescriptorSets[frameIdx & 1];
                _ctx.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _composePipelineLayout, 0, 1, &ds, 0, null);
            }

            // Inverse projection + RT AA soft-edge flag for the composition pass.
            var zRemap = Matrix4.CreateScale(1, 1, 0.5f) * Matrix4.CreateTranslation(0, 0, 0.5f);
            var vProj = proj * zRemap;
            var composePush = new HybridComposePush
            {
                InvProj = Matrix4.Invert(vProj),
                EnableRtAa = RtSettings.UseRtAntiAliasing ? 1 : 0
            };
            _ctx.Vk.CmdPushConstants(cmd, _composePipelineLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(HybridComposePush), &composePush);

            _ctx.Vk.CmdDispatch(cmd, ((uint)_renderWidth + 15) / 16, ((uint)_renderHeight + 15) / 16, 1);
        }

        private int _renderTargetW, _renderTargetH;

        public void ResizeRenderTargets(int w, int h)
        {
            // Guard: only recreate if dimensions actually changed
            if (w == _renderTargetW && h == _renderTargetH && _renderColorImage.Handle != 0) return;
            _renderTargetW = w;
            _renderTargetH = h;

            _colorOutputTex = null;
            _rasterColorOutputTex = null;
            _normalOutputTex = null;
            _albedoOutputTex = null;
            _velocityOutputTex = null;
            _sdrOutputTex = null;
            _upscaleOutputTex = null;
            DestroyUiStableSdr();

            if (_renderColorImage.Handle != 0)
            {
                _ctx.SafeDeviceWaitIdle(); // Ensure GPU is idle before destroying resources

                // G-Buffer Targets
                if (_renderColorView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _renderColorView, null);
                if (_renderColorImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _renderColorImage, null);
                if (_renderColorMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _renderColorMemory, null);
                _renderColorView = default; _renderColorImage = default; _renderColorMemory = default;

                if (_renderVelocityView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _renderVelocityView, null);
                if (_renderVelocityImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _renderVelocityImage, null);
                if (_renderVelocityMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _renderVelocityMemory, null);
                _renderVelocityView = default; _renderVelocityImage = default; _renderVelocityMemory = default;

                if (_renderDepthView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _renderDepthView, null);
                if (_renderDepthImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _renderDepthImage, null);
                if (_renderDepthMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _renderDepthMemory, null);
                _renderDepthView = default; _renderDepthImage = default; _renderDepthMemory = default;

                if (_renderNormalView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _renderNormalView, null);
                if (_renderNormalImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _renderNormalImage, null);
                if (_renderNormalMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _renderNormalMemory, null);
                _renderNormalView = default; _renderNormalImage = default; _renderNormalMemory = default;

                if (_renderAlbedoView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _renderAlbedoView, null);
                if (_renderAlbedoImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _renderAlbedoImage, null);
                if (_renderAlbedoMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _renderAlbedoMemory, null);
                _renderAlbedoView = default; _renderAlbedoImage = default; _renderAlbedoMemory = default;
                
                if (_hybridHdrView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _hybridHdrView, null);
                if (_hybridHdrImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _hybridHdrImage, null);
                if (_hybridHdrMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _hybridHdrMemory, null);
                _hybridHdrView = default; _hybridHdrImage = default; _hybridHdrMemory = default;

                for (int i = 0; i < 2; i++)
                {
                    if (_postProcessViews[i].Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _postProcessViews[i], null);
                    if (_postProcessImages[i].Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _postProcessImages[i], null);
                    if (_postProcessMemories[i].Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _postProcessMemories[i], null);
                    _postProcessViews[i] = default; _postProcessImages[i] = default; _postProcessMemories[i] = default;
                }

                if (_rayResultView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _rayResultView, null);
                if (_rayResultImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _rayResultImage, null);
                if (_rayResultMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _rayResultMemory, null);
                _rayResultView = default; _rayResultImage = default; _rayResultMemory = default;

                // Output Targets
                if (_mainSdrColorView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _mainSdrColorView, null);
                if (_mainSdrColorImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _mainSdrColorImage, null);
                if (_mainSdrColorMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _mainSdrColorMemory, null);
                _mainSdrColorView = default; _mainSdrColorImage = default; _mainSdrColorMemory = default;

                if (_mainUpscaleOutputView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _mainUpscaleOutputView, null);
                if (_mainUpscaleOutputImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _mainUpscaleOutputImage, null);
                if (_mainUpscaleOutputMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _mainUpscaleOutputMemory, null);
                _mainUpscaleOutputView = default; _mainUpscaleOutputImage = default; _mainUpscaleOutputMemory = default;
                UpscalePresentWritten = false;
            }

            // Create Color
            (_renderColorImage, _renderColorMemory, _renderColorSize) = CreateInternalImage((uint)w, (uint)h, Format.R16G16B16A16Sfloat, ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.ColorAttachmentBit);
            _renderColorView = CreateView(_renderColorImage, Format.R16G16B16A16Sfloat);

            // Create Albedo
            (_renderAlbedoImage, _renderAlbedoMemory, _renderAlbedoSize) = CreateInternalImage((uint)w, (uint)h, Format.R16G16B16A16Sfloat, ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.ColorAttachmentBit);
            _renderAlbedoView = CreateView(_renderAlbedoImage, Format.R16G16B16A16Sfloat);

            // Create Ray Result (New)
            (_rayResultImage, _rayResultMemory, _rayResultSize) = CreateInternalImage((uint)w, (uint)h, Format.R16G16B16A16Sfloat, ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.ColorAttachmentBit);
            _rayResultView = CreateView(_rayResultImage, Format.R16G16B16A16Sfloat);

            // Create Normal
            (_renderNormalImage, _renderNormalMemory, _renderNormalSize) = CreateInternalImage((uint)w, (uint)h, Format.R16G16B16A16Sfloat, ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.ColorAttachmentBit);
            _renderNormalView = CreateView(_renderNormalImage, Format.R16G16B16A16Sfloat);
            
            // Create Hybrid HDR (New)
            (_hybridHdrImage, _hybridHdrMemory, _) = CreateInternalImage((uint)w, (uint)h, Format.R16G16B16A16Sfloat, ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.ColorAttachmentBit);
            _hybridHdrView = CreateView(_hybridHdrImage, Format.R16G16B16A16Sfloat);

            ExecuteOneTimeCommands(cmd => {
                TransitionImageLayout(cmd, _renderColorImage, Format.R16G16B16A16Sfloat, ImageLayout.Undefined, ImageLayout.General);
                TransitionImageLayout(cmd, _renderAlbedoImage, Format.R16G16B16A16Sfloat, ImageLayout.Undefined, ImageLayout.General);
                TransitionImageLayout(cmd, _renderNormalImage, Format.R16G16B16A16Sfloat, ImageLayout.Undefined, ImageLayout.General);
                TransitionImageLayout(cmd, _rayResultImage, Format.R16G16B16A16Sfloat, ImageLayout.Undefined, ImageLayout.General);
                TransitionImageLayout(cmd, _hybridHdrImage, Format.R16G16B16A16Sfloat, ImageLayout.Undefined, ImageLayout.General);
            });

            // Create Depth
            (_renderDepthImage, _renderDepthMemory, _renderDepthSize) = CreateInternalImage((uint)w, (uint)h, Format.D32Sfloat, ImageUsageFlags.DepthStencilAttachmentBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit);
            var depthViewInfo = new ImageViewCreateInfo { SType = StructureType.ImageViewCreateInfo, Image = _renderDepthImage, ViewType = ImageViewType.Type2D, Format = Format.D32Sfloat, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, 1) };
            _ctx.Vk.CreateImageView(_ctx.Device, &depthViewInfo, null, out _renderDepthView);

            // Create Additional Targets
            CreateMainLinearDepthImage();
            CreateMainVisImage();
            CreateSceneMsaaImages();
            CreateDenoiseImage();
            CreateHistoryImage();
            CreateHistoryNormalImage();
            CreateHistoryVarianceImage();
            CreateRenderVarianceImage();
            CreateMainSdrColorImage();
            CreateMainVelocityImage();
            if (_mainUpscaleOutputImage.Handle != 0)
                CreateMainUpscaleOutputImage();

            for (int i = 0; i < 2; i++)
            {
                UpdateRTDescriptors(i);
                UpdateComposeDescriptors(i);
            }
        }

        private void DisposeBloomImages()
        {
            if (_bloomTempView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _bloomTempView, null);
            if (_bloomTempImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _bloomTempImage, null);
            if (_bloomTempMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _bloomTempMemory, null);
            _bloomTempView = default;
            _bloomTempImage = default;
            _bloomTempMemory = default;

            for (int i = 0; i < BloomMipCount; i++)
            {
                if (_bloomMipViews[i].Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _bloomMipViews[i], null);
                if (_bloomMipImages[i].Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _bloomMipImages[i], null);
                if (_bloomMipMemories[i].Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _bloomMipMemories[i], null);
                _bloomMipViews[i] = default;
                _bloomMipImages[i] = default;
                _bloomMipMemories[i] = default;
                _bloomMipWidths[i] = 0;
                _bloomMipHeights[i] = 0;
            }
        }

        private void CreateBloomImages()
        {
            DisposeBloomImages();
            // Full-res mip 0: screen-space blur radius stays consistent at any camera distance.
            int w = Math.Max(1, _renderWidth);
            int h = Math.Max(1, _renderHeight);
            var usage = ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.StorageBit;

            (_bloomTempImage, _bloomTempMemory, _) = CreateInternalImage((uint)w, (uint)h, Format.R16G16B16A16Sfloat, usage);
            _bloomTempView = CreateView(_bloomTempImage, Format.R16G16B16A16Sfloat);
            ExecuteOneTimeCommands(cmd =>
            {
                var barrier = new ImageMemoryBarrier
                {
                    SType = StructureType.ImageMemoryBarrier,
                    OldLayout = ImageLayout.Undefined,
                    NewLayout = ImageLayout.General,
                    Image = _bloomTempImage,
                    SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                    DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit
                };
                VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &barrier);
            });

            for (int i = 0; i < BloomMipCount; i++)
            {
                _bloomMipWidths[i] = w;
                _bloomMipHeights[i] = h;
                (_bloomMipImages[i], _bloomMipMemories[i], _) = CreateInternalImage((uint)w, (uint)h, Format.R16G16B16A16Sfloat, usage);
                _bloomMipViews[i] = CreateView(_bloomMipImages[i], Format.R16G16B16A16Sfloat);
                ExecuteOneTimeCommands(cmd =>
                {
                    var barrier = new ImageMemoryBarrier
                    {
                        SType = StructureType.ImageMemoryBarrier,
                        OldLayout = ImageLayout.Undefined,
                        NewLayout = ImageLayout.General,
                        Image = _bloomMipImages[i],
                        SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                        DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ColorAttachmentWriteBit | AccessFlags.ShaderWriteBit
                    };
                    VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &barrier);
                });
                w = Math.Max(1, w / 2);
                h = Math.Max(1, h / 2);
            }
        }

        private ImageView CreateView(Image image, Format format)
        {
            var viewInfo = new ImageViewCreateInfo { SType = StructureType.ImageViewCreateInfo, Image = image, ViewType = ImageViewType.Type2D, Format = format, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1) };
            _ctx.Vk.CreateImageView(_ctx.Device, &viewInfo, null, out var view);
            return view;
        }

        private void CreateDummySampledImage()
        {
            // --- Cube-compatible dummy (for cubemap / global texture array slots) ---
            var imgInfo = new ImageCreateInfo 
            { 
                SType = StructureType.ImageCreateInfo, 
                ImageType = ImageType.Type2D, 
                Format = Format.R8G8B8A8Unorm, 
                Extent = new Extent3D(1, 1, 1), 
                MipLevels = 1, 
                ArrayLayers = 6, 
                Samples = SampleCountFlags.Count1Bit, 
                Tiling = ImageTiling.Optimal, 
                Usage = ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit,
                Flags = ImageCreateFlags.CreateCubeCompatibleBit
            };
            _ctx.Vk.CreateImage(_ctx.Device, &imgInfo, null, out _dummyImage);
            EngineDiagnostics.PrintEditor($"[VulkanRTManager] DummyImage handle: 0x{_dummyImage.Handle:x}");
            MemoryRequirements reqs; _ctx.Vk.GetImageMemoryRequirements(_ctx.Device, _dummyImage, out reqs);
            var allocInfo = new MemoryAllocateInfo { SType = StructureType.MemoryAllocateInfo, AllocationSize = reqs.Size, MemoryTypeIndex = FindMemoryType(reqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit) };
            _ctx.Vk.AllocateMemory(_ctx.Device, &allocInfo, null, out _dummyMemory);
            _ctx.Vk.BindImageMemory(_ctx.Device, _dummyImage, _dummyMemory, 0);
            try { ResourceLoadTrace.NoteGpuResource("dummy.Image", (long)reqs.Size); } catch { }
            
            var viewInfo = new ImageViewCreateInfo { SType = StructureType.ImageViewCreateInfo, Image = _dummyImage, ViewType = ImageViewType.Type2D, Format = Format.R8G8B8A8Unorm, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1) };
            _ctx.Vk.CreateImageView(_ctx.Device, &viewInfo, null, out _dummyView);

            var cubeViewInfo = new ImageViewCreateInfo { SType = StructureType.ImageViewCreateInfo, Image = _dummyImage, ViewType = ImageViewType.TypeCube, Format = Format.R8G8B8A8Unorm, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 6) };
            _ctx.Vk.CreateImageView(_ctx.Device, &cubeViewInfo, null, out _dummyCubeView);
            
            using (var staging = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, 4, BufferUsageFlags.TransferSrcBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit))
            {
                byte[] normalBlue = { 0, 0, 0, 255 };
                fixed (byte* pW = normalBlue) staging.CopyFrom(pW, 4);
                ExecuteOneTimeCommands(cmd => 
                { 
                    var b1 = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.Undefined, NewLayout = ImageLayout.TransferDstOptimal, Image = _dummyImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 6), DstAccessMask = AccessFlags.TransferWriteBit }; 
                    VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &b1); 
                    
                    for (uint i = 0; i < 6; i++)
                    {
                        var region = new BufferImageCopy { BufferOffset = 0, ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, i, 1), ImageExtent = new Extent3D(1, 1, 1) };
                        _ctx.Vk.CmdCopyBufferToImage(cmd, staging.Buffer, _dummyImage, ImageLayout.TransferDstOptimal, 1, &region);
                    }

                    var b2 = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.TransferDstOptimal, NewLayout = ImageLayout.ShaderReadOnlyOptimal, Image = _dummyImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 6), SrcAccessMask = AccessFlags.TransferWriteBit, DstAccessMask = AccessFlags.ShaderReadBit }; 
                    VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &b2); 
                });
            }

            // --- Plain 2D dummy (1x1, no cube flags) — SAFE to bind as sampler2D ---
            // Used as fallback for custom material descriptor set textures while
            // the real texture is still loading. The cube-compatible dummyImage CANNOT
            // be used as sampler2D on AMD (causes TDR / VK_ERROR_DEVICE_LOST).
            var img2DInfo = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                ImageType = ImageType.Type2D,
                Format = Format.R8G8B8A8Unorm,
                Extent = new Extent3D(1, 1, 1),
                MipLevels = 1,
                ArrayLayers = 1,
                Samples = SampleCountFlags.Count1Bit,
                Tiling = ImageTiling.Optimal,
                Usage = ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit
            };
            _ctx.Vk.CreateImage(_ctx.Device, &img2DInfo, null, out _dummy2DImage);
            MemoryRequirements reqs2D;
            _ctx.Vk.GetImageMemoryRequirements(_ctx.Device, _dummy2DImage, out reqs2D);
            var alloc2D = new MemoryAllocateInfo { SType = StructureType.MemoryAllocateInfo, AllocationSize = reqs2D.Size, MemoryTypeIndex = FindMemoryType(reqs2D.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit) };
            _ctx.Vk.AllocateMemory(_ctx.Device, &alloc2D, null, out _dummy2DMemory);
            _ctx.Vk.BindImageMemory(_ctx.Device, _dummy2DImage, _dummy2DMemory, 0);
            try { ResourceLoadTrace.NoteGpuResource("dummy.Image2D", (long)reqs2D.Size); } catch { }

            var view2DInfo = new ImageViewCreateInfo { SType = StructureType.ImageViewCreateInfo, Image = _dummy2DImage, ViewType = ImageViewType.Type2D, Format = Format.R8G8B8A8Unorm, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1) };
            _ctx.Vk.CreateImageView(_ctx.Device, &view2DInfo, null, out _dummy2DView);
            EngineDiagnostics.PrintEditor($"[VulkanRTManager] Dummy2DView handle: 0x{_dummy2DView.Handle:x}");

            using (var staging2D = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, 4, BufferUsageFlags.TransferSrcBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit))
            {
                // Flat tangent normal (not white). White Dummy2D made loading Normal/Metallic maps
                // shade as metallic≈1 / N=(1,1,1) — Create Build decks went black under directional
                // while Test Project (DX12 returns -1 while loading) stayed lit.
                byte[] flatNormal = { 128, 128, 255, 255 };
                fixed (byte* pW = flatNormal) staging2D.CopyFrom(pW, 4);
                ExecuteOneTimeCommands(cmd =>
                {
                    var b1 = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.Undefined, NewLayout = ImageLayout.TransferDstOptimal, Image = _dummy2DImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), DstAccessMask = AccessFlags.TransferWriteBit };
                    VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &b1);
                    var region = new BufferImageCopy { BufferOffset = 0, ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1), ImageExtent = new Extent3D(1, 1, 1) };
                    _ctx.Vk.CmdCopyBufferToImage(cmd, staging2D.Buffer, _dummy2DImage, ImageLayout.TransferDstOptimal, 1, &region);
                    var b2 = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.TransferDstOptimal, NewLayout = ImageLayout.ShaderReadOnlyOptimal, Image = _dummy2DImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.TransferWriteBit, DstAccessMask = AccessFlags.ShaderReadBit };
                    VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &b2);
                });
            }

            if (GameManager.BlankWhite != null) GetOrImportTexture(GameManager.BlankWhite);
            if (GameManager.BlankNormal != null) GetOrImportTexture(GameManager.BlankNormal);
            if (GameManager.BlankDepth != null) GetOrImportTexture(GameManager.BlankDepth);
            if (GameManager.BlankFloorDepth != null) GetOrImportTexture(GameManager.BlankFloorDepth);
            if (GameManager.BlankBlack != null) GetOrImportTexture(GameManager.BlankBlack);
            if (GameManager.BlankFlatTileDepth != null) GetOrImportTexture(GameManager.BlankFlatTileDepth);
            if (GameManager.DefaultMetallic != null) GetOrImportTexture(GameManager.DefaultMetallic);
            if (GameManager.DefaultRoughness != null) GetOrImportTexture(GameManager.DefaultRoughness);
        }

        private void CreateEmptyMeshResource()
        {
            RTVertex[] verts = { new RTVertex() };
            uint[] indices = { 0 };
            ulong vSize = (ulong)sizeof(RTVertex);
            ulong iSize = (ulong)sizeof(uint);
            var vBuf = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, vSize,
                BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit |
                BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr | BufferUsageFlags.VertexBufferBit | BufferUsageFlags.TransferSrcBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            var iBuf = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, iSize,
                BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit |
                BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr | BufferUsageFlags.IndexBufferBit | BufferUsageFlags.TransferSrcBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            fixed (RTVertex* pV = verts) vBuf.CopyFrom(pV, vSize);
            fixed (uint* pI = indices) iBuf.CopyFrom(pI, iSize);
            _emptyMeshResource = new VulkanMeshResource { VertexBuffer = vBuf, IndexBuffer = iBuf, IndexCount = 0 };
        }

        public bool TryGetCachedMesh(Mesh mesh, out VulkanMeshResource res)
        {
            lock (_meshLock)
            {
                return _meshCache.TryGetValue((mesh, false), out res!);
            }
        }

        /// <summary>
        /// Assign any completed quarantined BLAS, then start at most one new build.
        /// CreateBLAS never returns an in-flight handle — TLAS must not see half-built BVHs.
        /// </summary>
        private void PumpPendingBlas()
        {
            // Full StopPlay suspend blocks BLAS too (AS teardown race). Post-reload hold and
            // fence-timeout recover must still pump BLAS or TraceRays stays off forever.
            if (_rtTraceSuspended && !_rtPostReloadHold && !_rtSuspendedByFenceTimeout)
                return;
            lock (_meshLock)
            {
                if (_asManager.TryTakeCompletedBlasBatch(out var completedBatch, out var owner))
                {
                    if (owner != null && _meshCache.TryGetValue((owner, false), out var ownedRes)
                        && ownedRes.BLAS.Handle == 0)
                    {
                        // -2 = batch of every unfinished chunk (spatial city split).
                        if (ownedRes.InFlightChunk == -2 && ownedRes.Chunks != null)
                        {
                            int bi = 0;
                            for (int c = 0; c < ownedRes.Chunks.Length && bi < completedBatch.Length; c++)
                            {
                                if (ownedRes.Chunks[c].Blas.Handle != 0)
                                    continue;
                                ownedRes.Chunks[c].Blas = completedBatch[bi++];
                            }
                            for (; bi < completedBatch.Length; bi++)
                            {
                                if (completedBatch[bi].Handle != 0)
                                    _asManager.DestroyBLAS(completedBatch[bi]);
                            }
                            ownedRes.InFlightChunk = -1;
                            if (FinishChunksIfReady(ownedRes))
                            {
                                _blasPending.Remove(owner);
                                _blasPriority.Remove(owner);
                            }
                            else if (!_blasPending.Contains(owner))
                                _blasPending.Insert(0, owner);
                        }
                        else if (ownedRes.InFlightChunk >= 0 && ownedRes.Chunks != null
                            && ownedRes.InFlightChunk < ownedRes.Chunks.Length)
                        {
                            ownedRes.Chunks[ownedRes.InFlightChunk].Blas = completedBatch[0];
                            for (int bi = 1; bi < completedBatch.Length; bi++)
                            {
                                if (completedBatch[bi].Handle != 0)
                                    _asManager.DestroyBLAS(completedBatch[bi]);
                            }
                            ownedRes.InFlightChunk = -1;
                            if (FinishChunksIfReady(ownedRes))
                            {
                                _blasPending.Remove(owner);
                                _blasPriority.Remove(owner);
                            }
                            else if (!_blasPending.Contains(owner))
                                _blasPending.Insert(0, owner);
                        }
                        else
                        {
                            ownedRes.BLAS = completedBatch[0];
                            for (int bi = 1; bi < completedBatch.Length; bi++)
                            {
                                if (completedBatch[bi].Handle != 0)
                                    _asManager.DestroyBLAS(completedBatch[bi]);
                            }
                            _blasPending.Remove(owner);
                            _blasPriority.Remove(owner);
                        }
                        _meshCache[(owner, false)] = ownedRes;
                        RtHangDiag.NoteBlas($"TakeCompleted ownerMeshId={owner.MeshId} batch={completedBatch.Length} pending={_blasPending.Count}");
                    }
                    else
                    {
                        for (int bi = 0; bi < completedBatch.Length; bi++)
                        {
                            RtHangDiag.NoteBlas($"TakeCompleted orphan destroy handle=0x{completedBatch[bi].Handle:X}");
                            if (completedBatch[bi].Handle != 0)
                                _asManager.DestroyBLAS(completedBatch[bi]);
                        }
                    }
                }

                if (_blasPending.Count == 0 || !_asManager.IsBlasFenceIdle() || _asManager.HasQuarantinedBlas)
                {
                    // Do not release hold here — only TryReleasePostReloadRtHold from the
                    // per-frame RT path (needs consecutive idle frames after BLAS activity).
                    return;
                }

                while (_blasPending.Count > 0)
                {
                    // Full-RT meshes jump the RasterizerRT backlog so switching RenderKind
                    // becomes visible within a frame or two instead of waiting on grass/props.
                    int pick = 0;
                    for (int i = 0; i < _blasPending.Count; i++)
                    {
                        if (_blasPriority.Contains(_blasPending[i]))
                        {
                            pick = i;
                            break;
                        }
                    }
                    var mesh = _blasPending[pick];
                    _blasPending.RemoveAt(pick);
                    if (mesh?.Vertices == null || mesh.Indices == null || mesh.Indices.Length < 3)
                    {
                        if (mesh != null) _blasPriority.Remove(mesh);
                        continue;
                    }
                    if (!_meshCache.TryGetValue((mesh, false), out var res) || res.BLAS.Handle != 0)
                    {
                        _blasPriority.Remove(mesh);
                        continue;
                    }
                    RtHangDiag.NoteBlas($"Pump CreateBLAS meshId={mesh.MeshId} priority={_blasPriority.Contains(mesh)} pendingLeft={_blasPending.Count}");
                    bool done = StartNextBlas(mesh, res);
                    _meshCache[(mesh, false)] = res;
                    if (!done)
                    {
                        RtHangDiag.NoteBlas($"Pump quarantined/busy meshId={mesh.MeshId} hasQ={_asManager.HasQuarantinedBlas}");
                        if (!_blasPending.Contains(mesh))
                            _blasPending.Insert(0, mesh);
                    }
                    else
                    {
                        _blasPriority.Remove(mesh);
                        RtHangDiag.NoteBlas($"Pump immediate meshId={mesh.MeshId}");
                    }
                    return;
                }
            }
        }

        /// <summary>
        /// One static BLAS, or all unfinished spatial chunks in one batch submit.
        /// Quarantined builds leave <see cref="VulkanMeshResource.InFlightChunk"/> set
        /// (-2 = batch) and return false.
        /// </summary>
        private bool StartNextBlas(Mesh mesh, VulkanMeshResource res)
        {
            if (!res.ChunksPlanned)
                PlanMeshChunks(mesh, res);

            if (res.Chunks == null)
            {
                res.BLAS = _asManager.CreateBLAS(
                    res.VertexBuffer.GetDeviceAddress(),
                    res.IndexBuffer.GetDeviceAddress(),
                    (uint)mesh.Vertices.Length,
                    res.IndexCount,
                    allowUpdate: false,
                    owner: mesh);
                return res.BLAS.Handle != 0;
            }

            if (res.InFlightChunk >= 0 || res.InFlightChunk == -2)
                return false;

            var pending = new List<(ulong, ulong, uint, uint)>();
            for (int i = 0; i < res.Chunks.Length; i++)
            {
                if (res.Chunks[i].Blas.Handle != 0)
                    continue;
                pending.Add((
                    res.VertexBuffer.GetDeviceAddress(),
                    res.Chunks[i].IndexBuffer!.GetDeviceAddress(),
                    (uint)mesh.Vertices.Length,
                    res.Chunks[i].IndexCount));
            }
            if (pending.Count == 0)
                return FinishChunksIfReady(res);

            res.InFlightChunk = -2;
            if (_asManager.TryEnqueueBlasBuilds(mesh, pending.ToArray(), allowUpdate: false))
                return false;

            res.InFlightChunk = -1;
            // Fence busy — fall back to single-chunk enqueue next pump.
            int next = -1;
            for (int i = 0; i < res.Chunks.Length; i++)
            {
                if (res.Chunks[i].Blas.Handle == 0)
                {
                    next = i;
                    break;
                }
            }
            if (next < 0)
                return FinishChunksIfReady(res);

            MeshBlasChunk chunk = res.Chunks[next];
            res.InFlightChunk = next;
            AccelerationStructureKHR built = _asManager.CreateBLAS(
                res.VertexBuffer.GetDeviceAddress(),
                chunk.IndexBuffer!.GetDeviceAddress(),
                (uint)mesh.Vertices.Length,
                chunk.IndexCount,
                allowUpdate: false,
                owner: mesh);
            if (built.Handle != 0)
            {
                chunk.Blas = built;
                res.InFlightChunk = -1;
                return FinishChunksIfReady(res);
            }
            if (!_asManager.HasQuarantinedBlas)
                res.InFlightChunk = -1;
            return false;
        }

        private static bool FinishChunksIfReady(VulkanMeshResource res)
        {
            if (res.Chunks == null)
                return res.BLAS.Handle != 0;
            for (int i = 0; i < res.Chunks.Length; i++)
            {
                if (res.Chunks[i].Blas.Handle == 0)
                    return false;
            }
            res.BLAS = res.Chunks[0].Blas;
            return true;
        }

        private void PlanMeshChunks(Mesh mesh, VulkanMeshResource res)
        {
            res.ChunksPlanned = true;
            uint[][]? parts = MeshBlasSplitter.TrySplit(mesh);
            if (parts == null || parts.Length < 2)
                return;

            var chunks = new MeshBlasChunk[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                chunks[i] = new MeshBlasChunk
                {
                    IndexBuffer = CreateChunkIndexBuffer(parts[i]),
                    IndexCount = (uint)parts[i].Length,
                    LocalAABB = MeshBlasSplitter.ComputeIndexAabb(mesh, parts[i])
                };
            }
            res.Chunks = chunks;
            EngineDiagnostics.PrintEditor($"[VulkanRT] BLAS split '{mesh.MeshId}': {parts.Length} spatial chunk(s), tris={mesh.TriangleCount}");
        }

        private static void AddStaticBlasInstances(
            List<(int entity, AccelerationStructureKHR blas, uint sbtOffset, uint mask, SkeletalMeshComponent? skeletal)> renderables,
            List<int> chunkIds,
            int entity,
            VulkanMeshResource mesh,
            uint sbtOffset,
            uint mask)
        {
            // Emit any finished chunks even before the full set is ready — waiting for every
            // quarantined chunk left dense merges with no TLAS instances (raster-only look).
            if (mesh.Chunks is { Length: > 1 } chunks)
            {
                int added = 0;
                for (int c = 0; c < chunks.Length; c++)
                {
                    if (chunks[c].Blas.Handle == 0)
                        continue;
                    renderables.Add((entity, chunks[c].Blas, sbtOffset, mask, null));
                    chunkIds.Add(c);
                    added++;
                }
                if (added > 0)
                    return;
            }
            if (mesh.BLAS.Handle != 0)
            {
                renderables.Add((entity, mesh.BLAS, sbtOffset, mask, null));
                chunkIds.Add(-1);
            }
        }

        /// <summary>Squared distance from point to closest point on AABB (0 if inside).</summary>
        private static float DistanceSqPointAabb(Vector3 p, BoundingBox b)
        {
            float dx = p.X < b.Min.X ? b.Min.X - p.X : (p.X > b.Max.X ? p.X - b.Max.X : 0f);
            float dy = p.Y < b.Min.Y ? b.Min.Y - p.Y : (p.Y > b.Max.Y ? p.Y - b.Max.Y : 0f);
            float dz = p.Z < b.Min.Z ? b.Min.Z - p.Z : (p.Z > b.Max.Z ? p.Z - b.Max.Z : 0f);
            return dx * dx + dy * dy + dz * dz;
        }

        private static bool RegistryWantsFullRt(ECSRegistry registry, out bool missingMesh)
        {
            missingMesh = false;
            bool wants = false;
            for (int i = 0; i < registry.EntityCount; i++)
            {
                if (!registry.EntityActive[i] || (registry.ComponentMask[i] & ECSRegistry.MaskRenderable) == 0)
                    continue;
                if (registry.Renderables[i].RenderKind != RenderKind.Raytraced)
                    continue;
                wants = true;
                if (registry.Renderables[i].Mesh == null)
                    missingMesh = true;
            }
            return wants;
        }

        private void UpdateRtFailureState(
            ECSRegistry registry,
            bool hasRtGeometry,
            bool hasPrimaryRtInstances,
            int instCount,
            bool tlasBuiltThisFrame,
            bool blasQuarantined,
            ulong rtPipelineHandle,
            bool primaryOnlyDistanceCulled = false)
        {
            bool wantedFullRt = RegistryWantsFullRt(registry, out bool missingMesh);
            if (!wantedFullRt || hasRtGeometry)
            {
                RtFailureMessage = null;
                RtFailureIsBuilding = false;
                _rtFullRtWaitFrames = 0;
                return;
            }

            // Far TLAS cull dropped every Full-RT instance (e.g. merged005 at ~2km with
            // cull 800m). That is an intentional skip — keep raster underlay / normal present.
            // Treating it as failure wiped HybridHdr and made near Rasterizer lighting look wrong.
            if (primaryOnlyDistanceCulled)
            {
                RtFailureMessage = null;
                RtFailureIsBuilding = false;
                _rtFullRtWaitFrames = 0;
                return;
            }

            // Fence-timeout suspend used to clear the banner and never resume — city stayed
            // invisible with no amber/red overlay. Show status while recovering.
            if (_rtSuspendedByFenceTimeout)
            {
                RtFailureIsBuilding = true;
                RtFailureMessage =
                    "Ray tracing stalled (GPU timeout) — not falling back to raster. Recovering…";
                if (!string.Equals(_rtFailureLogged, RtFailureMessage, StringComparison.Ordinal))
                {
                    _rtFailureLogged = RtFailureMessage;
                    EngineDiagnostics.PrintEditorWarning("[VulkanRT] " + RtFailureMessage);
                }
                return;
            }

            // StopPlay / reload drain (not fence-timeout) — not a present error.
            if (_rtTraceSuspended && !_rtPostReloadHold)
            {
                RtFailureMessage = null;
                RtFailureIsBuilding = false;
                _rtFullRtWaitFrames = 0;
                return;
            }

            _rtFullRtWaitFrames++;
            bool pending = _rtPostReloadHold
                || blasQuarantined
                || _blasPending.Count > 0
                || !(_asManager?.IsBlasFenceIdle() ?? true);

            // Never silently show raster while Full-RT is requested but TraceRays is not running.
            if (pending && _rtFullRtWaitFrames < RtBlasStallFailFrames)
            {
                RtFailureIsBuilding = true;
                if (_rtFullRtWaitFrames >= RtBuildingBannerFrames)
                {
                    RtFailureMessage = _rtPostReloadHold
                        ? "Building ray-tracing (post-reload hold)… not showing raster fallback."
                        : $"Building ray-tracing BLAS… ({_blasPending.Count} mesh(es) queued).";
                }
                else
                    RtFailureMessage = null;
                return;
            }

            RtFailureIsBuilding = false;
            string detail;
            if (pending)
                detail = "BLAS build stalled for Raytraced meshes (queued forever / GPU AS busy).";
            else if (missingMesh)
                detail = "A Raytraced node has no mesh (ModelPath failed to load).";
            else if (rtPipelineHandle == 0)
                detail = "RT pipeline is not ready.";
            else if (_raygenRegion.DeviceAddress == 0)
                detail = "RT shader binding table is missing.";
            else if (_rayResultView.Handle == 0)
                detail = "RT output image is missing.";
            else if (instCount == 0)
                detail = "No finished BLAS for Raytraced meshes (check merged .lfm / ModelPath).";
            else if (!hasPrimaryRtInstances)
                detail = "Full-RT instances never entered the TLAS.";
            else if (!tlasBuiltThisFrame)
            {
                // One-frame gap after suspend/hold clear — keep building, do not hard-fail.
                if (_rtFullRtWaitFrames < 8)
                {
                    RtFailureIsBuilding = true;
                    RtFailureMessage = _rtFullRtWaitFrames >= RtBuildingBannerFrames
                        ? "Building ray-tracing TLAS…"
                        : null;
                    return;
                }
                detail = "TLAS was not rebuilt this frame.";
            }
            else
                detail = "TraceRays did not run for Full-RT nodes.";

            RtFailureMessage = "Ray tracing failed — not falling back to raster. " + detail;
            if (!string.Equals(_rtFailureLogged, RtFailureMessage, StringComparison.Ordinal))
            {
                _rtFailureLogged = RtFailureMessage;
                EngineDiagnostics.PrintEditorError("[VulkanRT] " + RtFailureMessage);
            }
        }

        private VulkanBuffer CreateChunkIndexBuffer(uint[] indices)
        {
            ulong iSize = (ulong)indices.Length * sizeof(uint);
            var iBuf = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, iSize,
                BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit | BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr | BufferUsageFlags.IndexBufferBit | BufferUsageFlags.TransferSrcBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            fixed (uint* pI = indices)
                iBuf.CopyFrom(pI, iSize);
            return iBuf;
        }

        /// <summary>
        /// Build BLAS for a mesh used by Raytraced / RasterizerRT. Raster-only imports skip this.
        /// </summary>
        /// <param name="highPriority">
        /// True for <see cref="RenderKind.Raytraced"/> — jump the pending queue so Full RT
        /// does not wait behind hundreds of RasterizerRT bounce meshes.
        /// </param>
        public void EnsureMeshBlas(Mesh mesh, bool highPriority = false)
        {
            // StopPlay suspend blocks BLAS. Post-reload hold / fence-timeout recover must
            // still enqueue builds — otherwise TraceRays stays off forever.
            if (mesh == null || mesh.ExcludeFromShadows)
                return;
            if (_rtTraceSuspended && !_rtPostReloadHold && !_rtSuspendedByFenceTimeout)
                return;
            if (mesh.Vertices == null || mesh.Indices == null || mesh.Indices.Length < 3)
                return;

            // Render-thread GetOrImportMesh can return the empty stub without caching —
            // import on the main thread first so we actually enqueue BLAS.
            GetOrImportMesh(mesh);

            lock (_meshLock)
            {
                if (!_meshCache.TryGetValue((mesh, false), out var res) || res.BLAS.Handle != 0)
                    return;
                if (res.IndexCount < 3)
                    return;

                if (highPriority)
                    _blasPriority.Add(mesh);

                if (_asManager.IsBlasFenceIdle() && !_asManager.HasQuarantinedBlas)
                {
                    if (StartNextBlas(mesh, res))
                    {
                        _meshCache[(mesh, false)] = res;
                        _blasPriority.Remove(mesh);
                        return;
                    }
                    _meshCache[(mesh, false)] = res;
                }

                if (!_blasPending.Contains(mesh))
                {
                    if (highPriority)
                        _blasPending.Insert(0, mesh);
                    else
                        _blasPending.Add(mesh);
                }
                else if (highPriority)
                {
                    _blasPending.Remove(mesh);
                    _blasPending.Insert(0, mesh);
                }
            }
        }

        public VulkanMeshResource GetOrImportMesh(Mesh mesh)
        {
            lock (_meshLock)
            {
                if (_meshCache.TryGetValue((mesh, false), out var res)) return res;

                if (System.Threading.Thread.CurrentThread.ManagedThreadId != _mainThreadId)
                {
                    var captured = mesh;
                    EnqueueMainThreadAction(() =>
                    {
                        lock (_meshLock)
                        {
                            if (!_meshCache.ContainsKey((captured, false)))
                                GetOrImportMesh(captured);
                        }
                    });
                    EngineDiagnostics.PrintEditor($"[VulkanRTManager] Deferred mesh import to main thread: id={mesh.MeshId}");
                    return _emptyMeshResource!;
                }

                var rtVerts = new RTVertex[mesh.Vertices.Length];
                for (int i = 0; i < mesh.Vertices.Length; i++) { var v = mesh.Vertices[i]; rtVerts[i] = new RTVertex { Pos = v.Position, Normal = v.PackedNormal, UV = v.UV, Tangent = v.PackedTangent, Color = v.PackedColor, BoneIndices = v.BoneIndices, BoneWeights = v.BoneWeights }; }
                uint[] indices = mesh.Indices;
                if (rtVerts.Length > 0 && indices != null)
                {
                    uint vmax = (uint)(rtVerts.Length - 1);
                    for (int i = 0; i < indices.Length; i++)
                    {
                        if (indices[i] <= vmax)
                            continue;
                        indices = (uint[])mesh.Indices.Clone();
                        for (int j = 0; j < indices.Length; j++)
                            if (indices[j] > vmax) indices[j] = vmax;
                        EngineDiagnostics.PrintEditor($"[VulkanRT] Clamped out-of-range indices on mesh id={mesh.MeshId} ({rtVerts.Length} verts).");
                        break;
                    }
                }
                ulong vSize = (ulong)(rtVerts.Length * sizeof(RTVertex)); ulong iSize = (ulong)((indices?.Length ?? 0) * sizeof(uint));
                try
                {
                    var vBuf = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, vSize, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit | BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr | BufferUsageFlags.VertexBufferBit | BufferUsageFlags.TransferSrcBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
                    var iBuf = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, iSize, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit | BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr | BufferUsageFlags.IndexBufferBit | BufferUsageFlags.TransferSrcBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
                    fixed (RTVertex* pV = rtVerts) vBuf.CopyFrom(pV, vSize);
                    if (indices != null && indices.Length > 0)
                    {
                        fixed (uint* pI = indices) iBuf.CopyFrom(pI, iSize);
                    }
                    // Vertex/index only. BLAS is deferred to EnsureMeshBlas for Raytraced /
                    // RasterizerRT — raster-only imports must not serialize ~100 BLAS builds.
                    res = new VulkanMeshResource { VertexBuffer = vBuf, IndexBuffer = iBuf, IndexCount = (uint)(indices?.Length ?? 0) };
                    _meshCache[(mesh, false)] = res;
                    return res;
                }
                catch (Exception ex) when (ex is GpuOutOfMemoryException or OutOfMemoryException)
                {
                    MemoryPressure.NotifyExhausted($"Failed to import mesh id={mesh.MeshId} ({mesh.Vertices.Length:N0} verts): {ex.Message}");
                    throw;
                }
            }
        }

        /// <summary>
        /// Re-upload CPU vertex/index data for an already-imported mesh (same MeshId).
        /// Used by interactive editor overlays that call <see cref="Mesh.ReplaceGeometry"/>.
        /// </summary>
        [ThreadStatic] static RTVertex[]? t_upsertScratch;

        public VulkanMeshResource UpsertImportedMesh(Mesh mesh)
        {
            if (mesh == null)
                return _emptyMeshResource!;

            if (System.Threading.Thread.CurrentThread.ManagedThreadId != _mainThreadId)
                return GetOrImportMesh(mesh);

            lock (_meshLock)
            {
                ulong vSize = (ulong)(mesh.Vertices.Length * sizeof(RTVertex));
                ulong iSize = (ulong)(mesh.Indices.Length * sizeof(uint));
                if (_meshCache.TryGetValue((mesh, false), out var res)
                    && res.VertexBuffer.Size >= vSize
                    && res.IndexBuffer.Size >= iSize
                    && vSize > 0
                    && iSize > 0)
                {
                    int n = mesh.Vertices.Length;
                    var scratch = t_upsertScratch;
                    if (scratch == null || scratch.Length < n)
                        t_upsertScratch = scratch = new RTVertex[n];

                    // Dynamic streams: positions change every frame; other attribs stay.
                    // First Upsert after import still needs a full fill (scratch may be empty).
                    bool positionsOnly = mesh.DynamicVertexStream && res.IndexCount == (uint)mesh.Indices.Length;
                    if (positionsOnly && res.VertexBuffer.MappedData != null)
                    {
                        // Read existing GPU verts into scratch once… expensive. Prefer write Pos only via mapped ptr.
                        var mapped = (RTVertex*)res.VertexBuffer.MappedData;
                        for (int i = 0; i < n; i++)
                            mapped[i].Pos = mesh.Vertices[i].Position;
                    }
                    else
                    {
                        for (int i = 0; i < n; i++)
                        {
                            var v = mesh.Vertices[i];
                            scratch[i] = new RTVertex
                            {
                                Pos = v.Position,
                                Normal = v.PackedNormal,
                                UV = v.UV,
                                Tangent = v.PackedTangent,
                                Color = v.PackedColor,
                                BoneIndices = v.BoneIndices,
                                BoneWeights = v.BoneWeights
                            };
                        }
                        fixed (RTVertex* pV = scratch)
                            res.VertexBuffer.CopyFrom(pV, vSize);
                        if (!mesh.DynamicVertexStream)
                        {
                            fixed (uint* pI = mesh.Indices)
                                res.IndexBuffer.CopyFrom(pI, iSize);
                        }
                    }

                    res.IndexCount = (uint)mesh.Indices.Length;
                    _meshCache[(mesh, false)] = res;
                    return res;
                }

                if (_meshCache.TryGetValue((mesh, false), out var stale))
                {
                    DisposeImportedMesh(stale);
                    _meshCache.Remove((mesh, false));
                }
            }

            return GetOrImportMesh(mesh);
        }

        /// <summary>
        /// Creates GPU skinning buffers/BLAS on the main thread during Bake.
        /// Returns null on the render thread when the instance was not prewarmed (avoids
        /// CreateBLAS/SafeWaitIdle racing in-flight frame submits).
        /// </summary>
        public VulkanSkeletalInstance? GetOrCreateSkeletalInstance(SkeletalMeshComponent sk)
        {
            if (_skeletalInstanceCache.TryGetValue(sk, out var inst)) return inst;
            if (System.Threading.Thread.CurrentThread.ManagedThreadId != _mainThreadId)
            {
                EngineDiagnostics.PrintEditor($"[VulkanRT] Skeletal mesh (id={sk.Mesh?.MeshId}) was not prewarmed on the main thread — skipping render-thread GPU allocation.");
                return null;
            }
            var mesh = sk.Mesh!; var res = GetOrImportMesh(mesh);
            ulong vSize = (ulong)mesh.Vertices.Length * 64; // Force 64-byte stride
            
            var instLocal = new VulkanSkeletalInstance();
            for (int i = 0; i < 2; i++) {
                instLocal.SkinnedVertexBuffers[i] = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, 
                    vSize, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit | 
                    BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr | BufferUsageFlags.VertexBufferBit |
                    BufferUsageFlags.TransferDstBit | BufferUsageFlags.TransferSrcBit, 
                    MemoryPropertyFlags.DeviceLocalBit);
            }
            
            var scratchSize = _asManager.GetBLASBuildScratchSize((uint)mesh.Vertices.Length, (uint)mesh.Indices.Length);
            instLocal.ScratchBuffer = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, 
                scratchSize, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit, 
                MemoryPropertyFlags.DeviceLocalBit);

            SeedSkinnedBuffersFromBindPose(res.VertexBuffer, instLocal, copySize: vSize);

            if (mesh.Vertices.Length > 0 && mesh.Indices.Length >= 3 && !_rtTraceSuspended)
            {
                lock (_meshLock)
                {
                    if (_asManager.IsBlasFenceIdle())
                    {
                        instLocal.BLAS = _asManager.CreateBLAS(instLocal.CurrentBuffer.GetDeviceAddress(),
                            res.IndexBuffer.GetDeviceAddress(), (uint)mesh.Vertices.Length, (uint)mesh.Indices.Length, true);
                    }
                }
            }

            instLocal.PickReadbackBuffer = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice,
                vSize, BufferUsageFlags.TransferDstBit | BufferUsageFlags.StorageBufferBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            
            _skeletalInstanceCache[sk] = instLocal; return instLocal;
        }

        /// <summary>
        /// Returns GPU-skinned vertex positions in model-root space from the last completed skinning pass.
        /// </summary>
        public bool TryGetSkeletalPickPositions(SkeletalMeshComponent sk, out Vector3[]? modelRootPositions)
        {
            modelRootPositions = null;
            lock (_skeletalPickCacheLock)
            {
                if (_skeletalPickPositions.TryGetValue(sk, out var cached))
                {
                    modelRootPositions = cached;
                    return true;
                }
            }
            return false;
        }

        /// <summary>2s cap — infinite waits froze the editor after a bad RT reload.</summary>
        private const ulong RtFenceTimeoutNs = 2_000_000_000UL;

        /// <summary>
        /// Drain every RT frame slot before destroying TLAS/BLAS or building new BLAS.
        /// Dual-buffered TraceRays otherwise race a live TLAS destroy and hang the GPU.
        /// </summary>
        private bool WaitAllSubmittedRtFences()
        {
            bool ready = true;
            for (int i = 0; i < _rtFenceSubmitted.Length; i++)
            {
                if (!WaitForRtFenceIfSubmitted(i))
                    ready = false;
            }
            return ready;
        }

        /// <summary>
        /// Returns false when this slot's TraceRays is still on the GPU.
        /// Does not destroy or recreate the fence — that device-lost a live command buffer.
        /// </summary>
        private bool WaitForRtFenceIfSubmitted(int frameIdx)
        {
            if ((uint)frameIdx >= (uint)_rtFenceSubmitted.Length || !_rtFenceSubmitted[frameIdx])
                return true;

            var fence = _renderFences[frameIdx];
            if (_rtTraceSuspended)
            {
                // Hang / StopPlay path: poll only (do not block 2s every frame). Keep suspended —
                // ClearMeshCache clears it after AS teardown; clearing here raced DestroyBLAS.
                var status = _ctx.Vk.GetFenceStatus(_ctx.Device, fence);
                if (status != Result.Success)
                    return false;
                _rtFenceSubmitted[frameIdx] = false;
                return true;
            }

            var result = _ctx.Vk.WaitForFences(_ctx.Device, 1, &fence, true, RtFenceTimeoutNs);
            if (result != Result.Success)
            {
                // Leave the submit flagged. The next frame polls instead of waiting another 2s
                // and does not reset this fence while the GPU still owns the command buffer.
                EngineDiagnostics.PrintEditor($"[VulkanRT] RT fence wait failed ({result}, frame {frameIdx}) — TraceRays still running.");
                RtHangDiag.Dump($"RT fence timeout frame={frameIdx} result={result}");
                _rtTraceSuspended = true;
                _rtSuspendedByFenceTimeout = true;
                LastOutputIsHybrid = false;
                return false;
            }

            _rtFenceSubmitted[frameIdx] = false;
            return true;
        }

        private bool WaitAndResetRtFence(int frameIdx)
        {
            if ((uint)frameIdx >= (uint)_renderFences.Length)
                return false;

            if (!WaitForRtFenceIfSubmitted(frameIdx))
                return false;

            // Fences are created in the signaled state; always reset before recording/submitting.
            var fence = _renderFences[frameIdx];
            _ctx.Vk.ResetFences(_ctx.Device, 1, &fence);
            return true;
        }

        /// <summary>
        /// Wait for the latest completed GPU skinning pass, then refresh the CPU pick cache.
        /// Only waits on frame fences that have actually been submitted.
        /// </summary>
        public void RefreshSkeletalPickCacheForPick()
        {
            if (!EnableSkeletalPickGpuReadback)
                return;

            // Present-thread pick must not vkWaitForFences compute while overlapped
            // RenderECS may ResetFence the same slot.
            var renderer = GameRenderer.Current;
            if (renderer != null && (renderer.IsRenderTaskInFlight || !renderer.IsGpuFrameComplete()))
                return;

            if (_lastRasterSkinningFrameIdx >= 0)
            {
                // Prefer the raster manager that owns THIS RT — never wait on a tool preview's fences.
                var rm = VulkanRasterManager.FindForRt(this) ?? VulkanRasterManager.Instance;
                rm?.WaitForComputeGpuComplete(_lastRasterSkinningFrameIdx);
            }
            else if (_rtSubmitEver)
            {
                int frameIdx = Math.Clamp(_lastSubmittedRtFrameIdx, 0, _renderFences.Length - 1);
                WaitForRtFenceIfSubmitted(frameIdx);
            }

            ReadSkeletalPickCacheFromMappedBuffers();
        }

        private void ReadSkeletalPickCacheFromMappedBuffers()
        {
            lock (_skeletalPickCacheLock)
            {
                foreach (var (sk, inst) in _skeletalInstanceCache)
                {
                    if (sk.Mesh?.Vertices == null || inst.PickReadbackBuffer?.MappedData == null)
                        continue;

                    int count = sk.Mesh.Vertices.Length;
                    var positions = _skeletalPickPositions.TryGetValue(sk, out var existing) && existing.Length == count
                        ? existing
                        : new Vector3[count];

                    unsafe
                    {
                        var src = (RTVertex*)inst.PickReadbackBuffer.MappedData;
                        for (int i = 0; i < count; i++)
                            positions[i] = src[i].Pos;
                    }

                    _skeletalPickPositions[sk] = positions;
                }
            }
        }

        private static bool _loggedSkinnedSeedBuild;

        private void SeedSkinnedBuffersFromBindPose(VulkanBuffer sourceVertices, VulkanSkeletalInstance inst, ulong copySize)
        {
            if (!_loggedSkinnedSeedBuild)
            {
                EngineDiagnostics.PrintEditor("[VulkanRT] Skeletal seed build 2026-06-27-transfer-dst");
                _loggedSkinnedSeedBuild = true;
            }
            ExecuteOneTimeCommands(cmd =>
            {
                for (int i = 0; i < inst.SkinnedVertexBuffers.Length; i++)
                {
                    var region = new BufferCopy { SrcOffset = 0, DstOffset = 0, Size = copySize };
                    _ctx.Vk.CmdCopyBuffer(cmd, sourceVertices.Buffer, inst.SkinnedVertexBuffers[i].Buffer, 1, &region);
                }

                var barrier = new MemoryBarrier
                {
                    SType = StructureType.MemoryBarrier,
                    SrcAccessMask = AccessFlags.TransferWriteBit,
                    DstAccessMask = AccessFlags.VertexAttributeReadBit | AccessFlags.ShaderReadBit
                };
                VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 1, &barrier, 0, null, 0, null);
            });
        }

        public bool TryGetCachedSkeletalInstance(SkeletalMeshComponent sk, out VulkanSkeletalInstance? inst) =>
            _skeletalInstanceCache.TryGetValue(sk, out inst);

        public void PrewarmSkeletalInstancesForRegistry(ECSRegistry registry)
        {
            for (int i = 0; i < registry.EntityCount; i++)
            {
                if (!registry.EntityActive[i] || (registry.ComponentMask[i] & ECSRegistry.MaskRenderable) == 0)
                    continue;
                var sk = registry.Renderables[i].SkeletalComp;
                if (sk != null && registry.Renderables[i].IsSkeletal)
                    GetOrCreateSkeletalInstance(sk);
            }
            PruneSkeletalInstanceCache(registry);
        }

        private void PruneSkeletalInstanceCache(ECSRegistry registry)
        {
            var active = new HashSet<SkeletalMeshComponent>();
            for (int i = 0; i < registry.EntityCount; i++)
            {
                var sk = registry.Renderables[i].SkeletalComp;
                if (sk != null && registry.Renderables[i].IsSkeletal)
                    active.Add(sk);
            }

            var stale = new List<SkeletalMeshComponent>();
            foreach (var key in _skeletalInstanceCache.Keys)
            {
                if (!active.Contains(key))
                    stale.Add(key);
            }

            foreach (var key in stale)
            {
                _skeletalInstanceCache[key].Dispose();
                _skeletalInstanceCache.Remove(key);
                lock (_skeletalPickCacheLock)
                    _skeletalPickPositions.Remove(key);
            }
        }

        public void WaitForTextures(GameGraph graph)
        {
            var components = new List<NodeComponent>();
            CollectRenderablesRecursive(graph.Roots.Cast<GameObject>(), components);
            
            var textures = new HashSet<Tex2D>();
            foreach (var comp in components)
            {
                Mesh? mesh = (comp is StaticMeshComponent smc) ? smc.Mesh : (comp is SkeletalMeshComponent skmc) ? skmc.Mesh : null;
                Material? mat = (comp is StaticMeshComponent smc2) ? smc2.Material : (comp is SkeletalMeshComponent skmc2) ? skmc2.Material : null;
                if (mat is MaterialPBR pbr)
                {
                    if (pbr.AlbedoMap != null) textures.Add(pbr.AlbedoMap);
                    if (pbr.NormalMap != null) textures.Add(pbr.NormalMap);
                    if (pbr.MetallicMap != null) textures.Add(pbr.MetallicMap);
                    
                    // Glossiness Heuristic for collection
                    if (pbr.RoughnessMap == null && pbr.AlbedoMap != null && pbr.AlbedoMap.Path != null)
                    {
                        string path = pbr.AlbedoMap.Path;
                        string dir = Path.GetDirectoryName(path) ?? "";
                        string fn = Path.GetFileNameWithoutExtension(path);
                        string ext = Path.GetExtension(path);
                        
                        string glossPath = "";
                        if (fn.EndsWith("_Diffuse", StringComparison.OrdinalIgnoreCase)) glossPath = Path.Combine(dir, fn.Substring(0, fn.Length - 8) + "_Glossiness" + ext);
                        else if (fn.EndsWith("_Albedo", StringComparison.OrdinalIgnoreCase)) glossPath = Path.Combine(dir, fn.Substring(0, fn.Length - 7) + "_Glossiness" + ext);
                        else glossPath = Path.Combine(dir, fn + "_Glossiness" + ext);

                        if (ResourceManager.VFileExists(glossPath))
                        {
                            var glossTex = ResourceManager.LoadTexture(glossPath);
                            if (glossTex != null) textures.Add(glossTex);
                        }
                        else {
                             // Try __ variant just in case
                             string glossPath2 = glossPath.Replace("_Glossiness", "__Glossiness");
                             if (ResourceManager.VFileExists(glossPath2)) {
                                 var glossTex = ResourceManager.LoadTexture(glossPath2);
                                 if (glossTex != null) textures.Add(glossTex);
                             }
                        }
                    }

                    if (pbr.AOMap != null) textures.Add(pbr.AOMap);
                    if (pbr.EmissiveMap != null) textures.Add(pbr.EmissiveMap);
                }
                else if (mat is MaterialSimple simple)
                {
                    if (simple.DiffuseTexture != null) textures.Add(simple.DiffuseTexture);
                    if (simple.NormalMap != null) textures.Add(simple.NormalMap);
                }
                else if (mat is UserMaterial userMat)
                {
                    if (userMat.Textures != null)
                    {
                        foreach (var kvp in userMat.Textures)
                        {
                            if (kvp.Value != null) textures.Add(kvp.Value);
                        }
                    }
                }
            }

            var resolvedTextures = new HashSet<Tex2D>();
            foreach (var tex in textures)
            {
                var resolved = GetNonGuiTexture(tex);
                if (resolved != null)
                {
                    resolvedTextures.Add(resolved);
                }
            }

            foreach (var tex in resolvedTextures)
            {
                if (tex.IsLoading)
                    continue;
                GetOrImportTexture(tex);
            }
        }

        public void WaitForTexturesECS(ECSWorld world)
        {
            if (world?.Registry == null)
                return;

            var registry = world.Registry;
            var textures = new HashSet<Tex2D>();

            for (int i = 0; i < registry.EntityCount; i++)
            {
                if (registry.EntityActive[i] && (registry.ComponentMask[i] & ECSRegistry.MaskRenderable) != 0)
                {
                    var mat = registry.Renderables[i].Material;
                    if (mat is MaterialPBR pbr)
                    {
                        if (pbr.AlbedoMap != null) textures.Add(pbr.AlbedoMap);
                        if (pbr.NormalMap != null) textures.Add(pbr.NormalMap);
                        if (pbr.MetallicMap != null) textures.Add(pbr.MetallicMap);
                        if (pbr.RoughnessMap != null) textures.Add(pbr.RoughnessMap);
                        if (pbr.HeightMap != null) textures.Add(pbr.HeightMap);
                        if (pbr.AOMap != null) textures.Add(pbr.AOMap);
                        if (pbr.EmissiveMap != null) textures.Add(pbr.EmissiveMap);
                    }
                    else if (mat is UserMaterial userMat)
                    {
                        if (userMat.Textures != null)
                        {
                            foreach (var kvp in userMat.Textures)
                            {
                                if (kvp.Value != null) textures.Add(kvp.Value);
                            }
                        }
                    }
                }
            }

            var resolvedTextures = new HashSet<Tex2D>();
            foreach (var tex in textures)
            {
                var resolved = GetNonGuiTexture(tex);
                if (resolved != null)
                {
                    resolvedTextures.Add(resolved);
                }
            }

            foreach (var tex in resolvedTextures)
            {
                if (tex.IsLoading)
                    continue;
                GetOrImportTexture(tex);
            }
        }

        public List<int> CollectSceneData(GameGraph graph, List<(NodeComponent component, AccelerationStructureKHR blas, uint sbtOffset, uint mask, SkeletalMeshComponent? skeletal)> renderables)
        {
            var allComponents = new List<NodeComponent>(); CollectRenderablesRecursive(graph.Roots.Cast<GameObject>(), allComponents);
            var geometryInfos = new List<RTGeometryInfo>(); var geoIndices = new List<int>(); var materials = new List<RTMaterialData>();
            int currentBoneOffset = 0;
            foreach (var comp in allComponents) {
                Mesh? mesh = (comp is StaticMeshComponent smc) ? smc.Mesh : (comp is SkeletalMeshComponent skmc) ? skmc.Mesh : null;
                Material? mat = (comp is StaticMeshComponent smc2) ? smc2.Material : (comp is SkeletalMeshComponent skmc2) ? skmc2.Material : null;
                if (comp.Owner?.RenderKind == RenderKind.Raytraced)
                {
                    var rtMat = (comp is StaticMeshComponent smc3) ? smc3.RaytracedMaterial : (comp is SkeletalMeshComponent skmc4) ? skmc4.RaytracedMaterial : null;
                    if (rtMat != null)
                    {
                        mat = rtMat;
                    }
                }
                if (mesh == null) continue;
                AccelerationStructureKHR blas; ulong vertexAddress; int boneOffset = -1;
                uint sbtOffset = 0;
                if (comp is SkeletalMeshComponent skmc3_init && skmc3_init.Skeleton != null)
                {
                    sbtOffset = 1;
                }
                if (comp.Owner?.RenderKind == RenderKind.Raytraced && mat is UserMaterial userMat && !string.IsNullOrEmpty(userMat.VulkanChitSpvPath))
                {
                    uint customOffset = ResolveCustomChitSbtOffset(userMat.VulkanChitSpvPath);
                    if (customOffset != 0)
                        sbtOffset = customOffset;
                }
                bool isFullRt = comp.Owner?.RenderKind == RenderKind.Raytraced;
                if (comp is SkeletalMeshComponent skmc3 && skmc3.Skeleton != null) { 
                    var skInst = GetOrCreateSkeletalInstance(skmc3);
                    if (skInst == null)
                    {
                        GetOrImportMesh(mesh);
                        EnsureMeshBlas(mesh, highPriority: isFullRt);
                        var vMesh = GetOrImportMesh(mesh);
                        blas = vMesh.BLAS;
                        vertexAddress = vMesh.VertexBuffer.GetDeviceAddress();
                        renderables.Add((comp, blas, sbtOffset, isFullRt ? 0x01u : 0x02u, null));
                    }
                    else
                    {
                        blas = skInst.BLAS; 
                        vertexAddress = skInst.CurrentBuffer.GetDeviceAddress(); 
                        boneOffset = currentBoneOffset;
                        skmc3.BoneOffset = boneOffset;
                        if (skmc3.BoneMatrices != null && boneOffset >= 0 && boneOffset + BoneSlotsFor(skmc3) <= MAX_BONES)
                        {
                            int copyCount = Math.Min(skmc3.BoneMatrices.Length, BoneSlotsFor(skmc3));
                            Array.Copy(skmc3.BoneMatrices, 0, _boneMatrices, boneOffset, copyCount);
                            currentBoneOffset += BoneSlotsFor(skmc3);
                        }
                        renderables.Add((comp, blas, sbtOffset, isFullRt ? 0x01u : 0x02u, skmc3)); 
                    }
                }
                else 
                { 
                    GetOrImportMesh(mesh);
                    EnsureMeshBlas(mesh, highPriority: isFullRt);
                    var vMesh = GetOrImportMesh(mesh); 
                    blas = vMesh.BLAS; 
                    vertexAddress = vMesh.VertexBuffer.GetDeviceAddress(); 
                    renderables.Add((comp, blas, sbtOffset, isFullRt ? 0x01u : 0x02u, null)); 
                }
                int flags = 0; // BIT 0: Invert Roughness (Glossiness)
                int matIdx = materials.Count;
                if (mat is MaterialPBR pbr)
                {
                    int albedoIdx = GetOrImportTexture(pbr.AlbedoMap);
                    int rMapIdx = GetOrImportTexture(pbr.RoughnessMap);

                    if (rMapIdx < 0 && pbr.AlbedoMap != null && pbr.AlbedoMap.Path != null)
                    {
                        string path = pbr.AlbedoMap.Path;
                        string dir = Path.GetDirectoryName(path) ?? "";
                        string fn = Path.GetFileNameWithoutExtension(path);
                        string ext = Path.GetExtension(path);
                        
                        string glossPath = "";
                        if (fn.EndsWith("_Diffuse", StringComparison.OrdinalIgnoreCase)) glossPath = Path.Combine(dir, fn.Substring(0, fn.Length - 8) + "_Glossiness" + ext);
                        else if (fn.EndsWith("_Albedo", StringComparison.OrdinalIgnoreCase)) glossPath = Path.Combine(dir, fn.Substring(0, fn.Length - 7) + "_Glossiness" + ext);
                        else glossPath = Path.Combine(dir, fn + "_Glossiness" + ext);

                        if (ResourceManager.VFileExists(glossPath))
                        {
                            var glossTex = ResourceManager.LoadTexture(glossPath);
                            if (glossTex != null)
                            {
                                rMapIdx = GetOrImportTexture(glossTex);
                                flags |= 1; // Invert Roughness
                            }
                        }
                        else {
                             string glossPath2 = glossPath.Replace("_Glossiness", "__Glossiness");
                             if (ResourceManager.VFileExists(glossPath2)) {
                                 var glossTex = ResourceManager.LoadTexture(glossPath2);
                                 if (glossTex != null) {
                                     rMapIdx = GetOrImportTexture(glossTex);
                                     flags |= 1;
                                 }
                             }
                        }
                    }

                    if (pbr.LightmapMap != null)
                    {
                        flags |= MaterialFlags.HasLightmap;
                    }

                    materials.Add(new RTMaterialData { 
                        AlbedoColor = pbr.AlbedoColor, 
                        EmissiveColor = pbr.EmissiveColor,
                        Metallic = pbr.Metallic, 
                        Roughness = pbr.Roughness, 
                        AO = pbr.AO, 
                        AlbedoMapIdx = albedoIdx, 
                        NormalMapIdx = GetOrImportTexture(pbr.NormalMap), 
                        MetallicMapIdx = GetOrImportTexture(pbr.MetallicMap), 
                        RoughnessMapIdx = rMapIdx >= 0 ? rMapIdx : GetOrImportTexture(pbr.RoughnessMap), 
                        AOMapIdx = GetOrImportTexture(pbr.AOMap), 
                        Flags = flags,
                        EmissiveMapIdx = GetOrImportTexture(pbr.EmissiveMap),
                        LightmapMapIdx = GetOrImportTexture(pbr.LightmapMap)
                    });
                }
                else if (mat is MaterialSimple simple)
                {
                    materials.Add(new RTMaterialData { AlbedoColor = simple.Color, Metallic = 0.0f, Roughness = 0.5f, AO = 1, AlbedoMapIdx = GetOrImportTexture(simple.DiffuseTexture), NormalMapIdx = GetOrImportTexture(simple.NormalMap), MetallicMapIdx = -1, RoughnessMapIdx = -1, AOMapIdx = -1, EmissiveMapIdx = -1 });
                }
                else if (mat is UserMaterial rtUserMat)
                {
                    int albedoMapIdx = -1;
                    if (rtUserMat.Textures.TryGetValue("AlbedoMap", out var texVal) && texVal != null)
                    {
                        albedoMapIdx = GetOrImportTexture(texVal);
                    }
                    else if (rtUserMat.Textures.TryGetValue("uAlbedoMap", out texVal) && texVal != null)
                    {
                        albedoMapIdx = GetOrImportTexture(texVal);
                    }
                    else
                    {
                        foreach (var kvp in rtUserMat.Textures)
                        {
                            if (kvp.Value != null && (kvp.Key.Contains("Albedo") || kvp.Key.Contains("Diffuse") || kvp.Key.Contains("tex") || kvp.Key.Contains("Tex")))
                            {
                                albedoMapIdx = GetOrImportTexture(kvp.Value);
                                break;
                            }
                        }
                        if (albedoMapIdx == -1 && rtUserMat.Textures.Count > 0)
                        {
                            foreach (var kvp in rtUserMat.Textures)
                            {
                                if (kvp.Value != null)
                                {
                                    albedoMapIdx = GetOrImportTexture(kvp.Value);
                                    break;
                                }
                            }
                        }
                    }

                    materials.Add(new RTMaterialData
                    {
                        AlbedoColor = Vector4.One,
                        EmissiveColor = Vector3.Zero,
                        Metallic = 0.0f,
                        Roughness = 0.5f,
                        AO = 1.0f,
                        AlbedoMapIdx = albedoMapIdx,
                        NormalMapIdx = -1,
                        MetallicMapIdx = -1,
                        RoughnessMapIdx = -1,
                        AOMapIdx = -1,
                        EmissiveMapIdx = -1,
                        Flags = MaterialFlags.CustomGraph
                    });
                }
                else materials.Add(new RTMaterialData { AlbedoColor = Vector4.One, Metallic = 0.0f, Roughness = 0.5f, AO = 1, AlbedoMapIdx = -1, NormalMapIdx = -1, MetallicMapIdx = -1, RoughnessMapIdx = -1, AOMapIdx = -1, EmissiveMapIdx = -1 });
                VulkanMeshResource imported = GetOrImportMesh(mesh);
                bool split = comp is not SkeletalMeshComponent
                    && imported.Chunks is { Length: > 1 };
                if (!split)
                {
                    int geoIdx = geometryInfos.Count;
                    geometryInfos.Add(new RTGeometryInfo { VertexAddress = vertexAddress, IndexAddress = imported.IndexBuffer.GetDeviceAddress(), MaterialIdx = matIdx, BoneOffset = boneOffset, IndexCount = (int)mesh.Indices.Length, VertexCount = mesh.Vertices?.Length ?? 0 });
                    geoIndices.Add(geoIdx);
                }
                else
                {
                    uint mask = isFullRt ? 0x01u : 0x02u;
                    bool wroteChunk = false;
                    for (int c = 0; c < imported.Chunks!.Length; c++)
                    {
                        MeshBlasChunk chunk = imported.Chunks[c];
                        if (chunk.Blas.Handle == 0)
                            continue;
                        if (!wroteChunk)
                        {
                            renderables[^1] = (comp, chunk.Blas, sbtOffset, mask, null);
                            wroteChunk = true;
                        }
                        else
                            renderables.Add((comp, chunk.Blas, sbtOffset, mask, null));
                        int geoIdx = geometryInfos.Count;
                        geometryInfos.Add(new RTGeometryInfo
                        {
                            VertexAddress = vertexAddress,
                            IndexAddress = chunk.IndexBuffer!.GetDeviceAddress(),
                            MaterialIdx = matIdx,
                            BoneOffset = boneOffset,
                            IndexCount = (int)chunk.IndexCount,
                            VertexCount = mesh.Vertices?.Length ?? 0
                        });
                        geoIndices.Add(geoIdx);
                    }
                    if (!wroteChunk)
                    {
                        int geoIdx = geometryInfos.Count;
                        geometryInfos.Add(new RTGeometryInfo { VertexAddress = vertexAddress, IndexAddress = imported.IndexBuffer.GetDeviceAddress(), MaterialIdx = matIdx, BoneOffset = boneOffset, IndexCount = (int)mesh.Indices.Length, VertexCount = mesh.Vertices?.Length ?? 0 });
                        geoIndices.Add(geoIdx);
                    }
                }
            }
            if (materials.Count > 0) { ulong size = (ulong)(materials.Count * sizeof(RTMaterialData)); if (_materialBuffer == null || _materialBuffer.Size < size) { _materialBuffer?.Dispose(); _materialBuffer = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, size, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit); } fixed (void* pM = materials.ToArray()) _materialBuffer.CopyFrom(pM, size); }
            if (geometryInfos.Count > 0) { ulong size = (ulong)(geometryInfos.Count * sizeof(RTGeometryInfo)); if (_geometryBuffer == null || _geometryBuffer.Size < size) { _geometryBuffer?.Dispose(); _geometryBuffer = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, size, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit); } fixed (void* pG = geometryInfos.ToArray()) _geometryBuffer.CopyFrom(pG, size); }
            _lastBoneUploadCount = currentBoneOffset;
            return geoIndices;
        }

        private void CollectRenderablesRecursive(IEnumerable<GameObject> nodes, List<NodeComponent> list) { foreach (var node in nodes) { if (node is GraphNode gn) { if (!gn.IsActive || !gn.IsVisible) continue; foreach (var comp in gn.Components) { if (comp.IsEnabled && (gn.RenderKind == RenderKind.Raytraced || gn.RenderKind == RenderKind.RasterizerRT) && (comp is StaticMeshComponent || comp is SkeletalMeshComponent)) list.Add(comp); } CollectRenderablesRecursive(gn.Children, list); } } }

        public void CollectLights(GameGraph graph, System.Collections.Generic.List<GameLight3D> result) { foreach (var root in graph.Roots) CollectLightsRecursive(root, result); }
        private void CollectLightsRecursive(GameObject node, List<GameLight3D> result)
        {
            if (node is GraphNode gn)
            {
                if (!gn.IsActive || !gn.IsVisible) return;
                foreach (var component in gn.Components)
                    if (component is GameLight3D light && light.IsEnabled && light.IsActive) result.Add(light);
                foreach (var child in gn.Children) CollectLightsRecursive(child, result);
            }
        }

        private uint FindMemoryType(uint typeFilter, MemoryPropertyFlags properties) { _ctx.Vk.GetPhysicalDeviceMemoryProperties(_ctx.PhysicalDevice, out var memProperties); for (uint i = 0; i < memProperties.MemoryTypeCount; i++) if ((typeFilter & (1 << (int)i)) != 0 && (memProperties.MemoryTypes[(int)i].PropertyFlags & properties) == properties) return i; throw new Exception("Suitable memory type not found."); }

        public void BeginFrame()
        {
            int frameIdx = GameRenderer.FrameIndex;
            if (!WaitAndResetRtFence(frameIdx))
                return;
            var _renderCommandBuffer = _commandBuffers[frameIdx];
            _ctx.Vk.ResetCommandBuffer(_renderCommandBuffer, CommandBufferResetFlags.None);
            var beginInfo = new CommandBufferBeginInfo { SType = StructureType.CommandBufferBeginInfo, Flags = CommandBufferUsageFlags.OneTimeSubmitBit };
            _ctx.Vk.BeginCommandBuffer(_renderCommandBuffer, &beginInfo);
        }

        public void UpdateLightBuffer(System.Collections.Generic.IEnumerable<GameLight3D> lights)
        {
            var lightList = lights.ToList();
            OrderLightsNearest(lightList, CurrentCamPos);
            int lightCount = Math.Min(lightList.Count, 16);
            for (int i = 0; i < lightCount; i++)
            {
                var l = lightList[i];
                _lightArray[i] = BuildRTLightFromComponent(l, l.CastShadows ? i : -1, Matrix4.Identity, Matrix4.Identity);
            }
            ClearUnusedLights(lightCount);
            UploadLightBuffer();
        }

        public void UpdateLightBuffer(ECSRegistry registry)
        {
            const float celestialSentinel = -7777f;
            var gathered = new List<RTLight>();

            for (int i = 0; i < registry.EntityCount; i++)
            {
                if (!registry.EntityActive[i] || (registry.ComponentMask[i] & ECSRegistry.MaskLight) == 0)
                    continue;
                var l = registry.Lights[i];
                if (l.Intensity <= 1e-5f)
                    continue;
                var t = registry.Transforms[i];
                var built = BuildRTLightFromEcs(l, t.WorldMatrix);
                if (l.SourceRadius == celestialSentinel)
                    built.Type = (int)Light3DType.Directional;
                gathered.Add(built);
            }

            OrderRtLightsNearest(gathered, CurrentCamPos);
            int count = Math.Min(gathered.Count, 16);
            for (int i = 0; i < count; i++)
                _lightArray[i] = gathered[i];
            ClearUnusedLights(count);
            UploadLightBuffer();
        }

        /// <summary>
        /// Slots 0 and 1 are the shadow lights: one directional, then the locals closest to the camera.
        /// The shader traces only those two. The rest of the buffer still lights, without a shadow ray.
        /// </summary>
        private static void OrderLightsNearest(List<GameLight3D> lights, Vector3 camPos)
        {
            if (lights.Count <= 1)
                return;
            int sun = -1;
            int nearA = -1;
            int nearB = -1;
            float dA = float.MaxValue;
            float dB = float.MaxValue;
            for (int i = 0; i < lights.Count; i++)
            {
                GameLight3D light = lights[i];
                if (light.Type == Light3DType.Directional)
                {
                    if (sun < 0)
                        sun = i;
                    continue;
                }
                float d = ((light.Owner?.WorldPosition ?? Vector3.Zero) - camPos).LengthSquared;
                if (d < dA)
                {
                    dB = dA;
                    nearB = nearA;
                    dA = d;
                    nearA = i;
                }
                else if (d < dB)
                {
                    dB = d;
                    nearB = i;
                }
            }
            var shadow = new List<int>(2);
            if (sun >= 0) shadow.Add(sun);
            if (nearA >= 0) shadow.Add(nearA);
            if (shadow.Count < 2 && nearB >= 0) shadow.Add(nearB);
            PlaceShadowLightsFirst(lights, shadow, l => (l.Owner?.WorldPosition ?? Vector3.Zero - camPos).LengthSquared);
        }

        private static void OrderRtLightsNearest(List<RTLight> lights, Vector3 camPos)
        {
            if (lights.Count <= 1)
                return;
            int sun = -1;
            int nearA = -1;
            int nearB = -1;
            float dA = float.MaxValue;
            float dB = float.MaxValue;
            for (int i = 0; i < lights.Count; i++)
            {
                RTLight light = lights[i];
                if (light.Type == (int)Light3DType.Directional)
                {
                    if (sun < 0)
                        sun = i;
                    continue;
                }
                float d = (light.Position - camPos).LengthSquared;
                if (d < dA)
                {
                    dB = dA;
                    nearB = nearA;
                    dA = d;
                    nearA = i;
                }
                else if (d < dB)
                {
                    dB = d;
                    nearB = i;
                }
            }
            var shadow = new List<int>(2);
            if (sun >= 0) shadow.Add(sun);
            if (nearA >= 0) shadow.Add(nearA);
            if (shadow.Count < 2 && nearB >= 0) shadow.Add(nearB);
            PlaceShadowLightsFirst(lights, shadow, l => (l.Position - camPos).LengthSquared);
        }

        private static void PlaceShadowLightsFirst<T>(List<T> lights, List<int> shadow, Func<T, float> distanceSq)
        {
            var used = new HashSet<int>(shadow);
            var ordered = new List<T>(lights.Count);
            for (int i = 0; i < shadow.Count; i++)
                ordered.Add(lights[shadow[i]]);
            var rest = new List<int>();
            for (int i = 0; i < lights.Count; i++)
            {
                if (!used.Contains(i))
                    rest.Add(i);
            }
            rest.Sort((a, b) => distanceSq(lights[a]).CompareTo(distanceSq(lights[b])));
            for (int i = 0; i < rest.Count; i++)
                ordered.Add(lights[rest[i]]);
            lights.Clear();
            lights.AddRange(ordered);
        }

        private static int ComputeShadowPad2(Light3DType type, int shadowMapIdx)
        {
            if (shadowMapIdx < 0)
                return 0;

            if (GameRenderer.EnableVirtualShadowMaps)
            {
                // Transparent Path casters need RGB transmittance cubes — VSM is depth-only.
                if (GameRenderer.ForceTraditionalPointShadowCubes && type == Light3DType.Point)
                    return 0;

                if (GameRenderer.VsmPointLightsOnly)
                {
                    if (type == Light3DType.Point)
                        return 1;
                    if (type == Light3DType.Directional && GameRenderer.EnableDirectionalCSM)
                        return 3;
                    return 0;
                }
                if (type == Light3DType.Directional && GameRenderer.EnableDirectionalCSM)
                    return 3;
                return 1;
            }

            if (type == Light3DType.Directional && GameRenderer.EnableDirectionalCSM)
                return 3;
            return 0;
        }

        private static RTLight BuildRTLight(
            Vector3 position,
            Vector3 color,
            float intensity,
            float range,
            Vector3 direction,
            Light3DType type,
            float innerAngle,
            float outerAngle,
            int shadowMapIdx,
            Matrix4 shadowView,
            Matrix4 shadowProj,
            bool enableVolumetric,
            bool hasSpecular,
            int shadowResolution = 0,
            float sourceRadius = 0f,
            bool softShadows = false,
            SoftShadowsQuality softQuality = SoftShadowsQuality.Mid,
            float shadowBias = 0f)
        {
            float invRes = shadowResolution > 0 ? 1.0f / shadowResolution : 0.0f;
            int pad2 = ComputeShadowPad2(type, shadowMapIdx);
            if (pad2 == 2)
            {
                // Match raster CSM: this light's resolution, capped by Settings Shadow Quality.
                int res = EngineSettings.ResolveShadowMapPixels(Light3DType.Directional, shadowResolution);
                invRes = 1.0f / res;
            }
            // Shaders expect cos(inner/outer) and a unit direction (spot cone + dir lights).
            float innerRad = innerAngle * (MathF.PI / 180f);
            float outerRad = outerAngle * (MathF.PI / 180f);
            Vector3 dir = direction;
            float dirLenSq = dir.LengthSquared;
            if (dirLenSq > 1e-12f)
                dir *= 1f / MathF.Sqrt(dirLenSq);
            // Celestial sentinel must not become a penumbra radius.
            float radius = sourceRadius > 0f && sourceRadius < 1000f ? sourceRadius : 0f;
            // PadRadius2 → GLSL _padRadius1 (soft tier). PadRadius3 → _padRadius2 (ShadowBias m).
            float softTier = 0f;
            if (softShadows)
            {
                softTier = softQuality switch
                {
                    SoftShadowsQuality.Low => 1f,
                    SoftShadowsQuality.Mid => 2f,
                    SoftShadowsQuality.High => 3f,
                    _ => 2f
                };
            }
            return new RTLight
            {
                ShadowView = shadowView,
                ShadowProj = shadowProj,
                Position = position,
                Intensity = intensity,
                Color = color,
                Range = range,
                Direction = dir,
                Type = (int)type,
                InnerAngle = MathF.Cos(innerRad),
                OuterAngle = MathF.Cos(outerRad),
                ShadowMapIdx = shadowMapIdx,
                IsVolumetric = enableVolumetric ? 1 : 0,
                HasSpecular = hasSpecular ? 1 : 0,
                ShadowTexelSizeX = invRes,
                ShadowTexelSizeY = invRes,
                Pad2 = pad2,
                SourceRadius = radius,
                PadRadius2 = softTier,
                PadRadius3 = shadowBias > 1e-6f ? shadowBias : 0f,
            };
        }

        private static RTLight BuildRTLightFromEcs(ELight l, Matrix4 worldMatrix)
        {
            var built = BuildRTLight(
                worldMatrix.ExtractTranslation(),
                l.Color,
                l.Intensity,
                l.Range,
                l.Direction,
                l.Type,
                l.InnerAngle,
                l.OuterAngle,
                l.ShadowMapIdx,
                l.ShadowView,
                l.ShadowProj,
                l.EnableVolumetric,
                l.HasSpecular,
                l.CastShadows
                    ? EngineSettings.ResolveShadowMapPixels(l.Type, l.ShadowResolution > 0 ? l.ShadowResolution : 1024)
                    : 0,
                l.SourceRadius,
                l.SoftShadows,
                l.SoftShadowsQuality,
                // Same default as directional lights: a 0 bias self-shadows at contact edges (light leaks).
                l.ShadowBias > 1e-6f ? l.ShadowBias : 0.005f);
            if (l.Type == Light3DType.Point && l.Mobility == LightMobility.Static && l.CastShadows && built.Pad2 == 0)
                built.PadRadius = 1f;
            return built;
        }

        private static RTLight BuildRTLightFromComponent(GameLight3D l, int shadowMapIdx, Matrix4 shadowView, Matrix4 shadowProj)
        {
            return BuildRTLight(
                l.Owner?.WorldPosition ?? Vector3.Zero,
                l.Color,
                l.Intensity,
                l.Range,
                l.Direction,
                l.Type,
                l.InnerAngle,
                l.OuterAngle,
                shadowMapIdx,
                shadowView,
                shadowProj,
                l.EnableVolumetric,
                l.HasSpecular,
                l.CastShadows
                    ? EngineSettings.ResolveShadowMapPixels(l.Type, l.ShadowResolution > 0 ? l.ShadowResolution : 1024)
                    : 0,
                l.SourceRadius,
                l.Smooth,
                l.SoftShadowsQuality,
                // Same default as directional lights: a 0 bias self-shadows at contact edges (light leaks).
                l.ShadowBias > 1e-6f ? l.ShadowBias : 0.005f);
        }

        private void ClearUnusedLights(int activeCount)
        {
            for (int i = activeCount; i < 16; i++)
                _lightArray[i] = new RTLight { ShadowMapIdx = -1, ShadowView = Matrix4.Identity, ShadowProj = Matrix4.Identity };
        }

        private void UploadLightBuffer()
        {
            const int maxLights = 16;
            if (_lightBuffer == null || _lightBuffer.Size < (ulong)(maxLights * sizeof(RTLight)))
            {
                _lightBuffer?.Dispose();
                _lightBuffer = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, (ulong)(maxLights * sizeof(RTLight)), BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
                UpdateDescriptors();
            }
            fixed (RTLight* pL = _lightArray) _lightBuffer.CopyFrom(pL, (ulong)(maxLights * sizeof(RTLight)));
        }

        public void EndFrame()
        {
            var _renderCommandBuffer = _commandBuffers[GameRenderer.FrameIndex];
            var _renderFence = _renderFences[GameRenderer.FrameIndex];
            _ctx.Vk.EndCommandBuffer(_renderCommandBuffer);
            _ctx.SafeSubmit(_renderCommandBuffer, _renderFence);
        }

        public void Render(GameGraph graph, Matrix4 view, Matrix4 proj, Vector3 camPos, float near = 0.1f, float far = 1000.0f)
        {
            CurrentCamPos = camPos;
            var _renderCommandBuffer = _commandBuffers[GameRenderer.FrameIndex];
            var _renderFence = _renderFences[GameRenderer.FrameIndex];
            int frameIdx = GameRenderer.FrameIndex;
            WaitForTextures(graph);

            bool pipelineNeedsRecreate = false;
            var customPaths = new List<string>();
            foreach (var root in graph.Roots)
            {
                CollectCustomChitPathsRecursive(root, customPaths);
            }
            foreach (var path in customPaths)
            {
                if (!_customChitShaders.Contains(path))
                {
                    _customChitShaders.Add(path);
                    pipelineNeedsRecreate = true;
                }
            }
            if (WantSerRaygen() != _rtPipelineUsesSer)
                pipelineNeedsRecreate = true;
            if (pipelineNeedsRecreate)
            {
                RecreateRTPipeline();
            }

            var renderables = new List<(NodeComponent component, AccelerationStructureKHR blas, uint sbtOffset, uint mask, SkeletalMeshComponent? skeletal)>(); 
            var geoIndices = CollectSceneData(graph, renderables);
            ulong boneCapacity = (ulong)(MAX_BONES * sizeof(Matrix4));
            if (_boneBuffer == null || _boneBuffer.Size < boneCapacity)
                _boneBuffer = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, boneCapacity, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            int uploadCount = Math.Max(_lastBoneUploadCount, 1);
            ulong boneUploadBytes = (ulong)(uploadCount * sizeof(Matrix4));
            fixed (Matrix4* pB = _boneMatrices) _boneBuffer.CopyFrom(pB, boneUploadBytes);

            var beginInfo = new CommandBufferBeginInfo { SType = StructureType.CommandBufferBeginInfo, Flags = CommandBufferUsageFlags.OneTimeSubmitBit };
            _ctx.Vk.BeginCommandBuffer(_renderCommandBuffer, &beginInfo);

            // 1. Process Skeletal Animation (Skinning & BLAS Updates) — ray-traced skeletal only;
            // raster-only skinning runs on the async compute queue (see RecordRasterSkeletalSkinning).
            var activeSkeletal = renderables.Where(r => r.skeletal != null && r.mask != 0).ToList();
            if (activeSkeletal.Count > 0)
            {
                // A. Compute Skinning
                _skinningSetIndex = 0;
                var processed = new HashSet<SkeletalMeshComponent>();
                foreach (var r in activeSkeletal)
                {
                    var sk = r.skeletal!;
                    if (!processed.Add(sk)) continue;
                    if (sk.BoneOffset < 0) continue;
                    if (!_skeletalInstanceCache.TryGetValue(sk, out var inst)) continue;

                    // Raster CB already recorded this frame's skin into CurrentBuffer (vis + rain
                    // height baked that address). A second ping-pong here clobbers the skinning
                    // descriptor set so the raster dispatch writes the other slot, and rain reads
                    // the bind-pose seed.
                    if (inst.LastRasterSkinFrame == GameRenderer.FrameCount)
                        continue;
                    
                    // Toggle Buffer (Only once per component)
                    inst.CurrentBufferIndex = (inst.CurrentBufferIndex + 1) % 2;
                    var mesh = sk.Mesh!;
                    var vIn = GetOrImportMesh(mesh).VertexBuffer;
                    var vOut = inst.CurrentBuffer;

                    if (_skinningSetIndex >= SkinningSetsPerFrame)
                    {
                        EngineDiagnostics.PrintEditor("[VulkanRT] Too many skeletal instances for skinning descriptors this frame — skipping one.");
                        continue;
                    }

                    var ds = _skinningDescriptorSets[frameIdx * SkinningSetsPerFrame + _skinningSetIndex];
                    _skinningSetIndex++;
                    
                    var bInfoIn = new DescriptorBufferInfo { Buffer = vIn.Buffer, Offset = 0, Range = vIn.Size };
                    var bInfoOut = new DescriptorBufferInfo { Buffer = vOut.Buffer, Offset = 0, Range = vOut.Size };
                    var bInfoBone = new DescriptorBufferInfo { Buffer = _boneBuffer.Buffer, Offset = 0, Range = _boneBuffer.Size };

                    var writes = stackalloc WriteDescriptorSet[3];
                    writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &bInfoIn };
                    writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &bInfoOut };
                    writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &bInfoBone };
                    _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 3, writes, 0, null);

                    _ctx.Vk.CmdBindPipeline(_renderCommandBuffer, PipelineBindPoint.Compute, _skinningPipeline);
                    _ctx.Vk.CmdBindDescriptorSets(_renderCommandBuffer, PipelineBindPoint.Compute, _skinningPipelineLayout, 0, 1, &ds, 0, null);

                    var push = new SkinningPushConstants { VertexCount = (uint)mesh.Vertices.Length, BoneOffset = (uint)sk.BoneOffset };
                    _ctx.Vk.CmdPushConstants(_renderCommandBuffer, _skinningPipelineLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(SkinningPushConstants), &push);
                    _ctx.Vk.CmdDispatch(_renderCommandBuffer, (push.VertexCount + 255) / 256, 1, 1);
                }

                var pickCopyBarrier = new MemoryBarrier
                {
                    SType = StructureType.MemoryBarrier,
                    SrcAccessMask = AccessFlags.ShaderWriteBit,
                    DstAccessMask = AccessFlags.TransferReadBit
                };
                if (EnableSkeletalPickGpuReadback)
                {
                    VulkanSync.SubmitBarriers(_ctx.Vk, _renderCommandBuffer, 0, 1, &pickCopyBarrier, 0, null, 0, null);

                    processed.Clear();
                    foreach (var r in activeSkeletal)
                    {
                        var sk = r.skeletal!;
                        if (!processed.Add(sk)) continue;
                        if (!_skeletalInstanceCache.TryGetValue(sk, out var inst) || inst.PickReadbackBuffer == null)
                            continue;
                        if (inst.LastRasterSkinFrame == GameRenderer.FrameCount)
                            continue;

                        var mesh = sk.Mesh!;
                        ulong copySize = (ulong)mesh.Vertices.Length * 64;
                        var region = new BufferCopy { SrcOffset = 0, DstOffset = 0, Size = copySize };
                        _ctx.Vk.CmdCopyBuffer(_renderCommandBuffer, inst.CurrentBuffer.Buffer, inst.PickReadbackBuffer.Buffer, 1, &region);
                    }
                }
                
                // Barrier for AS build read
                var asBarrierComp = new MemoryBarrier { SType = StructureType.MemoryBarrier, SrcAccessMask = AccessFlags.ShaderWriteBit | (EnableSkeletalPickGpuReadback ? AccessFlags.TransferWriteBit : 0), DstAccessMask = AccessFlags.AccelerationStructureReadBitKhr | AccessFlags.VertexAttributeReadBit };
                VulkanSync.SubmitBarriers(_ctx.Vk, _renderCommandBuffer, 0, 1, &asBarrierComp, 0, null, 0, null);


                // B. BLAS Build (ANIMATED)
                processed.Clear();
                foreach (var r in activeSkeletal)
                {
                    var sk = r.skeletal!;
                    if (!processed.Add(sk)) continue;
                    
                    var inst = _skeletalInstanceCache[sk];

                    var mesh = sk.Mesh!;
                    _asManager.CmdBuildSkeletalBLAS(_renderCommandBuffer, inst.BLAS, inst.CurrentBuffer.GetDeviceAddress(), (uint)mesh.Vertices.Length, (uint)mesh.Indices.Length, GetOrImportMesh(mesh).IndexBuffer.GetDeviceAddress(), inst.ScratchBuffer);
                }

                // Barrier: BLAS Write -> TLAS Read
                var asBarrier = new MemoryBarrier { SType = StructureType.MemoryBarrier, SrcAccessMask = AccessFlags.AccelerationStructureWriteBitKhr, DstAccessMask = AccessFlags.AccelerationStructureReadBitKhr };
                VulkanSync.SubmitBarriers(_ctx.Vk, _renderCommandBuffer, 0, 1, &asBarrier, 0, null, 0, null);
            }

            // C. TLAS Build
            int graphFrame = GameRenderer.FrameIndex;
            _rtGeometryCount = geoIndices.Count;
            if (_asManager.IsBlasFenceIdle())
                _asManager.CmdBuildTLAS(_renderCommandBuffer, renderables, geoIndices, graphFrame);
            UpdateDescriptors(graphFrame);
            
            // D. Main Image Barriers
            var barriers = stackalloc ImageMemoryBarrier[3];
            // Use General -> General to preserve raster data
            barriers[0] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = _renderColorImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit, DstAccessMask = AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit };
            barriers[1] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.ShaderReadOnlyOptimal, NewLayout = ImageLayout.ShaderReadOnlyOptimal, Image = _renderDepthImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit, DstAccessMask = AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit };
            barriers[2] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = _rayResultImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.None, DstAccessMask = AccessFlags.ShaderWriteBit };
            VulkanSync.SubmitBarriers(_ctx.Vk, _renderCommandBuffer, 0, 0, null, 0, null, 3, barriers);

            // E. Light Buffer Update
            var activeLightsForGraph = new List<GameLight3D>();
            CollectLights(graph, activeLightsForGraph);
            OrderLightsNearest(activeLightsForGraph, camPos);
            int lightCount = Math.Min(activeLightsForGraph.Count, 16);
            for (int i = 0; i < lightCount; i++)
            {
                var l = activeLightsForGraph[i];
                _lightArray[i] = BuildRTLightFromComponent(l, l.CastShadows ? i : -1, Matrix4.Identity, Matrix4.Identity);
            }
            ClearUnusedLights(lightCount);
            UploadLightBuffer();

            // F. Ray Tracing Pass
            if (geoIndices.Count > 0 && _rayResultView.Handle != 0) 
            {
                _ctx.Vk.CmdBindPipeline(_renderCommandBuffer, PipelineBindPoint.RayTracingKhr, _rtPipeline);
                BindRtTraceDescriptorSets(_renderCommandBuffer, GameRenderer.FrameIndex);

                var invView = Matrix4.Invert(view);
                var camForward = -invView.Column2.Xyz;
                var zRemap = Matrix4.CreateScale(1, 1, 0.5f) * Matrix4.CreateTranslation(0, 0, 0.5f);
                var vProj = proj * zRemap;

                var constants = new RTConstants { 
                    InvView = invView, 
                    InvProj = Matrix4.Invert(vProj), 
                    CamPos = new Vector4(camPos, 1.0f), 
                    LightCount = lightCount,
                    LightBufferAddress = _lightBuffer.GetDeviceAddress(),
                    MaterialBufferAddress = _materialBuffer?.GetDeviceAddress() ?? 0, 
                    GeometryBufferAddress = _geometryBuffer?.GetDeviceAddress() ?? 0, 
                    BoneBufferAddress = _boneBuffer?.GetDeviceAddress() ?? 0 
                };
                constants.ApplyRtSettings();
                constants.GeometryCount = _rtGeometryCount;
                _ctx.Vk.CmdPushConstants(_renderCommandBuffer, _pipelineLayout, ShaderStageFlags.RaygenBitKhr | ShaderStageFlags.ClosestHitBitKhr | ShaderStageFlags.MissBitKhr, 0, (uint)sizeof(RTConstants), &constants);
                fixed (StridedDeviceAddressRegionKHR* pRaygen = &_raygenRegion) fixed (StridedDeviceAddressRegionKHR* pMiss = &_missRegion) fixed (StridedDeviceAddressRegionKHR* pHit = &_hitRegion) fixed (StridedDeviceAddressRegionKHR* pCallable = &_callableRegion) { _ctx.RTPipeline.CmdTraceRays(_renderCommandBuffer, pRaygen, pMiss, pHit, pCallable, (uint)_renderWidth, (uint)_renderHeight, 1); }

                ApplyRtPostFilters(_renderCommandBuffer, view, vProj, camPos, camForward);
                
                ComposeHybrid(_renderCommandBuffer, proj, near, far);
                RenderHybridParticleOverlay(_renderCommandBuffer, view, proj);
            }
            else
            {
                // If no RT geometry, still need to copy raster to SDR
                ComposeHybrid(_renderCommandBuffer, proj, near, far);
                RenderHybridParticleOverlay(_renderCommandBuffer, view, proj);
            }

            barriers[0].SrcAccessMask = AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit; barriers[0].DstAccessMask = AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit;
            barriers[1].OldLayout = ImageLayout.ShaderReadOnlyOptimal; barriers[1].NewLayout = ImageLayout.DepthStencilAttachmentOptimal; barriers[1].SrcAccessMask = AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit; barriers[1].DstAccessMask = AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit;
            VulkanSync.SubmitBarriers(_ctx.Vk, _renderCommandBuffer, 0, 0, null, 0, null, 2, barriers);
        }

        private static int BoneSlotsFor(SkeletalMeshComponent sk)
        {
            int count = sk.BoneMatrices?.Length ?? 0;
            if (count <= 0) return MaxBoneSlotsPerRenderable;
            return Math.Min(MaxBoneSlotsPerRenderable, count);
        }

        public unsafe void UpdateBoneMatrices(ECSRegistry registry)
        {
            long t0 = Virtual3D.Core.SkeletalSkinningProfiler.Begin();
            // Store previous bone matrices before updating (only the live prefix).
            int prevUsed = Math.Max(_lastBoneUploadCount, 1);
            Array.Copy(_boneMatrices, _prevBoneMatrices, prevUsed);

            int nextBoneOffset = 0;
            for (int i = 0; i < registry.EntityCount; i++)
            {
                if (!registry.EntityActive[i] || (registry.ComponentMask[i] & ECSRegistry.MaskRenderable) == 0) continue;
                var renderable = registry.Renderables[i];
                if (renderable.IsSkeletal && renderable.SkeletalComp != null && renderable.SkeletalComp.BoneMatrices != null)
                {
                    int slots = BoneSlotsFor(renderable.SkeletalComp);
                    int offset = nextBoneOffset;
                    if (offset + slots <= MAX_BONES)
                    {
                        int copyCount = Math.Min(renderable.SkeletalComp.BoneMatrices.Length, slots);
                        Array.Copy(renderable.SkeletalComp.BoneMatrices, 0, _boneMatrices, offset, copyCount);
                        renderable.SkeletalComp.BoneOffset = offset;
                        
                        // CRITICAL: Sync back to the registry struct field so RT collection picks it up
                        registry.Renderables[i].BoneOffset = offset;
                        
                        nextBoneOffset += slots;
                    }
                    else
                    {
                        EngineDiagnostics.PrintEditor($"[VulkanRT] Bone buffer full ({MAX_BONES} matrices) — skeletal entity {i} will not skin correctly.");
                        renderable.SkeletalComp.BoneOffset = -1;
                        registry.Renderables[i].BoneOffset = -1;
                    }
                }
            }

            // Upload only the used bone prefix (3×100 ≪ MAX_BONES 4096). Full coherent
            // rewrite every frame was ~256 KB of host-visible traffic for nothing.
            int uploadCount = Math.Max(nextBoneOffset, 1);
            _lastBoneUploadCount = uploadCount;
            ulong boneCapacity = (ulong)(MAX_BONES * sizeof(Matrix4));
            ulong boneUploadBytes = (ulong)(uploadCount * sizeof(Matrix4));
            if (_boneBuffer == null || _boneBuffer.Size < boneCapacity)
            {
                _boneBuffer?.Dispose();
                _boneBuffer = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, boneCapacity, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            }
            fixed (Matrix4* pB = _boneMatrices) _boneBuffer.CopyFrom(pB, boneUploadBytes);
            Virtual3D.Core.SkeletalSkinningProfiler.End(
                Virtual3D.Core.SkeletalSkinningProfiler.Bucket.UploadBoneBuffer, t0);
        }

        private int _lastBoneUploadCount;

        /// <summary>Vertices dispatched by the last <see cref="RecordRasterSkeletalSkinning"/> call (0 if skipped).</summary>
        public int LastRasterSkinVertexCount { get; private set; }
        /// <summary>Skeletal instances skinned on the last raster skin pass.</summary>
        public int LastRasterSkinInstanceCount { get; private set; }
        /// <summary>How many times raster skinning was entered this frame (must stay ≤1).</summary>
        public int LastRasterSkinPassCount { get; private set; }
        /// <summary>Last <see cref="GameRenderer.FrameCount"/> that ran a raster skin pass (not FrameIndex).</summary>
        private long _rasterSkinPassFrame = -1;

        /// <summary>
        /// GPU skinning for raster-only skeletal meshes. Recorded on the async compute queue so the
        /// graphics queue never needs a separate RT submit (which deadlocked editor drag-drop).
        /// </summary>
        public void InvalidateFrozenBindPoseSkin()
        {
            foreach (var kv in _skeletalInstanceCache)
            {
                if (kv.Value != null)
                    kv.Value.FrozenBindPoseSkinValid = false;
            }
        }

        public void RecordRasterSkeletalSkinning(CommandBuffer cmd, ECSRegistry registry, int frameIdx, bool copyPickReadback)
        {
            long tSkin = Virtual3D.Core.SkeletalSkinningProfiler.Begin();
            try
            {
            if (_skinningPipeline.Handle == 0) { EngineDiagnostics.PrintEditor("[VulkanRT] _skinningPipeline.Handle == 0"); return; }
            if (_boneBuffer == null) { EngineDiagnostics.PrintEditor("[VulkanRT] _boneBuffer == null"); return; }

            // FrameIndex stays 0 with the single scene slot — use FrameCount or skin
            // never runs again after the first pass (constant "already skinned" spam).
            long skinFrame = GameRenderer.FrameCount;
            if (_rasterSkinPassFrame != skinFrame)
            {
                _rasterSkinPassFrame = skinFrame;
                LastRasterSkinPassCount = 0;
                LastRasterSkinVertexCount = 0;
                LastRasterSkinInstanceCount = 0;
            }
            LastRasterSkinPassCount++;
            // Early-shadow CB + main CB must not both ping-pong/skin the same frame.
            if (LastRasterSkinPassCount > 1)
                return;

            _skinningSetIndex = 0;
            var processed = new HashSet<SkeletalMeshComponent>();
            bool anySkinned = false;
            int vertTotal = 0;
            int instTotal = 0;
            bool freezeBind = GameRenderer.DebugBindPoseNoSkinning;
            int descFrame = Math.Max(0, frameIdx);

            for (int i = 0; i < registry.EntityCount; i++)
            {
                if (!registry.EntityActive[i] || (registry.ComponentMask[i] & ECSRegistry.MaskRenderable) == 0)
                    continue;

                var renderable = registry.Renderables[i];
                if (!renderable.IsSkeletal) continue;
                if (renderable.SkeletalComp == null)
                    continue;
                // Rain height and vis both read the skinned SSBO. Skin every skeletal
                // here (not only Rasterizer) so the height pass sees this frame's pose
                // without a second animation evaluate — BoneMatrices are already filled.

                var sk = renderable.SkeletalComp;
                if (!sk.IsEnabled)
                    continue;
                if (!processed.Add(sk))
                    continue;
                if (sk.BoneOffset < 0)
                    continue;
                if (!_skeletalInstanceCache.TryGetValue(sk, out var inst))
                    continue;

                // Debug: after one rest-pose skin, reuse CurrentBuffer (no per-frame dispatch).
                if (freezeBind && inst.FrozenBindPoseSkinValid)
                    continue;

                // Same FrameCount already skinned (shadow early CB) — do not flip again.
                if (inst.LastRasterSkinFrame == skinFrame)
                    continue;

                inst.CurrentBufferIndex = (inst.CurrentBufferIndex + 1) % 2;
                var mesh = sk.Mesh!;
                var vIn = GetOrImportMesh(mesh).VertexBuffer;
                var vOut = inst.CurrentBuffer;

                if (_skinningSetIndex >= SkinningSetsPerFrame)
                {
                    EngineDiagnostics.PrintEditor("[VulkanRT] Too many skeletal instances for skinning descriptors this frame — skipping one.");
                    continue;
                }

                var ds = _skinningDescriptorSets[descFrame * SkinningSetsPerFrame + _skinningSetIndex];
                _skinningSetIndex++;

                var bInfoIn = new DescriptorBufferInfo { Buffer = vIn.Buffer, Offset = 0, Range = vIn.Size };
                var bInfoOut = new DescriptorBufferInfo { Buffer = vOut.Buffer, Offset = 0, Range = vOut.Size };
                var bInfoBone = new DescriptorBufferInfo { Buffer = _boneBuffer.Buffer, Offset = 0, Range = _boneBuffer.Size };

                var writes = stackalloc WriteDescriptorSet[3];
                writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &bInfoIn };
                writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &bInfoOut };
                writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &bInfoBone };
                _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 3, writes, 0, null);

                _ctx.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _skinningPipeline);
                _ctx.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _skinningPipelineLayout, 0, 1, &ds, 0, null);

                var push = new SkinningPushConstants { VertexCount = (uint)mesh.Vertices.Length, BoneOffset = (uint)sk.BoneOffset };
                _ctx.Vk.CmdPushConstants(cmd, _skinningPipelineLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(SkinningPushConstants), &push);
                _ctx.Vk.CmdDispatch(cmd, (push.VertexCount + 255) / 256, 1, 1);
                inst.LastRasterSkinFrame = skinFrame;
                if (freezeBind)
                    inst.FrozenBindPoseSkinValid = true;
                anySkinned = true;
                vertTotal += mesh.Vertices.Length;
                instTotal++;
            }

            LastRasterSkinVertexCount = vertTotal;
            LastRasterSkinInstanceCount = instTotal;
            Virtual3D.Core.SkeletalSkinningProfiler.NoteSkinDispatch(
                instTotal, vertTotal, LastRasterSkinPassCount);

            if (!anySkinned)
                return;

            _lastRasterSkinningFrameIdx = frameIdx;

            // Release skinned vertex SSBO writes to the graphics queue (visibility + shadow).
            var skinnedReleaseBarrier = new MemoryBarrier
            {
                SType = StructureType.MemoryBarrier,
                SrcAccessMask = AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit
            };
            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 1, &skinnedReleaseBarrier, 0, null, 0, null);

            if (copyPickReadback && EnableSkeletalPickGpuReadback)
            {
                var pickCopyBarrier = new MemoryBarrier
                {
                    SType = StructureType.MemoryBarrier,
                    SrcAccessMask = AccessFlags.ShaderWriteBit,
                    DstAccessMask = AccessFlags.TransferReadBit
                };
                VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 1, &pickCopyBarrier, 0, null, 0, null);

                processed.Clear();
                for (int i = 0; i < registry.EntityCount; i++)
                {
                    if (!registry.EntityActive[i] || (registry.ComponentMask[i] & ECSRegistry.MaskRenderable) == 0)
                        continue;

                    var renderable = registry.Renderables[i];
                    if (!renderable.IsSkeletal || renderable.SkeletalComp == null)
                        continue;

                    var sk = renderable.SkeletalComp;
                    if (!processed.Add(sk))
                        continue;
                    if (!_skeletalInstanceCache.TryGetValue(sk, out var inst) || inst.PickReadbackBuffer == null)
                        continue;

                    var mesh = sk.Mesh!;
                    ulong copySize = (ulong)mesh.Vertices.Length * 64;
                    var region = new BufferCopy { SrcOffset = 0, DstOffset = 0, Size = copySize };
                    _ctx.Vk.CmdCopyBuffer(cmd, inst.CurrentBuffer.Buffer, inst.PickReadbackBuffer.Buffer, 1, &region);
                }
            }

             var vtxBarrier = new MemoryBarrier
            {
                SType = StructureType.MemoryBarrier,
                SrcAccessMask = AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit
            };
            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 1, &vtxBarrier, 0, null, 0, null);
            }
            finally
            {
                Virtual3D.Core.SkeletalSkinningProfiler.End(
                    Virtual3D.Core.SkeletalSkinningProfiler.Bucket.RecordGpuSkin, tSkin);
            }
        }

        public void RenderECS(ECSWorld world, Matrix4 view, Matrix4 proj, Vector3 camPos, float near, float far, List<PostProcess>? postProcesses = null, CameraComponent? camera = null, bool submit = true, bool record = true, int frameIdx = -1)
        {
            if (frameIdx < 0)
                frameIdx = GameRenderer.FrameIndex;

            CurrentCamPos = camPos;

            var _renderCommandBuffer = _commandBuffers[frameIdx];
            {
                if (!WaitAndResetRtFence(frameIdx))
                {
                    // Still publish Full-RT failure / recovering banner — early return used to
                    // leave RtFailureMessage null while TraceRays stayed suspended forever.
                    LastOutputIsHybrid = false;
                    ulong pipeHandle;
                    lock (_rtPipelineLock)
                        pipeHandle = (ulong)_rtPipeline.Handle;
                    UpdateRtFailureState(
                        world.Registry,
                        hasRtGeometry: false,
                        hasPrimaryRtInstances: false,
                        instCount: 0,
                        tlasBuiltThisFrame: false,
                        blasQuarantined: _asManager.HasQuarantinedBlas || !_asManager.IsBlasFenceIdle(),
                        rtPipelineHandle: pipeHandle);
                    if (HasRtPresentFailure && _hybridHdrImage.Handle != 0)
                        LastOutputIsHybrid = true;
                    return;
                }
                // Shared geometry/material buffers — must not overwrite while the other slot TraceRays.
                if (!WaitForRtFenceIfSubmitted(frameIdx ^ 1))
                {
                    LastOutputIsHybrid = false;
                    ulong pipeHandle;
                    lock (_rtPipelineLock)
                        pipeHandle = (ulong)_rtPipeline.Handle;
                    UpdateRtFailureState(
                        world.Registry,
                        hasRtGeometry: false,
                        hasPrimaryRtInstances: false,
                        instCount: 0,
                        tlasBuiltThisFrame: false,
                        blasQuarantined: _asManager.HasQuarantinedBlas || !_asManager.IsBlasFenceIdle(),
                        rtPipelineHandle: pipeHandle);
                    if (HasRtPresentFailure && _hybridHdrImage.Handle != 0)
                        LastOutputIsHybrid = true;
                    return;
                }
            }

            // Do not ReadSkeletalPickCacheFromMappedBuffers every RT frame — that walks every
            // skinned vertex on the CPU. RefreshSkeletalPickCacheForPick is on-demand only.

            // Twice: take a completed Full-RT BLAS then immediately submit the next priority build.
            PumpPendingBlas();
            PumpPendingBlas();
            // Release post-reload hold BEFORE TLAS/TraceRays so the same frame can rebuild TLAS.
            // Releasing after ClearTLASSlot caused a one-frame false "TLAS was not rebuilt" failure.
            TryResumeAfterFenceTimeout();
            TryReleasePostReloadRtHold();

            if (!record)
            {
                if (submit)
                {
                    SubmitRenderECS(frameIdx);
                }
                return;
            }

            var registry = world.Registry;
            
            bool pipelineNeedsRecreate = false;
            var customPaths = new List<string>();
            for (int i = 0; i < registry.EntityCount; i++)
            {
                if (registry.EntityActive[i] && (registry.ComponentMask[i] & ECSRegistry.MaskRenderable) != 0)
                {
                    var renderable = registry.Renderables[i];
                    if (renderable.RenderKind == RenderKind.Raytraced)
                    {
                        // Prefer RaytracedMaterial; fall back to Material (set via SetMaterial or the scene editor).
                        var chitMat = renderable.RaytracedMaterial ?? renderable.Material;
                        if (chitMat is UserMaterial userMat && !string.IsNullOrEmpty(userMat.VulkanChitSpvPath))
                        {
                            if (!customPaths.Contains(userMat.VulkanChitSpvPath))
                                customPaths.Add(userMat.VulkanChitSpvPath);
                        }
                    }
                }
            }
            foreach (var path in customPaths)
            {
                if (!_customChitShaders.Contains(path))
                {
                    _customChitShaders.Add(path);
                    pipelineNeedsRecreate = true;
                }
            }
            if (WantSerRaygen() != _rtPipelineUsesSer)
                pipelineNeedsRecreate = true;
            if (pipelineNeedsRecreate)
            {
                RecreateRTPipeline();
            }

            var renderables = new List<(int entity, AccelerationStructureKHR blas, uint sbtOffset, uint mask, SkeletalMeshComponent? skeletal)>();
            var renderableChunks = new List<int>();
            // but we call it here too as a fallback/primary update point.
            UpdateBoneMatrices(registry);

            for (int i = 0; i < registry.EntityCount; i++)
            {
                if (!registry.EntityActive[i] || (registry.ComponentMask[i] & ECSRegistry.MaskRenderable) == 0) continue;
                var renderable = registry.Renderables[i];
                if (renderable.Mesh == null) continue;

                // Only Raytraced / RasterizerRT belong in the RT path. Rasterizer stays raster-only
                // (do not auto-promote into bounce TLAS). Including Rasterizer in geoIndices while
                // filtering it from the TLAS instance list broke InstanceCustomIndex and hung TraceRays.
                uint mask;
                if (renderable.RenderKind == RenderKind.Raytraced) mask = 0x01u;
                else if (renderable.RenderKind == RenderKind.RasterizerRT) mask = 0x02u;
                else continue;

                uint sbtOffset = 0;
                if (renderable.IsSkeletal && renderable.SkeletalComp != null)
                {
                    sbtOffset = 1;
                }
                var matToUse = renderable.Material;
                if (renderable.RenderKind == RenderKind.Raytraced && renderable.RaytracedMaterial != null)
                {
                    matToUse = renderable.RaytracedMaterial;
                }
                if (renderable.RenderKind == RenderKind.Raytraced && matToUse is UserMaterial userMat && !string.IsNullOrEmpty(userMat.VulkanChitSpvPath))
                {
                    uint customOffset = ResolveCustomChitSbtOffset(userMat.VulkanChitSpvPath);
                    if (customOffset != 0)
                        sbtOffset = customOffset;
                }

                bool prioritizeBlas = renderable.RenderKind == RenderKind.Raytraced;
                if (renderable.IsSkeletal && renderable.SkeletalComp != null)
                {
                    var inst = GetOrCreateSkeletalInstance(renderable.SkeletalComp);
                    if (inst != null)
                    {
                        renderables.Add((i, inst.BLAS, sbtOffset, mask, renderable.SkeletalComp));
                        renderableChunks.Add(-1);
                    }
                    else if (renderable.Mesh != null)
                    {
                        GetOrImportMesh(renderable.Mesh);
                        EnsureMeshBlas(renderable.Mesh, highPriority: prioritizeBlas);
                        var vMesh = GetOrImportMesh(renderable.Mesh);
                        AddStaticBlasInstances(renderables, renderableChunks, i, vMesh, sbtOffset, mask);
                    }
                }
                else
                {
                    GetOrImportMesh(renderable.Mesh);
                    EnsureMeshBlas(renderable.Mesh, highPriority: prioritizeBlas);
                    var vMesh = GetOrImportMesh(renderable.Mesh);
                    AddStaticBlasInstances(renderables, renderableChunks, i, vMesh, sbtOffset, mask);
                }
            }

            // Already waited for and reset the fence at the top
            
            var beginInfo = new CommandBufferBeginInfo { SType = StructureType.CommandBufferBeginInfo, Flags = 0 };
            _ctx.Vk.BeginCommandBuffer(_renderCommandBuffer, &beginInfo);

            if (renderables.Count == 0) 
            {
                EnsureRtPipelineReady();
                ulong emptyPipe;
                lock (_rtPipelineLock)
                    emptyPipe = (ulong)_rtPipeline.Handle;
                bool emptyQuarantine = _asManager.HasQuarantinedBlas || !_asManager.IsBlasFenceIdle();
                UpdateRtFailureState(
                    registry,
                    hasRtGeometry: false,
                    hasPrimaryRtInstances: false,
                    instCount: 0,
                    tlasBuiltThisFrame: false,
                    blasQuarantined: emptyQuarantine,
                    rtPipelineHandle: emptyPipe);
                // Full-RT failure: present error HDR, never silent raster fallback.
                LastOutputIsHybrid = HasRtPresentFailure && _hybridHdrImage.Handle != 0;
                RecordRTPassManaged(
                    _renderCommandBuffer, view, proj, camPos, near, far, lightCount: 0, hasRtGeometry: false);
                _ctx.Vk.EndCommandBuffer(_renderCommandBuffer);
                if (submit)
                {
                    SubmitRenderECS(frameIdx);
                }
                return;
            }

            // 1. Process Skeletal Animation (Skinning & BLAS Updates) — ray-traced skeletal only;
            // raster-only skinning runs on the async compute queue (see RecordRasterSkeletalSkinning).
            var activeSkeletal = renderables.Where(r => r.skeletal != null && r.mask != 0).ToList();
            if (activeSkeletal.Count > 0)
            {
                _skinningSetIndex = 0;
                var processed = new HashSet<SkeletalMeshComponent>();
                foreach (var r in activeSkeletal)
                {
                    var sk = r.skeletal!;
                    if (!processed.Add(sk)) continue;
                    if (sk.BoneOffset < 0) continue;
                    if (!_skeletalInstanceCache.TryGetValue(sk, out var inst)) continue;

                    // Raster already skinned into CurrentBuffer this frame. Do not ping-pong
                    // again or rewrite the shared skinning descriptor set.
                    if (inst.LastRasterSkinFrame == GameRenderer.FrameCount)
                        continue;
                    
                    // Toggle Buffer (Only once per component)
                    inst.CurrentBufferIndex = (inst.CurrentBufferIndex + 1) % 2;

                    var mesh = sk.Mesh!;
                    var vIn = GetOrImportMesh(mesh).VertexBuffer;
                    var vOut = inst.CurrentBuffer;

                    if (_skinningSetIndex >= SkinningSetsPerFrame)
                    {
                        EngineDiagnostics.PrintEditor("[VulkanRT] Too many skeletal instances for skinning descriptors this frame — skipping one.");
                        continue;
                    }

                    var ds = _skinningDescriptorSets[frameIdx * SkinningSetsPerFrame + _skinningSetIndex];
                    _skinningSetIndex++;
                    
                    var bInfoIn = new DescriptorBufferInfo { Buffer = vIn.Buffer, Offset = 0, Range = vIn.Size };
                    var bInfoOut = new DescriptorBufferInfo { Buffer = vOut.Buffer, Offset = 0, Range = vOut.Size };
                    var bInfoBone = new DescriptorBufferInfo { Buffer = _boneBuffer.Buffer, Offset = 0, Range = _boneBuffer.Size };

                    var writes = stackalloc WriteDescriptorSet[3];
                    writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &bInfoIn };
                    writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &bInfoOut };
                    writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &bInfoBone };
                    _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 3, writes, 0, null);

                    _ctx.Vk.CmdBindPipeline(_renderCommandBuffer, PipelineBindPoint.Compute, _skinningPipeline);
                    _ctx.Vk.CmdBindDescriptorSets(_renderCommandBuffer, PipelineBindPoint.Compute, _skinningPipelineLayout, 0, 1, &ds, 0, null);

                    var push = new SkinningPushConstants { VertexCount = (uint)mesh.Vertices.Length, BoneOffset = (uint)sk.BoneOffset };
                    _ctx.Vk.CmdPushConstants(_renderCommandBuffer, _skinningPipelineLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(SkinningPushConstants), &push);
                    _ctx.Vk.CmdDispatch(_renderCommandBuffer, (push.VertexCount + 255) / 256, 1, 1);
                }

                var pickCopyBarrier = new MemoryBarrier
                {
                    SType = StructureType.MemoryBarrier,
                    SrcAccessMask = AccessFlags.ShaderWriteBit,
                    DstAccessMask = AccessFlags.TransferReadBit
                };
                if (EnableSkeletalPickGpuReadback)
                {
                    VulkanSync.SubmitBarriers(_ctx.Vk, _renderCommandBuffer, 0, 1, &pickCopyBarrier, 0, null, 0, null);

                    processed.Clear();
                    foreach (var r in activeSkeletal)
                    {
                        var sk = r.skeletal!;
                        if (!processed.Add(sk)) continue;
                        if (!_skeletalInstanceCache.TryGetValue(sk, out var inst) || inst.PickReadbackBuffer == null)
                            continue;
                        if (inst.LastRasterSkinFrame == GameRenderer.FrameCount)
                            continue;

                        var mesh = sk.Mesh!;
                        ulong copySize = (ulong)mesh.Vertices.Length * 64;
                        var region = new BufferCopy { SrcOffset = 0, DstOffset = 0, Size = copySize };
                        _ctx.Vk.CmdCopyBuffer(_renderCommandBuffer, inst.CurrentBuffer.Buffer, inst.PickReadbackBuffer.Buffer, 1, &region);
                    }
                }

                // Barrier for AS build read
                var asBarrierComp = new MemoryBarrier { SType = StructureType.MemoryBarrier, SrcAccessMask = AccessFlags.ShaderWriteBit | (EnableSkeletalPickGpuReadback ? AccessFlags.TransferWriteBit : 0), DstAccessMask = AccessFlags.AccelerationStructureReadBitKhr | AccessFlags.VertexAttributeReadBit };
                VulkanSync.SubmitBarriers(_ctx.Vk, _renderCommandBuffer, 0, 1, &asBarrierComp, 0, null, 0, null);

                // BLAS Build (ANIMATED) — only needed for ray-traced skeletal meshes
                processed.Clear();
                foreach (var r in activeSkeletal)
                {
                    var sk = r.skeletal!;
                    if (!processed.Add(sk)) continue;

                    var inst = _skeletalInstanceCache[sk];
                    if (inst.BLAS.Handle == 0 || inst.ScratchBuffer == null)
                        continue;
                    var mesh = sk.Mesh!;
                    _asManager.CmdBuildSkeletalBLAS(_renderCommandBuffer, inst.BLAS, inst.CurrentBuffer.GetDeviceAddress(), (uint)mesh.Vertices.Length, (uint)mesh.Indices.Length, GetOrImportMesh(mesh).IndexBuffer.GetDeviceAddress(), inst.ScratchBuffer);
                }

                // Barrier: BLAS Write -> TLAS Read
                var asBarrier = new MemoryBarrier { SType = StructureType.MemoryBarrier, SrcAccessMask = AccessFlags.AccelerationStructureWriteBitKhr, DstAccessMask = AccessFlags.AccelerationStructureReadBitKhr };
                VulkanSync.SubmitBarriers(_ctx.Vk, _renderCommandBuffer, 0, 1, &asBarrier, 0, null, 0, null);
            }

            // 2. Collect Scene Data for RT descriptors
            var geometryInfos = new List<RTGeometryInfo>(); 
            var geoIndices = new List<int>(); 
            var materials = new List<RTMaterialData>();

            for (int ri = 0; ri < renderables.Count; ri++)
            {
                var r = renderables[ri];
                int chunkId = ri < renderableChunks.Count ? renderableChunks[ri] : -1;
                var renderable = registry.Renderables[r.entity];
                var mesh = renderable.Mesh!;
                
                int matIdx = materials.Count;
                var mat = renderable.Material;
                if (renderable.RenderKind == RenderKind.Raytraced && renderable.RaytracedMaterial != null)
                {
                    mat = renderable.RaytracedMaterial;
                }

                if (mat is MaterialPBR pbr)
                {
                    int flags = 0;
                    if (pbr.LightmapMap != null) flags |= MaterialFlags.HasLightmap;

                    materials.Add(new RTMaterialData {
                        AlbedoColor = pbr.AlbedoColor,
                        EmissiveColor = pbr.EmissiveColor,
                        Metallic = pbr.Metallic,
                        Roughness = pbr.Roughness,
                        AO = pbr.AO,
                        HeightScale = pbr.HeightScale,
                        AlbedoMapIdx = GetOrImportTexture(pbr.AlbedoMap),
                        NormalMapIdx = GetOrImportTexture(pbr.NormalMap),
                        RoughnessMapIdx = GetOrImportTexture(pbr.RoughnessMap),
                        MetallicMapIdx = GetOrImportTexture(pbr.MetallicMap),
                        AOMapIdx = GetOrImportTexture(pbr.AOMap),
                        EmissiveMapIdx = GetOrImportTexture(pbr.EmissiveMap),
                        HeightMapIdx = GetOrImportTexture(pbr.HeightMap),
                        LightmapMapIdx = GetOrImportTexture(pbr.LightmapMap),
                        Flags = flags
                    });
                }
                else if (mat is UserMaterial userMat)
                {
                    int albedoMapIdx = -1;
                    if (userMat.Textures.TryGetValue("AlbedoMap", out var texVal) && texVal != null)
                    {
                        albedoMapIdx = GetOrImportTexture(texVal);
                    }
                    else if (userMat.Textures.TryGetValue("uAlbedoMap", out texVal) && texVal != null)
                    {
                        albedoMapIdx = GetOrImportTexture(texVal);
                    }
                    else
                    {
                        foreach (var kvp in userMat.Textures)
                        {
                            if (kvp.Value != null && (kvp.Key.Contains("Albedo") || kvp.Key.Contains("Diffuse") || kvp.Key.Contains("tex") || kvp.Key.Contains("Tex")))
                            {
                                albedoMapIdx = GetOrImportTexture(kvp.Value);
                                break;
                            }
                        }
                        if (albedoMapIdx == -1 && userMat.Textures.Count > 0)
                        {
                            foreach (var kvp in userMat.Textures)
                            {
                                if (kvp.Value != null)
                                {
                                    albedoMapIdx = GetOrImportTexture(kvp.Value);
                                    break;
                                }
                            }
                        }
                    }

                    materials.Add(new RTMaterialData
                    {
                        AlbedoColor = Vector4.One,
                        EmissiveColor = Vector3.Zero,
                        Metallic = 0.0f,
                        Roughness = 0.5f,
                        AO = 1.0f,
                        AlbedoMapIdx = albedoMapIdx,
                        NormalMapIdx = -1,
                        MetallicMapIdx = -1,
                        RoughnessMapIdx = -1,
                        AOMapIdx = -1,
                        EmissiveMapIdx = -1,
                        Flags = MaterialFlags.CustomGraph
                    });
                }
                else
                {
                    materials.Add(new RTMaterialData { AlbedoColor = Vector4.One, Metallic = 0.0f, Roughness = 0.5f, AO = 1, AlbedoMapIdx = -1, NormalMapIdx = -1, MetallicMapIdx = -1, RoughnessMapIdx = -1, AOMapIdx = -1, EmissiveMapIdx = -1 });
                }
                
                geoIndices.Add(geometryInfos.Count);
                
                ulong vertexAddr;
                if (renderable.IsSkeletal && renderable.SkeletalComp != null
                    && _skeletalInstanceCache.TryGetValue(renderable.SkeletalComp, out var skInstForGeo))
                {
                    vertexAddr = skInstForGeo.CurrentBuffer.GetDeviceAddress();
                }
                else
                {
                    vertexAddr = GetOrImportMesh(mesh).VertexBuffer.GetDeviceAddress();
                }

                VulkanMeshResource importedGeo = GetOrImportMesh(mesh);
                ulong indexAddr = importedGeo.IndexBuffer.GetDeviceAddress();
                int indexCount = (int)mesh.Indices.Length;
                if (chunkId >= 0 && importedGeo.Chunks != null && chunkId < importedGeo.Chunks.Length
                    && importedGeo.Chunks[chunkId].IndexBuffer != null)
                {
                    indexAddr = importedGeo.Chunks[chunkId].IndexBuffer!.GetDeviceAddress();
                    indexCount = (int)importedGeo.Chunks[chunkId].IndexCount;
                }
                geometryInfos.Add(new RTGeometryInfo {
                    VertexAddress = vertexAddr,
                    IndexAddress = indexAddr,
                    MaterialIdx = matIdx,
                    BoneOffset = renderable.IsSkeletal ? renderable.BoneOffset : -1,
                    IndexCount = indexCount,
                    VertexCount = mesh.Vertices?.Length ?? 0
                });
            }

            // 3. TLAS instances — geo indices must stay parallel to instList (not the full
            // renderables/geoIndices list). Wrong InstanceCustomIndex → OOB chit reads / GPU hang.
            // Distance + frustum cull use per-chunk world AABBs (safe for dense merges).
            var instList = new List<(Matrix4 transform, AccelerationStructureKHR blas, uint sbtOffset, uint mask)>();
            var tlasGeoIndices = new List<int>();
            float cullDist = RtSettings.TlasCullDistance;
            float cullDistSq = cullDist > 0f ? cullDist * cullDist : 0f;
            bool frustumCull = RtSettings.EnableTlasFrustumCull;
            if (frustumCull)
            {
                // Same OpenTK compose as SceneView / ISceneGraph frustum (view * proj).
                _rtTlasFrustum.Extract(view * proj);
            }
            int finishedPrimaryBlas = 0;
            int primaryCulled = 0;
            for (int ri = 0; ri < renderables.Count; ri++)
            {
                var r = renderables[ri];
                if (r.mask == 0 || r.blas.Handle == 0)
                    continue;
                bool isPrimary = (r.mask & 0x01u) != 0;
                if (isPrimary)
                    finishedPrimaryBlas++;

                Matrix4 worldMtx = registry.Transforms[r.entity].WorldMatrix;
                if (cullDistSq > 0f || frustumCull)
                {
                    int chunkId = ri < renderableChunks.Count ? renderableChunks[ri] : -1;
                    var mesh = registry.Renderables[r.entity].Mesh;
                    BoundingBox localAabb = mesh?.LocalAABB ?? default;
                    if (chunkId >= 0 && mesh != null)
                    {
                        var imported = GetOrImportMesh(mesh);
                        if (imported.Chunks != null && chunkId < imported.Chunks.Length)
                            localAabb = imported.Chunks[chunkId].LocalAABB;
                    }
                    BoundingBox worldAabb = localAabb.Transform(worldMtx);
                    // Slight inflate avoids FP false-rejects on chunk edges.
                    Vector3 pad = (worldAabb.Max - worldAabb.Min) * 0.01f + new Vector3(0.5f);
                    worldAabb = new BoundingBox(worldAabb.Min - pad, worldAabb.Max + pad);

                    if (cullDistSq > 0f && DistanceSqPointAabb(camPos, worldAabb) > cullDistSq)
                    {
                        if (isPrimary)
                            primaryCulled++;
                        continue;
                    }
                    if (frustumCull && !_rtTlasFrustum.Intersects(worldAabb))
                    {
                        if (isPrimary)
                            primaryCulled++;
                        continue;
                    }
                }

                instList.Add((worldMtx, r.blas, r.sbtOffset, r.mask));
                tlasGeoIndices.Add(geoIndices[ri]);
            }

            var rasterForParticles = VulkanRasterManager.FindForRt(this);
            if (rasterForParticles?.ParticleSystem != null)
            {
                TryAppendParticleReflectionInstance(
                    _renderCommandBuffer,
                    rasterForParticles.ParticleSystem,
                    geometryInfos,
                    geoIndices,
                    tlasGeoIndices,
                    materials,
                    instList,
                    frameIdx);
            }

            // 4. Upload Buffers
            if (materials.Count > 0)
            {
                ulong matSize = (ulong)(materials.Count * sizeof(RTMaterialData));
                if (_materialBuffer == null || _materialBuffer.Size < matSize)
                {
                    _materialBuffer?.Dispose();
                    _materialBuffer = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, matSize, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
                }
                fixed (RTMaterialData* pM = materials.ToArray()) _materialBuffer.CopyFrom(pM, matSize);
            }

            if (geometryInfos.Count > 0)
            {
                ulong geoSize = (ulong)(geometryInfos.Count * sizeof(RTGeometryInfo));
                if (_geometryBuffer == null || _geometryBuffer.Size < geoSize)
                {
                    _geometryBuffer?.Dispose();
                    _geometryBuffer = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, geoSize, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
                }
                fixed (RTGeometryInfo* pG = geometryInfos.ToArray()) _geometryBuffer.CopyFrom(pG, geoSize);
            }

            // 5. Per-frame TLAS — slot frameIdx only; the other frame may still TraceRays its TLAS.
            // instList only contains finished BLAS (CreateBLAS quarantines until TryTake).
            // Allow TLAS + TraceRays while another BLAS batch is in flight — unfinished handles
            // are never in instList. Blocking here made dense chunk cities invisible for N frames.
            bool tlasBuiltThisFrame = false;
            bool blasQuarantined = _asManager.HasQuarantinedBlas || !_asManager.IsBlasFenceIdle();
            bool hasFinishedPrimaryForTlas = false;
            for (int ii = 0; ii < instList.Count; ii++)
            {
                if ((instList[ii].mask & 0x01u) != 0)
                {
                    hasFinishedPrimaryForTlas = true;
                    break;
                }
            }
            bool allowTlasWhileBuilding = hasFinishedPrimaryForTlas;
            if (instList.Count > 0 && !_rtTraceSuspended && (!blasQuarantined || allowTlasWhileBuilding))
            {
                _asManager.CmdBuildTLAS(_renderCommandBuffer, instList, tlasGeoIndices, frameIdx);
                tlasBuiltThisFrame = _asManager.GetTLAS(frameIdx).Handle != 0;
            }
            else
            {
                // No finished instances or suspended — drop stale TLAS so TraceRays cannot walk
                // a BVH that no longer matches this frame's RT set.
                _asManager.ClearTLASSlot(frameIdx);
            }

            UpdateDescriptors(frameIdx);

            // Light buffer — stays in C#
            var activeLights = new List<RTLight>();
            for (int i = 0; i < world.Registry.EntityCount; i++)
            {
                if (world.Registry.EntityActive[i] && (world.Registry.ComponentMask[i] & ECSRegistry.MaskLight) != 0)
                {
                    var l = world.Registry.Lights[i];
                    var t = world.Registry.Transforms[i];
                    activeLights.Add(BuildRTLightFromEcs(l, t.WorldMatrix));
                }
            }

            OrderRtLightsNearest(activeLights, camPos);
            int lightCount = Math.Min(activeLights.Count, 16);
            for (int i = 0; i < lightCount; i++) _lightArray[i] = activeLights[i];
            ClearUnusedLights(lightCount);

            if (_lightBuffer == null || _lightBuffer.Size < (ulong)(16 * sizeof(RTLight)))
            {
                _lightBuffer?.Dispose();
                _lightBuffer = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, (ulong)(16 * sizeof(RTLight)), BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            }
            fixed (RTLight* pL = _lightArray) _lightBuffer.CopyFrom(pL, (ulong)(16 * sizeof(RTLight)));

            // C# Vulkan: barriers → TraceRays → TAA → CopyHistory → Denoise×4 → ComposeHybrid
            EnsureRtPipelineReady();
            UpdateCustomRtMaterialDescriptors(registry, frameIdx);
            ulong rtPipelineHandle;
            lock (_rtPipelineLock)
                rtPipelineHandle = (ulong)_rtPipeline.Handle;

            _rtGeometryCount = geometryInfos.Count;
            // Primary rays use mask 0x01 (Raytraced only). RasterizerRT-only TLAS instances
            // make every primary miss — TraceRays+HybridHdr present still ran and wiped the
            // selection outline while looking identical to raster. Require a Full-RT instance.
            bool hasPrimaryRtInstances = false;
            for (int ii = 0; ii < instList.Count; ii++)
            {
                if ((instList[ii].mask & 0x01u) != 0)
                {
                    hasPrimaryRtInstances = true;
                    break;
                }
            }
            // Every finished Full-RT BLAS was distance/frustum culled — not a hard failure.
            bool primaryOnlyDistanceCulled = finishedPrimaryBlas > 0
                && !hasPrimaryRtInstances
                && primaryCulled >= finishedPrimaryBlas
                && (cullDistSq > 0f || frustumCull);
            // TraceRays only after a TLAS rebuild this frame with finished BLAS handles.
            // Walking a half-built BLAS or a stale TLAS after new instances appear hangs the GPU.
            TryReleasePostReloadRtHold();

            bool hasRtGeometry = !_rtTraceSuspended
                && !_rtPostReloadHold
                && (!blasQuarantined || hasPrimaryRtInstances)
                && tlasBuiltThisFrame
                && instList.Count > 0
                && hasPrimaryRtInstances
                && _asManager.GetTLAS(frameIdx).Handle != 0
                && _rayResultView.Handle != 0
                && rtPipelineHandle != 0
                && _raygenRegion.DeviceAddress != 0;

            RtHangDiag.NoteRtRecord(
                frameIdx,
                renderables.Count,
                instList.Count,
                !_asManager.HasQuarantinedBlas,
                _asManager.HasQuarantinedBlas,
                _asManager.IsBlasFenceIdle(),
                tlasBuiltThisFrame,
                hasRtGeometry,
                _rtTraceSuspended,
                _blasPending.Count,
                _renderWidth,
                _renderHeight);
            if (!hasRtGeometry && renderables.Count > 0)
            {
                RtHangDiag.Note(
                    $"RT SKIP TraceRays: suspended={_rtTraceSuspended} tlasBuilt={tlasBuiltThisFrame} " +
                    $"inst={instList.Count} primaryRt={hasPrimaryRtInstances} culled={primaryCulled}/{finishedPrimaryBlas} " +
                    $"tlasHandle={_asManager.GetTLAS(frameIdx).Handle:X} " +
                    $"rayView={_rayResultView.Handle:X} pipe={rtPipelineHandle:X} sbt={_raygenRegion.DeviceAddress:X}");
            }

            UpdateRtFailureState(
                registry,
                hasRtGeometry,
                hasPrimaryRtInstances,
                instList.Count,
                tlasBuiltThisFrame,
                blasQuarantined,
                rtPipelineHandle,
                primaryOnlyDistanceCulled);

            var rasterWater = VulkanRasterManager.FindForRt(this);
            // Never hybrid-compose / RT water while suspended or in post-reload BLAS hold —
            // that path plus bloom on HybridHdr raced Shift+Esc UI and DeviceLost.
            // Also require a live TLAS — "draw without RT maps" after hold-release DeviceLost on boot.
            bool wantsRtWater = RtSettings.UseRtWater
                && !_rtTraceSuspended
                && !_rtPostReloadHold
                && (!blasQuarantined || hasPrimaryRtInstances)
                && rasterWater != null
                && rasterWater.WantsRtWater
                && tlasBuiltThisFrame
                && instList.Count > 0
                && _asManager.GetTLAS(frameIdx).Handle != 0
                && !HasRtPresentFailure;

            // Hybrid when Full-RT TraceRays runs, RT Water needs HybridHdr, or Full-RT failed
            // (error color in HybridHdr — never silent raster fallback for Raytraced nodes).
            LastOutputIsHybrid = ((hasRtGeometry || wantsRtWater) || HasRtPresentFailure)
                && _hybridHdrImage.Handle != 0;

            // First TraceRays after BLAS/TLAS catches up — keep kicking so TAA/AA settle at rest.
            if ((hasRtGeometry || wantsRtWater) && !_hadRtGeometryLastRecord)
                RequestRtQualitySettle();
            _hadRtGeometryLastRecord = hasRtGeometry || wantsRtWater;
            // No Full-RT / water-RT work and nothing left to build — do not hold SceneView awake forever.
            if (!hasRtGeometry && !wantsRtWater
                && _blasPending.Count == 0
                && !(_asManager?.HasQuarantinedBlas ?? false))
                _rtQualitySettleFrames = 0;

            if (wantsRtWater)
                EnsureWaterRtPipeline();

            RecordRTPassManaged(
                _renderCommandBuffer, view, proj, camPos, near, far, lightCount, hasRtGeometry, frameIdx);
            _ctx.Vk.EndCommandBuffer(_renderCommandBuffer);
            if (submit)
            {
                SubmitRenderECS(frameIdx);
            }
        }

        public void SubmitRenderECS(int frameIdx = -1)
        {
            if (frameIdx < 0)
                frameIdx = GameRenderer.FrameIndex;

            var sync = _ctx.FrameSync;
            var timeline = sync.TimelineSemaphore;
            Span<SemaphoreSubmitInfo> waitInfos = stackalloc SemaphoreSubmitInfo[1];
            int waitCount = 0;
            ulong rasterValue = sync.RasterComplete(frameIdx);
            if (rasterValue != 0)
            {
                waitInfos[waitCount++] = VulkanFrameSync.TimelineWait(
                    timeline,
                    rasterValue,
                    PipelineStageFlags2.AllCommandsBit);
            }

            ulong rtSignal = sync.AllocateSignalValue();
            sync.SetRtComplete(frameIdx, rtSignal);
            ReadOnlySpan<SemaphoreSubmitInfo> signalInfos = stackalloc SemaphoreSubmitInfo[]
            {
                VulkanFrameSync.TimelineSignal(timeline, rtSignal),
            };

            var fence = _renderFences[frameIdx];
            RtHangDiag.NoteRtSubmit(frameIdx, LastOutputIsHybrid);
            RtHangDiag.Note($"RT SUBMIT waitRasterTimeline={rasterValue} signalRt={rtSignal} fenceSlot={frameIdx}");
            _ctx.SafeSubmit(_commandBuffers[frameIdx], fence, waitInfos.Slice(0, waitCount), signalInfos);
            _rtFenceSubmitted[frameIdx] = true;
            _rtSubmitEver = true;
            _lastSubmittedRtFrameIdx = frameIdx;
        }

        private unsafe void EnsurePostProcessGpuTimestamps()
        {
            if (_ppGpuTimestampsReady || _ppGpuQueryPools[0].Handle != 0)
                return;

            _ctx.Vk.GetPhysicalDeviceProperties(_ctx.PhysicalDevice, out PhysicalDeviceProperties props);
            _ppGpuTimestampPeriodNs = props.Limits.TimestampPeriod;
            if (_ppGpuTimestampPeriodNs <= 0f)
                return;

            for (int i = 0; i < _ppGpuQueryPools.Length; i++)
            {
                var info = new QueryPoolCreateInfo
                {
                    SType = StructureType.QueryPoolCreateInfo,
                    QueryType = QueryType.Timestamp,
                    QueryCount = 2
                };
                _ctx.Vk.CreateQueryPool(_ctx.Device, &info, null, out _ppGpuQueryPools[i]);
            }
            _ppGpuTimestampsReady = _ppGpuQueryPools[0].Handle != 0;
        }

        private void BeginPostProcessGpuTimestamp(CommandBuffer cmd, int frameIdx)
        {
            EnsurePostProcessGpuTimestamps();
            int slot = frameIdx & 1;
            if (!_ppGpuTimestampsReady || _ppGpuQueryPools[slot].Handle == 0)
                return;
            _ctx.Vk.CmdResetQueryPool(cmd, _ppGpuQueryPools[slot], 0, 2);
            _ctx.Vk.CmdWriteTimestamp(cmd, PipelineStageFlags.TopOfPipeBit, _ppGpuQueryPools[slot], 0);
            _ppGpuQueryPending[slot] = true;
        }

        private void EndPostProcessGpuTimestamp(CommandBuffer cmd, int frameIdx)
        {
            int slot = frameIdx & 1;
            if (!_ppGpuTimestampsReady || !_ppGpuQueryPending[slot] || _ppGpuQueryPools[slot].Handle == 0)
                return;
            _ctx.Vk.CmdWriteTimestamp(cmd, PipelineStageFlags.BottomOfPipeBit, _ppGpuQueryPools[slot], 1);
        }

        private unsafe void CapturePostProcessGpuTimestamp(int frameIdx)
        {
            int slot = frameIdx & 1;
            if (!_ppGpuTimestampsReady || !_ppGpuQueryPending[slot] || _ppGpuQueryPools[slot].Handle == 0)
                return;

            ulong* timestamps = stackalloc ulong[2];
            Result result = _ctx.Vk.GetQueryPoolResults(
                _ctx.Device, _ppGpuQueryPools[slot], 0, 2,
                (nuint)(sizeof(ulong) * 2), timestamps, (ulong)sizeof(ulong),
                QueryResultFlags.QueryResult64Bit);
            _ppGpuQueryPending[slot] = false;
            if (result != Result.Success)
                return;

            double ms = timestamps[1] > timestamps[0]
                ? (timestamps[1] - timestamps[0]) * _ppGpuTimestampPeriodNs / 1_000_000.0
                : 0.0;
        }

        public void DispatchPostProcessing(List<PostProcess>? postProcesses, CameraComponent? camera, bool hasRTNodes, Matrix4 viewMatrix, Matrix4 projMatrix, Vector3 camPos, Vector3 camForward, bool submit = true, bool record = true, int frameIdx = -1)
        {
            if (frameIdx < 0)
                frameIdx = GameRenderer.FrameIndex;

            var _renderCommandBuffer = _postProcessCommandBuffers[frameIdx];
            var _renderFence = _postProcessFences[frameIdx];

            Fence* pFence = &_renderFence; 
            { 
                _ctx.Vk.WaitForFences(_ctx.Device, 1, pFence, true, ulong.MaxValue); 
                _ctx.Vk.ResetFences(_ctx.Device, 1, pFence); 
                CapturePostProcessGpuTimestamp(frameIdx);
            }

            if (!record)
            {
                if (camera != null)
                {
                    var zRemap = Matrix4.CreateScale(1, 1, 0.5f) * Matrix4.CreateTranslation(0, 0, 0.5f);
                    var vProj = projMatrix * zRemap;

                    // Snapshot proj is unjittered; raster applies Halton after Z remap.
                    PrevViewProj = viewMatrix * vProj;
                    PrevView = viewMatrix;
                    PrevCamPos = camPos;
                    _prevCamForward = camForward;
                    _frameCount++;
                }

                if (submit)
                {
                    SubmitPostProcessing(hasRTNodes, frameIdx);
                }
                return;
            }

            var beginInfo = new CommandBufferBeginInfo { SType = StructureType.CommandBufferBeginInfo, Flags = 0 };
            _ctx.Vk.BeginCommandBuffer(_renderCommandBuffer, &beginInfo);
            BeginPostProcessGpuTimestamp(_renderCommandBuffer, frameIdx);

            ApplyPostProcessingChain(postProcesses, camera, hasRTNodes, _renderCommandBuffer, frameIdx);
            EndPostProcessGpuTimestamp(_renderCommandBuffer, frameIdx);

            _ctx.Vk.EndCommandBuffer(_renderCommandBuffer);

            if (camera != null)
            {
                var zRemap = Matrix4.CreateScale(1, 1, 0.5f) * Matrix4.CreateTranslation(0, 0, 0.5f);
                var vProj = projMatrix * zRemap;

                PrevViewProj = viewMatrix * vProj;
                PrevView = viewMatrix;
                PrevCamPos = camPos;
                _prevCamForward = camForward;
                _frameCount++;
            }

            if (submit)
            {
                SubmitPostProcessing(hasRTNodes, frameIdx);
            }
        }

        public void SubmitPostProcessing(bool hasRTNodes, int frameIdx = -1)
        {
            if (frameIdx < 0)
                frameIdx = GameRenderer.FrameIndex;

            var _renderCommandBuffer = _postProcessCommandBuffers[frameIdx];
            var _renderFence = _postProcessFences[frameIdx];

            // Cinematic export / zero producer: CPU fence only. Waiting on a stale or never-signaled
            // timeline value after export permanently stalls SceneView deferred 3D (~3–5 Hz).
            if (GameManager.CineExportInProgress)
            {
                _ctx.SafeSubmit(
                    _renderCommandBuffer,
                    _renderFence,
                    ReadOnlySpan<SemaphoreSubmitInfo>.Empty,
                    ReadOnlySpan<SemaphoreSubmitInfo>.Empty);
                return;
            }

            // Prefer HAL FrameTimeline when attached (wraps the same Context.FrameSync).
            var halSync = Graphics?.FrameSync;
            var sync = _ctx.FrameSync;
            var timeline = sync.TimelineSemaphore;

            ulong producerValue = hasRTNodes
                ? (halSync?.RtComplete(frameIdx) ?? sync.RtComplete(frameIdx))
                : (halSync?.RasterComplete(frameIdx) ?? sync.RasterComplete(frameIdx));

            Span<SemaphoreSubmitInfo> waitStorage = stackalloc SemaphoreSubmitInfo[1];
            ReadOnlySpan<SemaphoreSubmitInfo> waitInfos = ReadOnlySpan<SemaphoreSubmitInfo>.Empty;
            if (producerValue != 0)
            {
                waitStorage[0] = VulkanFrameSync.TimelineWait(
                    timeline,
                    producerValue,
                    PipelineStageFlags2.ComputeShaderBit | PipelineStageFlags2.ColorAttachmentOutputBit);
                waitInfos = waitStorage;
            }

            ulong ppSignal = halSync?.AllocateSignalValue() ?? sync.AllocateSignalValue();
            if (halSync != null)
                halSync.SetPpComplete(frameIdx, ppSignal);
            else
                sync.SetPpComplete(frameIdx, ppSignal);

            bool deferPresentationSignal = GameRenderer.DeferPresentationSemaphoreSignal();
            if (!deferPresentationSignal)
            {
                // Keep a pre-reserved FSR present value — overwriting it with ppSignal made FSR
                // re-signal an already-reached timeline value and wedged the queue after RT deletes.
                if (halSync != null)
                    halSync.SetPresentationReadyIfUnreserved(frameIdx, ppSignal);
                else
                    sync.SetPresentationReadyIfUnreserved(frameIdx, ppSignal);
            }

            ReadOnlySpan<SemaphoreSubmitInfo> signalInfos = stackalloc SemaphoreSubmitInfo[]
            {
                VulkanFrameSync.TimelineSignal(timeline, ppSignal),
            };
            _ctx.SafeSubmit(_renderCommandBuffer, _renderFence, waitInfos, signalInfos);
        }

        /// <summary>
        /// When the post-process CB is skipped (no enabled HDR PP / ACES / DoF), alias
        /// PpComplete (and presentation, when not deferred) to the raster/RT producer value
        /// so UI blit and FrameSync waiters do not stall on a never-submitted PP signal.
        /// Call after <see cref="VulkanRasterManager.SubmitECS"/> so RasterComplete is set.
        /// </summary>
        public void MarkPostProcessSkippedAsRasterComplete(bool hasRTNodes, int frameIdx = -1)
        {
            if (frameIdx < 0)
                frameIdx = GameRenderer.FrameIndex;

            var halSync = Graphics?.FrameSync;
            var sync = _ctx.FrameSync;
            ulong producerValue = hasRTNodes
                ? (halSync?.RtComplete(frameIdx) ?? sync.RtComplete(frameIdx))
                : (halSync?.RasterComplete(frameIdx) ?? sync.RasterComplete(frameIdx));

            if (halSync != null)
            {
                halSync.SetPpComplete(frameIdx, producerValue);
                if (!GameRenderer.DeferPresentationSemaphoreSignal())
                    halSync.SetPresentationReadyIfUnreserved(frameIdx, producerValue);
            }
            else
            {
                sync.SetPpComplete(frameIdx, producerValue);
                if (!GameRenderer.DeferPresentationSemaphoreSignal())
                    sync.SetPresentationReadyIfUnreserved(frameIdx, producerValue);
            }
        }

        public void WaitForPostProcessGpuComplete(int frameIdx)
        {
            var fence = _postProcessFences[frameIdx];
            if (fence.Handle != 0)
            {
                var result = _ctx.Vk.WaitForFences(_ctx.Device, 1, ref fence, true, RtFenceTimeoutNs);
                if (result != Result.Success)
                    EngineDiagnostics.PrintEditor($"[VulkanRT] PP fence wait failed ({result}, frame {frameIdx}).");
            }
        }

        public bool IsPostProcessGpuComplete(int frameIdx)
        {
            if ((uint)frameIdx >= (uint)_postProcessFences.Length)
                return true;
            var fence = _postProcessFences[frameIdx];
            if (fence.Handle == 0)
                return true;
            var status = _ctx.Vk.GetFenceStatus(_ctx.Device, fence);
            return status == Result.Success;
        }

        /// <summary>
        /// Copy MainLinearDepth mip0 into this frame's PP slot. Call from the raster CB after
        /// opaque linear depth is final (post Hi-Z). Bloom sky-reject samples the copy so the
        /// next overlapped frame cannot clear MainLinearDepth out from under PP.
        /// </summary>
        public unsafe void CapturePostProcessLinearDepth(CommandBuffer cmd, int frameIdx)
        {
            int slot = frameIdx & 1;
            int w = _renderWidth;
            int h = _renderHeight;
            if (w <= 0 || h <= 0 || _renderLinearDepthImage.Handle == 0)
                return;

            if (_ppLinearDepthW != w || _ppLinearDepthH != h
                || _ppLinearDepth[0].Handle == 0 || _ppLinearDepth[1].Handle == 0)
            {
                for (int i = 0; i < 2; i++)
                {
                    if (_ppLinearDepthView[i].Handle != 0)
                        DestroyPublicImage(_ppLinearDepth[i], _ppLinearDepthMem[i], _ppLinearDepthView[i]);
                    _ppLinearDepth[i] = default;
                    _ppLinearDepthMem[i] = default;
                    _ppLinearDepthView[i] = default;
                    _ppLinearDepthValid[i] = false;
                }
                _ppLinearDepthW = w;
                _ppLinearDepthH = h;
                for (int i = 0; i < 2; i++)
                {
                    (_ppLinearDepth[i], _ppLinearDepthMem[i], _) = CreateInternalImage(
                        (uint)w, (uint)h, Format.R32Sfloat,
                        ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.StorageBit);
                    _ppLinearDepthView[i] = CreateView(_ppLinearDepth[i], Format.R32Sfloat);
                }
            }

            if (_ppLinearDepth[slot].Handle == 0)
                return;

            var range = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
            var barriers = stackalloc ImageMemoryBarrier[2];
            barriers[0] = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = ImageLayout.General,
                NewLayout = ImageLayout.TransferSrcOptimal,
                Image = _renderLinearDepthImage,
                SubresourceRange = range,
                SrcAccessMask = AccessFlags.ShaderWriteBit | AccessFlags.ColorAttachmentWriteBit | AccessFlags.ShaderReadBit,
                DstAccessMask = AccessFlags.TransferReadBit
            };
            barriers[1] = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = ImageLayout.Undefined,
                NewLayout = ImageLayout.TransferDstOptimal,
                Image = _ppLinearDepth[slot],
                SubresourceRange = range,
                SrcAccessMask = AccessFlags.None,
                DstAccessMask = AccessFlags.TransferWriteBit
            };
            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 2, barriers);

            var region = new ImageCopy
            {
                SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                Extent = new Extent3D((uint)w, (uint)h, 1)
            };
            _ctx.Vk.CmdCopyImage(cmd, _renderLinearDepthImage, ImageLayout.TransferSrcOptimal,
                _ppLinearDepth[slot], ImageLayout.TransferDstOptimal, 1, &region);

            barriers[0] = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = ImageLayout.TransferSrcOptimal,
                NewLayout = ImageLayout.General,
                Image = _renderLinearDepthImage,
                SubresourceRange = range,
                SrcAccessMask = AccessFlags.TransferReadBit,
                DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit | AccessFlags.ColorAttachmentWriteBit
            };
            barriers[1] = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = ImageLayout.TransferDstOptimal,
                NewLayout = ImageLayout.General,
                Image = _ppLinearDepth[slot],
                SubresourceRange = range,
                SrcAccessMask = AccessFlags.TransferWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit
            };
            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 2, barriers);
            _ppLinearDepthValid[slot] = true;
        }

        private unsafe void ApplyPostProcessingChain(List<PostProcess>? postProcesses, CameraComponent? camera, bool hasRTNodes, CommandBuffer _renderCommandBuffer, int frameIdx)
        {
            int fIdx = frameIdx & 1;
            PostProcessFrameIndex = fIdx;
            // Prefer HybridHdr only when TraceRays+compose actually ran this frame.
            // HasAnyRTNodes alone can point at stale/empty hybrid while BLAS is still pending.
            bool useHybridHdr = LastOutputIsHybrid && _hybridHdrImage.Handle != 0;
            var targetImg = useHybridHdr ? _hybridHdrImage : _renderColorImage;
            var targetView = useHybridHdr ? _hybridHdrView : _renderColorView;
            if (targetImg.Handle == 0)
                return;

            bool wantsDoF = camera != null && camera.EnableDepthOfField && camera.DoFIntensity > 0.001f;
            bool anyEnabledHdr = false;
            AcesTonemapPostProcess? acesPp = null;
            if (postProcesses != null)
            {
                for (int i = 0; i < postProcesses.Count; i++)
                {
                    var pp = postProcesses[i];
                    if (pp is AcesTonemapPostProcess aces)
                    {
                        acesPp = aces;
                        continue;
                    }
                    if (pp.Enabled)
                        anyEnabledHdr = true;
                }
            }
            bool acesEnabled = acesPp != null && acesPp.Enabled;
            // RT frames force a separate PP CB so present-resolve can sample HybridHdr.
            // ACES film runs only when that PP is enabled — never as a silent renderer default.
            if (!wantsDoF && !anyEnabledHdr && !acesEnabled && !hasRTNodes)
            {
                // Raster may have deferred tonemap because NeedsSeparatePostProcessPass was set
                // (sticky hybrid after RT delete). Still write MainSdr or SceneView freezes.
                if (GameRenderer.Current?.NeedsSeparatePostProcessPass == true
                    && GameRenderer.Current.RasterManager is VulkanRasterManager deferredPresent)
                    deferredPresent.RenderLinearPresentAfterPostProcessing(_renderCommandBuffer);
                return;
            }

            if ((wantsDoF || anyEnabledHdr)
                && (_postProcessImages[fIdx].Handle == 0 || _postProcessW != _renderWidth || _postProcessH != _renderHeight))
            {
                if (_postProcessImages[fIdx].Handle != 0) DestroyPublicImage(_postProcessImages[fIdx], _postProcessMemories[fIdx], _postProcessViews[fIdx]);
                _postProcessW = _renderWidth; _postProcessH = _renderHeight;
                (_postProcessImages[fIdx], _postProcessMemories[fIdx], _) = CreateInternalImage((uint)_renderWidth, (uint)_renderHeight, Format.R16G16B16A16Sfloat, ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.ColorAttachmentBit);
                _postProcessViews[fIdx] = CreateView(_postProcessImages[fIdx], Format.R16G16B16A16Sfloat);
                TransitionImageLayout(_renderCommandBuffer, _postProcessImages[fIdx], Format.R16G16B16A16Sfloat, ImageLayout.Undefined, ImageLayout.General);
            }

            Image currentSrc = targetImg;
            ImageView currentSrcView = targetView;
            Image currentDst = _postProcessImages[fIdx];
            ImageView currentDstView = _postProcessViews[fIdx];

            bool anyApplied = false;

            if (wantsDoF && camera != null)
            {
                _cameraDepthOfFieldPass ??= new CameraDepthOfFieldPass();
                _cameraDepthOfFieldPass.Apply(this, _renderCommandBuffer, currentSrc, currentSrcView, currentDst, currentDstView, camera, fIdx);
                anyApplied = true;
                (currentSrc, currentDst) = (currentDst, currentSrc);
                (currentSrcView, currentDstView) = (currentDstView, currentSrcView);
            }

            if (anyEnabledHdr && postProcesses != null)
            {
                foreach (var pp in postProcesses)
                {
                    if (pp is AcesTonemapPostProcess)
                        continue; // ACES is HDR→SDR present, not an HDR ping-pong pass

                    if (pp.Enabled)
                    {
                        pp.ApplyVulkan(this, _renderCommandBuffer, currentSrc, currentSrcView, currentDst, currentDstView, camera!);
                        anyApplied = true;

                        var tmpImg = currentSrc; currentSrc = currentDst; currentDst = tmpImg;
                        var tmpView = currentSrcView; currentSrcView = currentDstView; currentDstView = tmpView;
                    }
                }

                if (anyApplied && currentSrc.Handle == _postProcessImages[fIdx].Handle)
                {
                    var copyBarrier = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = _postProcessImages[fIdx], SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.ShaderWriteBit, DstAccessMask = AccessFlags.TransferReadBit };
                    var dstBarrier = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = targetImg, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit, DstAccessMask = AccessFlags.TransferWriteBit };
                    var barriersCopy = stackalloc ImageMemoryBarrier[2] { copyBarrier, dstBarrier };
                    VulkanSync.SubmitBarriers(_ctx.Vk, _renderCommandBuffer, 0, 0, null, 0, null, 2, barriersCopy);

                    var subresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1);
                    var region = new ImageCopy { SrcSubresource = subresource, DstSubresource = subresource, Extent = new Extent3D((uint)_renderWidth, (uint)_renderHeight, 1) };
                    _ctx.Vk.CmdCopyImage(_renderCommandBuffer, _postProcessImages[fIdx], ImageLayout.General, targetImg, ImageLayout.General, 1, &region);

                    var restoreBarrier = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = targetImg, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.TransferWriteBit, DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit };
                    VulkanSync.SubmitBarriers(_ctx.Vk, _renderCommandBuffer, 0, 0, null, 0, null, 1, &restoreBarrier);
                }
            }

            // Present: ACES film only when that PP is enabled; otherwise linear HDR→MainSdr.
            if (GameRenderer.Current?.RasterManager is VulkanRasterManager presentRaster)
            {
                if (acesEnabled)
                    acesPp!.ApplyVulkan(this, _renderCommandBuffer, targetImg, targetView, targetImg, targetView, camera!);
                else if (anyApplied || hasRTNodes || wantsDoF)
                    presentRaster.RenderLinearPresentAfterPostProcessing(_renderCommandBuffer);
            }
        }

        public Tex2D GetNonGuiTexture(Tex2D tex)
        {
            if (tex == null) return null;
            if (!tex.IsGuiPreview || tex.Path == null) return tex;

            lock (_textureLock)
            {
                foreach (var kv in _textureCache)
                {
                    if (!kv.Key.IsGuiPreview && kv.Key.Path == tex.Path)
                    {
                        return kv.Key;
                    }
                }

                var matTex = CreateMaterialTexFromPath(tex.Path);
                if (matTex == null) return tex;
                ImportTexture(matTex);
                return matTex;
            }
        }

        /// <summary>
        /// Clone a logical/project-relative texture path into a material-safe Tex2D.
        /// Resolves via <see cref="ResourceManager.GetPath"/> — never pass relative paths to
        /// <see cref="Tex2D(string)"/> directly (that uses <c>File.Exists</c> against CWD).
        /// </summary>
        private static Tex2D? CreateMaterialTexFromPath(string logicalPath)
        {
            if (string.IsNullOrWhiteSpace(logicalPath))
                return null;

            try
            {
                return ResourceManager.LoadTexture(logicalPath, forGuiPreview: false, applyTextureQuality: true);
            }
            catch (Exception ex)
            {
                EngineDiagnostics.PrintEditor($"[VulkanRTManager] Material texture load failed for '{logicalPath}': {ex.Message}");
                return null;
            }
        }

        private int _materialTexturesBecameReady;

        /// <summary>
        /// True after <see cref="ProcessPendingTextureImports"/> uploaded at least one real map
        /// since the last <see cref="ConsumeMaterialTexturesBecameReady"/> call.
        /// </summary>
        public bool ConsumeMaterialTexturesBecameReady()
        {
            int n = System.Threading.Interlocked.Exchange(ref _materialTexturesBecameReady, 0);
            return n > 0;
        }

        /// <summary>
        /// Like <see cref="GetOrImportTexture"/> but matches DX12: do not bind a map until pixels
        /// are on the GPU. Async VFS loads (Create Build) otherwise sample Dummy2D as Normal/Metallic
        /// and kill floor diffuse; Test Project / DX12 already skipped IsLoading maps.
        /// Still queues the import so the map binds on a later frame after upload.
        /// </summary>
        public int GetOrImportTextureIfReady(Tex2D? tex)
        {
            if (tex == null)
                return -1;

            int idx = GetOrImportTexture(tex);
            if (tex.IsLoading || tex.Width <= 1 || tex.Height <= 1)
                return -1;

            lock (_textureLock)
            {
                if (idx < 0 || idx >= _vulkanTextures.Count)
                    return -1;
                var res = _vulkanTextures[idx];
                if (res.Width <= 1 || res.Height <= 1
                    || res.ImageView.Handle == 0
                    || res.ImageView.Handle == _dummy2DView.Handle)
                    return -1;
            }

            return idx;
        }

        public int GetOrImportTexture(Tex2D? tex) 
        { 
            if (tex == null || IsDisposing) return -1; 
            lock (_textureLock)
            {
                if (IsDisposing) return -1;
                // UI preview textures are loaded solely for 2-D GUI display.
                // Reusing the same Tex2D/VkImageView for a 3-D material descriptor set
                // causes layout/ownership conflicts that crash the AMD driver.
                // Instead, look up or import by *path* so each usage gets its own slot.
                if (tex.IsGuiPreview && tex.Path != null)
                {
                    // Check if we already have a non-UI slot for this path
                    string path = tex.Path;
                    foreach (var kv in _textureCache)
                    {
                        if (!kv.Key.IsGuiPreview && kv.Key.Path == path)
                        {
                            var cachedRes = _vulkanTextures[kv.Value];
                            if (cachedRes.Width <= 1 && cachedRes.Height <= 1)
                            {
                                _pendingImports[kv.Key] = kv.Value;
                            }
                            return kv.Value >= MAX_TEXTURES ? -1 : kv.Value;
                        }
                    }
                    // Create a fresh Tex2D for the material path (not IsGuiPreview)
                    var matTex = CreateMaterialTexFromPath(path);
                    if (matTex == null) return -1;
                    return ImportTexture(matTex);
                }

                if (_textureCache.TryGetValue(tex, out var idx)) 
                {
                    if (idx >= MAX_TEXTURES)
                        return -1;
                    // If it was previously imported as a dummy/loading texture, but is now ready, queue a re-import
                    var cachedRes = _vulkanTextures[idx];
                    bool sizeChanged = !tex.IsLoading
                        && tex.Width > 0
                        && tex.Height > 0
                        && (cachedRes.Width != (uint)tex.Width || cachedRes.Height != (uint)tex.Height);
                    if ((cachedRes.Width <= 1 && cachedRes.Height <= 1 && !tex.IsLoading && tex.Width > 1) || sizeChanged)
                    {
                         // Always defer — never call ImportTextureInternal here, it does a SafeSubmit
                         // which can race with the background render task.
                         if (!_pendingImports.ContainsKey(tex))
                             EngineDiagnostics.PrintEditor($"[VulkanRTManager] Texture {tex.Path ?? "unknown"} needs re-import ({tex.Width}x{tex.Height}, was {cachedRes.Width}x{cachedRes.Height}), queueing to index {idx}...");
                         _pendingImports[tex] = idx;
                         return idx;
                    }
                    
                    if (tex.VulkanTexture == null && !_toolPreview && cachedRes.Image.Handle != 0 && cachedRes.ImageView.Handle != 0 && cachedRes.Width > 0 && cachedRes.Height > 0)
                    {
                        tex.VulkanTexture = new Virtual3D.Vulkan.VulkanTexture(_ctx, cachedRes.Width, cachedRes.Height, cachedRes.Image, cachedRes.ImageView, _sampler, Format.R8G8B8A8Unorm);
                    }
                    return idx; 
                }
                return ImportTexture(tex); 
            }
        }

        private int ImportTexture(Tex2D tex)
        {
            lock (_textureLock)
            {
                if (IsDisposing) return -1;
                if (_vulkanTextures.Count >= MAX_TEXTURES)
                    return -1;
                int idx = _vulkanTextures.Count;
                _vulkanTextures.Add(new VulkanTextureResource { ImageView = _dummy2DView }); // Placeholder until ProcessPendingTextureImports runs
                _textureCache[tex] = idx;
                
                // ALWAYS defer to _pendingImports. Never call ImportTextureInternal here because:
                // - From the main thread: CompileGraph() may call this while _activeRenderTask is in-flight,
                //   causing concurrent queue submissions -> VK_ERROR_DEVICE_LOST.
                // - From background threads: obvious concurrency hazard.
                // ProcessPendingTextureImports() is called after _activeRenderTask.Wait() in GameRenderer.Render,
                // which is the only guaranteed safe window.
                EngineDiagnostics.PrintEditor($"[VulkanRTManager] Queuing import for texture {tex.Path ?? "unknown"} to slot {idx}.");
                _pendingImports[tex] = idx;
                _descriptorsDirty[0] = true;
                _descriptorsDirty[1] = true;
                return idx;
            }
        }

        /// <summary>
        /// Queue GPU imports for every material texture in the registry on the main thread,
        /// so the first geometry frame never samples placeholder dummy views.
        /// </summary>
        public void PrewarmMaterialTexturesForRegistry(ECSRegistry registry)
        {
            if (registry == null) return;

            for (int i = 0; i < registry.EntityCount; i++)
            {
                if (!registry.EntityActive[i] || (registry.ComponentMask[i] & ECSRegistry.MaskRenderable) == 0)
                    continue;

                PrewarmMaterialTextures(registry.Renderables[i].Material);
            }
        }

        private void PrewarmMaterialTextures(Material? mat)
        {
            if (mat == null) return;

            if (mat is MaterialPBR pbr)
            {
                GetOrImportTexture(pbr.AlbedoMap);
                GetOrImportTexture(pbr.NormalMap);
                GetOrImportTexture(pbr.MetallicMap);
                GetOrImportTexture(pbr.RoughnessMap);
                GetOrImportTexture(pbr.AOMap);
                GetOrImportTexture(pbr.EmissiveMap);
                GetOrImportTexture(pbr.HeightMap);
                GetOrImportTexture(pbr.LightmapMap);
            }
            else if (mat is MaterialSimple simple)
            {
                GetOrImportTexture(simple.DiffuseTexture);
                GetOrImportTexture(simple.NormalMap);
            }
            else if (mat is UserMaterial userMat)
            {
                foreach (var kvp in userMat.Textures)
                {
                    if (kvp.Value != null)
                        GetOrImportTexture(kvp.Value);
                }
            }
            else if (mat is MaterialTerrain terrainMat)
            {
                var terrain = terrainMat.Terrain;
                if (terrain == null) return;
                for (int i = 0; i < TerrainData.MaxLayers; i++)
                {
                    GetOrImportTexture(terrain.Layers[i].AlbedoMap);
                    GetOrImportTexture(terrain.Layers[i].NormalMap);
                    GetOrImportTexture(terrain.Layers[i].SpecularMap);
                    GetOrImportTexture(terrain.Layers[i].LayerMapTexture);
                }
            }
        }

        public void ProcessPendingTextureImports()
        {
            if (IsDisposing)
            {
                _pendingImports.Clear();
                return;
            }

            if (System.Threading.Thread.CurrentThread.ManagedThreadId != _mainThreadId)
            {
                throw new InvalidOperationException("ProcessPendingTextureImports must be called from the main thread.");
            }
            
            if (_pendingImports.IsEmpty) return;
            
            lock (_textureLock)
            {
                var keys = _pendingImports.Keys.ToList();
                foreach (var tex in keys)
                {
                    if (_pendingImports.TryRemove(tex, out var idx))
                    {
                        if (tex.IsLoading || tex.Width <= 0 || tex.Height <= 0)
                        {
                            _pendingImports[tex] = idx;
                            continue;
                        }

                        EngineDiagnostics.PrintEditor($"[VulkanRTManager] Main thread importing deferred texture {tex.Path ?? "unknown"} to slot {idx}...");
                        try
                        {
                            ImportTextureInternal(tex, idx);
                            System.Threading.Interlocked.Increment(ref _materialTexturesBecameReady);
                        }
                        catch (Exception ex)
                        {
                            EngineDiagnostics.PrintEditor($"[VulkanRTManager] Failed importing {tex.Path ?? "unknown"} to slot {idx}: {ex.Message}");
                            if (idx < _vulkanTextures.Count)
                                _vulkanTextures[idx] = new VulkanTextureResource { ImageView = _dummy2DView };
                            _descriptorsDirty[0] = true;
                            _descriptorsDirty[1] = true;
                        }
                    }
                }
            }
        }

        // Material resolution is owned by EngineSettings.TextureQuality / .tex cook — trust uploaded pixels.

        private static byte[] DownscaleRgba8(byte[] src, int srcW, int srcH, int dstW, int dstH)
        {
            if (srcW == dstW && srcH == dstH && src.Length >= srcW * srcH * 4)
                return src;

            byte[] dst = new byte[dstW * dstH * 4];
            for (int y = 0; y < dstH; y++)
            {
                int sy = y * srcH / dstH;
                for (int x = 0; x < dstW; x++)
                {
                    int sx = x * srcW / dstW;
                    int si = (sy * srcW + sx) * 4;
                    int di = (y * dstW + x) * 4;
                    if ((uint)(si + 3) < (uint)src.Length)
                    {
                        dst[di] = src[si];
                        dst[di + 1] = src[si + 1];
                        dst[di + 2] = src[si + 2];
                        dst[di + 3] = src[si + 3];
                    }
                    else
                    {
                        dst[di] = dst[di + 1] = dst[di + 2] = dst[di + 3] = 255;
                    }
                }
            }
            return dst;
        }

        private bool TryCreateTextureImage(uint w, uint h, uint mipLevels, Format format, out Image image, out DeviceMemory memory, out ulong allocatedBytes)
        {
            image = default;
            memory = default;
            allocatedBytes = 0;

            var imgInfo = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                ImageType = ImageType.Type2D,
                Format = format,
                Extent = new Extent3D(w, h, 1),
                MipLevels = mipLevels,
                ArrayLayers = 1,
                Samples = SampleCountFlags.Count1Bit,
                Tiling = ImageTiling.Optimal,
                Usage = ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit,
                SharingMode = SharingMode.Exclusive,
                InitialLayout = ImageLayout.Undefined
            };

            Result createResult = _ctx.Vk.CreateImage(_ctx.Device, &imgInfo, null, out image);
            if (createResult != Result.Success || image.Handle == 0)
            {
                EngineDiagnostics.PrintEditor($"[VulkanRTManager] CreateImage failed ({w}x{h}, mips={mipLevels}): {createResult}");
                image = default;
                return false;
            }

            MemoryRequirements reqs;
            _ctx.Vk.GetImageMemoryRequirements(_ctx.Device, image, out reqs);
            if (reqs.Size == 0)
            {
                EngineDiagnostics.PrintEditor($"[VulkanRTManager] GetImageMemoryRequirements returned size 0 ({w}x{h}).");
                _ctx.Vk.DestroyImage(_ctx.Device, image, null);
                image = default;
                return false;
            }

            var allocInfo = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                AllocationSize = reqs.Size,
                MemoryTypeIndex = FindMemoryType(reqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
            };

            Result allocResult = _ctx.Vk.AllocateMemory(_ctx.Device, &allocInfo, null, out memory);
            if (allocResult != Result.Success || memory.Handle == 0)
            {
                EngineDiagnostics.PrintEditor($"[VulkanRTManager] AllocateMemory failed ({w}x{h}, {reqs.Size / (1024 * 1024)} MB): {allocResult}");
                _ctx.Vk.DestroyImage(_ctx.Device, image, null);
                image = default;
                memory = default;
                return false;
            }

            if (_ctx.Vk.BindImageMemory(_ctx.Device, image, memory, 0) != Result.Success)
            {
                EngineDiagnostics.PrintEditor($"[VulkanRTManager] BindImageMemory failed ({w}x{h}).");
                _ctx.Vk.DestroyImage(_ctx.Device, image, null);
                _ctx.Vk.FreeMemory(_ctx.Device, memory, null);
                image = default;
                memory = default;
                return false;
            }

            allocatedBytes = reqs.Size;
            return true;
        }

        private void ImportTextureInternal(Tex2D tex, int idx)
        {
            // Replacing a VkImage TraceRays is still sampling device-lost the GPU a few
            // seconds after load, once async textures finished decoding.
            if (!WaitAllSubmittedRtFences())
            {
                EngineDiagnostics.PrintEditor($"[VulkanRT] Deferring texture import for {tex.Path ?? "unknown"} — raytracing still on the GPU.");
                _pendingImports[tex] = idx;
                return;
            }

            // Always upload a dedicated GPU image for the material texture array.
            // Reusing tex.VulkanTexture (which may be bound by the UI/content browser at the
            // same time) caused AMD driver timeouts when the first 3D draw sampled it.
            byte[] srcPixels = tex.GetPixelData();
            int srcW = tex.Width;
            int srcH = tex.Height;
            if (srcPixels.Length == 0 || srcW <= 0 || srcH <= 0)
            {
                srcPixels = new byte[] { 255, 255, 255, 255 };
                srcW = 1;
                srcH = 1;
            }

            uint w = (uint)srcW;
            uint h = (uint)srcH;

            byte[] pixels = DownscaleRgba8(srcPixels, srcW, srcH, (int)w, (int)h);
            const Format format = Format.R8G8B8A8Unorm;

            // Dispose any previous GPU image at this slot (re-import after async load completes)
            if (idx < _vulkanTextures.Count)
            {
                var prev = _vulkanTextures[idx];
                if (prev.Image.Handle != 0)
                {
                    _ctx.Vk.DestroyImageView(_ctx.Device, prev.ImageView, null);
                    _ctx.Vk.DestroyImage(_ctx.Device, prev.Image, null);
                    if (prev.Memory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, prev.Memory, null);
                }
            }

            // Drop any prior owned GPU copy on the Tex2D so we do not keep two full-res images.
            // Secondary RTs (toolPreview / cinematic export) must never touch the shared pointer —
            // disposing it frees Scene View's image and leaves rain/materials sampling garbage.
            if (!_toolPreview && tex.VulkanTexture != null && !tex.VulkanTexture.IsWrapper)
            {
                tex.VulkanTexture.Dispose();
                tex.VulkanTexture = null;
            }

            Image image = default;
            DeviceMemory memory = default;
            uint mipLevels = 1;
            bool generateMipmaps = false;
            ulong allocatedBytes = 0;

            // Create + allocate; on OOM keep halving until 1x1 so bake does not crash.
            while (true)
            {
                generateMipmaps = tex.GenerateMipmaps && w > 1 && h > 1;
                mipLevels = generateMipmaps ? (uint)(Math.Floor(Math.Log2(Math.Max(w, h))) + 1) : 1u;

                if (TryCreateTextureImage(w, h, mipLevels, format, out image, out memory, out allocatedBytes))
                    break;

                if (w <= 1 && h <= 1)
                {
                    EngineDiagnostics.PrintEditor($"[VulkanRTManager] Unable to allocate even 1x1 for {tex.Path ?? "unknown"}; leaving dummy slot {idx}.");
                    _vulkanTextures[idx] = new VulkanTextureResource { ImageView = _dummy2DView };
                    _descriptorsDirty[0] = true;
                    _descriptorsDirty[1] = true;
                    return;
                }

                uint nextW = Math.Max(1u, w / 2);
                uint nextH = Math.Max(1u, h / 2);
                EngineDiagnostics.PrintEditor($"[VulkanRTManager] Retrying texture import at {nextW}x{nextH} after allocation failure.");
                pixels = DownscaleRgba8(pixels, (int)w, (int)h, (int)nextW, (int)nextH);
                w = nextW;
                h = nextH;
            }

            var viewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = image,
                ViewType = ImageViewType.Type2D,
                Format = format,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, mipLevels, 0, 1)
            };
            if (_ctx.Vk.CreateImageView(_ctx.Device, &viewInfo, null, out var view) != Result.Success || view.Handle == 0)
            {
                EngineDiagnostics.PrintEditor($"[VulkanRTManager] CreateImageView failed for {tex.Path ?? "unknown"}; freeing image.");
                _ctx.Vk.DestroyImage(_ctx.Device, image, null);
                _ctx.Vk.FreeMemory(_ctx.Device, memory, null);
                _vulkanTextures[idx] = new VulkanTextureResource { ImageView = _dummy2DView };
                _descriptorsDirty[0] = true;
                _descriptorsDirty[1] = true;
                return;
            }

            using (var staging = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, (ulong)pixels.Length, BufferUsageFlags.TransferSrcBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit))
            {
                fixed (byte* pPixels = pixels) staging.CopyFrom(pPixels, (ulong)pixels.Length);
                ExecuteOneTimeCommands(cmd =>
                {
                    var b1 = new ImageMemoryBarrier
                    {
                        SType = StructureType.ImageMemoryBarrier,
                        OldLayout = ImageLayout.Undefined,
                        NewLayout = ImageLayout.TransferDstOptimal,
                        Image = image,
                        SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                        DstAccessMask = AccessFlags.TransferWriteBit
                    };
                    VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &b1);

                    var region = new BufferImageCopy
                    {
                        BufferOffset = 0,
                        ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                        ImageExtent = new Extent3D(w, h, 1)
                    };
                    _ctx.Vk.CmdCopyBufferToImage(cmd, staging.Buffer, image, ImageLayout.TransferDstOptimal, 1, &region);

                    if (generateMipmaps)
                        GenerateMipmapsForImage(cmd, image, format, w, h, mipLevels);
                    else
                    {
                        var b2 = new ImageMemoryBarrier
                        {
                            SType = StructureType.ImageMemoryBarrier,
                            OldLayout = ImageLayout.TransferDstOptimal,
                            NewLayout = ImageLayout.ShaderReadOnlyOptimal,
                            Image = image,
                            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                            SrcAccessMask = AccessFlags.TransferWriteBit,
                            DstAccessMask = AccessFlags.ShaderReadBit
                        };
                        VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &b2);
                    }
                });
            }

            _vulkanTextures[idx] = new VulkanTextureResource { Image = image, Memory = memory, ImageView = view, Width = w, Height = h, MipLevels = mipLevels };
            EngineDiagnostics.PrintEditor($"[VulkanRTManager] Imported texture to slot {idx}: {tex.Path ?? "unknown"} ({w}x{h}, mips={mipLevels}) Handle: 0x{image.Handle:x}");
            // Tool-preview RTs keep private VkImages for their descriptor sets, but must NOT
            // overwrite Tex2D.VulkanTexture — that pointer is shared engine-wide. Stealing it
            // then DestroyImage on dispose leaves SceneView sampling freed memory (~4 FPS).
            if (!_toolPreview)
                tex.VulkanTexture = new Virtual3D.Vulkan.VulkanTexture(_ctx, w, h, image, view, _sampler, format);
            // Full-res CPU mirrors are no longer needed once the GPU copy exists (game builds).
            if (ProjectInfo.Mode == EngineMode.Game)
                tex.ReleaseRetainedCpuPixels();
            if (allocatedBytes >= 1024 * 1024)
                MemDiag.Alloc("texture.GPU", (long)allocatedBytes, $"{tex.Path ?? "unknown"} {w}x{h} mips={mipLevels}");
            try
            {
                long gpuBytes = allocatedBytes > 0
                    ? (long)allocatedBytes
                    : ResourceLoadTrace.EstimateMipChainBytes((int)w, (int)h, (int)mipLevels);
                ResourceLoadTrace.NoteTextureGpu(tex.Path, (int)w, (int)h, (int)mipLevels, gpuBytes, tex.IsGuiPreview);
            }
            catch { /* ignore */ }
            _descriptorsDirty[0] = true;
            _descriptorsDirty[1] = true;
        }

        private unsafe void GenerateMipmapsForImage(CommandBuffer cmd, Image image, Format format, uint width, uint height, uint mipLevels)
        {
            FormatProperties formatProperties;
            _ctx.Vk.GetPhysicalDeviceFormatProperties(_ctx.PhysicalDevice, format, out formatProperties);
            if (!formatProperties.OptimalTilingFeatures.HasFlag(FormatFeatureFlags.SampledImageFilterLinearBit))
            {
                var fallback = new ImageMemoryBarrier
                {
                    SType = StructureType.ImageMemoryBarrier,
                    OldLayout = ImageLayout.TransferDstOptimal,
                    NewLayout = ImageLayout.ShaderReadOnlyOptimal,
                    Image = image,
                    SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, mipLevels, 0, 1),
                    SrcAccessMask = AccessFlags.TransferWriteBit,
                    DstAccessMask = AccessFlags.ShaderReadBit
                };
                VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &fallback);
                return;
            }

            var barrier = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                Image = image,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };

            int mipWidth = (int)width;
            int mipHeight = (int)height;

            // Mip levels 1..N-1 start as UNDEFINED — blit destinations must be TRANSFER_DST_OPTIMAL
            if (mipLevels > 1)
            {
                var initHigherMips = new ImageMemoryBarrier
                {
                    SType = StructureType.ImageMemoryBarrier,
                    OldLayout = ImageLayout.Undefined,
                    NewLayout = ImageLayout.TransferDstOptimal,
                    Image = image,
                    SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 1, mipLevels - 1, 0, 1),
                    DstAccessMask = AccessFlags.TransferWriteBit
                };
                VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &initHigherMips);
            }

            for (uint i = 1; i < mipLevels; i++)
            {
                barrier.SubresourceRange.BaseMipLevel = i - 1;
                barrier.OldLayout = ImageLayout.TransferDstOptimal;
                barrier.NewLayout = ImageLayout.TransferSrcOptimal;
                barrier.SrcAccessMask = AccessFlags.TransferWriteBit;
                barrier.DstAccessMask = AccessFlags.TransferReadBit;
                VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &barrier);

                var blit = new ImageBlit
                {
                    SrcOffsets = new ImageBlit.SrcOffsetsBuffer
                    {
                        Element0 = new Offset3D(0, 0, 0),
                        Element1 = new Offset3D(mipWidth, mipHeight, 1)
                    },
                    SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, i - 1, 0, 1),
                    DstOffsets = new ImageBlit.DstOffsetsBuffer
                    {
                        Element0 = new Offset3D(0, 0, 0),
                        Element1 = new Offset3D(mipWidth > 1 ? mipWidth / 2 : 1, mipHeight > 1 ? mipHeight / 2 : 1, 1)
                    },
                    DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, i, 0, 1)
                };
                _ctx.Vk.CmdBlitImage(cmd, image, ImageLayout.TransferSrcOptimal, image, ImageLayout.TransferDstOptimal, 1, &blit, Filter.Linear);

                barrier.OldLayout = ImageLayout.TransferSrcOptimal;
                barrier.NewLayout = ImageLayout.ShaderReadOnlyOptimal;
                barrier.SrcAccessMask = AccessFlags.TransferReadBit;
                barrier.DstAccessMask = AccessFlags.ShaderReadBit;
                VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &barrier);

                if (mipWidth > 1) mipWidth /= 2;
                if (mipHeight > 1) mipHeight /= 2;
            }

            barrier.SubresourceRange.BaseMipLevel = mipLevels - 1;
            barrier.OldLayout = ImageLayout.TransferDstOptimal;
            barrier.NewLayout = ImageLayout.ShaderReadOnlyOptimal;
            barrier.SrcAccessMask = AccessFlags.TransferWriteBit;
            barrier.DstAccessMask = AccessFlags.ShaderReadBit;
            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &barrier);
        }

        public bool ExecuteOneTimeCommands(Action<CommandBuffer> action)
            => ExecuteOneTimeCommands(action, null);

        /// <param name="waitForFenceBeforeSubmit">
        /// Optional fence to wait on before recording (e.g. post-process fence so outline reads finalized color).
        /// Uses a dedicated one-time fence instead of draining the whole device.
        /// </param>
        /// <returns>False when the submit was skipped or the fence wait timed out.</returns>
        public bool ExecuteOneTimeCommands(Action<CommandBuffer> action, Fence? waitForFenceBeforeSubmit)
        {
            // Nested calls (e.g. GetOrRegisterMeshGlobal during EditorSelectionOutline) must append
            // to the outer command buffer instead of resetting the shared one-time fence.
            if (t_recordingOneTimeCmd is CommandBuffer activeCmd)
            {
                action(activeCmd);
                // Nested: GPU work has not completed yet — caller must not treat this as a
                // finished present publish (UiStable readIdx flip).
                return false;
            }

            // CopySdrToUiStable (TP worker) and scene/IBL one-time uploads race the same fence —
            // concurrent WaitForFences + QueueSubmit2 is a Vulkan THREADING ERROR.
            lock (_oneTimeCommandLock)
            {
                EnsureOneTimeCommandFence();
                // Wait OUTSIDE QueueLock — holding the lock across vkWaitForFences blocks every other
                // submit (swapchain UI, tool-preview raster) for the duration of the wait.
                // Cap waits: an infinite wait here freezes the editor when the graphics queue is wedged.
                if (waitForFenceBeforeSubmit is Fence waitFence && waitFence.Handle != 0)
                {
                    var priorWait = _ctx.Vk.WaitForFences(_ctx.Device, 1, ref waitFence, true, RtFenceTimeoutNs);
                    if (priorWait != Result.Success)
                    {
                        EngineDiagnostics.PrintEditor($"[VulkanRT] ExecuteOneTimeCommands skipped — prior fence still live ({priorWait}).");
                        return false;
                    }
                }

                var idle = _ctx.Vk.WaitForFences(_ctx.Device, 1, ref _oneTimeCommandFence, true, RtFenceTimeoutNs);
                if (idle != Result.Success)
                {
                    EngineDiagnostics.PrintEditor($"[VulkanRT] ExecuteOneTimeCommands skipped — one-time fence still live ({idle}).");
                    return false;
                }

                // Prior timed-out submit finished — free its pool before the next reset/submit.
                ReleasePendingOneTimePool();

                lock (_ctx.QueueLock)
                {
                    _ctx.Vk.ResetFences(_ctx.Device, 1, ref _oneTimeCommandFence);
                }

                var poolInfo = new CommandPoolCreateInfo { SType = StructureType.CommandPoolCreateInfo, QueueFamilyIndex = _ctx.QueueFamilyIndex, Flags = CommandPoolCreateFlags.TransientBit };
                _ctx.Vk.CreateCommandPool(_ctx.Device, &poolInfo, null, out var pool);
                var allocInfo = new CommandBufferAllocateInfo { SType = StructureType.CommandBufferAllocateInfo, CommandPool = pool, Level = CommandBufferLevel.Primary, CommandBufferCount = 1 };
                _ctx.Vk.AllocateCommandBuffers(_ctx.Device, &allocInfo, out var cmd);
                var beginInfo = new CommandBufferBeginInfo { SType = StructureType.CommandBufferBeginInfo, Flags = CommandBufferUsageFlags.OneTimeSubmitBit };
                _ctx.Vk.BeginCommandBuffer(cmd, &beginInfo);
                t_recordingOneTimeCmd = cmd;
                try
                {
                    action(cmd);
                    _ctx.Vk.EndCommandBuffer(cmd);
                    _ctx.SafeSubmit(cmd, _oneTimeCommandFence);
                }
                finally
                {
                    t_recordingOneTimeCmd = null;
                }

                var done = _ctx.Vk.WaitForFences(_ctx.Device, 1, ref _oneTimeCommandFence, true, RtFenceTimeoutNs);
                if (done != Result.Success)
                {
                    // Leave the fence/CB alone until the GPU finishes — freeing early device-lost.
                    _oneTimePendingPool = pool;
                    _oneTimePendingCmd = cmd;
                    EngineDiagnostics.PrintEditor($"[VulkanRT] ExecuteOneTimeCommands fence wait failed ({done}) — leaving submit queued.");
                    return false;
                }
                _ctx.Vk.FreeCommandBuffers(_ctx.Device, pool, 1, &cmd);
                _ctx.Vk.DestroyCommandPool(_ctx.Device, pool, null);
                return true;
            }
        }

        private void ReleasePendingOneTimePool()
        {
            if (_oneTimePendingPool.Handle == 0)
                return;
            if (_oneTimePendingCmd.Handle != 0)
            {
                var pendingCmd = _oneTimePendingCmd;
                _ctx.Vk.FreeCommandBuffers(_ctx.Device, _oneTimePendingPool, 1, &pendingCmd);
            }
            _ctx.Vk.DestroyCommandPool(_ctx.Device, _oneTimePendingPool, null);
            _oneTimePendingPool = default;
            _oneTimePendingCmd = default;
        }

        private void EnsureOneTimeCommandFence()
        {
            if (_oneTimeCommandFence.Handle != 0)
                return;

            var fenceInfo = new FenceCreateInfo
            {
                SType = StructureType.FenceCreateInfo,
                Flags = FenceCreateFlags.SignaledBit
            };
            _ctx.Vk.CreateFence(_ctx.Device, &fenceInfo, null, out _oneTimeCommandFence);
        }

        private void ApplyRtPostFilters(CommandBuffer cmd, Matrix4 view, Matrix4 proj, Vector3 camPos, Vector3 camForward)
        {
            // Denoiser off = leave the raw ray image alone (no temporal, no à-trous).
            if (!RtSettings.EnableDenoise)
            {
                _rtHistoryValid = false;
                if (_rtQualitySettleFrames > 0)
                    _rtQualitySettleFrames--;
                return;
            }

            if (float.IsNaN(_lastRtSoftness) || Math.Abs(RtSettings.ReflectionSoftness - _lastRtSoftness) > 0.001f)
            {
                _rtHistoryValid = false;
                _lastRtSoftness = RtSettings.ReflectionSoftness;
                RequestRtQualitySettle();
            }

            if (RtSettings.UseTemporal)
            {
                TemporalAccumulate(cmd, view, proj, camPos, camForward);
                CopyResultToHistory(cmd);
                _rtHistoryValid = true;
            }
            else
            {
                // Do not copy into history or feed last-frame SVGF variance into à-trous —
                // that imprints the previous accumulated silhouette on the current image.
                _rtHistoryValid = false;
            }

            if (_denoisePipeline.Handle != 0)
                Denoise(cmd);

            // One settle tick per successful TraceRays+filter pass (idle SceneView reads this).
            if (_rtQualitySettleFrames > 0)
                _rtQualitySettleFrames--;
        }

        private void Denoise(CommandBuffer cmd)
        {
            // A-Trous Edge-Avoiding Filter (1–4 passes from scene RT settings)
            int[] steps = { 1, 2, 4, 8 };
            int passes = Math.Clamp(RtSettings.DenoisePasses, RtSettings.MinDenoisePasses, RtSettings.MaxDenoisePasses);
            RtSettings.Clamp();

            for (int p = 0; p < passes; p++)
            {
                int step = steps[p];
                var barrierToGen = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = _rayResultImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.ShaderWriteBit, DstAccessMask = AccessFlags.ShaderReadBit };
                var denoiseBarrierToGen = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = _denoiseImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit | AccessFlags.TransferReadBit, DstAccessMask = AccessFlags.ShaderWriteBit };
                var varianceBarrier = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = _historyVarianceImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.ShaderWriteBit, DstAccessMask = AccessFlags.ShaderReadBit };
                VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &barrierToGen);
                VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &varianceBarrier);
                VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &denoiseBarrierToGen);

                _ctx.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _denoisePipeline);
                var ds = _denoiseDescriptorSets[GameRenderer.FrameIndex]; _ctx.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _denoisePipelineLayout, 0, 1, &ds, 0, null);
                
                var constants = new DenoiseConstants
                {
                    StepSize = step,
                    DebugMode = DenoiserDebugMode,
                    FireflyThreshold = RtSettings.FireflyThreshold,
                    FireflyMix = RtSettings.FireflyMix,
                    PhiDepthScale = RtSettings.DepthSensitivity,
                    PhiNormalScale = RtSettings.NormalSensitivity,
                    PhiLumaScale = RtSettings.LumaSensitivity,
                    SpatialStrength = RtSettings.SpatialStrength,
                    EnableFirefly = RtSettings.EnableFireflyClamp ? 1 : 0,
                    RestoreAlbedo = (RtSettings.UseTemporal && p == passes - 1) ? 1 : 0,
                    UseVariance = RtSettings.UseTemporal ? 1 : 0,
                    EnableDistanceAa = RtSettings.UseDistanceRtAa ? 1 : 0
                };
                _ctx.Vk.CmdPushConstants(cmd, _denoisePipelineLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(DenoiseConstants), &constants);
                
                _ctx.Vk.CmdDispatch(cmd, ((uint)_renderWidth + 15) / 16, ((uint)_renderHeight + 15) / 16, 1);

                // Copy back to ray result image for next pass (ping-pong)
                var barrierToWrite = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.TransferSrcOptimal, Image = _denoiseImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.ShaderWriteBit, DstAccessMask = AccessFlags.TransferReadBit };
                var sharedBarrierToRead = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.TransferDstOptimal, Image = _rayResultImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), DstAccessMask = AccessFlags.TransferWriteBit };
                VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &barrierToWrite);
                VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &sharedBarrierToRead);

                var copyRegion = new ImageCopy { SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1), DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1), Extent = new Extent3D((uint)_renderWidth, (uint)_renderHeight, 1) };
                _ctx.Vk.CmdCopyImage(cmd, _denoiseImage, ImageLayout.TransferSrcOptimal, _rayResultImage, ImageLayout.TransferDstOptimal, 1, &copyRegion);

                // --- THE CRITICAL FIX: Transition BOTH back to General for the next iteration or next frame ---
                var backBarriers = stackalloc ImageMemoryBarrier[2];
                backBarriers[0] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.TransferSrcOptimal, NewLayout = ImageLayout.General, Image = _denoiseImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.TransferReadBit, DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit };
                backBarriers[1] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.TransferDstOptimal, NewLayout = ImageLayout.General, Image = _rayResultImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.TransferWriteBit, DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit };
                VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 2, backBarriers);
            }
        }

        private void CopyResultToHistory(CommandBuffer cmd)
        {
            // Copy result to history for next frame
            var historyBarrierToDst = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.TransferDstOptimal, Image = _historyImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit, DstAccessMask = AccessFlags.TransferWriteBit };
            var historyNormalBarrierToDst = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.TransferDstOptimal, Image = _historyNormalImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit, DstAccessMask = AccessFlags.TransferWriteBit };
            var historyVarianceBarrierToDst = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.TransferDstOptimal, Image = _historyVarianceImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit, DstAccessMask = AccessFlags.TransferWriteBit };
            
            var resultBarrierToSrc = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.TransferSrcOptimal, Image = _rayResultImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.ShaderWriteBit, DstAccessMask = AccessFlags.TransferReadBit };
            var normalBarrierToSrc = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.TransferSrcOptimal, Image = _renderNormalImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.ShaderWriteBit, DstAccessMask = AccessFlags.TransferReadBit };
            var varianceBarrierToSrc = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.TransferSrcOptimal, Image = _renderVarianceImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.ShaderWriteBit, DstAccessMask = AccessFlags.TransferReadBit };

            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &historyBarrierToDst);
            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &historyNormalBarrierToDst);
            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &historyVarianceBarrierToDst);
            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &resultBarrierToSrc);
            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &normalBarrierToSrc);
            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &varianceBarrierToSrc);
            
            var historyCopyRegion = new ImageCopy { SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1), DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1), Extent = new Extent3D((uint)_renderWidth, (uint)_renderHeight, 1) };
            _ctx.Vk.CmdCopyImage(cmd, _rayResultImage, ImageLayout.TransferSrcOptimal, _historyImage, ImageLayout.TransferDstOptimal, 1, &historyCopyRegion);
            _ctx.Vk.CmdCopyImage(cmd, _renderNormalImage, ImageLayout.TransferSrcOptimal, _historyNormalImage, ImageLayout.TransferDstOptimal, 1, &historyCopyRegion);
            _ctx.Vk.CmdCopyImage(cmd, _renderVarianceImage, ImageLayout.TransferSrcOptimal, _historyVarianceImage, ImageLayout.TransferDstOptimal, 1, &historyCopyRegion);

            var historyBarriersBack = stackalloc ImageMemoryBarrier[6];
            historyBarriersBack[0] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.TransferDstOptimal, NewLayout = ImageLayout.General, Image = _historyImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.TransferWriteBit, DstAccessMask = AccessFlags.ShaderReadBit };
            historyBarriersBack[1] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.TransferDstOptimal, NewLayout = ImageLayout.General, Image = _historyNormalImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.TransferWriteBit, DstAccessMask = AccessFlags.ShaderReadBit };
            historyBarriersBack[2] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.TransferDstOptimal, NewLayout = ImageLayout.General, Image = _historyVarianceImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.TransferWriteBit, DstAccessMask = AccessFlags.ShaderReadBit };
            historyBarriersBack[3] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.TransferSrcOptimal, NewLayout = ImageLayout.General, Image = _rayResultImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.TransferReadBit, DstAccessMask = AccessFlags.ShaderWriteBit | AccessFlags.ShaderReadBit | AccessFlags.ColorAttachmentReadBit };
            historyBarriersBack[4] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.TransferSrcOptimal, NewLayout = ImageLayout.General, Image = _renderNormalImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.TransferReadBit, DstAccessMask = AccessFlags.ShaderWriteBit | AccessFlags.ShaderReadBit | AccessFlags.ColorAttachmentReadBit };
            historyBarriersBack[5] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.TransferSrcOptimal, NewLayout = ImageLayout.General, Image = _renderVarianceImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.TransferReadBit, DstAccessMask = AccessFlags.ShaderWriteBit | AccessFlags.ShaderReadBit };
            
            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 6, historyBarriersBack);
        }

        private void TransitionImageLayout(CommandBuffer cmd, Image image, Format format, ImageLayout oldLayout, ImageLayout newLayout, ImageAspectFlags aspect = ImageAspectFlags.ColorBit, uint mipLevels = 1, uint layerCount = 1)
        {
            VulkanSync.TransitionImageLayout(_ctx.Vk, cmd, image, format, oldLayout, newLayout, aspect, mipLevels, layerCount);
        }

        private void TemporalAccumulate(CommandBuffer cmd, Matrix4 view, Matrix4 proj, Vector3 camPos, Vector3 camForward)
        {
            if (!RtSettings.UseTemporal)
                return;
            var barrierToGen = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = _rayResultImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.ShaderWriteBit, DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit };
            var normalBarrier = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = _renderNormalImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.ShaderWriteBit, DstAccessMask = AccessFlags.ShaderReadBit };
            var albedoBarrier = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = _renderAlbedoImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.ShaderWriteBit, DstAccessMask = AccessFlags.ShaderReadBit };
            var historyBarrierToRead = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = _historyImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), DstAccessMask = AccessFlags.ShaderReadBit };
            var historyNormalBarrierToRead = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = _historyNormalImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), DstAccessMask = AccessFlags.ShaderReadBit };
            
            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &barrierToGen);
            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &normalBarrier);
            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &albedoBarrier);
            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &historyBarrierToRead);
            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &historyNormalBarrierToRead);

            _ctx.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _temporalPipeline);
            var ds = _temporalDescriptorSets[GameRenderer.FrameIndex]; _ctx.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _temporalPipelineLayout, 0, 1, &ds, 0, null);

            var constants = new TemporalConstants { 
                PrevViewProj = PrevViewProj, 
                InvView = Matrix4.Invert(view), 
                InvProj = Matrix4.Invert(proj), 
                PrevCamPos = PrevCamPos,
                HistoryAlpha = Math.Clamp(RtSettings.TemporalHistory, 0f, 0.99f),
                PrevCamForward = _prevCamForward,
                FrameCount = _rtHistoryValid ? Math.Max(_frameCount, 1) : 0,
                EnableDistanceAa = RtSettings.UseDistanceRtAa ? 1 : 0
            };
            _ctx.Vk.CmdPushConstants(cmd, _temporalPipelineLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(TemporalConstants), &constants);

            _ctx.Vk.CmdDispatch(cmd, ((uint)_renderWidth + 15) / 16, ((uint)_renderHeight + 15) / 16, 1);
        }

        /// <summary>
        /// Clears <see cref="Tex2D.VulkanTexture"/> when it still points at images owned by this RT,
        /// so SceneView can re-import instead of sampling destroyed VkImages.
        /// </summary>
        private void DetachSharedTex2DWrappersBeforeDestroy()
        {
            lock (_textureLock)
            {
                foreach (var kv in _textureCache)
                {
                    var tex = kv.Key;
                    int idx = kv.Value;
                    if (tex?.VulkanTexture == null || idx < 0 || idx >= _vulkanTextures.Count)
                        continue;
                    var res = _vulkanTextures[idx];
                    if (res.ImageView.Handle == 0)
                        continue;
                    if (tex.VulkanTexture.ImageView.Handle == res.ImageView.Handle)
                        tex.VulkanTexture = null;
                }
            }
        }

        public void Dispose()
        {
            BeginDispose();

            // Tool previews share VulkanRTContext with SceneView — never DeviceWaitIdle here.
            // Caller (I3DPreview) already waited this preview's raster fences via GameRenderer.Dispose.
            if (_ownsContext)
                _ctx.SafeDeviceWaitIdle();
            DisposeRenderContextHal();
            _cameraDepthOfFieldPass?.Dispose();
            _cameraDepthOfFieldPass = null;
            _materialBuffer?.Dispose(); _geometryBuffer?.Dispose(); _sbtBuffer?.Dispose(); _boneBuffer?.Dispose(); _lightBuffer?.Dispose();
            ClearTextureCache();
            foreach (var mesh in _meshCache.Values) DisposeImportedMesh(mesh);
            _meshCache.Clear();
            _blasPending.Clear();
            _blasPriority.Clear();
            foreach (var inst in _skeletalInstanceCache.Values) DisposeSkeletalInstance(inst);
            _skeletalInstanceCache.Clear();
            
            DisposeMainResources();
            
            if (_renderColorView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _renderColorView, null);
            if (_renderColorImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _renderColorImage, null);
            if (_renderColorMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _renderColorMemory, null);

            if (_renderVelocityView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _renderVelocityView, null);
            if (_renderVelocityImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _renderVelocityImage, null);
            if (_renderVelocityMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _renderVelocityMemory, null);

            if (_renderDepthView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _renderDepthView, null);
            if (_renderDepthImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _renderDepthImage, null);
            if (_renderDepthMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _renderDepthMemory, null);

            if (_renderNormalView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _renderNormalView, null);
            if (_renderNormalImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _renderNormalImage, null);
            if (_renderNormalMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _renderNormalMemory, null);

            if (_renderAlbedoView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _renderAlbedoView, null);
            if (_renderAlbedoImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _renderAlbedoImage, null);
            if (_renderAlbedoMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _renderAlbedoMemory, null);

            _ctx.Vk.DestroySampler(_ctx.Device, _sampler, null); 
            if (_nearestSampler.Handle != 0) _ctx.Vk.DestroySampler(_ctx.Device, _nearestSampler, null);
            if (_hiZSampler.Handle != 0) _ctx.Vk.DestroySampler(_ctx.Device, _hiZSampler, null);
            _ctx.Vk.DestroyDescriptorPool(_ctx.Device, _descriptorPool, null); 
            _ctx.Vk.DestroyDescriptorSetLayout(_ctx.Device, _rtDescriptorLayout, null);
            _ctx.Vk.DestroyDescriptorSetLayout(_ctx.Device, _textureDescriptorLayout, null);
            _ctx.Vk.DestroyDescriptorSetLayout(_ctx.Device, _denoiseDescriptorLayout, null);
            _ctx.Vk.DestroyDescriptorSetLayout(_ctx.Device, _temporalDescriptorLayout, null);

            DestroyWaterRtPipeline();
            _ctx.Vk.DestroyPipelineLayout(_ctx.Device, _pipelineLayout, null); 
            _ctx.Vk.DestroyPipeline(_ctx.Device, _rtPipeline, null);
            _ctx.Vk.DestroyPipelineLayout(_ctx.Device, _denoisePipelineLayout, null);
            _ctx.Vk.DestroyPipeline(_ctx.Device, _denoisePipeline, null);
            _ctx.Vk.DestroyPipelineLayout(_ctx.Device, _temporalPipelineLayout, null);
            _ctx.Vk.DestroyPipeline(_ctx.Device, _temporalPipeline, null);

            _ctx.Vk.DestroyDescriptorSetLayout(_ctx.Device, _skinningDescriptorLayout, null); 
            _ctx.Vk.DestroyPipelineLayout(_ctx.Device, _skinningPipelineLayout, null); 
            _ctx.Vk.DestroyPipeline(_ctx.Device, _skinningPipeline, null);
            
            _ctx.Vk.DestroyFence(_ctx.Device, _renderFences[0], null);
            _ctx.Vk.DestroyFence(_ctx.Device, _renderFences[1], null);
            _ctx.Vk.DestroyFence(_ctx.Device, _postProcessFences[0], null);
            _ctx.Vk.DestroyFence(_ctx.Device, _postProcessFences[1], null);
            ReleasePendingOneTimePool();
            if (_oneTimeCommandFence.Handle != 0)
                _ctx.Vk.DestroyFence(_ctx.Device, _oneTimeCommandFence, null);
            fixed (CommandBuffer* pCB = _commandBuffers) _ctx.Vk.FreeCommandBuffers(_ctx.Device, _renderCommandPool, 2, pCB);
            _ctx.Vk.DestroyCommandPool(_ctx.Device, _renderCommandPool, null);
            fixed (CommandBuffer* pCB = _postProcessCommandBuffers) _ctx.Vk.FreeCommandBuffers(_ctx.Device, _postProcessCommandPool, 2, pCB);
            _ctx.Vk.DestroyCommandPool(_ctx.Device, _postProcessCommandPool, null);
            for (int i = 0; i < _ppGpuQueryPools.Length; i++)
            {
                if (_ppGpuQueryPools[i].Handle != 0)
                    _ctx.Vk.DestroyQueryPool(_ctx.Device, _ppGpuQueryPools[i], null);
            }

            // Destroy fallback/dummy textures
            if (_dummyView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _dummyView, null);
            if (_dummyCubeView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _dummyCubeView, null);
            if (_dummyImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _dummyImage, null);
            if (_dummyMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _dummyMemory, null);

            if (_dummy2DView.Handle != 0) _ctx.Vk.DestroyImageView(_ctx.Device, _dummy2DView, null);
            if (_dummy2DImage.Handle != 0) _ctx.Vk.DestroyImage(_ctx.Device, _dummy2DImage, null);
            if (_dummy2DMemory.Handle != 0) _ctx.Vk.FreeMemory(_ctx.Device, _dummy2DMemory, null);

            _asManager.Dispose();
            if (_ownsContext)
                _ctx.Dispose();
            else if (Current == this)
                Current = null;
        }

        /// <summary>True while StopPlay / scene reload has blocked new TraceRays.</summary>
        public bool IsTraceSuspendedForReload => _rtTraceSuspended || _rtPostReloadHold;

        /// <summary>
        /// Stop new TraceRays immediately (StopPlay / scene reload) so in-flight work can drain.
        /// </summary>
        public void SuspendTraceForReload()
        {
            _rtTraceSuspended = true;
            _rtSuspendedByFenceTimeout = false;
            LastOutputIsHybrid = false;
        }

        /// <summary>
        /// StopPlay soft restore: destroy TLAS + hold TraceRays without clearing BLAS/texture
        /// caches (same scene comes right back). Full ClearMeshCache on NYBridge Shift+Esc
        /// caused a long pause then DeviceLost on the first editor frame.
        /// </summary>
        public void SoftResetForPlayRestore()
        {
            SuspendTraceForReload();
            try { _asManager.DestroyTLAS(); }
            catch (Exception ex)
            {
                EngineDiagnostics.PrintEditor($"[VulkanRT] SoftResetForPlayRestore DestroyTLAS: {ex.Message}");
            }

            _hadRtGeometryLastRecord = false;
            _rtHistoryValid = false;
            for (int i = 0; i < _lastTlasHandles.Length; i++)
                _lastTlasHandles[i] = 0;
            for (int i = 0; i < _descriptorsDirty.Length; i++)
                _descriptorsDirty[i] = true;

            ArmPostReloadRtHold();
        }

        /// <summary>
        /// After play restore / mesh-cache clear: block TraceRays/hybrid until BLAS has been
        /// observed busy then idle for several frames (avoids the empty-queue gap right after
        /// ClearMeshCache before meshes re-enqueue — that early release DeviceLost on boot).
        /// </summary>
        public void BeginPostReloadRtHold()
        {
            ArmPostReloadRtHold();
        }

        /// <summary>
        /// Allow TraceRays again after StopPlay post-restore drain (ClearMeshCache also clears this).
        /// Prefer <see cref="BeginPostReloadRtHold"/> after restore so BLAS can settle first.
        /// </summary>
        public void ResumeTraceAfterReload()
        {
            _rtPostReloadHold = false;
            _rtPostReloadHoldAge = 0;
            _rtPostReloadHoldIdleStreak = 0;
            _rtPostReloadSawBlasWork = false;
            _rtSuspendedByFenceTimeout = false;
            _rtTraceSuspended = false;
        }

        private void ArmPostReloadRtHold()
        {
            _postReloadHoldClock = System.Diagnostics.Stopwatch.StartNew();
            _rtPostReloadHold = true;
            _rtTraceSuspended = true;
            _rtSuspendedByFenceTimeout = false;
            LastOutputIsHybrid = false;
            _rtPostReloadHoldAge = 0;
            _rtPostReloadHoldIdleStreak = 0;
            _rtPostReloadSawBlasWork = _blasPending.Count > 0
                || (_asManager != null && (_asManager.HasQuarantinedBlas || !_asManager.IsBlasFenceIdle()));
            RequestRtQualitySettle(PostReloadHoldMinAgeFrames);
        }

        /// <summary>
        /// Pump BLAS + release post-reload hold even when the Full-RT pass is skipped
        /// (otherwise hold never clears and TraceRays stays suspended forever).
        /// </summary>
        public void TickRtReloadHold()
        {
            TryResumeAfterFenceTimeout();
            PumpPendingBlas();
            TryReleasePostReloadRtHold();
        }

        /// <summary>
        /// After an RT fence timeout, TraceRays was suspended forever (banner cleared).
        /// Once every submitted slot is idle, resume so Full-RT can present again.
        /// </summary>
        private void TryResumeAfterFenceTimeout()
        {
            if (!_rtSuspendedByFenceTimeout)
                return;

            bool anyLive = false;
            for (int i = 0; i < _rtFenceSubmitted.Length; i++)
            {
                if (!_rtFenceSubmitted[i])
                    continue;
                var fence = _renderFences[i];
                var status = _ctx.Vk.GetFenceStatus(_ctx.Device, fence);
                if (status == Result.Success)
                {
                    _rtFenceSubmitted[i] = false;
                    continue;
                }
                anyLive = true;
            }

            if (anyLive)
                return;

            _rtSuspendedByFenceTimeout = false;
            if (!_rtPostReloadHold)
                _rtTraceSuspended = false;
            RequestRtQualitySettle(8);
            EngineDiagnostics.PrintEditor("[VulkanRT] Resumed TraceRays after fence-timeout drain.");
        }

        private void TryReleasePostReloadRtHold()
        {
            if (!_rtPostReloadHold)
                return;

            _rtPostReloadHoldAge++;
            bool blasBusy = _blasPending.Count > 0
                || (_asManager != null && (_asManager.HasQuarantinedBlas || !_asManager.IsBlasFenceIdle()));

            // Always keep TraceRays off while the hold is armed.
            _rtTraceSuspended = true;
            LastOutputIsHybrid = false;

            if (blasBusy)
            {
                _rtPostReloadSawBlasWork = true;
                _rtPostReloadHoldIdleStreak = 0;
                return;
            }

            _rtPostReloadHoldIdleStreak++;

            // Gap after ClearMeshCache: pending is empty before imports enqueue BLAS.
            // Releasing there let TraceRays + RT Water run and DeviceLost on boot.
            if (!_rtPostReloadSawBlasWork && _rtPostReloadHoldAge < PostReloadHoldMinAgeFrames)
                return;
            if (_rtPostReloadHoldIdleStreak < PostReloadHoldIdleStreakRequired)
                return;
            if (_rtPostReloadHoldAge < PostReloadHoldMinAgeFrames)
                return;

            _rtPostReloadHold = false;
            _rtPostReloadHoldAge = 0;
            _rtPostReloadHoldIdleStreak = 0;
            _rtPostReloadSawBlasWork = false;
            _rtSuspendedByFenceTimeout = false;
            _rtTraceSuspended = false;
            _rtFullRtWaitFrames = 0;
            RtFailureMessage = null;
            RtFailureIsBuilding = false;
            _rtFailureLogged = null;
            RequestRtQualitySettle(8);
            EngineDiagnostics.PrintEditor($"[StopPlayTiming] RT post-reload hold released after {_postReloadHoldClock?.ElapsedMilliseconds ?? -1} ms (frames={_rtPostReloadHoldAge}, sawBlasWork={_rtPostReloadSawBlasWork})");
            EngineDiagnostics.PrintEditor("[VulkanRT] Post-reload RT hold released (BLAS idle streak).");
            // Console trims early lines (~10–20k chars); restate SER here so it isn't lost under texture spam.
            bool useSer = TryDescribeSerRaygen(out string serReason);
            LogSerRaygenChoice(useSer, serReason);
            EngineDiagnostics.PrintEditor(
                $"[VulkanRT] SER device support: {(_ctx.SupportsInvocationReorder ? (_ctx.SupportsInvocationReorderNv ? "yes (NV)" : "yes (EXT)") : "no")}");
        }

        /// <summary>
        /// Wait RT/post-process fences (and device idle when safe) before scene reload destroys AS.
        /// Returns false when TraceRays is still live — caller must not DestroyBLAS/TLAS yet
        /// unless <paramref name="forceDeviceIdle"/> succeeds.
        /// </summary>
        public bool DrainForSceneReload(bool forceDeviceIdle = false)
        {
            // Block new TraceRays while we wait — otherwise StopPlay races another submit.
            _rtTraceSuspended = true;
            LastOutputIsHybrid = false;

            try
            {
                WaitForPostProcessGpuComplete(0);
                WaitForPostProcessGpuComplete(1);
            }
            catch (Exception ex)
            {
                EngineDiagnostics.PrintEditor($"[VulkanRT] DrainForSceneReload PP wait: {ex.Message}");
            }

            // WaitForRtFenceIfSubmitted only *polls* when suspended — that skipped waiting and
            // jumped to DeviceWaitIdle while Depot TraceRays still owned the queue (AMD TDR).
            // Always WaitForFences with a bounded timeout for submitted slots first.
            bool ready = WaitSubmittedRtFencesBlocking(RtFenceTimeoutNs);
            if (!ready && forceDeviceIdle)
            {
                try
                {
                    EngineDiagnostics.PrintEditor("[VulkanRT] DrainForSceneReload: RT fences timed out — SafeDeviceWaitIdle");
                    _ctx.SafeDeviceWaitIdle();
                    for (int i = 0; i < _rtFenceSubmitted.Length; i++)
                        _rtFenceSubmitted[i] = false;
                    ready = true;
                }
                catch (Exception ex)
                {
                    EngineDiagnostics.PrintEditor($"[VulkanRT] DrainForSceneReload SafeDeviceWaitIdle: {ex.Message}");
                }
            }
            // Do NOT QueueWaitIdle when fences already signaled — that hung Shift+Esc on
            // NYBridge when VSM/FSR/raster still owned the queue with no fence the drain waits.
            // Callers wait raster/FSR fences separately; forceDeviceIdle covers the stuck case.

            // Keep suspended until ClearMeshCache finishes AS teardown (caller clears there).
            return ready;
        }

        /// <summary>
        /// Block up to <paramref name="timeoutNs"/> on every submitted RT fence (ignores poll-only
        /// suspended path). Used by scene-reload drain so AS teardown never races TraceRays.
        /// </summary>
        private bool WaitSubmittedRtFencesBlocking(ulong timeoutNs)
        {
            bool ready = true;
            for (int i = 0; i < _rtFenceSubmitted.Length; i++)
            {
                if (!_rtFenceSubmitted[i])
                    continue;
                var fence = _renderFences[i];
                if (fence.Handle == 0)
                {
                    _rtFenceSubmitted[i] = false;
                    continue;
                }

                var result = _ctx.Vk.WaitForFences(_ctx.Device, 1, &fence, true, timeoutNs);
                if (result == Result.Success)
                {
                    _rtFenceSubmitted[i] = false;
                }
                else
                {
                    EngineDiagnostics.PrintEditor(
                        $"[VulkanRT] Drain RT fence wait failed ({result}, frame {i}) — still in flight.");
                    ready = false;
                }
            }
            return ready;
        }

        /// <summary>Release imported GPU meshes and RT texture slots so a scene reload does not leak VRAM.</summary>
        /// <param name="alreadyDrained">
        /// True when the caller just ran <see cref="DrainForSceneReload"/> — skip a second
        /// DeviceWaitIdle (Depot→NYBridge was double-idling and TDRing on AMD).
        /// </param>
        public void ClearMeshCache(bool alreadyDrained = false)
        {
            // StopPlay / LoadScene must force device idle. Even if drain reports busy, still tear
            // down AS + textures — leaving Depot TLAS/slots while loading NYBridge OOMs 12GB cards.
            if (!alreadyDrained)
            {
                if (!DrainForSceneReload(forceDeviceIdle: true))
                {
                    EngineDiagnostics.PrintEditorWarning(
                        "[VulkanRT] ClearMeshCache: RT still busy after force idle — tearing down AS/textures anyway.");
                    try { _ctx.SafeDeviceWaitIdle(); }
                    catch (Exception ex)
                    {
                        EngineDiagnostics.PrintEditor($"[VulkanRT] ClearMeshCache final idle: {ex.Message}");
                    }
                }
            }

            try { DestroyParticleReflectionResources(); }
            catch (Exception ex) { EngineDiagnostics.PrintEditor($"[VulkanRT] Particle reflection teardown: {ex.Message}"); }

            // TLAS still referenced destroyed BLAS addresses after reload → black hybrid + TraceRays hang.
            try { _asManager.DestroyTLAS(); }
            catch (Exception ex) { EngineDiagnostics.PrintEditor($"[VulkanRT] DestroyTLAS failed: {ex.Message}"); }

            lock (_meshLock)
            {
                foreach (var mesh in _meshCache.Values)
                    DisposeImportedMesh(mesh);
                _meshCache.Clear();
                _blasPending.Clear();
                _blasPriority.Clear();
            }

            // Skeletal BLAS/buffers point at the same vertex lifetimes — drop them with the mesh cache.
            foreach (var inst in _skeletalInstanceCache.Values)
                DisposeSkeletalInstance(inst);
            _skeletalInstanceCache.Clear();

            ClearTextureCache();

            // Keep TraceRays off until BLAS rebuild settles (also covers initial scene open).
            ArmPostReloadRtHold();
            _hadRtGeometryLastRecord = false;
            _rtHistoryValid = false;
            for (int i = 0; i < _lastTlasHandles.Length; i++)
                _lastTlasHandles[i] = 0;
            for (int i = 0; i < _descriptorsDirty.Length; i++)
                _descriptorsDirty[i] = true;
        }

        /// <summary>
        /// Destroy all RT material texture slots (append-only across scenes otherwise).
        /// Safe after device idle / drain; nulls shared Tex2D wrappers first.
        /// </summary>
        public void ClearTextureCache()
        {
            DetachSharedTex2DWrappersBeforeDestroy();
            _pendingImports.Clear();
            lock (_textureLock)
            {
                for (int i = 0; i < _vulkanTextures.Count; i++)
                {
                    try
                    {
                        _vulkanTextures[i]?.Destroy(
                            _ctx.Vk, _ctx.Device,
                            _dummyView, _dummy2DView,
                            _dummyImage, _dummy2DImage,
                            _dummyMemory, _dummy2DMemory);
                    }
                    catch (Exception ex)
                    {
                        EngineDiagnostics.PrintEditor($"[VulkanRT] ClearTextureCache slot {i}: {ex.Message}");
                    }
                }
                _vulkanTextures.Clear();
                _textureCache.Clear();
            }
            for (int i = 0; i < _descriptorsDirty.Length; i++)
                _descriptorsDirty[i] = true;
        }

        /// <summary>
        /// Destroy BLAS before freeing vertex/index buffers. Leaving AS handles that
        /// reference freed device addresses after scene reload caused black hybrid views
        /// and hung RT fence waits (selection freeze).
        /// </summary>
        private void DisposeImportedMesh(VulkanMeshResource mesh)
        {
            if (mesh == null)
                return;
            if (mesh.Chunks != null)
            {
                for (int i = 0; i < mesh.Chunks.Length; i++)
                {
                    MeshBlasChunk chunk = mesh.Chunks[i];
                    if (chunk.Blas.Handle != 0 && chunk.Blas.Handle != mesh.BLAS.Handle)
                    {
                        try { _asManager.DestroyBLAS(chunk.Blas); }
                        catch (Exception ex) { EngineDiagnostics.PrintEditor($"[VulkanRT] DestroyBLAS chunk failed: {ex.Message}"); }
                    }
                    chunk.IndexBuffer?.Dispose();
                    chunk.Blas = default;
                }
                mesh.Chunks = null;
            }
            if (mesh.BLAS.Handle != 0)
            {
                try { _asManager.DestroyBLAS(mesh.BLAS); }
                catch (Exception ex) { EngineDiagnostics.PrintEditor($"[VulkanRT] DestroyBLAS failed: {ex.Message}"); }
                mesh.BLAS = default;
            }
            mesh.Dispose();
        }

        private void DisposeSkeletalInstance(VulkanSkeletalInstance inst)
        {
            if (inst == null)
                return;
            if (inst.BLAS.Handle != 0)
            {
                try { _asManager.DestroyBLAS(inst.BLAS); }
                catch (Exception ex) { EngineDiagnostics.PrintEditor($"[VulkanRT] Skeletal DestroyBLAS failed: {ex.Message}"); }
                inst.BLAS = default;
            }
            inst.Dispose();
        }

        public void InvalidateMesh(Mesh mesh)
        {
            _pendingMeshInvalidations.Enqueue(mesh);
        }

        public void ProcessPendingMeshInvalidations()
        {
            if (System.Threading.Thread.CurrentThread.ManagedThreadId != _mainThreadId)
            {
                throw new InvalidOperationException("ProcessPendingMeshInvalidations must be called from the main thread.");
            }

            while (_pendingMainThreadActions.TryDequeue(out var action))
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    EngineDiagnostics.PrintEditor($"[VulkanRTManager] Error running main thread action: {ex.Message}");
                }
            }

            if (_pendingMeshInvalidations.IsEmpty) return;

            // QueueWaitIdle on the UI thread deadlocks behind a TraceRays that has not retired.
            if (!WaitAllSubmittedRtFences())
            {
                EngineDiagnostics.PrintEditor("[VulkanRT] Mesh invalidation deferred — raytracing still in flight.");
                return;
            }
            var raster = VulkanRasterManager.FindForRt(this);
            if (raster != null
                && (!raster.WaitForFrameGpuComplete(0, RtFenceTimeoutNs)
                    || !raster.WaitForFrameGpuComplete(1, RtFenceTimeoutNs)))
            {
                EngineDiagnostics.PrintEditor("[VulkanRT] Mesh invalidation deferred — raster fence still in flight.");
                return;
            }

            while (_pendingMeshInvalidations.TryDequeue(out var mesh))
            {
                if (_meshCache.TryGetValue((mesh, false), out var res))
                {
                    DisposeImportedMesh(res);
                    _meshCache.Remove((mesh, false));
                }

                // Also invalidate in VulkanRasterManager
                VulkanRasterManager.InvalidateMeshAll(mesh);
            }
        }

        private uint PackNormal(Vector3 n) { uint x = (uint)Math.Clamp((n.X * 0.5f + 0.5f) * 1023.0f, 0, 1023); uint y = (uint)Math.Clamp((n.Y * 0.5f + 0.5f) * 1023.0f, 0, 1023); uint z = (uint)Math.Clamp((n.Z * 0.5f + 0.5f) * 1023.0f, 0, 1023); return x | (y << 10) | (z << 20); }
        private uint PackColor(Vector4 c) { uint r = (uint)Math.Clamp(c.X * 255.0f, 0, 255); uint g = (uint)Math.Clamp(c.Y * 255.0f, 0, 255); uint b = (uint)Math.Clamp(c.Z * 255.0f, 0, 255); uint a = (uint)Math.Clamp(c.W * 255.0f, 0, 255); return r | (g << 8) | (b << 16) | (a << 24); }
    }
}
