using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Vivid3D.World;
using OpenTK.Mathematics;

using Vivid3D.ECS;
using Vivid3D.Core;
using Vivid3D.Vulkan;
using Vivid3D.Draw.Particles;
using GraphicsHal = Vivid3D.Graphics.Graphics;
using Vivid3D.Graphics.Vulkan;

namespace Vivid3D.Draw
{
    public unsafe partial class VulkanRasterManager : IDisposable, Vivid3D.Graphics.IRasterManager
    {
        /// <summary>HAL facade when Graphics has been attached to the running Vulkan engine.</summary>
        public Vivid3D.Graphics.GraphicsAPI? Graphics { get; private set; }
        private readonly Vivid3D.Graphics.IRenderContext _renderContext;
        private VulkanRTManager _rt;
        public VulkanRTManager BoundRt => _rt;
        private Vk _vk;
        /// <summary>Transitional raw Vulkan access for particles/RT helpers; prefer HAL CommandBuffer.</summary>
        [Obsolete("Use Graphics HAL CommandBuffer instead of raw Vk.")]
        public Vk VkAPI => _vk;
        private Device _device;

        private Vivid3D.Graphics.IDeferredGBuffer GBuffer => _renderContext.GBuffer;

        private PipelineLayout _pipelineLayout;
        private Pipeline _pipeline;
        private Vivid3D.Graphics.PipelineState _halPipeline = null!;

        private DescriptorSetLayout _descriptorSetLayout;
        private DescriptorSetLayout _globalDescriptorSetLayout;
        private DescriptorPool _descriptorPool;
        private Dictionary<MaterialPBR, (DescriptorSet Set, ulong[] ImageHandles)> _materialDescriptorSets = new Dictionary<MaterialPBR, (DescriptorSet Set, ulong[] ImageHandles)>();
        private ulong _lastGlobalBufferHandle;
        private DescriptorSet _globalDescriptorSet;
        private int _currentLightCount;
        private int _vsmShadowLightCount;
        /// <summary>
        /// True this frame when global volumetric fog is on and at least one active light
        /// has <see cref="ELight.EnableVolumetric"/>. Inject/blur/integrate are skipped otherwise
        /// (Flax-style early-out) — fog-on with no volumetric lights used to pay the full froxel grid.
        /// </summary>
        private bool _volumetricFogActiveThisFrame;
        /// <summary>Exposed for profiler labels — true when froxel inject/integrate will run.</summary>
        public bool VolumetricFogActiveThisFrame => _volumetricFogActiveThisFrame;
        /// <summary>Previous frame used a separate PP CB — drain its fences once after it turns off.</summary>
        private bool _ppWasActiveLastFrame;
        private float _currentNear = 0.1f;
        private float _currentFar = 1000.0f;
        private Matrix4 _currentView = Matrix4.Identity;
        private Matrix4 _currentProj = Matrix4.Identity;

        private ParticleSystemManager? _particleSystem;
        private StarFieldRenderer? _starField;
        private float _particleDiagAccum;
        private int _particleDiagFrames;
        public ParticleSystemManager? ParticleSystem => _particleSystem;
        private bool _particlePipelinesInitialized;
        private int _previewParticleSimSlot;

        /// <summary>
        /// Flip the GPU particle ping-pong slot once per particle step (like tool previews), instead of using the
        /// renderer's global frame index. Fixes particles that live only one frame in the editor's play view.
        /// </summary>
        public static bool ParticleSimUsesOwnSlot { get; set; } = true;
        private Tex2D? _particleFallbackTex;
        private RainWeatherGpu? _rainGpu;
        private bool _ownsRainGpu = true;
        private RainWeatherSystem? _rainSystem;
        /// <summary>Latches weather teardown so rain-off does not scan the 262k particle pool every frame.</summary>
        private bool _weatherSimWasActive;

        public RainWeatherGpu? RainGpu => _rainGpu;

        /// <summary>Reuse warmed rain height/wave state (e.g. cinematic export offscreen RT).</summary>
        public void ShareRainGpu(RainWeatherGpu gpu)
        {
            if (gpu == null)
                return;
            if (_ownsRainGpu)
            {
                try { _rainGpu?.Dispose(); } catch { }
            }
            _rainGpu = gpu;
            _ownsRainGpu = false;
            RainWeatherGpu.Activate(gpu);
        }

        private DescriptorSetLayout _shadowDescriptorSetLayout;
        private PipelineLayout _shadowPipelineLayout;
        private Pipeline _shadowPipeline;
        private Pipeline _shadow2DPipeline;
        private Vivid3D.Graphics.PipelineState _halShadowPipeline = null!;
        private Vivid3D.Graphics.PipelineState _halShadow2DPipeline = null!;
        private Vivid3D.Graphics.PipelineState _halRainHeightPipeline = null!;
        private Vivid3D.Graphics.PipelineState _halShadowCubeColorPipeline = null!;
        private List<VulkanShadowCubemap> _shadowCubemaps = new List<VulkanShadowCubemap>();
        private readonly VulkanShadowBudget _shadowBudget = new VulkanShadowBudget();
        private readonly VulkanShadowBudget _spotBudget = new VulkanShadowBudget();
        private int _spotSlotBase;
        /// <summary>Set at the start of Dispose; stale render tasks must not touch the destroyed device.</summary>
        private volatile bool _disposed;
        private List<ImageLayout> _shadowCubemapLayouts = new List<ImageLayout>();
        private List<ImageLayout> _shadowColorCubemapLayouts = new List<ImageLayout>();
        private List<VulkanShadow2DMap> _shadow2DMaps = new List<VulkanShadow2DMap>();
        /// <summary>Per-slot static-only CSM atlas (mixed cached shadows). Working maps stay in _shadow2DMaps.</summary>
        private List<VulkanShadow2DMap> _csmStaticCacheMaps = new List<VulkanShadow2DMap>();
        private List<ImageLayout> _csmStaticCacheLayouts = new List<ImageLayout>();
        private bool _loggedDirectionalCsmOnce;
        private List<ImageLayout> _shadow2DLayouts = new List<ImageLayout>();
        private VulkanShadowCubemap? _dummyShadowCubemap;
        private VulkanShadow2DMap? _dummyShadow2D;
        private readonly System.Collections.Generic.Dictionary<string, CustomResolvePipelineData> _customShadowColorPipelines
            = new System.Collections.Generic.Dictionary<string, CustomResolvePipelineData>();
        /// <summary>Point-cubemap dual maps: which caster subset the current draw is filling.</summary>
        private enum PointShadowCasterFilter
        {
            /// <summary>2D/CSM/VSM: skip Transparent Path (they only cast on color cubes).</summary>
            SkipTranslucent = 0,
            /// <summary>Opaque-only depth cube.</summary>
            OpaqueOnly = 1,
            /// <summary>Transparent Path color/transmittance cube only.</summary>
            TranslucentOnly = 2,
            /// <summary>Static point-cube: unmoving casters only.</summary>
            StaticOpaque = 3,
            /// <summary>Dynamic point-cube face: movers in this face frustum.</summary>
            DynamicOpaque = 4,
        }
        private PointShadowCasterFilter _pointShadowCasterFilter = PointShadowCasterFilter.SkipTranslucent;
        private bool _shadowIndirectReady;
        private int _shadowIndirectDrawCount;
        private int _shadowTranslucentCasterCount;
        private int _shadowCpuCasterDraws;
        private bool _shadowIndirectUsed;
        private Vivid3D.Graphics.PipelineState _halShadowIndirectPipeline = null!;
        private Pipeline _shadowIndirectPipeline;
        private PipelineLayout _shadowIndirectLayout;
        private DescriptorSetLayout _shadowIndirectSetLayout;
        private readonly DescriptorSet[] _shadowIndirectSets = new DescriptorSet[2];
        private readonly Vivid3D.Graphics.GPUBuffer?[] _shadowIndirectInstanceBuffers = new Vivid3D.Graphics.GPUBuffer?[2];
        private readonly Vivid3D.Graphics.GPUBuffer?[] _shadowIndirectCmdBuffers = new Vivid3D.Graphics.GPUBuffer?[2];
        private readonly List<ShadowIndirectInstance> _shadowIndirectInstances = new();
        private readonly List<DrawIndexedIndirectCommand> _shadowIndirectCmds = new();
        private readonly List<BoundingBox> _shadowIndirectAabbs = new();
        private readonly List<int> _shadowIndirectEntities = new();
        private readonly List<BoundingBox> _shadowTranslucentAabbs = new();
        private readonly List<DrawIndexedIndirectCommand> _shadowFaceCmds = new();
        private readonly HashSet<int> _shadowBvhVisibleSet = new(256);
        private Vivid3D.Graphics.GPUBuffer? _shadowFaceCmdBuffer;
        private int _shadowFaceCmdCursor;
        private int _shadowFaceCmdCapacity;
        private readonly ulong[] _shadowIndirectSig = new ulong[2];
        private readonly bool[] _shadowIndirectSlotValid = new bool[2];
        private readonly int[] _shadowIndirectCachedDraws = new int[2];
        private readonly int[] _shadowIndirectCachedTranslucent = new int[2];
        private bool _rainHeightCaptureAllOpaque;
        private float _rainHeightYTop;
        private float _rainHeightYBottom;
        private int _rainHeightRebuildCounter;
        private bool _rainHeightMapValid;
        private Vector2 _rainHeightLastOrigin;
        private float _rainHeightLastCamY;
        /// <summary>Last rain-height capture had a Moving mesh. The next one clears once so a craft roof does not stay in the map.</summary>
        private bool _rainHadMovingLastCapture;
        private Vivid3D.Graphics.PipelineState _halShadowCubeTranslucentPipeline = null!;
        private readonly int _mainThreadId = System.Threading.Thread.CurrentThread.ManagedThreadId;
        private Sampler _shadowSampler;
        private DescriptorSet[] _shadowDescriptorSets = new DescriptorSet[2];
        private DescriptorSet _shadowDescriptorSet => _shadowDescriptorSets[_frameIndex];
        private bool[] _shadowsDirty = new bool[2] { true, true };
        // Indexed by ShadowMapIdx; must cover VSM MaxLights (64), not the old hard-coded 16.
        private const int MaxShadowSlots = (int)VsmSettings.MaxLights;
        /// <summary>Perspective near for point-light cube faces. Keep in sync with shadow_*.vert.</summary>
        private const float PointShadowNearPlane = 0.05f;
        /// <summary>
        /// Point cube depth far = light.Range * this. Must match SoftShadowPointCubeFar in
        /// point_shadow_sample.glsl and CreatePerspectiveFieldOfView far for cubes.
        /// </summary>
        private const float PointShadowFarScale = 1.5f;
        private Vector3[] _lastShadowLightPos = new Vector3[MaxShadowSlots];
        private float[] _lastShadowLightRange = new float[MaxShadowSlots];
        private uint[] _lastShadowLightRes = new uint[MaxShadowSlots];
        private Vector3[] _lastShadowLightDir = new Vector3[MaxShadowSlots];
        private float[] _lastShadowLightOuterAngle = new float[MaxShadowSlots];
        private Vector3[] _lastShadowCamFocus = new Vector3[MaxShadowSlots];
        private Light3DType[] _lastShadowLightType = new Light3DType[MaxShadowSlots];
        private Matrix4[] _lastShadowView = new Matrix4[MaxShadowSlots];
        private Matrix4[] _lastShadowProj = new Matrix4[MaxShadowSlots];
        private Matrix4[] _lastCsmCameraView = new Matrix4[MaxShadowSlots];
        private Matrix4[] _lastCsmCameraProj = new Matrix4[MaxShadowSlots];
        private Vector3[] _lastCsmCamPos = new Vector3[MaxShadowSlots];
        private Vector3[] _lastCsmCamForward = new Vector3[MaxShadowSlots];
        private bool[] _lastCsmCameraValid = new bool[MaxShadowSlots];
        private bool[] _shadowMapValid = new bool[MaxShadowSlots];
        /// <summary>Bumped when 2D shadow raster Y convention changes; forces remap rebuild.</summary>
        // 4: point-cube FarPlane = range*1.5 (match proj + PCSS SoftShadowPointCubeFar).
        private const int Shadow2DViewportConvention = 4;
        private int _appliedShadow2DViewportConvention;
        private uint _shadowGeometryEpoch = 0;
        private uint _shadowPoseSerialSeen = uint.MaxValue;
        private uint _shadowHiZPoseSerialSeen = uint.MaxValue;
        private uint _shadowClassEpoch = uint.MaxValue;
        private bool _shadowClassTranslucent;
        private bool _shadowClassDynamic;
        private uint[] _shadowGeometryEpochAtRender = new uint[MaxShadowSlots];
        private uint _lastVsmDemandGeometryEpoch = uint.MaxValue;
        private readonly List<int> _shadowCasterEntitiesScratch = new();
        private readonly List<BoundingBox> _shadowCasterBoundsScratch = new();
        private readonly List<int> _shadowCasterBvhCandidates = new();
        private readonly ShadowCasterBVH _shadowCasterBvh = new();
        private uint _shadowCasterBvhGeoEpoch = uint.MaxValue;
        private uint _shadowCasterBvhPoseSerial = uint.MaxValue;
        private bool _shadowCasterBvhExcludeLm;
        private int _shadowCasterBvhEntityCount = -1;
        private readonly Dictionary<int, Matrix4> _traditionalShadowCasterTransforms = new();
        private readonly List<int> _traditionalShadowCasterKeyScratch = new();
        private int _shadowCasterListFrame = -1;
        private Matrix4 _shadowFrustumKey = Matrix4.Zero;
        private Frustum _shadowFrustum = new();

        private enum SceneGpuStamp : uint
        {
            CsmStart = 0,
            CsmEnd = 1,
            WaterReflectStart = 2,
            WaterReflectEnd = 3,
            WaterRefractStart = 4,
            WaterRefractEnd = 5,
            DeferredStart = 6,
            DeferredEnd = 7,
            VisStart = 8,
            VisEnd = 9,
            ResolveStart = 10,
            ResolveEnd = 11,
            Count = 12
        }

        private QueryPool[] _sceneGpuQueryPools = new QueryPool[2];
        private bool _sceneGpuTimestampsReady;
        private float _sceneGpuTimestampPeriodNs;
        private bool[] _sceneGpuQueryPending = new bool[2];
        public float LastGpuVisMs { get; private set; }
        public float LastGpuResolveMs { get; private set; }
        public float LastGpuDeferredMs { get; private set; }
        public float LastGpuCsmMs { get; private set; }
        /// <summary>BVH indirect draw count after instanced merge (≪ NC when merge works).</summary>
        public int LastBvhDrawCount { get; private set; }

        private void EnsureSceneGpuTimestamps()
        {
            if (_sceneGpuTimestampsReady || _sceneGpuQueryPools[0].Handle != 0)
                return;

            _vk.GetPhysicalDeviceProperties(_rt.Context.PhysicalDevice, out PhysicalDeviceProperties props);
            _sceneGpuTimestampPeriodNs = props.Limits.TimestampPeriod;
            uint familyCount = 0;
            _vk.GetPhysicalDeviceQueueFamilyProperties(_rt.Context.PhysicalDevice, &familyCount, null);
            if (familyCount == 0 || _rt.Context.QueueFamilyIndex >= familyCount || _sceneGpuTimestampPeriodNs <= 0f)
                return;

            var families = new QueueFamilyProperties[familyCount];
            fixed (QueueFamilyProperties* pFamilies = families)
                _vk.GetPhysicalDeviceQueueFamilyProperties(_rt.Context.PhysicalDevice, &familyCount, pFamilies);
            if (families[_rt.Context.QueueFamilyIndex].TimestampValidBits == 0)
                return;

            for (int i = 0; i < _sceneGpuQueryPools.Length; i++)
            {
                var info = new QueryPoolCreateInfo
                {
                    SType = StructureType.QueryPoolCreateInfo,
                    QueryType = QueryType.Timestamp,
                    QueryCount = (uint)SceneGpuStamp.Count
                };
                _vk.CreateQueryPool(_device, &info, null, out _sceneGpuQueryPools[i]);
            }
            _sceneGpuTimestampsReady = _sceneGpuQueryPools[0].Handle != 0;
        }

        private void ResetSceneGpuQueries(CommandBuffer cmd)
        {
            EnsureSceneGpuTimestamps();
            if (!_sceneGpuTimestampsReady)
                return;
            var pool = _sceneGpuQueryPools[_frameIndex];
            if (pool.Handle == 0)
                return;
            Hal(cmd).ResetQueryPool((nint)(long)pool.Handle, 0, (uint)SceneGpuStamp.Count);
            _sceneGpuQueryPending[_frameIndex] = true;
        }

        private void WriteSceneGpuStamp(CommandBuffer cmd, SceneGpuStamp stamp)
        {
            if (!_sceneGpuTimestampsReady || !_sceneGpuQueryPending[_frameIndex])
                return;
            var pool = _sceneGpuQueryPools[_frameIndex];
            if (pool.Handle == 0)
                return;
            var stage = stamp is SceneGpuStamp.CsmEnd or SceneGpuStamp.WaterReflectEnd
                or SceneGpuStamp.WaterRefractEnd or SceneGpuStamp.DeferredEnd
                or SceneGpuStamp.VisEnd or SceneGpuStamp.ResolveEnd
                ? Vivid3D.Graphics.PipelineStageMask.AllCommands
                : Vivid3D.Graphics.PipelineStageMask.TopOfPipe;
            Hal(cmd).WriteTimestamp(stage, (nint)(long)pool.Handle, (uint)stamp);
        }

        private void WriteSceneGpuSpan(CommandBuffer cmd, SceneGpuStamp start, SceneGpuStamp end)
        {
            WriteSceneGpuStamp(cmd, start);
            WriteSceneGpuStamp(cmd, end);
        }

        private static float SceneGpuSpanMs(ulong* timestamps, SceneGpuStamp start, SceneGpuStamp end, float periodNs)
        {
            ulong a = timestamps[(int)start];
            ulong b = timestamps[(int)end];
            if (b <= a || periodNs <= 0f)
                return 0f;
            return (float)((b - a) * periodNs * 1e-6);
        }

        private unsafe void CaptureSceneGpuTimestamps(int frameIdx)
        {
            if (!_sceneGpuTimestampsReady || !_sceneGpuQueryPending[frameIdx])
                return;
            var pool = _sceneGpuQueryPools[frameIdx];
            if (pool.Handle == 0)
                return;

            ulong* timestamps = stackalloc ulong[(int)SceneGpuStamp.Count];
            Result result = _vk.GetQueryPoolResults(
                _device, pool, 0, (uint)SceneGpuStamp.Count,
                (nuint)(sizeof(ulong) * (int)SceneGpuStamp.Count),
                timestamps, (ulong)sizeof(ulong),
                QueryResultFlags.QueryResult64Bit);
            _sceneGpuQueryPending[frameIdx] = false;
            if (result != Result.Success)
                return;

            LastGpuCsmMs = SceneGpuSpanMs(timestamps, SceneGpuStamp.CsmStart, SceneGpuStamp.CsmEnd, _sceneGpuTimestampPeriodNs);
            LastGpuDeferredMs = SceneGpuSpanMs(timestamps, SceneGpuStamp.DeferredStart, SceneGpuStamp.DeferredEnd, _sceneGpuTimestampPeriodNs);
            LastGpuVisMs = SceneGpuSpanMs(timestamps, SceneGpuStamp.VisStart, SceneGpuStamp.VisEnd, _sceneGpuTimestampPeriodNs);
            LastGpuResolveMs = SceneGpuSpanMs(timestamps, SceneGpuStamp.ResolveStart, SceneGpuStamp.ResolveEnd, _sceneGpuTimestampPeriodNs);

            float fps = GameRenderer.ViewportFramesPerSecond;
            int fluxState = (GameRenderer.MeshletsEnabled ? 1 : 0)
                | (GameRenderer.MeshletFlux ? 2 : 0)
                | (_clusterLodReady ? 4 : 0);
            BenchGpuTiming.Tick(
                fps,
                LastCullCulled,
                LastCullNotCulled,
                LastBvhDrawCount,
                _instanceVertexList.Count,
                LastGpuVisMs,
                LastGpuResolveMs,
                LastGpuDeferredMs,
                LastGpuCsmMs,
                LastFluxOriginalTris,
                LastFluxDrawnTris,
                _clusterJobs.Count,
                fluxState,
                _fluxSkipNote);
        }

        private Matrix4 _lastClusterView = Matrix4.Identity;
        private Matrix4 _lastClusterProj = Matrix4.Identity;
        private float _lastClusterNear = -1f;
        private float _lastClusterFar = -1f;
        private uint _lastClusterLightHash = 0;
        private const int ClusterDataBothFramesValid = 0b11;
        private int _clusterDataValidMask = 0;

        private PipelineLayout _visPipelineLayout;
        private Pipeline _visPipeline;
        private Pipeline _visPipelineNoCull; // Same as _visPipeline but CullModeFlags.None for double-sided geometry
        private Pipeline _visWireframePipeline;
        private Pipeline _visWireframePipelineNoCull;
        private Vivid3D.Graphics.PipelineState _halVisPipeline = null!;
        private Vivid3D.Graphics.PipelineState _halVisPipelineNoCull = null!;
        private Vivid3D.Graphics.PipelineState? _halVisWireframePipeline;
        private Vivid3D.Graphics.PipelineState? _halVisWireframePipelineNoCull;
        private int _appliedSceneMsaaSamples = 1;
        private bool _pendingSceneMsaaPipelineRecreate;
        private Sampler _visMsaaNearestSampler;
        private ImageLayout _mainVisMsaaLayout = ImageLayout.Undefined;
        private ImageLayout _mainDepthMsaaLayout = ImageLayout.Undefined;
        /// <summary>1×1 2-sample dummy so set=2 binding=1 stays a valid usampler2DMS when scene MSAA is Off.</summary>
        private Image _dummyVisMsaaImage;
        private DeviceMemory _dummyVisMsaaMemory;
        private ImageView _dummyVisMsaaView;
        /// <summary>1×1 2-sample dummy depth for skybox sampler2DMS when scene MSAA is Off.</summary>
        private Image _dummyDepthMsaaImage;
        private DeviceMemory _dummyDepthMsaaMemory;
        private ImageView _dummyDepthMsaaView;

        private PipelineLayout _resolvePipelineLayout;
        private Pipeline _resolvePipeline;
        private Vivid3D.Graphics.PipelineState _halResolvePipeline = null!;
        private DescriptorSetLayout _resolveDescriptorSetLayout;
        private DescriptorSet[] _resolveDescriptorSets = new DescriptorSet[2];
        private DescriptorSetLayout _visBufferDescriptorSetLayout;
        private DescriptorSet[] _visBufferDescriptorSets = new DescriptorSet[2];

        private bool _customResolveActive = false;
        private string? _customResolveShaderPath = null;
        private UserMaterial? _customUserMaterial = null;
        // Per-material pipeline cache: keyed by spv path, each has its own pipeline/layout/descriptors
        private System.Collections.Generic.Dictionary<string, CustomResolvePipelineData> _customResolvePipelines =
            new System.Collections.Generic.Dictionary<string, CustomResolvePipelineData>(StringComparer.OrdinalIgnoreCase);
        private System.Collections.Generic.Dictionary<string, CustomResolvePipelineData> _customForwardAlphaPipelines = new System.Collections.Generic.Dictionary<string, CustomResolvePipelineData>();
        private System.Collections.Generic.List<(UserMaterial mat, uint index)> _activeUserMaterials = new System.Collections.Generic.List<(UserMaterial mat, uint index)>();
        // Legacy single-material custom resolve (kept for SMaterialEditor preview compat)
        private DescriptorSetLayout _customDescriptorSetLayout;
        private DescriptorSet[] _customDescriptorSets = new DescriptorSet[2];
        private Vivid3D.Graphics.GPUBuffer?[] _customUniformBuffers = new Vivid3D.Graphics.GPUBuffer?[2];

        // Thread-safe pipeline lifecycle:
        // Pipelines requested from outside the render thread are queued here and built at the start of the next frame.
        private readonly System.Collections.Concurrent.ConcurrentQueue<(string spvPath, UserMaterial userMat)> _pendingCustomPipelineBuilds
            = new System.Collections.Concurrent.ConcurrentQueue<(string, UserMaterial)>();
        // Pipelines to be destroyed are deferred for 2 frames to ensure all in-flight command buffers have finished.
        private readonly System.Collections.Generic.Queue<(int framesRemaining, CustomResolvePipelineData data)> _deferredDestroyQueue
            = new System.Collections.Generic.Queue<(int, CustomResolvePipelineData)>();

        private PipelineLayout _clusterGenLayout;
        private Pipeline _clusterGenPipeline;
        private PipelineLayout _clusterCullLayout;
        private Pipeline _clusterCullPipeline;
        private PipelineLayout _clusterLightLayout;
        private Pipeline _clusterLightPipeline;
        private Pipeline _clusterLightPipelineVol;
        private Vivid3D.Graphics.PipelineState _halClusterGenPipeline = null!;
        private Vivid3D.Graphics.PipelineState _halClusterCullPipeline = null!;
        private Vivid3D.Graphics.PipelineState _halClusterLightPipeline = null!;
        private Vivid3D.Graphics.PipelineState? _halClusterLightPipelineVol;
        private long _clusterLightFragSpvMtime;
        private long _clusterLightVolFragSpvMtime;

        private DescriptorSetLayout _clusterDataLayout; // Set 0/1 for compute/frag
        private DescriptorSet[]     _clusterDescriptorSets = new DescriptorSet[2];
        private DescriptorSetLayout _clusteredGLayout;
        private DescriptorSet[]     _clusteredGDescriptorSets = new DescriptorSet[2];
        /// <summary>Host-visible SH buffer with useSkySh=0 for HDR / non-PBR-sky paths.</summary>
        // Flat ambient term for the clustered lighting pass (set 0, binding 10): vec4(rgb, unused), host-visible and
        // persistently mapped so it can be rewritten every frame from the scene's directional light.
        private Silk.NET.Vulkan.Buffer _ambientBuffer;
        private Silk.NET.Vulkan.DeviceMemory _ambientMemory;
        private void* _ambientMapped;
        private Silk.NET.Vulkan.Buffer _dummySkyShBuffer;
        private DeviceMemory _dummySkyShMemory;
        /// <summary>Last env cube ImageView bound into each skybox descriptor ring slot.</summary>
        private readonly ulong[] _skyboxBoundEnvView = new ulong[2];
        private EnvironmentType _skyboxBoundEnvType = (EnvironmentType)(-1);

        private DescriptorSetLayout _volumetricLightDescriptorSetLayout;
        private DescriptorSet[] _volumetricLightDescriptorSets = new DescriptorSet[2];
        private DescriptorSetLayout _volumetricDescriptorSetLayout;
        private DescriptorSet[] _volumetricDescriptorSets = new DescriptorSet[2];
        private PipelineLayout _volumetricPipelineLayout;
        private Pipeline _volumetricInjectPipeline;
        private Pipeline _volumetricIntegratePipeline;
        private Vivid3D.Graphics.PipelineState _halVolumetricInjectPipeline = null!;
        private Vivid3D.Graphics.PipelineState _halVolumetricIntegratePipeline = null!;
        private DescriptorSetLayout _volumetricIntegrateDescriptorSetLayout;
        private DescriptorSet[] _volumetricIntegrateDescriptorSets = new DescriptorSet[2];
        private PipelineLayout _volumetricIntegratePipelineLayout;

        private DescriptorSetLayout _volumetricBlurDescriptorSetLayout;
        private DescriptorSet[] _volumetricBlurHorizDescriptorSets = new DescriptorSet[2];
        private DescriptorSet[] _volumetricBlurVertDescriptorSets = new DescriptorSet[2];
        private DescriptorSet[] _volumetricBlurCopyDescriptorSets = new DescriptorSet[2]; // Image → Blurred after temporal
        private DescriptorSet[] _volumetricBlurHistoryCopyDescriptorSets = new DescriptorSet[2]; // Image → History
        private PipelineLayout _volumetricBlurPipelineLayout;
        private Pipeline _volumetricBlurPipeline;
        private Vivid3D.Graphics.PipelineState _halVolumetricBlurPipeline = null!;

        private DescriptorSetLayout _volumetricTemporalDescriptorSetLayout;
        private DescriptorSet[] _volumetricTemporalDescriptorSets = new DescriptorSet[2];
        private PipelineLayout _volumetricTemporalPipelineLayout;
        private Pipeline _volumetricTemporalPipeline;
        private Vivid3D.Graphics.PipelineState _halVolumetricTemporalPipeline = null!;
        private Vivid3D.Graphics.GPUBuffer?[] _volumetricTemporalParamBuffers = new Vivid3D.Graphics.GPUBuffer?[2];
        private ImageLayout _froxelHistoryLayout = ImageLayout.Undefined;
        private Matrix4 _volPrevView = Matrix4.Identity;
        private Matrix4 _volPrevProj = Matrix4.Identity;
        private bool _volHistoryValid;
        private bool _volLastCamValid;
        private bool _volCameraCutThisFrame;
        private bool _volHoldJitter;
        private float _volCameraMotion;
        private Vector3 _volLastCamPos;
        private Vector3 _volLastCamFwd;
        private bool _volFroxelClearPending = true;

        [StructLayout(LayoutKind.Sequential)]
        private struct VolumetricTemporalUBO
        {
            public Matrix4 PrevView;
            public Matrix4 PrevProj;
            public Matrix4 CurrInvProj;
            public Matrix4 CurrInvView;
            public Vector4 VolNearFarBlendHasHist;
            public Vector4 ResolutionFrame;
        }

        private Vivid3D.Graphics.GPUBuffer?[] _clusterAABBBuffers = new Vivid3D.Graphics.GPUBuffer?[2];
        private Vivid3D.Graphics.GPUBuffer?[] _lightIndexListBuffers = new Vivid3D.Graphics.GPUBuffer?[2];
        private Vivid3D.Graphics.GPUBuffer?[] _clusterLightListBuffers = new Vivid3D.Graphics.GPUBuffer?[2];
        private Vivid3D.Graphics.GPUBuffer?[] _globalCounterBuffers = new Vivid3D.Graphics.GPUBuffer?[2];

        private Vivid3D.Graphics.GPUBuffer? _clusterAABBBuffer => _clusterAABBBuffers[_frameIndex];
        private Vivid3D.Graphics.GPUBuffer? _lightIndexListBuffer => _lightIndexListBuffers[_frameIndex];
        private Vivid3D.Graphics.GPUBuffer? _clusterLightListBuffer => _clusterLightListBuffers[_frameIndex];
        private Vivid3D.Graphics.GPUBuffer? _globalCounterBuffer => _globalCounterBuffers[_frameIndex];

        private Vector3i _gridSize = new Vector3i(16, 9, 24);
        private bool _clustersGenerated = false;
        private bool _clusteredPipelinesInitialized = false;

        private ImageLayout _froxelImageLayout = ImageLayout.Undefined;
        private ImageLayout _froxelBlurredLayout = ImageLayout.Undefined;
        private ImageLayout _renderColorLayout = ImageLayout.Undefined;
        private ImageLayout _mainAlbedoLayout = ImageLayout.Undefined;
        private ImageLayout _mainNormalLayout = ImageLayout.Undefined;
        private ImageLayout _mainVelocityLayout = ImageLayout.Undefined;
        private ImageLayout _mainVisLayout = ImageLayout.Undefined;
        private ImageLayout _mainDepthLayout = ImageLayout.Undefined;
        /// <summary>Layout left by the last raster pass. Ray tracing must barrier from this, not a guessed one.</summary>
        public ImageLayout MainDepthLayout => _mainDepthLayout;

        /// <summary>FSR (or other compute) may leave MainDepth in a new layout — keep the tracker honest.</summary>
        public void SetMainDepthLayout(ImageLayout layout) => _mainDepthLayout = layout;
        private uint _lastRenderTargetEpoch = uint.MaxValue;

        private Vivid3D.Graphics.CommandPool _halCommandPool;
        private Vivid3D.Graphics.CommandPool _halShadowCommandPool;
        private Vivid3D.Graphics.CommandBuffer[] _halCommandBuffers = new Vivid3D.Graphics.CommandBuffer[2];
        /// <summary>
        /// Early traditional-shadow CB submitted without waiting on cluster compute so shadows
        /// (graphics) overlap cluster cull (async compute). Same-queue FIFO orders this before
        /// the main raster CB; a dedicated fence covers in-flight reuse if main record aborts.
        /// </summary>
        private Vivid3D.Graphics.CommandBuffer[] _halShadowCommandBuffers = new Vivid3D.Graphics.CommandBuffer[2];
        private Vivid3D.Graphics.Fence[] _halShadowFences = new Vivid3D.Graphics.Fence[2];
        private readonly object[] _shadowFenceHostSync = { new object(), new object() };
        private readonly bool[] _shadowCbRecorded = new bool[2];
        private bool _earlyShadowSubmittedThisFrame;
        private bool _earlySkinDoneThisFrame;
        private Fence[] _renderFences = new Fence[2];
        private Vivid3D.Graphics.Fence[] _halRenderFences = new Vivid3D.Graphics.Fence[2];
        // vkWaitForFences and vkResetFences on the same VkFence must be externally synchronized.
        private readonly object[] _renderFenceHostSync = { new object(), new object() };
        private readonly object[] _computeFenceHostSync = { new object(), new object() };

        private Vivid3D.Graphics.CommandPool _halComputeCommandPool;
        private Vivid3D.Graphics.CommandBuffer[] _halComputeCommandBuffers = new Vivid3D.Graphics.CommandBuffer[2];
        private Fence[] _computeFences = new Fence[2];
        private Vivid3D.Graphics.Fence[] _halComputeFences = new Vivid3D.Graphics.Fence[2];
        private readonly Dictionary<nint, CommandBufferVK> _externalHalCommandBuffers = new();
        private CommandBufferVK? _transientExternalHal;
        private nint _transientExternalHandle;
        private int[] _sortedEntityCache = new int[ECSRegistry.MaxEntities];
        private int _sortedEntityCount = 0;

        private int _frameIndex = 0;
        private int _volumetricFrameIndex = 0;

        /// <summary>
        /// When false, raster does not signal the frame timeline (embedded previews that skip PP).
        /// </summary>
        public bool SignalRasterFinishedSemaphore { get; set; } = true;

        private unsafe uint BuildGraphicsDynamicStateCount(DynamicState* states)
        {
            states[0] = DynamicState.Viewport;
            states[1] = DynamicState.Scissor;
            if (_rt.Context.SupportsExtendedDynamicState)
            {
                states[2] = DynamicState.DepthTestEnable;
                states[3] = DynamicState.DepthWriteEnable;
                states[4] = DynamicState.CullMode;
                return 5;
            }
            return 2;
        }

        private void SetGraphicsDepthCullState(CommandBuffer cmd, bool depthTest, bool depthWrite, CullModeFlags cullMode)
        {
            if (!_rt.Context.SupportsExtendedDynamicState)
                return;

            var hal = Hal(cmd);
            hal.SetDepthTestEnable(depthTest);
            hal.SetDepthWriteEnable(depthWrite);
            hal.SetCullMode(cullMode switch
            {
                CullModeFlags.FrontBit => Vivid3D.Graphics.CullMode.Front,
                CullModeFlags.BackBit => Vivid3D.Graphics.CullMode.Back,
                CullModeFlags.FrontAndBack => Vivid3D.Graphics.CullMode.FrontAndBack,
                _ => Vivid3D.Graphics.CullMode.None
            });
        }

        private CommandBufferVK Hal(CommandBuffer commandBuffer)
        {
            for (int i = 0; i < _halCommandBuffers.Length; i++)
            {
                if (((CommandBufferVK)_halCommandBuffers[i]).VkHandle.Handle == commandBuffer.Handle)
                    return (CommandBufferVK)_halCommandBuffers[i];
                if (_halShadowCommandBuffers[i] != null
                    && ((CommandBufferVK)_halShadowCommandBuffers[i]).VkHandle.Handle == commandBuffer.Handle)
                    return (CommandBufferVK)_halShadowCommandBuffers[i];
                if (((CommandBufferVK)_halComputeCommandBuffers[i]).VkHandle.Handle == commandBuffer.Handle)
                    return (CommandBufferVK)_halComputeCommandBuffers[i];
            }

            // One-time CBs from ExecuteOneTimeCommands are freed after submit. Never keep a
            // long-lived cache keyed by recycled Vulkan handles — that reuses stale bind state
            // (_boundPipeline etc.) and can skip CmdBind* on a fresh CB, then AV in draws.
            if (_transientExternalHal != null && _transientExternalHandle == (nint)commandBuffer.Handle)
                return _transientExternalHal;

            if (Graphics is not GraphicsAPIVK graphicsVk)
                throw new InvalidOperationException("Vulkan Graphics HAL is not attached.");

            _transientExternalHal?.Dispose();
            _transientExternalHal = new CommandBufferVK(graphicsVk, commandBuffer);
            _transientExternalHandle = (nint)commandBuffer.Handle;
            return _transientExternalHal;
        }

        private void ReleaseTransientExternalHal()
        {
            _transientExternalHal?.Dispose();
            _transientExternalHal = null;
            _transientExternalHandle = 0;
            foreach (var wrapper in _externalHalCommandBuffers.Values)
                wrapper.Dispose();
            _externalHalCommandBuffers.Clear();
        }

        private Vivid3D.Graphics.GPUBuffer HalBuffer(
            VulkanBuffer buffer,
            Vivid3D.Graphics.GPUBufferUsage usage)
        {
            if (Graphics is not GraphicsAPIVK graphicsVk)
                throw new InvalidOperationException("Vulkan Graphics HAL is not attached.");
            return GPUBufferVK.WrapExisting(graphicsVk, buffer, usage);
        }

        private void BindHalDescriptorSets(
            CommandBuffer commandBuffer,
            PipelineBindPoint bindPoint,
            Vivid3D.Graphics.PipelineState layoutOwner,
            uint firstSet,
            uint setCount,
            DescriptorSet* sets)
        {
            if (setCount == 0)
                return;

            var point = bindPoint == PipelineBindPoint.Compute
                ? Vivid3D.Graphics.PipelineBindPoint.Compute
                : Vivid3D.Graphics.PipelineBindPoint.Graphics;
            if (setCount == 1)
            {
                Hal(commandBuffer).BindDescriptorSet(point, layoutOwner, firstSet, DescriptorSetVK.WrapExisting(sets[0]));
                return;
            }

            var wrapped = new Vivid3D.Graphics.DescriptorSet[setCount];
            for (int i = 0; i < wrapped.Length; i++)
                wrapped[i] = DescriptorSetVK.WrapExisting(sets[i]);
            Hal(commandBuffer).BindDescriptorSets(point, layoutOwner, firstSet, wrapped);
        }

        private void BeginHalRendering(CommandBuffer commandBuffer, RenderingInfo* info)
        {
            var colors = new Vivid3D.Graphics.RenderAttachment[info->ColorAttachmentCount];
            for (int i = 0; i < colors.Length; i++)
                colors[i] = ToHalAttachment(info->PColorAttachments[i]);

            Vivid3D.Graphics.RenderAttachment? depth = info->PDepthAttachment == null
                ? null
                : ToHalAttachment(*info->PDepthAttachment);

            nint shadingRateView = 0;
            Vivid3D.Graphics.ResourceState shadingRateState = Vivid3D.Graphics.ResourceState.Undefined;
            uint shadingRateTexelW = 0;
            uint shadingRateTexelH = 0;
            if (info->PNext != null)
            {
                // Cluster lighting optionally chains RenderingFragmentShadingRateAttachmentInfoKHR.
                var rate = (RenderingFragmentShadingRateAttachmentInfoKHR*)info->PNext;
                if (rate->SType == StructureType.RenderingFragmentShadingRateAttachmentInfoKhr)
                {
                    shadingRateView = (nint)(long)rate->ImageView.Handle;
                    shadingRateState = rate->ImageLayout == ImageLayout.General
                        ? Vivid3D.Graphics.ResourceState.General
                        : Vivid3D.Graphics.ResourceState.ShaderRead;
                    shadingRateTexelW = rate->ShadingRateAttachmentTexelSize.Width;
                    shadingRateTexelH = rate->ShadingRateAttachmentTexelSize.Height;
                }
            }

            var pass = new Vivid3D.Graphics.RenderPassDesc
            {
                Colors = colors,
                Depth = depth,
                Width = info->RenderArea.Extent.Width,
                Height = info->RenderArea.Extent.Height,
                LayerCount = info->LayerCount,
                ShadingRateViewHandle = shadingRateView,
                ShadingRateState = shadingRateState,
                ShadingRateTexelWidth = shadingRateTexelW,
                ShadingRateTexelHeight = shadingRateTexelH
            };
            Hal(commandBuffer).BeginRendering(in pass);
        }

        private static Vivid3D.Graphics.RenderAttachment ToHalAttachment(RenderingAttachmentInfo attachment)
        {
            float* color = (float*)&attachment.ClearValue.Color;
            return new Vivid3D.Graphics.RenderAttachment
            {
                ViewHandle = (nint)(long)attachment.ImageView.Handle,
                State = attachment.ImageLayout switch
                {
                    ImageLayout.General => Vivid3D.Graphics.ResourceState.General,
                    ImageLayout.ColorAttachmentOptimal => Vivid3D.Graphics.ResourceState.ColorAttachment,
                    ImageLayout.DepthStencilAttachmentOptimal => Vivid3D.Graphics.ResourceState.DepthAttachment,
                    ImageLayout.DepthAttachmentOptimal => Vivid3D.Graphics.ResourceState.DepthAttachment,
                    ImageLayout.ShaderReadOnlyOptimal => Vivid3D.Graphics.ResourceState.ShaderRead,
                    ImageLayout.DepthStencilReadOnlyOptimal => Vivid3D.Graphics.ResourceState.DepthRead,
                    ImageLayout.TransferSrcOptimal => Vivid3D.Graphics.ResourceState.TransferSrc,
                    ImageLayout.TransferDstOptimal => Vivid3D.Graphics.ResourceState.TransferDst,
                    _ => Vivid3D.Graphics.ResourceState.Undefined
                },
                Load = attachment.LoadOp switch
                {
                    AttachmentLoadOp.Clear => Vivid3D.Graphics.LoadOp.Clear,
                    AttachmentLoadOp.DontCare => Vivid3D.Graphics.LoadOp.DontCare,
                    _ => Vivid3D.Graphics.LoadOp.Load
                },
                Store = attachment.StoreOp == AttachmentStoreOp.DontCare
                    ? Vivid3D.Graphics.StoreOp.DontCare
                    : Vivid3D.Graphics.StoreOp.Store,
                Clear = new Vivid3D.Graphics.ClearValue
                {
                    R = color[0],
                    G = color[1],
                    B = color[2],
                    A = color[3],
                    Depth = attachment.ClearValue.DepthStencil.Depth,
                    Stencil = attachment.ClearValue.DepthStencil.Stencil
                }
            };
        }

        private void SetViewport(CommandBuffer commandBuffer, in Silk.NET.Vulkan.Viewport viewport)
        {
            var halViewport = new Vivid3D.Graphics.Viewport
            {
                X = viewport.X,
                Y = viewport.Y,
                Width = viewport.Width,
                Height = viewport.Height,
                MinDepth = viewport.MinDepth,
                MaxDepth = viewport.MaxDepth
            };
            Hal(commandBuffer).SetViewport(in halViewport);
        }

        private void SetScissor(CommandBuffer commandBuffer, in Rect2D scissor)
        {
            var halScissor = new Vivid3D.Graphics.ScissorRect
            {
                X = scissor.Offset.X,
                Y = scissor.Offset.Y,
                Width = unchecked((int)scissor.Extent.Width),
                Height = unchecked((int)scissor.Extent.Height)
            };
            Hal(commandBuffer).SetScissor(in halScissor);
        }

        private Vivid3D.Graphics.GPUBuffer CreateBuffer(ulong size, BufferUsageFlags usage, MemoryPropertyFlags memoryProperties, string? diagName = null)
        {
            if (Graphics == null)
                throw new InvalidOperationException("Graphics HAL is not attached.");

            Vivid3D.Graphics.GPUBufferUsageFlags halUsage = Vivid3D.Graphics.GPUBufferUsageFlags.None;
            if ((usage & BufferUsageFlags.VertexBufferBit) != 0) halUsage |= Vivid3D.Graphics.GPUBufferUsageFlags.Vertex;
            if ((usage & BufferUsageFlags.IndexBufferBit) != 0) halUsage |= Vivid3D.Graphics.GPUBufferUsageFlags.Index;
            if ((usage & BufferUsageFlags.UniformBufferBit) != 0) halUsage |= Vivid3D.Graphics.GPUBufferUsageFlags.Uniform;
            if ((usage & BufferUsageFlags.StorageBufferBit) != 0) halUsage |= Vivid3D.Graphics.GPUBufferUsageFlags.Storage;
            if ((usage & BufferUsageFlags.IndirectBufferBit) != 0) halUsage |= Vivid3D.Graphics.GPUBufferUsageFlags.Indirect;
            if ((usage & BufferUsageFlags.TransferSrcBit) != 0) halUsage |= Vivid3D.Graphics.GPUBufferUsageFlags.TransferSrc;
            if ((usage & BufferUsageFlags.TransferDstBit) != 0) halUsage |= Vivid3D.Graphics.GPUBufferUsageFlags.TransferDst;
            if ((usage & BufferUsageFlags.ShaderDeviceAddressBit) != 0) halUsage |= Vivid3D.Graphics.GPUBufferUsageFlags.ShaderDeviceAddress;

            var memory = (memoryProperties & MemoryPropertyFlags.HostVisibleBit) != 0
                ? Vivid3D.Graphics.GPUMemoryUsage.HostVisible
                : Vivid3D.Graphics.GPUMemoryUsage.DeviceLocal;

            // MemDiag only here — VulkanBuffer notes the live ResourceLoadTrace row (avoids double-count).
            if (!string.IsNullOrEmpty(diagName) || size >= 256 * 1024)
            {
                string hostOrDevice = memory == Vivid3D.Graphics.GPUMemoryUsage.HostVisible ? "HostVisible" : "DeviceLocal";
                string name = string.IsNullOrEmpty(diagName) ? $"buffer.{size}" : diagName!;
                if (size >= 1024 * 1024)
                    MemDiag.Alloc(name, (long)size, $"{hostOrDevice} usage={halUsage}");
            }

            return Graphics.CreateBuffer(new Vivid3D.Graphics.BufferDesc
            {
                SizeBytes = size,
                Usage = halUsage,
                Memory = memory,
                DebugName = diagName
            });
        }

        private Vivid3D.Graphics.GPUBuffer? _globalVertexBuffer;
        private Vivid3D.Graphics.GPUBuffer? _globalIndexBuffer;
        private Vivid3D.Graphics.GPUBuffer? _meshDataBuffer;
        private Vivid3D.Graphics.GPUBuffer?[] _instanceDataBuffers    = new Vivid3D.Graphics.GPUBuffer?[2];
        private Vivid3D.Graphics.GPUBuffer?[] _instanceVertexBuffers  = new Vivid3D.Graphics.GPUBuffer?[2]; // pre-cull input
        private Vivid3D.Graphics.GPUBuffer?[] _culledInstanceBuffers  = new Vivid3D.Graphics.GPUBuffer?[2]; // post-cull output
        private Vivid3D.Graphics.GPUBuffer?[] _indirectDrawBuffers    = new Vivid3D.Graphics.GPUBuffer?[2]; // DrawIndexedIndirectCommand[]
        private Vivid3D.Graphics.GPUBuffer?[] _meshBoundsBuffers      = new Vivid3D.Graphics.GPUBuffer?[2]; // MeshGroupBounds[]
        private Vivid3D.Graphics.GPUBuffer?[] _meshletSphereBuffers  = new Vivid3D.Graphics.GPUBuffer?[2]; // Vector4 meshlet spheres
        private Vivid3D.Graphics.GPUBuffer?[] _materialDataBuffers    = new Vivid3D.Graphics.GPUBuffer?[2];
        private Vivid3D.Graphics.GPUBuffer?[] _resolveDataBuffers     = new Vivid3D.Graphics.GPUBuffer?[2];

        // No-cull pass buffers (for double-sided geometry like BSP maps)
        private Vivid3D.Graphics.GPUBuffer?[] _noCullInstanceVertexBuffers = new Vivid3D.Graphics.GPUBuffer?[2]; // pre-baked CulledInstanceData, no GPU cull
        private Vivid3D.Graphics.GPUBuffer?[] _noCullIndirectDrawBuffers   = new Vivid3D.Graphics.GPUBuffer?[2]; // DrawIndexedIndirectCommand[] with pre-filled InstanceCount
        private Dictionary<Material, uint> _materialToIndex = new Dictionary<Material, uint>();

        // GPU Cull pipeline
        private Pipeline            _cullPipeline;
        private PipelineLayout      _cullPipelineLayout;
        private Vivid3D.Graphics.PipelineState _halCullPipeline = null!;
        private DescriptorSetLayout _cullDescriptorSetLayout;
        private DescriptorSet[]     _cullDescriptorSets = new DescriptorSet[2];
        private Vivid3D.Graphics.GPUBuffer?[] _cullCounterBuffers = new Vivid3D.Graphics.GPUBuffer?[2];
        private Vivid3D.Graphics.GPUBuffer? _cullCounterBuffer => _cullCounterBuffers[_frameIndex];
        /// <summary>Instances submitted to the last completed GPU cull pass (per frame slot).</summary>
        private readonly int[] _instanceCullSubmittedTotal = new int[2];
        /// <summary>Culled count for FPS overlay (completed GPU/CPU cull, 1–2 frames lag).</summary>
        public int LastCullCulled { get; private set; }
        /// <summary>Not-culled / drawn count for FPS overlay.</summary>
        public int LastCullNotCulled { get; private set; }
        public int LastCullTotal { get; private set; }
        /// <summary>Per-instance last-frame visibility for soft two-pass Hi-Z (skip occlusion if was visible). Shared across ping-pong slots.</summary>
        private Vivid3D.Graphics.GPUBuffer? _cullVisibilityHistoryBuffer;
        private int _cullVisibilityHistoryCapacity;
        private bool _cullVisibilityHistoryNeedsClear;
        private int _lastIndirectDrawCount = 0;

        // Hi-Z Downsample pipeline
        private Pipeline _hiZPipeline;
        private PipelineLayout _hiZPipelineLayout;
        private Vivid3D.Graphics.PipelineState _halHiZPipeline = null!;
        private DescriptorSetLayout _hiZDescriptorSetLayout;
        private DescriptorPool _hiZDescriptorPool;
        private DescriptorSet[] _hiZDescriptorSets = new DescriptorSet[16];

        // Skybox Pass (lean = no froxel 5×5; vol = sampleFroxelMatched when fog active)
        private Pipeline            _skyboxPipeline;
        private Pipeline            _skyboxPipelineVol;
        private PipelineLayout      _skyboxLayout;
        private Vivid3D.Graphics.PipelineState _halSkyboxPipeline = null!;
        private Vivid3D.Graphics.PipelineState? _halSkyboxPipelineVol;
        private DescriptorSetLayout _skyboxDescriptorLayout;
        private DescriptorSet[]     _skyboxDescriptorSets = new DescriptorSet[2];
        private long _skyboxFragSpvMtime;
        private long _skyboxVolFragSpvMtime;

        private Pipeline            _gridPipeline;
        private PipelineLayout      _gridLayout;
        private Vivid3D.Graphics.PipelineState _halGridPipeline = null!;
        public static Func<Mesh?>? GetGridMesh;
        public static Func<Mesh?>? GetSceneNotesMesh;
        /// <summary>Depth-tested collision-box wire overlay (editor only). Main thread captures; record thread reads.</summary>
        public static Func<Mesh?>? GetCollisionBoxOverlayMesh;
        /// <summary>Rebuild collision overlay on the present thread (before GPU upsert).</summary>
        public static Action? CaptureCollisionBoxOverlay;
        /// <summary>Mesh Edit Mode GPU overlays. Main thread captures; record thread reads.</summary>
        public static Func<Mesh?>? GetMeshEditOverlayWireMesh;
        public static Func<Mesh?>? GetMeshEditOverlayPointMesh;
        public static Func<Mesh?>? GetMeshEditOverlaySelectLineMesh;
        public static Func<Mesh?>? GetMeshEditOverlaySelectPointMesh;
        public static Func<Mesh?>? GetMeshEditOverlaySelectSolidMesh;
        /// <summary>Rebuild mesh-edit overlay on the present thread (before GPU upsert).</summary>
        public static Action? CaptureMeshEditOverlay;

        public static void EnumerateMeshEditOverlayMeshes(Action<Mesh> fn)
        {
            Emit(GetMeshEditOverlayWireMesh?.Invoke());
            Emit(GetMeshEditOverlayPointMesh?.Invoke());
            Emit(GetMeshEditOverlaySelectLineMesh?.Invoke());
            Emit(GetMeshEditOverlaySelectPointMesh?.Invoke());
            Emit(GetMeshEditOverlaySelectSolidMesh?.Invoke());

            void Emit(Mesh? mesh)
            {
                if (mesh != null && mesh.IndexCount > 0)
                    fn(mesh);
            }
        }

        private Vivid3D.Graphics.PipelineState? _halMeshEditWirePipeline;
        private Vivid3D.Graphics.PipelineState? _halMeshEditLinePipeline;
        private Vivid3D.Graphics.PipelineState? _halMeshEditPointPipeline;
        private Vivid3D.Graphics.PipelineState? _halMeshEditSolidPipeline;

        private static bool IsExcludedFromShadowCasting(Mesh? mesh)
        {
            if (mesh == null)
                return true;
            if (mesh.ExcludeFromShadows)
                return true;

            // Do not invoke GetCollisionBoxOverlayMesh here — that rebuilds/disposes the
            // overlay mesh. Collision overlays already set ExcludeFromShadows.
            var gridMesh = GetGridMesh?.Invoke();
            if (gridMesh != null && ReferenceEquals(mesh, gridMesh))
                return true;
            var notesMesh = GetSceneNotesMesh?.Invoke();
            return notesMesh != null && ReferenceEquals(mesh, notesMesh);
        }

        /// <summary>
        /// When true, lightmapped statics are omitted from shadow maps (dynamic-only cubes for
        /// <c>lightmap_forward</c>). When false, they cast so deferred dynamics receive pillar/wall umbras.
        /// </summary>
        private bool _excludeLightmappedShadowCasters;
        private List<int>? _shadowLightIndicesThisFrame;
        private ECSRegistry? _shadowRegistryThisFrame;

        private bool IsRasterShadowCaster(in ERenderable renderable)
        {
            if (!renderable.CastShadows || renderable.Mesh == null)
                return false;
            if (IsExcludedFromShadowCasting(renderable.Mesh))
                return false;
            // LM statics cast into the main maps (deferred dynamics need them). They are only
            // excluded while rebuilding dynamic-only maps for lightmap_forward receive.
            if (_excludeLightmappedShadowCasters && IsLightmappedPbrMaterial(renderable))
                return false;

            // Full-RT meshes still cast into raster shadow maps even when excluded from the
            // deferred G-buffer (no raster underlay for Raytraced).
            var kind = renderable.RenderKind;
            return kind == RenderKind.Rasterizer
                || kind == RenderKind.RasterizerRT
                || kind == RenderKind.Raytraced;
        }

        /// <summary>
        /// Rebuild traditional shadow maps with dynamic casters only so lightmap_forward can
        /// multiply dynamic umbras without re-darkening baked static shadows.
        /// </summary>
        private void RefreshShadowsForLightmapReceive(CommandBuffer cmd)
        {
            if (_lightmappedPbrEntities.Count == 0
                || _shadowLightIndicesThisFrame == null
                || _shadowRegistryThisFrame == null
                || _minimalToolPreview)
                return;

            _excludeLightmappedShadowCasters = true;
            _shadowCasterListFrame = -1;
            InvalidateTraditionalShadowMaps();
            RenderShadowsECS(cmd, _shadowLightIndicesThisFrame, _shadowRegistryThisFrame);
            UpdateShadowDescriptors(_frameIndex);
            _rt.UpdateLightBuffer(_shadowRegistryThisFrame);
        }

        /// <summary>Restore full caster maps (LM statics included) for transparent / later passes.</summary>
        private void RestoreShadowsAfterLightmapReceive(CommandBuffer cmd)
        {
            if (!_excludeLightmappedShadowCasters
                || _shadowLightIndicesThisFrame == null
                || _shadowRegistryThisFrame == null)
                return;

            _excludeLightmappedShadowCasters = false;
            _shadowCasterListFrame = -1;
            InvalidateTraditionalShadowMaps();
            RenderShadowsECS(cmd, _shadowLightIndicesThisFrame, _shadowRegistryThisFrame);
            UpdateShadowDescriptors(_frameIndex);
            _rt.UpdateLightBuffer(_shadowRegistryThisFrame);
        }

        private static bool IsRasterVisibleKind(RenderKind kind)
        {
            if (kind == RenderKind.Rasterizer || kind == RenderKind.RasterizerRT)
                return true;
            if (kind != RenderKind.Raytraced)
                return false;

            // Full-RT is TraceRays-only — never a deferred underlay. Tool previews that skip
            // the RT pass still need Raytraced meshes in the raster path.
            var gr = GameRenderer.Current;
            return gr == null || gr.SkipRaytracePass;
        }

        /// <summary>
        /// True when the instance pool or ODO list still holds entities that are no longer
        /// raster-eligible (e.g. switched to Raytraced). RenderKind→Rasterizer re-entry is
        /// handled by <see cref="GameRenderer.InvalidateAllCaches"/> from the property setter —
        /// do not scan for "missing" entities every frame (that rebuilt the whole city mesh
        /// endlessly and froze the editor).
        /// </summary>
        private bool InstancePoolOrOdoStaleForRenderKinds(ECSRegistry registry)
        {
            for (int i = 0; i < _instanceEntityIds.Count; i++)
            {
                int entityIdx = _instanceEntityIds[i];
                if (!registry.EntityActive[entityIdx])
                    continue;
                if (!IsRasterVisibleKind(registry.Renderables[entityIdx].RenderKind)
                    || IsDeferredVisExcluded(registry.Renderables[entityIdx]))
                    return true;
            }

            for (int i = 0; i < _odoCandidateList.Count; i++)
            {
                int entityIdx = (int)_odoCandidateList[i].InstanceKey;
                if ((uint)entityIdx >= (uint)registry.EntityCount)
                    return true;
                if (!IsRasterVisibleKind(registry.Renderables[entityIdx].RenderKind)
                    || IsDeferredVisExcluded(registry.Renderables[entityIdx]))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Point/spot shadow proj far = range * 1.5. Cull only when the caster AABB is fully outside that sphere
        /// (entity pivot distance was rejecting large meshes when the light moved away from scene center).
        /// </summary>
        private static bool ShadowCasterIntersectsLightRange(Vector3 lightPos, in BoundingBox worldAabb, float shadowRange, int lightType)
        {
            if (lightType == 1)
                return true;

            float cullRange = shadowRange * 1.5f;
            return worldAabb.DistanceSquared(lightPos) <= cullRange * cullRange;
        }

        /// <summary>
        /// Sky spheres / atmosphere cubes swallow a downward ortho: both faces rasterize and the
        /// inner ceiling wins depth, writing a fake roof at the capture camera. Terrain can be
        /// kilometres across without being a sky proxy.
        /// </summary>
        private static bool IsRainHeightSkyProxy(in BoundingBox aabb, float yTop, float yBottom, float mapSize)
        {
            float dx = aabb.Max.X - aabb.Min.X;
            float dy = aabb.Max.Y - aabb.Min.Y;
            float dz = aabb.Max.Z - aabb.Min.Z;
            if (dx < 1f || dy < 1f || dz < 1f)
                return false;
            bool swallowsColumn = aabb.Min.Y < yBottom && aabb.Max.Y > yTop + 8f;
            bool hugeXz = dx > mapSize * 3f && dz > mapSize * 3f;
            bool hugeHeight = dy > 250f;
            return swallowsColumn && hugeXz && hugeHeight;
        }

        private static bool RegistryHasMovingRainHeightCandidates(ECSRegistry? registry)
        {
            if (registry == null)
                return false;

            const int maskRenderable = ECSRegistry.MaskRenderable;
            for (int e = 0; e < registry.EntityCount; e++)
            {
                if (!registry.EntityActive[e] || (registry.ComponentMask[e] & maskRenderable) == 0)
                    continue;
                if (registry.Renderables[e].IsMoving && registry.Renderables[e].Mesh != null)
                    return true;
            }
            return false;
        }

        private static BoundingBox ResolveShadowCasterWorldAabb(in ERenderable renderable, in ETransform transform)
        {
            // Non-skeletal: always pose from the live transform. Cached WorldAABB can lag
            // (HasMoved cleared / structure-only refreshes) and cull dynamic casters out of
            // point-light range — then lightmap_forward never sees their cubemap umbra.
            if (!renderable.IsSkeletal && renderable.Mesh != null)
                return renderable.Mesh.LocalAABB.Transform(transform.WorldMatrix);

            var worldAabb = renderable.WorldAABB;
            bool invalid = (worldAabb.Min == Vector3.Zero && worldAabb.Max == Vector3.Zero)
                || worldAabb.Min.X > worldAabb.Max.X
                || float.IsNaN(worldAabb.Min.X) || float.IsNaN(worldAabb.Max.X)
                || (worldAabb.Max - worldAabb.Min).LengthSquared < 0.35f * 0.35f;

            if (!invalid)
            {
                // BakeToECS already writes posed/bone AABBs for skeletal — keep them.
                // A tiny extra pad covers hands/feet beyond joint centers.
                worldAabb.Min -= new Vector3(0.35f);
                worldAabb.Max += new Vector3(0.35f);
                return worldAabb;
            }

            // Fallback only when bake hasn't written bounds yet (or wrote a feet-sized box).
            if (renderable.SkeletalComp != null)
                return MeshPickUtility.ComputeApproxWorldBoundsFromBones(renderable.SkeletalComp, renderable.Mesh);

            if (renderable.Mesh != null)
                return renderable.Mesh.LocalAABB.Transform(transform.WorldMatrix);

            return worldAabb;
        }

        private static BoundingBox ResolveInstanceWorldCullAabb(in ERenderable renderable, Matrix4 model)
        {
            if (renderable.IsSkeletal)
            {
                var aabb = renderable.WorldAABB;
                bool invalid = (aabb.Min == Vector3.Zero && aabb.Max == Vector3.Zero)
                    || aabb.Min.X > aabb.Max.X
                    || float.IsNaN(aabb.Min.X)
                    || (aabb.Max - aabb.Min).LengthSquared < 0.35f * 0.35f;
                if (!invalid)
                    return aabb;
                if (renderable.SkeletalComp != null)
                    return MeshPickUtility.ComputeApproxWorldBoundsFromBones(renderable.SkeletalComp, renderable.Mesh);
            }

            if (renderable.Mesh != null)
                return renderable.Mesh.LocalAABB.Transform(model);
            return default;
        }

        private Pipeline            _gizmoPipeline;
        private Vivid3D.Graphics.PipelineState _halGizmoPipeline = null!;
        private Vivid3D.Graphics.PipelineState? _halNotesPipeline;
        private Format _gizmoPresentFormat = Format.Undefined;
        public static Func<System.Collections.Generic.List<GraphNode>>? GetGizmoRoots;
        /// <summary>Present-thread: fill entity IDs that should receive the editor selection outline.</summary>
        public static Action<System.Collections.Generic.List<int>>? CollectSelectionOutlineEntities;
        /// <summary>Record-thread: composite selection outline into the in-flight command buffer.</summary>
        public static Action<CommandBuffer, Matrix4, Matrix4, int, System.Collections.Generic.List<int>>? RecordSelectionOutlinePass;
        /// <summary>Present-thread (after GPU slot wait): OpenCL axis-guide probes.</summary>
        public static Action? CaptureEditorOverlayProbes;

        private readonly System.Collections.Generic.List<int>?[] _outlineEntitySnapshots = { null, null };

        public readonly struct GizmoDrawSnapshot
        {
            public readonly Mesh Mesh;
            public readonly Matrix4 World;
            public GizmoDrawSnapshot(Mesh mesh, Matrix4 world)
            {
                Mesh = mesh;
                World = world;
            }
        }

        private readonly List<GizmoDrawSnapshot>?[] _gizmoDrawSnapshots = { null, null };

        /// <summary>
        /// Optional fallback scene graph for particle mesh collision when
        /// <see cref="CurrentScene.Graph"/> is unset (editor play).
        /// </summary>
        public static Func<GameGraph?>? GetParticleCollisionGraph;

        // VRS Generation Compute Pass
        private Pipeline            _vrsPipeline;
        private PipelineLayout      _vrsPipelineLayout;
        private Vivid3D.Graphics.PipelineState _halVrsPipeline = null!;
        private DescriptorSetLayout _vrsDescriptorSetLayout;
        private DescriptorSet[]     _vrsDescriptorSets = new DescriptorSet[2];

        private const int MAX_GLOBAL_VERTICES = 10000000;
        private const int MAX_GLOBAL_INDICES = 30000000;
        /// <summary>Start tiny; <see cref="EnsureGlobalMeshCapacity"/> doubles toward MAX_*.</summary>
        private const int MINIMAL_GLOBAL_VERTICES = 65536;
        private const int MINIMAL_GLOBAL_INDICES = 196608;
        /// <summary>Max light indices reserved per cluster in the clustered cull SSBO / shader.</summary>
        private const int ClusterMaxLightsPerCluster = 32;

        private int _maxGlobalVertices;
        private int _maxGlobalIndices;
        private readonly bool _minimalToolPreview;
        private readonly bool _enableParticles;

        /// <summary>VSM is SceneView-only; tool previews always use traditional shadow maps.</summary>
        private bool UseVirtualShadowMaps => !_minimalToolPreview && GameRenderer.EnableVirtualShadowMaps;
        private int _globalVertexCount = 0;
        private int _globalIndexCount = 0;

        public struct PushConstants
        {
            public int LightCount;
            public int HasLightmap;
            private float _pad1, _pad2;
            public Vector3 CamPos;
            private float _pad3;
            public Matrix4 Model;
            public Matrix4 View;
            public Matrix4 Proj;
        }
        [StructLayout(LayoutKind.Sequential)]
        public struct ResolvePushConstants
        {
            public Vector2 uScreenSize;
            public Vector2 uJitter;
            public uint uTargetMaterialIndex;
            public uint uVisSampleScale;
            public uint uEnableTileSkip;
            public uint uMsaaSamples; // Scene MSAA sample count (1 when Off); GLSL push block is 32 bytes in SPIR-V
        }

        public struct SkyboxPushConstants
        {
            public Matrix4 Projection;
            public Matrix4 View;
            public Vector2 Resolution;
            public int FroxelGridZ;
            /// <summary>0 = cubemap, 1 = solid color, 2 = PBR sky.</summary>
            public int EnvironmentMode;
            public Vector3 EnvironmentColor;
            public float EnvironmentColorPad;
            public Vector3 SunDir;
            public float SunDiscIntensity;
            public Vector3 MoonDir;
            public float MoonDiscIntensity;
            public Vector3 MoonTint;
            public float MoonPhase;
            public float NightFactor;
            public float StarSeed;
            /// <summary>1 = no scene MSAA; otherwise sample count for depth-MS sky coverage.</summary>
            public float MsaaSamples;
            public float Pad1;
            public float NearPlane;
            public float FarPlane;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct ResolveData
        {
            public Matrix4 uView;
            public Matrix4 uProjection;
            public Matrix4 uInverseProjection;
            public Matrix4 uPrevViewProj;
        }

        /// <summary>
        /// Holds all Vulkan objects associated with one custom UserMaterial resolve pass.
        /// One of these is cached per unique shader SPV path.
        /// </summary>
        private class CustomResolvePipelineData
        {
            public Pipeline Pipeline;
            public PipelineLayout PipelineLayout;
            public Vivid3D.Graphics.PipelineState HalPipeline = null!;
            public DescriptorSetLayout DescriptorSetLayout;
            public DescriptorSet[] DescriptorSets = new DescriptorSet[2];
            public Vivid3D.Graphics.GPUBuffer?[] UniformBuffers = new Vivid3D.Graphics.GPUBuffer?[2];
            public bool HasUniforms;
            // Further descriptor sets / uniform buffers for the 2nd, 3rd... draw that uses this pipeline in one frame (see GetDrawSet).
            public System.Collections.Generic.List<DescriptorSet>[] ExtraSets = { new(), new() };
            public System.Collections.Generic.List<Vivid3D.Graphics.GPUBuffer?>[] ExtraBuffers = { new(), new() };
        }

        // Draws made with each forward-alpha pipeline so far this frame (reset by the render functions).
        private readonly System.Collections.Generic.Dictionary<CustomResolvePipelineData, int> _forwardAlphaDrawCounts = new();

        /// <summary>
        /// The descriptor set and uniform buffer for the drawIdx-th draw with a pipeline in one frame.
        /// Every entity has its own material values, so each draw needs its own: writing a later entity's values into the
        /// one shared set / buffer changed what earlier recorded draws read (wrong values, and a command buffer made invalid
        /// by a descriptor set updated after it was bound). The first draw uses the pipeline's own set; extra ones are created
        /// on demand and kept.
        /// </summary>
        private unsafe (DescriptorSet Set, Vivid3D.Graphics.GPUBuffer? Buffer) GetDrawSet(CustomResolvePipelineData d, int frameIdx, int drawIdx)
        {
            if (drawIdx <= 0 || d.DescriptorSetLayout.Handle == 0)
                return (d.DescriptorSets[frameIdx], d.UniformBuffers[frameIdx]);
            var sets = d.ExtraSets[frameIdx];
            var bufs = d.ExtraBuffers[frameIdx];
            while (sets.Count < drawIdx)
            {
                var layout = d.DescriptorSetLayout;
                var allocInfo = new DescriptorSetAllocateInfo
                {
                    SType = StructureType.DescriptorSetAllocateInfo,
                    DescriptorPool = _descriptorPool,
                    DescriptorSetCount = 1,
                    PSetLayouts = &layout
                };
                DescriptorSet ds;
                if (_vk.AllocateDescriptorSets(_device, &allocInfo, &ds) != Result.Success)
                    return (d.DescriptorSets[frameIdx], d.UniformBuffers[frameIdx]);   // pool full: share (old behaviour)
                sets.Add(ds);
                bufs.Add(d.HasUniforms
                    ? CreateBuffer(1024, BufferUsageFlags.UniformBufferBit, MemoryPropertyFlags.DeviceLocalBit | MemoryPropertyFlags.HostVisibleBit)
                    : null);
            }
            return (sets[drawIdx - 1], bufs[drawIdx - 1]);
        }

        private void EnsureSkyboxSpvs()
        {
            string src = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "skybox.frag");
            string lean = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "skybox.frag.spv");
            string vol = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "skybox_vol.frag.spv");
            if (!File.Exists(src))
                return;

            long srcTicks = File.GetLastWriteTimeUtc(src).Ticks;
            // Includes (rt_light / volumetric_common / atmosphere) — treat any newer .glsl as dirty.
            string? dir = Path.GetDirectoryName(src);
            if (!string.IsNullOrEmpty(dir))
            {
                foreach (string inc in Directory.GetFiles(dir, "*.glsl"))
                {
                    long t = File.GetLastWriteTimeUtc(inc).Ticks;
                    if (t > srcTicks) srcTicks = t;
                }
            }

            bool needLean = !File.Exists(lean) || File.GetLastWriteTimeUtc(lean).Ticks < srcTicks;
            bool needVol = !File.Exists(vol) || File.GetLastWriteTimeUtc(vol).Ticks < srcTicks;
            if (needLean)
            {
                if (!VulkanShaderCompiler.CompileShader(src, lean, out string errLean))
                    throw new InvalidOperationException($"skybox.frag: {errLean}");
            }
            if (needVol)
            {
                if (!VulkanShaderCompiler.CompileShader(src, vol, out string errVol, null, "VOLUMETRIC_SKYBOX=1"))
                    throw new InvalidOperationException($"skybox_vol: {errVol}");
            }
        }

        private Vivid3D.Graphics.PipelineState ActiveSkyboxHalPipeline =>
            _volumetricFogActiveThisFrame && GameRenderer.EnableVolumetricFog && _halSkyboxPipelineVol != null
                ? _halSkyboxPipelineVol
                : _halSkyboxPipeline;

        private void InitSkyboxPipeline()
        {
            // Descriptor Set Layout for Skybox (Set 0): cube, froxel, transmittance, multi-scatter,
            // depth1x, depthMS, linearDepth (coverage — must not use nonlinear depth).
            var bindings = stackalloc DescriptorSetLayoutBinding[7];
            bindings[0] = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
            bindings[1] = new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
            bindings[2] = new DescriptorSetLayoutBinding { Binding = 2, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
            bindings[3] = new DescriptorSetLayoutBinding { Binding = 3, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
            bindings[4] = new DescriptorSetLayoutBinding { Binding = 4, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
            bindings[5] = new DescriptorSetLayoutBinding { Binding = 5, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
            bindings[6] = new DescriptorSetLayoutBinding { Binding = 6, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
            var layoutInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 7, PBindings = bindings };
            _vk.CreateDescriptorSetLayout(_device, &layoutInfo, null, out _skyboxDescriptorLayout);

            var pushRange = new PushConstantRange { StageFlags = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, Offset = 0, Size = (uint)sizeof(SkyboxPushConstants) };
            var layout = _skyboxDescriptorLayout;
            var pipelineLayoutInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &layout, PushConstantRangeCount = 1, PPushConstantRanges = &pushRange };
            _vk.CreatePipelineLayout(_device, &pipelineLayoutInfo, null, out _skyboxLayout);

            var layouts = stackalloc DescriptorSetLayout[2] { _skyboxDescriptorLayout, _skyboxDescriptorLayout };
            var allocInfo = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _descriptorPool, DescriptorSetCount = 2, PSetLayouts = layouts };
            fixed (DescriptorSet* sets = _skyboxDescriptorSets)
            {
                _vk.AllocateDescriptorSets(_device, &allocInfo, sets);
            }

            EnsureSkyboxSpvs();
            var vertCode = VulkanShaderCompiler.LoadShaderBytes("skybox.vert.spv");
            var fragCode = VulkanShaderCompiler.LoadShaderBytes("skybox.frag.spv");
            var skyPush = new[] { new Vivid3D.Graphics.PushConstantRangeDesc { Stages = Vivid3D.Graphics.ShaderStage.Vertex | Vivid3D.Graphics.ShaderStage.Fragment, Offset = 0, Size = (uint)sizeof(SkyboxPushConstants) } };
            var skyLayouts = new[] { _skyboxDescriptorLayout };
            _halSkyboxPipeline = CreateGraphicsPipeline(vertCode, fragCode, skyLayouts, 1, false, false,
                skyPush, writeAlpha: true, additiveBlend: false, hasDepthAttachment: false,
                colorBlends: new[] { Vivid3D.Graphics.BlendState.Alpha });
            _skyboxPipeline = ((PipelineStateVK)_halSkyboxPipeline).VkPipeline;

            string volPath = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "skybox_vol.frag.spv");
            if (File.Exists(volPath))
            {
                var fragVol = VulkanShaderCompiler.LoadShaderBytes("skybox_vol.frag.spv");
                _halSkyboxPipelineVol = CreateGraphicsPipeline(vertCode, fragVol, skyLayouts, 1, false, false,
                    skyPush, writeAlpha: true, additiveBlend: false, hasDepthAttachment: false,
                    colorBlends: new[] { Vivid3D.Graphics.BlendState.Alpha });
                _skyboxPipelineVol = ((PipelineStateVK)_halSkyboxPipelineVol).VkPipeline;
            }

            string leanPath = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "skybox.frag.spv");
            _skyboxFragSpvMtime = File.Exists(leanPath) ? File.GetLastWriteTimeUtc(leanPath).Ticks : 0;
            _skyboxVolFragSpvMtime = File.Exists(volPath) ? File.GetLastWriteTimeUtc(volPath).Ticks : 0;
        }

        private void InitGridPipeline()
        {
            var pushRange = new PushConstantRange
            {
                StageFlags = ShaderStageFlags.VertexBit,
                Offset = 0,
                Size = 64
            };

            var pipelineLayoutInfo = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 0,
                PSetLayouts = null,
                PushConstantRangeCount = 1,
                PPushConstantRanges = &pushRange
            };

            _vk.CreatePipelineLayout(_device, &pipelineLayoutInfo, null, out _gridLayout);

            var vertCode = VulkanShaderCompiler.LoadShaderBytes("grid.vert.spv");
            var fragCode = VulkanShaderCompiler.LoadShaderBytes("grid.frag.spv");

            var vertModule = CreateShaderModule(vertCode);
            var fragModule = CreateShaderModule(fragCode);

            var entryPoint = SilkMarshal.StringToPtr("main");
            var shaderStages = stackalloc PipelineShaderStageCreateInfo[2];
            shaderStages[0] = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = ShaderStageFlags.VertexBit,
                Module = vertModule,
                PName = (byte*)entryPoint
            };
            shaderStages[1] = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = ShaderStageFlags.FragmentBit,
                Module = fragModule,
                PName = (byte*)entryPoint
            };

            var bindingDesc = new VertexInputBindingDescription
            {
                Binding = 0,
                Stride = 64,
                InputRate = VertexInputRate.Vertex
            };

            var attributeDescs = stackalloc VertexInputAttributeDescription[2];
            attributeDescs[0] = new VertexInputAttributeDescription { Binding = 0, Location = 0, Format = Format.R32G32B32Sfloat, Offset = 0 };
            attributeDescs[1] = new VertexInputAttributeDescription { Binding = 0, Location = 4, Format = Format.R8G8B8A8Unorm, Offset = 28 };

            var vertexInputInfo = new PipelineVertexInputStateCreateInfo
            {
                SType = StructureType.PipelineVertexInputStateCreateInfo,
                VertexBindingDescriptionCount = 1,
                PVertexBindingDescriptions = &bindingDesc,
                VertexAttributeDescriptionCount = 2,
                PVertexAttributeDescriptions = attributeDescs
            };

            var inputAssembly = new PipelineInputAssemblyStateCreateInfo
            {
                SType = StructureType.PipelineInputAssemblyStateCreateInfo,
                Topology = PrimitiveTopology.TriangleList,
                PrimitiveRestartEnable = false
            };

            var viewportState = new PipelineViewportStateCreateInfo
            {
                SType = StructureType.PipelineViewportStateCreateInfo,
                ViewportCount = 1,
                ScissorCount = 1
            };

            var rasterizer = new PipelineRasterizationStateCreateInfo
            {
                SType = StructureType.PipelineRasterizationStateCreateInfo,
                DepthClampEnable = false,
                RasterizerDiscardEnable = false,
                PolygonMode = PolygonMode.Fill,
                LineWidth = 1.0f,
                CullMode = CullModeFlags.None,
                FrontFace = FrontFace.CounterClockwise
            };

            var multisampling = new PipelineMultisampleStateCreateInfo
            {
                SType = StructureType.PipelineMultisampleStateCreateInfo,
                RasterizationSamples = SampleCountFlags.Count1Bit
            };

            var depthStencil = new PipelineDepthStencilStateCreateInfo
            {
                SType = StructureType.PipelineDepthStencilStateCreateInfo,
                DepthTestEnable = true,
                DepthWriteEnable = false,
                DepthCompareOp = CompareOp.LessOrEqual
            };

            var colorBlendAttachments = stackalloc PipelineColorBlendAttachmentState[2];
            colorBlendAttachments[0] = new PipelineColorBlendAttachmentState
            {
                ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit,
                BlendEnable = true,
                SrcColorBlendFactor = BlendFactor.SrcAlpha,
                DstColorBlendFactor = BlendFactor.OneMinusSrcAlpha,
                ColorBlendOp = BlendOp.Add,
                SrcAlphaBlendFactor = BlendFactor.One,
                DstAlphaBlendFactor = BlendFactor.Zero,
                AlphaBlendOp = BlendOp.Add
            };
            colorBlendAttachments[1] = new PipelineColorBlendAttachmentState
            {
                ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit,
                BlendEnable = false
            };

            var colorBlending = new PipelineColorBlendStateCreateInfo
            {
                SType = StructureType.PipelineColorBlendStateCreateInfo,
                AttachmentCount = 2,
                PAttachments = colorBlendAttachments
            };

            var dynamicStates = stackalloc DynamicState[2] { DynamicState.Viewport, DynamicState.Scissor };
            var dynamicStateInfo = new PipelineDynamicStateCreateInfo
            {
                SType = StructureType.PipelineDynamicStateCreateInfo,
                DynamicStateCount = 2,
                PDynamicStates = dynamicStates
            };

            var pipelineInfo = new GraphicsPipelineCreateInfo
            {
                SType = StructureType.GraphicsPipelineCreateInfo,
                StageCount = 2,
                PStages = shaderStages,
                PVertexInputState = &vertexInputInfo,
                PInputAssemblyState = &inputAssembly,
                PViewportState = &viewportState,
                PRasterizationState = &rasterizer,
                PMultisampleState = &multisampling,
                PDepthStencilState = &depthStencil,
                PColorBlendState = &colorBlending,
                PDynamicState = &dynamicStateInfo,
                Layout = _gridLayout,
                RenderPass = default,
                Subpass = 0
            };

            var formats = stackalloc Format[2] { Format.R16G16B16A16Sfloat, Format.R32Sfloat };
            var pipelineRenderingInfo = new PipelineRenderingCreateInfo
            {
                SType = StructureType.PipelineRenderingCreateInfo,
                ColorAttachmentCount = 2,
                PColorAttachmentFormats = formats,
                DepthAttachmentFormat = Format.D32Sfloat
            };
            pipelineInfo.PNext = &pipelineRenderingInfo;

            var gridVertexLayout = new Vivid3D.Graphics.VertexLayout
            {
                Bindings = new[] { new Vivid3D.Graphics.VertexBindingDesc { Binding = 0, Stride = 64, PerInstance = false } },
                Attributes = new[]
                {
                    new Vivid3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 0, Format = Vivid3D.Graphics.GPUFormat.R32G32B32Sfloat, Offset = 0 },
                    new Vivid3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 4, Format = Vivid3D.Graphics.GPUFormat.R8G8B8A8Unorm, Offset = 28 }
                }
            };
            var gridFormats = new[] { Vivid3D.Graphics.GPUFormat.R16G16B16A16Sfloat, Vivid3D.Graphics.GPUFormat.R32Sfloat };
            var gridBlends = new[] { Vivid3D.Graphics.BlendState.Alpha, Vivid3D.Graphics.BlendState.Opaque };
            _halGridPipeline = CreateGraphicsPipeline(vertCode, fragCode, Array.Empty<DescriptorSetLayout>(), 2, true, false,
                new[] { new Vivid3D.Graphics.PushConstantRangeDesc { Stages = Vivid3D.Graphics.ShaderStage.Vertex, Offset = 0, Size = 64 } },
                vertexLayout: gridVertexLayout, cull: Vivid3D.Graphics.CullMode.None, colorFormats: gridFormats, colorBlends: gridBlends);
            _gridPipeline = ((PipelineStateVK)_halGridPipeline).VkPipeline;

            var editVertCode = VulkanShaderCompiler.LoadShaderBytes("overlay_edit.vert.spv");
            var editPush = new[] { new Vivid3D.Graphics.PushConstantRangeDesc { Stages = Vivid3D.Graphics.ShaderStage.Vertex, Offset = 0, Size = 64 } };
            _halMeshEditWirePipeline = CreateGraphicsPipeline(editVertCode, fragCode, Array.Empty<DescriptorSetLayout>(), 2, true, false,
                editPush, vertexLayout: gridVertexLayout, cull: Vivid3D.Graphics.CullMode.None,
                polygonMode: Vivid3D.Graphics.PolygonMode.Line, colorFormats: gridFormats, colorBlends: gridBlends,
                depthCompare: Vivid3D.Graphics.CompareOp.LessOrEqual,
                depthBiasEnable: true, depthBiasConstant: -0.5f, depthBiasSlope: 0f);
            _halMeshEditLinePipeline = CreateGraphicsPipeline(editVertCode, fragCode, Array.Empty<DescriptorSetLayout>(), 2, true, false,
                editPush, vertexLayout: gridVertexLayout, cull: Vivid3D.Graphics.CullMode.None,
                colorFormats: gridFormats, colorBlends: gridBlends,
                depthCompare: Vivid3D.Graphics.CompareOp.LessOrEqual,
                hasDepthAttachment: true,
                topology: Vivid3D.Graphics.PrimitiveTopology.LineList,
                depthBiasEnable: true, depthBiasConstant: -0.5f, depthBiasSlope: 0f);
            _halMeshEditPointPipeline = CreateGraphicsPipeline(editVertCode, fragCode, Array.Empty<DescriptorSetLayout>(), 2, true, false,
                editPush, vertexLayout: gridVertexLayout, cull: Vivid3D.Graphics.CullMode.None,
                colorFormats: gridFormats, colorBlends: gridBlends,
                depthCompare: Vivid3D.Graphics.CompareOp.LessOrEqual,
                hasDepthAttachment: true,
                topology: Vivid3D.Graphics.PrimitiveTopology.PointList,
                depthBiasEnable: true, depthBiasConstant: -0.5f, depthBiasSlope: 0f);
            _halMeshEditSolidPipeline = CreateGraphicsPipeline(editVertCode, fragCode, Array.Empty<DescriptorSetLayout>(), 2, true, false,
                editPush, vertexLayout: gridVertexLayout, cull: Vivid3D.Graphics.CullMode.None,
                colorFormats: gridFormats, colorBlends: gridBlends,
                depthCompare: Vivid3D.Graphics.CompareOp.LessOrEqual,
                hasDepthAttachment: true,
                depthBiasEnable: true, depthBiasConstant: -0.5f, depthBiasSlope: 0f);

            // Create gizmo pipeline: after tonemap on the SceneView present target (SDR or HDR).
            var gizmoVertCode = VulkanShaderCompiler.LoadShaderBytes("gizmo.vert.spv");
            var gizmoFragCode = VulkanShaderCompiler.LoadShaderBytes("gizmo.frag.spv");
            Format gizmoFmt = HdrDisplay.PresentColorFormat;
            var gizmoFormats = new[] { VulkanConversions.FromVk(gizmoFmt) };
            var gizmoBlends = new[] { Vivid3D.Graphics.BlendState.Alpha };
            // Depth test off: editor gizmos must draw on top of scene geometry.
            _halGizmoPipeline = CreateGraphicsPipeline(gizmoVertCode, gizmoFragCode, Array.Empty<DescriptorSetLayout>(), 1, false, false,
                new[] { new Vivid3D.Graphics.PushConstantRangeDesc { Stages = Vivid3D.Graphics.ShaderStage.Vertex, Offset = 0, Size = 64 } },
                vertexLayout: gridVertexLayout, cull: Vivid3D.Graphics.CullMode.None,
                colorFormat: gizmoFmt, colorFormats: gizmoFormats, colorBlends: gizmoBlends,
                hasDepthAttachment: true, additiveBlend: false);
            _gizmoPipeline = ((PipelineStateVK)_halGizmoPipeline).VkPipeline;
            _gizmoPresentFormat = gizmoFmt;
            _halNotesPipeline = CreateGraphicsPipeline(gizmoVertCode, gizmoFragCode, Array.Empty<DescriptorSetLayout>(), 1, true, true,
                new[] { new Vivid3D.Graphics.PushConstantRangeDesc { Stages = Vivid3D.Graphics.ShaderStage.Vertex, Offset = 0, Size = 64 } },
                vertexLayout: gridVertexLayout, cull: Vivid3D.Graphics.CullMode.None,
                colorFormat: gizmoFmt, colorFormats: gizmoFormats, colorBlends: new[] { Vivid3D.Graphics.BlendState.Opaque },
                depthCompare: Vivid3D.Graphics.CompareOp.Less,
                hasDepthAttachment: true, additiveBlend: false);

            _vk.DestroyShaderModule(_device, vertModule, null);
            _vk.DestroyShaderModule(_device, fragModule, null);
            SilkMarshal.Free((IntPtr)entryPoint);
        }

        private void RenderGrid(CommandBuffer cmd, Matrix4 proj, Matrix4 view)
        {
            if (OverlayMsaaReady)
            {
                RenderGridMsaa(cmd, proj, view);
                return;
            }

            var gridMesh = GetGridMesh?.Invoke();
            var collisionMesh = GetCollisionBoxOverlayMesh?.Invoke();
            if (gridMesh == null
                && (collisionMesh == null || collisionMesh.IndexCount <= 0)
                && !AnyMeshEditOverlay())
                return;

            // Skybox leaves MainDepth in ShaderReadOnlyOptimal (sampled coverage). Grid depth-tests
            // as a read-only attachment — must be DepthStencilReadOnlyOptimal (same as RenderGizmo).
            TransitionTrackedLayout(cmd, _rt.MainDepthImage, Format.D32Sfloat, ref _mainDepthLayout,
                ImageLayout.DepthStencilReadOnlyOptimal, ImageAspectFlags.DepthBit);

            var colorAttachments = stackalloc RenderingAttachmentInfo[2];
            colorAttachments[0] = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = HalImageView(GBuffer.ColorView),
                ImageLayout = ImageLayout.General,
                LoadOp = AttachmentLoadOp.Load,
                StoreOp = AttachmentStoreOp.Store
            };
            colorAttachments[1] = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = HalImageView(GBuffer.LinearDepthView),
                ImageLayout = ImageLayout.General,
                LoadOp = AttachmentLoadOp.Load,
                StoreOp = AttachmentStoreOp.Store
            };

            var depthAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = HalImageView(GBuffer.DepthView),
                ImageLayout = ImageLayout.DepthStencilReadOnlyOptimal,
                LoadOp = AttachmentLoadOp.Load,
                StoreOp = AttachmentStoreOp.Store
            };

            var renderingInfo = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight)),
                LayerCount = 1,
                ColorAttachmentCount = 2,
                PColorAttachments = colorAttachments,
                PDepthAttachment = &depthAttachment
            };

            BeginHalRendering(cmd, &renderingInfo);
            Hal(cmd).BindPipeline(_halGridPipeline);

            var viewport = new Viewport(0, (float)_rt.RenderHeight, (float)_rt.RenderWidth, -(float)_rt.RenderHeight, 0, 1);
            SetViewport(cmd, in viewport);
            var scissor = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight));
            SetScissor(cmd, in scissor);

            var mvp = view * proj;
            Hal(cmd).PushConstants(Vivid3D.Graphics.ShaderStage.Vertex, 0, 64, &mvp);

            DrawCachedUnlitMesh(cmd, gridMesh);
            // Same depth-tested grid pass — floors/meshes occlude collision wires (HDR, pre-tonemap).
            DrawCachedUnlitMesh(cmd, collisionMesh);
            DrawMeshEditOverlays(cmd, in mvp);

            Hal(cmd).EndRendering();
        }

        private static bool OverlayHasGeometry(Mesh? mesh) => mesh != null && mesh.IndexCount > 0;

        private static bool AnyMeshEditOverlay()
            => OverlayHasGeometry(GetMeshEditOverlayWireMesh?.Invoke())
            || OverlayHasGeometry(GetMeshEditOverlayPointMesh?.Invoke())
            || OverlayHasGeometry(GetMeshEditOverlaySelectLineMesh?.Invoke())
            || OverlayHasGeometry(GetMeshEditOverlaySelectPointMesh?.Invoke())
            || OverlayHasGeometry(GetMeshEditOverlaySelectSolidMesh?.Invoke());

        private void UpsertMeshEditOverlays()
        {
            UpsertOverlayMesh(GetMeshEditOverlayWireMesh?.Invoke());
            UpsertOverlayMesh(GetMeshEditOverlayPointMesh?.Invoke());
            UpsertOverlayMesh(GetMeshEditOverlaySelectLineMesh?.Invoke());
            UpsertOverlayMesh(GetMeshEditOverlaySelectPointMesh?.Invoke());
            UpsertOverlayMesh(GetMeshEditOverlaySelectSolidMesh?.Invoke());
        }

        private void UpsertOverlayMesh(Mesh? mesh)
        {
            if (mesh != null)
                _rt.UpsertImportedMesh(mesh);
        }

        private void DrawMeshEditOverlays(CommandBuffer cmd, in Matrix4 mvp)
        {
            DrawMeshEditPart(cmd, _halMeshEditWirePipeline, GetMeshEditOverlayWireMesh?.Invoke(), mvp);
            DrawMeshEditPart(cmd, _halMeshEditPointPipeline, GetMeshEditOverlayPointMesh?.Invoke(), mvp);
            DrawMeshEditPart(cmd, _halMeshEditSolidPipeline, GetMeshEditOverlaySelectSolidMesh?.Invoke(), mvp);
            DrawMeshEditPart(cmd, _halMeshEditLinePipeline, GetMeshEditOverlaySelectLineMesh?.Invoke(), mvp);
            DrawMeshEditPart(cmd, _halMeshEditPointPipeline, GetMeshEditOverlaySelectPointMesh?.Invoke(), mvp);
        }

        private void DrawMeshEditPart(CommandBuffer cmd, Vivid3D.Graphics.PipelineState? pipeline, Mesh? mesh, Matrix4 mvp)
        {
            if (pipeline == null || !OverlayHasGeometry(mesh))
                return;
            Hal(cmd).BindPipeline(pipeline);
            Hal(cmd).PushConstants(Vivid3D.Graphics.ShaderStage.Vertex, 0, 64, &mvp);
            DrawCachedUnlitMesh(cmd, mesh);
        }

        private void DrawCachedUnlitMesh(CommandBuffer cmd, Mesh? mesh)
        {
            if (mesh == null || mesh.IndexCount <= 0)
                return;
            if (!_rt.TryGetCachedMesh(mesh, out var res) || res.IndexCount == 0)
                return;

            Hal(cmd).BindVertexBuffer(0, HalBuffer(res.VertexBuffer, Vivid3D.Graphics.GPUBufferUsage.Vertex), 0);
            Hal(cmd).BindIndexBuffer(HalBuffer(res.IndexBuffer, Vivid3D.Graphics.GPUBufferUsage.Index), 0, Vivid3D.Graphics.IndexType.UInt32);
            Hal(cmd).DrawIndexed(res.IndexCount, 1, 0, 0, 0);
        }

        private Matrix4 _gizmoView;
        private Matrix4 _gizmoProj;
        private Matrix4 _outlineView;
        private Matrix4 _outlineProj;
        private bool _gizmoMatricesValid;

        /// <summary>
        /// True when ACES is <em>enabled</em>, any other HDR post is on, or camera DoF is on —
        /// raster then skips its own tonemap so SceneView does not blit pre-PP SDR.
        /// Disabled ACES on the stack must <em>not</em> defer (that forced an idle PP CB every frame).
        /// </summary>
        private static bool ShouldDeferToneMapToPostProcess()
            => GameRenderer.Current?.NeedsSeparatePostProcessPass == true;

        private void EnsureGizmoPipelineForPresentFormat()
        {
            Format want = HdrDisplay.PresentColorFormat;
            if (_halGizmoPipeline != null && _gizmoPresentFormat == want)
                return;

            try
            {
                _halGizmoPipeline?.Dispose();
                _halNotesPipeline?.Dispose();
            }
            catch { }
            _halGizmoPipeline = null!;
            _halNotesPipeline = null;
            _gizmoPipeline = default;

            try
            {
                var gridVertexLayout = new Vivid3D.Graphics.VertexLayout
                {
                    Bindings = new[] { new Vivid3D.Graphics.VertexBindingDesc { Binding = 0, Stride = 64, PerInstance = false } },
                    Attributes = new[]
                    {
                        new Vivid3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 0, Format = Vivid3D.Graphics.GPUFormat.R32G32B32Sfloat, Offset = 0 },
                        new Vivid3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 4, Format = Vivid3D.Graphics.GPUFormat.R8G8B8A8Unorm, Offset = 28 }
                    }
                };
                var gizmoVertCode = VulkanShaderCompiler.LoadShaderBytes("gizmo.vert.spv");
                var gizmoFragCode = VulkanShaderCompiler.LoadShaderBytes("gizmo.frag.spv");
                var gizmoFormats = new[] { VulkanConversions.FromVk(want) };
                var gizmoBlends = new[] { Vivid3D.Graphics.BlendState.Alpha };
                // Depth test off: editor gizmos must draw on top of scene geometry.
                _halGizmoPipeline = CreateGraphicsPipeline(gizmoVertCode, gizmoFragCode, Array.Empty<DescriptorSetLayout>(), 1, false, false,
                    new[] { new Vivid3D.Graphics.PushConstantRangeDesc { Stages = Vivid3D.Graphics.ShaderStage.Vertex, Offset = 0, Size = 64 } },
                    vertexLayout: gridVertexLayout, cull: Vivid3D.Graphics.CullMode.None,
                    colorFormat: want, colorFormats: gizmoFormats, colorBlends: gizmoBlends,
                    hasDepthAttachment: true, additiveBlend: false);
                _gizmoPipeline = ((PipelineStateVK)_halGizmoPipeline).VkPipeline;
                _gizmoPresentFormat = want;
                _halNotesPipeline = CreateGraphicsPipeline(gizmoVertCode, gizmoFragCode, Array.Empty<DescriptorSetLayout>(), 1, true, true,
                    new[] { new Vivid3D.Graphics.PushConstantRangeDesc { Stages = Vivid3D.Graphics.ShaderStage.Vertex, Offset = 0, Size = 64 } },
                    vertexLayout: gridVertexLayout, cull: Vivid3D.Graphics.CullMode.None,
                    colorFormat: want, colorFormats: gizmoFormats, colorBlends: new[] { Vivid3D.Graphics.BlendState.Opaque },
                    depthCompare: Vivid3D.Graphics.CompareOp.Less,
                    hasDepthAttachment: true, additiveBlend: false);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[VulkanRaster] Gizmo pipeline recreate failed: {ex.Message}");
            }
        }

        private void RenderGizmo(CommandBuffer cmd, Matrix4 proj, Matrix4 view)
        {
            if (OverlayMsaaReady)
            {
                RenderGizmoMsaa(cmd, proj, view);
                return;
            }

            EnsureGizmoPipelineForPresentFormat();
            if (_halGizmoPipeline == null || _rt.MainSdrColorView.Handle == 0) return;

            List<GizmoDrawSnapshot>? draws = null;
            if ((uint)_frameIndex < (uint)_gizmoDrawSnapshots.Length)
                draws = _gizmoDrawSnapshots[_frameIndex];
            if (draws == null || draws.Count == 0)
                return;

            _gizmoView = view;
            _gizmoProj = proj;
            _gizmoMatricesValid = true;

            // After ACES into the SDR presentation target (not HDR scene color).
            TransitionTrackedLayout(cmd, _rt.MainDepthImage, Format.D32Sfloat, ref _mainDepthLayout,
                ImageLayout.DepthStencilReadOnlyOptimal, ImageAspectFlags.DepthBit);

            var colorAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = _rt.MainSdrColorView,
                ImageLayout = ImageLayout.General,
                LoadOp = AttachmentLoadOp.Load,
                StoreOp = AttachmentStoreOp.Store
            };
            var depthAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = HalImageView(GBuffer.DepthView),
                ImageLayout = ImageLayout.DepthStencilReadOnlyOptimal,
                LoadOp = AttachmentLoadOp.Load,
                StoreOp = AttachmentStoreOp.Store
            };

            var renderingInfo = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight)),
                LayerCount = 1,
                ColorAttachmentCount = 1,
                PColorAttachments = &colorAttachment,
                PDepthAttachment = &depthAttachment
            };

            BeginHalRendering(cmd, &renderingInfo);
            Hal(cmd).BindPipeline(_halGizmoPipeline);

            // Same Y-flip as HDR mesh/skybox so MVP matches scene orientation in the buffer.
            var viewport = new Viewport(0, (float)_rt.RenderHeight, (float)_rt.RenderWidth, -(float)_rt.RenderHeight, 0, 1);
            SetViewport(cmd, in viewport);
            var scissor = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight));
            SetScissor(cmd, in scissor);

            for (int i = 0; i < draws.Count; i++)
            {
                var draw = draws[i];
                if (draw.Mesh == null) continue;

                var mvp = draw.World * view * proj;
                Hal(cmd).PushConstants(Vivid3D.Graphics.ShaderStage.Vertex, 0, 64, &mvp);

                if (!_rt.TryGetCachedMesh(draw.Mesh, out var res)) continue;

                Hal(cmd).BindVertexBuffer(0, HalBuffer(res.VertexBuffer, Vivid3D.Graphics.GPUBufferUsage.Vertex), 0);
                Hal(cmd).BindIndexBuffer(HalBuffer(res.IndexBuffer, Vivid3D.Graphics.GPUBufferUsage.Index), 0, Vivid3D.Graphics.IndexType.UInt32);
                Hal(cmd).DrawIndexed(res.IndexCount, 1, 0, 0, 0);
            }

            Hal(cmd).EndRendering();
        }

        /// <summary>
        /// Scene-draw notes on SDR after tonemap so they never enter SSR / puddle reflections.
        /// Depth-tested opaque overlay; depth write keeps overlapping stroke triangles stable.
        /// </summary>
        private void RenderSceneNotes(CommandBuffer cmd, Matrix4 proj, Matrix4 view)
        {
            RenderUnlitDepthOverlayMesh(cmd, proj, view, GetSceneNotesMesh?.Invoke());
        }

        private void RenderUnlitDepthOverlayMesh(CommandBuffer cmd, Matrix4 proj, Matrix4 view, Mesh? mesh)
        {
            EnsureGizmoPipelineForPresentFormat();
            if (_halNotesPipeline == null || _rt.MainSdrColorView.Handle == 0)
                return;
            if (mesh == null || mesh.IndexCount <= 0)
                return;
            if (!_rt.TryGetCachedMesh(mesh, out var res) || res.IndexCount == 0)
                return;

            TransitionTrackedLayout(cmd, _rt.MainDepthImage, Format.D32Sfloat, ref _mainDepthLayout,
                ImageLayout.DepthStencilAttachmentOptimal, ImageAspectFlags.DepthBit);

            var colorAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = _rt.MainSdrColorView,
                ImageLayout = ImageLayout.General,
                LoadOp = AttachmentLoadOp.Load,
                StoreOp = AttachmentStoreOp.Store
            };
            var depthAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = HalImageView(GBuffer.DepthView),
                ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
                LoadOp = AttachmentLoadOp.Load,
                StoreOp = AttachmentStoreOp.Store
            };

            var renderingInfo = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight)),
                LayerCount = 1,
                ColorAttachmentCount = 1,
                PColorAttachments = &colorAttachment,
                PDepthAttachment = &depthAttachment
            };

            BeginHalRendering(cmd, &renderingInfo);
            Hal(cmd).BindPipeline(_halNotesPipeline);

            var viewport = new Viewport(0, (float)_rt.RenderHeight, (float)_rt.RenderWidth, -(float)_rt.RenderHeight, 0, 1);
            SetViewport(cmd, in viewport);
            var scissor = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight));
            SetScissor(cmd, in scissor);

            var mvp = view * proj;
            Hal(cmd).PushConstants(Vivid3D.Graphics.ShaderStage.Vertex, 0, 64, &mvp);
            Hal(cmd).BindVertexBuffer(0, HalBuffer(res.VertexBuffer, Vivid3D.Graphics.GPUBufferUsage.Vertex), 0);
            Hal(cmd).BindIndexBuffer(HalBuffer(res.IndexBuffer, Vivid3D.Graphics.GPUBufferUsage.Index), 0, Vivid3D.Graphics.IndexType.UInt32);
            Hal(cmd).DrawIndexed(res.IndexCount, 1, 0, 0, 0);
            Hal(cmd).EndRendering();
        }

        /// <summary>
        /// Copy gizmo mesh + world matrix on the present thread. RenderGizmo on the
        /// overlapped record thread must not read live GraphNode.WorldMatrix — gizmo
        /// drags write those every mouse sample (0xC0000409).
        /// </summary>
        public void CaptureGizmoDrawsForFrame(int frameIdx)
        {
            if ((uint)frameIdx >= (uint)_gizmoDrawSnapshots.Length)
                return;

            var list = _gizmoDrawSnapshots[frameIdx] ?? new List<GizmoDrawSnapshot>(16);
            list.Clear();

            var roots = GetGizmoRoots?.Invoke();
            if (roots != null && roots.Count > 0)
            {
                // SyncVisual only writes Local*; bake WorldMatrix here so a selection change
                // without scene-root motion still snapshots the gizmo at the new pivot.
                for (int i = 0; i < roots.Count; i++)
                    roots[i]?.UpdateWorldTransform(Matrix4.Identity);

                for (int i = 0; i < roots.Count; i++)
                    CaptureGizmoDrawsRecursive(roots[i], list);
            }

            // Tool previews (SkipRaytracePass) skip PrewarmEditorDrawMeshes — without this,
            // RenderGizmo's TryGetCachedMesh misses and Translate/Rotate never appear.
            for (int i = 0; i < list.Count; i++)
            {
                Mesh? mesh = list[i].Mesh;
                if (mesh != null)
                    _rt.UpsertImportedMesh(mesh);
            }

            _gizmoDrawSnapshots[frameIdx] = list;

            var outlineIds = _outlineEntitySnapshots[frameIdx] ?? new List<int>(16);
            outlineIds.Clear();
            if (GameRenderer.Current is GameRenderer { SkipRaytracePass: false })
            {
                // Edit: selection outline. Play: Carryable/Pickupable hover outline.
                CollectSelectionOutlineEntities?.Invoke(outlineIds);
                if (ProjectInfo.CurrentRunMode != RunMode.Playing)
                    CaptureEditorOverlayProbes?.Invoke();
            }
            _outlineEntitySnapshots[frameIdx] = outlineIds;

            // Freeze collision wires after Bake/gizmo transforms; upsert GPU verts on this thread.
            CaptureCollisionBoxOverlay?.Invoke();
            var collisionMesh = GetCollisionBoxOverlayMesh?.Invoke();
            if (collisionMesh != null)
                _rt.UpsertImportedMesh(collisionMesh);

            CaptureMeshEditOverlay?.Invoke();
            UpsertMeshEditOverlays();
        }

        private static void CaptureGizmoDrawsRecursive(GraphNode node, List<GizmoDrawSnapshot> dst)
        {
            if (!node.IsActive || !node.IsVisible) return;
            var kids = node.Children;
            int count = kids.Count;
            for (int i = 0; i < count; i++)
            {
                var child = kids[i];
                if (child is not NodeComponent comp || !comp.IsEnabled || !comp.IsVisible || comp.Owner == null)
                    continue;
                Mesh? mesh = comp is StaticMeshComponent sm ? sm.Mesh
                    : comp is SkeletalMeshComponent sk ? sk.Mesh : null;
                if (mesh != null)
                    dst.Add(new GizmoDrawSnapshot(mesh, comp.Owner.WorldMatrix));
            }
            for (int i = 0; i < count; i++)
            {
                if (kids[i] is GraphNode cn)
                    CaptureGizmoDrawsRecursive(cn, dst);
            }
        }

        private void UpdateSkyboxDescriptors(int frameIdx)
        {
            var envImageView = Renderer.EnvironmentMap?.VulkanTexture?.ImageView ?? default;
            var skyView = SampledCubeView(envImageView, _rt.DummyCubeView);
            var skyInfo = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = skyView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            var skyFroxelView = GetFroxelSampleView();
            if (skyFroxelView.Handle == 0)
                skyFroxelView = _rt.FroxelBlurredView.Handle != 0 ? _rt.FroxelBlurredView : _rt.FroxelView;
            var froxelInfo = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = skyFroxelView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };

            ImageView transView = Sampled2DView(_atmosphereLuts?.Transmittance?.ImageView ?? default, _rt.Dummy2DView);
            ImageView multiView = Sampled2DView(_atmosphereLuts?.MultiScatter?.ImageView ?? default, _rt.Dummy2DView);
            var transInfo = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = transView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            var multiInfo = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = multiView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };

            // Binding 4: hardware depth for froxel matching. Binding 6: linear depth for sky coverage.
            var depth1xInfo = new DescriptorImageInfo
            {
                Sampler = _rt.NearestSampler,
                ImageView = Sampled2DView(_rt.MainDepthView, _rt.Dummy2DView),
                ImageLayout = ImageLayout.ShaderReadOnlyOptimal
            };
            EnsureDummyDepthMsaaImage();
            var depthMsInfo = new DescriptorImageInfo
            {
                Sampler = _rt.NearestSampler,
                ImageView = _rt.HasSceneMsaa ? _rt.MainDepthMsaaView : _dummyDepthMsaaView,
                ImageLayout = ImageLayout.ShaderReadOnlyOptimal
            };
            var linearDepthInfo = new DescriptorImageInfo
            {
                Sampler = _rt.NearestSampler,
                ImageView = Sampled2DView(_rt.MainLinearDepthView, _rt.Dummy2DView),
                ImageLayout = ImageLayout.General
            };

            var writes = stackalloc WriteDescriptorSet[7];
            writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _skyboxDescriptorSets[frameIdx], DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &skyInfo };
            writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _skyboxDescriptorSets[frameIdx], DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &froxelInfo };
            writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _skyboxDescriptorSets[frameIdx], DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &transInfo };
            writes[3] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _skyboxDescriptorSets[frameIdx], DstBinding = 3, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &multiInfo };
            writes[4] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _skyboxDescriptorSets[frameIdx], DstBinding = 4, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &depth1xInfo };
            writes[5] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _skyboxDescriptorSets[frameIdx], DstBinding = 5, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &depthMsInfo };
            writes[6] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _skyboxDescriptorSets[frameIdx], DstBinding = 6, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &linearDepthInfo };
            UpdateDeferredDescriptorSet(_skyboxDescriptorSets[frameIdx], new ReadOnlySpan<WriteDescriptorSet>(writes, 7));
            if ((uint)frameIdx < 2)
                _skyboxBoundEnvView[frameIdx] = envImageView.Handle;
            _skyboxBoundEnvType = Renderer.ActiveEnvironmentType;
        }

        /// <summary>
        /// PBR↔CubeMap swaps change <see cref="GameRenderer.EnvironmentMap"/> after an earlier
        /// Invalidate may already have refreshed descriptors with the old cube. Dual-buffered
        /// sets then alternate PBR/HDR every frame until something dirties both again.
        /// </summary>
        private void EnsureSkyboxDescriptorsMatchEnvironment(int frameIdx)
        {
            if ((uint)frameIdx > 1) return;
            ulong envView = Renderer.EnvironmentMap?.VulkanTexture?.ImageView.Handle ?? 0;
            var envType = Renderer.ActiveEnvironmentType;
            bool typeChanged = envType != _skyboxBoundEnvType;
            bool viewChanged = envView != _skyboxBoundEnvView[frameIdx];
            if (!typeChanged && !viewChanged)
                return;

            _rasterDescriptorDirty[frameIdx] |= RasterDescriptorDirty.Skybox | RasterDescriptorDirty.ClusteredG;
            if (typeChanged)
            {
                _rasterDescriptorDirty[frameIdx ^ 1] |= RasterDescriptorDirty.Skybox | RasterDescriptorDirty.ClusteredG;
                // Force the other slot to rebind even if the ImageView handle coincides.
                _skyboxBoundEnvView[frameIdx ^ 1] = ulong.MaxValue;
            }
        }

        /// <summary>
        /// Depth + HDR color clear for an empty SceneView (no meshes/terrain). Avoids the
        /// vis-buffer + 5-target G-buffer resolve clears and the full deferred lighting pass.
        /// </summary>
        private void ClearEmptyViewportTargets(CommandBuffer cmd)
        {
            TransitionTrackedLayout(cmd, _rt.MainDepthImage, Format.D32Sfloat, ref _mainDepthLayout,
                ImageLayout.DepthStencilAttachmentOptimal, ImageAspectFlags.DepthBit);

            var colorClear = new ClearValue { Color = new ClearColorValue(0, 0, 0, 0) };
            var depthClear = new ClearValue { DepthStencil = new ClearDepthStencilValue(1.0f, 0) };

            var colorAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = HalImageView(GBuffer.ColorView),
                ImageLayout = ImageLayout.General,
                LoadOp = AttachmentLoadOp.Clear,
                StoreOp = AttachmentStoreOp.Store,
                ClearValue = colorClear
            };
            var depthAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = HalImageView(GBuffer.DepthView),
                ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
                LoadOp = AttachmentLoadOp.Clear,
                StoreOp = AttachmentStoreOp.Store,
                ClearValue = depthClear
            };
            var renderingInfo = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight)),
                LayerCount = 1,
                ColorAttachmentCount = 1,
                PColorAttachments = &colorAttachment,
                PDepthAttachment = &depthAttachment
            };
            BeginHalRendering(cmd, &renderingInfo);
            Hal(cmd).EndRendering();

            // Empty scene: wipe froxels once when pending/history dirty — not every idle frame.
            if (_volFroxelClearPending || _volHistoryValid)
                ClearVolumetricFroxels(cmd);
        }

        /// <summary>
        /// Clear the HDR lit target + depth so lightmap/forward draws (LoadOp.Load) have a clean buffer
        /// when vis/resolve/deferred were skipped.
        /// </summary>
        private void ClearHdrAndDepthForForwardOnly(CommandBuffer cmd)
        {
            TransitionTrackedLayout(cmd, _rt.MainDepthImage, Format.D32Sfloat, ref _mainDepthLayout,
                ImageLayout.DepthStencilAttachmentOptimal, ImageAspectFlags.DepthBit);

            var colorClear = new ClearValue { Color = new ClearColorValue(0, 0, 0, 0) };
            var depthClear = new ClearValue { DepthStencil = new ClearDepthStencilValue(1.0f, 0) };

            // Forward pass writes RenderColorView (same as deferred lit output).
            var colorAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = _rt.RenderColorView,
                ImageLayout = ImageLayout.General,
                LoadOp = AttachmentLoadOp.Clear,
                StoreOp = AttachmentStoreOp.Store,
                ClearValue = colorClear
            };
            var depthAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = HalImageView(GBuffer.DepthView),
                ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
                LoadOp = AttachmentLoadOp.Clear,
                StoreOp = AttachmentStoreOp.Store,
                ClearValue = depthClear
            };
            var renderingInfo = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight)),
                LayerCount = 1,
                ColorAttachmentCount = 1,
                PColorAttachments = &colorAttachment,
                PDepthAttachment = &depthAttachment
            };
            BeginHalRendering(cmd, &renderingInfo);
            Hal(cmd).EndRendering();
        }

        private void RenderSkybox(
            CommandBuffer cmd, Matrix4 proj, Matrix4 view,
            ImageView targetView = default, int targetWidth = 0, int targetHeight = 0,
            bool disableVolumetricFog = false)
        {
            int renderWidth = targetWidth > 0 ? targetWidth : _rt.RenderWidth;
            int renderHeight = targetHeight > 0 ? targetHeight : _rt.RenderHeight;
            ImageView renderView = targetView.Handle != 0
                ? targetView
                : HalImageView(GBuffer.ColorView);

            // Sky coverage samples depth — make both 1× and MSAA depth readable.
            TransitionTrackedLayout(cmd, _rt.MainDepthImage, Format.D32Sfloat, ref _mainDepthLayout,
                ImageLayout.ShaderReadOnlyOptimal, ImageAspectFlags.DepthBit);
            if (_rt.HasSceneMsaa && _rt.MainDepthMsaaView.Handle != 0)
            {
                TransitionTrackedLayout(cmd, _rt.MainDepthMsaaImage, Format.D32Sfloat, ref _mainDepthMsaaLayout,
                    ImageLayout.ShaderReadOnlyOptimal, ImageAspectFlags.DepthBit);
            }

            var colorAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = renderView,
                ImageLayout = ImageLayout.General,
                LoadOp = AttachmentLoadOp.Load,
                StoreOp = AttachmentStoreOp.Store
            };

            var renderingInfo = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)renderWidth, (uint)renderHeight)),
                LayerCount = 1,
                ColorAttachmentCount = 1,
                PColorAttachments = &colorAttachment
            };

            BeginHalRendering(cmd, &renderingInfo);
            var skyPipe = ActiveSkyboxHalPipeline;
            Hal(cmd).BindPipeline(skyPipe);

            // Same Y-flipped viewport as mesh/terrain so TAA projection jitter matches the scene.
            var viewport = new Viewport(0, renderHeight, renderWidth, -renderHeight, 0, 1);
            SetViewport(cmd, in viewport);
            var scissor = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)renderWidth, (uint)renderHeight));
            SetScissor(cmd, in scissor);

            var ds = _skyboxDescriptorSets[_frameIndex];
            BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, skyPipe, 0, 1, &ds);

            bool colorSky = Renderer.ActiveEnvironmentType == EnvironmentType.Color;
            bool pbrSky = Renderer.UsesPbrSky;
            var cel = PbrSkySettings.Current;
            int envMode = colorSky ? 1 : (pbrSky ? 2 : 0);
            var push = new SkyboxPushConstants
            {
                Projection = proj,
                View = SkyViewBasis(view),
                Resolution = new Vector2(renderWidth, renderHeight),
                // A cut used to force this to 0 so a stale T=0 volume could not black
                // the sky. That also skipped fog, so an upward HDR look tonemapped white.
                // History is already dropped; this draw samples the integrate from this view.
                FroxelGridZ = disableVolumetricFog || colorSky
                    ? 0
                    : EffectiveFroxelGridZ(),
                EnvironmentMode = envMode,
                EnvironmentColor = colorSky
                    ? EnvironmentColorUtil.ToHdrForTonemap(Renderer.EnvironmentColor)
                    : Renderer.EnvironmentColor,
                EnvironmentColorPad = 0f,
                SunDir = cel.SunDir,
                SunDiscIntensity = Math.Max(cel.SunLightIntensity / 4.5f, cel.SunElevation > -0.05f ? 0.4f : 0f),
                MoonDir = cel.MoonDir,
                MoonDiscIntensity = cel.MoonElevation > 0f
                    ? Math.Max(cel.MoonLightIntensity * 5f, 0.35f)
                    : 0f,
                MoonTint = cel.MoonLightColor,
                MoonPhase = cel.MoonPhase,
                NightFactor = cel.NightFactor,
                StarSeed = PbrSkySettings.StarSeed,
                MsaaSamples = _rt.HasSceneMsaa ? Math.Max(1, _rt.SceneMsaaSamples) : 1,
                // 1 on a camera cut: the sky shader clamps an unsmoothed froxel so the
                // opening cine cannot tonemap the upward HDR to white for one frame.
                Pad1 = _volCameraCutThisFrame ? 1f : 0f,
                NearPlane = Math.Max(GameRenderer.NearPlane, 0.05f),
                FarPlane = Math.Max(GameRenderer.FarPlane, GameRenderer.NearPlane + 1f)
            };
            Hal(cmd).PushConstants(Vivid3D.Graphics.ShaderStage.Vertex | Vivid3D.Graphics.ShaderStage.Fragment, 0, (uint)sizeof(SkyboxPushConstants), &push);

            Hal(cmd).Draw(3, 1, 0, 0);
            Hal(cmd).EndRendering();
        }

        /// <summary>
        /// Rows are the camera right, up, and view-+Z axes. Shaders read the row-major
        /// blob as columns and do basis * (ndc.x, ndc.y, -1). Using the raw view matrix
        /// here points that ray into the ground once the camera pitches, and the sky goes black.
        /// </summary>
        private static Matrix4 SkyViewBasis(Matrix4 view)
        {
            Matrix4 inv = Matrix4.Invert(view.ClearTranslation());
            Vector3 right = inv.Row0.Xyz;
            Vector3 up = inv.Row1.Xyz;
            Vector3 back = inv.Row2.Xyz;
            right = right.LengthSquared > 1e-8f ? Vector3.Normalize(right) : Vector3.UnitX;
            up = up.LengthSquared > 1e-8f ? Vector3.Normalize(up) : Vector3.UnitY;
            back = back.LengthSquared > 1e-8f ? Vector3.Normalize(back) : Vector3.UnitZ;
            return new Matrix4(
                right.X, right.Y, right.Z, 0f,
                up.X, up.Y, up.Z, 0f,
                back.X, back.Y, back.Z, 0f,
                0f, 0f, 0f, 1f);
        }

        private static OpenTK.Mathematics.Vector3 EffectiveEmissiveColor(MaterialPBR pbr)
        {
            return pbr.EmissiveColor;
        }

        private static bool MaterialHasEmissive(MaterialPBR pbr)
        {
            var e = pbr.EmissiveColor;
            if (e.X > 0.001f || e.Y > 0.001f || e.Z > 0.001f)
                return true;
            // Resolve can light from emissive maps even when factor colour is ~0.
            return pbr.EmissiveMap != null;
        }

        private static bool UserMaterialHasEmissive(CachedUserMaterialProps props)
        {
            var e = props.EmissiveColor;
            return e.X > 0.001f || e.Y > 0.001f || e.Z > 0.001f;
        }

        private void EnsureParticlePipelines()
        {
            if (_particleSystem == null || _rt == null || _rt.IsDisposing)
                return;

            // Always rebind bindless resolve to *this* RT. Export / tool previews stomp the
            // static ParticleTextureGpu.ResolveIndex; leaving it on a disposed export RT bakes
            // wrong texture slots into rain spawns (solid thick billboards) after MP4 export.
            BindParticleTextureResolve();

            if (_particlePipelinesInitialized)
                return;

            var bytecode = new ParticleShaderBytecode
            {
                SpawnCompute = VulkanShaderCompiler.LoadShaderBytes("particle_spawn.comp.spv"),
                SimulateCompute = VulkanShaderCompiler.LoadShaderBytes("particle_simulate.comp.spv"),
                FinalizeCompute = VulkanShaderCompiler.LoadShaderBytes("particle_finalize.comp.spv"),
                BillboardVert = VulkanShaderCompiler.LoadShaderBytes("particle_billboard.vert.spv"),
                BillboardFrag = VulkanShaderCompiler.LoadShaderBytes("particle_billboard.frag.spv"),
                RibbonVert = VulkanShaderCompiler.LoadShaderBytes("particle_ribbon.vert.spv"),
                RibbonFrag = VulkanShaderCompiler.LoadShaderBytes("particle_ribbon.frag.spv"),
                LightningVert = VulkanShaderCompiler.LoadShaderBytes("particle_lightning.vert.spv"),
                LightningFrag = VulkanShaderCompiler.LoadShaderBytes("particle_lightning.frag.spv"),
                ForceFieldVert = VulkanShaderCompiler.LoadShaderBytes("particle_forcefield.vert.spv"),
                ForceFieldFrag = VulkanShaderCompiler.LoadShaderBytes("particle_forcefield.frag.spv"),
                ForceFieldMeshVert = VulkanShaderCompiler.LoadShaderBytes("particle_forcefield_mesh.vert.spv"),
                AfterburnerVert = VulkanShaderCompiler.LoadShaderBytes("particle_afterburner.vert.spv"),
                AfterburnerFrag = VulkanShaderCompiler.LoadShaderBytes("particle_afterburner.frag.spv"),
            };

            _particleSystem.InitializePipelines(bytecode);
            _particlePipelinesInitialized = _particleSystem.PipelinesReady;
        }

        /// <summary>
        /// Point particle bindless sampling at this manager's RT texture array.
        /// Safe to call every frame — cinematic export and tool previews share the static
        /// <see cref="ParticleTextureGpu.ResolveIndex"/> hook.
        /// </summary>
        public void BindParticleTextureResolve()
        {
            if (_particleSystem == null || _rt == null || _rt.IsDisposing)
                return;

            _particleSystem.ConfigureTextureSet(_rt.TextureDescriptorSetLayout, _rt.TextureDescriptorSet);
            _particleSystem.ConfigureSceneDepth(_rt.MainDepthView);
            // Never LoadTexture during RT teardown — that raced SceneView.Dispose (0xc0000409).
            if (_particleFallbackTex == null && !_rt.IsDisposing)
                _particleFallbackTex = LoadDefaultParticleSprite();
            if (_particleFallbackTex == null)
                return;
            int particleTexIdx = _rt.GetOrImportTexture(_particleFallbackTex);
            if (particleTexIdx < 0)
                return;
            _particleSystem.ParticleTextureIndex = (uint)particleTexIdx;
            ParticleTextureGpu.DefaultGpuIndex = _particleSystem.ParticleTextureIndex;
            var rt = _rt;
            ParticleTextureGpu.ResolveIndex = tex =>
                rt.IsDisposing ? -1 : rt.GetOrImportTexture(tex);
        }

        /// <summary>
        /// Default particle sprite via <see cref="ResourceManager.LoadTexture"/> (disk or packed VFS).
        /// Never use <c>new Tex2D(path)</c> here — that only checks File.Exists and aborts
        /// GamePlayer frames when content lives in the VFS.
        /// </summary>
        private static Tex2D LoadDefaultParticleSprite()
        {
            string path = ParticleTextureGpu.DefaultPath;
            try
            {
                return ResourceManager.LoadTexture(path);
            }
            catch (Exception ex)
            {
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose(
                    $"[VulkanRaster] Default particle sprite '{path}' unavailable ({ex.Message}); using white fallback.");
                return Tex2D.WhiteTexture;
            }
        }

        /// <summary>
        /// After cinematic export: drop live rain/splash quads and force the weather system to
        /// re-prewarm with textures resolved against the Scene View RT (not the export RT).
        /// </summary>
        public void ResetWeatherParticlesAfterExport()
        {
            if (_particleSystem == null)
                return;

            BindParticleTextureResolve();
            _rainSystem?.Unregister();
            // Kill anything still carrying WeatherRain / WeatherSplash from the pre-export pool.
            _particleSystem.RetireParticlesWithTypeFlags(
                ParticleTypeFlags.WeatherRain | ParticleTypeFlags.WeatherSplash);
            _particleSystem.ForceNextSimStep();
            _weatherSimWasActive = false;
            _lastParticleFallbackTick = 0;
            RainStreakAtlas.Get().EnsureGpuUpload();
            RainSplashDropAtlas.Get().EnsureGpuUpload();
        }

        /// <summary>
        /// Freeze GPU emitter poses to the live graph at BakeToECS time (same snapshot
        /// as mesh instances). Safe to call from the game thread before the render task.
        /// </summary>
        public void CaptureParticlePosesForFrame(GameGraph? graph)
        {
            if (GameManager.CineExportInProgress && _particleSystem != null)
            {
                ParticleFXNode.RegisterAllEmittersInGraph(graph, _particleSystem);
                float exportDt = GameManager.CineExportFrameDelta;
                if (exportDt > 1e-5f)
                    ParticleFXNode.TickAllPlaybackInGraph(graph, exportDt, _particleSystem);
            }

            ParticleFXNode.SyncAllGpuEmittersInGraph(graph);
            _particleSystem?.FreezeEmitterRenderPoses();
        }

        /// <summary>
        /// GPU Rainfall (Rousseau et al.) / Remember Me: an orthographic camera above the
        /// rain column writes world altitude into a collision texture. Depth test looking
        /// down keeps the closest surface = the highest roof or ground in that XZ.
        /// The vertical range is independent of the rain spawn box — that box follows the
        /// editor camera, so using it as the ortho far plane clipped the real ground and
        /// every drop died in mid-air.
        /// </summary>
        private unsafe void RecordRainTopDownHeight(CommandBuffer cmd, ECSRegistry? registry, Vector3 camPos)
        {
            if (_rainGpu == null || !_rainGpu.Ready || _rainGpu.HeightImage.Handle == 0 || _rainGpu.TopDownDepthImage.Handle == 0)
                return;
            if (_halRainHeightPipeline == null)
                return;

            float half = Math.Max(4f, _rainGpu.MapWorldSize * 0.5f);
            // Sit well above local roofs; reach well below any plausible ground under the camera.
            float yTop = camPos.Y + 200f;
            float yBottom = Math.Min(camPos.Y - 150f, -80f);
            _rainHeightYTop = yTop;
            _rainHeightYBottom = yBottom;
            const float orthoNear = 1f;
            float orthoFar = Math.Max(32f, yTop - yBottom);
            var zRemap = new Matrix4(
                1, 0, 0, 0,
                0, 1, 0, 0,
                0, 0, 0.5f, 0,
                0, 0, 0.5f, 1);
            var eye = new Vector3(_rainGpu.MapOriginXz.X, yTop, _rainGpu.MapOriginXz.Y);
            var rainView = Matrix4.LookAt(eye, eye - Vector3.UnitY, Vector3.UnitZ);
            var rainProj = Matrix4.CreateOrthographicOffCenter(-half, half, -half, half, orthoNear, orthoFar) * zRemap;

            // Refresh periodically; Load keeps coverage when a mesh is missed.
            // Moving meshes are omitted from the draw only — do not clear the map,
            // or the bridge puddles blank whenever anything nearby is in motion.
            const int rebuildPeriod = 8;
            float camYDelta = MathF.Abs(camPos.Y - _rainHeightLastCamY);
            bool originChanged = (_rainGpu.MapOriginXz - _rainHeightLastOrigin).LengthSquared > 1e-6f
                || _rainGpu.OriginSnappedThisUpdate;
            // One clear when something starts moving, then the same pass redraws the
            // bridge without that mesh. Do not clear on later frames — that blanked the deck.
            bool anyMoving = RegistryHasMovingRainHeightCandidates(registry);
            bool movingStarted = anyMoving && !_rainHadMovingLastCapture;
            bool forceRebuild = !_rainHeightMapValid
                || camYDelta > 6f
                || GameManager.CineExportInProgress
                || movingStarted;
            bool rebuild = forceRebuild || originChanged || (_rainHeightRebuildCounter++ % rebuildPeriod == 0);

            if (rebuild)
            {
                TransitionImageLayout(
                    cmd, _rainGpu.HeightImage, Format.R16G16B16A16Sfloat,
                    _rainGpu.HeightLayout, ImageLayout.ColorAttachmentOptimal);
                _rainGpu.HeightLayout = ImageLayout.ColorAttachmentOptimal;
                TransitionImageLayout(
                    cmd, _rainGpu.TopDownDepthImage, Format.D32Sfloat,
                    _rainGpu.TopDownDepthLayout, ImageLayout.DepthStencilAttachmentOptimal,
                    ImageAspectFlags.DepthBit);
                _rainGpu.TopDownDepthLayout = ImageLayout.DepthStencilAttachmentOptimal;

                uint res = (uint)RainWeatherSettings.HeightMapResolution;
                // Only wipe on first capture or a huge move. Ordinary origin snaps used to
                // Clear→-1999 every play/cine start and the deck flickered until the map filled.
                // Also wipe when something is Moving so a craft's old roof does not stick.
                float originJump = (_rainGpu.MapOriginXz - _rainHeightLastOrigin).Length;
                bool clearHeight = !_rainHeightMapValid
                    || camYDelta > 6f
                    || originJump > _rainGpu.MapWorldSize * 0.25f
                    || movingStarted;
                // Height/wave are shared across ping-pong slots. Only wait when we Clear —
                // a Load redraw (including rain-origin follow) must not stall the camera.
                if (clearHeight)
                {
                    int otherSlot = (_frameIndex + 1) & 1;
                    WaitForFrameGpuComplete(otherSlot);
                    try { VulkanRTManager.Current?.WaitForPostProcessGpuComplete(otherSlot); }
                    catch { /* PP may not be wired in tool previews */ }
                }
                var colorAttachment = new RenderingAttachmentInfo
                {
                    SType = StructureType.RenderingAttachmentInfo,
                    ImageView = _rainGpu.HeightView,
                    ImageLayout = ImageLayout.ColorAttachmentOptimal,
                    LoadOp = clearHeight ? AttachmentLoadOp.Clear : AttachmentLoadOp.Load,
                    StoreOp = AttachmentStoreOp.Store,
                    ClearValue = new ClearValue { Color = new ClearColorValue(-1999f, 0.5f, 1f, 0.5f) }
                };
                var depthAttachment = new RenderingAttachmentInfo
                {
                    SType = StructureType.RenderingAttachmentInfo,
                    ImageView = _rainGpu.TopDownDepthView,
                    ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
                    LoadOp = AttachmentLoadOp.Clear,
                    StoreOp = AttachmentStoreOp.Store,
                    ClearValue = new ClearValue { DepthStencil = new ClearDepthStencilValue(1.0f, 0) }
                };
                var renderingInfo = new RenderingInfo
                {
                    SType = StructureType.RenderingInfo,
                    RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D(res, res)),
                    LayerCount = 1,
                    ColorAttachmentCount = 1,
                    PColorAttachments = &colorAttachment,
                    PDepthAttachment = &depthAttachment
                };

                BeginHalRendering(cmd, &renderingInfo);
                if (registry != null)
                {
                    Hal(cmd).BindPipeline(_halRainHeightPipeline);
                    var texDS = _rt.TextureDescriptorSet;
                    BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, _halRainHeightPipeline, 0, 1, &texDS);
                    var viewport = new Viewport(0, 0, res, res, 0, 1);
                    SetViewport(cmd, in viewport);
                    var scissor = new Rect2D(new Offset2D(0, 0), new Extent2D(res, res));
                    SetScissor(cmd, in scissor);

                    var savedFilter = _pointShadowCasterFilter;
                    _pointShadowCasterFilter = PointShadowCasterFilter.SkipTranslucent;
                    _rainHeightCaptureAllOpaque = true;
                    // LightType must NOT be 1 (directional): that path skips frustum cull and
                    // draws every opaque mesh into the height map. Use 0 so ortho frustum culls.
                    var push = new ShadowPushConstants
                    {
                        Model = Matrix4.Identity,
                        View = rainView,
                        Proj = rainProj,
                        LightPos = new Vector3(_rainGpu.MapOriginXz.X, camPos.Y, _rainGpu.MapOriginXz.Y),
                        FarPlane = orthoFar,
                        LightType = 0
                    };
                    DrawShadowCastersECS(cmd, push, registry, push.LightPos, half * 2.4f);
                    _rainHeightCaptureAllOpaque = false;
                    _pointShadowCasterFilter = savedFilter;
                }
                Hal(cmd).EndRendering();

                TransitionImageLayout(
                    cmd, _rainGpu.HeightImage, Format.R16G16B16A16Sfloat,
                    ImageLayout.ColorAttachmentOptimal, ImageLayout.General);
                _rainGpu.HeightLayout = ImageLayout.General;
                TransitionImageLayout(
                    cmd, _rainGpu.TopDownDepthImage, Format.D32Sfloat,
                    ImageLayout.DepthStencilAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal,
                    ImageAspectFlags.DepthBit);
                _rainGpu.TopDownDepthLayout = ImageLayout.ShaderReadOnlyOptimal;

                // A moving-start clear redraws the deck in this same pass. Resetting the
                // puddle warm-up here skipped the wet pass for several frames — the blink
                // at the start of a shot. Real empties (first capture, big jump) still wait.
                bool coldClear = !_rainHeightMapValid
                    || camYDelta > 6f
                    || originJump > _rainGpu.MapWorldSize * 0.25f;
                _rainHeightMapValid = true;
                _rainHeightLastOrigin = _rainGpu.MapOriginXz;
                _rainHeightLastCamY = camPos.Y;
                _rainGpu.NoteHeightCapture(coldClear);
            }
            else if (_rainGpu.HeightLayout != ImageLayout.General)
            {
                TransitionImageLayout(
                    cmd, _rainGpu.HeightImage, Format.R16G16B16A16Sfloat,
                    _rainGpu.HeightLayout, ImageLayout.General);
                _rainGpu.HeightLayout = ImageLayout.General;
                _rainGpu.NoteHeightCapture(cleared: false);
            }
            else
            {
                _rainGpu.NoteHeightCapture(cleared: false);
            }

            _rainHadMovingLastCapture = anyMoving;

            _rainGpu.RecordHeightAndWaves(
                cmd,
                Matrix4.Identity,
                yTop,
                orthoNear,
                orthoFar,
                GameManager.CineExportInProgress && GameManager.CineExportFrameDelta > 1e-5f
                    ? Math.Clamp(GameManager.CineExportFrameDelta, 0.001f, 0.05f)
                    : Math.Clamp(GameManager.DeltaTime, 0.001f, 0.05f),
                refineHeight: rebuild);
        }

        private void RenderGpuParticles(CommandBuffer cmd, Matrix4 view, Matrix4 vulkanProj, Matrix4 invView, ECSRegistry? registry)
        {
            if (_particleSystem == null)
                return;

            var camPos = invView.ExtractTranslation();
            var camRight = invView.Row0.Xyz;
            var camUp = invView.Row1.Xyz;
            var camFwd = Vector3.Cross(camRight, camUp);
            RainWeatherSettings.Tick(
                GameManager.CineExportInProgress && GameManager.CineExportFrameDelta > 1e-5f
                    ? GameManager.CineExportFrameDelta
                    : (GameManager.DeltaTime > 0f ? GameManager.DeltaTime : 1f / 60f));
            bool weatherActive = RainWeatherSettings.IsWeatherSimActive;
            if (_rainGpu != null && _rainSystem != null && !_minimalToolPreview)
            {
                if (weatherActive)
                {
                    _rainGpu.Ensure();
                    if (_rainGpu.Ready)
                    {
                        var viewProj = view * vulkanProj;
                        _rainGpu.SetPuddleFrame(viewProj, Matrix4.Invert(viewProj), camPos);
                        _rainGpu.UpdateBox(camPos, camFwd);
                        RecordRainTopDownHeight(cmd, registry, camPos);
                        _particleSystem.ConfigureRainHeightMap(_rainGpu.HeightView, _rainGpu.HeightSampler);
                        _rainSystem.SyncEmitters(_particleSystem, _rainGpu, camPos, camFwd);
                    }
                    _weatherSimWasActive = true;
                }
                else if (_weatherSimWasActive)
                {
                    // One-shot teardown. Calling RetireParticlesWithTypeFlags every rain-off
                    // frame scanned the full 262k pool and ForceNextSimStep'd — that starved
                    // deferred Scene View 3D while UI blit stayed fluid.
                    _rainSystem.Unregister();
                    _particleSystem.RetireParticlesWithTypeFlags(
                        ParticleTypeFlags.WeatherRain | ParticleTypeFlags.WeatherSplash);
                    _rainGpu?.InvalidateWetHistory();
                    _rainHeightMapValid = false;
                    _weatherSimWasActive = false;
                }
            }
            RainWeatherSystem.SyncPostProcesses();

            // Stars first (one instanced draw, no particle state needed), then the particle simulation and draws.
            RecordStarField(cmd, view, vulkanProj, invView);
            bool simulated = RecordGpuParticleSimulation(cmd, view, vulkanProj, invView, registry);
            bool scrubOverlay = _particleSystem != null && _particleSystem.HasPinnedScrubParticles;
            if (!simulated && !scrubOverlay)
                return;

            // Snapshot MainDepth for volume haze before the next overlapped frame clears it.
            // Must run for hybrid too (that path returns before CaptureReflectColor below).
            if (RainWeatherGpu.VolumeNeedsDepthSnapshot && _rainGpu != null)
            {
                TransitionTrackedLayout(cmd, _rt.MainDepthImage, Format.D32Sfloat, ref _mainDepthLayout,
                    ImageLayout.DepthStencilReadOnlyOptimal, ImageAspectFlags.DepthBit);
                _rainGpu.CaptureVolumeDepth(cmd, _rt.MainDepthImage, _rt, ImageLayout.DepthStencilReadOnlyOptimal);
                // Keep tracker honest — RT barriers use MainDepthLayout; lying as
                // ShaderReadOnlyOptimal without a transition hangs TraceRays.
            }

            if (ShouldDeferParticleDrawForHybrid)
            {
                if (_rt.ParticleOverlayView.Handle != 0 && _rt.ParticleOverlayLinearDepthView.Handle != 0)
                    RecordGpuParticleDraws(cmd, _rt.ParticleOverlayView, _rt.ParticleOverlayLinearDepthView, clearColor: true, hybridOverlayDepth: true);
                return;
            }

            _rainGpu?.CaptureReflectColor(cmd, _rt.RenderColorImage, _rt);
            RecordGpuParticleDraws(cmd, HalImageView(GBuffer.ColorView));
        }

        private bool ShouldDeferParticleDrawForHybrid =>
            (!_minimalToolPreview || _enableParticles)
            && _rt.HybridHdrImage.Handle != 0
            && GameRenderer.Current is { SkipRaytracePass: false }
            && (GameRenderer.Current.HasAnyRTNodes || _rt.HasRtPresentFailure || WantsRtWater);

        private bool RecordGpuParticleSimulation(CommandBuffer cmd, Matrix4 view, Matrix4 vulkanProj, Matrix4 invView, ECSRegistry? registry)
        {
            if (_particleSystem == null)
                return false;

            // Defer expensive particle GPU pools/pipelines until something actually needs sim/draw.
            // "Needs sim" is false until the pipelines exist (NeedsGpuSimulation checks PipelinesReady), so a
            // cold start with registered emitters would never create them and no particle would ever spawn
            // (only the Particle FX editor's scrub path got past this). Create them as soon as an emitter exists.
            if (!_particlePipelinesInitialized && _particleSystem.RegisteredEmitterCount > 0)
                EnsureParticlePipelines();

            bool hasScrub = _particleSystem.HasPinnedScrubParticles;
            bool needsSim = _particleSystem.NeedsGpuSimulation();
            if (!needsSim && !hasScrub)
                return false;

            EnsureParticlePipelines();
            if (!_particlePipelinesInitialized)
                return false;

            // Keep depth as read-only so particles depth-test against the main scene
            // and afterburner frags can sample MainDepth for soft fade (binding 15).
            TransitionTrackedLayout(cmd, _rt.MainDepthImage, Format.D32Sfloat, ref _mainDepthLayout, ImageLayout.DepthStencilReadOnlyOptimal, ImageAspectFlags.DepthBit);
            _particleSystem.ConfigureSceneDepth(_rt.MainDepthView);

            // Mesh instances come from the BakeToECS snapshot. Do not re-read the live
            // graph here — Update keeps thrusting on the game thread while this record
            // runs, which slides attached VFX along local Z relative to the baked mesh.
            // Wait only when we will touch the shared pool — registered-but-idle emitters
            // used to serialize dual-slot overlap every frame (FPS swing with no FX work).
            int otherSlot = (_frameIndex + 1) & 1;
            if (ParticleSimUsesOwnSlot && !_minimalToolPreview)
            {
                // The sim slot below alternates per particle step, not per raster frame, so wait for both slots'
                // previous work (same as the tool previews do).
                WaitForFrameGpuComplete(0);
                WaitForFrameGpuComplete(1);
            }
            else
            {
                WaitForFrameGpuComplete(otherSlot);
            }
            // Pin cinematic scrub overlays only after the fence — writing the shared pool
            // during seek raced in-flight draws and caused appear/disappear flicker.
            _particleSystem.PrepareScrubOverlayForDraw();

            hasScrub = _particleSystem.HasPinnedScrubParticles;
            needsSim = _particleSystem.NeedsGpuSimulation();
            if (!needsSim && !hasScrub)
                return false;

            int particleSlot = _frameIndex;
            if (_minimalToolPreview || ParticleSimUsesOwnSlot)
            {
                // The alive-list ping-pong (read last step's survivors, write this step's) must flip on EVERY particle
                // step. Keying it off the renderer's global frame index only works if that index flips exactly once per
                // step; when it does not, every step reads a list nothing wrote and each particle lives one frame.
                _previewParticleSimSlot = 1 - _previewParticleSimSlot;
                particleSlot = _previewParticleSimSlot;
            }

            // Scrub-only (no live/active particles): still draw the overlay; skip compute.
            if (!needsSim)
            {
                _particleSystem.BindGraphicsSlot(particleSlot);
                return true;
            }

            var camPos = invView.ExtractTranslation();
            var camRight = invView.Row0.Xyz;
            var camUp = invView.Row1.Xyz;

            // Wall-clock frame time for particles. Time tracks scale inside
            // ParticleSystemManager.RecordComputeFrame — do not use GameManager.DeltaTime
            // here (it may already be scaled by GameManager.Update).
            long now = Stopwatch.GetTimestamp();
            float dt;
            if (GameManager.CineExportInProgress && GameManager.CineExportFrameDelta > 1e-5f)
            {
                dt = GameManager.CineExportFrameDelta;
                _lastParticleFallbackTick = now;
            }
            else if (_lastParticleFallbackTick == 0)
            {
                _lastParticleFallbackTick = now;
                dt = 1.0f / 60.0f;
            }
            else
            {
                dt = (float)((now - _lastParticleFallbackTick) / (double)Stopwatch.Frequency);
                _lastParticleFallbackTick = now;
                // Clamp spikes (window drag/breakpoints) to keep sim stable.
                dt = Math.Clamp(dt, 0.0f, 0.1f);
            }

            // Provide a real time source to GPU shaders (used for shimmer/flicker, etc).
            // Base on wall dt; RecordComputeFrame applies TimeScale to simulation separately.
            _particleTimeSeconds += dt * GameManager.TimeScale;
            // TEMP DIAGNOSTIC: once a second, what the particle sim is fed (compare editor play vs Test Project).
            _particleDiagAccum += dt;
            _particleDiagFrames++;
            if (_particleDiagAccum >= 1f)
            {
                Console.WriteLine($"[ParticleDiag] fps={_particleDiagFrames / _particleDiagAccum:F0} lastDt={dt * 1000f:F1}ms emitters={_particleSystem.RegisteredEmitterCount} capacity={_particleSystem.DiagCapacity} fixedStep={_particleSystem.UseFixedTimeStep} timeScale={GameManager.TimeScale}");
                _particleDiagAccum = 0f;
                _particleDiagFrames = 0;
            }

            var simParams = new ParticleSimParams
            {
                DeltaTime = dt,
                Time = (float)_particleTimeSeconds,
                FrameIndex = (uint)_frameIndex,
                RandomSeed = (uint)(GameManager.FPS * 1664525 + _frameIndex * 1013904223),
                GravityDrag = new Vector4(0, -9.81f, 0, 0.05f),
                CameraPosition = new Vector4(camPos.X, camPos.Y, camPos.Z, 1),
                CameraRight = new Vector4(camRight.X, camRight.Y, camRight.Z, _currentNear),
                CameraUp = new Vector4(camUp.X, camUp.Y, camUp.Z, _currentFar),
                ViewProj = view * vulkanProj,
                WindIntensity = new Vector4(
                    RainWeatherSettings.Wind.X,
                    RainWeatherSettings.LiveFallSpeed,
                    RainWeatherSettings.Wind.Z,
                    RainWeatherSettings.LiveIntensity),
                RainBoxCenter = _rainGpu != null
                    ? new Vector4(_rainGpu.BoxCenter, _rainGpu.Ready ? 1f : 0f)
                    : Vector4.Zero,
                RainBoxHalfExtents = _rainGpu != null
                    ? new Vector4(_rainGpu.BoxHalfExtents, _rainGpu.MapWorldSize)
                    : Vector4.Zero,
                RainMapOrigin = _rainGpu != null
                    ? new Vector4(_rainGpu.MapOriginXz.X, _rainGpu.MapOriginXz.Y, RainWeatherSettings.IndoorOcclusion ? 1f : 0f, _rainGpu.CaptureYTop)
                    : Vector4.Zero,
                RainLight = ResolveRainLight(registry),
            };

            // CPU bridge: collide with wall-clock dt (not TimeScale) so cine time tracks
            // cannot zero the cast length / skip the pass. Sim still uses scaled dt below.
            var collideGraph = CurrentScene.Graph ?? GetParticleCollisionGraph?.Invoke();
            ParticleSceneCollision.Apply(_particleSystem, collideGraph, dt);

            // The alive-list ping-pong is encoded in the descriptor set selected by this slot
            // (set 0 writes alive[0] / reads alive[1], set 1 the reverse). Tool previews pin the
            // raster fence slot to 0, so passing _frameIndex here would make simulate read an
            // alive list nothing ever writes — spawned particles vanish the frame after a burst.
            // Previews wait both slot-0 fences before recording, so alternating is safe.
            _particleSystem.RecordComputeFrame(cmd, dt, simParams, particleSlot);
            return true;
        }

        private static Vector4 ResolveRainLight(ECSRegistry? registry)
        {
            Vector3 dir = new Vector3(0.22f, 0.88f, 0.35f);
            float amt = 0.75f;
            if (registry != null)
            {
                for (int i = 0; i < registry.EntityCount; i++)
                {
                    if (!registry.EntityActive[i])
                        continue;
                    if ((registry.ComponentMask[i] & ECSRegistry.MaskLight) == 0)
                        continue;
                    ref var light = ref registry.Lights[i];
                    if (light.Type != Light3DType.Directional)
                        continue;
                    if (light.Direction.LengthSquared > 1e-8f)
                        dir = light.Direction.Normalized();
                    amt = Math.Clamp(light.Intensity * 0.4f, 0.28f, 2.0f);
                    break;
                }
            }
            return new Vector4(dir.X, dir.Y, dir.Z, amt);
        }

        /// <summary>Draws the star field (StarFieldRenderer) in its own rendering pass over the scene colour.</summary>
        private void RecordStarField(CommandBuffer cmd, Matrix4 view, Matrix4 vulkanProj, Matrix4 invView)
        {
            // The star field resolves its sprites through the bindless hook, which only particle emitters used to bind.
            // A scene with a star background but no emitters (an intro sequence) never bound it, so the stars waited
            // forever ("resolver NOT bound"). Bind it here, before HasStars (cells are only built once it resolves).
            if (_starField != null && !_minimalToolPreview && ParticleTextureGpu.ResolveIndex == null)
            {
                // Only the sprite-slot hook (what the star field needs). Do NOT configure the particle system here:
                // it owns its own texture set / depth / default sprite and binds them itself once emitters exist.
                var starRt = _rt;
                ParticleTextureGpu.ResolveIndex = tex => starRt.IsDisposing ? -1 : starRt.GetOrImportTexture(tex);
            }

            if (_starField == null || !_starField.HasStars || _minimalToolPreview)
                return;

            TransitionTrackedLayout(cmd, _rt.MainDepthImage, Format.D32Sfloat, ref _mainDepthLayout,
                ImageLayout.DepthStencilReadOnlyOptimal, ImageAspectFlags.DepthBit);

            var colorAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = HalImageView(GBuffer.ColorView),
                ImageLayout = ImageLayout.General,
                LoadOp = AttachmentLoadOp.Load,
                StoreOp = AttachmentStoreOp.Store,
            };
            var depthAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = HalImageView(GBuffer.DepthView),
                ImageLayout = ImageLayout.DepthStencilReadOnlyOptimal,
                LoadOp = AttachmentLoadOp.Load,
                StoreOp = AttachmentStoreOp.Store,
            };
            var extent = new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight);
            var renderingInfo = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(new Offset2D(0, 0), extent),
                LayerCount = 1,
                ColorAttachmentCount = 1,
                PColorAttachments = &colorAttachment,
                PDepthAttachment = &depthAttachment,
            };

            BeginHalRendering(cmd, &renderingInfo);
            _starField.Record(cmd, extent, view * vulkanProj, invView.Row0.Xyz, invView.Row1.Xyz,
                _rt.TextureDescriptorSetLayout, _rt.TextureDescriptorSet);
            Hal(cmd).EndRendering();
        }

        private void RecordGpuParticleDraws(
            CommandBuffer cmd,
            ImageView colorView,
            ImageView? overlayLinearDepthView = null,
            bool clearColor = false,
            bool hybridOverlayDepth = false)
        {
            var colorAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = colorView,
                ImageLayout = ImageLayout.General,
                LoadOp = clearColor ? AttachmentLoadOp.Clear : AttachmentLoadOp.Load,
                StoreOp = AttachmentStoreOp.Store,
                ClearValue = clearColor ? new ClearValue { Color = new ClearColorValue(0, 0, 0, 0) } : default
            };

            var depthAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = HalImageView(GBuffer.DepthView),
                ImageLayout = ImageLayout.DepthStencilReadOnlyOptimal,
                LoadOp = AttachmentLoadOp.Load,
                StoreOp = AttachmentStoreOp.Store
            };

            RenderingAttachmentInfo linearDepthAttachment = default;
            var colorAttachments = stackalloc RenderingAttachmentInfo[2];
            colorAttachments[0] = colorAttachment;
            uint colorAttachmentCount = 1;
            if (overlayLinearDepthView != null && overlayLinearDepthView.Value.Handle != 0)
            {
                linearDepthAttachment = new RenderingAttachmentInfo
                {
                    SType = StructureType.RenderingAttachmentInfo,
                    ImageView = overlayLinearDepthView.Value,
                    ImageLayout = ImageLayout.General,
                    LoadOp = AttachmentLoadOp.Clear,
                    StoreOp = AttachmentStoreOp.Store,
                    ClearValue = new ClearValue { Color = new ClearColorValue(9999f, 0, 0, 0) }
                };
                colorAttachments[1] = linearDepthAttachment;
                colorAttachmentCount = 2;
            }

            var renderingInfo = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight)),
                LayerCount = 1,
                ColorAttachmentCount = colorAttachmentCount,
                PColorAttachments = colorAttachments,
                PDepthAttachment = &depthAttachment
            };

            BeginHalRendering(cmd, &renderingInfo);
            _particleSystem!.RecordGraphicsDraws(cmd, new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight), hybridOverlayDepth);
            Hal(cmd).EndRendering();
        }

        private void InitResolvePipeline()
        {
            static void LogResolveStep(string step)
            {
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[InitResolvePipeline] {step}");
                Console.Out.Flush();
            }

            LogResolveStep("01 enter (instrumented build 2026-06-27e)");
            LogResolveStep($"02 device={_device.Handle}, descriptorPool={_descriptorPool.Handle}");
            LogResolveStep($"03 rt.TextureDescriptorSetLayout={_rt?.TextureDescriptorSetLayout.Handle ?? 0}");

            // Descriptor Set Layout for Resolve Data (Set 0)
            LogResolveStep("04 creating resolve descriptor set layout (12 bindings)");
            var bindings = stackalloc DescriptorSetLayoutBinding[12];
            for (int i = 0; i < 12; i++)
            {
                bindings[i] = new DescriptorSetLayoutBinding
                {
                    Binding = (uint)i,
                    DescriptorType = i == 6 ? DescriptorType.UniformBuffer : DescriptorType.StorageBuffer,
                    DescriptorCount = 1,
                    StageFlags = i == 6
                        ? ShaderStageFlags.FragmentBit
                        : ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit | ShaderStageFlags.ComputeBit | ShaderStageFlags.TaskBitExt | ShaderStageFlags.MeshBitExt
                };
            }

            var layoutInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 12, PBindings = bindings };
            var resolveLayoutRes = _vk.CreateDescriptorSetLayout(_device, &layoutInfo, null, out _resolveDescriptorSetLayout);
            LogResolveStep($"05 resolve descriptor set layout result={resolveLayoutRes}, handle={_resolveDescriptorSetLayout.Handle}");

            // Vis Buffer Layout (Set 2) — 1× storage image + MSAA sampled vis (usampler2DMS)
            LogResolveStep("06 creating vis-buffer descriptor set layout");
            var visBindings = stackalloc DescriptorSetLayoutBinding[2];
            visBindings[0] = new DescriptorSetLayoutBinding
            {
                Binding = 0,
                DescriptorType = DescriptorType.StorageImage,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.FragmentBit
            };
            visBindings[1] = new DescriptorSetLayoutBinding
            {
                Binding = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.FragmentBit
            };
            var visLayoutInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 2, PBindings = visBindings };
            var visLayoutRes = _vk.CreateDescriptorSetLayout(_device, &visLayoutInfo, null, out _visBufferDescriptorSetLayout);
            LogResolveStep($"07 vis descriptor set layout result={visLayoutRes}, handle={_visBufferDescriptorSetLayout.Handle}");

            if (_visMsaaNearestSampler.Handle == 0)
            {
                var nearestInfo = new SamplerCreateInfo
                {
                    SType = StructureType.SamplerCreateInfo,
                    MagFilter = Filter.Nearest,
                    MinFilter = Filter.Nearest,
                    AddressModeU = SamplerAddressMode.ClampToEdge,
                    AddressModeV = SamplerAddressMode.ClampToEdge,
                    AddressModeW = SamplerAddressMode.ClampToEdge,
                    MipmapMode = SamplerMipmapMode.Nearest,
                    MinLod = 0,
                    MaxLod = 0
                };
                _vk.CreateSampler(_device, &nearestInfo, null, out _visMsaaNearestSampler);
            }

            EnsureDummyVisMsaaImage();
            EnsureDummyDepthMsaaImage();

            // Pipeline Layout
            LogResolveStep("08 creating pipeline layout (3 sets + push constants)");
            var pushRange = new PushConstantRange { StageFlags = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, Offset = 0, Size = (uint)sizeof(ResolvePushConstants) };
            var layouts = stackalloc DescriptorSetLayout[3];
            layouts[0] = _resolveDescriptorSetLayout;
            layouts[1] = _rt.TextureDescriptorSetLayout; 
            layouts[2] = _visBufferDescriptorSetLayout;
            LogResolveStep($"09 pipeline layout sets: resolve={layouts[0].Handle}, textures={layouts[1].Handle}, vis={layouts[2].Handle}, pushSize={sizeof(ResolvePushConstants)}");

            var pipelineLayoutInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 3, PSetLayouts = layouts, PushConstantRangeCount = 1, PPushConstantRanges = &pushRange };
            var pipelineLayoutRes = _vk.CreatePipelineLayout(_device, &pipelineLayoutInfo, null, out _resolvePipelineLayout);
            LogResolveStep($"10 pipeline layout result={pipelineLayoutRes}, handle={_resolvePipelineLayout.Handle}");

            // Shaders
            LogResolveStep("11 loading fullscreen.vert.spv");
            var vertCode = VulkanShaderCompiler.LoadShaderBytes("fullscreen.vert.spv");
            LogResolveStep($"12 vert SPIR-V len={vertCode?.Length ?? 0}, magic=0x{(vertCode != null && vertCode.Length >= 4 ? BitConverter.ToUInt32(vertCode, 0) : 0):X8}");

            LogResolveStep("13 loading vis_resolve.frag.spv");
            var fragCode = VulkanShaderCompiler.LoadShaderBytes("vis_resolve.frag.spv");
            LogResolveStep($"14 frag SPIR-V len={fragCode?.Length ?? 0}, magic=0x{(fragCode != null && fragCode.Length >= 4 ? BitConverter.ToUInt32(fragCode, 0) : 0):X8}, legacyVisAttr={(fragCode != null && Encoding.ASCII.GetString(fragCode).Contains("uVisAttrTangent"))}");

            LogResolveStep("15 creating vertex shader module");
            var vertModule = CreateShaderModule(vertCode);
            LogResolveStep($"16 vert module handle={vertModule.Handle}");

            LogResolveStep("17 creating fragment shader module");
            var fragModule = CreateShaderModule(fragCode);
            LogResolveStep($"18 frag module handle={fragModule.Handle}");

            LogResolveStep("19 allocating entry point name");
            var entryPoint = SilkMarshal.StringToPtr("main");
            try
            {
                LogResolveStep("20 building shader stage create infos");
                var shaderStages = stackalloc PipelineShaderStageCreateInfo[2];
                shaderStages[0] = new PipelineShaderStageCreateInfo
                {
                    SType = StructureType.PipelineShaderStageCreateInfo,
                    Stage = ShaderStageFlags.VertexBit,
                    Module = vertModule,
                    PName = (byte*)entryPoint
                };
                shaderStages[1] = new PipelineShaderStageCreateInfo
                {
                    SType = StructureType.PipelineShaderStageCreateInfo,
                    Stage = ShaderStageFlags.FragmentBit,
                    Module = fragModule,
                    PName = (byte*)entryPoint
                };

                LogResolveStep("21 building fixed-function pipeline state");
                var vertexInputInfo = new PipelineVertexInputStateCreateInfo { SType = StructureType.PipelineVertexInputStateCreateInfo };
                var inputAssembly = new PipelineInputAssemblyStateCreateInfo { SType = StructureType.PipelineInputAssemblyStateCreateInfo, Topology = PrimitiveTopology.TriangleList };
                var viewportState = new PipelineViewportStateCreateInfo { SType = StructureType.PipelineViewportStateCreateInfo, ViewportCount = 1, ScissorCount = 1 };
                var rasterizer = new PipelineRasterizationStateCreateInfo { SType = StructureType.PipelineRasterizationStateCreateInfo, PolygonMode = PolygonMode.Fill, LineWidth = 1.0f, CullMode = CullModeFlags.None, FrontFace = FrontFace.CounterClockwise };
                var multisampling = new PipelineMultisampleStateCreateInfo { SType = StructureType.PipelineMultisampleStateCreateInfo, RasterizationSamples = SampleCountFlags.Count1Bit };
                var depthStencil = new PipelineDepthStencilStateCreateInfo { SType = StructureType.PipelineDepthStencilStateCreateInfo, DepthTestEnable = false, DepthWriteEnable = false };

                var colorFormatsArr = stackalloc Format[5];
                colorFormatsArr[0] = Format.R16G16B16A16Sfloat;
                colorFormatsArr[1] = Format.R16G16B16A16Sfloat;
                colorFormatsArr[2] = Format.R16G16B16A16Sfloat;
                colorFormatsArr[3] = Format.R16G16B16A16Sfloat;
                colorFormatsArr[4] = Format.R32Sfloat;
                var colorBlendAttachmentsArr = stackalloc PipelineColorBlendAttachmentState[5];
                for (int i = 0; i < 5; i++) colorBlendAttachmentsArr[i] = new PipelineColorBlendAttachmentState { ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit, BlendEnable = false };

                LogResolveStep("22 assembling pipeline create info");
                var colorBlending = new PipelineColorBlendStateCreateInfo { SType = StructureType.PipelineColorBlendStateCreateInfo, AttachmentCount = 5, PAttachments = colorBlendAttachmentsArr };

                var dynamicStatesArr = stackalloc DynamicState[5];
                uint dynamicStateCount = BuildGraphicsDynamicStateCount(dynamicStatesArr);
                var dynamicStateInfo = new PipelineDynamicStateCreateInfo { SType = StructureType.PipelineDynamicStateCreateInfo, DynamicStateCount = dynamicStateCount, PDynamicStates = dynamicStatesArr };

                var pipelineInfo = new GraphicsPipelineCreateInfo
                {
                    SType = StructureType.GraphicsPipelineCreateInfo,
                    StageCount = 2,
                    PStages = shaderStages,
                    PVertexInputState = &vertexInputInfo,
                    PInputAssemblyState = &inputAssembly,
                    PViewportState = &viewportState,
                    PRasterizationState = &rasterizer,
                    PMultisampleState = &multisampling,
                    PDepthStencilState = &depthStencil,
                    PColorBlendState = &colorBlending,
                    PDynamicState = &dynamicStateInfo,
                    Layout = _resolvePipelineLayout,
                    RenderPass = default,
                    Subpass = 0,
                    BasePipelineHandle = default,
                    BasePipelineIndex = -1
                };

                var pipelineRenderingInfo = new PipelineRenderingCreateInfo
                {
                    SType = StructureType.PipelineRenderingCreateInfo,
                    ColorAttachmentCount = 5,
                    PColorAttachmentFormats = colorFormatsArr,
                    DepthAttachmentFormat = Format.D32Sfloat
                };
                pipelineInfo.PNext = &pipelineRenderingInfo;

                LogResolveStep("23 creating HAL graphics pipeline");
                _halResolvePipeline = CreateGraphicsPipeline(vertCode, fragCode,
                    new[] { _resolveDescriptorSetLayout, _rt.TextureDescriptorSetLayout, _visBufferDescriptorSetLayout },
                    5, false, false,
                    new[] { new Vivid3D.Graphics.PushConstantRangeDesc { Stages = Vivid3D.Graphics.ShaderStage.Vertex | Vivid3D.Graphics.ShaderStage.Fragment, Offset = 0, Size = (uint)sizeof(ResolvePushConstants) } },
                    additiveBlend: false,
                    colorFormats: new[]
                    {
                        Vivid3D.Graphics.GPUFormat.R16G16B16A16Sfloat, Vivid3D.Graphics.GPUFormat.R16G16B16A16Sfloat,
                        Vivid3D.Graphics.GPUFormat.R16G16B16A16Sfloat, Vivid3D.Graphics.GPUFormat.R16G16B16A16Sfloat,
                        Vivid3D.Graphics.GPUFormat.R32Sfloat
                    },
                    dynamicDepthCull: true);
                _resolvePipeline = ((PipelineStateVK)_halResolvePipeline).VkPipeline;
                LogResolveStep($"24 HAL pipeline handle={_resolvePipeline.Handle}");
            }
            finally
            {
                LogResolveStep("25 freeing entry point name");
                SilkMarshal.FreeString(entryPoint);
            }

            LogResolveStep("26 destroying shader modules");
            _vk.DestroyShaderModule(_device, vertModule, null);
            _vk.DestroyShaderModule(_device, fragModule, null);


            // Allocate Descriptor Sets
            LogResolveStep("27 allocating resolve descriptor sets (x2)");
            var resolveLayouts = stackalloc DescriptorSetLayout[2] { _resolveDescriptorSetLayout, _resolveDescriptorSetLayout };
            var allocInfo = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _descriptorPool, DescriptorSetCount = 2, PSetLayouts = resolveLayouts };
            fixed (DescriptorSet* sets = _resolveDescriptorSets)
            {
                var resolveAllocRes = _vk.AllocateDescriptorSets(_device, &allocInfo, sets);
                LogResolveStep($"28 resolve descriptor set alloc result={resolveAllocRes}, handles=[{_resolveDescriptorSets[0].Handle}, {_resolveDescriptorSets[1].Handle}]");
            }

            LogResolveStep("29 allocating vis-buffer descriptor sets (x2)");
            var visLayouts = stackalloc DescriptorSetLayout[2] { _visBufferDescriptorSetLayout, _visBufferDescriptorSetLayout };
            var visAllocInfo = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _descriptorPool, DescriptorSetCount = 2, PSetLayouts = visLayouts };
            fixed (DescriptorSet* sets = _visBufferDescriptorSets)
            {
                var visAllocRes = _vk.AllocateDescriptorSets(_device, &visAllocInfo, sets);
                LogResolveStep($"30 vis descriptor set alloc result={visAllocRes}, handles=[{_visBufferDescriptorSets[0].Handle}, {_visBufferDescriptorSets[1].Handle}]");
            }

            LogResolveStep("31 done");
        }

        [StructLayout(LayoutKind.Explicit, Size = 256)]
        public struct ClusterPushConstants
        {
            [FieldOffset(0)] public Matrix4 InverseProjection;   // 0-63
            [FieldOffset(64)] public Matrix4 View;               // 64-127
            [FieldOffset(128)] public Matrix4 InverseView;        // 128-191
            
            [FieldOffset(192)] public Vector3 CamPos;            // 192-203
            [FieldOffset(204)] public float Near;                // 204-207
            [FieldOffset(208)] public float Far;                 // 208-211
            /// <summary>Cluster cull / volumetric: light count. Lighting pass: aliases EnvironmentIntensity.</summary>
            [FieldOffset(212)] public int LightCount;            // 212-215
            /// <summary>Lighting pass only — overlaps LightCount (frag reads float @212).</summary>
            [FieldOffset(212)] public float EnvironmentIntensity;
            
            [FieldOffset(216)] public Vector2 Resolution;        // 216-223
            [FieldOffset(224)] public Vector2 Jitter;            // 224-231
            
            [FieldOffset(232)] public float VolNear;             // 232-235
            [FieldOffset(236)] public float VolFar;              // 236-239
            [FieldOffset(240)] public Vector3i GridSize;         // 240-251
            [FieldOffset(252)] public int FroxelGridZ;           // 252-255
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct VolumetricBlurPushConstants
        {
            public int BlurAxis; // 0 = X, 1 = Y, 2 = Z
        }

        private void InitClusteredPipelines()
        {
            // Update grid size based on render resolution
            _gridSize = new Vector3i((int)Math.Ceiling(_rt.RenderWidth / 16.0), (int)Math.Ceiling(_rt.RenderHeight / 16.0), 24);
            _clustersGenerated = false;
            int totalClusters = _gridSize.X * _gridSize.Y * _gridSize.Z;

            // Dispose old buffers if they exist
            for (int i = 0; i < 2; i++)
            {
                _clusterAABBBuffers[i]?.Dispose();
                _lightIndexListBuffers[i]?.Dispose();
                _clusterLightListBuffers[i]?.Dispose();
                _globalCounterBuffers[i]?.Dispose();
            }

            if (_clusteredPipelinesInitialized)
            {
                // Create Buffers (Double-Buffered)
                totalClusters = _gridSize.X * _gridSize.Y * _gridSize.Z;
                for (int i = 0; i < 2; i++)
                {
                    _clusterAABBBuffers[i] = CreateBuffer((ulong)(totalClusters * 32), BufferUsageFlags.StorageBufferBit, MemoryPropertyFlags.DeviceLocalBit, "cluster.AABB");
                    _lightIndexListBuffers[i] = CreateBuffer((ulong)(totalClusters * ClusterMaxLightsPerCluster * 4), BufferUsageFlags.StorageBufferBit, MemoryPropertyFlags.DeviceLocalBit, "cluster.LightIndexList");
                    _clusterLightListBuffers[i] = CreateBuffer((ulong)(totalClusters * 8), BufferUsageFlags.StorageBufferBit, MemoryPropertyFlags.DeviceLocalBit, "cluster.LightList");
                    _globalCounterBuffers[i] = CreateBuffer(4, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit, MemoryPropertyFlags.DeviceLocalBit, "cluster.GlobalCounter");
                }

                UpdateClusterDescriptorSet(0);
                UpdateClusterDescriptorSet(1);

                _lastWidth = _rt.RenderWidth;
                _lastHeight = _rt.RenderHeight;
                _clustersGenerated = false;
                ResetRenderTargetLayoutTracking();
                return;
            }

            // 1. Cluster Data Descriptor Set Layout
            var bindings = stackalloc DescriptorSetLayoutBinding[5];
            bindings[0] = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit | ShaderStageFlags.FragmentBit }; // Lights
            bindings[1] = new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit | ShaderStageFlags.FragmentBit }; // Clusters/Indices
            bindings[2] = new DescriptorSetLayoutBinding { Binding = 2, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit | ShaderStageFlags.FragmentBit }; // Indices/List
            bindings[3] = new DescriptorSetLayoutBinding { Binding = 3, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit | ShaderStageFlags.FragmentBit }; // List/Counter
            bindings[4] = new DescriptorSetLayoutBinding { Binding = 4, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit }; // Global Index

            var layoutInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 5, PBindings = bindings };
            _vk.CreateDescriptorSetLayout(_device, &layoutInfo, null, out _clusterDataLayout);

            // 1b. G-Buffer & env/froxel layout for shading (Set 0)
            var gBindings = stackalloc DescriptorSetLayoutBinding[11];
            for (uint i = 0; i < 4; i++)
            {
                // Compute + fragment: VSM mark pass reads depth (binding 3) from this set.
                gBindings[i] = new DescriptorSetLayoutBinding { Binding = i, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit | ShaderStageFlags.ComputeBit };
            }
            gBindings[4] = new DescriptorSetLayoutBinding { Binding = 4, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit }; // Irradiance (diffuse IBL)
            gBindings[5] = new DescriptorSetLayoutBinding { Binding = 5, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit }; // Prefilter (specular IBL)
            gBindings[6] = new DescriptorSetLayoutBinding { Binding = 6, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit }; // BRDF LUT
            gBindings[7] = new DescriptorSetLayoutBinding { Binding = 7, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit }; // Froxel Volume
            gBindings[8] = new DescriptorSetLayoutBinding { Binding = 8, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit }; // GTAO
            gBindings[9] = new DescriptorSetLayoutBinding { Binding = 9, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit }; // Sky SH L2

            gBindings[10] = new DescriptorSetLayoutBinding { Binding = 10, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit }; // Flat ambient term (directional light Ambient Color)

            var gLayoutInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 11, PBindings = gBindings };
            _vk.CreateDescriptorSetLayout(_device, &gLayoutInfo, null, out _clusteredGLayout);

            EnsureDummySkyShBuffer();
            EnsureAmbientBuffer();

            // 2. Generate Clusters Pipeline
            var pushRange = new PushConstantRange { StageFlags = ShaderStageFlags.ComputeBit | ShaderStageFlags.FragmentBit, Offset = 0, Size = (uint)sizeof(ClusterPushConstants) };
            var layout = _clusterDataLayout;
            var genLayoutInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &layout, PushConstantRangeCount = 1, PPushConstantRanges = &pushRange };
            _vk.CreatePipelineLayout(_device, &genLayoutInfo, null, out _clusterGenLayout);

            var genCode = VulkanShaderCompiler.LoadShaderBytes("cluster_generate.comp.spv");
            _halClusterGenPipeline = CreateComputePipeline(genCode, new[] { _clusterDataLayout },
                new[] { new Vivid3D.Graphics.PushConstantRangeDesc { Stages = Vivid3D.Graphics.ShaderStage.Compute | Vivid3D.Graphics.ShaderStage.Fragment, Offset = 0, Size = (uint)sizeof(ClusterPushConstants) } });
            _clusterGenPipeline = ((PipelineStateVK)_halClusterGenPipeline).VkPipeline;

            // 3. Cull Clusters Pipeline
            _vk.CreatePipelineLayout(_device, &genLayoutInfo, null, out _clusterCullLayout); // Same layout
            var cullCode = VulkanShaderCompiler.LoadShaderBytes("cluster_cull.comp.spv");
            _halClusterCullPipeline = CreateComputePipeline(cullCode, new[] { _clusterDataLayout },
                new[] { new Vivid3D.Graphics.PushConstantRangeDesc { Stages = Vivid3D.Graphics.ShaderStage.Compute | Vivid3D.Graphics.ShaderStage.Fragment, Offset = 0, Size = (uint)sizeof(ClusterPushConstants) } });
            _clusterCullPipeline = ((PipelineStateVK)_halClusterCullPipeline).VkPipeline;

            // 4. Clustered Shading Pipeline (Fullscreen)
            var shadingLayouts = stackalloc DescriptorSetLayout[3];
            shadingLayouts[0] = _clusteredGLayout; // Proper G-Buffer layout
            shadingLayouts[1] = _clusterDataLayout;
            shadingLayouts[2] = _shadowDescriptorSetLayout;

            var shadingLayoutInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 3, PSetLayouts = shadingLayouts, PushConstantRangeCount = 1, PPushConstantRanges = &pushRange };
            _vk.CreatePipelineLayout(_device, &shadingLayoutInfo, null, out _clusterLightLayout);

            // Allocate Clustered G Descriptor Set
            var gLayouts = stackalloc DescriptorSetLayout[2] { _clusteredGLayout, _clusteredGLayout };
            var gAllocInfo = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _descriptorPool, DescriptorSetCount = 2, PSetLayouts = gLayouts };
            fixed (DescriptorSet* sets = _clusteredGDescriptorSets)
            {
                _vk.AllocateDescriptorSets(_device, &gAllocInfo, sets);
            }
            UpdateClusteredGDescriptors(0);
            UpdateClusteredGDescriptors(1);
            UpdateVRSDescriptorSet(0);
            UpdateVRSDescriptorSet(1);
            
            // Never force-recompile deferred here — CompileHalfResShaderIfNeeded used to
            // glslang every InitClusteredPipelines (incl. resize thrash) and overwrite the
            // lean SPV, destroying play FPS. Lean+vol SPVs come only from EnsureDeferred*.
            EnsureDeferredLightClusteredSpvs();
            var fragCode = VulkanShaderCompiler.LoadShaderBytes("deferred_light_clustered.frag.spv");
            var pipelineFlags = PipelineCreateFlags.None;
            if (_rt.Context.VRSSupported)
            {
                pipelineFlags |= (PipelineCreateFlags)0x00200000; // VK_PIPELINE_CREATE_RENDERING_FRAGMENT_SHADING_RATE_ATTACHMENT_BIT_KHR
            }
            var lightPush = new[] { new Vivid3D.Graphics.PushConstantRangeDesc { Stages = Vivid3D.Graphics.ShaderStage.Compute | Vivid3D.Graphics.ShaderStage.Fragment, Offset = 0, Size = (uint)sizeof(ClusterPushConstants) } };
            var lightLayouts = new[] { _clusteredGLayout, _clusterDataLayout, _shadowDescriptorSetLayout };
            _halClusterLightPipeline = CreateGraphicsPipeline(VulkanShaderCompiler.LoadShaderBytes("fullscreen.vert.spv"), fragCode,
                lightLayouts, 1, false, false, lightPush);
            _clusterLightPipeline = ((PipelineStateVK)_halClusterLightPipeline).VkPipeline;

            // Fat pixel-march variant — only bound while volumetric fog is active this frame.
            // Keeping the march out of the default shader restores occupancy (~2× FPS) when vol is off.
            var fragVol = VulkanShaderCompiler.LoadShaderBytes("deferred_light_clustered_vol.frag.spv");
            _halClusterLightPipelineVol = CreateGraphicsPipeline(VulkanShaderCompiler.LoadShaderBytes("fullscreen.vert.spv"), fragVol,
                lightLayouts, 1, false, false, lightPush);
            _clusterLightPipelineVol = ((PipelineStateVK)_halClusterLightPipelineVol).VkPipeline;
            TouchClusterLightFragSpvMtime();

            InitSkyboxPipeline();

            // 5. Allocate Descriptor Set
            var layoutAllocs = stackalloc DescriptorSetLayout[2] { _clusterDataLayout, _clusterDataLayout };
            var allocInfo = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _descriptorPool, DescriptorSetCount = 2, PSetLayouts = layoutAllocs };
            fixed (DescriptorSet* sets = _clusterDescriptorSets)
            {
                _vk.AllocateDescriptorSets(_device, &allocInfo, sets);
            }

            var shadowLayouts = stackalloc DescriptorSetLayout[2] { _shadowDescriptorSetLayout, _shadowDescriptorSetLayout };
            var shadowAllocInfo = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _descriptorPool, DescriptorSetCount = 2, PSetLayouts = shadowLayouts };
            fixed (DescriptorSet* sets = _shadowDescriptorSets)
            {
                _vk.AllocateDescriptorSets(_device, &shadowAllocInfo, sets);
            }

            // Volumetric inject reads the same RTLight buffer as clustered deferred (set 1).
            var volLightBinding = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            var volLightLayoutInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 1, PBindings = &volLightBinding };
            _vk.CreateDescriptorSetLayout(_device, &volLightLayoutInfo, null, out _volumetricLightDescriptorSetLayout);

            var volLightAllocLayouts = stackalloc DescriptorSetLayout[2] { _volumetricLightDescriptorSetLayout, _volumetricLightDescriptorSetLayout };
            var volLightAllocInfo = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _descriptorPool, DescriptorSetCount = 2, PSetLayouts = volLightAllocLayouts };
            fixed (DescriptorSet* volLightSets = _volumetricLightDescriptorSets)
            {
                _vk.AllocateDescriptorSets(_device, &volLightAllocInfo, volLightSets);
            }

            // Volumetric Fog Pipeline
            var volBindings = stackalloc DescriptorSetLayoutBinding[2];
            volBindings[0] = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            volBindings[1] = new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            var volLayoutInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 2, PBindings = volBindings };
            _vk.CreateDescriptorSetLayout(_device, &volLayoutInfo, null, out _volumetricDescriptorSetLayout);

            var volLayouts = stackalloc DescriptorSetLayout[3];
            volLayouts[0] = _volumetricLightDescriptorSetLayout;
            volLayouts[1] = _volumetricDescriptorSetLayout;
            volLayouts[2] = _shadowDescriptorSetLayout;

            var volPipeLayoutInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 3, PSetLayouts = volLayouts, PushConstantRangeCount = 1, PPushConstantRanges = &pushRange };
            _vk.CreatePipelineLayout(_device, &volPipeLayoutInfo, null, out _volumetricPipelineLayout);

            var volCode = VulkanShaderCompiler.LoadShaderBytes("volumetric_inject.comp.spv");
            _halVolumetricInjectPipeline = CreateComputePipeline(volCode, new[] { _volumetricLightDescriptorSetLayout, _volumetricDescriptorSetLayout, _shadowDescriptorSetLayout },
                new[] { new Vivid3D.Graphics.PushConstantRangeDesc { Stages = Vivid3D.Graphics.ShaderStage.Compute | Vivid3D.Graphics.ShaderStage.Fragment, Offset = 0, Size = (uint)sizeof(ClusterPushConstants) } });
            _volumetricInjectPipeline = ((PipelineStateVK)_halVolumetricInjectPipeline).VkPipeline;

            var volAllocLayouts = stackalloc DescriptorSetLayout[2] { _volumetricDescriptorSetLayout, _volumetricDescriptorSetLayout };
            var volAllocInfo = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _descriptorPool, DescriptorSetCount = 2, PSetLayouts = volAllocLayouts };
            fixed (DescriptorSet* sets = _volumetricDescriptorSets)
            {
                _vk.AllocateDescriptorSets(_device, &volAllocInfo, sets);
            }

            // Volumetric integrate pipeline (reads blurred inject volume, writes integrated froxels)
            var intBindings = stackalloc DescriptorSetLayoutBinding[4];
            intBindings[0] = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            intBindings[1] = new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            intBindings[2] = new DescriptorSetLayoutBinding { Binding = 2, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            intBindings[3] = new DescriptorSetLayoutBinding { Binding = 3, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            var intLayoutInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 4, PBindings = intBindings };
            _vk.CreateDescriptorSetLayout(_device, &intLayoutInfo, null, out _volumetricIntegrateDescriptorSetLayout);

            var intPipeLayouts = stackalloc DescriptorSetLayout[3];
            intPipeLayouts[0] = _shadowDescriptorSetLayout;
            intPipeLayouts[1] = _volumetricLightDescriptorSetLayout;
            intPipeLayouts[2] = _volumetricIntegrateDescriptorSetLayout;
            var intPipeLayoutInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 3, PSetLayouts = intPipeLayouts, PushConstantRangeCount = 1, PPushConstantRanges = &pushRange };
            _vk.CreatePipelineLayout(_device, &intPipeLayoutInfo, null, out _volumetricIntegratePipelineLayout);

            var intCode = VulkanShaderCompiler.LoadShaderBytes("volumetric_integrate.comp.spv");
            _halVolumetricIntegratePipeline = CreateComputePipeline(intCode, new[] { _shadowDescriptorSetLayout, _volumetricLightDescriptorSetLayout, _volumetricIntegrateDescriptorSetLayout },
                new[] { new Vivid3D.Graphics.PushConstantRangeDesc { Stages = Vivid3D.Graphics.ShaderStage.Compute | Vivid3D.Graphics.ShaderStage.Fragment, Offset = 0, Size = (uint)sizeof(ClusterPushConstants) } });
            _volumetricIntegratePipeline = ((PipelineStateVK)_halVolumetricIntegratePipeline).VkPipeline;

            var intAllocLayouts = stackalloc DescriptorSetLayout[2] { _volumetricIntegrateDescriptorSetLayout, _volumetricIntegrateDescriptorSetLayout };
            var intAllocInfo = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _descriptorPool, DescriptorSetCount = 2, PSetLayouts = intAllocLayouts };
            fixed (DescriptorSet* intSets = _volumetricIntegrateDescriptorSets)
            {
                _vk.AllocateDescriptorSets(_device, &intAllocInfo, intSets);
            }

            // Volumetric Blur Pipeline
            var blurBindings = stackalloc DescriptorSetLayoutBinding[2];
            blurBindings[0] = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            blurBindings[1] = new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            var blurLayoutInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 2, PBindings = blurBindings };
            _vk.CreateDescriptorSetLayout(_device, &blurLayoutInfo, null, out _volumetricBlurDescriptorSetLayout);

            var blurLayouts = stackalloc DescriptorSetLayout[1] { _volumetricBlurDescriptorSetLayout };
            var blurPushRange = new PushConstantRange { StageFlags = ShaderStageFlags.ComputeBit, Offset = 0, Size = (uint)sizeof(VolumetricBlurPushConstants) };
            var blurPipeLayoutInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = blurLayouts, PushConstantRangeCount = 1, PPushConstantRanges = &blurPushRange };
            _vk.CreatePipelineLayout(_device, &blurPipeLayoutInfo, null, out _volumetricBlurPipelineLayout);

            var blurCode = VulkanShaderCompiler.LoadShaderBytes("volumetric_blur.comp.spv");
            _halVolumetricBlurPipeline = CreateComputePipeline(blurCode, new[] { _volumetricBlurDescriptorSetLayout },
                new[] { new Vivid3D.Graphics.PushConstantRangeDesc { Stages = Vivid3D.Graphics.ShaderStage.Compute, Offset = 0, Size = (uint)sizeof(VolumetricBlurPushConstants) } });
            _volumetricBlurPipeline = ((PipelineStateVK)_halVolumetricBlurPipeline).VkPipeline;

            var blurHorizAllocLayouts = stackalloc DescriptorSetLayout[2] { _volumetricBlurDescriptorSetLayout, _volumetricBlurDescriptorSetLayout };
            var blurHorizAllocInfo = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _descriptorPool, DescriptorSetCount = 2, PSetLayouts = blurHorizAllocLayouts };
            fixed (DescriptorSet* hSets = _volumetricBlurHorizDescriptorSets)
            {
                _vk.AllocateDescriptorSets(_device, &blurHorizAllocInfo, hSets);
            }

            var blurVertAllocLayouts = stackalloc DescriptorSetLayout[2] { _volumetricBlurDescriptorSetLayout, _volumetricBlurDescriptorSetLayout };
            var blurVertAllocInfo = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _descriptorPool, DescriptorSetCount = 2, PSetLayouts = blurVertAllocLayouts };
            fixed (DescriptorSet* vSets = _volumetricBlurVertDescriptorSets)
            {
                _vk.AllocateDescriptorSets(_device, &blurVertAllocInfo, vSets);
            }

            var blurCopyAllocLayouts = stackalloc DescriptorSetLayout[2] { _volumetricBlurDescriptorSetLayout, _volumetricBlurDescriptorSetLayout };
            var blurCopyAllocInfo = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _descriptorPool, DescriptorSetCount = 2, PSetLayouts = blurCopyAllocLayouts };
            fixed (DescriptorSet* cSets = _volumetricBlurCopyDescriptorSets)
            {
                _vk.AllocateDescriptorSets(_device, &blurCopyAllocInfo, cSets);
            }

            var blurHistAllocLayouts = stackalloc DescriptorSetLayout[2] { _volumetricBlurDescriptorSetLayout, _volumetricBlurDescriptorSetLayout };
            var blurHistAllocInfo = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _descriptorPool, DescriptorSetCount = 2, PSetLayouts = blurHistAllocLayouts };
            fixed (DescriptorSet* hCopySets = _volumetricBlurHistoryCopyDescriptorSets)
            {
                _vk.AllocateDescriptorSets(_device, &blurHistAllocInfo, hCopySets);
            }

            // Temporal froxel inject (history + variance clip)
            var tempBindings = stackalloc DescriptorSetLayoutBinding[5];
            tempBindings[0] = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            tempBindings[1] = new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            tempBindings[2] = new DescriptorSetLayoutBinding { Binding = 2, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            tempBindings[3] = new DescriptorSetLayoutBinding { Binding = 3, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            tempBindings[4] = new DescriptorSetLayoutBinding { Binding = 4, DescriptorType = DescriptorType.UniformBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            var tempLayoutInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 5, PBindings = tempBindings };
            _vk.CreateDescriptorSetLayout(_device, &tempLayoutInfo, null, out _volumetricTemporalDescriptorSetLayout);

            var tempPipeLayouts = stackalloc DescriptorSetLayout[1] { _volumetricTemporalDescriptorSetLayout };
            var tempPipeLayoutInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = tempPipeLayouts };
            _vk.CreatePipelineLayout(_device, &tempPipeLayoutInfo, null, out _volumetricTemporalPipelineLayout);

            var tempCode = VulkanShaderCompiler.LoadShaderBytes("volumetric_temporal.comp.spv");
            MemDiag.Note($"CreateComputePipeline volumetric_temporal bytes={tempCode?.Length ?? 0}");
            _halVolumetricTemporalPipeline = CreateComputePipeline(tempCode, new[] { _volumetricTemporalDescriptorSetLayout },
                Array.Empty<Vivid3D.Graphics.PushConstantRangeDesc>());
            _volumetricTemporalPipeline = ((PipelineStateVK)_halVolumetricTemporalPipeline).VkPipeline;

            var tempAllocLayouts = stackalloc DescriptorSetLayout[2] { _volumetricTemporalDescriptorSetLayout, _volumetricTemporalDescriptorSetLayout };
            var tempAllocInfo = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _descriptorPool, DescriptorSetCount = 2, PSetLayouts = tempAllocLayouts };
            fixed (DescriptorSet* tSets = _volumetricTemporalDescriptorSets)
            {
                _vk.AllocateDescriptorSets(_device, &tempAllocInfo, tSets);
            }

            // 6. Create Buffers (Double-Buffered) — compact light-index pool (ClusterMaxLightsPerCluster avg).
            totalClusters = _gridSize.X * _gridSize.Y * _gridSize.Z;
            MemDiag.Note($"InitClusteredPipelines: grid={_gridSize.X}x{_gridSize.Y}x{_gridSize.Z} clusters={totalClusters} render={_rt.RenderWidth}x{_rt.RenderHeight} lightIndexListBytes={((long)totalClusters * ClusterMaxLightsPerCluster * 4L * 2L)} (x2 frames, maxL/cluster={ClusterMaxLightsPerCluster})");
            for (int i = 0; i < 2; i++)
            {
                _clusterAABBBuffers[i] = CreateBuffer((ulong)(totalClusters * 32), BufferUsageFlags.StorageBufferBit, MemoryPropertyFlags.DeviceLocalBit, "cluster.AABB");
                _lightIndexListBuffers[i] = CreateBuffer((ulong)(totalClusters * ClusterMaxLightsPerCluster * 4), BufferUsageFlags.StorageBufferBit, MemoryPropertyFlags.DeviceLocalBit, "cluster.LightIndexList");
                _clusterLightListBuffers[i] = CreateBuffer((ulong)(totalClusters * 8), BufferUsageFlags.StorageBufferBit, MemoryPropertyFlags.DeviceLocalBit, "cluster.LightList");
                _globalCounterBuffers[i] = CreateBuffer(4, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit, MemoryPropertyFlags.DeviceLocalBit, "cluster.GlobalCounter");
            }
            
            _lastWidth = _rt.RenderWidth;
            _lastHeight = _rt.RenderHeight;
            _clustersGenerated = false;
            _clusteredPipelinesInitialized = true;
        }

        private void TouchClusterLightFragSpvMtime()
        {
            string path = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "deferred_light_clustered.frag.spv");
            _clusterLightFragSpvMtime = File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0;
            string volPath = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "deferred_light_clustered_vol.frag.spv");
            _clusterLightVolFragSpvMtime = File.Exists(volPath) ? File.GetLastWriteTimeUtc(volPath).Ticks : 0;
        }

        /// <summary>
        /// Lean deferred SPV (no pixel march) + vol variant with VOLUMETRIC_PIXEL_MARCH=1.
        /// </summary>
        private static void EnsureDeferredLightClusteredSpvs()
        {
            string src = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "deferred_light_clustered.frag");
            string lean = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "deferred_light_clustered.frag.spv");
            string vol = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "deferred_light_clustered_vol.frag.spv");
            if (!File.Exists(src))
                return;

            long srcTicks = File.GetLastWriteTimeUtc(src).Ticks;
            string vsmInc = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "vsm_shadow.glsl");
            if (File.Exists(vsmInc))
                srcTicks = Math.Max(srcTicks, File.GetLastWriteTimeUtc(vsmInc).Ticks);
            string vsmEval = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "vsm_directional_eval.glsl");
            if (File.Exists(vsmEval))
                srcTicks = Math.Max(srcTicks, File.GetLastWriteTimeUtc(vsmEval).Ticks);
            string softPcss = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "soft_shadow_pcss.glsl");
            if (File.Exists(softPcss))
                srcTicks = Math.Max(srcTicks, File.GetLastWriteTimeUtc(softPcss).Ticks);
            string pointSample = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "point_shadow_sample.glsl");
            if (File.Exists(pointSample))
                srcTicks = Math.Max(srcTicks, File.GetLastWriteTimeUtc(pointSample).Ticks);
            bool needLean = !File.Exists(lean) || File.GetLastWriteTimeUtc(lean).Ticks < srcTicks;
            bool needVol = !File.Exists(vol) || File.GetLastWriteTimeUtc(vol).Ticks < srcTicks;
            if (!needLean && !needVol)
                return;

            if (needLean)
            {
                if (!VulkanShaderCompiler.CompileShader(src, lean, out string errLean))
                    throw new InvalidOperationException($"deferred_light_clustered.frag: {errLean}");
            }
            if (needVol)
            {
                if (!VulkanShaderCompiler.CompileShader(src, vol, out string errVol, null, "VOLUMETRIC_PIXEL_MARCH=1"))
                    throw new InvalidOperationException($"deferred_light_clustered_vol: {errVol}");
            }
        }

        private Vivid3D.Graphics.PipelineState ActiveClusterLightHalPipeline =>
            _volumetricFogActiveThisFrame && GameRenderer.EnableVolumetricFog && _halClusterLightPipelineVol != null
                ? _halClusterLightPipelineVol
                : _halClusterLightPipeline;

        private Pipeline ActiveClusterLightPipeline =>
            _volumetricFogActiveThisFrame && GameRenderer.EnableVolumetricFog && _clusterLightPipelineVol.Handle != 0
                ? _clusterLightPipelineVol
                : _clusterLightPipeline;

        private void EnsureClusterLightPipelineUpToDate()
        {
            if (!_clusteredPipelinesInitialized || _clusterLightLayout.Handle == 0)
                return;

            // Cheap mtime check FIRST — do not compile before comparing, or a rewrite
            // dirties the snapshot and rebuilds pipelines every lighting pass.
            string path = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "deferred_light_clustered.frag.spv");
            string volPath = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "deferred_light_clustered_vol.frag.spv");
            if (!File.Exists(path))
                return;

            long mtime = File.GetLastWriteTimeUtc(path).Ticks;
            long volMtime = File.Exists(volPath) ? File.GetLastWriteTimeUtc(volPath).Ticks : 0;
            bool leanOk = mtime == _clusterLightFragSpvMtime && _clusterLightPipeline.Handle != 0;
            // When fog is off we only bind lean — skip vol rebuild work entirely.
            if (!_volumetricFogActiveThisFrame)
            {
                if (leanOk)
                    return;
            }
            else
            {
                bool volOk = !File.Exists(volPath)
                    ? _clusterLightVolFragSpvMtime == 0
                    : volMtime == _clusterLightVolFragSpvMtime && _clusterLightPipelineVol.Handle != 0;
                if (leanOk && volOk)
                    return;
            }

            EnsureDeferredLightClusteredSpvs();
            // Re-read after possible compile.
            mtime = File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0;
            volMtime = File.Exists(volPath) ? File.GetLastWriteTimeUtc(volPath).Ticks : 0;

            _halClusterLightPipeline?.Dispose();
            _halClusterLightPipelineVol?.Dispose();
            _halClusterLightPipelineVol = null;
            _clusterLightPipelineVol = default;

            var fragCode = VulkanShaderCompiler.LoadShaderBytes("deferred_light_clustered.frag.spv");
            var lightPush = new[] { new Vivid3D.Graphics.PushConstantRangeDesc { Stages = Vivid3D.Graphics.ShaderStage.Compute | Vivid3D.Graphics.ShaderStage.Fragment, Offset = 0, Size = (uint)sizeof(ClusterPushConstants) } };
            var lightLayouts = new[] { _clusteredGLayout, _clusterDataLayout, _shadowDescriptorSetLayout };
            _halClusterLightPipeline = CreateGraphicsPipeline(
                VulkanShaderCompiler.LoadShaderBytes("fullscreen.vert.spv"), fragCode,
                lightLayouts, 1, false, false, lightPush);
            _clusterLightPipeline = ((PipelineStateVK)_halClusterLightPipeline).VkPipeline;

            if (File.Exists(volPath))
            {
                var fragVol = VulkanShaderCompiler.LoadShaderBytes("deferred_light_clustered_vol.frag.spv");
                _halClusterLightPipelineVol = CreateGraphicsPipeline(
                    VulkanShaderCompiler.LoadShaderBytes("fullscreen.vert.spv"), fragVol,
                    lightLayouts, 1, false, false, lightPush);
                _clusterLightPipelineVol = ((PipelineStateVK)_halClusterLightPipelineVol).VkPipeline;
            }

            // Snapshot after loads — Compile/Load rewrite the SPV and must not look dirty next frame.
            _clusterLightFragSpvMtime = File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0;
            _clusterLightVolFragSpvMtime = File.Exists(volPath) ? File.GetLastWriteTimeUtc(volPath).Ticks : 0;
        }

        private int _lastWidth, _lastHeight;
        private int _bypassHiZFrames = 0;
        private Matrix4 _prevView = Matrix4.Identity;

        private Vivid3D.Graphics.DescriptorSetLayout[] WrapDescriptorLayouts(params DescriptorSetLayout[] layouts)
        {
            var wrapped = new Vivid3D.Graphics.DescriptorSetLayout[layouts.Length];
            for (int i = 0; i < layouts.Length; i++)
                wrapped[i] = DescriptorSetLayoutVK.WrapExisting(_rt.Context, layouts[i]);
            return wrapped;
        }

        private Vivid3D.Graphics.PipelineState CreateComputePipeline(
            byte[] code,
            DescriptorSetLayout[] setLayouts,
            Vivid3D.Graphics.PushConstantRangeDesc[]? pushConstants = null)
        {
            using var module = Graphics!.CreateShaderModule(code);
            return Graphics.CreateComputePipeline(new Vivid3D.Graphics.ComputePipelineDesc
            {
                CS = module,
                SetLayouts = WrapDescriptorLayouts(setLayouts),
                PushConstants = pushConstants
            });
        }

        private Vivid3D.Graphics.PipelineState CreateGraphicsPipeline(
            byte[] vertCode,
            byte[] fragCode,
            DescriptorSetLayout[] setLayouts,
            uint colorAttachmentCount,
            bool depthTest,
            bool depthWrite,
            Vivid3D.Graphics.PushConstantRangeDesc[]? pushConstants = null,
            bool writeAlpha = true,
            bool additiveBlend = true,
            Format colorFormat = Format.R16G16B16A16Sfloat,
            Vivid3D.Graphics.VertexLayout vertexLayout = default,
            Vivid3D.Graphics.CullMode? cull = null,
            Vivid3D.Graphics.PolygonMode polygonMode = Vivid3D.Graphics.PolygonMode.Fill,
            Vivid3D.Graphics.GPUFormat[]? colorFormats = null,
            Vivid3D.Graphics.BlendState[]? colorBlends = null,
            Vivid3D.Graphics.CompareOp depthCompare = Vivid3D.Graphics.CompareOp.LessOrEqual,
            bool? hasDepthAttachment = null,
            bool dynamicDepthCull = false,
            int sampleCount = 1,
            Vivid3D.Graphics.PrimitiveTopology topology = Vivid3D.Graphics.PrimitiveTopology.TriangleList,
            bool depthBiasEnable = false,
            float depthBiasConstant = 0f,
            float depthBiasSlope = 0f,
            bool disableDepthClip = false)
        {
            using var vertModule = Graphics!.CreateShaderModule(vertCode);
            using var fragModule = Graphics.CreateShaderModule(fragCode);
            var blend = additiveBlend ? Vivid3D.Graphics.BlendState.Additive : Vivid3D.Graphics.BlendState.Opaque;
            blend.WriteA = writeAlpha;
            if (colorFormat == Format.R32Sfloat)
            {
                blend.WriteG = false;
                blend.WriteB = false;
                blend.WriteA = false;
            }

            if (colorFormats == null)
            {
                colorFormats = new Vivid3D.Graphics.GPUFormat[colorAttachmentCount];
                Array.Fill(colorFormats, VulkanConversions.FromVk(colorFormat));
            }

            // Integer / unblended attachment formats cannot enable blending (VUID-renderPass-06062).
            bool anyIntegerColor = false;
            for (int i = 0; i < colorFormats.Length; i++)
            {
                var f = colorFormats[i];
                if (f is Vivid3D.Graphics.GPUFormat.R32G32Uint
                    or Vivid3D.Graphics.GPUFormat.R32Uint
                    or Vivid3D.Graphics.GPUFormat.R8Uint
                    or Vivid3D.Graphics.GPUFormat.R32G32B32A32Sint)
                {
                    anyIntegerColor = true;
                    break;
                }
            }
            if (anyIntegerColor)
                blend = Vivid3D.Graphics.BlendState.Opaque;

            // Depth format must match the bound VkRenderingInfo depth view even when depth test is off
            // (e.g. editor gizmos). Fullscreen passes without depth pass hasDepthAttachment: false.
            bool declareDepth = hasDepthAttachment ?? depthTest;

            // Only pipelines that call SetGraphicsDepthCullState after bind may declare these
            // as dynamic (VUID-07840). Others keep static cull/depth (VUID-08608).
            var dynamicFlags = Vivid3D.Graphics.DynamicStateFlags.None;
            if (dynamicDepthCull && _rt.Context.SupportsExtendedDynamicState)
            {
                dynamicFlags = Vivid3D.Graphics.DynamicStateFlags.DepthTest
                    | Vivid3D.Graphics.DynamicStateFlags.DepthWrite
                    | Vivid3D.Graphics.DynamicStateFlags.CullMode;
            }

            return Graphics.CreateGraphicsPipeline(new Vivid3D.Graphics.GraphicsPipelineDesc
            {
                VS = vertModule,
                FS = fragModule,
                SetLayouts = WrapDescriptorLayouts(setLayouts),
                PushConstants = pushConstants,
                VertexLayout = vertexLayout,
                ColorFormats = colorFormats,
                ColorBlends = colorBlends,
                DepthFormat = Vivid3D.Graphics.GPUFormat.D32Sfloat,
                HasDepth = declareDepth,
                Blend = blend,
                Cull = cull ?? (depthWrite ? Vivid3D.Graphics.CullMode.Back : Vivid3D.Graphics.CullMode.None),
                DepthCompare = depthCompare,
                DepthTest = depthTest,
                DepthWrite = depthWrite,
                Dynamic = dynamicFlags,
                Topology = topology,
                PolygonMode = polygonMode,
                DepthBiasEnable = depthBiasEnable,
                DepthBiasConstant = depthBiasConstant,
                DepthBiasSlope = depthBiasSlope,
                DisableDepthClip = disableDepthClip,
                FrontFace = Vivid3D.Graphics.FrontFace.CounterClockwise,
                SampleCount = sampleCount > 0 ? sampleCount : 1
            });
        }

        public struct InstanceData
        {
            public Matrix4 Model;
            public Matrix4 NormalMatrix;
            public Matrix4 PrevModel;
            public uint    MeshIndex;
            public uint    MaterialIndex;
            public ulong   VertexAddress;
            public ulong   PrevVertexAddress;
            public ulong   Flags; 
        }

        /// <summary>Bit0 = skeletal (alpha-test exemption). Bit1 = skip environment mapping.
        /// Bit2 = moving (rain puddles skip these pixels until the node has settled).
        /// Metallic is no longer overwritten for skeletal — characters receive IBL like static meshes.</summary>
        public const ulong InstanceFlagSkeletal = 1uL;
        public const ulong InstanceFlagSkipEnvMapping = 2uL;
        public const ulong InstanceFlagMoving = 4uL;
        /// <summary>GraphNode.IsStatic — eligible for permanent DEVICE_LOCAL BVH forest.</summary>
        public const ulong InstanceFlagStatic = 8uL;
        public const ulong InstanceFlagShadowCaster = 16uL;
        /// <summary>World-baked static merge group. The model stays identity; do not patch it from an entity.</summary>
        public const ulong InstanceFlagMergedBatch = 32uL;
        /// <summary>GraphNode.RenderInBloom is off: vis_resolve marks the pixel (alpha 0.5) so the bloom prefilter skips it.</summary>
        public const ulong InstanceFlagNoBloom = 64uL;

        public static ulong PackInstanceFlags(in ERenderable renderable)
        {
            ulong flags = 0;
            if (renderable.IsSkeletal)
                flags |= InstanceFlagSkeletal;
            // Under PBR sky, never skip env probes — otherwise characters stay black with sun directional off.
            if (!renderable.EnvironmentMapping && !GameRenderer.UsesPbrSky)
                flags |= InstanceFlagSkipEnvMapping;
            if (renderable.IsMoving)
                flags |= InstanceFlagMoving;
            if (renderable.IsStatic)
                flags |= InstanceFlagStatic;
            if (renderable.CastShadows)
                flags |= InstanceFlagShadowCaster;
            if (renderable.ExcludeFromBloom)
                flags |= InstanceFlagNoBloom;
            return flags;
        }

        /// <summary>Static non-skeletal instances go in the permanent BVH forest.</summary>
        public static bool IsBvhStaticInstance(ulong flags)
            => (flags & InstanceFlagStatic) != 0 && (flags & InstanceFlagSkeletal) == 0;

        [StructLayout(LayoutKind.Sequential)]
        public struct ShadowPushConstants
        {
            public Matrix4 Model;
            public Matrix4 View;
            public Matrix4 Proj;
            public Vector3 LightPos;
            public float FarPlane;
            public ulong VertexAddress;
            public int AlbedoMapIdx;
            public int LightType;
            public Vector4 AlbedoColor;
            public int VsmTilePass;
            public uint VsmVirtTileXY;      // low 16 = tile X, high 16 = tile Y
            public uint VsmVirtualParams; // low 16 = virtual res, high 16 = tiles per axis
            /// <summary>0 = opaque (write white T), 1 = transparent tinted transmittance.</summary>
            public int TranslucentCaster;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ShadowIndirectInstance
        {
            public Matrix4 Model;
            public ulong VertexAddress;
            public int AlbedoMapIdx;
            public int Pad;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ShadowIndirectPush
        {
            public Matrix4 View;
            public Matrix4 Proj;
            public Vector3 LightPos;
            public float FarPlane;
            public int LightType;
            // Point-light cube face axis (unit). Zero for spot and directional maps.
            public float FaceX;
            public float FaceY;
            public float FaceZ;
        }

        public static uint PackVsmVirtTileXY(uint x, uint y) => x | (y << 16);
        public static uint PackVsmVirtualParams(uint virtualRes, uint tilesXY) => virtualRes | (tilesXY << 16);

        public struct VisPushConstants
        {
            public Matrix4 ViewProj;
            public Matrix4 View;
            public Matrix4 PrevViewProj;
            /// <summary>World clip plane (ax+by+cz+d). Keep fragments with dot(P,plane) &gt;= 0. xyz=0 disables.</summary>
            public Vector4 ClipPlane;
        }

        public struct EditorSelectionDepthPushConstants
        {
            public Matrix4 ViewProj;
            public Matrix4 View;
        }

        private static VulkanRasterManager? _instance;

        /// <summary>
        /// Primary raster manager for the active SceneView RT. Prefer <see cref="FindForRt"/> when
        /// you know the RT; this property never invents a second manager for an RT that already has one.
        /// </summary>
        public static VulkanRasterManager Instance
        {
            get
            {
                if (_instance != null)
                    return _instance;
                lock (_instances)
                {
                    if (_instance != null)
                        return _instance;
                    if (_instances.Count > 0)
                        return _instance = _instances[0];
                }

                var rt = VulkanRTManager.Current
                    ?? throw new InvalidOperationException("VulkanRasterManager.Instance requires VulkanRTManager.Current.");
                return _instance = new VulkanRasterManager(rt);
            }
        }

        /// <summary>Make <paramref name="rm"/> the singleton used by editor helpers (outline, pick, etc.).</summary>
        public static void PromoteInstance(VulkanRasterManager rm)
        {
            if (rm == null) return;
            lock (_instances)
                _instance = rm;
        }

        /// <summary>Raster manager bound to <paramref name="rt"/>, if any (never invents a new one).</summary>
        public static VulkanRasterManager? FindForRt(VulkanRTManager? rt)
        {
            if (rt == null) return null;
            lock (_instances)
            {
                foreach (var rm in _instances)
                {
                    if (ReferenceEquals(rm._rt, rt))
                        return rm;
                }
            }
            return null;
        }

        private static readonly List<VulkanRasterManager> _instances = new List<VulkanRasterManager>();

        public static void InvalidateMeshAll(Mesh mesh)
        {
            VulkanRasterManager[] snapshot;
            lock (_instances)
                snapshot = _instances.ToArray();
            foreach (var rm in snapshot)
                rm.InvalidateMesh(mesh);
        }

        /// <summary>
        /// After CPU <see cref="Mesh.ReplaceGeometry"/> / <see cref="Mesh.SetVertexPositions"/> +
        /// <see cref="VulkanRTManager.UpsertImportedMesh"/>, copy verts into the play-mode
        /// global atlas slot (ECS draws from the atlas, not the per-mesh cache).
        /// Same vertex/index counts only — topology changes should <see cref="InvalidateMeshAll"/>.
        /// </summary>
        public static void UpsertGlobalMeshGeometryAll(Mesh mesh)
        {
            if (mesh == null) return;
            VulkanRasterManager[] snapshot;
            lock (_instances)
                snapshot = _instances.ToArray();
            foreach (var rm in snapshot)
                rm.UpsertGlobalMeshGeometry(mesh);
        }

        /// <summary>
        /// Drop packed atlas entries so a new/loaded scene can re-upload into the same GPU buffers.
        /// Call after GPU idle; in-flight draws must not still read the old packing.
        /// </summary>
        public static void ResetAllGlobalMeshAtlases(bool assumeGpuIdle = false)
        {
            VulkanRasterManager[] snapshot;
            lock (_instances)
                snapshot = _instances.ToArray();
            foreach (var rm in snapshot)
                rm.ResetGlobalMeshAtlas(assumeGpuIdle);
        }

        /// <summary>Skip Hi-Z occlusion for a few frames (toggle / cold start / camera move).</summary>
        public static void BumpHiZBypassAll(int frames = 8)
        {
            VulkanRasterManager[] snapshot;
            lock (_instances)
                snapshot = _instances.ToArray();
            foreach (var rm in snapshot)
                rm._bypassHiZFrames = Math.Max(rm._bypassHiZFrames, frames);
        }

        /// <summary>
        /// After IBL / EnvironmentMap cubes are about to be destroyed: wait GPU work that may
        /// sample them, then rebind skybox + clustered lighting to the dummy cube so descriptor
        /// sets never retain a freed VkImageView across scene reload.
        /// </summary>
        public static void RebindEnvironmentDescriptorsToDummy()
        {
            VulkanRasterManager[] snapshot;
            lock (_instances)
                snapshot = _instances.ToArray();
            foreach (var rm in snapshot)
                rm.RebindEnvironmentDescriptorsToDummyInstance();
        }

        /// <summary>Stop VirtualRender.dll recording before SceneView / raster dispose.</summary>
        public static void SuspendNativeRasterForTeardown()
        {
            try { VirtualRenderNative.SuspendForTeardown(); } catch { }
        }

        private void RebindEnvironmentDescriptorsToDummyInstance()
        {
            try
            {
                WaitForFrameGpuComplete(0);
                WaitForFrameGpuComplete(1);
            }
            catch { /* fences may not exist yet */ }

            _skyboxBoundEnvView[0] = ulong.MaxValue;
            _skyboxBoundEnvView[1] = ulong.MaxValue;
            _rasterDescriptorDirty[0] |= RasterDescriptorDirty.Skybox | RasterDescriptorDirty.ClusteredG;
            _rasterDescriptorDirty[1] |= RasterDescriptorDirty.Skybox | RasterDescriptorDirty.ClusteredG;

            if (_skyboxDescriptorSets[0].Handle != 0)
                UpdateSkyboxDescriptors(0);
            if (_skyboxDescriptorSets[1].Handle != 0)
                UpdateSkyboxDescriptors(1);
            if (_clusteredGDescriptorSets[0].Handle != 0)
                UpdateClusteredGDescriptors(0);
            if (_clusteredGDescriptorSets[1].Handle != 0)
                UpdateClusteredGDescriptors(1);

            _rasterDescriptorDirty[0] &= ~(RasterDescriptorDirty.Skybox | RasterDescriptorDirty.ClusteredG);
            _rasterDescriptorDirty[1] &= ~(RasterDescriptorDirty.Skybox | RasterDescriptorDirty.ClusteredG);
        }

        /// <summary>
        /// Unregister GPU particle emitters and kill live particles on every raster manager.
        /// Call after GPU idle when the scene graph is cleared or replaced.
        /// </summary>
        public static void ResetAllParticleSystems()
        {
            VulkanRasterManager[] snapshot;
            lock (_instances)
                snapshot = _instances.ToArray();
            foreach (var rm in snapshot)
            {
                rm._rainSystem?.Unregister();
                rm.ParticleSystem?.ResetForSceneChange();
            }
        }

        /// <summary>
        /// Destroy point/spot/CSM shadow maps so a scene with fewer lights does not keep
        /// the previous scene's high-water VRAM. Recreated lazily on the next shadow pass.
        /// </summary>
        public static void ResetAllShadowMaps(bool assumeGpuIdle = false)
        {
            VulkanRasterManager[] snapshot;
            lock (_instances)
                snapshot = _instances.ToArray();
            foreach (var rm in snapshot)
                rm.ResetShadowMapsInstance(assumeGpuIdle);
        }

        private void ResetShadowMapsInstance(bool assumeGpuIdle = false)
        {
            if (!assumeGpuIdle)
            {
                try
                {
                    const ulong timeoutNs = 1_500_000_000UL;
                    WaitForFrameGpuComplete(0, timeoutNs);
                    WaitForFrameGpuComplete(1, timeoutNs);
                }
                catch { /* fences may not exist yet */ }
            }

            foreach (var cube in _shadowCubemaps)
            {
                try { DestroyShadowCubemap(cube); } catch { }
            }
            _shadowCubemaps.Clear();

            foreach (var cube in _shadowStaticCubemaps)
            {
                try { DestroyShadowCubemap(cube); } catch { }
            }
            _shadowStaticCubemaps.Clear();

            foreach (var map in _shadow2DMaps)
            {
                try { DestroyShadow2DMap(map); } catch { }
            }
            _shadow2DMaps.Clear();

            foreach (var map in _csmStaticCacheMaps)
            {
                try { DestroyShadow2DMap(map); } catch { }
            }
            _csmStaticCacheMaps.Clear();
            _csmStaticCacheLayouts.Clear();
        }

        /// <summary>
        /// Drop cinematic scrub particle overlays on every raster manager.
        /// Scrub pins must not survive into Play / MP4 export or they draw as
        /// stuck dark quads over wet ground until something else clears them.
        /// </summary>
        public static void ClearAllScrubParticleOverlays()
        {
            VulkanRasterManager[] snapshot;
            lock (_instances)
                snapshot = _instances.ToArray();
            foreach (var rm in snapshot)
                rm.ParticleSystem?.ClearPinnedScrubParticles();
        }

        public void ResetGlobalMeshAtlas(bool assumeGpuIdle = false)
        {
            if (!assumeGpuIdle)
                WaitForGpuIdle();
            lock (_globalMeshToIndex)
            {
                ClearGlobalMeshAtlasCpu();
                _odoMeshToAssetIndex.Clear();
                _odoRegisteredAssets.Clear();
                _odoGroupDataList.Clear();
                _odoClusterDataList.Clear();
                _odoClusterVertexDataList.Clear();
                _odoIndexDataList.Clear();
                _odoStaticBuffersDirty = true;
                _forceResolveBufferRebuild = true;
                _meshDataDirty = true;
                _bypassHiZFrames = Math.Max(_bypassHiZFrames, 4);

                // Shrink peak-grown atlas back to the minimal start size when the scene is cleared.
                if (_maxGlobalVertices > MINIMAL_GLOBAL_VERTICES || _maxGlobalIndices > MINIMAL_GLOBAL_INDICES)
                    ShrinkGlobalMeshAtlasToMinimal(assumeGpuIdle);
            }
        }

        private void ShrinkGlobalMeshAtlasToMinimal(bool assumeGpuIdle = false)
            => ResizeGlobalMeshAtlas(MINIMAL_GLOBAL_VERTICES, MINIMAL_GLOBAL_INDICES, reupload: false, assumeGpuIdle: assumeGpuIdle);

        /// <summary>
        /// After scene bake, drop peak-grown atlas slack back toward used counts (floored at MINIMAL_*).
        /// Call only when the GPU is idle (e.g. deferred AfterPresent) — never mid-Bake.
        /// </summary>
        public void CompactGlobalMeshAtlasIfOversized()
        {
            if (_globalVertexCount <= 0 && _globalIndexCount <= 0)
            {
                if (_maxGlobalVertices > MINIMAL_GLOBAL_VERTICES || _maxGlobalIndices > MINIMAL_GLOBAL_INDICES)
                    ShrinkGlobalMeshAtlasToMinimal();
                return;
            }

            int fitV = Math.Max(MINIMAL_GLOBAL_VERTICES, NextAtlasCapacity(MINIMAL_GLOBAL_VERTICES, _globalVertexCount));
            int fitI = Math.Max(MINIMAL_GLOBAL_INDICES, NextAtlasCapacity(MINIMAL_GLOBAL_INDICES, _globalIndexCount));
            // Only shrink when at least ~2× oversized to avoid thrash on tiny loads.
            if (fitV >= _maxGlobalVertices / 2 && fitI >= _maxGlobalIndices / 2)
                return;
            if (fitV >= _maxGlobalVertices && fitI >= _maxGlobalIndices)
                return;

            global::Vivid3D.Core.EngineDiagnostics.LogVerbose(
                $"[VulkanRaster] Compacting mesh atlas {_maxGlobalVertices:N0}/{_maxGlobalIndices:N0} → {fitV:N0}/{fitI:N0} (used {_globalVertexCount:N0}/{_globalIndexCount:N0})");
            ResizeGlobalMeshAtlas(Math.Min(fitV, _maxGlobalVertices), Math.Min(fitI, _maxGlobalIndices), reupload: true);
        }

        private void ResizeGlobalMeshAtlas(int newV, int newI, bool reupload, bool assumeGpuIdle = false)
        {
            if (newV >= _maxGlobalVertices && newI >= _maxGlobalIndices && newV == _maxGlobalVertices && newI == _maxGlobalIndices)
                return;

            Vivid3D.Graphics.GPUBuffer? newVerts = null;
            Vivid3D.Graphics.GPUBuffer? newIndices = null;
            try
            {
                if (!assumeGpuIdle)
                    WaitForGpuIdle();
                newVerts = CreateBuffer(
                    (ulong)newV * (ulong)sizeof(RTVertex),
                    BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit | BufferUsageFlags.VertexBufferBit | BufferUsageFlags.ShaderDeviceAddressBit,
                    MemoryPropertyFlags.DeviceLocalBit,
                    "atlas.GlobalVertices");
                newIndices = CreateBuffer(
                    (ulong)newI * 4ul,
                    BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit | BufferUsageFlags.IndexBufferBit | BufferUsageFlags.ShaderDeviceAddressBit,
                    MemoryPropertyFlags.DeviceLocalBit,
                    "atlas.GlobalIndices");
            }
            catch (Exception ex)
            {
                newVerts?.Dispose();
                newIndices?.Dispose();
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[VulkanRaster] Mesh atlas resize skipped: {ex.Message}");
                return;
            }

            var live = reupload ? new List<Mesh>(_globalMeshes) : null;
            _globalVertexBuffer?.Dispose();
            _globalIndexBuffer?.Dispose();
            _globalVertexBuffer = newVerts;
            _globalIndexBuffer = newIndices;
            _maxGlobalVertices = newV;
            _maxGlobalIndices = newI;
            ClearGlobalMeshAtlasCpu();

            if (live != null)
            {
                foreach (var mesh in live)
                    GetOrRegisterMeshGlobal(mesh);
                _forceResolveBufferRebuild = true;
                _meshDataDirty = true;
                _bypassHiZFrames = Math.Max(_bypassHiZFrames, 4);
            }

            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[VulkanRaster] Resized global mesh atlas to {newV:N0} verts / {newI:N0} indices.");
        }

        private void ClearGlobalMeshAtlasCpu()
        {
            _globalMeshToIndex.Clear();
            _globalMeshData.Clear();
            _globalMeshIndexCounts.Clear();
            _globalMeshes.Clear();
            _globalVertexCount = 0;
            _globalIndexCount = 0;
        }

        public void InvalidateMesh(Mesh mesh)
        {
            lock (_globalMeshToIndex)
            {
                _globalMeshToIndex.Remove(mesh);
                if (mesh.LodGroup != null)
                {
                    foreach (var lodMesh in mesh.LodGroup.Levels)
                        _globalMeshToIndex.Remove(lodMesh);
                }
                if (mesh.OdoAsset is { IsValid: true })
                {
                    _globalMeshToIndex.Remove(mesh);
                }

                _odoMeshToAssetIndex.Clear();
                _odoRegisteredAssets.Clear();
                _odoGroupDataList.Clear();
                _odoClusterDataList.Clear();
                _odoClusterVertexDataList.Clear();
                _odoIndexDataList.Clear();
                _odoStaticBuffersDirty = true;
                _odoGroupDataBuffer?.Dispose();
                _odoGroupDataBuffer = null;
                _odoClusterDataBuffer?.Dispose();
                _odoClusterDataBuffer = null;
                _odoClusterVertexBuffer?.Dispose();
                _odoClusterVertexBuffer = null;
                _odoIndexBuffer?.Dispose();
                _odoIndexBuffer = null;
                LastOdoRegisteredClusterCount = 0;
            }
        }

        /// <summary>
        /// Re-copy an already-registered mesh's vertices into the global atlas (in place).
        /// Requires matching vertex/index counts; otherwise drops the atlas entry.
        /// </summary>
        public void UpsertGlobalMeshGeometry(Mesh mesh)
        {
            if (mesh == null || _globalVertexBuffer == null || _rt == null)
                return;
            if (System.Threading.Thread.CurrentThread.ManagedThreadId != _mainThreadId)
                return;

            uint vCount = (uint)mesh.Vertices.Length;
            uint iCount = (uint)mesh.Indices.Length;
            if (vCount == 0 || iCount == 0)
                return;

            MeshData meshData;
            uint atlasIndexCount;
            lock (_globalMeshToIndex)
            {
                if (!TryGetGlobalMeshEntry(mesh, out uint meshIdx, out meshData, out atlasIndexCount))
                    return;

                if (atlasIndexCount != iCount)
                {
                    InvalidateMesh(mesh);
                    return;
                }

                int idx = (int)meshIdx;
                uint nextVOffset = (idx + 1 < _globalMeshData.Count)
                    ? _globalMeshData[idx + 1].VertexOffset
                    : (uint)_globalVertexCount;
                uint slotVerts = nextVOffset - meshData.VertexOffset;
                if (slotVerts != vCount)
                {
                    InvalidateMesh(mesh);
                    return;
                }
            }

            if (!_rt.TryGetCachedMesh(mesh, out var res) || res.VertexBuffer == null)
                return;

            _rt.ExecuteOneTimeCommands(cmd =>
            {
                var vRegion = new BufferCopy
                {
                    SrcOffset = 0,
                    DstOffset = (ulong)meshData.VertexOffset * (ulong)sizeof(RTVertex),
                    Size = (ulong)vCount * (ulong)sizeof(RTVertex)
                };
                Hal(cmd).CopyBuffer(
                    HalBuffer(res.VertexBuffer, Vivid3D.Graphics.GPUBufferUsage.Staging),
                    _globalVertexBuffer!,
                    vRegion.SrcOffset, vRegion.DstOffset, vRegion.Size);

                var barrier = new Vivid3D.Graphics.Barrier
                {
                    Buffer = _globalVertexBuffer,
                    Before = Vivid3D.Graphics.ResourceState.TransferDst,
                    After = Vivid3D.Graphics.ResourceState.ShaderRead,
                    SrcStages = Vivid3D.Graphics.PipelineStageMask.Transfer,
                    DstStages = Vivid3D.Graphics.PipelineStageMask.AllCommands
                };
                Hal(cmd).PipelineBarrier(new[] { barrier });
            });
        }


        public static void QueueUserMaterialPipelineBuildAll(UserMaterial userMat)
        {
            lock (_instances)
            {
                foreach (var rm in _instances)
                {
                    rm.QueueUserMaterialPipelineBuild(userMat);
                }
            }
        }

        public static void NotifyRenderTargetsRecreated(VulkanRTManager? sourceRt = null)
        {
            lock (_instances)
            {
                foreach (var rm in _instances)
                {
                    // Only notify the raster manager(s) that are bound to the RT that changed.
                    // If no sourceRt is provided, broadcast to all (legacy behaviour).
                    if (sourceRt == null || rm._rt == sourceRt)
                    {
                        rm.OnRenderTargetsRecreated();
                    }
                }
            }
        }

        /// <summary>
        /// Sync froxel residency on every live RT after EnableVolumetricFog changes.
        /// Must not run mid-frame from inside RenderECS (see EnsureFroxelsMatchVolumetricSetting).
        /// </summary>
        public static void SyncFroxelsForVolumetricSetting()
        {
            VulkanRasterManager[] snapshot;
            lock (_instances)
                snapshot = _instances.ToArray();
            var seen = new HashSet<VulkanRTManager>();
            foreach (var rm in snapshot)
            {
                var rt = rm._rt;
                if (rt == null || !seen.Add(rt))
                    continue;
                try { rt.EnsureFroxelsMatchVolumetricSetting(); }
                catch (Exception ex)
                {
                    Console.WriteLine($"[VulkanRaster] Froxel sync failed: {ex.Message}");
                }
            }
        }

        public void OnRenderTargetsRecreated()
        {
            // Play → fullscreen recreates targets while the previous editor frame's CBs
            // (including early-shadow) may still be pending. Descriptor writes must wait.
            WaitForFrameGpuComplete(0);
            WaitForFrameGpuComplete(1);

            ResetRenderTargetLayoutTracking();
            _volHistoryValid = false;
            _volLastCamValid = false;
            _froxelHistoryLayout = ImageLayout.Undefined;
            _clustersGenerated = false;
            _bypassHiZFrames = 2;
            _shadowIndirectSlotValid[0] = false;
            _shadowIndirectSlotValid[1] = false;
            _rasterDescriptorDirty[0] = RasterDescriptorDirty.Bloom | RasterDescriptorDirty.ClusteredG | RasterDescriptorDirty.Skybox | RasterDescriptorDirty.VRS;
            _rasterDescriptorDirty[1] = RasterDescriptorDirty.Bloom | RasterDescriptorDirty.ClusteredG | RasterDescriptorDirty.Skybox | RasterDescriptorDirty.VRS;
            _resolveBufferValidMask = 0;
            _clusterDataValidMask = 0;
            _lastWidth = _rt.RenderWidth;
            _lastHeight = _rt.RenderHeight;
            InitClusteredPipelines();
            UpdateHiZDescriptorSets();
            EnsureSceneMsaaVisPipelines();
            UpdateResolveDescriptorSet(0);
            UpdateResolveDescriptorSet(1);
            UpdateClusteredGDescriptors(0);
            UpdateClusteredGDescriptors(1);
            UpdateVRSDescriptorSet(0);
            UpdateVRSDescriptorSet(1);
            UpdateSkyboxDescriptors(0);
            UpdateSkyboxDescriptors(1);
            _lastRenderTargetEpoch = _rt.RenderTargetEpoch;
            // Play → fullscreen keeps the shadow cube images, but a resize can leave them
            // undefined while the face bits still say "held". The next pass must refill.
            InvalidatePointSplitFaces();
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[VulkanRaster] Reset layout tracking and descriptors after render target recreation.");
        }

        private void ResetRenderTargetLayoutTracking()
        {
            // Match post-Create* initial layouts from VulkanRTManager.Resize().
            _renderColorLayout = ImageLayout.General;
            _mainAlbedoLayout = ImageLayout.General;
            _mainNormalLayout = ImageLayout.General;
            _mainVelocityLayout = ImageLayout.General;
            _mainVisLayout = ImageLayout.General;
            _mainDepthLayout = ImageLayout.ShaderReadOnlyOptimal;
            _mainVisMsaaLayout = ImageLayout.Undefined;
            _mainDepthMsaaLayout = ImageLayout.Undefined;
            _froxelImageLayout = ImageLayout.General;
            _froxelBlurredLayout = ImageLayout.ShaderReadOnlyOptimal;
        }

        private int _staticMeshCount = 0;
        private DateTime _lastReportTime = DateTime.Now;
        private int _lastFrameStaticMeshCount = 0;

        public VulkanRasterManager(Vivid3D.Graphics.IRenderContext renderContext)
            : this(renderContext, minimalToolPreview: false)
        {
        }

        public VulkanRasterManager(Vivid3D.Graphics.IRenderContext renderContext, bool minimalToolPreview)
            : this(renderContext, minimalToolPreview, enableParticles: false)
        {
        }

        public VulkanRasterManager(Vivid3D.Graphics.IRenderContext renderContext, bool minimalToolPreview, bool enableParticles)
        {
            _renderContext = renderContext ?? throw new ArgumentNullException(nameof(renderContext));
            if (renderContext is not VulkanRTManager rt)
                throw new ArgumentException("VulkanRasterManager currently requires a VulkanRTManager IRenderContext.", nameof(renderContext));

            Graphics = GraphicsHal.IsInitialized ? GraphicsHal.API : rt.Graphics;
            lock (_instances)
            {
                _instances.Add(this);
                // Only claim the singleton when none exists. Embedded previews create managers while
                // VulkanRTManager.Current temporarily points at their RT — claiming here stole
                // Instance from SceneView and made outline/pick/god-ray helpers race (flicker).
                // SceneView always PromoteInstance on its render path.
                if (_instance == null)
                    _instance = this;
            }
            _rt = rt;
            _lastRenderTargetEpoch = rt.RenderTargetEpoch;
            _vk = rt.Context.Vk;
            _device = rt.Context.Device;

            if (Graphics is not GraphicsAPIVK graphicsVk)
                throw new InvalidOperationException("VulkanRasterManager requires the Vulkan Graphics HAL.");

            // Explicit flag from owning GameRenderer — never infer from ambient Current
            // (Bake can run before Current points at this renderer).
            _minimalToolPreview = minimalToolPreview;
            _enableParticles = enableParticles;
            // Always start small; EnsureGlobalMeshCapacity grows toward MAX_* on demand.
            _maxGlobalVertices = MINIMAL_GLOBAL_VERTICES;
            _maxGlobalIndices = MINIMAL_GLOBAL_INDICES;
            {
                ulong atlasBytes = (ulong)_maxGlobalVertices * (ulong)sizeof(RTVertex)
                    + (ulong)_maxGlobalIndices * 4ul;
                MemDiag.Checkpoint($"RasterManager.ctor begin minimal={_minimalToolPreview} particles={_enableParticles} rt={_rt.RenderWidth}x{_rt.RenderHeight}");
                MemDiag.Note($"RasterManager atlas plan: {_maxGlobalVertices:N0} verts / {_maxGlobalIndices:N0} indices (~{MemDiag.FormatMb((long)atlasBytes)}) grow-on-demand cap {MAX_GLOBAL_VERTICES:N0}/{MAX_GLOBAL_INDICES:N0}");
                ulong atlasMb = atlasBytes / (1024ul * 1024ul);
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose(
                    $"[VulkanRasterManager] Mesh atlas start: {_maxGlobalVertices} verts / {_maxGlobalIndices} indices (~{atlasMb} MB; grows to {MAX_GLOBAL_VERTICES:N0}/{MAX_GLOBAL_INDICES:N0})");
            }

            rt.EnsureDeferredGBufferSynced();

            // Raster owns private HAL pools so command recording is independent from RT.
            // Shadow CBs use a dedicated pool so an EngineJobSystem worker can record them
            // while this thread prepares MSAA resources (pools must not be shared across threads).
            _halCommandPool = Graphics.CreateCommandPool(Vivid3D.Graphics.QueueKind.Graphics);
            _halShadowCommandPool = Graphics.CreateCommandPool(Vivid3D.Graphics.QueueKind.Graphics);
            _halComputeCommandPool = Graphics.CreateCommandPool(Vivid3D.Graphics.QueueKind.Compute);

            for (int i = 0; i < 2; i++)
            {
                _halCommandBuffers[i] = _halCommandPool.AllocatePrimary();
                _halShadowCommandBuffers[i] = _halShadowCommandPool.AllocatePrimary();
                _halComputeCommandBuffers[i] = _halComputeCommandPool.AllocatePrimary();
                _halRenderFences[i] = Graphics.CreateFence(new Vivid3D.Graphics.FenceDesc { Signaled = true });
                _halShadowFences[i] = Graphics.CreateFence(new Vivid3D.Graphics.FenceDesc { Signaled = true });
                _halComputeFences[i] = Graphics.CreateFence(new Vivid3D.Graphics.FenceDesc { Signaled = true });
                _renderFences[i] = ((FenceVK)_halRenderFences[i]).Handle;
                _computeFences[i] = ((FenceVK)_halComputeFences[i]).Handle;
                _shadowCbRecorded[i] = false;
            }
 
            _lastWidth = _rt.RenderWidth;
            _lastHeight = _rt.RenderHeight;

            // Initialize Global Buffers for Visibility Resolve
            _globalVertexBuffer = CreateBuffer(
                (ulong)_maxGlobalVertices * (ulong)sizeof(RTVertex), 
                BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit | BufferUsageFlags.VertexBufferBit | BufferUsageFlags.ShaderDeviceAddressBit, 
                MemoryPropertyFlags.DeviceLocalBit,
                "atlas.GlobalVertices");
            
            _globalIndexBuffer = CreateBuffer(
                (ulong)_maxGlobalIndices * 4ul, 
                BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferSrcBit | BufferUsageFlags.TransferDstBit | BufferUsageFlags.IndexBufferBit | BufferUsageFlags.ShaderDeviceAddressBit, 
                MemoryPropertyFlags.DeviceLocalBit,
                "atlas.GlobalIndices");

            MemDiag.Checkpoint("RasterManager after mesh atlas buffers");

            _meshDataBuffer = CreateBuffer(16, BufferUsageFlags.StorageBufferBit, MemoryPropertyFlags.DeviceLocalBit | MemoryPropertyFlags.HostVisibleBit, "vis.MeshData");
            // Start at InstancePoolMinCapacity; EnsureInstancePoolGpuCapacity grows with sizeof.
            int inst0 = InstancePoolMinCapacity;
            for (int i = 0; i < 2; i++)
            {
                _instanceDataBuffers[i]   = CreateBuffer((ulong)(inst0 * sizeof(InstanceData)), BufferUsageFlags.StorageBufferBit, MemoryPropertyFlags.DeviceLocalBit | MemoryPropertyFlags.HostVisibleBit, "vis.InstanceData");
                _instanceVertexBuffers[i] = CreateBuffer((ulong)(inst0 * sizeof(InstanceVertexData)), BufferUsageFlags.StorageBufferBit | BufferUsageFlags.VertexBufferBit, MemoryPropertyFlags.DeviceLocalBit | MemoryPropertyFlags.HostVisibleBit, "vis.InstanceVertex");
                _culledInstanceBuffers[i] = CreateBuffer((ulong)(inst0 * sizeof(CulledInstanceData)), BufferUsageFlags.StorageBufferBit | BufferUsageFlags.VertexBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, "vis.CulledInstance");
                _indirectDrawBuffers[i]   = CreateBuffer((ulong)(inst0 * 20), BufferUsageFlags.StorageBufferBit | BufferUsageFlags.IndirectBufferBit, MemoryPropertyFlags.DeviceLocalBit | MemoryPropertyFlags.HostVisibleBit, "vis.IndirectDraw");
                _meshBoundsBuffers[i]     = CreateBuffer((ulong)(inst0 * 48), BufferUsageFlags.StorageBufferBit, MemoryPropertyFlags.DeviceLocalBit | MemoryPropertyFlags.HostVisibleBit, "vis.MeshBounds");
                _meshletSphereBuffers[i]  = CreateBuffer((ulong)(inst0 * 16), BufferUsageFlags.StorageBufferBit, MemoryPropertyFlags.DeviceLocalBit | MemoryPropertyFlags.HostVisibleBit, "vis.MeshletSphere");
                _materialDataBuffers[i]   = CreateBuffer((ulong)(inst0 * 64), BufferUsageFlags.StorageBufferBit, MemoryPropertyFlags.DeviceLocalBit | MemoryPropertyFlags.HostVisibleBit, "vis.MaterialData");
                _resolveDataBuffers[i]    = CreateBuffer((uint)sizeof(ResolveData), BufferUsageFlags.UniformBufferBit, MemoryPropertyFlags.DeviceLocalBit | MemoryPropertyFlags.HostVisibleBit, "vis.ResolveData");
                _cullCounterBuffers[i]    = CreateBuffer(4, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit, MemoryPropertyFlags.DeviceLocalBit | MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, "vis.CullCounter");
            }

            InitPipeline();
            if (!_minimalToolPreview)
                InitHalfResPipelines();
            InitResolvePipeline();
            if (!_minimalToolPreview)
                InitTerrainPipeline();
            InitVisPipeline();
            InitCullPipeline();
            InitGpuBvhCullPipeline();
            InitClusterLodPipeline();
            MemDiag.Checkpoint("RasterManager after InitCullPipeline");
            // ODO pipelines/descriptors are expensive and currently unused (OdoRuntimeEnabled=false).
            // Creating them still let UploadOdoFrameBuffers write ODO descriptor sets every frame and crash.
            if (!_minimalToolPreview && GameRenderer.OdoRuntimeEnabled)
            {
                InitOdoPipelines();
                InitOdoGpuProfiling();
            }
            InitClusteredPipelines();
            MemDiag.Checkpoint("RasterManager after InitClusteredPipelines");
            // Cold start has no previous-frame Hi-Z. Without a bypass window, GPU cull can
            // incorrectly reject large floor/plane triangles as screen-space tiles until the
            // user moves the camera (which sets BypassDepthFilter).
            _bypassHiZFrames = Math.Max(_bypassHiZFrames, 8);
            if (!_minimalToolPreview)
            {
                InitGtaoPipeline();
                InitEmissiveBloomPipelines();
            }
            InitToneMapPipeline();

            if (!_minimalToolPreview || _enableParticles)
            {
                // Near-zero hint — GPU pools allocate lazy and grow/shrink on demand (hard cap 262k).
                uint particleCap = _minimalToolPreview ? 1_024u : 1_024u;
                MemDiag.Note($"RasterManager creating ParticleSystemManager maxParticles={particleCap} (GPU pools lazy, grow/shrink)");
                _particleSystem = new ParticleSystemManager(rt.Context, maxParticles: particleCap, maxSpawnRequests: 1024, maxAliveIndices: particleCap);
                _starField = new StarFieldRenderer(rt.Context);
                StarFieldRenderer.Current = _starField;
                MemDiag.Checkpoint("RasterManager after ParticleSystemManager");
                _rainGpu = new RainWeatherGpu(rt);
                // Create Build / GamePlayer never hit ShareRainGpu or SceneView Activate — without
                // this, RainWeatherGpu.Current stays null and puddle height/wet state can bind the
                // wrong (or no) GPU while RecordPuddle still runs via Current?.RasterManager fallback.
                RainWeatherGpu.Activate(_rainGpu);
                _rainSystem = new RainWeatherSystem();
            }

            InitGridPipeline();
            InitWaterPipeline();
            UpdateResolveDescriptorSet(0);
            TryInitRustRasterVulkan();
            MemDiag.Checkpoint("RasterManager.ctor END");
            MemDiag.DumpNamedTotals("RasterManager.ctor END");
        }

        /// <summary>Compatibility ctor for call sites that still construct with VulkanRTManager.</summary>
        public VulkanRasterManager(VulkanRTManager rt, bool minimalToolPreview = false, bool enableParticles = false)
            : this((Vivid3D.Graphics.IRenderContext)rt, minimalToolPreview, enableParticles) { }

        public void WaitForGpuIdle()
        {
            // Bounded — infinite WaitFence hung AMD drivers during scene replace.
            const ulong timeoutNs = 1_500_000_000UL;
            if (!WaitForFrameGpuComplete(0, timeoutNs))
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[VulkanRaster] WaitForGpuIdle: render fence 0 timed out");
            if (!WaitForFrameGpuComplete(1, timeoutNs))
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[VulkanRaster] WaitForGpuIdle: render fence 1 timed out");
            _rt.Context.SafeDeviceWaitIdle();
        }

        private static ImageView HalImageView(Vivid3D.Graphics.TextureView view)
            => new ImageView((ulong)(long)view.NativeHandle);

        private static Vivid3D.Graphics.RenderAttachment HalAttachment(
            Vivid3D.Graphics.TextureView view,
            Vivid3D.Graphics.ResourceState state,
            Vivid3D.Graphics.LoadOp load,
            Vivid3D.Graphics.StoreOp store,
            Vivid3D.Graphics.ClearValue clear = default)
            => new Vivid3D.Graphics.RenderAttachment
            {
                View = view,
                ViewHandle = view.NativeHandle,
                State = state,
                Load = load,
                Store = store,
                Clear = clear
            };

        private void InitPipeline()
        {
            // Descriptor Set Layout for PBR Textures (Set 0)
            var bindings = stackalloc DescriptorSetLayoutBinding[5];
            for (int i = 0; i < 5; i++)
            {
                bindings[i] = new DescriptorSetLayoutBinding
                {
                    Binding = (uint)i,
                    DescriptorType = DescriptorType.CombinedImageSampler,
                    DescriptorCount = 1,
                    StageFlags = ShaderStageFlags.FragmentBit,
                    PImmutableSamplers = null
                };
            }

            var layoutInfo = new DescriptorSetLayoutCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount = 5,
                PBindings = bindings
            };

            _vk.CreateDescriptorSetLayout(_device, &layoutInfo, null, out _descriptorSetLayout);

            // Descriptor Set Layout for Global Data / Lights (Set 1)
            var globalBinding = new DescriptorSetLayoutBinding
            {
                Binding = 0,
                DescriptorType = DescriptorType.StorageBuffer,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.FragmentBit,
                PImmutableSamplers = null
            };

            var globalFlags = DescriptorBindingFlags.UpdateAfterBindBit;
            var globalBindingFlagsInfo = new DescriptorSetLayoutBindingFlagsCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutBindingFlagsCreateInfo,
                BindingCount = 1,
                PBindingFlags = &globalFlags
            };

            var globalLayoutInfo = new DescriptorSetLayoutCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                PNext = &globalBindingFlagsInfo,
                BindingCount = 1,
                PBindings = &globalBinding,
                Flags = DescriptorSetLayoutCreateFlags.UpdateAfterBindPoolBit
            };

            _vk.CreateDescriptorSetLayout(_device, &globalLayoutInfo, null, out _globalDescriptorSetLayout);

            // Descriptor Set Layout for Shadow Maps (Set 2)
            // Binding 0: point cubemaps (dynamic / full), 1: 2D maps, 2-4: VSM, 5-6: VSM globals + point faces, 7: directional CSM
            // Binding 8-9: cloud cookie, 10: point color/transmittance cubemaps, 11: static point cubes
            var shadowBindings = stackalloc DescriptorSetLayoutBinding[17];
            shadowBindings[0] = new DescriptorSetLayoutBinding
            {
                Binding = 0,
                DescriptorType = DescriptorType.CombinedImageSampler,
                DescriptorCount = 16,
                StageFlags = ShaderStageFlags.FragmentBit | ShaderStageFlags.ComputeBit,
                PImmutableSamplers = null
            };
            shadowBindings[1] = new DescriptorSetLayoutBinding
            {
                Binding = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                DescriptorCount = 16,
                StageFlags = ShaderStageFlags.FragmentBit | ShaderStageFlags.ComputeBit,
                PImmutableSamplers = null
            };
            shadowBindings[2] = new DescriptorSetLayoutBinding
            {
                Binding = 2,
                DescriptorType = DescriptorType.StorageBuffer,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.FragmentBit | ShaderStageFlags.ComputeBit
            };
            shadowBindings[3] = new DescriptorSetLayoutBinding
            {
                Binding = 3,
                DescriptorType = DescriptorType.StorageBuffer,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.FragmentBit | ShaderStageFlags.ComputeBit
            };
            shadowBindings[4] = new DescriptorSetLayoutBinding
            {
                Binding = 4,
                DescriptorType = DescriptorType.CombinedImageSampler,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.FragmentBit
            };
            shadowBindings[5] = new DescriptorSetLayoutBinding
            {
                Binding = 5,
                DescriptorType = DescriptorType.StorageBuffer,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.FragmentBit | ShaderStageFlags.ComputeBit
            };
            shadowBindings[6] = new DescriptorSetLayoutBinding
            {
                Binding = 6,
                DescriptorType = DescriptorType.StorageBuffer,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.FragmentBit | ShaderStageFlags.ComputeBit
            };
            shadowBindings[7] = new DescriptorSetLayoutBinding
            {
                Binding = 7,
                DescriptorType = DescriptorType.StorageBuffer,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.FragmentBit | ShaderStageFlags.ComputeBit
            };
            // Cloud→ground transmittance cookie (projected density)
            shadowBindings[8] = new DescriptorSetLayoutBinding
            {
                Binding = 8,
                DescriptorType = DescriptorType.CombinedImageSampler,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.FragmentBit | ShaderStageFlags.ComputeBit
            };
            shadowBindings[9] = new DescriptorSetLayoutBinding
            {
                Binding = 9,
                DescriptorType = DescriptorType.UniformBuffer,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.FragmentBit | ShaderStageFlags.ComputeBit
            };
            shadowBindings[10] = new DescriptorSetLayoutBinding
            {
                Binding = 10,
                DescriptorType = DescriptorType.CombinedImageSampler,
                DescriptorCount = 16,
                StageFlags = ShaderStageFlags.FragmentBit | ShaderStageFlags.ComputeBit,
                PImmutableSamplers = null
            };
            shadowBindings[11] = new DescriptorSetLayoutBinding
            {
                Binding = 11,
                DescriptorType = DescriptorType.CombinedImageSampler,
                DescriptorCount = 16,
                StageFlags = ShaderStageFlags.FragmentBit | ShaderStageFlags.ComputeBit,
                PImmutableSamplers = null
            };
            // Directional clipmap: atlas, page table, per-light constants, per-page view/proj.
            shadowBindings[12] = new DescriptorSetLayoutBinding
            {
                Binding = 12,
                DescriptorType = DescriptorType.CombinedImageSampler,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.FragmentBit
            };
            shadowBindings[13] = new DescriptorSetLayoutBinding
            {
                Binding = 13,
                DescriptorType = DescriptorType.StorageBuffer,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.FragmentBit
            };
            shadowBindings[14] = new DescriptorSetLayoutBinding
            {
                Binding = 14,
                DescriptorType = DescriptorType.StorageBuffer,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.FragmentBit
            };
            shadowBindings[15] = new DescriptorSetLayoutBinding
            {
                Binding = 15,
                DescriptorType = DescriptorType.StorageBuffer,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.FragmentBit
            };
            shadowBindings[16] = new DescriptorSetLayoutBinding
            {
                Binding = 16,
                DescriptorType = DescriptorType.StorageBuffer,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.FragmentBit
            };

            var shadowFlags = stackalloc DescriptorBindingFlags[17];
            for (int flag = 0; flag < 17; flag++)
                shadowFlags[flag] = DescriptorBindingFlags.UpdateAfterBindBit;
            var shadowBindingFlagsInfo = new DescriptorSetLayoutBindingFlagsCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutBindingFlagsCreateInfo,
                BindingCount = 17,
                PBindingFlags = shadowFlags
            };

            var shadowLayoutInfo = new DescriptorSetLayoutCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                PNext = &shadowBindingFlagsInfo,
                BindingCount = 17,
                PBindings = shadowBindings,
                Flags = DescriptorSetLayoutCreateFlags.UpdateAfterBindPoolBit // Allow dynamic updates
            };

            _vk.CreateDescriptorSetLayout(_device, &shadowLayoutInfo, null, out _shadowDescriptorSetLayout);

            // Pipeline Layout
            var pushRange = new PushConstantRange
            {
                StageFlags = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
                Offset = 0,
                Size = (uint)sizeof(PushConstants)
            };

            var layouts = stackalloc DescriptorSetLayout[3];
            layouts[0] = _descriptorSetLayout;
            layouts[1] = _globalDescriptorSetLayout;
            layouts[2] = _shadowDescriptorSetLayout;

            var pipelineLayoutInfo = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 3,
                PSetLayouts = layouts,
                PushConstantRangeCount = 1,
                PPushConstantRanges = &pushRange
            };

            if (_vk.CreatePipelineLayout(_device, &pipelineLayoutInfo, null, out _pipelineLayout) != Result.Success)
            {
                throw new Exception("Failed to create pipeline layout.");
            }

            InitShadowResources();

            // Shaders
            var vertCode = VulkanShaderCompiler.LoadShaderBytes("pbrbf.vert.spv");
            var fragCode = VulkanShaderCompiler.LoadShaderBytes("pbrbf.frag.spv");

            var vertModule = CreateShaderModule(vertCode);
            var fragModule = CreateShaderModule(fragCode);

            var entryPoint = SilkMarshal.StringToPtr("main");
            var shaderStages = stackalloc PipelineShaderStageCreateInfo[2];
            shaderStages[0] = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = ShaderStageFlags.VertexBit,
                Module = vertModule,
                PName = (byte*)entryPoint
            };
            shaderStages[1] = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = ShaderStageFlags.FragmentBit,
                Module = fragModule,
                PName = (byte*)entryPoint
            };

            // Vertex Input
            var bindingDesc = new VertexInputBindingDescription
            {
                Binding = 0,
                Stride = (uint)sizeof(RTVertex),
                InputRate = VertexInputRate.Vertex
            };

            var attributeDescs = stackalloc VertexInputAttributeDescription[7];
            attributeDescs[0] = new VertexInputAttributeDescription { Binding = 0, Location = 0, Format = Format.R32G32B32Sfloat, Offset = 0 }; // Pos
            attributeDescs[1] = new VertexInputAttributeDescription { Binding = 0, Location = 1, Format = Format.A2B10G10R10UnormPack32, Offset = 12 }; // Normal (Packed)
            attributeDescs[2] = new VertexInputAttributeDescription { Binding = 0, Location = 2, Format = Format.R32G32Sfloat, Offset = 16 }; // UV
            attributeDescs[3] = new VertexInputAttributeDescription { Binding = 0, Location = 3, Format = Format.A2B10G10R10UnormPack32, Offset = 24 }; // Tangent (Packed)
            attributeDescs[4] = new VertexInputAttributeDescription { Binding = 0, Location = 4, Format = Format.R8G8B8A8Unorm, Offset = 28 }; // Color (Packed)
            attributeDescs[5] = new VertexInputAttributeDescription { Binding = 0, Location = 5, Format = Format.R32G32B32A32Sint, Offset = 32 }; // BoneIndices
            attributeDescs[6] = new VertexInputAttributeDescription { Binding = 0, Location = 6, Format = Format.R32G32B32A32Sfloat, Offset = 48 }; // BoneWeights

            var vertexInputInfo = new PipelineVertexInputStateCreateInfo
            {
                SType = StructureType.PipelineVertexInputStateCreateInfo,
                VertexBindingDescriptionCount = 1,
                PVertexBindingDescriptions = &bindingDesc,
                VertexAttributeDescriptionCount = 7,
                PVertexAttributeDescriptions = attributeDescs
            };

            // Input Assembly
            var inputAssembly = new PipelineInputAssemblyStateCreateInfo
            {
                SType = StructureType.PipelineInputAssemblyStateCreateInfo,
                Topology = PrimitiveTopology.TriangleList,
                PrimitiveRestartEnable = false
            };

            // Viewport
            var viewportState = new PipelineViewportStateCreateInfo
            {
                SType = StructureType.PipelineViewportStateCreateInfo,
                ViewportCount = 1,
                ScissorCount = 1
            };

            // Rasterizer
            var rasterizer = new PipelineRasterizationStateCreateInfo
            {
                SType = StructureType.PipelineRasterizationStateCreateInfo,
                DepthClampEnable = false,
                RasterizerDiscardEnable = false,
                PolygonMode = PolygonMode.Fill,
                LineWidth = 1.0f,
                CullMode = CullModeFlags.None,
                FrontFace = FrontFace.CounterClockwise,
                DepthBiasEnable = false
            };

            // Multisampling
            var multisampling = new PipelineMultisampleStateCreateInfo
            {
                SType = StructureType.PipelineMultisampleStateCreateInfo,
                SampleShadingEnable = false,
                RasterizationSamples = SampleCountFlags.Count1Bit
            };

            // Depth Stencil
            var depthStencil = new PipelineDepthStencilStateCreateInfo
            {
                SType = StructureType.PipelineDepthStencilStateCreateInfo,
                DepthTestEnable = true,
                DepthWriteEnable = true,
                DepthCompareOp = CompareOp.Less,
                DepthBoundsTestEnable = false,
                StencilTestEnable = false
            };

            // Color Blend
            var colorBlendAttachment = new PipelineColorBlendAttachmentState
            {
                ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit,
                BlendEnable = false
            };

            var colorBlending = new PipelineColorBlendStateCreateInfo
            {
                SType = StructureType.PipelineColorBlendStateCreateInfo,
                LogicOpEnable = false,
                AttachmentCount = 1,
                PAttachments = &colorBlendAttachment
            };

            var dynamicStates = stackalloc DynamicState[2] { DynamicState.Viewport, DynamicState.Scissor };
            var dynamicStateInfo = new PipelineDynamicStateCreateInfo
            {
                SType = StructureType.PipelineDynamicStateCreateInfo,
                DynamicStateCount = 2,
                PDynamicStates = dynamicStates
            };

            var pipelineInfo = new GraphicsPipelineCreateInfo
            {
                SType = StructureType.GraphicsPipelineCreateInfo,
                StageCount = 2,
                PStages = shaderStages,
                PVertexInputState = &vertexInputInfo,
                PInputAssemblyState = &inputAssembly,
                PViewportState = &viewportState,
                PRasterizationState = &rasterizer,
                PMultisampleState = &multisampling,
                PDepthStencilState = &depthStencil,
                PColorBlendState = &colorBlending,
                PDynamicState = &dynamicStateInfo,
                Layout = _pipelineLayout,
                RenderPass = default,
                Subpass = 0,
                BasePipelineHandle = default,
                BasePipelineIndex = -1
            };

            // Use dynamic rendering
            var colorFormat = Format.R16G16B16A16Sfloat;
            var pipelineRenderingInfo = new PipelineRenderingCreateInfo
            {
                SType = StructureType.PipelineRenderingCreateInfo,
                ColorAttachmentCount = 1,
                PColorAttachmentFormats = &colorFormat,
                DepthAttachmentFormat = Format.D32Sfloat
            };
            pipelineInfo.PNext = &pipelineRenderingInfo;

            _halPipeline = CreateGraphicsPipeline(vertCode, fragCode,
                new[] { _descriptorSetLayout, _globalDescriptorSetLayout, _shadowDescriptorSetLayout },
                1, true, true,
                new[] { new Vivid3D.Graphics.PushConstantRangeDesc { Stages = Vivid3D.Graphics.ShaderStage.Vertex | Vivid3D.Graphics.ShaderStage.Fragment, Offset = 0, Size = (uint)sizeof(PushConstants) } },
                writeAlpha: true,
                additiveBlend: false,
                vertexLayout: new Vivid3D.Graphics.VertexLayout
                {
                    Bindings = new[]
                    {
                        new Vivid3D.Graphics.VertexBindingDesc { Binding = 0, Stride = (uint)sizeof(RTVertex), PerInstance = false }
                    },
                    Attributes = new[]
                    {
                        new Vivid3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 0, Format = Vivid3D.Graphics.GPUFormat.R32G32B32Sfloat, Offset = 0 },
                        new Vivid3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 1, Format = Vivid3D.Graphics.GPUFormat.A2B10G10R10UnormPack32, Offset = 12 },
                        new Vivid3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 2, Format = Vivid3D.Graphics.GPUFormat.R32G32Sfloat, Offset = 16 },
                        new Vivid3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 3, Format = Vivid3D.Graphics.GPUFormat.A2B10G10R10UnormPack32, Offset = 24 },
                        new Vivid3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 4, Format = Vivid3D.Graphics.GPUFormat.R8G8B8A8Unorm, Offset = 28 },
                        new Vivid3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 5, Format = Vivid3D.Graphics.GPUFormat.R32G32B32A32Sint, Offset = 32 },
                        new Vivid3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 6, Format = Vivid3D.Graphics.GPUFormat.R32G32B32A32Sfloat, Offset = 48 }
                    }
                },
                depthCompare: Vivid3D.Graphics.CompareOp.Less);
            _pipeline = ((PipelineStateVK)_halPipeline).VkPipeline;



            _vk.DestroyShaderModule(_device, vertModule, null);
            _vk.DestroyShaderModule(_device, fragModule, null);
            SilkMarshal.FreeString(entryPoint);

            // Descriptor Pool
            var poolSizes = stackalloc DescriptorPoolSize[4];
            poolSizes[0] = new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, DescriptorCount = 4096 };
            poolSizes[1] = new DescriptorPoolSize { Type = DescriptorType.StorageBuffer, DescriptorCount = 1066 }; // +8: flat-ambient binding on the clustered G sets
            poolSizes[2] = new DescriptorPoolSize { Type = DescriptorType.StorageImage, DescriptorCount = 512 }; // bloom/vol/vrs/vis + headroom
            poolSizes[3] = new DescriptorPoolSize { Type = DescriptorType.UniformBuffer, DescriptorCount = 128 };

            var poolInfo = new DescriptorPoolCreateInfo
            {
                SType = StructureType.DescriptorPoolCreateInfo,
                PoolSizeCount = 4,
                PPoolSizes = poolSizes,
                MaxSets = 2048,
                Flags = DescriptorPoolCreateFlags.FreeDescriptorSetBit | DescriptorPoolCreateFlags.UpdateAfterBindBit
            };

            _vk.CreateDescriptorPool(_device, &poolInfo, null, out _descriptorPool);
            InitShadowIndirectPipeline();
            InitVRSPipeline();
        }


        private void DestroyVisPipelines()
        {
            DestroyOdoVisPipelines();

            _halVisPipeline?.Dispose();
            _halVisPipeline = null!;
            _halVisPipelineNoCull?.Dispose();
            _halVisPipelineNoCull = null!;
            _halVisWireframePipeline?.Dispose();
            _halVisWireframePipeline = null;
            _halVisWireframePipelineNoCull?.Dispose();
            _halVisWireframePipelineNoCull = null;
            _visPipeline = default;
            _visPipelineNoCull = default;
            _visWireframePipeline = default;
            _visWireframePipelineNoCull = default;

            if (_visPipelineLayout.Handle != 0)
            {
                _vk.DestroyPipelineLayout(_device, _visPipelineLayout, null);
                _visPipelineLayout = default;
            }
        }

        private void EnsureDummyVisMsaaImage()
        {
            if (_dummyVisMsaaView.Handle != 0)
                return;

            var (img, mem, _) = _rt.CreatePublicInternalImage(1, 1, Format.R32G32Uint,
                ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit,
                SampleCountFlags.Count2Bit);
            _dummyVisMsaaImage = img;
            _dummyVisMsaaMemory = mem;
            var viewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = _dummyVisMsaaImage,
                ViewType = ImageViewType.Type2D,
                Format = Format.R32G32Uint,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };
            _vk.CreateImageView(_device, &viewInfo, null, out _dummyVisMsaaView);
            _rt.ExecuteOneTimeCommands(cmd =>
            {
                TransitionImageLayout(cmd, _dummyVisMsaaImage, Format.R32G32Uint, ImageLayout.Undefined, ImageLayout.TransferDstOptimal);
                var clear = new ClearColorValue(0u, 0u, 0u, 0u);
                var range = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
                _vk.CmdClearColorImage(cmd, _dummyVisMsaaImage, ImageLayout.TransferDstOptimal, &clear, 1, &range);
                TransitionImageLayout(cmd, _dummyVisMsaaImage, Format.R32G32Uint, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal);
            });
        }

        private void EnsureDummyDepthMsaaImage()
        {
            if (_dummyDepthMsaaView.Handle != 0)
                return;

            var (img, mem, _) = _rt.CreatePublicInternalImage(1, 1, Format.D32Sfloat,
                ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.DepthStencilAttachmentBit,
                SampleCountFlags.Count2Bit);
            _dummyDepthMsaaImage = img;
            _dummyDepthMsaaMemory = mem;
            var viewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = _dummyDepthMsaaImage,
                ViewType = ImageViewType.Type2D,
                Format = Format.D32Sfloat,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, 1)
            };
            _vk.CreateImageView(_device, &viewInfo, null, out _dummyDepthMsaaView);
            _rt.ExecuteOneTimeCommands(cmd =>
            {
                TransitionImageLayout(cmd, _dummyDepthMsaaImage, Format.D32Sfloat, ImageLayout.Undefined, ImageLayout.TransferDstOptimal, ImageAspectFlags.DepthBit);
                var clear = new ClearDepthStencilValue(0f, 0);
                var range = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, 1);
                _vk.CmdClearDepthStencilImage(cmd, _dummyDepthMsaaImage, ImageLayout.TransferDstOptimal, &clear, 1, &range);
                TransitionImageLayout(cmd, _dummyDepthMsaaImage, Format.D32Sfloat, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal, ImageAspectFlags.DepthBit);
            });
        }

        private void EnsureSceneMsaaVisPipelines()
        {
            if (IsAnyHalGraphicsRecording())
            {
                _pendingSceneMsaaPipelineRecreate = true;
                return;
            }

            int wanted = GameRenderer.SceneMsaaSampleCount;
            bool imagesNeedChange = (wanted <= 1 && _rt.SceneMsaaSamples > 1)
                || (wanted > 1 && (_rt.SceneMsaaSamples != wanted || !_rt.HasSceneMsaa));
            bool pipelinesNeedChange = _pendingSceneMsaaPipelineRecreate
                || imagesNeedChange
                || wanted != _appliedSceneMsaaSamples
                || _halVisPipeline == null;
            if (!pipelinesNeedChange)
                return;

            // RenderECS already waited+reset the current slot. Waiting it again deadlocks
            // the SceneView (same bug Overlay MSAA hit). Only wait the other in-flight slot
            // before destroying vis images / pipelines.
            WaitForFrameGpuComplete((_frameIndex + 1) & 1);

            try
            {
                _rt.EnsureSceneMsaaImages();
                _mainVisMsaaLayout = ImageLayout.Undefined;
                _mainDepthMsaaLayout = ImageLayout.Undefined;
                int samples = Math.Max(1, _rt.SceneMsaaSamples);
                DestroyVisPipelines();
                InitVisPipeline();
                if (!_minimalToolPreview && GameRenderer.OdoRuntimeEnabled)
                    InitOdoVisPipelines();
                if (samples > 1)
                    EnsureMsaaDepthMinResolve();
                else
                    DestroyMsaaDepthMinResolve();
                UpdateResolveDescriptorSet(0);
                UpdateResolveDescriptorSet(1);
                SyncClusterVisSampleCount();
                _rasterDescriptorDirty[0] |= RasterDescriptorDirty.Skybox;
                _rasterDescriptorDirty[1] |= RasterDescriptorDirty.Skybox;
                _pendingSceneMsaaPipelineRecreate = false;
                Console.WriteLine($"[SceneMSAA] Vis pipelines ready at {samples}× (post-pass resolve).");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SceneMSAA] Pipeline setup failed: {ex.Message}");
                _pendingSceneMsaaPipelineRecreate = true;
            }
        }

        private void InitVisPipeline()
        {
            var pushRange = new PushConstantRange
            {
                StageFlags = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit | ShaderStageFlags.TaskBitExt | ShaderStageFlags.MeshBitExt,
                Offset = 0,
                Size = (uint)sizeof(VisPushConstants)
            };

            var layouts = stackalloc DescriptorSetLayout[2];
            layouts[0] = _resolveDescriptorSetLayout;
            layouts[1] = _rt.TextureDescriptorSetLayout;
            var pipelineLayoutInfo = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 2,
                PSetLayouts = layouts,
                PushConstantRangeCount = 1,
                PPushConstantRanges = &pushRange
            };

            _vk.CreatePipelineLayout(_device, &pipelineLayoutInfo, null, out _visPipelineLayout);

            int samples = Math.Max(1, _rt.SceneMsaaSamples);
            var sampleFlags = Vivid3D.Graphics.Vulkan.VulkanConversions.ToVkSampleCount(samples);

            var vertCode = VulkanShaderCompiler.LoadShaderBytes("vis_buffer.vert.spv");
            var fragCode = VulkanShaderCompiler.LoadShaderBytes("vis_buffer.frag.spv");
            var vertModule = CreateShaderModule(vertCode);
            var fragModule = CreateShaderModule(fragCode);

            var entryPoint = SilkMarshal.StringToPtr("main");
            var shaderStages = stackalloc PipelineShaderStageCreateInfo[2];
            shaderStages[0] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.VertexBit, Module = vertModule, PName = (byte*)entryPoint };
            shaderStages[1] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.FragmentBit, Module = fragModule, PName = (byte*)entryPoint };

            var bindingDescs = stackalloc VertexInputBindingDescription[2];
            bindingDescs[0] = new VertexInputBindingDescription { Binding = 0, Stride = (uint)sizeof(RTVertex), InputRate = VertexInputRate.Vertex };
            bindingDescs[1] = new VertexInputBindingDescription { Binding = 1, Stride = (uint)sizeof(CulledInstanceData), InputRate = VertexInputRate.Instance };

            var attributeDescs = stackalloc VertexInputAttributeDescription[5];
            attributeDescs[0] = new VertexInputAttributeDescription { Binding = 1, Location = 1, Format = Format.R32G32B32A32Sfloat, Offset = 0 };
            attributeDescs[1] = new VertexInputAttributeDescription { Binding = 1, Location = 2, Format = Format.R32G32B32A32Sfloat, Offset = 16 };
            attributeDescs[2] = new VertexInputAttributeDescription { Binding = 1, Location = 3, Format = Format.R32G32B32A32Sfloat, Offset = 32 };
            attributeDescs[3] = new VertexInputAttributeDescription { Binding = 1, Location = 4, Format = Format.R32G32B32A32Sfloat, Offset = 48 };
            attributeDescs[4] = new VertexInputAttributeDescription { Binding = 1, Location = 5, Format = Format.R32Uint, Offset = 64 };

            var vertexInputInfo = new PipelineVertexInputStateCreateInfo { SType = StructureType.PipelineVertexInputStateCreateInfo, VertexBindingDescriptionCount = 2, PVertexBindingDescriptions = bindingDescs, VertexAttributeDescriptionCount = 5, PVertexAttributeDescriptions = attributeDescs };
            var inputAssembly = new PipelineInputAssemblyStateCreateInfo { SType = StructureType.PipelineInputAssemblyStateCreateInfo, Topology = PrimitiveTopology.TriangleList };
            var viewportState = new PipelineViewportStateCreateInfo { SType = StructureType.PipelineViewportStateCreateInfo, ViewportCount = 1, ScissorCount = 1 };
            var rasterizer = new PipelineRasterizationStateCreateInfo { SType = StructureType.PipelineRasterizationStateCreateInfo, PolygonMode = PolygonMode.Fill, LineWidth = 1.0f, CullMode = CullModeFlags.None, FrontFace = FrontFace.CounterClockwise };
            var multisampling = new PipelineMultisampleStateCreateInfo { SType = StructureType.PipelineMultisampleStateCreateInfo, RasterizationSamples = sampleFlags };
            var depthStencil = new PipelineDepthStencilStateCreateInfo { SType = StructureType.PipelineDepthStencilStateCreateInfo, DepthTestEnable = true, DepthWriteEnable = true, DepthCompareOp = CompareOp.Less };

            var colorBlendAttachment = new PipelineColorBlendAttachmentState { ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit, BlendEnable = false };
            var colorBlending = new PipelineColorBlendStateCreateInfo { SType = StructureType.PipelineColorBlendStateCreateInfo, AttachmentCount = 1, PAttachments = &colorBlendAttachment };

            var dynamicStates = stackalloc DynamicState[5];
            uint dynamicStateCount = BuildGraphicsDynamicStateCount(dynamicStates);
            var dynamicStateInfo = new PipelineDynamicStateCreateInfo { SType = StructureType.PipelineDynamicStateCreateInfo, DynamicStateCount = dynamicStateCount, PDynamicStates = dynamicStates };

            var pipelineInfo = new GraphicsPipelineCreateInfo
            {
                SType = StructureType.GraphicsPipelineCreateInfo,
                StageCount = 2,
                PStages = shaderStages,
                PVertexInputState = &vertexInputInfo,
                PInputAssemblyState = &inputAssembly,
                PViewportState = &viewportState,
                PRasterizationState = &rasterizer,
                PMultisampleState = &multisampling,
                PDepthStencilState = &depthStencil,
                PColorBlendState = &colorBlending,
                PDynamicState = &dynamicStateInfo,
                Layout = _visPipelineLayout,
                RenderPass = default,
                Subpass = 0,
                BasePipelineHandle = default,
                BasePipelineIndex = -1
            };

            var visFormat = Format.R32G32Uint;
            var pipelineRenderingInfo = new PipelineRenderingCreateInfo
            {
                SType = StructureType.PipelineRenderingCreateInfo,
                ColorAttachmentCount = 1,
                PColorAttachmentFormats = &visFormat,
                DepthAttachmentFormat = Format.D32Sfloat
            };
            pipelineInfo.PNext = &pipelineRenderingInfo;

            var visVertexLayout = new Vivid3D.Graphics.VertexLayout
            {
                Bindings = new[]
                {
                    new Vivid3D.Graphics.VertexBindingDesc { Binding = 0, Stride = (uint)sizeof(RTVertex), PerInstance = false },
                    new Vivid3D.Graphics.VertexBindingDesc { Binding = 1, Stride = (uint)sizeof(CulledInstanceData), PerInstance = true }
                },
                Attributes = new[]
                {
                    new Vivid3D.Graphics.VertexAttributeDesc { Binding = 1, Location = 1, Format = Vivid3D.Graphics.GPUFormat.R32G32B32A32Sfloat, Offset = 0 },
                    new Vivid3D.Graphics.VertexAttributeDesc { Binding = 1, Location = 2, Format = Vivid3D.Graphics.GPUFormat.R32G32B32A32Sfloat, Offset = 16 },
                    new Vivid3D.Graphics.VertexAttributeDesc { Binding = 1, Location = 3, Format = Vivid3D.Graphics.GPUFormat.R32G32B32A32Sfloat, Offset = 32 },
                    new Vivid3D.Graphics.VertexAttributeDesc { Binding = 1, Location = 4, Format = Vivid3D.Graphics.GPUFormat.R32G32B32A32Sfloat, Offset = 48 },
                    new Vivid3D.Graphics.VertexAttributeDesc { Binding = 1, Location = 5, Format = Vivid3D.Graphics.GPUFormat.R32Uint, Offset = 64 }
                }
            };
            var visPushConstants = new[] { new Vivid3D.Graphics.PushConstantRangeDesc { Stages = Vivid3D.Graphics.ShaderStage.AllGraphics, Offset = 0, Size = (uint)sizeof(VisPushConstants) } };
            _halVisPipeline = CreateGraphicsPipeline(vertCode, fragCode, new[] { _resolveDescriptorSetLayout, _rt.TextureDescriptorSetLayout }, 1, true, true,
                visPushConstants, writeAlpha: true, additiveBlend: false, vertexLayout: visVertexLayout, cull: Vivid3D.Graphics.CullMode.None,
                colorFormats: new[] { Vivid3D.Graphics.GPUFormat.R32G32Uint },
                depthCompare: Vivid3D.Graphics.CompareOp.Less,
                dynamicDepthCull: true,
                sampleCount: samples);
            _visPipeline = ((PipelineStateVK)_halVisPipeline).VkPipeline;

            // Create no-cull variant for double-sided geometry (alpha cutout fences, BSP maps, etc.)
            var rasterizerNoCull = new PipelineRasterizationStateCreateInfo { SType = StructureType.PipelineRasterizationStateCreateInfo, PolygonMode = PolygonMode.Fill, LineWidth = 1.0f, CullMode = CullModeFlags.None, FrontFace = FrontFace.CounterClockwise };
            pipelineInfo.PRasterizationState = &rasterizerNoCull;
            _halVisPipelineNoCull = CreateGraphicsPipeline(vertCode, fragCode, new[] { _resolveDescriptorSetLayout, _rt.TextureDescriptorSetLayout }, 1, true, true,
                visPushConstants, writeAlpha: true, additiveBlend: false, vertexLayout: visVertexLayout, cull: Vivid3D.Graphics.CullMode.None,
                colorFormats: new[] { Vivid3D.Graphics.GPUFormat.R32G32Uint },
                depthCompare: Vivid3D.Graphics.CompareOp.Less,
                dynamicDepthCull: true,
                sampleCount: samples);
            _visPipelineNoCull = ((PipelineStateVK)_halVisPipelineNoCull).VkPipeline;

            if (_rt.Context.SupportsFillModeNonSolid)
            {
                _halVisWireframePipeline = CreateGraphicsPipeline(vertCode, fragCode, new[] { _resolveDescriptorSetLayout, _rt.TextureDescriptorSetLayout }, 1, true, true,
                    visPushConstants, writeAlpha: true, additiveBlend: false, vertexLayout: visVertexLayout, cull: Vivid3D.Graphics.CullMode.None,
                    polygonMode: Vivid3D.Graphics.PolygonMode.Line,
                    colorFormats: new[] { Vivid3D.Graphics.GPUFormat.R32G32Uint },
                    depthCompare: Vivid3D.Graphics.CompareOp.Less,
                    dynamicDepthCull: true,
                    sampleCount: samples);
                _visWireframePipeline = ((PipelineStateVK)_halVisWireframePipeline).VkPipeline;

                _halVisWireframePipelineNoCull = CreateGraphicsPipeline(vertCode, fragCode, new[] { _resolveDescriptorSetLayout, _rt.TextureDescriptorSetLayout }, 1, true, true,
                    visPushConstants, writeAlpha: true, additiveBlend: false, vertexLayout: visVertexLayout, cull: Vivid3D.Graphics.CullMode.None,
                    polygonMode: Vivid3D.Graphics.PolygonMode.Line,
                    colorFormats: new[] { Vivid3D.Graphics.GPUFormat.R32G32Uint },
                    depthCompare: Vivid3D.Graphics.CompareOp.Less,
                    dynamicDepthCull: true,
                    sampleCount: samples);
                _visWireframePipelineNoCull = ((PipelineStateVK)_halVisWireframePipelineNoCull).VkPipeline;
            }

            _vk.DestroyShaderModule(_device, vertModule, null);
            _vk.DestroyShaderModule(_device, fragModule, null);
            SilkMarshal.FreeString(entryPoint);

            _appliedSceneMsaaSamples = samples;
        }

        [StructLayout(LayoutKind.Sequential)]
        private unsafe struct CullPushConstants
        {
            /// <summary>CPU <see cref="Frustum.Extract"/> planes (6×vec4) — same as BVH cull.</summary>
            public fixed float Planes[24];
            public Matrix4 PrevViewProj;
            public Vector2 ScreenSize;
            public float MaxMip;
            public uint InstanceCount;
            public uint BypassDepthFilter;
        }

        private readonly Frustum _instanceCullFrustum = new();

        [StructLayout(LayoutKind.Sequential)]
        private struct HiZPushConstants
        {
            public Vector2 InvSize;
        }

        private unsafe void InitCullPipeline()
        {
            // 5 SSBOs + Hi-Z sampler + history + meshlet spheres
            var bindings = stackalloc DescriptorSetLayoutBinding[8];
            for (int i = 0; i < 5; i++)
                bindings[i] = new DescriptorSetLayoutBinding { Binding = (uint)i, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            bindings[5] = new DescriptorSetLayoutBinding { Binding = 5, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            bindings[6] = new DescriptorSetLayoutBinding { Binding = 6, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            bindings[7] = new DescriptorSetLayoutBinding { Binding = 7, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };

            var layoutInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 8, PBindings = bindings };
            _vk.CreateDescriptorSetLayout(_device, &layoutInfo, null, out _cullDescriptorSetLayout);

            var pushRange = new PushConstantRange { StageFlags = ShaderStageFlags.ComputeBit, Offset = 0, Size = (uint)sizeof(CullPushConstants) };
            var setLayout = _cullDescriptorSetLayout;
            var plInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &setLayout, PushConstantRangeCount = 1, PPushConstantRanges = &pushRange };
            _vk.CreatePipelineLayout(_device, &plInfo, null, out _cullPipelineLayout);

            _halCullPipeline = CreateComputePipeline(VulkanShaderCompiler.LoadShaderBytes("instance_cull.comp.spv"), new[] { _cullDescriptorSetLayout },
                new[] { new Vivid3D.Graphics.PushConstantRangeDesc { Stages = Vivid3D.Graphics.ShaderStage.Compute, Offset = 0, Size = (uint)sizeof(CullPushConstants) } });
            _cullPipeline = ((PipelineStateVK)_halCullPipeline).VkPipeline;

            // Allocate descriptor sets for both frames
            var setLayouts = stackalloc DescriptorSetLayout[2] { _cullDescriptorSetLayout, _cullDescriptorSetLayout };
            var allocInfo = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _descriptorPool, DescriptorSetCount = 2, PSetLayouts = setLayouts };
            fixed (DescriptorSet* sets = _cullDescriptorSets)
            {
                if (_vk.AllocateDescriptorSets(_device, &allocInfo, sets) != Result.Success)
                    throw new Exception("Failed to allocate cull descriptor sets.");
            }

            EnsureCullVisibilityHistoryCapacity(1024);
            UpdateCullDescriptorSet(0);
            UpdateCullDescriptorSet(1);

            InitHiZPipeline();
        }

        private unsafe void InitHiZPipeline()
        {
            var bindings = stackalloc DescriptorSetLayoutBinding[2];
            bindings[0] = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            bindings[1] = new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };

            var layoutInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 2, PBindings = bindings };
            _vk.CreateDescriptorSetLayout(_device, &layoutInfo, null, out _hiZDescriptorSetLayout);

            var pushRange = new PushConstantRange { StageFlags = ShaderStageFlags.ComputeBit, Offset = 0, Size = (uint)sizeof(HiZPushConstants) };
            var setLayout = _hiZDescriptorSetLayout;
            var plInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &setLayout, PushConstantRangeCount = 1, PPushConstantRanges = &pushRange };
            _vk.CreatePipelineLayout(_device, &plInfo, null, out _hiZPipelineLayout);

            _halHiZPipeline = CreateComputePipeline(VulkanShaderCompiler.LoadShaderBytes("hiz_downsample.comp.spv"), new[] { _hiZDescriptorSetLayout },
                new[] { new Vivid3D.Graphics.PushConstantRangeDesc { Stages = Vivid3D.Graphics.ShaderStage.Compute, Offset = 0, Size = (uint)sizeof(HiZPushConstants) } });
            _hiZPipeline = ((PipelineStateVK)_halHiZPipeline).VkPipeline;

            var poolSizes = stackalloc DescriptorPoolSize[2];
            poolSizes[0] = new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, DescriptorCount = 16 };
            poolSizes[1] = new DescriptorPoolSize { Type = DescriptorType.StorageImage, DescriptorCount = 16 };
            var poolInfo = new DescriptorPoolCreateInfo { SType = StructureType.DescriptorPoolCreateInfo, MaxSets = 16, PoolSizeCount = 2, PPoolSizes = poolSizes };
            _vk.CreateDescriptorPool(_device, &poolInfo, null, out _hiZDescriptorPool);

            var setLayouts = stackalloc DescriptorSetLayout[16];
            for (int i = 0; i < 16; i++) setLayouts[i] = _hiZDescriptorSetLayout;
            var allocInfo = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _hiZDescriptorPool, DescriptorSetCount = 16, PSetLayouts = setLayouts };
            fixed (DescriptorSet* pSets = _hiZDescriptorSets)
                _vk.AllocateDescriptorSets(_device, &allocInfo, pSets);

            UpdateHiZDescriptorSets();
        }

        private unsafe void UpdateHiZDescriptorSets()
        {
            var mipViews = _rt.MainLinearDepthMipViews;
            uint mipLevels = _rt.MainLinearDepthMipLevels;
            var sampler = _rt.HiZSampler;
            if (mipViews == null || mipLevels == 0 || sampler.Handle == 0) return;

            for (uint i = 0; i < mipLevels - 1; i++)
            {
                if (mipViews[i].Handle == 0 || mipViews[i + 1].Handle == 0) continue;
                var inputInfo = new DescriptorImageInfo { Sampler = sampler, ImageView = mipViews[i], ImageLayout = ImageLayout.General };
                var outputInfo = new DescriptorImageInfo { Sampler = default, ImageView = mipViews[i + 1], ImageLayout = ImageLayout.General };

                var writes = stackalloc WriteDescriptorSet[2];
                writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _hiZDescriptorSets[i], DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &inputInfo };
                writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _hiZDescriptorSets[i], DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &outputInfo };
                UpdateDeferredDescriptorSet(_hiZDescriptorSets[i], new ReadOnlySpan<WriteDescriptorSet>(writes, 2));
            }
        }

        private unsafe void UpdateCullDescriptorSet(int frameIdx)
        {
            EnsureCullVisibilityHistoryCapacity(Math.Max(_cullVisibilityHistoryCapacity, 1024));

            var b0 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_instanceDataBuffers[frameIdx]!).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b1 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_meshBoundsBuffers[frameIdx]!).Inner.Buffer,      Offset = 0, Range = Vk.WholeSize };
            var b2 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_indirectDrawBuffers[frameIdx]!).Inner.Buffer,    Offset = 0, Range = Vk.WholeSize };
            var b3 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_culledInstanceBuffers[frameIdx]!).Inner.Buffer,  Offset = 0, Range = Vk.WholeSize };
            var b4 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_cullCounterBuffers[frameIdx]!).Inner.Buffer,    Offset = 0, Range = 4 };
            var b6 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_cullVisibilityHistoryBuffer!).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b7 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_meshletSphereBuffers[frameIdx]!).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            // Always bind THIS manager's RT — ambient VulkanRTManager.Current can be null/wrong
            // during Bake and crashes UpdateDescriptorSets with a null ImageView.
            var depthView = _rt.MainLinearDepthFullView.Handle != 0 ? _rt.MainLinearDepthFullView : _rt.Dummy2DView;
            var hiZSampler = _rt.HiZSampler.Handle != 0 ? _rt.HiZSampler : _rt.Sampler;
            var imgInfo = new DescriptorImageInfo { Sampler = hiZSampler, ImageView = depthView, ImageLayout = ImageLayout.General };

            var writes = stackalloc WriteDescriptorSet[8];
            writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _cullDescriptorSets[frameIdx], DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b0 };
            writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _cullDescriptorSets[frameIdx], DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b1 };
            writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _cullDescriptorSets[frameIdx], DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b2 };
            writes[3] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _cullDescriptorSets[frameIdx], DstBinding = 3, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b3 };
            writes[4] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _cullDescriptorSets[frameIdx], DstBinding = 4, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b4 };
            writes[5] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _cullDescriptorSets[frameIdx], DstBinding = 5, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &imgInfo };
            writes[6] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _cullDescriptorSets[frameIdx], DstBinding = 6, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b6 };
            writes[7] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _cullDescriptorSets[frameIdx], DstBinding = 7, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b7 };
            UpdateDeferredDescriptorSet(_cullDescriptorSets[frameIdx], new ReadOnlySpan<WriteDescriptorSet>(writes, 8));
        }

        private void EnsureCullVisibilityHistoryCapacity(int instanceCount)
        {
            int needed = Math.Max(instanceCount, 1);
            if (_cullVisibilityHistoryCapacity >= needed && _cullVisibilityHistoryBuffer != null)
                return;

            int cap = Math.Max(needed, Math.Max(_cullVisibilityHistoryCapacity * 2, 1024));
            ulong bytes = (ulong)cap * 4ul;
            _cullVisibilityHistoryBuffer?.Dispose();
            _cullVisibilityHistoryBuffer = CreateBuffer(
                bytes,
                BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit,
                MemoryPropertyFlags.DeviceLocalBit,
                "cull.VisibilityHistory");
            _cullVisibilityHistoryCapacity = cap;
            _cullVisibilityHistoryNeedsClear = true;
        }

        private void ClearCullVisibilityHistory()
        {
            _cullVisibilityHistoryNeedsClear = true;
        }

        private void FlushCullVisibilityHistoryClear(CommandBuffer cmd)
        {
            if (!_cullVisibilityHistoryNeedsClear || _cullVisibilityHistoryBuffer == null)
                return;
            Hal(cmd).FillBuffer(_cullVisibilityHistoryBuffer, 0, (ulong)_cullVisibilityHistoryCapacity * 4ul, 0);
            _cullVisibilityHistoryNeedsClear = false;
        }

        private unsafe void DispatchCullPass(CommandBuffer cmd, int frameIdx, uint instanceCount, uint groupCount, Matrix4 viewProj)
        {
            EnsureCullVisibilityHistoryCapacity((int)instanceCount);
            UpdateCullDescriptorSet(frameIdx);
            FlushCullVisibilityHistoryClear(cmd);

            // Reset atomic counter
            Hal(cmd).FillBuffer(_cullCounterBuffers[frameIdx]!, 0, 4, 0);
            
            VulkanSync.MemoryBarrier(_vk, cmd,
                AccessFlags.TransferWriteBit,
                AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit,
                srcStageOverride: PipelineStageFlags2.TransferBit,
                dstStageOverride: PipelineStageFlags2.ComputeShaderBit);

            _instanceCullSubmittedTotal[frameIdx] = (int)instanceCount;

            _instanceCullFrustum.Extract(viewProj);
            var push = new CullPushConstants
            {
                PrevViewProj = _rt.PrevViewProj,
                ScreenSize = new Vector2(_rt.RenderWidth, _rt.RenderHeight),
                MaxMip = _rt.MainLinearDepthMipLevels - 1.0f,
                InstanceCount = instanceCount,
                // Bypass while camera is moving (prev-frame Hi-Z unstable). Tool previews
                // (Being / FX / material) must always bypass: cold-start Hi-Z is empty and
                // large floor planes get rejected as blocky screen tiles until the user orbits
                // (orbit is what normally sets BypassDepthFilter via view != _prevView).
                BypassDepthFilter = (_bypassHiZFrames > 0 || _minimalToolPreview || !GameRenderer.EnableOcclusionCulling) ? 1u : 0u
            };
            for (int i = 0; i < 6; i++)
            {
                Vector4 p = _instanceCullFrustum.Planes[i];
                push.Planes[i * 4 + 0] = p.X;
                push.Planes[i * 4 + 1] = p.Y;
                push.Planes[i * 4 + 2] = p.Z;
                push.Planes[i * 4 + 3] = p.W;
            }

            Hal(cmd).BindComputePipeline(_halCullPipeline);
            var cullDS = _cullDescriptorSets[frameIdx];
            BindHalDescriptorSets(cmd, PipelineBindPoint.Compute, _halCullPipeline, 0, 1, &cullDS);
            Hal(cmd).PushConstants(Vivid3D.Graphics.ShaderStage.Compute, 0, (uint)sizeof(CullPushConstants), &push);

            uint groups = (instanceCount + 63) / 64;
            Hal(cmd).Dispatch(groups, 1, 1);

            // Per-barrier sync2 stages: vertex pool waits at attribute input, indirect at draw-indirect.
            Span<BufferMemoryBarrier> postCullBarriers = stackalloc BufferMemoryBarrier[2];
            postCullBarriers[0] = new BufferMemoryBarrier
            {
                SType               = StructureType.BufferMemoryBarrier,
                SrcAccessMask       = AccessFlags.ShaderWriteBit,
                DstAccessMask       = AccessFlags.VertexAttributeReadBit,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Buffer              = ((GPUBufferVK)_culledInstanceBuffers[frameIdx]!).Inner.Buffer,
                Offset              = 0,
                Size                = Vk.WholeSize
            };
            postCullBarriers[1] = new BufferMemoryBarrier
            {
                SType               = StructureType.BufferMemoryBarrier,
                SrcAccessMask       = AccessFlags.ShaderWriteBit,
                DstAccessMask       = AccessFlags.IndirectCommandReadBit,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Buffer              = ((GPUBufferVK)_indirectDrawBuffers[frameIdx]!).Inner.Buffer,
                Offset              = 0,
                Size                = Vk.WholeSize
            };
            VulkanSync.BufferBarriers(_vk, cmd, postCullBarriers);
        }

        private void InitShadowResources()
        {
            if (sizeof(ShadowPushConstants) > 256)
                throw new InvalidOperationException($"ShadowPushConstants is {sizeof(ShadowPushConstants)} bytes; Vulkan maxPushConstantsSize is 256.");

            // Shadow Sampler
            var samplerInfo = new SamplerCreateInfo
            {
                SType = StructureType.SamplerCreateInfo,
                MagFilter = Filter.Nearest,
                MinFilter = Filter.Nearest,
                AddressModeU = SamplerAddressMode.ClampToEdge,
                AddressModeV = SamplerAddressMode.ClampToEdge,
                AddressModeW = SamplerAddressMode.ClampToEdge,
                AnisotropyEnable = false,
                CompareEnable = false,
                CompareOp = CompareOp.Less,
                MipmapMode = SamplerMipmapMode.Linear
            };
            _vk.CreateSampler(_device, &samplerInfo, null, out _shadowSampler);

            _dummyShadowCubemap = CreateShadowCubemap(1);
            _dummyShadow2D = CreateShadow2DMap(1);
            _rt.ExecuteOneTimeCommands(cmd =>
            {
                TransitionImageLayout(cmd, _dummyShadowCubemap.Image, Format.D32Sfloat, ImageLayout.Undefined, ImageLayout.TransferDstOptimal, ImageAspectFlags.DepthBit, 1, 6);
                Hal(cmd).ClearDepthImage((nint)(long)_dummyShadowCubemap.Image.Handle, Vivid3D.Graphics.ResourceState.TransferDst, 1.0f, 0, 6);
                TransitionImageLayout(cmd, _dummyShadowCubemap.Image, Format.D32Sfloat, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal, ImageAspectFlags.DepthBit, 1, 6);

                TransitionImageLayout(cmd, _dummyShadowCubemap.ColorImage, Format.R16G16B16A16Sfloat, ImageLayout.Undefined, ImageLayout.TransferDstOptimal, ImageAspectFlags.ColorBit, 1, 6);
                ClearColorImageWhite(cmd, _dummyShadowCubemap.ColorImage, 6);
                TransitionImageLayout(cmd, _dummyShadowCubemap.ColorImage, Format.R16G16B16A16Sfloat, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal, ImageAspectFlags.ColorBit, 1, 6);

                TransitionImageLayout(cmd, _dummyShadow2D.Image, Format.D32Sfloat, ImageLayout.Undefined, ImageLayout.TransferDstOptimal, ImageAspectFlags.DepthBit);
                Hal(cmd).ClearDepthImage((nint)(long)_dummyShadow2D.Image.Handle, Vivid3D.Graphics.ResourceState.TransferDst, 1.0f);
                TransitionImageLayout(cmd, _dummyShadow2D.Image, Format.D32Sfloat, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal, ImageAspectFlags.DepthBit);
            });

            var pushRange = new PushConstantRange
            {
                StageFlags = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
                Offset = 0,
                Size = (uint)sizeof(ShadowPushConstants)
            };

            var layout = _rt.TextureDescriptorSetLayout;
            var layoutInfo = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 1,
                PSetLayouts = &layout,
                PushConstantRangeCount = 1,
                PPushConstantRanges = &pushRange
            };
            _vk.CreatePipelineLayout(_device, &layoutInfo, null, out _shadowPipelineLayout);

            // Shaders
            var vertCode = VulkanShaderCompiler.LoadShaderBytes("shadow_bf.vert.spv");
            var fragCode = VulkanShaderCompiler.LoadShaderBytes("shadow_bf.frag.spv");
            var vertModule = CreateShaderModule(vertCode);
            var fragModule = CreateShaderModule(fragCode);

            var entryPoint = SilkMarshal.StringToPtr("main");
            var shaderStages = stackalloc PipelineShaderStageCreateInfo[2];
            shaderStages[0] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.VertexBit, Module = vertModule, PName = (byte*)entryPoint };
            shaderStages[1] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.FragmentBit, Module = fragModule, PName = (byte*)entryPoint };

            var vertexInputInfo = new PipelineVertexInputStateCreateInfo 
            { 
                SType = StructureType.PipelineVertexInputStateCreateInfo, 
                VertexBindingDescriptionCount = 0, 
                PVertexBindingDescriptions = null, 
                VertexAttributeDescriptionCount = 0, 
                PVertexAttributeDescriptions = null 
            };
            var inputAssembly = new PipelineInputAssemblyStateCreateInfo { SType = StructureType.PipelineInputAssemblyStateCreateInfo, Topology = PrimitiveTopology.TriangleList };
            var viewportState = new PipelineViewportStateCreateInfo { SType = StructureType.PipelineViewportStateCreateInfo, ViewportCount = 1, ScissorCount = 1 };
            var rasterizer = new PipelineRasterizationStateCreateInfo { SType = StructureType.PipelineRasterizationStateCreateInfo, DepthClampEnable = false, PolygonMode = PolygonMode.Fill, LineWidth = 1.0f, CullMode = CullModeFlags.None, FrontFace = FrontFace.CounterClockwise };
            var multisampling = new PipelineMultisampleStateCreateInfo { SType = StructureType.PipelineMultisampleStateCreateInfo, RasterizationSamples = SampleCountFlags.Count1Bit };
            var depthStencil = new PipelineDepthStencilStateCreateInfo { SType = StructureType.PipelineDepthStencilStateCreateInfo, DepthTestEnable = true, DepthWriteEnable = true, DepthCompareOp = CompareOp.Less };

            var colorBlending = new PipelineColorBlendStateCreateInfo { SType = StructureType.PipelineColorBlendStateCreateInfo, AttachmentCount = 0 }; // No color
            var dynamicStates = stackalloc DynamicState[2] { DynamicState.Viewport, DynamicState.Scissor };
            var dynamicStateInfo = new PipelineDynamicStateCreateInfo { SType = StructureType.PipelineDynamicStateCreateInfo, DynamicStateCount = 2, PDynamicStates = dynamicStates };

            var pipelineInfo = new GraphicsPipelineCreateInfo
            {
                SType = StructureType.GraphicsPipelineCreateInfo,
                StageCount = 2,
                PStages = shaderStages,
                PVertexInputState = &vertexInputInfo,
                PInputAssemblyState = &inputAssembly,
                PViewportState = &viewportState,
                PRasterizationState = &rasterizer,
                PMultisampleState = &multisampling,
                PDepthStencilState = &depthStencil,
                PColorBlendState = &colorBlending,
                PDynamicState = &dynamicStateInfo,
                Layout = _shadowPipelineLayout
            };

            var pipelineRenderingInfo = new PipelineRenderingCreateInfo { SType = StructureType.PipelineRenderingCreateInfo, DepthAttachmentFormat = Format.D32Sfloat };
            pipelineInfo.PNext = &pipelineRenderingInfo;

            _halShadowPipeline = CreateGraphicsPipeline(vertCode, fragCode, new[] { _rt.TextureDescriptorSetLayout }, 0, true, true,
                new[] { new Vivid3D.Graphics.PushConstantRangeDesc { Stages = Vivid3D.Graphics.ShaderStage.Vertex | Vivid3D.Graphics.ShaderStage.Fragment, Offset = 0, Size = (uint)sizeof(ShadowPushConstants) } },
                cull: Vivid3D.Graphics.CullMode.None,
                disableDepthClip: false);
            _shadowPipeline = ((PipelineStateVK)_halShadowPipeline).VkPipeline;

            // Spot / directional 2D shadows: separate view+proj + flipped viewport
            var vert2DCode = VulkanShaderCompiler.LoadShaderBytes("shadow_bf_2d.vert.spv");
            var vert2DModule = CreateShaderModule(vert2DCode);
            var shaderStages2D = stackalloc PipelineShaderStageCreateInfo[2];
            shaderStages2D[0] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.VertexBit, Module = vert2DModule, PName = (byte*)entryPoint };
            shaderStages2D[1] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.FragmentBit, Module = fragModule, PName = (byte*)entryPoint };
            pipelineInfo.PStages = shaderStages2D;
            _halShadow2DPipeline = CreateGraphicsPipeline(vert2DCode, fragCode, new[] { _rt.TextureDescriptorSetLayout }, 0, true, true,
                new[] { new Vivid3D.Graphics.PushConstantRangeDesc { Stages = Vivid3D.Graphics.ShaderStage.Vertex | Vivid3D.Graphics.ShaderStage.Fragment, Offset = 0, Size = (uint)sizeof(ShadowPushConstants) } },
                cull: Vivid3D.Graphics.CullMode.None);
            _shadow2DPipeline = ((PipelineStateVK)_halShadow2DPipeline).VkPipeline;

            var rainHeightVert = VulkanShaderCompiler.LoadShaderBytes("rain_height.vert.spv");
            var rainHeightFrag = VulkanShaderCompiler.LoadShaderBytes("rain_height.frag.spv");
            _halRainHeightPipeline = CreateGraphicsPipeline(
                rainHeightVert,
                rainHeightFrag,
                new[] { _rt.TextureDescriptorSetLayout },
                1,
                true,
                true,
                new[] { new Vivid3D.Graphics.PushConstantRangeDesc { Stages = Vivid3D.Graphics.ShaderStage.Vertex | Vivid3D.Graphics.ShaderStage.Fragment, Offset = 0, Size = (uint)sizeof(ShadowPushConstants) } },
                writeAlpha: true,
                additiveBlend: false,
                colorFormat: Format.R16G16B16A16Sfloat,
                cull: Vivid3D.Graphics.CullMode.None,
                colorBlends: [Vivid3D.Graphics.BlendState.Opaque],
                depthCompare: Vivid3D.Graphics.CompareOp.Less,
                hasDepthAttachment: true);

            // Point-light translucent RGB transmittance (dual-map pass 2). Depth write off so
            // opaque depth from pass 1 is preserved; depth test off so glass always writes T.
            var colorFragCode = VulkanShaderCompiler.LoadShaderBytes("shadow_bf_color.frag.spv");
            _halShadowCubeColorPipeline = CreateGraphicsPipeline(vertCode, colorFragCode, new[] { _rt.TextureDescriptorSetLayout }, 1, false, false,
                new[] { new Vivid3D.Graphics.PushConstantRangeDesc { Stages = Vivid3D.Graphics.ShaderStage.Vertex | Vivid3D.Graphics.ShaderStage.Fragment, Offset = 0, Size = (uint)sizeof(ShadowPushConstants) } },
                writeAlpha: true,
                additiveBlend: false,
                colorFormat: Format.R16G16B16A16Sfloat,
                cull: Vivid3D.Graphics.CullMode.None,
                colorBlends: [Vivid3D.Graphics.BlendState.Opaque],
                depthCompare: Vivid3D.Graphics.CompareOp.Less,
                hasDepthAttachment: true);
            _halShadowCubeTranslucentPipeline = _halShadowCubeColorPipeline;

            _vk.DestroyShaderModule(_device, vertModule, null);
            _vk.DestroyShaderModule(_device, vert2DModule, null);
            _vk.DestroyShaderModule(_device, fragModule, null);
            SilkMarshal.FreeString(entryPoint);
        }

        private void ClearColorImageWhite(CommandBuffer cmd, Image image, uint layerCount)
        {
            var range = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, layerCount);
            var clear = new ClearColorValue(1f, 1f, 1f, 1f);
            _vk.CmdClearColorImage(cmd, image, ImageLayout.TransferDstOptimal, &clear, 1, &range);
        }

        private VulkanShadowCubemap CreateShadowCubemap(uint size)
        {
            if (_disposed || _device.Handle == 0)
                throw new InvalidOperationException("VulkanRasterManager is disposed; cannot create shadow cubemap.");
            var cubemap = new VulkanShadowCubemap { Size = size };
            var imageInfo = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                ImageType = ImageType.Type2D,
                Extent = new Extent3D(size, size, 1),
                MipLevels = 1,
                ArrayLayers = 6,
                Format = Format.D32Sfloat,
                Tiling = ImageTiling.Optimal,
                Samples = SampleCountFlags.Count1Bit,
                SharingMode = SharingMode.Exclusive,
                InitialLayout = ImageLayout.Undefined,
                Usage = ImageUsageFlags.DepthStencilAttachmentBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit,
                Flags = ImageCreateFlags.CreateCubeCompatibleBit
            };
            var res = _vk.CreateImage(_device, &imageInfo, null, out cubemap.Image);
            if (res != Result.Success)
            {
                throw new Exception($"Failed to create shadow cubemap image: {res}");
            }

            MemoryRequirements memReqs;
            _vk.GetImageMemoryRequirements(_device, cubemap.Image, out memReqs);
            var allocInfo = new MemoryAllocateInfo { SType = StructureType.MemoryAllocateInfo, AllocationSize = memReqs.Size, MemoryTypeIndex = _rt.Context.FindMemoryType(memReqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit) };
            _vk.AllocateMemory(_device, &allocInfo, null, out cubemap.Memory);
            _vk.BindImageMemory(_device, cubemap.Image, cubemap.Memory, 0);
            try { ResourceLoadTrace.NoteGpuResource($"shadow.cube.depth 0x{cubemap.Image.Handle:x};", (long)memReqs.Size); } catch { }

            var cubeViewInfo = new ImageViewCreateInfo { SType = StructureType.ImageViewCreateInfo, Image = cubemap.Image, ViewType = ImageViewType.TypeCube, Format = Format.D32Sfloat, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, 6) };
            _vk.CreateImageView(_device, &cubeViewInfo, null, out cubemap.CubeView);

            for (uint i = 0; i < 6; i++)
            {
                var faceViewInfo = new ImageViewCreateInfo { SType = StructureType.ImageViewCreateInfo, Image = cubemap.Image, ViewType = ImageViewType.Type2D, Format = Format.D32Sfloat, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, i, 1) };
                _vk.CreateImageView(_device, &faceViewInfo, null, out cubemap.FaceViews[i]);
            }

            var colorInfo = imageInfo;
            colorInfo.Format = Format.R16G16B16A16Sfloat;
            colorInfo.Usage = ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit;
            res = _vk.CreateImage(_device, &colorInfo, null, out cubemap.ColorImage);
            if (res != Result.Success)
                throw new Exception($"Failed to create shadow color cubemap image: {res}");

            _vk.GetImageMemoryRequirements(_device, cubemap.ColorImage, out memReqs);
            allocInfo = new MemoryAllocateInfo { SType = StructureType.MemoryAllocateInfo, AllocationSize = memReqs.Size, MemoryTypeIndex = _rt.Context.FindMemoryType(memReqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit) };
            _vk.AllocateMemory(_device, &allocInfo, null, out cubemap.ColorMemory);
            _vk.BindImageMemory(_device, cubemap.ColorImage, cubemap.ColorMemory, 0);
            try { ResourceLoadTrace.NoteGpuResource($"shadow.cube.color 0x{cubemap.ColorImage.Handle:x};", (long)memReqs.Size); } catch { }

            var colorCubeViewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = cubemap.ColorImage,
                ViewType = ImageViewType.TypeCube,
                Format = Format.R16G16B16A16Sfloat,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 6)
            };
            _vk.CreateImageView(_device, &colorCubeViewInfo, null, out cubemap.ColorCubeView);

            for (uint i = 0; i < 6; i++)
            {
                var faceViewInfo = new ImageViewCreateInfo
                {
                    SType = StructureType.ImageViewCreateInfo,
                    Image = cubemap.ColorImage,
                    ViewType = ImageViewType.Type2D,
                    Format = Format.R16G16B16A16Sfloat,
                    SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, i, 1)
                };
                _vk.CreateImageView(_device, &faceViewInfo, null, out cubemap.ColorFaceViews[i]);
            }

            return cubemap;
        }

        private void DestroyShadowCubemap(VulkanShadowCubemap map)
        {
            for (int i = 0; i < 6; i++)
            {
                if (map.FaceViews[i].Handle != 0)
                    _vk.DestroyImageView(_device, map.FaceViews[i], null);
                if (map.ColorFaceViews[i].Handle != 0)
                    _vk.DestroyImageView(_device, map.ColorFaceViews[i], null);
                map.FaceViews[i] = default;
                map.ColorFaceViews[i] = default;
            }
            if (map.CubeView.Handle != 0)
                _vk.DestroyImageView(_device, map.CubeView, null);
            if (map.ColorCubeView.Handle != 0)
                _vk.DestroyImageView(_device, map.ColorCubeView, null);
            try
            {
                ResourceLoadTrace.ClearGpuResourcesByNamePrefix($"shadow.cube.depth 0x{map.Image.Handle:x};");
                ResourceLoadTrace.ClearGpuResourcesByNamePrefix($"shadow.cube.color 0x{map.ColorImage.Handle:x};");
            }
            catch { /* ignore */ }
            if (map.Image.Handle != 0)
                _vk.DestroyImage(_device, map.Image, null);
            if (map.ColorImage.Handle != 0)
                _vk.DestroyImage(_device, map.ColorImage, null);
            if (map.Memory.Handle != 0)
                _vk.FreeMemory(_device, map.Memory, null);
            if (map.ColorMemory.Handle != 0)
                _vk.FreeMemory(_device, map.ColorMemory, null);
            map.CubeView = default;
            map.ColorCubeView = default;
            map.Image = default;
            map.ColorImage = default;
            map.Memory = default;
            map.ColorMemory = default;
            map.Size = 0;
        }

        private VulkanShadow2DMap CreateShadow2DMap(uint size)
        {
            var map = new VulkanShadow2DMap { Size = size };
            var imageInfo = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                ImageType = ImageType.Type2D,
                Extent = new Extent3D(size, size, 1),
                MipLevels = 1,
                ArrayLayers = 1,
                Format = Format.D32Sfloat,
                Tiling = ImageTiling.Optimal,
                Samples = SampleCountFlags.Count1Bit,
                SharingMode = SharingMode.Exclusive,
                InitialLayout = ImageLayout.Undefined,
                // TransferSrc: mixed CSM blits static cache ↔ working atlas.
                Usage = ImageUsageFlags.DepthStencilAttachmentBit | ImageUsageFlags.SampledBit
                    | ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit
            };
            var res = _vk.CreateImage(_device, &imageInfo, null, out map.Image);
            if (res != Result.Success)
            {
                throw new Exception($"Failed to create shadow 2D map image: {res}");
            }

            MemoryRequirements memReqs;
            _vk.GetImageMemoryRequirements(_device, map.Image, out memReqs);
            var allocInfo = new MemoryAllocateInfo { SType = StructureType.MemoryAllocateInfo, AllocationSize = memReqs.Size, MemoryTypeIndex = _rt.Context.FindMemoryType(memReqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit) };
            _vk.AllocateMemory(_device, &allocInfo, null, out map.Memory);
            _vk.BindImageMemory(_device, map.Image, map.Memory, 0);
            try { ResourceLoadTrace.NoteGpuResource($"shadow.2d.depth 0x{map.Image.Handle:x};", (long)memReqs.Size); } catch { }

            var depthViewInfo = new ImageViewCreateInfo { SType = StructureType.ImageViewCreateInfo, Image = map.Image, ViewType = ImageViewType.Type2D, Format = Format.D32Sfloat, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, 1) };
            _vk.CreateImageView(_device, &depthViewInfo, null, out map.DepthView);
            return map;
        }

        private ShaderModule CreateShaderModule(byte[] code)
        {
            if (code == null || code.Length == 0)
                throw new InvalidOperationException("Shader SPIR-V bytecode is empty. Rebuild engine.content or install the Vulkan SDK shader compiler.");

            fixed (byte* pCode = code)
            {
                var realInfo = new ShaderModuleCreateInfo
                {
                    SType = StructureType.ShaderModuleCreateInfo,
                    CodeSize = (nuint)code.Length,
                    PCode = (uint*)pCode
                };
                var result = _vk.CreateShaderModule(_device, &realInfo, null, out var module);
                if (result != Result.Success)
                    throw new InvalidOperationException($"vkCreateShaderModule failed: {result}");
                return module;
            }
        }

        private string ResolveShaderPath(string filename) => VulkanShaderCompiler.GetShaderPath(filename);



        public static void Render(GameGraph graph, Matrix4 view, Matrix4 proj)
        {
            Instance.RenderScene(graph, view, proj);
        }

        public static void Render(ECSRegistry registry, System.Collections.Generic.IReadOnlyList<int> visibleEntities, Matrix4 view, Matrix4 proj, float near, float far, bool submit = true, bool record = true)
        {
            // Correction matrix to map OpenGL Z [-1, 1] to Vulkan Z [0, 1]
            var correction = new Matrix4(
                1, 0, 0, 0,
                0, 1, 0, 0,
                0, 0, 0.5f, 0,
                0, 0, 0.5f, 1
            );
            Instance.RenderECS(registry, visibleEntities, view, proj, near, far, submit, record);
        }

        private void RenderVisBufferECS(CommandBuffer cmd, ECSRegistry registry, System.Collections.Generic.IReadOnlyList<int> visibleEntities, Matrix4 view, Matrix4 proj, Matrix4 vulkanProj, Matrix4 cullVulkanProj)
        {
           //onsole.WriteLine($"[Vulkan] Starting VisBuffer pass with {visibleEntities?.Count ?? 0} entities. Res: {_rt.RenderWidth}x{_rt.RenderHeight}");

            var clearVal = new ClearValue();
            clearVal.Color.Uint32_0 = 0;
            clearVal.Color.Uint32_1 = 0;
            clearVal.Color.Uint32_2 = 0;
            clearVal.Color.Uint32_3 = 0;

            var depthClear = new ClearValue { DepthStencil = new ClearDepthStencilValue(1, 0) };

            bool useMsaa = _rt.HasSceneMsaa;
            var basicAttachments = stackalloc RenderingAttachmentInfo[1];
            RenderingAttachmentInfo depthAttachment;
            if (useMsaa)
            {
                // Overlay-safe: MSAA draw only — no inline SampleZero/Min resolve (hung AMD).
                // Resolve after EndRendering via vkCmdResolveImage (vis) + shader min-reduce (depth).
                TransitionTrackedLayout(cmd, _rt.MainVisMsaaImage, Format.R32G32Uint, ref _mainVisMsaaLayout, ImageLayout.ColorAttachmentOptimal);
                TransitionTrackedLayout(cmd, _rt.MainDepthMsaaImage, Format.D32Sfloat, ref _mainDepthMsaaLayout, ImageLayout.DepthStencilAttachmentOptimal, ImageAspectFlags.DepthBit);

                basicAttachments[0] = new RenderingAttachmentInfo
                {
                    SType = StructureType.RenderingAttachmentInfo,
                    ImageView = _rt.MainVisMsaaView,
                    ImageLayout = ImageLayout.ColorAttachmentOptimal,
                    LoadOp = AttachmentLoadOp.Clear,
                    StoreOp = AttachmentStoreOp.Store,
                    ClearValue = clearVal
                };
                depthAttachment = new RenderingAttachmentInfo
                {
                    SType = StructureType.RenderingAttachmentInfo,
                    ImageView = _rt.MainDepthMsaaView,
                    ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
                    LoadOp = AttachmentLoadOp.Clear,
                    StoreOp = AttachmentStoreOp.Store,
                    ClearValue = depthClear
                };
            }
            else
            {
                basicAttachments[0] = new RenderingAttachmentInfo { SType = StructureType.RenderingAttachmentInfo, ImageView = HalImageView(GBuffer.VisView), ImageLayout = ImageLayout.General, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store, ClearValue = clearVal };
                depthAttachment = new RenderingAttachmentInfo { SType = StructureType.RenderingAttachmentInfo, ImageView = HalImageView(GBuffer.DepthView), ImageLayout = ImageLayout.DepthStencilAttachmentOptimal, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store, ClearValue = depthClear };
            }

            var renderingInfo = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)ActiveRasterWidth, (uint)ActiveRasterHeight)),
                LayerCount = 1,
                ColorAttachmentCount = 1,
                PColorAttachments = basicAttachments,
                PDepthAttachment = &depthAttachment
            }; 
            int regularCount = _instanceVertexList.Count;
            int noCullCount = _noCullInstanceVertexList.Count;
            bool hasCulledDraws = _lastIndirectDrawCount > 0 && regularCount > 0;
            bool hasNoCullDraws = _lastNoCullDrawCount > 0 && noCullCount > 0;
            bool hasOdoDraws = HasOdoCandidates && !_waterPlanarPassActive;
            if (visibleEntities != null && (hasCulledDraws || hasNoCullDraws || hasOdoDraws))
            {
                // GPU cull pass: hierarchical BVH frustum cull, or flat per-instance cull.
                if (_lastIndirectDrawCount > 0 && regularCount > 0 && !UseCpuInstanceCullPath())
                {
                    if (UseGpuBvhCullPath() && _bvhCullReady && _bvhUploadedThisFrame)
                        DispatchGpuBvhCullPass(cmd, _frameIndex, cullVulkanProj);
                    else
                        DispatchCullPass(cmd, _frameIndex,
                            (uint)regularCount,
                            (uint)_lastIndirectDrawCount,
                            cullVulkanProj);
                }

                // ODO cull now runs on the async compute queue (see RenderECS); nothing to
                // dispatch here — the raster draw is still recorded below as normal.

               //     // --- PASS 1: VisBuffer ---
               // global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[VulkanRaster] RenderECS: {visibleEntities?.Count ?? 0} visible entities.");

                bool visWireframe = GameRenderer.ViewportRenderMode == ViewportRenderMode.Wireframe
                    && _halVisWireframePipeline != null;
                bool bvhIndirectActive = UseGpuBvhCullPath() && _bvhCullReady && _bvhUploadedThisFrame;
                // Native/Rust vis paths still issue DrawIndexedIndirect against the grouped
                // command buffer — keep the C# IndirectCount path when GPU BVH cull is live.
                // Meshlet meshes are removed from the indexed draw (index count 0). The C++
                // and Rust vis recorders never emit the cluster mesh shader, so CPU / no-cull
                // (where BVH is off and native vis would otherwise win) left every sphere invisible.
                bool nativeVis = !bvhIndirectActive && !_clusterLodDrawsInIndirect && !useMsaa && !visWireframe && !hasOdoDraws
                    && VirtualRenderNative.UsesNative(VirtualRenderNative.PassVisBuffer);
                bool visRecordedByNative = nativeVis && TryRecordVisBufferNative(cmd, view, vulkanProj);
                bool visRecordedByRust = !bvhIndirectActive && !_clusterLodDrawsInIndirect && !visRecordedByNative && !_waterPlanarPassActive
                    && !useMsaa && !hasOdoDraws && !visWireframe && TryRecordVisBufferRust(cmd, view, vulkanProj);

                if (!visRecordedByNative && !visRecordedByRust)
                {
                    DispatchClusterLodCull(cmd, view, vulkanProj);
                    ClaimClusterHardwareDraws(cmd);
                    BeginHalRendering(cmd, &renderingInfo);

                    var viewport = new Viewport(0, (float)ActiveRasterHeight, (float)ActiveRasterWidth, -(float)ActiveRasterHeight, 0, 1);
                    SetViewport(cmd, in viewport);
                    var scissor = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)ActiveRasterWidth, (uint)ActiveRasterHeight));
                    SetScissor(cmd, in scissor);

                    var push = new VisPushConstants
                    {
                        ViewProj = view * vulkanProj,
                        View = view,
                        PrevViewProj = _rt.PrevViewProj,
                        ClipPlane = _waterPlanarPassActive ? _waterPlanarClipPlane : default
                    };
                    Hal(cmd).BindIndexBuffer(_globalIndexBuffer!, 0, Vivid3D.Graphics.IndexType.UInt32);

                    var dsArr = stackalloc DescriptorSet[2];
                    dsArr[0] = _resolveDescriptorSets[_frameIndex];
                    dsArr[1] = _rt.TextureDescriptorSet;
                    BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, _halVisPipeline, 0, 2, dsArr);

                    if (_lastIndirectDrawCount > 0 && regularCount > 0)
                    {
                        Hal(cmd).BindPipeline(visWireframe ? _halVisWireframePipeline! : _halVisPipeline);
                        SetGraphicsDepthCullState(cmd, true, true,
                            _waterPlanarPassActive ? CullModeFlags.None : CullModeFlags.BackBit);
                        Hal(cmd).PushConstants(Vivid3D.Graphics.ShaderStage.Vertex | Vivid3D.Graphics.ShaderStage.Fragment | Vivid3D.Graphics.ShaderStage.Task | Vivid3D.Graphics.ShaderStage.Mesh, 0, (uint)sizeof(VisPushConstants), &push);

                        if (UseGpuBvhCullPath() && _bvhCullReady && _bvhUploadedThisFrame)
                        {
                            DrawGpuBvhIndirect(cmd, _frameIndex);
                        }
                        else
                        {
                            Hal(cmd).BindVertexBuffer(1, _culledInstanceBuffers[_frameIndex]!, 0);

                            Hal(cmd).DrawIndexedIndirect(
                                (GPUBufferVK)_indirectDrawBuffers[_frameIndex]!,
                                0,
                                (uint)_lastIndirectDrawCount,
                                (uint)sizeof(DrawIndexedIndirectCommand));
                        }
                    }

                    if (_lastNoCullDrawCount > 0 && _noCullInstanceVertexBuffers[_frameIndex] != null && _noCullIndirectDrawBuffers[_frameIndex] != null)
                    {
                        Hal(cmd).BindPipeline(visWireframe && _halVisWireframePipelineNoCull != null
                            ? _halVisWireframePipelineNoCull
                            : _halVisPipelineNoCull);
                        SetGraphicsDepthCullState(cmd, true, true, CullModeFlags.None);
                        Hal(cmd).PushConstants(Vivid3D.Graphics.ShaderStage.Vertex | Vivid3D.Graphics.ShaderStage.Fragment | Vivid3D.Graphics.ShaderStage.Task | Vivid3D.Graphics.ShaderStage.Mesh, 0, (uint)sizeof(VisPushConstants), &push);

                        Hal(cmd).BindVertexBuffer(1, _noCullInstanceVertexBuffers[_frameIndex]!, 0);

                        Hal(cmd).DrawIndexedIndirect(
                            (GPUBufferVK)_noCullIndirectDrawBuffers[_frameIndex]!,
                            0,
                            (uint)_lastNoCullDrawCount,
                            (uint)sizeof(DrawIndexedIndirectCommand));
                    }

                    if (hasOdoDraws && !_waterPlanarPassActive)
                    {
                        RecordOdoVisBufferDraws(cmd, view, vulkanProj);
                    }

                    RecordClusterLodVis(cmd, push);

                    Hal(cmd).EndRendering();
                    // ODO GPU timestamps (TotalEnd) are now written in the compute command
                    // buffer alongside the cull dispatch; nothing to close here.
                }

            }
            else
            {
                // Empty pass — still need a valid render pass for transitions / clears.
                bool visWireframe = GameRenderer.ViewportRenderMode == ViewportRenderMode.Wireframe
                    && _halVisWireframePipeline != null;
                bool nativeVis = !useMsaa && !visWireframe && !hasOdoDraws
                    && VirtualRenderNative.UsesNative(VirtualRenderNative.PassVisBuffer);
                if (!(nativeVis && TryRecordVisBufferNative(cmd, view, vulkanProj)))
                {
                    BeginHalRendering(cmd, &renderingInfo);
                    Hal(cmd).EndRendering();
                }
                _lastOdoRasterPath = "none";
            }

            if (useMsaa)
            {
                _mainVisMsaaLayout = ImageLayout.ColorAttachmentOptimal;
                _mainDepthMsaaLayout = ImageLayout.DepthStencilAttachmentOptimal;
                // Integer vis: vkCmdResolveImage uses sample 0 (same as former SampleZeroBit).
                ResolveMsaaColor(cmd, _rt.MainVisMsaaImage, ref _mainVisMsaaLayout, Format.R32G32Uint,
                    _rt.MainVisImage, ref _mainVisLayout);
                TransitionTrackedLayout(cmd, _rt.MainVisMsaaImage, Format.R32G32Uint, ref _mainVisMsaaLayout, ImageLayout.ShaderReadOnlyOptimal);
                TransitionTrackedLayout(cmd, _rt.MainVisImage, Format.R32G32Uint, ref _mainVisLayout, ImageLayout.General);
                ResolveMsaaDepthMinToMain(cmd, ActiveRasterWidth, ActiveRasterHeight);
            }
            else
            {
                // Depth transitioned to ShaderReadOnly for Resolve pass
                TransitionTrackedLayout(cmd, _rt.MainDepthImage, Format.D32Sfloat, ref _mainDepthLayout, ImageLayout.ShaderReadOnlyOptimal, ImageAspectFlags.DepthBit);
            }
            _vsmMarkView = view;
            _vsmMarkProj = vulkanProj;
            _vsmMarkReady = !useMsaa && _mainDepthLayout == ImageLayout.ShaderReadOnlyOptimal;

            // SYNC: Ensure Visibility Buffer writes are finished and visible to the Resolve pass (which reads it as a storage image)
            var visBarrier = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                SrcAccessMask = AccessFlags.ColorAttachmentWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit,
                OldLayout = ImageLayout.General,
                NewLayout = ImageLayout.General,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Image = _rt.MainVisImage,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };
            Hal(cmd).TransitionImage((nint)(long)_rt.MainVisImage.Handle, Vivid3D.Graphics.ResourceState.General, Vivid3D.Graphics.ResourceState.General);
        }

        private List<InstanceData> _instanceDataList = new List<InstanceData>();
        private List<int> _instanceEntityIds = new List<int>();
        /// <summary>Parallel to <see cref="_instanceDataList"/> — world cull AABB (skeletal uses posed/bone union).</summary>
        private List<BoundingBox> _instanceWorldCullAabb = new List<BoundingBox>();
        /// <summary>Parallel to <see cref="_instanceDataList"/> — ECS entity index per vis-buffer instance.</summary>
        public ReadOnlySpan<int> InstanceEntityIds => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_instanceEntityIds);
        private List<RTMaterialData> _resolveMaterialList = new List<RTMaterialData>();
        private Dictionary<Mesh, uint> _globalMeshToIndex = new Dictionary<Mesh, uint>();
        private List<MeshData> _globalMeshData = new List<MeshData>();
        private List<uint> _globalMeshIndexCounts = new List<uint>();

        private bool TryGetGlobalMeshEntry(Mesh mesh, out uint meshIdx, out MeshData meshData, out uint indexCount)
        {
            meshIdx = 0;
            meshData = default;
            indexCount = 0;
            if (!_globalMeshToIndex.TryGetValue(mesh, out meshIdx))
                return false;
            int idx = (int)meshIdx;
            if (idx < 0 || idx >= _globalMeshData.Count || idx >= _globalMeshIndexCounts.Count)
                return false;
            meshData = _globalMeshData[idx];
            indexCount = _globalMeshIndexCounts[idx];
            return true;
        }

        private List<CulledInstanceData> _editorCulledInstanceScratch = new List<CulledInstanceData>();

        // Editor selection outline: filtered draw data for isolated depth pass
        private List<InstanceData> _editorSelInstanceData = new List<InstanceData>();
        private List<CulledInstanceData> _editorSelCulledInstances = new List<CulledInstanceData>();
        private List<CulledInstanceData> _editorSelNoCullInstances = new List<CulledInstanceData>();
        private List<DrawIndexedIndirectCommand> _editorSelIndirect = new List<DrawIndexedIndirectCommand>();
        private List<DrawIndexedIndirectCommand> _editorSelNoCullIndirect = new List<DrawIndexedIndirectCommand>();
        private readonly HashSet<int> _editorSelOdoEntityScratch = new HashSet<int>();
        public int LastActiveTriangleCount { get; private set; }
        public int LastOdoFrontierTriangleCount { get; private set; }
        public int LastMaxActiveLodIndex { get; private set; }
        public int LastActiveUniqueLodCount { get; private set; }
        public int LastSceneMaxLodLevels { get; private set; }
        public bool SceneHasEmissive { get; private set; }

        private bool ShouldRunEmissiveBloom() =>
            Renderer.EnableEmissiveBloom && SceneHasEmissive;
        private readonly HashSet<int> _activeLodLevelScratch = new HashSet<int>();
        private readonly Vivid3D.Graphics.GPUBuffer?[] _editorSelInstanceDataBuffers = new Vivid3D.Graphics.GPUBuffer?[2];
        private readonly Vivid3D.Graphics.GPUBuffer?[] _editorSelCulledBuffers = new Vivid3D.Graphics.GPUBuffer?[2];
        private readonly Vivid3D.Graphics.GPUBuffer?[] _editorSelNoCullBuffers = new Vivid3D.Graphics.GPUBuffer?[2];
        private readonly Vivid3D.Graphics.GPUBuffer?[] _editorSelIndirectBuffers = new Vivid3D.Graphics.GPUBuffer?[2];
        private readonly Vivid3D.Graphics.GPUBuffer?[] _editorSelNoCullIndirectBuffers = new Vivid3D.Graphics.GPUBuffer?[2];
        private DescriptorSet[] _editorSelDescriptorSets = new DescriptorSet[2];
        private Pipeline _editorSelectionDepthPipeline;
        private PipelineLayout _editorSelectionDepthPipelineLayout;
        private Vivid3D.Graphics.PipelineState _halEditorSelectionDepthPipeline = null!;
        private bool _editorSelectionDepthPipelineReady;

        /// <summary>
        /// Registers one mesh in the global GPU atlas. Main thread only: a mesh created during play must be
        /// registered here before the render thread draws it, or the render thread skips it.
        /// </summary>
        public void PrewarmMeshOnMainThread(Mesh? mesh)
        {
            if (System.Threading.Thread.CurrentThread.ManagedThreadId != _mainThreadId)
                return;
            PrewarmMeshWithLods(mesh);
        }

        public void PrewarmGlobalMeshes(ECSRegistry registry)
        {
            for (int i = 0; i < registry.EntityCount; i++)
            {
                if (!registry.EntityActive[i] || (registry.ComponentMask[i] & ECSRegistry.MaskRenderable) == 0)
                    continue;
                var mesh = registry.Renderables[i].Mesh;
                PrewarmMeshWithLods(mesh);
            }
        }

        private void PrewarmMeshWithLods(Mesh? mesh)
        {
            if (mesh == null) return;
            if (mesh.LodGroup == null)
            {
                GetOrRegisterMeshGlobal(mesh);
            }
            else
            {
                var levelLogs = new List<(int levelIndex, Mesh mesh, uint gpuIndex, bool registered)>();
                for (int i = 0; i < mesh.LodGroup.Levels.Length; i++)
                {
                    Mesh lodMesh = mesh.LodGroup.Levels[i];
                    uint idx = GetOrRegisterMeshGlobal(lodMesh);
                    bool registered = _globalMeshToIndex.ContainsKey(lodMesh);
                    levelLogs.Add((i, lodMesh, idx, registered));
                    if (!registered && lodMesh != mesh)
                        Console.WriteLine($"[VulkanRaster] Failed to pre-register LOD mesh (id={lodMesh.MeshId}, {lodMesh.TriangleCount} tris) for source mesh {mesh.MeshId}.");
                }

                MeshLodDiagnostics.LogPrewarm(mesh, levelLogs);
            }

            if (mesh.OdoAsset is { IsValid: true } odoAsset)
            {
                GetOrRegisterMeshGlobal(mesh);
            }
        }

        private Vector3 _lastLodCameraPos = new Vector3(float.NaN, float.NaN, float.NaN);
        private int _lastResolvedMaxLodIndex = -1;
        private string _lastResolveRebuildMode = "init";

        private static Vector3 GetCameraWorldPosition(Matrix4 view)
        {
            return view.Inverted().ExtractTranslation();
        }

        private Mesh ResolveRegisteredLodMesh(Mesh sourceMesh, Matrix4 worldMatrix, Matrix4 view, out int levelIndex, out int requestedLevel)
        {
            levelIndex = 0;
            requestedLevel = 0;
            if (!GameRenderer.MeshLodEnabled || sourceMesh.LodGroup == null)
                return sourceMesh;

            var group = sourceMesh.LodGroup;
            LodSelectionInfo selection = group.EvaluateSelection(worldMatrix, GetCameraWorldPosition(view));
            requestedLevel = selection.LevelIndex;
            levelIndex = requestedLevel;

            for (int i = levelIndex; i >= 0; i--)
            {
                Mesh candidate = group.Levels[i];
                if (_globalMeshToIndex.ContainsKey(candidate))
                {
                    levelIndex = i;
                    return candidate;
                }
            }

            levelIndex = 0;
            return sourceMesh;
        }

        private void LogRuntimeLodIfNeeded(
            Mesh sourceMesh,
            int entityIdx,
            Matrix4 worldMatrix,
            Matrix4 view,
            Mesh drawnMesh,
            int requestedLevel,
            int activeLevel,
            string resolveRebuildMode)
        {
            if (sourceMesh.LodGroup == null)
                return;

            LodSelectionInfo selection = sourceMesh.LodGroup.EvaluateSelection(worldMatrix, GetCameraWorldPosition(view));
            bool fallbackUsed = activeLevel != requestedLevel;
            MeshLodDiagnostics.LogRuntimeSelection(
                sourceMesh.MeshId,
                entityIdx,
                selection,
                requestedLevel,
                activeLevel,
                drawnMesh,
                fallbackUsed,
                resolveRebuildMode,
                LastActiveTriangleCount);
        }

        private Mesh ResolveLodMesh(Mesh sourceMesh, Matrix4 worldMatrix, Matrix4 view)
        {
            return ResolveRegisteredLodMesh(sourceMesh, worldMatrix, view, out _, out _);
        }

        private int ResolveActiveLodLevelIndex(Mesh sourceMesh, Matrix4 worldMatrix, Matrix4 view)
        {
            if (!GameRenderer.MeshLodEnabled || sourceMesh.LodGroup == null)
                return 0;
            ResolveRegisteredLodMesh(sourceMesh, worldMatrix, view, out int levelIndex, out _);
            return levelIndex;
        }

        private void RefreshActiveTriangleCount(ECSRegistry registry, Matrix4 view)
        {
            int total = 0;
            _activeLodLevelScratch.Clear();
            int maxLodLevels = 1;

            for (int i = 0; i < _instanceEntityIds.Count; i++)
            {
                int entityIdx = _instanceEntityIds[i];
                ref var renderable = ref registry.Renderables[entityIdx];
                if (renderable.Mesh == null)
                    continue;

                var model = registry.Transforms[entityIdx].WorldMatrix;
                Mesh mesh = ResolveRegisteredLodMesh(renderable.Mesh, model, view, out int activeLodIndex, out int requestedLevel);
                total += mesh.TriangleCount;
                _activeLodLevelScratch.Add(activeLodIndex);
                LogRuntimeLodIfNeeded(renderable.Mesh, entityIdx, model, view, mesh, requestedLevel, activeLodIndex, _lastResolveRebuildMode);
                if (renderable.Mesh.LodGroup != null)
                    maxLodLevels = Math.Max(maxLodLevels, renderable.Mesh.LodGroup.LevelCount);
            }

            LastActiveTriangleCount = total;
            LastMaxActiveLodIndex = 0;
            foreach (int lodIndex in _activeLodLevelScratch)
                LastMaxActiveLodIndex = Math.Max(LastMaxActiveLodIndex, lodIndex);
            LastActiveUniqueLodCount = _activeLodLevelScratch.Count;
            LastSceneMaxLodLevels = maxLodLevels;
            MeshLodDiagnostics.LogResolveBuffer(
                _lastResolveRebuildMode,
                _instanceEntityIds.Count,
                LastActiveTriangleCount,
                LastMaxActiveLodIndex,
                LastSceneMaxLodLevels);
        }

        private static int NextAtlasCapacity(int current, int needed)
        {
            long cap = Math.Max(current, 1);
            while (cap < needed)
            {
                cap *= 2;
                if (cap > int.MaxValue / 2)
                    return needed;
            }
            return (int)cap;
        }

        private bool EnsureGlobalMeshCapacity(int extraVerts, int extraIndices)
        {
            int needV = _globalVertexCount + extraVerts;
            int needI = _globalIndexCount + extraIndices;
            if (needV <= _maxGlobalVertices && needI <= _maxGlobalIndices)
                return true;

            if (needV > MAX_GLOBAL_VERTICES || needI > MAX_GLOBAL_INDICES)
            {
                MemoryPressure.NotifyExhausted(
                    $"Mesh GPU atlas hard cap exceeded (need {needV:N0} verts / {needI:N0} indices; max {MAX_GLOBAL_VERTICES:N0}/{MAX_GLOBAL_INDICES:N0}).");
                return false;
            }

            int newV = _maxGlobalVertices;
            int newI = _maxGlobalIndices;
            if (needV > newV) newV = Math.Min(MAX_GLOBAL_VERTICES, NextAtlasCapacity(newV, needV));
            if (needI > newI) newI = Math.Min(MAX_GLOBAL_INDICES, NextAtlasCapacity(newI, needI));
            return TryGrowGlobalMeshBuffers(newV, newI);
        }

        private bool TryGrowGlobalMeshBuffers(int newMaxVerts, int newMaxIndices)
        {
            WaitForGpuIdle();

            Vivid3D.Graphics.GPUBuffer? newVerts = null;
            Vivid3D.Graphics.GPUBuffer? newIndices = null;
            try
            {
                newVerts = CreateBuffer(
                    (ulong)newMaxVerts * (ulong)sizeof(RTVertex),
                    BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit | BufferUsageFlags.VertexBufferBit | BufferUsageFlags.ShaderDeviceAddressBit,
                    MemoryPropertyFlags.DeviceLocalBit,
                    "atlas.GlobalVertices");
                newIndices = CreateBuffer(
                    (ulong)newMaxIndices * 4ul,
                    BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferSrcBit | BufferUsageFlags.TransferDstBit | BufferUsageFlags.IndexBufferBit | BufferUsageFlags.ShaderDeviceAddressBit,
                    MemoryPropertyFlags.DeviceLocalBit,
                    "atlas.GlobalIndices");
            }
            catch (Exception ex) when (ex is GpuOutOfMemoryException or OutOfMemoryException)
            {
                newVerts?.Dispose();
                newIndices?.Dispose();
                MemoryPressure.NotifyExhausted(
                    $"Could not grow the mesh GPU atlas to {newMaxVerts:N0} verts / {newMaxIndices:N0} indices. {ex.Message}");
                return false;
            }
            catch (Exception ex)
            {
                newVerts?.Dispose();
                newIndices?.Dispose();
                Console.WriteLine($"[VulkanRaster] Mesh atlas grow failed: {ex.Message}");
                MemoryPressure.NotifyExhausted($"GPU mesh atlas allocation failed: {ex.Message}");
                return false;
            }

            var live = new List<Mesh>(_globalMeshes);
            _globalVertexBuffer?.Dispose();
            _globalIndexBuffer?.Dispose();
            _globalVertexBuffer = newVerts;
            _globalIndexBuffer = newIndices;
            _maxGlobalVertices = newMaxVerts;
            _maxGlobalIndices = newMaxIndices;
            ClearGlobalMeshAtlasCpu();

            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[VulkanRaster] Grew global mesh atlas to {newMaxVerts:N0} verts / {newMaxIndices:N0} indices (~{((ulong)newMaxVerts * (ulong)sizeof(RTVertex) + (ulong)newMaxIndices * 4ul) / (1024ul * 1024ul)} MB).");

            foreach (var liveMesh in live)
                GetOrRegisterMeshGlobal(liveMesh);

            _forceResolveBufferRebuild = true;
            _meshDataDirty = true;
            _bypassHiZFrames = Math.Max(_bypassHiZFrames, 4);
            return true;
        }

        private uint GetOrRegisterMeshGlobal(Mesh mesh)
        {
            if (mesh.ExcludeFromShadows)
                return 0;

            if (_globalMeshToIndex.TryGetValue(mesh, out uint meshIdx)) return meshIdx;

            if (System.Threading.Thread.CurrentThread.ManagedThreadId != _mainThreadId)
            {
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[VulkanRaster] Mesh (id={mesh.MeshId}) was not pre-registered on the main thread — skipping render-thread GPU upload to avoid device lost.");
                return 0;
            }

            Vivid3D.Draw.VulkanMeshResource res;
            try
            {
                res = _rt.GetOrImportMesh(mesh);
            }
            catch (Exception ex) when (ex is GpuOutOfMemoryException or OutOfMemoryException)
            {
                MemoryPressure.NotifyExhausted($"Failed to upload mesh id={mesh.MeshId} ({mesh.Vertices.Length:N0} verts): {ex.Message}");
                return 0;
            }

            uint vCount = (uint)mesh.Vertices.Length;
            uint iCount = (uint)mesh.Indices.Length;

            if (!EnsureGlobalMeshCapacity((int)vCount, (int)iCount))
            {
                Console.WriteLine($"[VulkanRaster] Could not grow global mesh atlas — skipping mesh id={mesh.MeshId} ({vCount} verts, {iCount} indices).");
                return 0;
            }

            uint vOffset = (uint)_globalVertexCount;
            uint iOffset = (uint)_globalIndexCount;

            _rt.ExecuteOneTimeCommands(cmd => {
                var vRegion = new BufferCopy { SrcOffset = 0, DstOffset = (ulong)(vOffset * sizeof(RTVertex)), Size = (ulong)(vCount * sizeof(RTVertex)) };
                Hal(cmd).CopyBuffer(HalBuffer(res.VertexBuffer, Vivid3D.Graphics.GPUBufferUsage.Staging), _globalVertexBuffer!, vRegion.SrcOffset, vRegion.DstOffset, vRegion.Size);
                
                var iRegion = new BufferCopy { SrcOffset = 0, DstOffset = (ulong)(iOffset * sizeof(uint)), Size = (ulong)(iCount * sizeof(uint)) };
                Hal(cmd).CopyBuffer(HalBuffer(res.IndexBuffer, Vivid3D.Graphics.GPUBufferUsage.Staging), _globalIndexBuffer!, iRegion.SrcOffset, iRegion.DstOffset, iRegion.Size);

                // Ensure data is visible to shaders
                var halBarriers = new Vivid3D.Graphics.Barrier[]
                {
                    new Vivid3D.Graphics.Barrier
                    {
                        Buffer = _globalVertexBuffer,
                        Before = Vivid3D.Graphics.ResourceState.TransferDst,
                        After = Vivid3D.Graphics.ResourceState.ShaderRead,
                        SrcStages = Vivid3D.Graphics.PipelineStageMask.Transfer,
                        DstStages = Vivid3D.Graphics.PipelineStageMask.AllCommands
                    },
                    new Vivid3D.Graphics.Barrier
                    {
                        Buffer = _globalIndexBuffer,
                        Before = Vivid3D.Graphics.ResourceState.TransferDst,
                        After = Vivid3D.Graphics.ResourceState.ShaderRead,
                        SrcStages = Vivid3D.Graphics.PipelineStageMask.Transfer,
                        DstStages = Vivid3D.Graphics.PipelineStageMask.AllCommands
                    }
                };
                Hal(cmd).PipelineBarrier(halBarriers);
            });

            meshIdx = (uint)_globalMeshData.Count;
            _globalMeshData.Add(new MeshData { VertexOffset = vOffset, IndexOffset = iOffset });
            _globalMeshIndexCounts.Add(iCount);
            _globalMeshes.Add(mesh);
            _globalMeshToIndex[mesh] = meshIdx;

            _globalVertexCount += (int)vCount;
            _globalIndexCount += (int)iCount;
            
            // New atlas entries require a resolve-pool rebuild on the render thread.
            _forceResolveBufferRebuild = true;
            _meshDataDirty = true;
            _bypassHiZFrames = Math.Max(_bypassHiZFrames, 4);
            
            return meshIdx;
        }

        private void EnsureCulledInstanceBufferCapacity(int frameIdx, int instanceCount)
        {
            ulong size = (ulong)Math.Max(instanceCount, 1) * (ulong)sizeof(CulledInstanceData);
            if (_culledInstanceBuffers[frameIdx] == null || _culledInstanceBuffers[frameIdx]!.SizeBytes < size)
            {
                _culledInstanceBuffers[frameIdx]?.Dispose();
                _culledInstanceBuffers[frameIdx] = CreateBuffer(size,
                    BufferUsageFlags.StorageBufferBit | BufferUsageFlags.VertexBufferBit | BufferUsageFlags.TransferSrcBit | BufferUsageFlags.TransferDstBit,
                    MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            }
        }

        private bool _meshDataDirty = true;
        private List<InstanceVertexData>         _instanceVertexList = new List<InstanceVertexData>();
        private List<DrawIndexedIndirectCommand>  _indirectCmdList    = new List<DrawIndexedIndirectCommand>();
        private List<MeshGroupBounds>             _meshBoundsList     = new List<MeshGroupBounds>();
        private List<Vector4>                     _meshletSphereList  = new List<Vector4>();
        private List<Mesh>                        _globalMeshes       = new List<Mesh>();

        // No-cull pass CPU lists (for double-sided geometry: BSP, transparent, etc.)
        private List<CulledInstanceData>          _noCullInstanceVertexList = new List<CulledInstanceData>();
        private List<DrawIndexedIndirectCommand>  _noCullIndirectCmdList    = new List<DrawIndexedIndirectCommand>();
        private int _lastNoCullDrawCount = 0;
        private List<(int idx, ERenderable r, bool noCull)> _sortedRenderablesScratch = new List<(int, ERenderable, bool)>(1024);
        private List<int> _rasterVisibleEntitiesScratch = new List<int>(1024);
        private List<int> _activeLightIndicesScratch = new List<int>(16);
        private const int HiZBypassFramesOnCameraMove = 1;

        private int[] _cachedStructureEntityIds = Array.Empty<int>();
        /// <summary>Expanded instance slots last committed (may be ≫ unique entities for GpuInstanceGrid).</summary>
        private int _cachedStructureInstanceCount;
        private readonly Dictionary<int, (Material? mat, Mesh? mesh, RenderKind renderKind)> _cachedStructureRenderables = new();
        private readonly Dictionary<int, Matrix4> _cachedStructureTransforms = new();
        private readonly List<int> _structureEntityScratch = new(1024);
        /// <summary>Per expanded slot: grid index within GpuInstanceGrid (0 if single instance).</summary>
        private readonly List<int> _instanceGridIndices = new(1024);
        private readonly List<int> _allRasterEntitiesScratch = new(8192);
        private ECSRegistry? _entityMeshSortRegistry;
        private Comparison<int>? _entityMeshSortComparison;
        private static readonly Comparison<(int idx, ERenderable r, bool noCull)> s_noCullSort =
            static (a, b) => a.noCull.CompareTo(b.noCull);
        private readonly List<UserMaterialResolveDraw> _userMaterialResolveDrawsScratch = new(16);
        private readonly Dictionary<string, List<(UserMaterial mat, uint matIdx)>> _userMaterialBySpvScratch =
            new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, (DateTime writeUtc, ShaderBindings bindings)> s_shaderBindingsCache =
            new(StringComparer.OrdinalIgnoreCase);
        private Matrix4 _lastResolveView = Matrix4.Identity;
        private bool _forceResolveBufferRebuild = true;
        private const int ResolveBufferBothFramesValid = 0b11;
        private const int InstancePoolMinCapacity = 256;
        private int _resolveBufferValidMask = 0;

        [Flags]
        private enum RasterDescriptorDirty : uint
        {
            None = 0,
            Cluster = 1 << 0,
            Shadow = 1 << 1,
            Volumetric = 1 << 2,
            Bloom = 1 << 3,
            ClusteredG = 1 << 4,
            Skybox = 1 << 5,
            VRS = 1 << 6,
            All = Cluster | Shadow | Volumetric | Bloom | ClusteredG | Skybox | VRS
        }

        private RasterDescriptorDirty[] _rasterDescriptorDirty = new RasterDescriptorDirty[2] {
            RasterDescriptorDirty.Bloom | RasterDescriptorDirty.ClusteredG | RasterDescriptorDirty.Skybox | RasterDescriptorDirty.VRS,
            RasterDescriptorDirty.Bloom | RasterDescriptorDirty.ClusteredG | RasterDescriptorDirty.Skybox | RasterDescriptorDirty.VRS
        };

        private struct CachedUserMaterialProps
        {
            public OpenTK.Mathematics.Vector4 AlbedoColor;
            public OpenTK.Mathematics.Vector3 EmissiveColor;
            public float Metallic;
            public float Roughness;
            public float AO;
            public int AlbedoMapIdx;
        }

        private readonly Dictionary<UserMaterial, CachedUserMaterialProps> _userMaterialPropsCache = new Dictionary<UserMaterial, CachedUserMaterialProps>();

        private void ShadePackedResolveMaterial(int index)
        {
            if ((uint)index >= (uint)_resolveMaterialList.Count)
                return;
            var data = _resolveMaterialList[index];
            GameRenderer.ApplyViewportShading(ref data);
            _resolveMaterialList[index] = data;
        }

        /// <summary>Mark resolve/instance pool dirty without clearing lists (safe from UI thread).</summary>
        public void RequestResolveRebuild()
        {
            _forceResolveBufferRebuild = true;
            _shadowCasterListFrame = -1;
            _bypassHiZFrames = Math.Max(_bypassHiZFrames, 4);
        }

        /// <summary>
        /// Cull-mode switch: rebuild instance pool + clear soft Hi-Z history so the new path
        /// does not inherit visibility bits / occluder state from the previous mode.
        /// </summary>
        public void NotifyCullModeChanged()
        {
            RequestResolveRebuild();
            ClearCullVisibilityHistory();
            _bypassHiZFrames = Math.Max(_bypassHiZFrames, 8);
            _bvhUploadedThisFrame = false;
            InvalidateBvhTopologyCache();
        }

        public void InvalidateResolveCaches()
        {
            _forceResolveBufferRebuild = true;
            _userMaterialPropsCache.Clear();
            // Force a fresh rebuild of the shadow caster list on the next frame — the set of
            // raster-eligible shadow casters may have changed (e.g. RenderKind → Raytraced).
            _shadowCasterListFrame = -1;
            _rasterDescriptorDirty[0] = RasterDescriptorDirty.Bloom | RasterDescriptorDirty.ClusteredG | RasterDescriptorDirty.Skybox | RasterDescriptorDirty.VRS;
            _rasterDescriptorDirty[1] = RasterDescriptorDirty.Bloom | RasterDescriptorDirty.ClusteredG | RasterDescriptorDirty.Skybox | RasterDescriptorDirty.VRS;
            _cachedStructureEntityIds = Array.Empty<int>();
            _cachedStructureInstanceCount = 0;
            _cachedStructureRenderables.Clear();
            _cachedStructureTransforms.Clear();
            _resolveBufferValidMask = 0;
            InvalidateShadowGeometry();
            _clusterDataValidMask = 0;
            ClearResolveInstancePool();
            ClearOdoCandidates();
            InvalidateVolumetricState();
            ClearCullVisibilityHistory();
            _bypassHiZFrames = Math.Max(_bypassHiZFrames, 4);
        }

        /// <summary>
        /// Drops temporal froxel history and schedules a GPU clear of all froxel volumes.
        /// Call on New Scene / Load Scene so previous god-rays cannot ghost into an empty viewport.
        /// </summary>
        public void InvalidateVolumetricState()
        {
            _volHistoryValid = false;
            _volLastCamValid = false;
            _volCameraMotion = 0f;
            _volFroxelClearPending = true;
        }

        /// <summary>
        /// Opening-cine cuts reproject the editor volume onto the new view. The far
        /// slice can come back with transmittance 0 and the skybox goes black for
        /// that frame. Drop history so this view's integrate is used as-is. Do not
        /// skip the froxel on the sky draw — that shows the raw HDR and goes white.
        /// </summary>
        private void NoteVolumetricCameraCut(Matrix4 view)
        {
            Vector3 pos = Matrix4.Invert(view).ExtractTranslation();
            Vector3 fwd = -view.Row2.Xyz;
            if (fwd.LengthSquared > 1e-8f)
                fwd = Vector3.Normalize(fwd);
            else
                fwd = -Vector3.UnitZ;

            _volCameraCutThisFrame = false;
            _volHoldJitter = false;
            _volCameraMotion = 0f;
            if (_volLastCamValid)
            {
                float move = Vector3.Distance(pos, _volLastCamPos);
                float turn = 1f - Math.Clamp(Vector3.Dot(fwd, _volLastCamFwd), -1f, 1f);
                // Deadzone: RMB-hold / float noise must not count as motion.
                if (move < 0.001f) move = 0f;
                if (turn < 0.00008f) turn = 0f;
                float turnMotion = Math.Clamp(turn / 0.02f, 0f, 1f);
                float moveMotion = Math.Clamp(move / 0.75f, 0f, 1f);
                _volCameraMotion = Math.Max(turnMotion, moveMotion);
                if (move > 6f || turn > 0.12f)
                {
                    _volHistoryValid = false;
                    _volCameraCutThisFrame = true;
                    _volCameraMotion = 1f;
                }
            }

            _volLastCamPos = pos;
            _volLastCamFwd = fwd;
            _volLastCamValid = true;
        }

        private void ClearVolumetricFroxels(CommandBuffer cmd)
        {
            ClearFroxelVolume(cmd, _rt.FroxelImage, ref _froxelImageLayout);
            ClearFroxelVolume(cmd, _rt.FroxelBlurredImage, ref _froxelBlurredLayout);
            if (_rt.FroxelHistoryImage.Handle != 0)
                ClearFroxelVolume(cmd, _rt.FroxelHistoryImage, ref _froxelHistoryLayout);
            _volHistoryValid = false;
            _volFroxelClearPending = false;
        }

        /// <summary>
        /// Froxel depth for push constants / sky sample. Zero when fog is off or no light
        /// contributes volumetrics this frame (avoids sampling a cleared volume).
        /// </summary>
        private int EffectiveFroxelGridZ() =>
            _volumetricFogActiveThisFrame ? VulkanRTManager.FroxelDepth : 0;

        private void RefreshVolumetricFogActive(List<int> activeLightIndices, ECSRegistry registry)
        {
            _volumetricFogActiveThisFrame = false;
            if (!Renderer.EnableVolumetricFog || _minimalToolPreview)
            {
                // Pending clear used to stay true forever with fog off, so every frame
                // rewrote the volumetric descriptor sets on the lighting path.
                _volFroxelClearPending = false;
                _volHistoryValid = false;
                return;
            }
            if (activeLightIndices == null || registry == null)
                return;

            for (int i = 0; i < activeLightIndices.Count; i++)
            {
                int entity = activeLightIndices[i];
                if (entity < 0 || entity >= registry.EntityCount)
                    continue;
                ref var light = ref registry.Lights[entity];
                if (light.EnableVolumetric && light.Intensity > 1e-5f)
                {
                    _volumetricFogActiveThisFrame = true;
                    return;
                }
            }
        }

        private void ClearFroxelVolume(CommandBuffer cmd, Image image, ref ImageLayout layout)
        {
            if (image.Handle == 0) return;
            TransitionTrackedLayout(cmd, image, Format.R16G16B16A16Sfloat, ref layout, ImageLayout.TransferDstOptimal);
            var range = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
            var clear = new ClearColorValue(0f, 0f, 0f, 0f);
            _vk.CmdClearColorImage(cmd, image, ImageLayout.TransferDstOptimal, &clear, 1, &range);
            TransitionTrackedLayout(cmd, image, Format.R16G16B16A16Sfloat, ref layout, ImageLayout.ShaderReadOnlyOptimal);
        }

        /// <summary>
        /// Drops all CPU-side instance/indirect state so the GPU cannot replay stale draws
        /// after the scene graph is cleared (e.g. File → New Scene).
        /// </summary>
        private void ClearResolveInstancePool()
        {
            _instanceDataList.Clear();
            _instanceEntityIds.Clear();
            _instanceWorldCullAabb.Clear();
            _instanceGridIndices.Clear();
            _instanceVertexList.Clear();
            _noCullInstanceVertexList.Clear();
            _resolveMaterialList.Clear();
            _materialToIndex.Clear();
            _activeUserMaterials.Clear();
            _indirectCmdList.Clear();
            _noCullIndirectCmdList.Clear();
            _meshBoundsList.Clear();
            _meshletSphereList.Clear();
            InvalidateBvhTopologyCache();
            _bvhLeafCount = 0;
            _bvhNodeCount = 0;
            _bvhUploadedThisFrame = false;
            _lastIndirectDrawCount = 0;
            _lastNoCullDrawCount = 0;
            LastActiveTriangleCount = 0;
            LastOdoFrontierTriangleCount = 0;
            LastMaxActiveLodIndex = 0;
            LastActiveUniqueLodCount = 0;
            LastSceneMaxLodLevels = 1;
            _activeLodLevelScratch.Clear();
            SceneHasEmissive = false;
        }

        private void InvalidateShadowGeometry()
        {
            _shadowGeometryEpoch++;
            _lastVsmDemandGeometryEpoch = uint.MaxValue;
            for (int i = 0; i < _shadowMapValid.Length; i++)
            {
                _shadowMapValid[i] = false;
                InvalidateCsmStaticCache(i);
            }
            _traditionalShadowCasterTransforms.Clear();
            _shadowCasterBvhGeoEpoch = uint.MaxValue;
            _shadowCasterBvh.Clear();
        }

        /// <summary>
        /// Clears traditional (non-VSM) shadow-map reuse without bumping the geometry epoch.
        /// Used when casters move/animate — VSM handles that via page demand separately.
        /// </summary>
        private void InvalidateTraditionalShadowMaps()
        {
            for (int i = 0; i < _shadowMapValid.Length; i++)
            {
                _shadowMapValid[i] = false;
                _lastCsmCameraValid[i] = false;
            }
        }

        /// <summary>
        /// Spot/directional traditional maps are cached by light params only. Invalidate when any
        /// shadow caster's world pose moves by a meaningful amount. Exact matrix compares were
        /// failing every play frame from BakeToECS float noise, so spot/point maps never skipped
        /// while edit (no physics) could still reuse them — even with the editor camera moving.
        /// Does NOT clear point split static/dynamic face caches — those use per-face hashes.
        /// </summary>
        private void InvalidateTraditionalShadowMapsIfCastersMoved(ECSRegistry registry)
        {
            if (!GameRenderer.EnableShadowMapCache)
                return;

            // FreezeTraditionalShadowCache is for FSR history during gizmo drag — not shadows.
            // Static casters are skipped below; Dynamic root pose must invalidate traditional maps
            // (NavAgent walks). Bone-only skeletal anim does not change WorldMatrix — leave maps.
            EnsureShadowCasterEntityList(registry);

            bool moved = false;
            int movedCount = 0;
            for (int i = 0; i < _shadowCasterEntitiesScratch.Count; i++)
            {
                int e = _shadowCasterEntitiesScratch[i];
                // Static mobility: traditional maps keep the last baked pose (no per-gizmo wipe).
                if (registry.Renderables[e].MovementType != MovementType.Dynamic)
                    continue;

                var world = registry.Transforms[e].WorldMatrix;

                bool hasCache = _traditionalShadowCasterTransforms.TryGetValue(e, out var prev);
                if (!hasCache || ShadowCasterPoseMeaningfullyChanged(prev, world))
                {
                    moved = true;
                    movedCount++;
                }

                _traditionalShadowCasterTransforms[e] = world;
            }

            if (_traditionalShadowCasterTransforms.Count > _shadowCasterEntitiesScratch.Count)
            {
                _traditionalShadowCasterKeyScratch.Clear();
                foreach (var key in _traditionalShadowCasterTransforms.Keys)
                {
                    if (!_shadowCasterEntitiesScratch.Contains(key))
                        _traditionalShadowCasterKeyScratch.Add(key);
                }
                for (int i = 0; i < _traditionalShadowCasterKeyScratch.Count; i++)
                    _traditionalShadowCasterTransforms.Remove(_traditionalShadowCasterKeyScratch[i]);
                if (_traditionalShadowCasterKeyScratch.Count > 0)
                {
                    moved = true;
                    movedCount += _traditionalShadowCasterKeyScratch.Count;
                }
            }

            if (moved)
                InvalidateTraditionalShadowMaps();
        }

        /// <summary>True when translation ≥2cm or rotation ~2°+ — ignores BakeToECS noise.</summary>
        private static bool ShadowCasterPoseMeaningfullyChanged(Matrix4 prev, Matrix4 world)
        {
            Vector3 t0 = prev.ExtractTranslation();
            Vector3 t1 = world.ExtractTranslation();
            if ((t1 - t0).LengthSquared > 0.02f * 0.02f)
                return true;

            var q0 = prev.ExtractRotation();
            var q1 = world.ExtractRotation();
            float dot = MathF.Abs(q0.X * q1.X + q0.Y * q1.Y + q0.Z * q1.Z + q0.W * q1.W);
            return dot < 0.9995f;
        }

        private static float GetDirectionalShadowOrthoSize(in ELight light)
        {
            float far = Math.Max(light.Range, 100f);
            return Math.Max(far * 0.5f, 50f);
        }

        private static Vector3 SnapDirectionalShadowFocus(Vector3 focus, Vector3 lightDir, Vector3 up, float orthoSize, uint shadowRes)
        {
            float texelWorldSize = (2f * orthoSize) / Math.Max(shadowRes, 1u);
            if (texelWorldSize <= 1e-6f)
                return focus;

            Vector3 right = Vector3.Normalize(Vector3.Cross(up, lightDir));
            Vector3 shadowUp = Vector3.Normalize(Vector3.Cross(lightDir, right));
            float x = Vector3.Dot(focus, right);
            float y = Vector3.Dot(focus, shadowUp);
            float z = Vector3.Dot(focus, lightDir);
            x = MathF.Round(x / texelWorldSize) * texelWorldSize;
            y = MathF.Round(y / texelWorldSize) * texelWorldSize;
            z = MathF.Round(z / texelWorldSize) * texelWorldSize;
            return right * x + shadowUp * y + lightDir * z;
        }

        /// <summary>
        /// Shift the directional shadow focus so moving shadow casters stay inside the ortho frustum.
        /// Camera-only focus leaves distant walkers outside the shadow map even when receivers are visible.
        /// </summary>
        private Vector3 ComputeDirectionalShadowFocusWithCasters(ECSRegistry registry, Vector3 lightDir, Vector3 up,
            float orthoSize, uint shadowRes)
        {
            Vector3 right = Vector3.Normalize(Vector3.Cross(up, lightDir));
            Vector3 shadowUp = Vector3.Normalize(Vector3.Cross(lightDir, right));

            float minR = float.MaxValue, maxR = float.MinValue;
            float minU = float.MaxValue, maxU = float.MinValue;

            void IncludePoint(Vector3 worldPos, float pad)
            {
                float r = Vector3.Dot(worldPos, right);
                float u = Vector3.Dot(worldPos, shadowUp);
                minR = Math.Min(minR, r - pad);
                maxR = Math.Max(maxR, r + pad);
                minU = Math.Min(minU, u - pad);
                maxU = Math.Max(maxU, u + pad);
            }

            IncludePoint(_rt.CurrentCamPos, 0f);

            EnsureShadowCasterEntityList(registry);
            for (int i = 0; i < _shadowCasterEntitiesScratch.Count; i++)
            {
                int e = _shadowCasterEntitiesScratch[i];
                ref var renderable = ref registry.Renderables[e];
                if (renderable.Mesh == null)
                    continue;

                ref var transform = ref registry.Transforms[e];
                var world = transform.WorldMatrix;
                var worldAabb = ResolveShadowCasterWorldAabb(renderable, transform);
                var localMin = renderable.Mesh.AABBMin;
                var localMax = renderable.Mesh.AABBMax;
                var extent = worldAabb.Max - worldAabb.Min;
                float pad = renderable.IsSkeletal
                    ? Math.Max(extent.Length * 0.5f, 1.5f)
                    : 0f;

                Span<Vector3> corners = stackalloc Vector3[8];
                FillDirectionalShadowAabbCorners(world, localMin, localMax, corners);
                for (int c = 0; c < corners.Length; c++)
                    IncludePoint(corners[c], 0f);

                if (renderable.IsSkeletal)
                    IncludePoint(world.ExtractTranslation(), pad);
            }

            float camR = Vector3.Dot(_rt.CurrentCamPos, right);
            float camU = Vector3.Dot(_rt.CurrentCamPos, shadowUp);
            float centerR = (minR + maxR) * 0.5f;
            float centerU = (minU + maxU) * 0.5f;
            float extentR = (maxR - minR) * 0.5f;
            float extentU = (maxU - minU) * 0.5f;

            float shiftR = centerR - camR;
            float shiftU = centerU - camU;
            if (extentR > orthoSize * 0.85f)
                shiftR = Math.Sign(shiftR) * orthoSize * 0.85f;
            else
                shiftR = Math.Clamp(shiftR, -orthoSize * 0.85f, orthoSize * 0.85f);

            if (extentU > orthoSize * 0.85f)
                shiftU = Math.Sign(shiftU) * orthoSize * 0.85f;
            else
                shiftU = Math.Clamp(shiftU, -orthoSize * 0.85f, orthoSize * 0.85f);

            Vector3 expanded = _rt.CurrentCamPos + right * shiftR + shadowUp * shiftU;
            return SnapDirectionalShadowFocus(expanded, lightDir, up, orthoSize, shadowRes);
        }

        private static void FillDirectionalShadowAabbCorners(Matrix4 world, Vector3 localMin, Vector3 localMax, Span<Vector3> corners)
        {
            int i = 0;
            for (int z = 0; z < 2; z++)
            {
                float lz = z == 0 ? localMin.Z : localMax.Z;
                for (int y = 0; y < 2; y++)
                {
                    float ly = y == 0 ? localMin.Y : localMax.Y;
                    for (int x = 0; x < 2; x++)
                    {
                        float lx = x == 0 ? localMin.X : localMax.X;
                        corners[i++] = Vector3.TransformPosition(new Vector3(lx, ly, lz), world);
                    }
                }
            }
        }

        private static int GetShadowMinLodLevel(Mesh sourceMesh)
        {
            if (sourceMesh.TriangleCount >= 500_000) return 3;
            if (sourceMesh.TriangleCount >= 100_000) return 2;
            if (sourceMesh.TriangleCount >= 25_000) return 1;
            return 0;
        }

        private Mesh ResolveShadowLodMesh(Mesh sourceMesh, Matrix4 worldMatrix, Matrix4 lightView, out int levelIndex)
        {
            // Shadows (VSM, point cubemap, 2D, and CSM) always use the source mesh.
            // Legacy distance LOD and ODO must never alter a shadow occluder.
            levelIndex = 0;
            return sourceMesh;
        }

        /// <summary>
        /// Top-down rain height is ~5 cm/texel — coarsest mesh LOD keeps roof silhouettes
        /// without paying full triangle counts into the 2K ortho pass.
        /// </summary>
        private static Mesh ResolveRainHeightMesh(Mesh sourceMesh)
        {
            var group = sourceMesh.LodGroup;
            if (group == null || group.LevelCount <= 1)
                return sourceMesh;
            Mesh? coarse = group.Levels[group.MaxLevelIndex];
            return coarse ?? sourceMesh;
        }

        private static uint ComputeActiveLightHash(ECSRegistry registry, IReadOnlyList<int> lightIndices)
        {
            unchecked
            {
                uint hash = 2166136261;
                hash = (hash ^ (uint)lightIndices.Count) * 16777619;
                for (int i = 0; i < lightIndices.Count; i++)
                {
                    int entityIdx = lightIndices[i];
                    ref var light = ref registry.Lights[entityIdx];
                    var pos = registry.Transforms[entityIdx].WorldMatrix.ExtractTranslation();
                    hash = (hash ^ (uint)entityIdx) * 16777619;
                    hash = (hash ^ (uint)light.Type.GetHashCode()) * 16777619;
                    hash = (hash ^ (uint)light.CastShadows.GetHashCode()) * 16777619;
                    hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(pos.X)) * 16777619;
                    hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(pos.Y)) * 16777619;
                    hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(pos.Z)) * 16777619;
                    hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(light.Range)) * 16777619;
                    hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(light.Intensity)) * 16777619;
                }
                return hash;
            }
        }

        private bool CanSkipClusterCompute(int frameIdx, Matrix4 view, Matrix4 vulkanProj, float near, float far, uint lightHash)
        {
            // Compare without TAA jitter — a sub-pixel camera offset does not change the cluster
            // grid, and treating it as a camera change would rebuild the clusters every frame.
            vulkanProj = Renderer.RemoveProjectionJitter(vulkanProj, Renderer.CurrentJitter);
            return (_clusterDataValidMask & (1 << frameIdx)) != 0
                && view == _lastClusterView
                && vulkanProj == _lastClusterProj
                && near == _lastClusterNear
                && far == _lastClusterFar
                && lightHash == _lastClusterLightHash;
        }

        private void CommitClusterComputeCache(int frameIdx, Matrix4 view, Matrix4 vulkanProj, float near, float far, uint lightHash)
        {
            vulkanProj = Renderer.RemoveProjectionJitter(vulkanProj, Renderer.CurrentJitter);
            if (view != _lastClusterView || vulkanProj != _lastClusterProj || near != _lastClusterNear || far != _lastClusterFar || lightHash != _lastClusterLightHash)
            {
                _clusterDataValidMask = 0;
            }
            _lastClusterView = view;
            _lastClusterProj = vulkanProj;
            _lastClusterNear = near;
            _lastClusterFar = far;
            _lastClusterLightHash = lightHash;
            _clusterDataValidMask |= (1 << frameIdx);
        }

        private bool TryReuseShadowMap(int slot, ELight light, ETransform transform, uint shadowRes)
        {
            if (!GameRenderer.EnableShadowMapCache || !_shadowMapValid[slot])
                return false;

            if (_shadowGeometryEpochAtRender[slot] != _shadowGeometryEpoch)
                return false;

            var lightPos = transform.WorldMatrix.ExtractTranslation();
            if (light.Type != _lastShadowLightType[slot])
                return false;
            if (_lastShadowLightRes[slot] != shadowRes)
                return false;
            // BakeToECS rewrites light pose every frame; tiny float noise must not bust the cache.
            if ((lightPos - _lastShadowLightPos[slot]).LengthSquared > 0.0025f * 0.0025f)
                return false;
            if (Math.Abs(_lastShadowLightRange[slot] - Math.Max(light.Range, light.Type == Light3DType.Directional ? 100f : 0.11f)) > 1e-3f)
                return false;

            if (light.Type == Light3DType.Spot || light.Type == Light3DType.Directional)
            {
                Vector3 lightDir = light.Direction.LengthSquared > 1e-6f ? Vector3.Normalize(light.Direction) : -Vector3.UnitZ;
                if (Vector3.Dot(lightDir, _lastShadowLightDir[slot]) < 0.99999f)
                    return false;
            }

            if (light.Type == Light3DType.Spot && Math.Abs(_lastShadowLightOuterAngle[slot] - light.OuterAngle) > 1e-3f)
                return false;

            if (light.Type == Light3DType.Directional)
            {
                Vector3 lightDir = light.Direction.LengthSquared > 1e-6f ? Vector3.Normalize(light.Direction) : -Vector3.UnitZ;
                Vector3 up = Math.Abs(Vector3.Dot(lightDir, Vector3.UnitY)) > 0.99f ? Vector3.UnitZ : Vector3.UnitY;
                float orthoSize = GetDirectionalShadowOrthoSize(light);
                Vector3 snappedFocus = SnapDirectionalShadowFocus(_rt.CurrentCamPos, lightDir, up, orthoSize, shadowRes);
                // Same snapped texel ⇒ same map. Exact float equality on focus was failing on
                // standing FPS micro-jitter and kept ShadowMapsSkipped at 0 in play.
                if ((snappedFocus - _lastShadowCamFocus[slot]).LengthSquared > 1e-6f)
                    return false;
            }

            return true;
        }

        /// <summary>
        /// CSM depends on the camera frustum. Reuse only when the view is effectively still —
        /// any walk/look must rebuild. Caching across motion left cascades fixed in world space
        /// while the camera moved, which reads as jittery camera movement with shadow cache on.
        /// </summary>
        private bool TryReuseDirectionalCsmView(int slot)
        {
            if (slot < 0 || slot >= _lastCsmCameraValid.Length || !_lastCsmCameraValid[slot])
                return false;

            Vector3 camPos = _rt.CurrentCamPos;
            // ~2.5 mm — standing micro-jitter only; walking must redraw every frame.
            if ((camPos - _lastCsmCamPos[slot]).LengthSquared > 0.0025f * 0.0025f)
                return false;

            // View -Z is camera forward with our row-vector convention.
            Vector3 forward = new(-_currentView.M13, -_currentView.M23, -_currentView.M33);
            Vector3 lastForward = _lastCsmCamForward[slot];
            if (forward.LengthSquared < 1e-8f || lastForward.LengthSquared < 1e-8f)
                return MatrixNearlyEqual(_currentView, _lastCsmCameraView[slot], 1e-4f);

            forward.Normalize();
            lastForward.Normalize();
            // ~0.25° — small look noise must not force a full cascade redraw.
            return Vector3.Dot(forward, lastForward) > 0.99999f;
        }

        private static bool MatrixNearlyEqual(Matrix4 a, Matrix4 b, float eps)
        {
            if (MathF.Abs(a.M11 - b.M11) > eps || MathF.Abs(a.M12 - b.M12) > eps || MathF.Abs(a.M13 - b.M13) > eps || MathF.Abs(a.M14 - b.M14) > eps)
                return false;
            if (MathF.Abs(a.M21 - b.M21) > eps || MathF.Abs(a.M22 - b.M22) > eps || MathF.Abs(a.M23 - b.M23) > eps || MathF.Abs(a.M24 - b.M24) > eps)
                return false;
            if (MathF.Abs(a.M31 - b.M31) > eps || MathF.Abs(a.M32 - b.M32) > eps || MathF.Abs(a.M33 - b.M33) > eps || MathF.Abs(a.M34 - b.M34) > eps)
                return false;
            if (MathF.Abs(a.M41 - b.M41) > eps || MathF.Abs(a.M42 - b.M42) > eps || MathF.Abs(a.M43 - b.M43) > eps || MathF.Abs(a.M44 - b.M44) > eps)
                return false;
            return true;
        }

        private void StoreShadowMapCache(int slot, ELight light, ETransform transform, uint shadowRes)
        {
            var lightPos = transform.WorldMatrix.ExtractTranslation();
            _shadowMapValid[slot] = true;
            _shadowGeometryEpochAtRender[slot] = _shadowGeometryEpoch;
            _lastShadowLightType[slot] = light.Type;
            _lastShadowLightPos[slot] = lightPos;
            _lastShadowLightRes[slot] = shadowRes;
            _lastShadowLightRange[slot] = Math.Max(light.Range, light.Type == Light3DType.Directional ? 100f : 0.11f);
            _lastShadowLightDir[slot] = light.Direction.LengthSquared > 1e-6f ? Vector3.Normalize(light.Direction) : -Vector3.UnitZ;
            _lastShadowLightOuterAngle[slot] = light.OuterAngle;
            if (light.Type == Light3DType.Directional)
            {
                Vector3 lightDir = light.Direction.LengthSquared > 1e-6f ? Vector3.Normalize(light.Direction) : -Vector3.UnitZ;
                Vector3 up = Math.Abs(Vector3.Dot(lightDir, Vector3.UnitY)) > 0.99f ? Vector3.UnitZ : Vector3.UnitY;
                float orthoSize = GetDirectionalShadowOrthoSize(light);
                _lastShadowCamFocus[slot] = SnapDirectionalShadowFocus(_rt.CurrentCamPos, lightDir, up, orthoSize, shadowRes);
                if (!_minimalToolPreview && GameRenderer.EnableDirectionalCSM)
                {
                    _lastCsmCameraView[slot] = _currentView;
                    _lastCsmCameraProj[slot] = _currentProj;
                    _lastCsmCamPos[slot] = _rt.CurrentCamPos;
                    _lastCsmCamForward[slot] = new Vector3(-_currentView.M13, -_currentView.M23, -_currentView.M33);
                    _lastCsmCameraValid[slot] = true;
                }
            }
            else
            {
                _lastShadowCamFocus[slot] = _rt.CurrentCamPos;
                if (slot < _lastCsmCameraValid.Length)
                    _lastCsmCameraValid[slot] = false;
            }
        }

        private static bool HasRegisteredMesh(Mesh? mesh, Dictionary<Mesh, uint> globalMeshToIndex)
        {
            if (mesh == null)
                return false;
            if (globalMeshToIndex.ContainsKey(mesh))
                return true;
            if (mesh.LodGroup == null)
                return false;
            foreach (var lodMesh in mesh.LodGroup.Levels)
            {
                if (globalMeshToIndex.ContainsKey(lodMesh))
                    return true;
            }
            return false;
        }

        private static bool RegistryHasSkeletalRenderables(ECSRegistry registry)
        {
            for (int i = 0; i < registry.EntityCount; i++)
            {
                if (registry.EntityActive[i]
                    && (registry.ComponentMask[i] & ECSRegistry.MaskRenderable) != 0
                    && registry.Renderables[i].IsSkeletal)
                {
                    return true;
                }
            }

            return false;
        }

        private bool TryExistingPoolStructureMatches(ECSRegistry registry)
        {
            if (_forceResolveBufferRebuild)
            {
                return false;
            }

            if (_cachedMeshletRevision != GameRenderer.MeshletStructureRevision)
                return false;
            if (ClusterLodCookWaiting())
                return false;

            if (_cachedStructureEntityIds.Length == 0 || _instanceEntityIds.Count == 0)
            {
                return false;
            }

            // Expanded slot count must match (grid size / pool size).
            if (_instanceEntityIds.Count != _cachedStructureInstanceCount)
            {
                return false;
            }

            // Unique entities only — avoid O(N) sort of duplicate grid entity ids.
            CollectUniqueInstanceEntityIds(_structureEntityScratch);
            if (_structureEntityScratch.Count != _cachedStructureEntityIds.Length)
            {
                return false;
            }

            for (int i = 0; i < _cachedStructureEntityIds.Length; i++)
            {
                int entityIdx = _structureEntityScratch[i];
                if (entityIdx != _cachedStructureEntityIds[i])
                {
                    return false;
                }

                if (!_cachedStructureRenderables.TryGetValue(entityIdx, out var cachedRenderable))
                {
                    return false;
                }

                if (!registry.EntityActive[entityIdx])
                {
                    return false;
                }

                ref var renderable = ref registry.Renderables[entityIdx];
                if (renderable.Material != cachedRenderable.mat
                    || renderable.Mesh != cachedRenderable.mesh
                    || renderable.RenderKind != cachedRenderable.renderKind)
                {
                    return false;
                }

                if (!IsRasterVisibleKind(renderable.RenderKind))
                {
                    return false;
                }
            }

            return true;
        }

        private void CollectUniqueInstanceEntityIds(List<int> dst)
        {
            dst.Clear();
            for (int i = 0; i < _instanceEntityIds.Count; i++)
            {
                int e = _instanceEntityIds[i];
                if (dst.Count == 0 || dst[dst.Count - 1] != e)
                    dst.Add(e);
            }
            // Grid expands consecutive slots of the same entity; if multiple entities interleave,
            // fall back to sort+unique.
            bool needsSort = false;
            for (int i = 1; i < dst.Count; i++)
            {
                if (dst[i] < dst[i - 1])
                {
                    needsSort = true;
                    break;
                }
            }
            if (!needsSort)
                return;

            dst.Clear();
            var seen = new HashSet<int>();
            for (int i = 0; i < _instanceEntityIds.Count; i++)
            {
                int e = _instanceEntityIds[i];
                if (seen.Add(e))
                    dst.Add(e);
            }
            dst.Sort();
        }

        private bool TrySceneStructureMatches(ECSRegistry registry, IReadOnlyList<int>? visibleEntities)
        {
            if (!TryExistingPoolStructureMatches(registry))
                return false;

            // Full-pool gather (GPU cull / CpuNoCull / StaticInstancePool) — do not treat
            // newly frustum-visible entities as a structure change.
            if (!GatherFullRasterInstancePool() && visibleEntities != null)
            {
                for (int i = 0; i < visibleEntities.Count; i++)
                {
                    int entityIdx = visibleEntities[i];
                    if (!registry.EntityActive[entityIdx])
                        continue;

                    ref var renderable = ref registry.Renderables[entityIdx];
                    if (renderable.Mesh == null)
                        continue;
                    if (IsDeferredVisExcluded(renderable))
                        continue;
                    if (!IsRasterVisibleKind(renderable.RenderKind))
                        continue;

                    if (_cachedStructureRenderables.ContainsKey(entityIdx))
                        continue;

                    if (HasRegisteredMesh(renderable.Mesh, _globalMeshToIndex))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private bool TryInstanceMeshIndicesMatch(ECSRegistry registry, Matrix4 view)
        {
            for (int i = 0; i < _instanceEntityIds.Count; i++)
            {
                if ((uint)i < (uint)_instanceDataList.Count
                    && (_instanceDataList[i].Flags & InstanceFlagMergedBatch) != 0)
                    continue;
                int entityIdx = _instanceEntityIds[i];
                ref var renderable = ref registry.Renderables[entityIdx];
                if (renderable.Mesh == null)
                    return false;

                var model = registry.Transforms[entityIdx].WorldMatrix;
                Mesh mesh = ResolveRegisteredLodMesh(renderable.Mesh, model, view, out _, out _);
                if (!_globalMeshToIndex.TryGetValue(mesh, out uint meshIdx))
                    return false;
                if (_instanceDataList[i].MeshIndex != meshIdx)
                    return false;
            }

            return true;
        }

        private bool TryApplyGpuTransformPatch(ECSRegistry registry, IReadOnlyList<int> visibleEntities, Matrix4 view)
        {
            // Require at least one prior full rebuild. Do NOT require both ping-pong slots
            // valid — a transform patch intentionally invalidates the other slot so it cannot
            // keep presenting the previous pose (moving-node current↔previous flicker).
            if (!GameRenderer.GpuDrivenInstances
                || _instanceDataList.Count == 0
                || _resolveBufferValidMask == 0)
                return false;

            if (!TrySceneStructureMatches(registry, visibleEntities))
                return false;

            if (!TryInstanceMeshIndicesMatch(registry, view))
                return false;

            UpdateResolveBuffersTransformPatch(registry, visibleEntities, view);
            RefreshActiveTriangleCount(registry, view);
            _lastLodCameraPos = GetCameraWorldPosition(view);
            _lastResolvedMaxLodIndex = LastMaxActiveLodIndex;
            return true;
        }

        private bool TrySceneCacheMatches(ECSRegistry registry, IReadOnlyList<int>? visibleEntities)
        {
            if (!TrySceneStructureMatches(registry, visibleEntities))
                return false;

            // Unique entities only (grid expands duplicate ids).
            for (int i = 0; i < _cachedStructureEntityIds.Length; i++)
            {
                int entityIdx = _cachedStructureEntityIds[i];
                if (!_cachedStructureTransforms.TryGetValue(entityIdx, out var cachedTransform)
                    || registry.Transforms[entityIdx].WorldMatrix != cachedTransform)
                {
                    return false;
                }
            }

            return true;
        }

        private void CommitSceneCache(ECSRegistry registry, IReadOnlyList<int>? visibleEntities)
        {
            _cachedStructureRenderables.Clear();
            _cachedStructureTransforms.Clear();
            _structureEntityScratch.Clear();

            if (_instanceEntityIds.Count == 0)
            {
                _cachedStructureEntityIds = Array.Empty<int>();
                _cachedStructureInstanceCount = 0;
                _forceResolveBufferRebuild = false;
                _cachedMeshletRevision = GameRenderer.MeshletStructureRevision;
                return;
            }

            _cachedStructureInstanceCount = _instanceEntityIds.Count;
            CollectUniqueInstanceEntityIds(_structureEntityScratch);
            int n = _structureEntityScratch.Count;
            if (_cachedStructureEntityIds.Length != n)
                _cachedStructureEntityIds = new int[n];
            for (int i = 0; i < n; i++)
                _cachedStructureEntityIds[i] = _structureEntityScratch[i];

            for (int i = 0; i < n; i++)
            {
                int entityIdx = _cachedStructureEntityIds[i];
                ref var renderable = ref registry.Renderables[entityIdx];
                _cachedStructureRenderables[entityIdx] = (renderable.Material, renderable.Mesh, renderable.RenderKind);
                _cachedStructureTransforms[entityIdx] = registry.Transforms[entityIdx].WorldMatrix;
            }

            _forceResolveBufferRebuild = false;
            _cachedMeshletRevision = GameRenderer.MeshletStructureRevision;
        }

        private void RefreshInstanceVertexListForView(Matrix4 view)
        {
            int n = _instanceVertexList.Count;
            CpuParallel.For(n, i =>
            {
                var inst = _instanceDataList[i];
                _instanceVertexList[i] = new InstanceVertexData
                {
                    ModelView = inst.Model * view,
                    PrevModel = inst.PrevModel,
                    InstanceID = _instanceVertexList[i].InstanceID
                };
            });
        }

        private static bool UseCpuInstanceCullPath()
        {
            // Keep regular raster meshes on the same CPU-built visible-instance path in game
            // builds and editor builds, while ODO continues to use its own CPU selection path.
            // CpuNoCull still uses this path for draw filling — but gathers the full pool
            // (see GatherFullRasterInstancePool), not SceneBVH frustum-visible entities.
            return ProjectInfo.Mode != EngineMode.Editor
                || GameRenderer.CullMode == GameRenderer.InstanceCullMode.CpuNoCull;
        }

        /// <summary>
        /// When true, resolve builds every raster instance. When false, only SceneBVH
        /// frustum-visible entities are uploaded (classic CPU cull).
        /// </summary>
        private static bool GatherFullRasterInstancePool()
        {
            if (GameRenderer.StaticInstancePool)
                return true;
            // Explicit no-cull: NC must be camera-stable (full scene), not frustum-filtered.
            if (GameRenderer.CullMode == GameRenderer.InstanceCullMode.CpuNoCull)
                return true;
            // Editor GPU cull modes need the unfiltered pool for instance / BVH compute.
            return !UseCpuInstanceCullPath();
        }

        private void UploadResolveFrameBuffers(int frameIdx)
        {
            EnsureInstancePoolGpuCapacity(frameIdx, _instanceDataList.Count);

            EnsureCulledInstanceBufferCapacity(frameIdx, _instanceVertexList.Count);

            if (UseCpuInstanceCullPath() && _instanceVertexList.Count > 0)
            {
                _editorCulledInstanceScratch.Clear();
                for (int i = 0; i < _instanceVertexList.Count; i++)
                {
                    _editorCulledInstanceScratch.Add(new CulledInstanceData
                    {
                        ModelView = _instanceDataList[i].Model,
                        InstanceID = _instanceVertexList[i].InstanceID
                    });
                }

                UpdateBuffer(ref _culledInstanceBuffers[frameIdx], _editorCulledInstanceScratch,
                    BufferUsageFlags.StorageBufferBit | BufferUsageFlags.VertexBufferBit);
            }

            UpdateBuffer(ref _instanceDataBuffers[frameIdx], _instanceDataList, BufferUsageFlags.StorageBufferBit);
            UpdateBuffer(ref _instanceVertexBuffers[frameIdx], _instanceVertexList, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.VertexBufferBit);
            UpdateBuffer(ref _materialDataBuffers[frameIdx], _resolveMaterialList, BufferUsageFlags.StorageBufferBit);
            UpdateBuffer(ref _indirectDrawBuffers[frameIdx], _indirectCmdList, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.IndirectBufferBit);
            UpdateBuffer(ref _meshBoundsBuffers[frameIdx], _meshBoundsList, BufferUsageFlags.StorageBufferBit);
            if (_meshletSphereList.Count == 0)
                _meshletSphereList.Add(Vector4.Zero); // keep binding 7 valid
            UpdateBuffer(ref _meshletSphereBuffers[frameIdx], _meshletSphereList, BufferUsageFlags.StorageBufferBit);
            UpdateBuffer(ref _noCullInstanceVertexBuffers[frameIdx], _noCullInstanceVertexList, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.VertexBufferBit);
            UpdateBuffer(ref _noCullIndirectDrawBuffers[frameIdx], _noCullIndirectCmdList, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.IndirectBufferBit);
            UploadGpuBvhBuffers(frameIdx);
        }

        private void EnsureInstancePoolGpuCapacity(int frameIdx, int requiredCount)
        {
            if (!GameRenderer.GpuDrivenInstances && requiredCount <= InstancePoolMinCapacity)
                return;

            int capacity = Math.Max(requiredCount, InstancePoolMinCapacity);
            ulong instanceBytes = Math.Max((ulong)(capacity * sizeof(InstanceData)), 16);
            ulong vertexBytes = Math.Max((ulong)(capacity * sizeof(InstanceVertexData)), 16);
            ulong culledVertexBytes = Math.Max((ulong)(capacity * sizeof(CulledInstanceData)), 16);

            // Only the slot we are uploading. Disposing the in-flight ping-pong buffer is 0xC0000409.
            EnsureBufferMinSize(ref _instanceDataBuffers[frameIdx], instanceBytes, BufferUsageFlags.StorageBufferBit, "vis.InstanceData");
            EnsureBufferMinSize(ref _instanceVertexBuffers[frameIdx], vertexBytes, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.VertexBufferBit, "vis.InstanceVertex");
            EnsureBufferMinSize(ref _noCullInstanceVertexBuffers[frameIdx], culledVertexBytes, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.VertexBufferBit, "vis.NoCullInstance");
        }

        private void EnsureBufferMinSize(ref Vivid3D.Graphics.GPUBuffer? buffer, ulong minSize, BufferUsageFlags usage, string? diagName = null)
        {
            if (buffer != null && buffer.SizeBytes >= minSize)
                return;

            buffer?.Dispose();
            buffer = CreateBuffer(minSize, usage, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, diagName);
        }

        private void UploadGpuCullIndirectCommands(int frameIdx)
        {
            if (_lastIndirectDrawCount <= 0 || _indirectDrawBuffers[frameIdx] == null || _indirectCmdList.Count == 0)
                return;

            // GPU cull uses atomicAdd on instanceCount; it must start at zero every recorded frame.
            UpdateBuffer(ref _indirectDrawBuffers[frameIdx], _indirectCmdList,
                BufferUsageFlags.StorageBufferBit | BufferUsageFlags.IndirectBufferBit);
        }

        private void UploadResolveTransformPatch(int frameIdx)
        {
            EnsureCulledInstanceBufferCapacity(frameIdx, _instanceVertexList.Count);

            if (UseCpuInstanceCullPath() && _instanceVertexList.Count > 0)
            {
                _editorCulledInstanceScratch.Clear();
                for (int i = 0; i < _instanceVertexList.Count; i++)
                {
                    _editorCulledInstanceScratch.Add(new CulledInstanceData
                    {
                        ModelView = _instanceDataList[i].Model,
                        InstanceID = _instanceVertexList[i].InstanceID
                    });
                }

                UpdateBuffer(ref _culledInstanceBuffers[frameIdx], _editorCulledInstanceScratch,
                    BufferUsageFlags.StorageBufferBit | BufferUsageFlags.VertexBufferBit);
            }

            UpdateBuffer(ref _instanceDataBuffers[frameIdx], _instanceDataList, BufferUsageFlags.StorageBufferBit);
            UpdateBuffer(ref _instanceVertexBuffers[frameIdx], _instanceVertexList, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.VertexBufferBit);
            UpdateBuffer(ref _noCullInstanceVertexBuffers[frameIdx], _noCullInstanceVertexList, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.VertexBufferBit);
            UploadGpuCullIndirectCommands(frameIdx);
            if (UseGpuBvhCullPath())
            {
                // Transforms only — bottom-up refit when topology (mesh set) is stable.
                UpdateGpuBvhFromInstancePool();
                UploadGpuBvhBuffers(frameIdx);
            }
        }

        private bool TryResolveVertexAddresses(ERenderable renderable, Mesh mesh, out ulong vertexAddr, out ulong prevVertexAddr)
        {
            vertexAddr = 0;
            prevVertexAddr = 0;

            if (renderable.IsSkeletal && renderable.SkeletalComp != null
                && _rt.TryGetCachedSkeletalInstance(renderable.SkeletalComp, out var skInst) && skInst != null)
            {
                // Frozen bind-pose debug: draw the already-skinned rest SSBO (no ping-pong predict).
                if (GameRenderer.DebugBindPoseNoSkinning && skInst.FrozenBindPoseSkinValid)
                {
                    vertexAddr = skInst.CurrentBuffer.GetDeviceAddress();
                    prevVertexAddr = vertexAddr;
                    return true;
                }

                // Skinning increments CurrentBufferIndex then writes CurrentBuffer. When resolve
                // buffers are built before the graphics-CB skinning pass, point at the buffer that
                // will receive this frame's skinned vertices.
                int writeIdx = (skInst.CurrentBufferIndex + 1) % 2;
                vertexAddr = skInst.SkinnedVertexBuffers[writeIdx].GetDeviceAddress();
                prevVertexAddr = skInst.SkinnedVertexBuffers[skInst.CurrentBufferIndex].GetDeviceAddress();
                return true;
            }

            // CPU/GClass-deformed meshes: host-visible Upsert VB (no per-frame atlas GPU copy).
            if (mesh.DynamicVertexStream && _rt.TryGetCachedMesh(mesh, out var dynRes) && dynRes.VertexBuffer != null)
            {
                vertexAddr = dynRes.VertexBuffer.GetDeviceAddress();
                prevVertexAddr = vertexAddr;
                return true;
            }

            if (TryGetGlobalMeshEntry(mesh, out uint meshIdx, out var meshData, out _))
            {
                vertexAddr = _globalVertexBuffer!.DeviceAddress + (ulong)meshData.VertexOffset * (ulong)sizeof(RTVertex);
                prevVertexAddr = vertexAddr;
                return true;
            }

            if (_rt.TryGetCachedMesh(mesh, out var res))
            {
                vertexAddr = res.VertexBuffer.GetDeviceAddress();
                prevVertexAddr = vertexAddr;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Resolves index/vertex buffers for shadow and rain-height draws. Skeletal meshes
        /// use the same global index atlas as the visibility pass plus the post-skinning SSBO.
        /// </summary>
        private bool TryResolveShadowDrawBuffers(
            in ERenderable renderable,
            Mesh drawMesh,
            out ulong vertexAddress,
            out uint indexCount,
            out uint firstIndex,
            out Vivid3D.Graphics.GPUBuffer indexBuffer,
            out ulong indexBufferOffset)
        {
            vertexAddress = 0;
            indexCount = 0;
            firstIndex = 0;
            indexBuffer = null!;
            indexBufferOffset = 0;

            if (renderable.IsSkeletal && renderable.SkeletalComp != null)
            {
                if (!_rt.TryGetCachedSkeletalInstance(renderable.SkeletalComp, out var skInst) || skInst == null)
                    return false;

                // Same SSBO the vis pass draws — last GPU skin, not the bind-pose source mesh.
                vertexAddress = skInst.CurrentBuffer.GetDeviceAddress();

                // Indices must be the same 0-based atlas slice vis uses. The per-mesh index
                // buffer is only for BLAS; pairing it with the skinned SSBO can fetch the
                // wrong triangles (pelvis blob + colored speckles).
                var skMesh = renderable.SkeletalComp.Mesh ?? drawMesh;
                if (TryGetGlobalMeshEntry(skMesh, out _, out var meshData, out indexCount))
                {
                    firstIndex = meshData.IndexOffset;
                    indexBuffer = _globalIndexBuffer!;
                    indexBufferOffset = 0;
                    return true;
                }

                if (_rt.TryGetCachedMesh(skMesh, out var skRes) && skRes.IndexCount > 0)
                {
                    indexCount = skRes.IndexCount;
                    firstIndex = 0;
                    indexBuffer = HalBuffer(skRes.IndexBuffer, Vivid3D.Graphics.GPUBufferUsage.Index);
                    indexBufferOffset = 0;
                    return true;
                }

                return false;
            }

            if (TryGetGlobalMeshEntry(drawMesh, out uint staticMeshIdx, out var staticMeshData, out indexCount))
            {
                vertexAddress = _globalVertexBuffer!.DeviceAddress + (ulong)staticMeshData.VertexOffset * (ulong)sizeof(RTVertex);
                firstIndex = staticMeshData.IndexOffset;
                indexBuffer = _globalIndexBuffer!;
                indexBufferOffset = 0;
                return true;
            }

            if (_rt.TryGetCachedMesh(drawMesh, out var res))
            {
                vertexAddress = res.VertexBuffer.GetDeviceAddress();
                indexCount = res.IndexCount;
                firstIndex = 0;
                indexBuffer = HalBuffer(res.IndexBuffer, Vivid3D.Graphics.GPUBufferUsage.Index);
                indexBufferOffset = 0;
                return true;
            }

            return false;
        }

        private int PatchInstancePoolTransforms(ECSRegistry registry, Matrix4 view)
        {
            int patched = 0;
            int culledCount = _instanceVertexList.Count;
            int instanceCount = _instanceEntityIds.Count;
            int noCullCount = _noCullInstanceVertexList.Count;

            // Classic pool + no-cull slots are independent writes — schedule as a small DAG
            // when MT Render is on (Unity-style CombineDependencies).
            void PatchClassic(int i)
            {
                var merged = _instanceDataList[i];
                if ((merged.Flags & InstanceFlagMergedBatch) != 0)
                {
                    if (i < culledCount)
                    {
                        _instanceVertexList[i] = new InstanceVertexData
                        {
                            ModelView = merged.Model * view,
                            PrevModel = merged.PrevModel,
                            InstanceID = _instanceVertexList[i].InstanceID
                        };
                    }
                    return;
                }

                int entityIdx = _instanceEntityIds[i];
                ref var renderable = ref registry.Renderables[entityIdx];
                int gpuCount = Math.Max(1, renderable.GpuInstanceGridCount);
                float gpuSpacing = renderable.GpuInstanceSpacing > 1e-4f ? renderable.GpuInstanceSpacing : 2.5f;
                int gi = (uint)i < (uint)_instanceGridIndices.Count ? _instanceGridIndices[i] : 0;
                var baseModel = registry.Transforms[entityIdx].WorldMatrix;
                var basePrev = registry.Transforms[entityIdx].PrevMatrix;
                var model = gpuCount == 1
                    ? baseModel
                    : GpuInstanceGrid.WorldMatrix(baseModel, gi, gpuCount, gpuSpacing);
                var prevModel = gpuCount == 1
                    ? basePrev
                    : GpuInstanceGrid.WorldMatrix(basePrev, gi, gpuCount, gpuSpacing);
                // Grid offsets are pure translation — same normal matrix as base.
                var normalMatrix = baseModel;
                normalMatrix.Invert();
                normalMatrix.Transpose();

                Mesh mesh = ResolveRegisteredLodMesh(renderable.Mesh!, model, view, out _, out _);

                if (!TryResolveVertexAddresses(renderable, mesh, out ulong vertexAddr, out ulong prevVertexAddr))
                    return;

                var inst = _instanceDataList[i];
                if (inst.Model != model)
                {
                    if (IsBvhStaticInstance(inst.Flags))
                        System.Threading.Interlocked.Exchange(ref _bvhStaticMatricesDirty, 1);
                    else
                        System.Threading.Interlocked.Exchange(ref _bvhDynMatricesDirty, 1);
                }
                inst.Model = model;
                inst.NormalMatrix = normalMatrix;
                inst.PrevModel = prevModel;
                inst.VertexAddress = vertexAddr;
                inst.PrevVertexAddress = prevVertexAddr;
                _instanceDataList[i] = inst;
                if ((uint)i < (uint)_instanceWorldCullAabb.Count)
                    _instanceWorldCullAabb[i] = ResolveInstanceWorldCullAabb(renderable, model);
                Interlocked.Increment(ref patched);

                if (i < culledCount)
                {
                    _instanceVertexList[i] = new InstanceVertexData
                    {
                        ModelView = model * view,
                        PrevModel = prevModel,
                        InstanceID = _instanceVertexList[i].InstanceID
                    };
                }
            }

            void PatchNoCull(int j)
            {
                uint globalInstIdx = _noCullInstanceVertexList[j].InstanceID & 0xFFFFFu;
                if (globalInstIdx >= (uint)instanceCount)
                    return;

                int entityIdx = _instanceEntityIds[(int)globalInstIdx];
                var model = registry.Transforms[entityIdx].WorldMatrix;
                _noCullInstanceVertexList[j] = new CulledInstanceData
                {
                    ModelView = model,
                    InstanceID = _noCullInstanceVertexList[j].InstanceID
                };
            }

            if (EngineSettings.RenderJobsEnabled
                && instanceCount >= CpuParallel.MinCount
                && noCullCount >= CpuParallel.MinCount
                && !CpuParallel.IsNested)
            {
                var classic = EngineJobSystem.ScheduleParallelFor(instanceCount, PatchClassic);
                var noCull = EngineJobSystem.ScheduleParallelFor(noCullCount, PatchNoCull);
                EngineJobSystem.CombineDependencies(classic, noCull).Complete();
            }
            else
            {
                CpuParallel.For(instanceCount, PatchClassic);
                CpuParallel.For(noCullCount, PatchNoCull);
            }

            return patched;
        }

        /// <summary>
        /// After GPU skinning increments the ping-pong index, refresh instance-pool vertex
        /// addresses so visibility + resolve read the buffer that was just written.
        /// </summary>
        private int RefreshSkeletalInstanceVertexAddresses(ECSRegistry registry)
        {
            long t0 = Vivid3D.Core.SkeletalSkinningProfiler.Begin();
            int patched = 0;
            int n = _instanceEntityIds.Count;
            CpuParallel.For(n, i =>
            {
                int entityIdx = _instanceEntityIds[i];
                ref var renderable = ref registry.Renderables[entityIdx];
                if (!renderable.IsSkeletal || renderable.SkeletalComp == null)
                    return;
                if (!_rt.TryGetCachedSkeletalInstance(renderable.SkeletalComp, out var skInst) || skInst == null)
                    return;

                var inst = _instanceDataList[i];
                inst.VertexAddress = skInst.CurrentBuffer.GetDeviceAddress();
                inst.PrevVertexAddress = skInst.PrevBuffer.GetDeviceAddress();
                _instanceDataList[i] = inst;
                Interlocked.Increment(ref patched);
            });

            Vivid3D.Core.SkeletalSkinningProfiler.End(
                Vivid3D.Core.SkeletalSkinningProfiler.Bucket.RefreshSkinnedAddresses, t0);
            return patched;
        }

        private void UpdateResolveBuffersTransformPatch(ECSRegistry registry, IReadOnlyList<int> visibleEntities, Matrix4 view)
        {
            int patched = PatchInstancePoolTransforms(registry, view);
            _lastResolveRebuildMode = "transform-patch";

            if (_meshDataDirty || _meshDataBuffer == null)
            {
                UpdateBuffer(ref _meshDataBuffer, _globalMeshData, BufferUsageFlags.StorageBufferBit);
                _meshDataDirty = false;
            }

            // Invalidate the other ping-pong slot so idle frames must refresh it from the
            // CPU instance list. Leaving it valid kept the previous pose and the viewport
            // flip-flopped current↔previous on the moving node every other present.
            UploadResolveTransformPatchesForRecording(invalidateOtherSlot: true);

            CommitSceneCache(registry, visibleEntities);
            _lastResolveView = view;
        }

        private void UploadResolveBuffersAfterFullRebuild()
        {
            int otherSlot = (_frameIndex + 1) & 1;
            WaitForFrameGpuComplete(otherSlot);

            if (_meshDataDirty || _meshDataBuffer == null)
            {
                UpdateBuffer(ref _meshDataBuffer, _globalMeshData, BufferUsageFlags.StorageBufferBit);
                _meshDataDirty = false;
            }

            for (int frameIdx = 0; frameIdx < 2; frameIdx++)
            {
                UploadResolveFrameBuffers(frameIdx);
                UpdateResolveDescriptorSet(frameIdx);
                UpdateCullDescriptorSet(frameIdx);
            }

            _resolveBufferValidMask = ResolveBufferBothFramesValid;
        }

        private void FillMissingResolveBufferSlots(Matrix4 view, int frameIdx)
        {
            if (view != _lastResolveView)
                RefreshInstanceVertexListForView(view);

            if (_meshDataDirty || _meshDataBuffer == null)
            {
                UpdateBuffer(ref _meshDataBuffer, _globalMeshData, BufferUsageFlags.StorageBufferBit);
                _meshDataDirty = false;
            }

            if ((_resolveBufferValidMask & (1 << frameIdx)) == 0)
            {
                // Slot was invalidated by a transform patch on the sibling frame. CPU lists
                // already hold the latest poses — push transforms only (fence for this slot
                // was waited at RenderECS entry).
                UploadResolveTransformPatch(frameIdx);
                UpdateResolveDescriptorSet(frameIdx);
                UpdateCullDescriptorSet(frameIdx);
                _resolveBufferValidMask |= 1 << frameIdx;
            }
        }

        private void UploadResolveTransformPatchesForRecording(bool invalidateOtherSlot = false)
        {
            // This slot's fence was waited at the start of RenderECS. The other slot is
            // still in flight — writing it here stalled the CPU for the whole previous
            // frame whenever the camera moved or rotated.
            UploadResolveTransformPatch(_frameIndex);
            _resolveBufferValidMask |= 1 << _frameIndex;
            if (invalidateOtherSlot)
                _resolveBufferValidMask &= ~(1 << ((_frameIndex + 1) & 1));
        }

        private void UpdateResolveBuffersViewOnly(Matrix4 view)
        {
            RefreshInstanceVertexListForView(view);

            if (_meshDataDirty || _meshDataBuffer == null)
            {
                UpdateBuffer(ref _meshDataBuffer, _globalMeshData, BufferUsageFlags.StorageBufferBit);
                _meshDataDirty = false;
            }

            // View-only: keep the other slot valid (world Model unchanged; GPU cull uses
            // push-constant view). Invalidating here reintroduced the camera-move FPS cliff.
            UploadResolveTransformPatchesForRecording(invalidateOtherSlot: false);
            _lastResolveView = view;
        }

        private void UpdateStaticRasterDescriptors(int frameIdx)
        {
            // Catch env-type / EnvironmentMap swaps that landed after the last Invalidate.
            EnsureSkyboxDescriptorsMatchEnvironment(frameIdx);

            if (_rasterDescriptorDirty[frameIdx].HasFlag(RasterDescriptorDirty.Bloom))
            {
                // Bloom blur StorageImage writes crash vkUpdateDescriptorSets if sets/views are invalid.
                // Only clear dirty when update succeeds or bloom is permanently unavailable.
                if (TryUpdateBloomBlurDescriptorSets(frameIdx))
                    _rasterDescriptorDirty[frameIdx] &= ~RasterDescriptorDirty.Bloom;
            }

            if (_rasterDescriptorDirty[frameIdx].HasFlag(RasterDescriptorDirty.ClusteredG))
            {
                UpdateClusteredGDescriptors(frameIdx);
                _rasterDescriptorDirty[frameIdx] &= ~RasterDescriptorDirty.ClusteredG;
            }

            if (_rasterDescriptorDirty[frameIdx].HasFlag(RasterDescriptorDirty.Skybox))
            {
                UpdateSkyboxDescriptors(frameIdx);
                _rasterDescriptorDirty[frameIdx] &= ~RasterDescriptorDirty.Skybox;
            }

            if (_rasterDescriptorDirty[frameIdx].HasFlag(RasterDescriptorDirty.VRS))
            {
                UpdateVRSDescriptorSet(frameIdx);
                _rasterDescriptorDirty[frameIdx] &= ~RasterDescriptorDirty.VRS;
            }
        }

        private CachedUserMaterialProps GetUserMaterialProps(UserMaterial userMat)
        {
            if (!_userMaterialPropsCache.TryGetValue(userMat, out var props))
            {
                props = BuildUserMaterialProps(userMat);
                _userMaterialPropsCache[userMat] = props;
            }

            return props;
        }

        private CachedUserMaterialProps BuildUserMaterialProps(UserMaterial userMat)
        {
            OpenTK.Mathematics.Vector4 albedoColor = OpenTK.Mathematics.Vector4.One;
            OpenTK.Mathematics.Vector3 emissiveColor = OpenTK.Mathematics.Vector3.Zero;
            float metallic = 0.0f;
            float roughness = 0.5f;
            float ao = 1.0f;

            var type = userMat.GetType();
            var albedoProp = type.GetProperty("AlbedoColor") ?? type.GetProperty("uAlbedoColor");
            if (albedoProp != null)
                albedoColor = (OpenTK.Mathematics.Vector4)(albedoProp.GetValue(userMat) ?? OpenTK.Mathematics.Vector4.One);

            var metallicProp = type.GetProperty("Metallic") ?? type.GetProperty("uMetallic");
            if (metallicProp != null)
                metallic = Convert.ToSingle(metallicProp.GetValue(userMat) ?? 0.0f);

            var roughnessProp = type.GetProperty("Roughness") ?? type.GetProperty("uRoughness");
            if (roughnessProp != null)
                roughness = Convert.ToSingle(roughnessProp.GetValue(userMat) ?? 0.5f);

            var aoProp = type.GetProperty("AO") ?? type.GetProperty("uAO");
            if (aoProp != null)
                ao = Convert.ToSingle(aoProp.GetValue(userMat) ?? 1.0f);

            int albedoMapIdx = -1;
            if (userMat.Textures.TryGetValue("AlbedoMap", out var texVal) && texVal != null)
            {
                albedoMapIdx = _rt.GetOrImportTexture(texVal);
            }
            else if (userMat.Textures.TryGetValue("uAlbedoMap", out texVal) && texVal != null)
            {
                albedoMapIdx = _rt.GetOrImportTexture(texVal);
            }
            else
            {
                foreach (var kvp in userMat.Textures)
                {
                    if (kvp.Value != null && (kvp.Key.Contains("Albedo") || kvp.Key.Contains("Diffuse") || kvp.Key.Contains("tex") || kvp.Key.Contains("Tex")))
                    {
                        albedoMapIdx = _rt.GetOrImportTexture(kvp.Value);
                        break;
                    }
                }

                if (albedoMapIdx == -1 && userMat.Textures.Count > 0)
                {
                    foreach (var kvp in userMat.Textures)
                    {
                        if (kvp.Value != null)
                        {
                            albedoMapIdx = _rt.GetOrImportTexture(kvp.Value);
                            break;
                        }
                    }
                }
            }

            return new CachedUserMaterialProps
            {
                AlbedoColor = albedoColor,
                EmissiveColor = emissiveColor,
                Metallic = metallic,
                Roughness = roughness,
                AO = ao,
                AlbedoMapIdx = albedoMapIdx
            };
        }

        private void GatherRasterInstanceEntities(ECSRegistry registry, IReadOnlyList<int>? visibleEntities, List<int> outEntities)
        {
            outEntities.Clear();
            // Full pool for GPU cull and CpuNoCull. Feeding SceneBVH VisibleEntities here made
            // Cpu No Cull's NC: track the camera, and left GPU cull with Culled:0 / Hi-Z-only rejects.
            if (GatherFullRasterInstancePool())
            {
                for (int i = 0; i < registry.EntityCount; i++)
                {
                    if (!registry.EntityActive[i])
                        continue;
                    if ((registry.ComponentMask[i] & ECSRegistry.MaskRenderable) == 0)
                        continue;

                    ref var renderable = ref registry.Renderables[i];
                    if (renderable.Mesh == null)
                        continue;
                    if (IsDeferredVisExcluded(renderable))
                        continue;

                    // Full-RT (Raytraced) is excluded when the RT pass runs — no underlay.
                    if (!IsRasterVisibleKind(renderable.RenderKind))
                        continue;

                    outEntities.Add(i);
                }

                _entityMeshSortRegistry = registry;
                _entityMeshSortComparison ??= (a, b) =>
                {
                    var reg = _entityMeshSortRegistry!;
                    var meshA = reg.Renderables[a].Mesh;
                    var meshB = reg.Renderables[b].Mesh;
                    if (meshA == meshB) return 0;
                    if (meshA == null) return -1;
                    if (meshB == null) return 1;
                    return meshA.MeshId.CompareTo(meshB.MeshId);
                };
                outEntities.Sort(_entityMeshSortComparison);
            }
            else if (visibleEntities != null)
            {
                for (int i = 0; i < visibleEntities.Count; i++)
                {
                    int entityIdx = visibleEntities[i];
                    if (!registry.EntityActive[entityIdx])
                        continue;
                    if ((registry.ComponentMask[entityIdx] & ECSRegistry.MaskRenderable) == 0)
                        continue;
                    if (!IsRasterVisibleKind(registry.Renderables[entityIdx].RenderKind))
                        continue;
                    if (IsDeferredVisExcluded(registry.Renderables[entityIdx]))
                        continue;
                    outEntities.Add(entityIdx);
                }
            }
        }

        private void RebuildIndirectCommandsFromInstancePool()
        {
            int regularInstanceCount = _instanceVertexList.Count;

            _clusterLodDrawsInIndirect = false;
            _indirectCmdList.Clear();
            _meshBoundsList.Clear();
            _meshletSphereList.Clear();

            Mesh? grpMesh = null;
            int grpStart = 0;
            for (int j = 0; j <= regularInstanceCount; j++)
            {
                Mesh? curMesh = null;
                if (j < regularInstanceCount)
                {
                    uint midx = _instanceDataList[j].MeshIndex;
                    curMesh = _globalMeshes.Count > (int)midx ? _globalMeshes[(int)midx] : null;
                }

                if (curMesh != grpMesh || j == regularInstanceCount)
                {
                    if (grpMesh != null && j > grpStart)
                    {
                        uint drawIdx = (uint)_indirectCmdList.Count;
                        uint meshIdx = _globalMeshToIndex[grpMesh];
                        var meshData = _globalMeshData[(int)meshIdx];

                        uint indexCount = _globalMeshIndexCounts[(int)meshIdx];
                        if (MeshDrawsAsClusterLod(grpMesh, install: true))
                        {
                            indexCount = 0;
                            _clusterLodDrawsInIndirect = true;
                        }
                        _indirectCmdList.Add(new DrawIndexedIndirectCommand
                        {
                            IndexCount = indexCount,
                            InstanceCount = UseCpuInstanceCullPath() ? (uint)(j - grpStart) : 0,
                            FirstIndex = meshData.IndexOffset,
                            VertexOffset = 0,
                            FirstInstance = (uint)grpStart
                        });

                        // Local-space AABB for instance_cull.comp (× Model). Skeletal uses
                        // posed/bone world AABB pulled back into model space — bind LocalAABB
                        // alone often crumples to the feet and culls the whole character.
                        for (int k = grpStart; k < j; k++)
                        {
                            uint id = (drawIdx << 20) | ((uint)k & 0xFFFFF);
                            var vtx = _instanceVertexList[k];
                            vtx.InstanceID = id;
                            _instanceVertexList[k] = vtx;

                            Vector3 min = grpMesh.LocalAABB.Min;
                            Vector3 max = grpMesh.LocalAABB.Max;
                            if ((uint)k < (uint)_instanceWorldCullAabb.Count
                                && MeshPickUtility.TryInvertWorld(_instanceDataList[k].Model, out Matrix4 invModel))
                            {
                                BoundingBox localCull = _instanceWorldCullAabb[k].Transform(invModel);
                                Vector3 ext = localCull.Max - localCull.Min;
                                if (ext.LengthSquared > (max - min).LengthSquared * 1.01f
                                    || ext.LengthSquared > 0.35f * 0.35f)
                                {
                                    min = localCull.Min;
                                    max = localCull.Max;
                                }
                            }

                            _meshBoundsList.Add(new MeshGroupBounds
                            {
                                AabbMin = new Vector4(min.X, min.Y, min.Z, 0f),
                                AabbMax = new Vector4(max.X, max.Y, max.Z, 0f),
                                GroupIndex = drawIdx,
                                MeshletCount = 0,
                                MeshletOffset = 0,
                                Pad = 0
                            });
                        }
                    }

                    grpMesh = curMesh;
                    grpStart = j;
                }
            }

            _lastIndirectDrawCount = _indirectCmdList.Count;

            _noCullIndirectCmdList.Clear();
            int noCullCount = _noCullInstanceVertexList.Count;
            if (noCullCount > 0)
            {
                Mesh? noCullGrpMesh = null;
                int noCullGrpStart = 0;
                for (int j = 0; j <= noCullCount; j++)
                {
                    Mesh? curMesh = null;
                    if (j < noCullCount)
                    {
                        int dataIdx = regularInstanceCount + j;
                        if (dataIdx >= _instanceDataList.Count)
                            break;

                        uint midx = _instanceDataList[dataIdx].MeshIndex;
                        curMesh = _globalMeshes.Count > (int)midx ? _globalMeshes[(int)midx] : null;
                    }

                    if (curMesh != noCullGrpMesh || j == noCullCount)
                    {
                        if (noCullGrpMesh != null && j > noCullGrpStart)
                        {
                            uint drawIdx = (uint)_noCullIndirectCmdList.Count;
                            for (int k = noCullGrpStart; k < j; k++)
                            {
                                int dataIdx = regularInstanceCount + k;
                                uint globalInstIdx = (uint)dataIdx;
                                uint id = (drawIdx << 20) | (globalInstIdx & 0xFFFFF);
                                var vtx = _noCullInstanceVertexList[k];
                                vtx.InstanceID = id;
                                _noCullInstanceVertexList[k] = vtx;
                            }

                            uint meshIdx = _globalMeshToIndex[noCullGrpMesh];
                            var meshData = _globalMeshData[(int)meshIdx];
                            _noCullIndirectCmdList.Add(new DrawIndexedIndirectCommand
                            {
                                IndexCount = _globalMeshIndexCounts[(int)meshIdx],
                                InstanceCount = (uint)(j - noCullGrpStart),
                                FirstIndex = meshData.IndexOffset,
                                VertexOffset = 0,
                                FirstInstance = (uint)noCullGrpStart
                            });
                        }

                        noCullGrpMesh = curMesh;
                        noCullGrpStart = j;
                    }
                }
            }

            _lastNoCullDrawCount = _noCullIndirectCmdList.Count;
        }

        private void UpdateResolveBuffers(ECSRegistry registry, System.Collections.Generic.IReadOnlyList<int> visibleEntities, Matrix4 view, int frameIdx)
        {
            long tResolve = Vivid3D.Core.SkeletalSkinningProfiler.Begin();
            bool anySkeletal = false;
            for (int si = 0; si < registry.EntityCount; si++)
            {
                if (registry.EntityActive[si]
                    && (registry.ComponentMask[si] & ECSRegistry.MaskRenderable) != 0
                    && registry.Renderables[si].IsSkeletal)
                {
                    anySkeletal = true;
                    break;
                }
            }

            bool sceneUnchanged = TrySceneCacheMatches(registry, visibleEntities);
            bool structureUnchanged = sceneUnchanged || TrySceneStructureMatches(registry, visibleEntities);
            if (SyncStaticMergeGroups(registry))
            {
                sceneUnchanged = false;
                structureUnchanged = false;
            }
            bool odoOrPoolStale = InstancePoolOrOdoStaleForRenderKinds(registry);
            if (odoOrPoolStale)
            {
                sceneUnchanged = false;
                structureUnchanged = false;
            }

            // ODO-eligible entities bypass the classic instance pool entirely, so
            // TrySceneCacheMatches (which only tracks the classic pool) is blind to their
            // transforms changing. Patch them here unconditionally — it's O(candidates) and
            // cheap — instead of forcing a full classic-pool rebuild just to keep ODO fresh.
            // When MT Render is on, schedule ODO patch as a job so it overlaps classic-pool
            // transform patch / GPU slot wait (DAG join before upload or ClearOdoCandidates).
            EngineJobSystem.JobHandle odoPatchJob = default;
            bool odoPatchPending = false;
            if (GameRenderer.OdoRuntimeEnabled && HasOdoCandidates && !odoOrPoolStale)
            {
                int odoCount = _odoCandidateList.Count;
                if (EngineSettings.RenderJobsEnabled
                    && odoCount >= CpuParallel.MinCount
                    && !CpuParallel.IsNested)
                {
                    ECSRegistry odoReg = registry;
                    odoPatchJob = EngineJobSystem.ScheduleParallelFor(
                        odoCount, i => PatchOdoCandidateAt(odoReg, i));
                    odoPatchPending = true;
                }
                else
                {
                    PatchOdoCandidateTransforms(registry);
                }
            }

            void CompleteOdoPatch()
            {
                if (!odoPatchPending)
                    return;
                odoPatchJob.Complete();
                odoPatchPending = false;
            }

            try
            {
            Vector3 lodCameraPos = GetCameraWorldPosition(view);
            bool cameraMovedForLod = GameRenderer.MeshLodEnabled
                && (lodCameraPos - _lastLodCameraPos).LengthSquared > 1e-4f;

            if (sceneUnchanged && view == _lastResolveView && !cameraMovedForLod && _resolveBufferValidMask == ResolveBufferBothFramesValid)
            {
                // Skeletal SSBO ping-pong: skin pass refreshes VertexAddress after dispatch
                // (RefreshSkeletalInstanceVertexAddresses + UploadResolveTransformPatches).
                // Do NOT full transform-patch here — that invalidated the other slot every
                // frame and cliffs FPS with lights off (~400→140 for a few chars).
                if (RegistryHasSkeletalRenderables(registry))
                {
                    _lastResolveRebuildMode = "skeletal-addr";
                    return;
                }

                if (GameRenderer.MeshLodEnabled)
                {
                    _lastResolveRebuildMode = "skipped";
                    RefreshActiveTriangleCount(registry, view);
                    if (LastMaxActiveLodIndex == _lastResolvedMaxLodIndex)
                    {
                        return;
                    }

                    _lastResolveRebuildMode = "lod-change-full";
                }
                else
                {
                    _lastResolveRebuildMode = "skipped-no-lod";
                    return;
                }
            }

            // Camera move/rotate with an unchanged scene: GPU cull + vis use world Model and
            // view push constants. Re-patching every instance was the 350→120 FPS cliff with
            // lights off — do not touch the instance pool.
            if (sceneUnchanged && view != _lastResolveView)
            {
                if (!UseCpuInstanceCullPath())
                {
                    _lastResolveRebuildMode = "view-skip";
                    _lastResolveView = view;
                    return;
                }

                if ((_resolveBufferValidMask & (1 << frameIdx)) != 0
                    || _resolveBufferValidMask == ResolveBufferBothFramesValid)
                {
                    _lastResolveRebuildMode = "view-only";
                    UpdateResolveBuffersViewOnly(view);
                    _lastResolveView = view;
                    return;
                }
            }

            if (structureUnchanged)
            {
                if (TryApplyGpuTransformPatch(registry, visibleEntities, view))
                    return;
            }

            if (sceneUnchanged && _resolveBufferValidMask != ResolveBufferBothFramesValid && _instanceDataList.Count > 0)
            {
                _lastResolveRebuildMode = "slot-fill";
                FillMissingResolveBufferSlots(view, frameIdx);
                _lastResolveView = view;
                return;
            }

            if (_lastResolveRebuildMode is not "lod-change-full")
                _lastResolveRebuildMode = "full";
            _rasterDescriptorDirty[0] |= RasterDescriptorDirty.Bloom | RasterDescriptorDirty.ClusteredG;
            _rasterDescriptorDirty[1] |= RasterDescriptorDirty.Bloom | RasterDescriptorDirty.ClusteredG;
            bool shadowGeometryChanged = _meshDataDirty
                || !TrySceneStructureMatches(registry, visibleEntities)
                || _lastResolveRebuildMode == "lod-change-full";
            if (shadowGeometryChanged)
                InvalidateShadowGeometry();
            _clusterDataValidMask = 0;
            ClearResolveInstancePool();
            CompleteOdoPatch();
            ClearOdoCandidates();

            GatherRasterInstanceEntities(registry, visibleEntities, _allRasterEntitiesScratch);
            if (_allRasterEntitiesScratch.Count == 0)
            {
                UploadOdoClusterData();
                UploadOdoFrameBuffers(frameIdx);
                FinalizeOdoSkipSummary();
                UploadResolveBuffersAfterFullRebuild();
                CommitSceneCache(registry, visibleEntities);
                _lastResolveView = view;
                _lastLodCameraPos = GetCameraWorldPosition(view);
                _lastResolvedMaxLodIndex = 0;
                return;
            }

            Mesh? lastMesh = null;
            Material? lastMat = null;
            uint lastMatIdx = 0;

            _sortedRenderablesScratch.Clear();
            foreach (var idx in _allRasterEntitiesScratch)
            {
                if (registry.EntityActive[idx] && (registry.ComponentMask[idx] & ECSRegistry.MaskRenderable) != 0)
                {
                    var r = registry.Renderables[idx];
                    if (r.Mesh != null)
                    {
                        bool noCull =
                            (r.Material is MaterialPBR pbrCheck && pbrCheck.DisableCulling)
                            || (r.Material is UserMaterial umCheck && !umCheck.CullBackface);
                        _sortedRenderablesScratch.Add((idx, r, noCull));
                    }
                }
            }

            // Sort: culled first, no-cull last (keeps grouping coherent within each set)
            _sortedRenderablesScratch.Sort(s_noCullSort);

            Mesh? groupMesh = null;
            SkeletalMeshComponent? groupSkel = null;
            int currentDrawIdx = -1;
            bool lastWasNoCull = false;
            long odoCandidateTicks = 0;

            // No-cull tracking
            _noCullInstanceVertexList.Clear();
            _noCullIndirectCmdList.Clear();
            Mesh? noCullGroupMesh = null;
            int noCullGrpStart = 0;
            int noCullInstCount = 0;

            AppendStaticMergeGroupInstances(registry, view);

            foreach (var (entityIdx, renderable, isNoCull) in _sortedRenderablesScratch)
            {
                if (IsStaticallyMergedEntity(entityIdx))
                    continue;
                if (renderable.Material is MaterialTerrain)
                    continue;

                Mesh sourceMesh = renderable.Mesh!;
                var model = registry.Transforms[entityIdx].WorldMatrix;
                Mesh mesh = ResolveRegisteredLodMesh(sourceMesh, model, view, out int activeLodIndex, out int requestedLevel);
                _activeLodLevelScratch.Add(activeLodIndex);
                LogRuntimeLodIfNeeded(sourceMesh, entityIdx, model, view, mesh, requestedLevel, activeLodIndex, _lastResolveRebuildMode);
                if (sourceMesh.LodGroup != null)
                    LastSceneMaxLodLevels = Math.Max(LastSceneMaxLodLevels, sourceMesh.LodGroup.LevelCount);

                // Register Material (shared between both paths)
                uint matIdx = 0;
                Material? mat = renderable.Material;
                if (mat == lastMat) matIdx = lastMatIdx;
                else if (mat is MaterialPBR pbr)
                {
                    if (!SceneHasEmissive && MaterialHasEmissive(pbr))
                        SceneHasEmissive = true;

                    if (!_materialToIndex.TryGetValue(pbr, out matIdx))
                    {
                        int pbrFlags = 0;
                        if (pbr.LightmapMap != null) pbrFlags |= MaterialFlags.HasLightmap;
                        // Legacy specular-gloss assets store smoothness/gloss, whereas the
                        // deferred BRDF expects perceptual roughness.
                        if (pbr.RoughnessMap?.Path?.IndexOf("gloss", StringComparison.OrdinalIgnoreCase) >= 0)
                            pbrFlags |= MaterialFlags.InvertRoughness;
                        
                        matIdx = (uint)_resolveMaterialList.Count;
                        _resolveMaterialList.Add(new RTMaterialData
                        {
                            AlbedoColor = pbr.AlbedoColor,
                            EmissiveColor = EffectiveEmissiveColor(pbr),
                            // IfReady: match DX12 / Test Project — never sample Dummy2D as
                            // Normal/Metallic while encrypted VFS textures are still loading.
                            AlbedoMapIdx = _rt.GetOrImportTextureIfReady(pbr.AlbedoMap),
                            NormalMapIdx = _rt.GetOrImportTextureIfReady(pbr.NormalMap),
                            MetallicMapIdx = _rt.GetOrImportTextureIfReady(pbr.MetallicMap),
                            RoughnessMapIdx = _rt.GetOrImportTextureIfReady(pbr.RoughnessMap),
                            AOMapIdx = _rt.GetOrImportTextureIfReady(pbr.AOMap),
                            EmissiveMapIdx = _rt.GetOrImportTextureIfReady(pbr.EmissiveMap),
                            HeightMapIdx = _rt.GetOrImportTextureIfReady(pbr.HeightMap),
                            LightmapMapIdx = _rt.GetOrImportTextureIfReady(pbr.LightmapMap),
                            Metallic = pbr.Metallic,
                            Roughness = pbr.Roughness,
                            AO = pbr.AO,
                            HeightScale = pbr.HeightScale,
                            Flags = pbrFlags
                        });
                        ShadePackedResolveMaterial((int)matIdx);
                        _materialToIndex[pbr] = matIdx;
                    }
                    lastMat = mat;
                    lastMatIdx = matIdx;
                }
                else if (mat is UserMaterial userMat)
                {
                    var umProps = GetUserMaterialProps(userMat);
                    if (!SceneHasEmissive && UserMaterialHasEmissive(umProps))
                        SceneHasEmissive = true;

                    if (!_materialToIndex.TryGetValue(userMat, out matIdx))
                    {
                        matIdx = (uint)_resolveMaterialList.Count;

                        _resolveMaterialList.Add(new RTMaterialData
                        {
                            AlbedoColor = umProps.AlbedoColor,
                            EmissiveColor = umProps.EmissiveColor,
                            AlbedoMapIdx = umProps.AlbedoMapIdx,
                            NormalMapIdx = -1,
                            MetallicMapIdx = -1,
                            RoughnessMapIdx = -1,
                            AOMapIdx = -1,
                            EmissiveMapIdx = -1,
                            HeightMapIdx = -1,
                            Metallic = umProps.Metallic,
                            Roughness = umProps.Roughness,
                            AO = umProps.AO,
                            HeightScale = 0.05f,
                            Flags = MaterialFlags.CustomGraph
                        });
                        ShadePackedResolveMaterial((int)matIdx);
                        _materialToIndex[userMat] = matIdx;
                    }
                    lastMat = mat;
                    lastMatIdx = matIdx;
                    
                    bool alreadyAdded = false;
                    foreach (var item in _activeUserMaterials)
                    {
                        if (item.mat == userMat && item.index == matIdx)
                        {
                            alreadyAdded = true;
                            break;
                        }
                    }
                    if (!alreadyAdded)
                    {
                        _activeUserMaterials.Add((userMat, matIdx));
                        QueueUserMaterialPipelineBuild(userMat);
                    }
                }

                var baseModel = model;
                var basePrev = registry.Transforms[entityIdx].PrevMatrix;
                int gpuCount = Math.Max(1, renderable.GpuInstanceGridCount);
                float gpuSpacing = renderable.GpuInstanceSpacing > 1e-4f ? renderable.GpuInstanceSpacing : 2.5f;

                var odoEligibility = GetOdoEligibility(renderable);
                if (odoEligibility == OdoEligibilityResult.Eligible)
                {
                    var normalMatrixOdo = baseModel;
                    normalMatrixOdo.Invert();
                    normalMatrixOdo.Transpose();
                    long odoCandidateStart = Stopwatch.GetTimestamp();
                    AppendOdoCandidates(renderable, (uint)entityIdx, sourceMesh, mesh.TriangleCount, baseModel, basePrev, normalMatrixOdo, matIdx);
                    odoCandidateTicks += Stopwatch.GetTimestamp() - odoCandidateStart;
                    if (sourceMesh.OdoAsset is { IsValid: true })
                    {
                        int hierarchyDepth = sourceMesh.OdoAsset.MaxDepth + 1;
                        LastSceneMaxLodLevels = Math.Max(LastSceneMaxLodLevels, hierarchyDepth);
                    }
                    lastWasNoCull = isNoCull;
                    continue;
                }
                RecordOdoEligibility(renderable, odoEligibility);
                LastActiveTriangleCount += mesh.TriangleCount * gpuCount;

            if (!_globalMeshToIndex.TryGetValue(mesh, out uint meshIdx))
            {
                // Mesh wasn't pre-registered (e.g. skeletal mesh loaded after prewarm). 
                // Attempt on-demand registration now.
                meshIdx = GetOrRegisterMeshGlobal(mesh);
                if (!_globalMeshToIndex.ContainsKey(mesh))
                {
                    Console.WriteLine($"[VulkanRaster] Mesh (id={mesh.MeshId}) could not be registered — skipping instance.");
                    continue;
                }
            }

                if (!TryResolveVertexAddresses(renderable, mesh, out ulong vertexAddr, out ulong prevVertexAddr))
                    continue;

                ulong instFlags = PackInstanceFlags(in renderable);
                // Grid offsets are pure XZ translation — inverse-transpose once for the base.
                var normalMatrix = baseModel;
                normalMatrix.Invert();
                normalMatrix.Transpose();
                for (int gi = 0; gi < gpuCount; gi++)
                {
                    model = gpuCount == 1
                        ? baseModel
                        : GpuInstanceGrid.WorldMatrix(baseModel, gi, gpuCount, gpuSpacing);
                    var prevModel = gpuCount == 1
                        ? basePrev
                        : GpuInstanceGrid.WorldMatrix(basePrev, gi, gpuCount, gpuSpacing);

                    if (isNoCull)
                    {
                        // --- No-cull path: build CulledInstanceData directly, no GPU cull ---
                        uint instIdx = (uint)_noCullInstanceVertexList.Count;

                        // Flush previous no-cull group if mesh changed
                        if (mesh != noCullGroupMesh)
                        {
                            if (noCullGroupMesh != null && noCullInstCount > 0)
                            {
                                uint nCMeshIdx = _globalMeshToIndex[noCullGroupMesh];
                                var nCMeshData = _globalMeshData[(int)nCMeshIdx];
                                _noCullIndirectCmdList.Add(new DrawIndexedIndirectCommand
                                {
                                    IndexCount    = _globalMeshIndexCounts[(int)nCMeshIdx],
                                    InstanceCount = (uint)noCullInstCount,
                                    FirstIndex    = nCMeshData.IndexOffset,
                                    VertexOffset  = 0,
                                    FirstInstance = (uint)noCullGrpStart
                                });
                            }
                            noCullGroupMesh = mesh;
                            noCullGrpStart = (int)instIdx;
                            noCullInstCount = 0;
                        }

                        uint noCullDrawIdx = (uint)_noCullIndirectCmdList.Count;
                        uint globalInstIdx = (uint)_instanceDataList.Count;
                        _instanceDataList.Add(new InstanceData
                        {
                            Model = model,
                            NormalMatrix = normalMatrix,
                            PrevModel = prevModel,
                            MeshIndex = meshIdx,
                            MaterialIndex = matIdx,
                            VertexAddress = vertexAddr,
                            PrevVertexAddress = prevVertexAddr,
                            Flags = instFlags
                        });
                        _instanceEntityIds.Add(entityIdx);
                        _instanceWorldCullAabb.Add(ResolveInstanceWorldCullAabb(renderable, model));
                        _instanceGridIndices.Add(gi);

                        uint noCullId = (noCullDrawIdx << 20) | (globalInstIdx & 0xFFFFF);
                        _noCullInstanceVertexList.Add(new CulledInstanceData
                        {
                            ModelView = model,
                            InstanceID = noCullId
                        });
                        noCullInstCount++;
                    }
                    else
                    {
                        // --- Standard culled path ---
                        if (mesh != groupMesh || isNoCull != lastWasNoCull)
                        {
                            currentDrawIdx++;
                            groupMesh = mesh;
                            groupSkel = renderable.SkeletalComp;
                        }

                        uint instIdx = (uint)_instanceDataList.Count;
                        _instanceDataList.Add(new InstanceData
                        {
                            Model = model,
                            NormalMatrix = normalMatrix,
                            PrevModel = prevModel,
                            MeshIndex = meshIdx,
                            MaterialIndex = matIdx,
                            VertexAddress = vertexAddr,
                            PrevVertexAddress = prevVertexAddr,
                            Flags = instFlags
                        });
                        _instanceEntityIds.Add(entityIdx);
                        _instanceWorldCullAabb.Add(ResolveInstanceWorldCullAabb(renderable, model));
                        _instanceGridIndices.Add(gi);

                        uint drawIdx = (uint)currentDrawIdx;
                        uint id = (drawIdx << 20) | (instIdx & 0xFFFFF);

                        _instanceVertexList.Add(new InstanceVertexData
                        {
                            ModelView = model * view,
                            PrevModel = prevModel,
                            InstanceID = id
                        });
                    }
                }

                lastWasNoCull = isNoCull;
            }

            // Flush final no-cull group
            if (noCullGroupMesh != null && noCullInstCount > 0)
            {
                uint nCMeshIdx = _globalMeshToIndex[noCullGroupMesh];
                var nCMeshData = _globalMeshData[(int)nCMeshIdx];
                _noCullIndirectCmdList.Add(new DrawIndexedIndirectCommand
                {
                    IndexCount    = _globalMeshIndexCounts[(int)nCMeshIdx],
                    InstanceCount = (uint)noCullInstCount,
                    FirstIndex    = nCMeshData.IndexOffset,
                    VertexOffset  = 0,
                    FirstInstance = (uint)noCullGrpStart
                });
            }
            _lastNoCullDrawCount = _noCullIndirectCmdList.Count;

            RebuildIndirectCommandsFromInstancePool();
            UpdateGpuBvhFromInstancePool();
            if (odoCandidateTicks > 0)
            UploadOdoClusterData();
            FinalizeOdoSkipSummary();
            foreach (int lodIndex in _activeLodLevelScratch)
                LastMaxActiveLodIndex = Math.Max(LastMaxActiveLodIndex, lodIndex);
            LastActiveUniqueLodCount = _activeLodLevelScratch.Count;

            UploadResolveBuffersAfterFullRebuild();
            UploadOdoFrameBuffers(frameIdx);

            MeshLodDiagnostics.LogResolveBuffer(
                _lastResolveRebuildMode,
                _instanceEntityIds.Count,
                LastActiveTriangleCount,
                LastMaxActiveLodIndex,
                LastSceneMaxLodLevels);

            CommitSceneCache(registry, visibleEntities);
            _lastResolveView = view;
            _lastLodCameraPos = GetCameraWorldPosition(view);
            _lastResolvedMaxLodIndex = LastMaxActiveLodIndex;
            }
            finally
            {
                CompleteOdoPatch();
                Vivid3D.Core.SkeletalSkinningProfiler.NoteResolveMode(_lastResolveRebuildMode);
                if (anySkeletal)
                {
                    Vivid3D.Core.SkeletalSkinningProfiler.End(
                        Vivid3D.Core.SkeletalSkinningProfiler.Bucket.ResolveSkeletalRelated, tResolve);
                }
                Vivid3D.Core.SkeletalSkinningProfiler.EndFrame();
            }
        }

        private void UpdateBuffer<T>(ref Vivid3D.Graphics.GPUBuffer? buffer, List<T> data, BufferUsageFlags usage) where T : unmanaged
        {
            ulong size = (ulong)(data.Count * sizeof(T));
            if (size == 0) size = 16;

            if (buffer == null || buffer.SizeBytes < size)
            {
                buffer?.Dispose();
                buffer = CreateBuffer(size, usage, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            }

            if (data.Count > 0)
            {
                var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(data);
                fixed (void* pD = span) buffer.Write(0, pD, size);
            }
        }

        private void UpdateBuffer<T>(ref Vivid3D.Graphics.GPUBuffer? buffer, T[] data, BufferUsageFlags usage) where T : unmanaged
        {
            ulong size = (ulong)(data.Length * sizeof(T));
            if (size == 0) size = 16; // Minimum size to avoid VK_NULL_HANDLE in descriptors

            if (buffer == null || buffer.SizeBytes < size)
            {
                buffer?.Dispose();
                buffer = CreateBuffer(size, usage, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            }
            
            if (data.Length > 0)
            {
                fixed (void* pD = data) buffer.Write(0, pD, (ulong)(data.Length * sizeof(T)));
            }
        }

        private void UpdateResolveDescriptorSet(int frameIdx)
        {
            var bufferInfos = stackalloc DescriptorBufferInfo[12];
            var odoVisibleBuffer = _odoVisibleClusterBuffers[frameIdx] != null
                ? ((GPUBufferVK)_odoVisibleClusterBuffers[frameIdx]!).Inner.Buffer
                : ((GPUBufferVK)_meshDataBuffer!).Inner.Buffer;
            var odoClusterBuffer = _odoClusterDataBuffer != null
                ? ((GPUBufferVK)_odoClusterDataBuffer).Inner.Buffer
                : ((GPUBufferVK)_meshDataBuffer!).Inner.Buffer;
            var odoIndexBuffer = _odoIndexBuffer != null
                ? ((GPUBufferVK)_odoIndexBuffer).Inner.Buffer
                : ((GPUBufferVK)_globalIndexBuffer!).Inner.Buffer;
            var odoVertexBuffer = _odoClusterVertexBuffer != null
                ? ((GPUBufferVK)_odoClusterVertexBuffer).Inner.Buffer
                : ((GPUBufferVK)_meshDataBuffer!).Inner.Buffer;
            bufferInfos[0] = new DescriptorBufferInfo { Buffer = odoVisibleBuffer, Offset = 0, Range = Vk.WholeSize };
            bufferInfos[1] = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_globalIndexBuffer!).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            bufferInfos[2] = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_meshDataBuffer!).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            bufferInfos[3] = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_instanceDataBuffers[frameIdx]!).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            bufferInfos[4] = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_materialDataBuffers[frameIdx]!).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            bufferInfos[5] = new DescriptorBufferInfo { Buffer = odoClusterBuffer, Offset = 0, Range = Vk.WholeSize };
            bufferInfos[6] = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_resolveDataBuffers[frameIdx]!).Inner.Buffer, Offset = 0, Range = (ulong)sizeof(ResolveData) };
            bufferInfos[7] = new DescriptorBufferInfo { Buffer = odoIndexBuffer, Offset = 0, Range = Vk.WholeSize };
            bufferInfos[8] = new DescriptorBufferInfo { Buffer = odoVertexBuffer, Offset = 0, Range = Vk.WholeSize };
            var clodClusterBuffer = _clusterGpuBuffer != null
                ? ((GPUBufferVK)_clusterGpuBuffer).Inner.Buffer
                : ((GPUBufferVK)_meshDataBuffer!).Inner.Buffer;
            var clodVertBuffer = _clusterVertBuffer != null
                ? ((GPUBufferVK)_clusterVertBuffer).Inner.Buffer
                : ((GPUBufferVK)_meshDataBuffer!).Inner.Buffer;
            var clodTriBuffer = _clusterTriBuffer != null
                ? ((GPUBufferVK)_clusterTriBuffer).Inner.Buffer
                : ((GPUBufferVK)_meshDataBuffer!).Inner.Buffer;
            bufferInfos[9] = new DescriptorBufferInfo { Buffer = clodClusterBuffer, Offset = 0, Range = Vk.WholeSize };
            bufferInfos[10] = new DescriptorBufferInfo { Buffer = clodVertBuffer, Offset = 0, Range = Vk.WholeSize };
            bufferInfos[11] = new DescriptorBufferInfo { Buffer = clodTriBuffer, Offset = 0, Range = Vk.WholeSize };

            var bufferWrites = stackalloc WriteDescriptorSet[12];
            for (int i = 0; i < 6; i++)
            {
                bufferWrites[i] = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = _resolveDescriptorSets[frameIdx],
                    DstBinding = (uint)i,
                    DescriptorCount = 1,
                    DescriptorType = DescriptorType.StorageBuffer,
                    PBufferInfo = &bufferInfos[i]
                };
            }
            // ResolveData (Binding 6) is a UNIFORM buffer
            bufferWrites[6] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _resolveDescriptorSets[frameIdx],
                DstBinding = 6,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.UniformBuffer,
                PBufferInfo = &bufferInfos[6]
            };
            bufferWrites[7] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _resolveDescriptorSets[frameIdx],
                DstBinding = 7,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageBuffer,
                PBufferInfo = &bufferInfos[7]
            };
            bufferWrites[8] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _resolveDescriptorSets[frameIdx],
                DstBinding = 8,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageBuffer,
                PBufferInfo = &bufferInfos[8]
            };
            for (int i = 9; i < 12; i++)
            {
                bufferWrites[i] = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = _resolveDescriptorSets[frameIdx],
                    DstBinding = (uint)i,
                    DescriptorCount = 1,
                    DescriptorType = DescriptorType.StorageBuffer,
                    PBufferInfo = &bufferInfos[i]
                };
            }
            UpdateDeferredDescriptorSet(_resolveDescriptorSets[frameIdx], new ReadOnlySpan<WriteDescriptorSet>(bufferWrites, 12));

            var visInfo = new DescriptorImageInfo { ImageView = HalImageView(GBuffer.VisView), ImageLayout = ImageLayout.General };
            ImageView msaaVisView = _rt.HasSceneMsaa ? _rt.MainVisMsaaView : _dummyVisMsaaView;
            ImageLayout msaaVisLayout = _rt.HasSceneMsaa ? ImageLayout.ShaderReadOnlyOptimal : ImageLayout.ShaderReadOnlyOptimal;
            var msaaVisInfo = new DescriptorImageInfo
            {
                Sampler = _visMsaaNearestSampler,
                ImageView = msaaVisView,
                ImageLayout = msaaVisLayout
            };

            var visWrites = stackalloc WriteDescriptorSet[2];
            visWrites[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _visBufferDescriptorSets[frameIdx], DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &visInfo };
            visWrites[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _visBufferDescriptorSets[frameIdx], DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &msaaVisInfo };
            UpdateDeferredDescriptorSet(_visBufferDescriptorSets[frameIdx], new ReadOnlySpan<WriteDescriptorSet>(visWrites, 2));
        }



        private void RenderResolveECS(CommandBuffer cmd, ECSRegistry registry, System.Collections.Generic.IReadOnlyList<int> visibleEntities, Matrix4 view, Matrix4 proj, Matrix4 vulkanProj)
        {
          //  Console.WriteLine("  [ECS] Pass: Resolve");
           // global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[Vulkan] Resolve using VisImage: {_rt.MainVisImage.Handle:X}");
            // UpdateResolveBuffers moved to start of frame (RenderECS)

            // Phase 4.1b: half-res resolve + bilinear G-buffer upsample to full-res.
            bool halfResResolve = !_waterPlanarPassActive && GameRenderer.HalfResResolve && GameRenderer.HalfResShading && _gbufferUpsampleReady;
            if (!_waterPlanarPassActive && GameRenderer.HalfResResolve && GameRenderer.HalfResShading && !halfResResolve && !_halfResResolveWarned)
            {
                _halfResResolveWarned = true;
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[VulkanRaster] HalfResResolve requested but G-buffer upsample pipelines are not ready — using full-res resolve.");
            }
            bool halfRes = GameRenderer.HalfResShading && _halfResPipelinesReady;
            int passW = _waterPlanarPassActive && _waterPlanarW > 0
                ? _waterPlanarW
                : (halfResResolve ? _rt.HalfRenderWidth : _rt.RenderWidth);
            int passH = _waterPlanarPassActive && _waterPlanarH > 0
                ? _waterPlanarH
                : (halfResResolve ? _rt.HalfRenderHeight : _rt.RenderHeight);
            // 0 = vis was written 1:1 into the top-left of the full vis image (planar quarter).
            // Half-res resolve still scales (2) onto the full vis image.
            uint visScale = _waterPlanarPassActive ? 0u : (halfResResolve ? 2u : 1u);
            var passScreenSize = new Vector2(passW, passH);

            // Resolve writes to these images, they should already be in General layout from the start of
            var clearValue = new ClearValue { Color = new ClearColorValue(0, 0, 0, 0) };
            var attachments = stackalloc RenderingAttachmentInfo[5];
            attachments[0] = new RenderingAttachmentInfo { SType = StructureType.RenderingAttachmentInfo, ImageView = halfResResolve ? HalImageView(GBuffer.HalfResolveColorView) : HalImageView(GBuffer.ColorView), ImageLayout = ImageLayout.General, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store, ClearValue = clearValue };
            attachments[1] = new RenderingAttachmentInfo { SType = StructureType.RenderingAttachmentInfo, ImageView = halfResResolve ? HalImageView(GBuffer.HalfAlbedoView) : HalImageView(GBuffer.AlbedoView), ImageLayout = ImageLayout.General, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store, ClearValue = clearValue };
            attachments[2] = new RenderingAttachmentInfo { SType = StructureType.RenderingAttachmentInfo, ImageView = halfResResolve ? HalImageView(GBuffer.HalfNormalView) : HalImageView(GBuffer.NormalView), ImageLayout = ImageLayout.General, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store, ClearValue = clearValue };
            attachments[3] = new RenderingAttachmentInfo { SType = StructureType.RenderingAttachmentInfo, ImageView = halfResResolve ? HalImageView(GBuffer.HalfVelocityView) : HalImageView(GBuffer.VelocityView), ImageLayout = ImageLayout.General, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store, ClearValue = clearValue };
            attachments[4] = new RenderingAttachmentInfo { SType = StructureType.RenderingAttachmentInfo, ImageView = halfResResolve ? HalImageView(GBuffer.HalfLinearDepthView) : HalImageView(GBuffer.LinearDepthView), ImageLayout = ImageLayout.General, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store, ClearValue = new ClearValue { Color = new ClearColorValue(10000.0f, 0, 0, 0) } };

            var renderingInfo = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)passW, (uint)passH)),
                LayerCount = 1,
                ColorAttachmentCount = 5,
                PColorAttachments = attachments
            };

            // Use the OpenGL-style projection (Z-remapped) because the viewport handles the Y-flip
            var zRemap = new Matrix4(
                1,  0,    0,   0,
                0,  1,    0,   0, 
                0,  0, 0.5f,   0,
                0,  0, 0.5f,   1
            );
            // Planar visibility was rasterized with passVulkanProj (no TAA jitter).
            // Resolve must reconstruct rays with that exact projection. Mixing the
            // main camera's changing Halton jitter into this pass warped reflected
            // geometry while the sky (which bypasses resolve) stayed stable.
            var resolveJitter = _waterPlanarPassActive ? Vector2.Zero : Renderer.CurrentJitter;
            var vProj = _waterPlanarPassActive
                ? vulkanProj
                : Renderer.ApplyProjectionJitter(proj * zRemap, resolveJitter);

            var resolveData = new ResolveData
            {
                uView = view,
                uProjection = vProj,
                uInverseProjection = vProj.Inverted(),
                uPrevViewProj = _rt.PrevViewProj
            };
            _resolveDataBuffers[_frameIndex]!.Write(0, &resolveData, (ulong)sizeof(ResolveData));

            if (_customResolveActive && _customUserMaterial != null)
            {
                UpdateCustomDescriptorSets(_frameIndex, _customUserMaterial);
            }

            uint tileSkip = GameRenderer.ResolveTileSkip ? 1u : 0u;
            bool normalCheck = GameRenderer.ViewportRenderMode == ViewportRenderMode.NormalCheck;
            if (normalCheck)
                tileSkip |= GameRenderer.ViewportNormalCheckResolveBit;
            bool odoWireframeTint = GameRenderer.OdoDebugWireframe && _odoVisWireframePipeline.Handle != 0;
            bool viewportWireframe = GameRenderer.ViewportRenderMode == ViewportRenderMode.Wireframe;
            // Hoisted so custom-material loop can reuse them.
            var viewport = new Viewport(0, (float)passH, (float)passW, -(float)passH, 0, 1);
            var scissor = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)passW, (uint)passH));

            // --- Standard Resolve Pass ---
            // Dynamic state is set on the command buffer here so that both the Rust and C# recording
            // paths satisfy VUID-vkCmdDraw-None-07840 (dynamic cull mode / depth test / depth write).
            SetGraphicsDepthCullState(cmd, false, false, CullModeFlags.None);
            bool resolveByNative = VirtualRenderNative.UsesNative(VirtualRenderNative.PassResolve)
                && TryRecordResolveNative(cmd, halfResResolve, passW, passH, visScale, tileSkip, odoWireframeTint, viewportWireframe);
            bool resolveByRust = !resolveByNative && !_waterPlanarPassActive && !HasOdoCandidates && !viewportWireframe && !normalCheck && GameRenderer.ViewportRenderMode != ViewportRenderMode.Shaded && TryRecordResolveRust(cmd, halfResResolve, passW, passH, visScale, tileSkip);
            if (!resolveByNative && !resolveByRust)
            {
                BeginHalRendering(cmd, &renderingInfo);
                Hal(cmd).BindPipeline(_halResolvePipeline);

                SetViewport(cmd, in viewport);
                SetScissor(cmd, in scissor);
                SetGraphicsDepthCullState(cmd, false, false, CullModeFlags.None);

                DescriptorSet* dsArr = stackalloc DescriptorSet[3] { _resolveDescriptorSets[_frameIndex], _rt.TextureDescriptorSet, _visBufferDescriptorSets[_frameIndex] };
                BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, _halResolvePipeline, 0, 3, dsArr);

                var stdPush = new ResolvePushConstants
                {
                    uScreenSize = passScreenSize,
                    uJitter = resolveJitter,
                    uTargetMaterialIndex = uint.MaxValue,
                    uVisSampleScale = visScale,
                    uEnableTileSkip = tileSkip | (odoWireframeTint ? 2u : 0u) | (viewportWireframe ? GameRenderer.ViewportWireframeResolveBit : 0u),
                    uMsaaSamples = (uint)Math.Max(1, _rt.SceneMsaaSamples)
                };
                Hal(cmd).PushConstants(Vivid3D.Graphics.ShaderStage.Vertex | Vivid3D.Graphics.ShaderStage.Fragment, 0, (uint)sizeof(ResolvePushConstants), &stdPush);
                Hal(cmd).Draw(3, 1, 0, 0);

                Hal(cmd).EndRendering();
            }

            // --- Per-Custom-Material Resolve Passes (one draw per unique SPV path) ---
            var customResolveDraws = BuildUserMaterialResolveDraws();
            foreach (var draw in customResolveDraws)
            {
                if (draw.mat.UsesAlphaBlend || draw.mat.UsesRefraction)
                    continue;
                var userMat = draw.mat;
                var matIdx = draw.matIdx;
                var spvPath = draw.spvPath;
                var batchAllMaterials = draw.batchAllMaterials;

                if (!_customResolvePipelines.TryGetValue(spvPath, out var matPipeline))
                {
                    try
                    {
                        matPipeline = GetOrCreateCustomResolvePipeline(spvPath, userMat);
                    }
                    catch (Exception ex)
                    {
                        global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[VulkanRasterManager] Custom resolve pipeline not ready for {spvPath}: {ex.Message}");
                        QueueUserMaterialPipelineBuild(userMat);
                        continue;
                    }
                }

                UpdateCustomDescriptorSetsForMaterial(_frameIndex, userMat, spvPath);

                var matDS = matPipeline.DescriptorSets[_frameIndex];

                // Attachments use Load=Load so custom pass composites on top of standard pass
                var customAttachments = stackalloc RenderingAttachmentInfo[5];
                customAttachments[0] = new RenderingAttachmentInfo { SType = StructureType.RenderingAttachmentInfo, ImageView = halfResResolve ? HalImageView(GBuffer.HalfResolveColorView) : HalImageView(GBuffer.ColorView), ImageLayout = ImageLayout.General, LoadOp = AttachmentLoadOp.Load, StoreOp = AttachmentStoreOp.Store };
                customAttachments[1] = new RenderingAttachmentInfo { SType = StructureType.RenderingAttachmentInfo, ImageView = halfResResolve ? HalImageView(GBuffer.HalfAlbedoView) : HalImageView(GBuffer.AlbedoView), ImageLayout = ImageLayout.General, LoadOp = AttachmentLoadOp.Load, StoreOp = AttachmentStoreOp.Store };
                customAttachments[2] = new RenderingAttachmentInfo { SType = StructureType.RenderingAttachmentInfo, ImageView = halfResResolve ? HalImageView(GBuffer.HalfNormalView) : HalImageView(GBuffer.NormalView), ImageLayout = ImageLayout.General, LoadOp = AttachmentLoadOp.Load, StoreOp = AttachmentStoreOp.Store };
                customAttachments[3] = new RenderingAttachmentInfo { SType = StructureType.RenderingAttachmentInfo, ImageView = halfResResolve ? HalImageView(GBuffer.HalfVelocityView) : HalImageView(GBuffer.VelocityView), ImageLayout = ImageLayout.General, LoadOp = AttachmentLoadOp.Load, StoreOp = AttachmentStoreOp.Store };
                customAttachments[4] = new RenderingAttachmentInfo { SType = StructureType.RenderingAttachmentInfo, ImageView = halfResResolve ? HalImageView(GBuffer.HalfLinearDepthView) : HalImageView(GBuffer.LinearDepthView), ImageLayout = ImageLayout.General, LoadOp = AttachmentLoadOp.Load, StoreOp = AttachmentStoreOp.Store };

                var customRenderInfo = new RenderingInfo
                {
                    SType = StructureType.RenderingInfo,
                    RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)passW, (uint)passH)),
                    LayerCount = 1,
                    ColorAttachmentCount = 5,
                    PColorAttachments = customAttachments
                };

                BeginHalRendering(cmd, &customRenderInfo);
                Hal(cmd).BindPipeline(matPipeline.HalPipeline);
                SetViewport(cmd, in viewport);
                SetScissor(cmd, in scissor);

                if (matPipeline.DescriptorSetLayout.Handle != 0)
                {
                    DescriptorSet* dsArr = stackalloc DescriptorSet[4] { _resolveDescriptorSets[_frameIndex], _rt.TextureDescriptorSet, _visBufferDescriptorSets[_frameIndex], matDS };
                    BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, matPipeline.HalPipeline, 0, 4, dsArr);
                }
                else
                {
                    DescriptorSet* dsArr = stackalloc DescriptorSet[3] { _resolveDescriptorSets[_frameIndex], _rt.TextureDescriptorSet, _visBufferDescriptorSets[_frameIndex] };
                    BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, matPipeline.HalPipeline, 0, 3, dsArr);
                }

                // Clear tile-skip bit 0: 8×8 corner tests miss thin CustomGraph geo (ladders
                // → whole tile discarded → sky hole). Keep ODO/wireframe tint bits.
                uint customTileSkip = (tileSkip & ~1u)
                    | (odoWireframeTint ? 2u : 0u)
                    | (viewportWireframe ? GameRenderer.ViewportWireframeResolveBit : 0u);
                var customPush = new ResolvePushConstants
                {
                    uScreenSize = passScreenSize,
                    uJitter = resolveJitter,
                    uTargetMaterialIndex = batchAllMaterials ? uint.MaxValue : matIdx,
                    uVisSampleScale = visScale,
                    uEnableTileSkip = customTileSkip,
                    uMsaaSamples = (uint)Math.Max(1, _rt.SceneMsaaSamples)
                };
                Hal(cmd).PushConstants(matPipeline.HalPipeline, Vivid3D.Graphics.ShaderStage.Vertex | Vivid3D.Graphics.ShaderStage.Fragment, 0, (uint)sizeof(ResolvePushConstants), &customPush);
                Hal(cmd).Draw(3, 1, 0, 0);

                Hal(cmd).EndRendering();
            }

            if (halfResResolve)
            {
                RenderHalfResGBufferUpsample(cmd);
            }
            else
            {
                // SYNC: Ensure G-Buffer writes (Albedo, Normal, etc) are finished before the Lighting pass samples them as textures
                Span<ImageMemoryBarrier> gBarriers = stackalloc ImageMemoryBarrier[3];
                gBarriers[0] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, SrcAccessMask = AccessFlags.ColorAttachmentWriteBit, DstAccessMask = AccessFlags.ShaderReadBit, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = _rt.MainAlbedoImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1) };
                gBarriers[1] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, SrcAccessMask = AccessFlags.ColorAttachmentWriteBit, DstAccessMask = AccessFlags.ShaderReadBit, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = _rt.MainNormalImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1) };
                gBarriers[2] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, SrcAccessMask = AccessFlags.ColorAttachmentWriteBit, DstAccessMask = AccessFlags.ShaderReadBit, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = _rt.MainVelocityImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1) };
                VulkanSync.ImageBarriers(_vk, cmd, gBarriers);
            }

            if (!TryRecordHiZNative(cmd))
                GenerateHiZPyramid(cmd);

            // Freeze mip0 linear depth for Bloom PP before the next overlapped frame clears it.
            if (BloomPostProcessNeedsLinearDepthSnapshot())
                _rt.CapturePostProcessLinearDepth(cmd, _frameIndex);
        }

        private static bool BloomPostProcessNeedsLinearDepthSnapshot()
        {
            var list = GameRenderer.PostProcesses;
            if (list == null)
                return false;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] is Vivid3D.World.BloomPostProcess { Enabled: true })
                    return true;
            }
            return false;
        }

        private unsafe void GenerateHiZPyramid(CommandBuffer cmd)
        {
            uint mipLevels = _rt.MainLinearDepthMipLevels;
            if (mipLevels <= 1) return;

            Hal(cmd).BindComputePipeline(_halHiZPipeline);

            uint curW = (uint)_rt.RenderWidth;
            uint curH = (uint)_rt.RenderHeight;

            for (uint i = 0; i < mipLevels - 1; i++)
            {
                // Barrier: ensure previous mip write is finished before sampling it
                var barrier = new ImageMemoryBarrier
                {
                    SType = StructureType.ImageMemoryBarrier,
                    SrcAccessMask = i == 0 ? AccessFlags.ColorAttachmentWriteBit : AccessFlags.ShaderWriteBit,
                    DstAccessMask = AccessFlags.ShaderReadBit,
                    OldLayout = ImageLayout.General,
                    NewLayout = ImageLayout.General,
                    Image = _rt.MainLinearDepthImage,
                    SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, i, 1, 0, 1)
                };
                var srcStage = i == 0 ? PipelineStageFlags2.ColorAttachmentOutputBit : PipelineStageFlags2.ComputeShaderBit;
                VulkanSync.ImageBarrier(_vk, cmd, barrier,
                    srcStageOverride: srcStage,
                    dstStageOverride: PipelineStageFlags2.ComputeShaderBit);

                var ds = _hiZDescriptorSets[i];
                BindHalDescriptorSets(cmd, PipelineBindPoint.Compute, _halHiZPipeline, 0, 1, &ds);

                var push = new HiZPushConstants { InvSize = new Vector2(1.0f / curW, 1.0f / curH) };
                Hal(cmd).PushConstants(Vivid3D.Graphics.ShaderStage.Compute, 0, (uint)sizeof(HiZPushConstants), &push);

                uint nextW = Math.Max(1, curW / 2);
                uint nextH = Math.Max(1, curH / 2);

                Hal(cmd).Dispatch((nextW + 15) / 16, (nextH + 15) / 16, 1);

                curW = nextW;
                curH = nextH;
            }

            // Final barrier for all mips to be readable by the culling shader in the next frame
            var finalBarrier = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                SrcAccessMask = AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit,
                OldLayout = ImageLayout.General,
                NewLayout = ImageLayout.General,
                Image = _rt.MainLinearDepthImage,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, mipLevels, 0, 1)
            };
            VulkanSync.ImageBarrier(_vk, cmd, finalBarrier,
                srcStageOverride: PipelineStageFlags2.ComputeShaderBit,
                dstStageOverride: PipelineStageFlags2.ComputeShaderBit);
        }

        private void UpdateClusterDescriptorSet(int frameIdx)
        {
            var bInfo0 = new DescriptorBufferInfo { Buffer = _rt.LightBuffer!.Buffer, Offset = 0, Range = _rt.LightBuffer.Size };
            var bInfo1 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_clusterAABBBuffers[frameIdx]!).Inner.Buffer, Offset = 0, Range = _clusterAABBBuffers[frameIdx]!.SizeBytes };
            var bInfo2 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_lightIndexListBuffers[frameIdx]!).Inner.Buffer, Offset = 0, Range = _lightIndexListBuffers[frameIdx]!.SizeBytes };
            var bInfo3 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_clusterLightListBuffers[frameIdx]!).Inner.Buffer, Offset = 0, Range = _clusterLightListBuffers[frameIdx]!.SizeBytes };
            var bInfo4 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_globalCounterBuffers[frameIdx]!).Inner.Buffer, Offset = 0, Range = _globalCounterBuffers[frameIdx]!.SizeBytes };

            var writes = stackalloc WriteDescriptorSet[5];
            writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _clusterDescriptorSets[frameIdx], DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &bInfo0 };
            writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _clusterDescriptorSets[frameIdx], DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &bInfo1 };
            writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _clusterDescriptorSets[frameIdx], DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &bInfo2 };
            writes[3] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _clusterDescriptorSets[frameIdx], DstBinding = 3, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &bInfo3 };
            writes[4] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _clusterDescriptorSets[frameIdx], DstBinding = 4, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &bInfo4 };

            // global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[Vulkan] Updating Cluster DS: 0x{_clusterDescriptorSets[frameIdx].Handle:X}");
            UpdateDeferredDescriptorSet(_clusterDescriptorSets[frameIdx], new ReadOnlySpan<WriteDescriptorSet>(writes, 5));
        }

        private void RenderClusteredLightingECSCompute(CommandBuffer cmd, int frameIdx, Matrix4 view, Matrix4 proj, Matrix4 vulkanProj, Matrix4 invProj, Matrix4 invView, Vector3 cameraPos)
        {
            var push = new ClusterPushConstants
            {
                InverseProjection = invProj,
                InverseView = invView,
                Resolution = new Vector2(ActiveRasterWidth, ActiveRasterHeight),
                Jitter = _waterPlanarPassActive ? Vector2.Zero : Renderer.CurrentJitter,
                Near = _currentNear,
                Far = _currentFar,
                GridSize = ActiveClusterGrid,
                FroxelGridZ = (!_waterPlanarPassActive) ? EffectiveFroxelGridZ() : 0,
                VolNear = VulkanRTManager.VolNear,
                VolFar = EffectiveVolFar(),
                LightCount = _currentLightCount,
                CamPos = cameraPos,
                View = view
            };

            if (TryRecordClusterNative(cmd, frameIdx, in push))
            {
                if (!_waterPlanarPassActive)
                return;
            }
            // 1. Generate Clusters every frame — AABBs are view-space (camera-dependent)
            {
                var dsGen = _clusterDescriptorSets[frameIdx];
                Hal(cmd).BindComputePipeline(_halClusterGenPipeline);
                BindHalDescriptorSets(cmd, PipelineBindPoint.Compute, _halClusterGenPipeline, 0, 1, &dsGen);
                Hal(cmd).PushConstants(Vivid3D.Graphics.ShaderStage.Compute | Vivid3D.Graphics.ShaderStage.Fragment, 0, (uint)sizeof(ClusterPushConstants), &push);
                Hal(cmd).Dispatch((uint)_gridSize.X, (uint)_gridSize.Y, (uint)_gridSize.Z);
                
                VulkanSync.MemoryBarrier(_vk, cmd,
                    AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit,
                    srcStageOverride: PipelineStageFlags2.ComputeShaderBit,
                    dstStageOverride: PipelineStageFlags2.ComputeShaderBit);
            }

            // 2. Reset Global Counter
            Hal(cmd).FillBuffer(_globalCounterBuffers[frameIdx]!, 0, 4, 0);
            VulkanSync.MemoryBarrier(_vk, cmd,
                AccessFlags.TransferWriteBit,
                AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit,
                srcStageOverride: PipelineStageFlags2.TransferBit,
                dstStageOverride: PipelineStageFlags2.ComputeShaderBit);

            // 3. Cull Lights
            var dsCull = _clusterDescriptorSets[frameIdx];
            Hal(cmd).BindComputePipeline(_halClusterCullPipeline);
            BindHalDescriptorSets(cmd, PipelineBindPoint.Compute, _halClusterCullPipeline, 0, 1, &dsCull);
            Hal(cmd).PushConstants(Vivid3D.Graphics.ShaderStage.Compute | Vivid3D.Graphics.ShaderStage.Fragment, 0, (uint)sizeof(ClusterPushConstants), &push);
            Hal(cmd).Dispatch((uint)((_gridSize.X + 15) / 16), (uint)((_gridSize.Y + 15) / 16), (uint)_gridSize.Z);

            VulkanSync.MemoryBarrier(_vk, cmd,
                AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit,
                srcStageOverride: PipelineStageFlags2.ComputeShaderBit,
                dstStageOverride: PipelineStageFlags2.ComputeShaderBit);
        }

        private void RenderClusteredLightingECSComputeBothFrames(CommandBuffer cmd, Matrix4 view, Matrix4 proj, Matrix4 vulkanProj, Matrix4 invProj, Matrix4 invView, Vector3 cameraPos)
        {
            for (int frameIdx = 0; frameIdx < 2; frameIdx++)
            {
                UpdateClusterDescriptorSet(frameIdx);
                RenderClusteredLightingECSCompute(cmd, frameIdx, view, proj, vulkanProj, invProj, invView, cameraPos);
            }
        }

        private void DispatchVRS(CommandBuffer cmd)
        {
            // Intentionally empty: Test Project (Mode=Editor) never dispatched VRS; GamePlayer
            // (Mode=Game) did. Keep both on the same no-VRS path as S3DEditor play.
            _ = cmd;
        }

        private void BarrierVsmResourcesForDeferred(CommandBuffer cmd)
        {
            if (_vsm == null) return;

            var bufBarrier = new BufferMemoryBarrier
            {
                SType = StructureType.BufferMemoryBarrier,
                SrcAccessMask = AccessFlags.HostWriteBit | AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit,
                Buffer = _vsm.PageTableBuffer.Buffer,
                Offset = 0,
                Size = Vk.WholeSize
            };

            var lightBufBarrier = new BufferMemoryBarrier
            {
                SType = StructureType.BufferMemoryBarrier,
                SrcAccessMask = AccessFlags.HostWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit,
                Buffer = _vsm.LightDescBuffer.Buffer,
                Offset = 0,
                Size = Vk.WholeSize
            };

            var faceBufBarrier = new BufferMemoryBarrier
            {
                SType = StructureType.BufferMemoryBarrier,
                SrcAccessMask = AccessFlags.HostWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit,
                Buffer = _vsm.PointFaceBuffer.Buffer,
                Offset = 0,
                Size = Vk.WholeSize
            };

            var imgBarrier = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                SrcAccessMask = AccessFlags.DepthStencilAttachmentWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit,
                OldLayout = ImageLayout.ShaderReadOnlyOptimal,
                NewLayout = ImageLayout.ShaderReadOnlyOptimal,
                Image = _vsm.DepthAtlasImage,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, 1)
            };

            Span<BufferMemoryBarrier> bufBarriers = stackalloc BufferMemoryBarrier[3];
            bufBarriers[0] = bufBarrier;
            bufBarriers[1] = lightBufBarrier;
            bufBarriers[2] = faceBufBarrier;

            Span<ImageMemoryBarrier> imgBarriers = stackalloc ImageMemoryBarrier[1];
            imgBarriers[0] = imgBarrier;
            VulkanSync.Barriers(_vk, cmd, bufBarriers, imgBarriers);
        }

        private void RenderClusteredLightingECSShading(CommandBuffer cmd, Matrix4 view, Matrix4 proj, Matrix4 vulkanProj, Matrix4 invProj, Matrix4 invView, Vector3 cameraPos)
        {
            bool halfRes = !_waterPlanarPassActive && GameRenderer.HalfResShading && _halfResPipelinesReady;

            // Descriptor sets are updated before binding in RenderECS (G-buffer after resolve, VSM shadow after raster).

            EnsureClusterLightPipelineUpToDate();

            // Match Test Project (Mode=Editor): never attach VRS / never skip Rust for Mode.Game.
            // GamePlayer used to set vrsNeeded when VRSSupported, forcing the C# clustered path
            // with an unwritten shading-rate attachment — sunlit decks looked featureless while
            // close Spot still showed albedo.
            bool vrsNeeded = false;
            if (!vrsNeeded && _overrideLitColorView.Handle == 0 && TryRecordClusteredLightingRust(cmd, view, invProj, invView, cameraPos))
                return;

            // C# fallback (required for game-mode VRS or when Rust is unavailable).
            int passW = _waterPlanarPassActive && _waterPlanarW > 0
                ? _waterPlanarW
                : (halfRes ? _rt.HalfRenderWidth : _rt.RenderWidth);
            int passH = _waterPlanarPassActive && _waterPlanarH > 0
                ? _waterPlanarH
                : (halfRes ? _rt.HalfRenderHeight : _rt.RenderHeight);

            var push = new ClusterPushConstants
            {
                InverseProjection = invProj,
                InverseView = invView,
                Resolution = new Vector2(passW, passH),
                Jitter = _waterPlanarPassActive ? Vector2.Zero : Renderer.CurrentJitter,
                Near = _currentNear,
                Far = _currentFar,
                GridSize = _waterPlanarPassActive ? ActiveClusterGrid : _gridSize,
                FroxelGridZ = PackVolumetricDeferredFroxelGridZ(),
                VolNear = VulkanRTManager.VolNear,
                VolFar = EffectiveVolFar(),
                EnvironmentIntensity = Renderer.LightingEnvironmentIntensityPush,
                CamPos = cameraPos,
                View = view
            };

            ImageView litView = _overrideLitColorView.Handle != 0
                ? _overrideLitColorView
                : (halfRes ? _rt.HalfLitView : _rt.RenderColorView);
            bool clearLit = halfRes || _overrideLitColorView.Handle != 0;

            if (!vrsNeeded && TryRecordDeferredNative(cmd, in push, litView, passW, passH, clearLit))
            {
                return;
            }

            var colorAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = litView,
                ImageLayout = ImageLayout.General,
                LoadOp = clearLit ? AttachmentLoadOp.Clear : AttachmentLoadOp.Load,
                StoreOp = AttachmentStoreOp.Store,
                ClearValue = clearLit
                    ? new ClearValue { Color = new ClearColorValue(0f, 0f, 0f, 1f) }
                    : default
            };

            var shadingRateAttachment = new RenderingFragmentShadingRateAttachmentInfoKHR
            {
                SType = StructureType.RenderingFragmentShadingRateAttachmentInfoKhr,
                ImageView = _rt.VRSView,
                ImageLayout = ImageLayout.General,
                ShadingRateAttachmentTexelSize = _rt.Context.VRSTexelSize
            };

            var renderingInfo = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)passW, (uint)passH)),
                LayerCount = 1,
                ColorAttachmentCount = 1,
                PColorAttachments = &colorAttachment,
                PNext = vrsNeeded ? &shadingRateAttachment : null
            };

            BeginHalRendering(cmd, &renderingInfo);
            var lightPipe = ActiveClusterLightHalPipeline;
            Hal(cmd).BindPipeline(lightPipe);

            var viewport = new Viewport(0, (float)passH, (float)passW, -(float)passH, 0, 1);
            SetViewport(cmd, in viewport);
            
            var scissor = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)passW, (uint)passH));
            SetScissor(cmd, in scissor);

            DescriptorSet* dsArr = stackalloc DescriptorSet[3];
            dsArr[0] = _clusteredGDescriptorSets[_frameIndex];
            dsArr[1] = _clusterDescriptorSets[_frameIndex];
            dsArr[2] = _shadowDescriptorSet;
            BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, lightPipe, 0, 3, dsArr);

            Hal(cmd).PushConstants(Vivid3D.Graphics.ShaderStage.Compute | Vivid3D.Graphics.ShaderStage.Fragment, 0, (uint)sizeof(ClusterPushConstants), &push);

            Hal(cmd).Draw(3, 1, 0, 0);

            Hal(cmd).EndRendering();
        }
        


        private long _lastParticleFallbackTick;
        private double _particleTimeSeconds;

        /// <returns>False when skipped (tool preview GPU still busy) — caller must not SubmitECS.</returns>
        public bool RenderECS(ECSRegistry registry, System.Collections.Generic.IReadOnlyList<int> visibleEntities, Matrix4 view, Matrix4 proj, float near, float far, bool submit = true, bool record = true, int frameIdx = -1)
        {
          //  Console.WriteLine("--- RENDER ECS START ---");
            _frameIndex = frameIdx >= 0 ? frameIdx : GameRenderer.FrameIndex;
            var cmd = ((CommandBufferVK)_halCommandBuffers[_frameIndex]).VkHandle;
            var fence = _halRenderFences[_frameIndex];
 
            // After a presentation timeout the slot fence stays unsignaled. An infinite wait
            // here freezes the editor on the next frame. Cap at 2s and skip — retry later.
            const ulong slotWaitNs = 2_000_000_000UL;

            if (_minimalToolPreview)
            {
                if (!Graphics!.IsFenceSignaled(fence)
                    || (_halComputeFences[_frameIndex] != null && !Graphics.IsFenceSignaled(_halComputeFences[_frameIndex]!)))
                {
                    return false;
                }
            }

            // Ensure previous GPU work on this slot finished. Do NOT ResetFence here — if Begin
            // fails after Reset, the fence stays unsignaled and the next Wait hangs (or races).
            // Reset immediately before SubmitECS / SubmitCompute instead.
            lock (_renderFenceHostSync[_frameIndex])
            {
                Graphics!.WaitFence(fence, slotWaitNs);
                if (!Graphics.IsFenceSignaled(fence))
                {
                    global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[VulkanRaster] RenderECS skipped — frame {_frameIndex} still in flight.");
                    return false;
                }
                CaptureCompletedOdoGpuStats(_frameIndex);
                FlushGpuCullStats(_frameIndex);
                CaptureCompletedOdoGpuProfile(_frameIndex);
                CaptureSceneGpuTimestamps(_frameIndex);
            }

            // Early shadow CB may still be in flight if the previous main record aborted after
            // SubmitEarlyShadowCb — wait before re-Begin on this slot.
            if (_halShadowFences[_frameIndex] != null)
            {
                lock (_shadowFenceHostSync[_frameIndex])
                {
                    Graphics.WaitFence(_halShadowFences[_frameIndex], slotWaitNs);
                    if (!Graphics.IsFenceSignaled(_halShadowFences[_frameIndex]!))
                    {
                        global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[VulkanRaster] RenderECS skipped — shadow slot {_frameIndex} still in flight.");
                        return false;
                    }
                }
            }

            // Wait for post-process fences when a separate PP CB is active, or on the first
            // frame after PP was active so puddle/tonemap cannot race shared HDR/instance buffers.
            bool needPpFenceWait = !_minimalToolPreview
                && (GameRenderer.Current?.NeedsSeparatePostProcessPass == true || _ppWasActiveLastFrame);
            if (needPpFenceWait)
            {
                for (int slot = 0; slot < 2; slot++)
                {
                    var ppFence = _renderContext.GetPostProcessFence(slot);
                    if (ppFence == null)
                        continue;
                    Graphics.WaitFence(ppFence, slotWaitNs);
                    if (!Graphics.IsFenceSignaled(ppFence))
                    {
                        global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[VulkanRaster] RenderECS skipped — PP slot {slot} still in flight.");
                        return false;
                    }
                }
            }
            _ppWasActiveLastFrame = GameRenderer.Current?.NeedsSeparatePostProcessPass == true;

            // Process any custom pipeline builds or deferred destroys safely here,
            // since the GPU is idle on this frame and we haven't begun recording yet.
            // Pipeline creation can synchronously compile shaders on the driver thread and was
            // previously invisible in the profiler — wrap it so a slow first-use compile shows up
            // instead of hiding inside "Unprofiled / overlap".
            ProcessPendingPipelineBuilds();

            if (!record)
            {
                // CRITICAL FIX: The GPU culling shader is baked into the command buffer and uses atomicAdd
                // on the indirect draw commands. If we replay the command buffer without clearing the instance
                // counts, it will accumulate indefinitely, dropping FPS to 20 over time.
                // We MUST upload the cached zeroed commands to the GPU before submitting!
                UploadGpuCullIndirectCommands(_frameIndex);

                // Update ResolveData uniform buffer for the current frame index
                // to keep camera matrices and uPrevViewProj up to date during cached playback!
                var zRemapResolve = new Matrix4(
                    1,  0,    0,   0,
                    0,  1,    0,   0,
                    0,  0, 0.5f,   0,
                    0,  0, 0.5f,   1
                );
                var vProjBase = proj * zRemapResolve;
                var vProj = Renderer.ApplyProjectionJitter(vProjBase, Renderer.CurrentJitter);
                var resolveData = new ResolveData
                {
                    uView = view,
                    uProjection = vProj,
                    uInverseProjection = vProj.Inverted(),
                    uPrevViewProj = _rt.PrevViewProj
                };
                _resolveDataBuffers[_frameIndex]!.Write(0, &resolveData, (ulong)sizeof(ResolveData));

                _rt.PrevViewProj = view * vProjBase;
                _rt.PrevView = view;
                _rt.PrevCamPos = view.Inverted().ExtractTranslation();

                if (submit)
                {
                    // If we submit the graphics command buffer, we MUST also submit the compute command buffer
                    // because the graphics command buffer waits on the compute semaphore.
                    SubmitComputeWithTimeline(_frameIndex);
                    // Replay early shadow CB (if recorded) so it still overlaps cluster on cache hits.
                    SubmitEarlyShadowCb(_frameIndex);
                    // Tool previews submit graphics with Waits=null (no ComputeComplete timeline).
                    // Host-wait the compute fence so cluster/cull writes are visible before raster.
                    EnsureToolPreviewComputeCompleteBeforeGraphics();

                    SubmitECS();
                }
                return true;
            }
 
            var activeLightIndices = _activeLightIndicesScratch;
            activeLightIndices.Clear();
            for (int i = 0; i < registry.EntityCount; i++)
            {
                if (registry.EntityActive[i]
                    && (registry.ComponentMask[i] & ECSRegistry.MaskLight) != 0
                    && registry.Lights[i].Intensity > 1e-5f)
                {
                    activeLightIndices.Add(i);
                }
            }

            // Scene ambient (directional light's Ambient Lighting / Ambient Color). Set per frame by every manager
            // from its own registry, so a tool preview cannot leak its ambient into the scene view.
            PublishSceneAmbient(registry.AmbientEnabled, registry.AmbientColor255);

            // Day-night / PBR sky: advance time, bake LUTs/IBL, inject Sun+Moon directionals.
            // Tool previews must not inherit SceneView's sky — Tick allocates atmosphere/cloud GPU state.
            if (!_minimalToolPreview)
            {
                long nowMs = Environment.TickCount64;
                float dt = _pbrSkyLastTickMs == 0
                    ? (1f / 60f)
                    : Math.Clamp((nowMs - _pbrSkyLastTickMs) / 1000f, 0f, 0.25f);
                _pbrSkyLastTickMs = nowMs;
                try
                {
                    TickPbrSky(dt);
                }
                catch (Exception ex)
                {
                    // IBL rebake must never skip celestial light sync (sun/shadows disappear for the frame).
                    Console.WriteLine($"[PbrSky] Tick failed: {ex.Message}");
                }
                SyncPbrSkyCelestialLights(registry, activeLightIndices);
            }

            _currentLightCount = Math.Min(activeLightIndices.Count, 16);

            RefreshVolumetricFogActive(activeLightIndices, registry);

            GatherForwardEntities(registry, visibleEntities);
            GatherTransparentUserEntities(registry, visibleEntities);
            GatherTransparentPbrEntities(registry, visibleEntities);
            GatherRefractionUserEntities(registry, visibleEntities);
            RefreshWaterSurfacesActive();
            _rasterVisibleEntitiesScratch.Clear();
            if (visibleEntities != null)
            {
                for (int i = 0; i < visibleEntities.Count; i++)
                {
                    int e = visibleEntities[i];
                    // Raytraced must remain raster-visible when LastOutputIsHybrid is false so
                    // hybrid compose can fall back; excluding them here made RT nodes invisible
                    // (outline+shadow only) while BLAS builds or TraceRays misses.
                    if (IsRasterVisibleKind(registry.Renderables[e].RenderKind)
                        && !IsDeferredVisExcluded(registry.Renderables[e]))
                    {
                        _rasterVisibleEntitiesScratch.Add(e);
                    }
                }
            }
            visibleEntities = _rasterVisibleEntitiesScratch;
            // Deferred geo only — lightmapped / MaterialForward are drawn after lighting.
            bool hasDeferredGeo = TryFindTerrainEntity(registry, out _, out _)
                || (visibleEntities != null && visibleEntities.Count > 0);
            bool hasForwardOnlyGeo = _lightmappedPbrEntities.Count > 0
                || _forwardEntities.Count > 0
                || _transparentPbrEntities.Count > 0
                || _transparentUserEntities.Count > 0;
            // Keep true when anything draws into the HDR buffer (avoids empty-viewport black
            // when a lightmapped-only scene excludes all meshes from vis/resolve).
            bool hasSceneGeo = hasDeferredGeo || hasForwardOnlyGeo || _waterSurfacesActive;

            _rt.CurrentCamPos = view.Inverted().ExtractTranslation();

            if (_rt.RenderTargetEpoch != _lastRenderTargetEpoch)
                OnRenderTargetsRecreated();
 
            // Update per-frame buffers and descriptors before recording commands
            UpdateResolveBuffers(registry, visibleEntities, view, _frameIndex);

            // Transform-patch / skipped resolve paths do not rebuild indirect commands; reset counts before cull replay.
            UploadGpuCullIndirectCommands(_frameIndex);

            ProcessPendingPipelineBuilds();

            // The depth pyramid is the previous frame, built after shading. While the camera
            // moves it does not match the new view, so occlusion stays off for that frame.
            // Leaves that were visible are still drawn on the first settled frame; the frame
            // after that is the list later frames reuse. Casters that move with a static
            // camera also bypass: the pyramid still has the mesh at its old depth.
            if (view != _prevView)
            {
                _bypassHiZFrames = HiZBypassFramesOnCameraMove;
                _prevView = view;
            }
            // Hi-Z must invalidate for any caster move (including MovementType.Static);
            // shadow maps themselves only care about ShadowDynamicPoseSerial.
            if (GameRenderer.FreezeTraditionalShadowCache
                || _shadowHiZPoseSerialSeen != GameGraph.ShadowPoseSerial)
            {
                _bypassHiZFrames = Math.Max(_bypassHiZFrames, 2);
                if (!GameRenderer.FreezeTraditionalShadowCache)
                    _shadowHiZPoseSerialSeen = GameGraph.ShadowPoseSerial;
            }

            // Late-bound render-size changes (e.g. toggling TSR) are handled in
            // OnRenderTargetsRecreated after VulkanRTManager.Resize() has already drained the GPU.
            // Fence is waited (not reset) at the top of RenderECS; reset happens in SubmitECS.
            if (_rt.RenderWidth != _lastWidth || _rt.RenderHeight != _lastHeight)
            {
                _lastWidth = _rt.RenderWidth;
                _lastHeight = _rt.RenderHeight;
                InitClusteredPipelines();
                _clusterDataValidMask = 0;
                UpdateResolveDescriptorSet(_frameIndex);
                UpdateHiZDescriptorSets();
                _bypassHiZFrames = 2;
            }
 
            // This waits on the SAME frame index's compute fence from 2 frames ago; it should
            // normally already be signaled. Profiled separately from "VK: Wait For GPU" (the
            // render fence wait above) since a slow compute queue would otherwise show up as
            // completely unaccounted time between UpdateResolveBuffers and Update Descriptors.
            lock (_computeFenceHostSync[_frameIndex])
            {
                Graphics!.WaitFence(_halComputeFences[_frameIndex]);
            }

            // 1. Assign shadow indices and upload light data
            PreUpdateShadowsECS(activeLightIndices, registry);
            _rt.UpdateLightBuffer(registry);

            // 2. Update GPU resources (descriptors)
            _rt.UpdateDescriptors();

            // Light/shadow bindings change frequently — refresh every frame when geo/shadows exist.
            // Empty viewport: skip the 32-image shadow descriptor write churn (Blender EEVEE empty-pass tip).
            UpdateClusterDescriptorSet(_frameIndex);
            if (hasSceneGeo || _shadowsDirty[_frameIndex])
                UpdateShadowDescriptors(_frameIndex);
            else
                UpdateCloudShadowDescriptors(_frameIndex);
            if (_volumetricFogActiveThisFrame || _volFroxelClearPending || _volHistoryValid)
            {
                UpdateVolumetricDescriptorSet(_frameIndex);
                UpdateVolumetricIntegrateDescriptorSet(_frameIndex);
                UpdateVolumetricBlurDescriptorSet(_frameIndex);
                UpdateVolumetricLightDescriptorSet(_frameIndex);
            }

            UpdateStaticRasterDescriptors(_frameIndex);

            // Adjust projection for Vulkan: OpenGL is [-1, 1] Z, Vulkan is [0, 1] Z.
            // Also flip Y to match Vulkan coordinate system (Y down)
            var zRemap = new Matrix4(
                1,  0,    0,   0,
                0,  1,    0,   0,
                0,  0, 0.5f,   0,
                0,  0, 0.5f,   1
            );
            var vulkanProjBase = proj * zRemap;
            var vulkanProj = Renderer.ApplyProjectionJitter(vulkanProjBase, Renderer.CurrentJitter);
            var invProj = vulkanProj.Inverted();
            var invView = view.Inverted();
            _fluxViewFocalPx = Math.Max(1f, 0.5f * Math.Max(1f, _rt.RenderHeight) * Math.Abs(vulkanProj.M22));
            _fluxViewCamera = new Vector4(invView.ExtractTranslation(), 0.05f);
            _rt.CurrentCamPos = invView.ExtractTranslation();

            // Pre-compute the non-jittered cull projection here so it is available for
            // the ODO cull pass that runs on the async compute queue (before the graphics
            // command buffer is even started).
            var cullVulkanProj = view * vulkanProjBase;

            var computeCmd = ((CommandBufferVK)_halComputeCommandBuffers[_frameIndex]).VkHandle;

            Hal(computeCmd).Begin();

            // Clear-sky SH diffuse (PBR sky) — same CB as cluster cull; no QueueWaitIdle.
            if (!_minimalToolPreview)
                RecordPbrSkyDiffuseSh(computeCmd);

            // Cluster AABBs read Near/Far from these fields. They used to be latched at the
            // end of the previous frame, so the first compute (default far = 1000) was cached
            // under this frame's real far plane and never rebuilt until the view changed
            // (LMB orbit). Latch before the dispatch so the first frame matches the camera.
            _currentNear = near;
            _currentFar = far;
            _currentView = view;
            _currentProj = proj;

            uint clusterLightHash = ComputeActiveLightHash(registry, activeLightIndices);
            if (hasSceneGeo && !CanSkipClusterCompute(_frameIndex, view, vulkanProj, near, far, clusterLightHash))
            {
                RenderClusteredLightingECSCompute(computeCmd, _frameIndex, view, proj, vulkanProj, invProj, invView, invView.ExtractTranslation());
                CommitClusterComputeCache(_frameIndex, view, vulkanProj, near, far, clusterLightHash);
            }

            // ODO cull runs on the async compute queue so the GPU can overlap it with the
            // previous frame's graphics work.  All ODO buffers are created with concurrent
            // sharing (VulkanBuffer auto-detects differing queue families), and SubmitECS
            // waits on the timeline semaphore at DrawIndirectBit + VertexInput before the
            // rasterizer consumes the cull results.
            if (HasOdoCandidates)
            {
                BeginOdoGpuTimestampPass(computeCmd, _frameIndex);
                DispatchOdoCullPass(computeCmd, _frameIndex, (uint)_odoCandidateList.Count, cullVulkanProj);
                EndOdoGpuTimestampPass(computeCmd, _frameIndex);
            }

            Hal(computeCmd).End();

            SubmitComputeWithTimeline(_frameIndex);
            // Embedded previews do not wait on ComputeComplete at SubmitECS. Without a host
            // wait here, orbit rebuilds cluster cull on the compute queue while graphics races
            // it — on many GPUs that hangs until TDR (~2–5s), i.e. ~1 preview frame / few seconds
            // while the editor UI keeps running at full speed on the other queue.
            EnsureToolPreviewComputeCompleteBeforeGraphics();

            // Early traditional shadows on a dedicated pool/CB. Worker records+submits while
            // this thread prepares MSAA/overlay resources (same-queue FIFO vs cluster compute).
            // Full casters (LM statics included) for deferred dynamics; LM receive rebuilds later.
            _shadowLightIndicesThisFrame = activeLightIndices;
            _shadowRegistryThisFrame = registry;
            _clusterDispatchThisFrame = false;
            _fluxDirectionalDeferred = false;
            _vsmMarkReady = false;
            _excludeLightmappedShadowCasters = false;
            _shadowCasterListFrame = -1;
            _earlyShadowSubmittedThisFrame = false;
            _earlySkinDoneThisFrame = false;
            // No CastShadows lights → skip early CB entirely (was still GPU-skinning every
            // skeletal for a no-op shadow pass; main CB skins once for visibility).
            bool anyShadowCastingLight = RegistryHasShadowCastingLight(registry, activeLightIndices);
            bool canEarlyShadows = anyShadowCastingLight
                && SignalRasterFinishedSemaphore
                && !_minimalToolPreview
                && hasSceneGeo
                && _halShadowCommandBuffers[_frameIndex] != null;

            EngineJobSystem.JobHandle earlyShadowJob = default;
            bool earlyShadowAsync = false;
            if (canEarlyShadows && EngineSettings.RenderJobsEnabled)
            {
                float snapNear = near;
                float snapFar = far;
                Matrix4 snapView = view;
                Matrix4 snapProj = proj;
                earlyShadowJob = EngineJobSystem.Schedule(() =>
                    RecordAndSubmitEarlyShadowCb(registry, activeLightIndices, snapNear, snapFar, snapView, snapProj));
                earlyShadowAsync = true;
            }
            else if (canEarlyShadows)
            {
                RecordAndSubmitEarlyShadowCb(registry, activeLightIndices, near, far, view, proj);
            }
            else
            {
                _shadowCbRecorded[_frameIndex] = false;
            }

            EnsureSceneMsaaVisPipelines();
            if (!_graphicsCbRecording)
            {
                EnsureOverlayMsaaResources();
                EnsureTerrainMsaaResources();
                EnsureForwardMsaaResources();
                EnsureRefractionGrabResources();
                EnsureWaterPlanarResources();
                // RT Water TraceRays writes both maps at one launch size — must recreate
                // matching equal-size targets before the CB records (PrepareRtWaterTargets
                // cannot allocate while _graphicsCbRecording).
                if (WantsRtWater)
                    EnsureWaterPlanarResourcesForRt();
            }

            if (earlyShadowAsync)
            {
                try
                {
                    earlyShadowJob.Complete();
                }
                catch
                {
                    _shadowCbRecorded[_frameIndex] = false;
                    _earlyShadowSubmittedThisFrame = false;
                    _earlySkinDoneThisFrame = false;
                    throw;
                }
            }

            _graphicsCbRecording = true;
            try
            {
            Hal(cmd).Begin();
            ResetSceneGpuQueries(cmd);
            // Raster skinning runs on the graphics queue (same CB as visibility + VSM shadows)
            // so skinned SSBO writes are visible without cross-queue sync. Async-compute skinning
            // was introduced during the render-graph work and broke skeletal draws on some paths.
            // When early shadow CB already skinned, skip — same-queue FIFO makes writes visible.
            if (!_earlySkinDoneThisFrame && RegistryHasSkeletalRenderables(registry))
            {
                // Never copy skinned verts to CPU here — that is a multi‑MB stall every frame
                // on dense FPS arms. On-demand pick uses RefreshSkeletalPickCacheForPick.
                _rt.RecordRasterSkeletalSkinning(cmd, registry, _frameIndex, copyPickReadback: false);

                RefreshSkeletalInstanceVertexAddresses(registry);
                UploadResolveTransformPatchesForRecording();

                VulkanSync.MemoryBarrier(_vk, cmd,
                    AccessFlags.ShaderWriteBit,
                    AccessFlags.ShaderReadBit | AccessFlags.VertexAttributeReadBit,
                    srcStageOverride: PipelineStageFlags2.ComputeShaderBit,
                    dstStageOverride: PipelineStageFlags2.VertexAttributeInputBit
                        | PipelineStageFlags2.VertexShaderBit
                        | PipelineStageFlags2.FragmentShaderBit
                        | PipelineStageFlags2.ComputeShaderBit);
            }
            //global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[VulkanRaster] Recording CMD: {cmd.Handle:X}");

            _currentNear = near;
            _currentFar = far;
            _currentView = view;
            _currentProj = proj;

            // Render graph compilation removed — it was inserting ALL barriers as a single
            // upfront batch before any passes ran, which broke image layout tracking for all
            // G-buffer resources. Passes use their own manual TransitionTrackedLayout calls.

            bool minimalPreview = _minimalToolPreview;

            // Traditional shadows: either already submitted on the early CB (overlap with cluster),
            // or recorded here for tool previews / sync-disabled paths.
            _vsmMarkReady = false;
            if (!_earlyShadowSubmittedThisFrame && !_minimalToolPreview && hasSceneGeo)
            {
                _excludeLightmappedShadowCasters = false;
                _shadowCasterListFrame = -1;
                RenderShadowsECS(cmd, activeLightIndices, registry);
            }
            else if (_earlyShadowSubmittedThisFrame)
                WriteSceneGpuSpan(cmd, SceneGpuStamp.CsmStart, SceneGpuStamp.CsmEnd);
            UpdateShadowDescriptors(_frameIndex);
            _rt.UpdateLightBuffer(registry);

            // Direct planar water frames — skipped when RT Water will fill reflect/refract.
            bool skipPlanarForRtWater = !minimalPreview && WantsRtWater;
            if (!minimalPreview && hasSceneGeo && _waterSurfacesActive && !skipPlanarForRtWater)
            {
                try
                {
                    RecordWaterPlanarFrames(
                        cmd, registry, visibleEntities,
                        view, proj, vulkanProj, vulkanProjBase, near, far);
                }
                catch (Exception ex)
                {
                    global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[VulkanRaster] Water planar frames skipped: {ex.Message}");
                    _waterPlanarFramesValid = false;
                    _waterPlanarPassActive = false;
                    _overrideLitColorView = default;
                }
            }
            else
            {
                WriteSceneGpuSpan(cmd, SceneGpuStamp.WaterReflectStart, SceneGpuStamp.WaterReflectEnd);
                WriteSceneGpuSpan(cmd, SceneGpuStamp.WaterRefractStart, SceneGpuStamp.WaterRefractEnd);
            }

            if (hasDeferredGeo)
            {
            // Render Visibility Buffer

            // Transition depth from ShaderReadOnly (end-of-frame state from previous frame's skybox/HiZ pass)
            // to DepthStencilAttachmentOptimal so the visibility pass can write to it.
            TransitionTrackedLayout(cmd, _rt.MainDepthImage, Format.D32Sfloat, ref _mainDepthLayout,
                ImageLayout.DepthStencilAttachmentOptimal, ImageAspectFlags.DepthBit);

            WriteSceneGpuStamp(cmd, SceneGpuStamp.VisStart);
            RenderVisBufferECS(cmd, registry, visibleEntities, view, proj, vulkanProj, cullVulkanProj);
            WriteSceneGpuStamp(cmd, SceneGpuStamp.VisEnd);
            if (_fluxDirectionalDeferred && _shadowRegistryThisFrame != null && _shadowLightIndicesThisFrame != null)
            {
                _fluxDirectionalDeferred = false;
                if (!_clusterDispatchThisFrame)
                    WriteFluxWins(_frameIndex, 0);
                RenderDirectionalClipmaps(cmd, _shadowRegistryThisFrame, _shadowLightIndicesThisFrame);
            }

            // Resolve Pass
            WriteSceneGpuStamp(cmd, SceneGpuStamp.ResolveStart);
            RenderResolveECS(cmd, registry, visibleEntities, view, proj, vulkanProj);
            WriteSceneGpuStamp(cmd, SceneGpuStamp.ResolveEnd);

            // Terrain can finish before GTAO. GTAO is only sampled by deferred lighting —
            // keep VSM / clouds / volumetrics / bloom off the GTAO critical path (ACE-style
            // dependency thinning on the graphics queue).
            bool terrainHalfResResolve = GameRenderer.HalfResResolve && GameRenderer.HalfResShading && _gbufferUpsampleReady && !_rt.HasSceneMsaa;
            RenderTerrainPass(cmd, registry, view, proj, vulkanProj, terrainHalfResResolve);

            // Vol off: do not touch froxel layouts every frame (was a free barrier on the graphics queue).
            // Placeholders stay ShaderReadOnly from allocate/clear.

            // G-buffer samplers must be updated before any pass binds _clusteredGDescriptorSets this frame.
            UpdateClusteredGDescriptors(_frameIndex);

            if (!minimalPreview && !Renderer.EmissiveBloomDebugViewActive)
                RecordCloudPrepare(cmd);

            if (!minimalPreview && UseVirtualShadowMaps && _vsmShadowLightCount > 0)
            {
                RenderVsmPipelineECS(cmd, registry, activeLightIndices, invProj, invView, Renderer.CurrentJitter);
                UpdateVsmShadowDescriptors(_frameIndex);
            }

            if (!minimalPreview && _volumetricFogActiveThisFrame)
            {
                // Froxels must use the unjittered camera — TAA Halton on proj made the
                // volume jump every frame while RMB held (continuous renders, zero look delta).
                var volInvProj = vulkanProjBase.Inverted();
                RenderVolumetricFogECS(cmd, view, proj, vulkanProjBase, volInvProj, invView, invView.ExtractTranslation());
            }
            else
            {
                _volCameraCutThisFrame = false;
                if (!minimalPreview && Renderer.EnableVolumetricFog
                    && (_volFroxelClearPending || _volHistoryValid))
                    ClearVolumetricFroxels(cmd);
            }

            if (!minimalPreview && ShouldRunEmissiveBloom())
            {
                RenderBloomPrefilterAndBlurPass(cmd);
            }

            // GTAO last before deferred — only lighting samples it.
            if (!minimalPreview)
                RenderGtao(cmd, invProj);
            else
                ClearGtaoNeutral(cmd);

            if (!minimalPreview)
                DispatchVRS(cmd);

            WriteSceneGpuStamp(cmd, SceneGpuStamp.DeferredStart);
            RenderClusteredLightingECSShading(cmd, view, proj, vulkanProj, invProj, invView, invView.ExtractTranslation());
            WriteSceneGpuStamp(cmd, SceneGpuStamp.DeferredEnd);
            bool lightingUpsample = !minimalPreview && GameRenderer.HalfResShading && _halfResPipelinesReady;
            if (lightingUpsample)
            {
                RenderHalfResLightingUpsample(cmd);
            }

            RenderForwardPass(cmd, registry, view, vulkanProj);

            // Bloom composite is deferred until after sky/water (and after hybrid RT when used).
            // Applying it here was overwritten by skybox / water / ComposeHybrid.

            if (!minimalPreview && !Renderer.EmissiveBloomDebugViewActive)
                RecordCloudRaymarch(cmd, view, vulkanProj, invView, near, far);
            }
            else if (hasForwardOnlyGeo || _waterSurfacesActive)
            {
                // Lightmapped / forward-only scene: no vis/resolve/deferred, but still draw into HDR.
                WriteSceneGpuSpan(cmd, SceneGpuStamp.DeferredStart, SceneGpuStamp.DeferredEnd);
                ClearHdrAndDepthForForwardOnly(cmd);
                if (_rt.FroxelImage.Handle != 0)
                    TransitionTrackedLayout(cmd, _rt.FroxelImage, Format.R16G16B16A16Sfloat, ref _froxelImageLayout, ImageLayout.ShaderReadOnlyOptimal);
                RenderForwardPass(cmd, registry, view, vulkanProj);
            }
            else
            {
                // Empty editor viewport: skip vis/resolve/GTAO/deferred/particles/clouds.
                // Those full-screen passes were GPU-syncing SceneView (and the whole editor) to ~60 FPS.
                WriteSceneGpuSpan(cmd, SceneGpuStamp.DeferredStart, SceneGpuStamp.DeferredEnd);
                ClearEmptyViewportTargets(cmd);
                TransitionTrackedLayout(cmd, _rt.FroxelImage, Format.R16G16B16A16Sfloat, ref _froxelImageLayout, ImageLayout.ShaderReadOnlyOptimal);
            }

            // Minimal tool preview: leave clear color (no PBR sky / IBL skybox).
            if (!minimalPreview && !Renderer.EmissiveBloomDebugViewActive)
            {
                // Scene reload can dispose IBL after the last static-descriptor flush; catch that
                // before vkCmdDraw samples uSkybox.
                EnsureSkyboxDescriptorsMatchEnvironment(_frameIndex);
                if (_rasterDescriptorDirty[_frameIndex].HasFlag(RasterDescriptorDirty.Skybox))
                {
                    UpdateSkyboxDescriptors(_frameIndex);
                    _rasterDescriptorDirty[_frameIndex] &= ~RasterDescriptorDirty.Skybox;
                }
                RenderSkybox(cmd, vulkanProj, view);
                // Editor floor grid is centered at world origin — hide in Play so a bad
                // camera pose is not mistaken for "standing on a white floor outside".
                if (!ProjectInfo.IsPlaySession)
                    RenderGrid(cmd, vulkanProj, view);
                TransitionTrackedLayout(cmd, _rt.MainDepthImage, Format.D32Sfloat, ref _mainDepthLayout, ImageLayout.ShaderReadOnlyOptimal, ImageAspectFlags.DepthBit);
            }

            if (!minimalPreview && !Renderer.EmissiveBloomDebugViewActive)
                RecordCloudComposite(cmd);

            if (!minimalPreview && !Renderer.EmissiveBloomDebugViewActive)
                RecordEpipolarShafts(cmd, registry, view, vulkanProj, invView, invProj, near, far);

            // Late shadow apply so bloom/skybox cannot overwrite cookies (particles run after this).
            if (!minimalPreview && !Renderer.EmissiveBloomDebugViewActive)
                RecordCloudShadowApply(cmd, invView, invProj, near, far);

            // Refraction writes the distorted pre-transparency HDR (no alpha overlay).
            // Transparent Path without refraction still alpha-blends last.
            if (hasSceneGeo)
                RenderRefractionUserMaterials(cmd, registry, view, vulkanProj);

            if (hasSceneGeo)
                RenderTransparentUserMaterials(cmd, registry, view, vulkanProj);

            // Water before particles: plane depth-writes and rain streaks composite over it.
            // RT Water defers the draw until after TraceRays fills reflect/refract maps.
            if (!(_deferWaterDrawForRt && WantsRtWater))
                RenderWaterSurfaces(cmd, registry, view, vulkanProj);

            // After sky + clouds + water: draw particles into raster HDR, or defer draws to the RT
            // hybrid pass when RT nodes are active (compose would otherwise erase them).
            if ((!minimalPreview || _enableParticles) && _particleSystem != null)
            {
                try
                {
                    RenderGpuParticles(cmd, view, vulkanProj, invView, registry);
                }
                catch (Exception ex)
                {
                    // Missing/default particle sprites must not black out the whole frame.
                    global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[VulkanRaster] GPU particles skipped: {ex.Message}");
                }
            }

            // Emissive bloom halo must land after sky/water replace background pixels.
            // When hybrid RT will rebuild HybridHdr (+ RT water), composite there instead
            // so this pass is not wiped by ComposeHybrid / deferred water.
            if (!minimalPreview && ShouldRunEmissiveBloom() && !ShouldDeferBloomCompositeToHybrid())
                RenderBloomCompositePass(cmd);

            // Selection outline on HDR, then ACES, then gizmos on SDR.
            // When a Vulkan post-process (motion blur, SSR, DoF, …) will rebuild SDR on the
            // separate PP command buffer, skip raster tonemap/gizmos here. SceneView blits
            // MainSdr without waiting for PP; at high FPS it almost always sampled the
            // pre-PP tonemap and motion blur looked like a no-op (debug modes still "worked"
            // because they replace the image with something obviously different when PP lands).
            bool deferSdrToPostProcess = ShouldDeferToneMapToPostProcess();

            // Selection outline is neon-green on HDR. When bloom/anamorphic PP runs, that
            // outline must NOT be in the HDR buffer yet or KinoStreak smears it into
            // full-width green bands. Defer outline to RenderToneMapAfterPostProcessing
            // (same as gizmos) whenever SDR/tonemap is deferred for the PP path.
            if (!minimalPreview && !Renderer.EmissiveBloomDebugViewActive)
            {
                var outlineIds = ((uint)_frameIndex < (uint)_outlineEntitySnapshots.Length)
                    ? _outlineEntitySnapshots[_frameIndex]
                    : null;
                if (outlineIds != null && outlineIds.Count > 0)
                {
                    _outlineView = view;
                    _outlineProj = proj;
                    if (!deferSdrToPostProcess)
                    {
                        RecordSelectionOutlinePass?.Invoke(cmd, view, proj, _frameIndex, outlineIds);
                    }
                }
            }

            // ACES film curve is only applied by the ACES Tone Mapping PP. Without it,
            // write a linear HDR→present resolve so MainSdr stays valid for SceneView.
            if (!deferSdrToPostProcess)
                RenderToneMapPass(cmd, applyAces: false);

            // Gizmos: SceneView skips when bloom-debug. Minimal tool previews (Particle FX)
            // still need Translate/Rotate overlays — CaptureGizmoDraws already fills snapshots.
            if (!Renderer.EmissiveBloomDebugViewActive)
            {
                if (!minimalPreview && deferSdrToPostProcess)
                {
                    // PP path re-tonemaps then draws gizmos via RenderToneMapAfterPostProcessing.
                    _gizmoView = view;
                    _gizmoProj = vulkanProj;
                    _gizmoMatricesValid = true;
                }
                else
                {
                    RenderGizmo(cmd, vulkanProj, view);
                    if (!minimalPreview)
                        RenderSceneNotes(cmd, vulkanProj, view);
                }
            }

            // Ensure HDR color output is readable by the UI blit (Draw2D samples this image)
            var uiColorBarrier = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                SrcAccessMask = AccessFlags.ColorAttachmentWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit,
                OldLayout = ImageLayout.General,
                NewLayout = ImageLayout.General,
                Image = _rt.RenderColorImage,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };
            Hal(cmd).TransitionImage((nint)(long)_rt.RenderColorImage.Handle, Vivid3D.Graphics.ResourceState.General, Vivid3D.Graphics.ResourceState.General);
            _renderColorLayout = ImageLayout.General;

            // Final MainSdr this frame (no deferred PP) — snapshot into UiStable ring in-CB.
            if (!deferSdrToPostProcess)
                _rt.RecordUiStablePublishIfPending(cmd);

            Hal(cmd).End();
            }
            catch
            {
                // Aborted mid-record: leave CB reset so the next frame can Begin cleanly.
                try
                {
                    var graphicsCb = (CommandBufferVK)_halCommandBuffers[_frameIndex];
                    if (graphicsCb.IsRecording)
                        graphicsCb.End();
                }
                catch
                {
                    try
                    {
                        var handle = ((CommandBufferVK)_halCommandBuffers[_frameIndex]).VkHandle;
                        _vk.ResetCommandBuffer(handle, CommandBufferResetFlags.None);
                    }
                    catch { /* best-effort */ }
                }
                throw;
            }
            finally
            {
                _graphicsCbRecording = false;
            }

            // Store the camera without this frame's sub-pixel jitter: motion vectors are the
            // difference against it, and jitter must not read as scene motion.
            _rt.PrevViewProj = view * vulkanProjBase;
            _rt.PrevView = view;
            _rt.PrevCamPos = invView.ExtractTranslation();

            if (submit)
            {
                SubmitECS();
            }

            if (_bypassHiZFrames > 0)
            {
                _bypassHiZFrames--;
            }
            return true;
        }

        /// <summary>
        /// When raster will not wait on the compute timeline at submit time, finish compute on
        /// the host before recording/submitting graphics so dual-queue memory is ordered.
        /// </summary>
        private void EnsureToolPreviewComputeCompleteBeforeGraphics()
        {
            if (SignalRasterFinishedSemaphore && !_minimalToolPreview)
                return;
            if (_halComputeFences[_frameIndex] == null || Graphics == null)
                return;

            lock (_computeFenceHostSync[_frameIndex])
                Graphics.WaitFence(_halComputeFences[_frameIndex]);
        }

        /// <summary>
        /// Submit the early traditional-shadow CB with no ComputeComplete wait so it overlaps
        /// cluster cull on the async compute queue. Same-queue FIFO still orders it before the
        /// main raster CB; the shadow fence covers abort-before-main-submit reuse.
        /// </summary>
        /// <summary>
        /// Record + submit the early shadow CB (dedicated pool). Safe to run on an
        /// <see cref="EngineJobSystem"/> worker while the main record thread prepares MSAA resources.
        /// </summary>
        private static bool RegistryHasShadowCastingLight(ECSRegistry registry, List<int> lightIndices)
        {
            if (lightIndices == null || lightIndices.Count == 0)
                return false;
            for (int i = 0; i < lightIndices.Count; i++)
            {
                var light = registry.Lights[lightIndices[i]];
                if (light.CastShadows && light.ShadowMapIdx >= 0)
                    return true;
            }
            return false;
        }

        private void RecordAndSubmitEarlyShadowCb(
            ECSRegistry registry,
            List<int> activeLightIndices,
            float near,
            float far,
            Matrix4 view,
            Matrix4 proj)
        {
            var shadowCmd = ((CommandBufferVK)_halShadowCommandBuffers[_frameIndex]).VkHandle;
            Hal(shadowCmd).Begin();
            try
            {
                // Defensive: caller should skip when no casting lights; never skin for a no-op.
                bool needShadows = RegistryHasShadowCastingLight(registry, activeLightIndices);
                if (needShadows && RegistryHasSkeletalRenderables(registry))
                {
                    // Never GPU→CPU pick readback on the shadow skin pass (doubled the stall).
                    _rt.RecordRasterSkeletalSkinning(shadowCmd, registry, _frameIndex, copyPickReadback: false);
                    RefreshSkeletalInstanceVertexAddresses(registry);
                    UploadResolveTransformPatchesForRecording();
                    VulkanSync.MemoryBarrier(_vk, shadowCmd,
                        AccessFlags.ShaderWriteBit,
                        AccessFlags.ShaderReadBit | AccessFlags.VertexAttributeReadBit,
                        srcStageOverride: PipelineStageFlags2.ComputeShaderBit,
                        dstStageOverride: PipelineStageFlags2.VertexAttributeInputBit
                            | PipelineStageFlags2.VertexShaderBit
                            | PipelineStageFlags2.FragmentShaderBit
                            | PipelineStageFlags2.ComputeShaderBit);
                    _earlySkinDoneThisFrame = true;
                }

                _currentNear = near;
                _currentFar = far;
                _currentView = view;
                _currentProj = proj;
                if (needShadows)
                    RenderShadowsECS(shadowCmd, activeLightIndices, registry);
                UpdateShadowDescriptors(_frameIndex);
                _rt.UpdateLightBuffer(registry);
                Hal(shadowCmd).End();
                _shadowCbRecorded[_frameIndex] = true;
                SubmitEarlyShadowCb(_frameIndex);
                _earlyShadowSubmittedThisFrame = true;
            }
            catch
            {
                try
                {
                    var shadowCb = (CommandBufferVK)_halShadowCommandBuffers[_frameIndex];
                    if (shadowCb.IsRecording)
                        shadowCb.End();
                }
                catch
                {
                    try
                    {
                        var handle = ((CommandBufferVK)_halShadowCommandBuffers[_frameIndex]).VkHandle;
                        _vk.ResetCommandBuffer(handle, CommandBufferResetFlags.None);
                    }
                    catch { /* best-effort */ }
                }
                _shadowCbRecorded[_frameIndex] = false;
                _earlyShadowSubmittedThisFrame = false;
                _earlySkinDoneThisFrame = false;
                throw;
            }
        }

        private void SubmitEarlyShadowCb(int frameIdx)
        {
            if ((uint)frameIdx >= (uint)_shadowCbRecorded.Length || !_shadowCbRecorded[frameIdx])
                return;
            if (Graphics == null || _halShadowCommandBuffers[frameIdx] == null)
                return;

            if (_halShadowFences[frameIdx] != null)
            {
                lock (_shadowFenceHostSync[frameIdx])
                    Graphics.ResetFence(_halShadowFences[frameIdx]);
            }

            Graphics.Submit(new Vivid3D.Graphics.SubmitInfo
            {
                CommandBuffer = _halShadowCommandBuffers[frameIdx],
                Queue = Vivid3D.Graphics.QueueKind.Graphics,
                CpuFence = _halShadowFences[frameIdx],
                Waits = null,
                Signals = null
            });
        }

        private void SubmitComputeWithTimeline(int frameIdx)
        {
            // Embedded tool previews must not touch the shared SceneView FrameSync timeline.
            // Waiting on RasterComplete here while SubmitECS (SignalRasterFinishedSemaphore=false)
            // never signals that timeline leaves the compute CPU fence unsignaled for seconds —
            // IsIsolatedPreviewBusy then blocks orbit to ~1 frame every few seconds.
            if (Graphics != null && _halComputeFences[frameIdx] != null)
            {
                lock (_computeFenceHostSync[frameIdx])
                    Graphics.ResetFence(_halComputeFences[frameIdx]);
            }

            if (!SignalRasterFinishedSemaphore || _minimalToolPreview)
            {
                if (Graphics != null && _halComputeFences[frameIdx] != null)
                {
                    Graphics.Submit(new Vivid3D.Graphics.SubmitInfo
                    {
                        CommandBuffer = _halComputeCommandBuffers[frameIdx],
                        Queue = Vivid3D.Graphics.QueueKind.Compute,
                        CpuFence = _halComputeFences[frameIdx],
                        Waits = null,
                        Signals = null
                    });
                }
                else
                {
                    _rt.Context.SafeSubmitCompute(
                        ((CommandBufferVK)_halComputeCommandBuffers[frameIdx]).VkHandle,
                        _computeFences[frameIdx],
                        ReadOnlySpan<SemaphoreSubmitInfo>.Empty,
                        ReadOnlySpan<SemaphoreSubmitInfo>.Empty);
                }
                return;
            }

            var sync = _rt.Context.FrameSync;
            var halSync = Graphics?.FrameSync;
            ulong signal = halSync?.AllocateSignalValue() ?? sync.AllocateSignalValue();
            if (halSync != null)
                halSync.SetComputeComplete(frameIdx, signal);
            else
                sync.SetComputeComplete(frameIdx, signal);

            // Froxel / shared compute volumes are single-buffered. Wait until the other frame's
            // graphics finished sampling them (skybox + deferred) or god-rays flicker every frame.
            int otherIdx = frameIdx ^ 1;
            ulong otherRaster = halSync?.RasterComplete(otherIdx) ?? sync.RasterComplete(otherIdx);

            if (Graphics != null && halSync != null)
            {
                Vivid3D.Graphics.SubmitWait[]? waits = otherRaster == 0
                    ? null
                    : new[]
                    {
                        new Vivid3D.Graphics.SubmitWait
                        {
                            Timeline = halSync.Semaphore,
                            Value = otherRaster,
                            WaitStages = Vivid3D.Graphics.PipelineStageMask.ComputeShader
                        }
                    };

                Graphics.Submit(new Vivid3D.Graphics.SubmitInfo
                {
                    CommandBuffer = _halComputeCommandBuffers[frameIdx],
                    Queue = Vivid3D.Graphics.QueueKind.Compute,
                    CpuFence = _halComputeFences[frameIdx],
                    Waits = waits,
                    Signals = new[]
                    {
                        new Vivid3D.Graphics.SubmitSignal { Timeline = halSync.Semaphore, Value = signal }
                    }
                });
                return;
            }

            Span<SemaphoreSubmitInfo> waitInfos = stackalloc SemaphoreSubmitInfo[1];
            int waitCount = 0;
            if (otherRaster != 0)
            {
                waitInfos[waitCount++] = VulkanFrameSync.TimelineWait(
                    sync.TimelineSemaphore,
                    otherRaster,
                    PipelineStageFlags2.ComputeShaderBit);
            }

            ReadOnlySpan<SemaphoreSubmitInfo> signalInfos = stackalloc SemaphoreSubmitInfo[]
            {
                VulkanFrameSync.TimelineSignal(sync.TimelineSemaphore, signal),
            };
            _rt.Context.SafeSubmitCompute(
                ((CommandBufferVK)_halComputeCommandBuffers[frameIdx]).VkHandle,
                _computeFences[frameIdx],
                waitCount > 0 ? waitInfos.Slice(0, waitCount) : ReadOnlySpan<SemaphoreSubmitInfo>.Empty,
                signalInfos);
        }

        public void SubmitECS()
        {
            var fence = _renderFences[_frameIndex];
            var sync = _rt.Context.FrameSync;
            var timeline = sync.TimelineSemaphore;
            var halSync = Graphics?.FrameSync;

            if (Graphics != null && _halRenderFences[_frameIndex] != null)
            {
                lock (_renderFenceHostSync[_frameIndex])
                    Graphics.ResetFence(_halRenderFences[_frameIndex]);
            }

            // Embedded previews (SignalRasterFinishedSemaphore=false): CPU fence only.
            // Never wait/signal/zero the shared FrameSync slots — that races SceneView and
            // makes PBR sky / god-rays flicker between frame buffers.
            if (!SignalRasterFinishedSemaphore)
            {
                if (Graphics != null && _halRenderFences[_frameIndex] != null)
                {
                    Graphics.Submit(new Vivid3D.Graphics.SubmitInfo
                    {
                        CommandBuffer = _halCommandBuffers[_frameIndex],
                        Queue = Vivid3D.Graphics.QueueKind.Graphics,
                        CpuFence = _halRenderFences[_frameIndex],
                        Waits = null,
                        Signals = null
                    });
                }
                else
                {
                    _rt.Context.SafeSubmit(
                        ((CommandBufferVK)_halCommandBuffers[_frameIndex]).VkHandle,
                        fence,
                        ReadOnlySpan<SemaphoreSubmitInfo>.Empty,
                        ReadOnlySpan<SemaphoreSubmitInfo>.Empty);
                }
                return;
            }

            if (Graphics != null && halSync != null)
            {
                ulong computeValueHal = halSync.ComputeComplete(_frameIndex);

                var waitList = new List<Vivid3D.Graphics.SubmitWait>(1);
                if (computeValueHal != 0)
                {
                    waitList.Add(new Vivid3D.Graphics.SubmitWait
                    {
                        Timeline = halSync.Semaphore,
                        Value = computeValueHal,
                        WaitStages = Vivid3D.Graphics.PipelineStageMask.ComputeShader |
                                     Vivid3D.Graphics.PipelineStageMask.DrawIndirect |
                                     Vivid3D.Graphics.PipelineStageMask.VertexInput |
                                     Vivid3D.Graphics.PipelineStageMask.VertexShader |
                                     Vivid3D.Graphics.PipelineStageMask.FragmentShader
                    });
                }
                // FSR cross-slot Present waits removed — GameRenderer drains both FSR fences
                // on the CPU while Upscaling==FSR3 (Release hung on GPU Present waits).

                ulong rasterSignal = halSync.AllocateSignalValue();
                halSync.SetRasterComplete(_frameIndex, rasterSignal);
                var signals = new[]
                {
                    new Vivid3D.Graphics.SubmitSignal { Timeline = halSync.Semaphore, Value = rasterSignal }
                };

                Graphics.Submit(new Vivid3D.Graphics.SubmitInfo
                {
                    CommandBuffer = _halCommandBuffers[_frameIndex],
                    Queue = Vivid3D.Graphics.QueueKind.Graphics,
                    CpuFence = _halRenderFences[_frameIndex],
                    Waits = waitList.Count > 0 ? waitList.ToArray() : null,
                    Signals = signals
                });
                return;
            }

            // Up to: same-slot compute + other-slot presentation (FSR reads shared color/velocity/depth).
            Span<SemaphoreSubmitInfo> waitInfos = stackalloc SemaphoreSubmitInfo[2];
            int waitCount = 0;
            ulong computeValue = sync.ComputeComplete(_frameIndex);
            if (computeValue != 0)
            {
                waitInfos[waitCount++] = VulkanFrameSync.TimelineWait(
                    timeline,
                    computeValue,
                    PipelineStageFlags2.ComputeShaderBit |
                    PipelineStageFlags2.DrawIndirectBit |
                    PipelineStageFlags2.VertexInputBit |
                    PipelineStageFlags2.VertexShaderBit |
                    PipelineStageFlags2.FragmentShaderBit);
            }

            // FSR cross-slot Present waits removed — CPU drains both FSR fences while FSR3 is on.

            ulong rasterSignalVk = sync.AllocateSignalValue();
            sync.SetRasterComplete(_frameIndex, rasterSignalVk);
            Span<SemaphoreSubmitInfo> signalInfos = stackalloc SemaphoreSubmitInfo[]
            {
                VulkanFrameSync.TimelineSignal(timeline, rasterSignalVk),
            };

            _rt.Context.SafeSubmit(
                ((CommandBufferVK)_halCommandBuffers[_frameIndex]).VkHandle,
                fence,
                waitInfos.Slice(0, waitCount),
                signalInfos);
        }

        public void WaitForFrameGpuComplete(int frameIdx)
        {
            WaitForFrameGpuComplete(frameIdx, ulong.MaxValue);
        }

        /// <summary>False when a fence does not signal before <paramref name="timeoutNs"/>.</summary>
        public bool WaitForFrameGpuComplete(int frameIdx, ulong timeoutNs)
        {
            if ((uint)frameIdx >= (uint)_halRenderFences.Length)
                return true;
            if (_halRenderFences[frameIdx] != null)
            {
                lock (_renderFenceHostSync[frameIdx])
                    Graphics!.WaitFence(_halRenderFences[frameIdx], timeoutNs);
                if (timeoutNs != ulong.MaxValue && !Graphics!.IsFenceSignaled(_halRenderFences[frameIdx]))
                    return false;
            }
            if ((uint)frameIdx < (uint)_halShadowFences.Length && _halShadowFences[frameIdx] != null)
            {
                lock (_shadowFenceHostSync[frameIdx])
                    Graphics!.WaitFence(_halShadowFences[frameIdx], timeoutNs);
                if (timeoutNs != ulong.MaxValue && !Graphics!.IsFenceSignaled(_halShadowFences[frameIdx]))
                    return false;
            }
            if (!WaitForComputeGpuComplete(frameIdx, timeoutNs))
                return false;
            return true;
        }

        public void WaitForComputeGpuComplete(int frameIdx)
            => WaitForComputeGpuComplete(frameIdx, ulong.MaxValue);

        public bool WaitForComputeGpuComplete(int frameIdx, ulong timeoutNs)
        {
            if ((uint)frameIdx >= (uint)_halComputeFences.Length)
                return true;
            if (_halComputeFences[frameIdx] != null)
            {
                lock (_computeFenceHostSync[frameIdx])
                    Graphics!.WaitFence(_halComputeFences[frameIdx], timeoutNs);
                if (timeoutNs != ulong.MaxValue && !Graphics!.IsFenceSignaled(_halComputeFences[frameIdx]))
                    return false;
            }
            return true;
        }

        /// <summary>
        /// Non-blocking: true when this slot's raster + compute fences are already signaled.
        /// Uses the same host locks as wait/reset so GetFenceStatus cannot race vkResetFences.
        /// </summary>
        public bool IsFrameGpuComplete(int frameIdx)
        {
            if ((uint)frameIdx >= (uint)_halRenderFences.Length || Graphics == null)
                return false;
            if (_halRenderFences[frameIdx] != null)
            {
                lock (_renderFenceHostSync[frameIdx])
                {
                    if (!Graphics.IsFenceSignaled(_halRenderFences[frameIdx]))
                        return false;
                }
            }
            if ((uint)frameIdx < (uint)_halShadowFences.Length && _halShadowFences[frameIdx] != null)
            {
                lock (_shadowFenceHostSync[frameIdx])
                {
                    if (!Graphics.IsFenceSignaled(_halShadowFences[frameIdx]))
                        return false;
                }
            }
            if (_halComputeFences[frameIdx] != null)
            {
                lock (_computeFenceHostSync[frameIdx])
                {
                    if (!Graphics.IsFenceSignaled(_halComputeFences[frameIdx]))
                        return false;
                }
            }
            return true;
        }

        public void RenderScene(GameGraph graph, Matrix4 view, Matrix4 proj)
        {
            var cmd = ((CommandBufferVK)_halCommandBuffers[0]).VkHandle;
            lock (_renderFenceHostSync[0])
            {
                Graphics!.WaitFence(_halRenderFences[0]);
                Graphics.ResetFence(_halRenderFences[0]);
            }

            ProcessPendingPipelineBuilds();

            UpdateShadowDescriptors(0);
            UpdateClusteredGDescriptors(0);
            UpdateVRSDescriptorSet(0);

            Hal(cmd).Begin();

            var invView = Matrix4.Invert(view);
            _rt.CurrentCamPos = invView.ExtractTranslation();

            _staticMeshCount = 0;
            var activeLights = new List<GameLight3D>();
            CollectLights(graph, activeLights);
            UpdateSceneAmbientFromLights(graph);
            _currentLightCount = activeLights.Count;
            _rt.UpdateLightBuffer(activeLights);

            RenderShadows(cmd, graph, activeLights);

            // Transition Main RT to Color Attachment
            TransitionImageLayout(cmd, _rt.MainColorImage, Format.R16G16B16A16Sfloat, ImageLayout.Undefined, ImageLayout.General);
            TransitionImageLayout(cmd, _rt.MainDepthImage, Format.D32Sfloat, ImageLayout.Undefined, ImageLayout.DepthStencilAttachmentOptimal, ImageAspectFlags.DepthBit);

            var colorAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = HalImageView(GBuffer.ColorView),
                ImageLayout = ImageLayout.General,
                LoadOp = AttachmentLoadOp.Clear,
                StoreOp = AttachmentStoreOp.Store,
                ClearValue = new ClearValue { Color = new ClearColorValue(0, 0, 0, 1) }
            };

            var depthAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = HalImageView(GBuffer.DepthView),
                ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
                LoadOp = AttachmentLoadOp.Load,
                StoreOp = AttachmentStoreOp.Store
            };

            var renderingInfo = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight)),
                LayerCount = 1,
                ColorAttachmentCount = 1,
                PColorAttachments = &colorAttachment,
                PDepthAttachment = &depthAttachment
            };

            // UpdateShadowDescriptors() moved to start of frame

            BeginHalRendering(cmd, &renderingInfo);
            Hal(cmd).BindPipeline(_halPipeline);

            var viewport = new Viewport(0, (float)_rt.RenderHeight, (float)_rt.RenderWidth, -(float)_rt.RenderHeight, 0, 1);
            SetViewport(cmd, in viewport);
            var scissor = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight));
            SetScissor(cmd, in scissor);

            var globalSet = GetGlobalDescriptorSet();
            if (globalSet.Handle != 0) BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, _halPipeline, 1, 1, &globalSet);
            var shadowSet = _shadowDescriptorSet;
            BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, _halPipeline, 2, 1, &shadowSet);

            foreach (var root in graph.Roots)
            {
                if (root is GraphNode gn) RenderNodeRecursive(cmd, gn, view, proj, activeLights.Count);
            }

            Hal(cmd).EndRendering();

            // Transition images back to their correct states without wiping data
            TransitionImageLayout(cmd, _rt.MainColorImage, Format.R16G16B16A16Sfloat, ImageLayout.General, ImageLayout.General);
            TransitionImageLayout(cmd, _rt.MainAlbedoImage, Format.R16G16B16A16Sfloat, ImageLayout.General, ImageLayout.General);
            TransitionImageLayout(cmd, _rt.MainNormalImage, Format.R16G16B16A16Sfloat, ImageLayout.General, ImageLayout.General);
            TransitionImageLayout(cmd, _rt.MainVelocityImage, Format.R16G16B16A16Sfloat, ImageLayout.General, ImageLayout.General);
            
            TransitionImageLayout(cmd, _rt.MainDepthImage, Format.D32Sfloat, ImageLayout.DepthStencilAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal, ImageAspectFlags.DepthBit);

            Hal(cmd).End();
 
            var silkFence = ((FenceVK)_halRenderFences[0]).Handle;
            _rt.Context.SafeSubmit(cmd, silkFence);
            
            // Force validation check for the rasterizer pass
            // _vk.QueueWaitIdle(_rt.Context.Queue); // Removed to prevent deadlocks during swapchain wait
 
            _lastFrameStaticMeshCount = _staticMeshCount;
        }

        private void RenderNodeRecursive(CommandBuffer cmd, GraphNode node, Matrix4 view, Matrix4 proj, int lightCount)
        {
            if (!node.IsActive || !node.IsVisible) return;

            foreach (var comp in node.Components)
            {
                if (comp is StaticMeshComponent smc && comp.IsEnabled && smc.Mesh != null)
                {
                    _staticMeshCount++;
                    DrawMesh(cmd, smc.Mesh, smc.Material, node.WorldMatrix, view, proj, lightCount);
                }
                else if (comp is SkeletalMeshComponent skmc && comp.IsEnabled && skmc.Mesh != null)
                {
                    _staticMeshCount++;
                    DrawMesh(cmd, skmc.Mesh, skmc.Material, node.WorldMatrix, view, proj, lightCount);
                }
            }

            foreach (var child in node.Children)
            {
                if (child is GraphNode gn) RenderNodeRecursive(cmd, gn, view, proj, lightCount);
            }
        }

        private void DrawMesh(CommandBuffer cmd, Mesh mesh, Material? material, Matrix4 model, Matrix4 view, Matrix4 proj, int lightCount)
        {
            if (material is not MaterialPBR pbr) return;

            Hal(cmd).BindPipeline(_halPipeline);

            var ds = GetMaterialDescriptorSet(pbr);
            BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, _halPipeline, 0, 1, &ds);

            var push = new PushConstants
            {
                LightCount = lightCount,
                HasLightmap = (pbr.LightmapMap != null) ? 1 : 0,
                CamPos = _rt.CurrentCamPos,
                Model = model,
                View = view,
                Proj = proj
            };
            Hal(cmd).PushConstants(Vivid3D.Graphics.ShaderStage.Vertex | Vivid3D.Graphics.ShaderStage.Fragment, 0, (uint)sizeof(PushConstants), &push);

            var res = _rt.GetOrImportMesh(mesh);
            Hal(cmd).BindVertexBuffer(0, HalBuffer(res.VertexBuffer, Vivid3D.Graphics.GPUBufferUsage.Vertex), 0);
            Hal(cmd).BindIndexBuffer(HalBuffer(res.IndexBuffer, Vivid3D.Graphics.GPUBufferUsage.Index), 0, Vivid3D.Graphics.IndexType.UInt32);
            Hal(cmd).DrawIndexed(res.IndexCount, 1, 0, 0, 0);
        }

        private void SortEntities(int[] entities, int left, int right, ECSRegistry registry)
        {
            if (left >= right) return;
            
            int pivotIndex = Partition(entities, left, right, registry);
            SortEntities(entities, left, pivotIndex - 1, registry);
            SortEntities(entities, pivotIndex + 1, right, registry);
        }

        private int Partition(int[] entities, int left, int right, ECSRegistry registry)
        {
            int pivot = entities[right];
            int i = left - 1;

            var pivotMat = registry.Renderables[pivot].Material;
            uint pivotMatId = pivotMat?.MaterialId ?? 0;
            int pivotMeshId = registry.Renderables[pivot].Mesh?.MeshId ?? 0;

            for (int j = left; j < right; j++)
            {
                var matJ = registry.Renderables[entities[j]].Material;
                uint matIdJ = matJ?.MaterialId ?? 0;
                int meshIdJ = registry.Renderables[entities[j]].Mesh?.MeshId ?? 0;

                bool jLessThanPivot = false;
                if (matIdJ < pivotMatId)
                {
                    jLessThanPivot = true;
                }
                else if (matIdJ == pivotMatId)
                {
                    if (meshIdJ < pivotMeshId)
                    {
                        jLessThanPivot = true;
                    }
                    else if (meshIdJ == pivotMeshId)
                    {
                        jLessThanPivot = entities[j] < pivot; // Stable tie-breaker
                    }
                }

                if (jLessThanPivot)
                {
                    i++;
                    int temp = entities[i];
                    entities[i] = entities[j];
                    entities[j] = temp;
                }
            }

            int temp2 = entities[i + 1];
            entities[i + 1] = entities[right];
            entities[right] = temp2;

            return i + 1;
        }

        public unsafe void RenderGeometryPassBatched(
            CommandBuffer cmd, 
            ECSRegistry registry, 
            System.Collections.Generic.IReadOnlyList<int> visibleEntities, 
            Matrix4 view, 
            Matrix4 proj)
        {
            if (visibleEntities == null || visibleEntities.Count == 0) return;

            // 1. Gather active rasterizer entities
            _sortedEntityCount = 0;
            for (int i = 0; i < visibleEntities.Count; i++)
            {
                int e = visibleEntities[i];
                if (registry.EntityActive[e] && (registry.ComponentMask[e] & ECSRegistry.MaskRenderable) != 0)
                {
                    var r = registry.Renderables[e];
                    if (r.Mesh != null && IsRasterVisibleKind(r.RenderKind))
                    {
                        // Ensure cache is big enough
                        if (_sortedEntityCount >= _sortedEntityCache.Length)
                        {
                            Array.Resize(ref _sortedEntityCache, _sortedEntityCache.Length * 2);
                        }
                        _sortedEntityCache[_sortedEntityCount++] = e;
                    }
                }
            }

            if (_sortedEntityCount == 0) return;

            // 2. Sort visible entities by MaterialId and MeshId using our zero-allocation quicksort
            SortEntities(_sortedEntityCache, 0, _sortedEntityCount - 1, registry);

            // 3. Batch drawing loop
            Material? currentMaterial = null;
            Mesh? currentMesh = null;

            // Bind global/common descriptor sets
            var globalDS = GetGlobalDescriptorSet();
            if (globalDS.Handle != 0)
            {
                BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, _halPipeline, 1, 1, &globalDS);
            }
            var shadowSet = _shadowDescriptorSet;
            if (shadowSet.Handle != 0)
            {
                BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, _halPipeline, 2, 1, &shadowSet);
            }

            for (int i = 0; i < _sortedEntityCount; i++)
            {
                int e = _sortedEntityCache[i];
                var renderable = registry.Renderables[e];
                var material = renderable.Material;
                var mesh = renderable.Mesh!;

                // Bind new material on state change
                if (material != currentMaterial)
                {
                    currentMaterial = material;
                    if (material != null)
                    {
                        material.Bind(cmd);
                        if (material is MaterialPBR pbr)
                        {
                            Hal(cmd).BindPipeline(_halPipeline);
                        }
                    }
                    else
                    {
                        // Fallback/Default pipeline if material is null
                        Hal(cmd).BindPipeline(_halPipeline);
                    }
                }

                // Bind new mesh vertex/index buffers on state change
                if (mesh != currentMesh)
                {
                    currentMesh = mesh;
                    var res = _rt.GetOrImportMesh(mesh);
                    Hal(cmd).BindVertexBuffer(0, HalBuffer(res.VertexBuffer, Vivid3D.Graphics.GPUBufferUsage.Vertex), 0);
                    Hal(cmd).BindIndexBuffer(HalBuffer(res.IndexBuffer, Vivid3D.Graphics.GPUBufferUsage.Index), 0, Vivid3D.Graphics.IndexType.UInt32);
                }

                // Push per-object constants
                var model = registry.Transforms[e].WorldMatrix;
                var push = new PushConstants
                {
                    LightCount = _currentLightCount,
                    CamPos = _rt.CurrentCamPos,
                    Model = model,
                    View = view,
                    Proj = proj
                };
                
                var layout = (currentMaterial != null && currentMaterial.PipelineLayout.Handle != 0) ? currentMaterial.PipelineLayout : _pipelineLayout;
                Hal(cmd).PushConstants(Vivid3D.Graphics.ShaderStage.Vertex | Vivid3D.Graphics.ShaderStage.Fragment, 0, (uint)sizeof(PushConstants), &push);

                // Draw mesh
                var meshRes = _rt.GetOrImportMesh(mesh);
                Hal(cmd).DrawIndexed(meshRes.IndexCount, 1, 0, 0, 0);

            }
        }


        private void RenderShadows(CommandBuffer cmd, GameGraph graph, List<GameLight3D> lights)
        {
            if (UseVirtualShadowMaps)
            {
                return;
            }

            for (int i = 0; i < lights.Count && i < 16; i++)
            {
                var light = lights[i];
                if (!light.CastShadows) continue;

                while (_shadowCubemaps.Count <= i)
                {
                    EnsureShadowCubemap(i, 1024);
                }
                var cubemap = _shadowCubemaps[i];

                TransitionImageLayout(cmd, cubemap.Image, Format.D32Sfloat, _shadowCubemapLayouts[i], ImageLayout.DepthStencilAttachmentOptimal, ImageAspectFlags.DepthBit, 1, 6);
                _shadowCubemapLayouts[i] = ImageLayout.DepthStencilAttachmentOptimal;
                // Legacy graph path has no Transparent Path casters — one white clear, skip 6 color passes.
                TransitionImageLayout(cmd, cubemap.ColorImage, Format.R16G16B16A16Sfloat, _shadowColorCubemapLayouts[i], ImageLayout.TransferDstOptimal, ImageAspectFlags.ColorBit, 1, 6);
                ClearColorImageWhite(cmd, cubemap.ColorImage, 6);
                TransitionImageLayout(cmd, cubemap.ColorImage, Format.R16G16B16A16Sfloat, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal, ImageAspectFlags.ColorBit, 1, 6);
                _shadowColorCubemapLayouts[i] = ImageLayout.ShaderReadOnlyOptimal;

                var lightPos = light.Owner?.WorldPosition ?? Vector3.Zero;
                float far = Math.Max(light.Range, 0.11f);
                var zRemap = new Matrix4(
                    1, 0, 0, 0,
                    0, 1, 0, 0,
                    0, 0, 0.5f, 0,
                    0, 0, 0.5f, 1
                );
                var proj = Matrix4.CreatePerspectiveFieldOfView(MathHelper.PiOver2, 1.0f, PointShadowNearPlane, far * PointShadowFarScale) * zRemap;

                Vector3[] targets = { 
                    lightPos + Vector3.UnitX, lightPos - Vector3.UnitX, 
                    lightPos + Vector3.UnitY, lightPos - Vector3.UnitY, 
                    lightPos + Vector3.UnitZ, lightPos - Vector3.UnitZ 
                };
                Vector3[] ups = { 
                    -Vector3.UnitY, -Vector3.UnitY, 
                    Vector3.UnitZ, -Vector3.UnitZ, 
                    -Vector3.UnitY, -Vector3.UnitY 
                };

                for (int f = 0; f < 6; f++)
                {
                    var view = Matrix4.LookAt(lightPos, targets[f], ups[f]);
                    var push = new ShadowPushConstants { Model = Matrix4.Identity, View = view, Proj = proj, LightPos = lightPos, FarPlane = far * PointShadowFarScale };
                    var viewport = new Viewport(0, 0, 1024, 1024, 0, 1);
                    var scissor = new Rect2D(new Offset2D(0, 0), new Extent2D(1024, 1024));

                    var depthAttachment = new RenderingAttachmentInfo { SType = StructureType.RenderingAttachmentInfo, ImageView = cubemap.FaceViews[f], ImageLayout = ImageLayout.DepthStencilAttachmentOptimal, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store, ClearValue = new ClearValue { DepthStencil = new ClearDepthStencilValue(1.0f, 0) } };
                    var depthOnlyInfo = new RenderingInfo { SType = StructureType.RenderingInfo, RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D(1024, 1024)), LayerCount = 1, PDepthAttachment = &depthAttachment };
                    BeginHalRendering(cmd, &depthOnlyInfo);
                    Hal(cmd).BindPipeline(_halShadowPipeline);
                    var texDS = _rt.TextureDescriptorSet;
                    BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, _halShadowPipeline, 0, 1, &texDS);
                    SetViewport(cmd, in viewport);
                    SetScissor(cmd, in scissor);
                    foreach (var root in graph.Roots) RenderNodeShadowRecursive(cmd, root, push);
                    Hal(cmd).EndRendering();
                }
                TransitionImageLayout(cmd, cubemap.Image, Format.D32Sfloat, ImageLayout.DepthStencilAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal, ImageAspectFlags.DepthBit, 1, 6);
                _shadowCubemapLayouts[i] = ImageLayout.ShaderReadOnlyOptimal;
                _shadowsDirty[0] = true;
                _shadowsDirty[1] = true;
            }
        }

        private void EnsureShadowCasterEntityList(ECSRegistry registry)
        {
            if (!_rainHeightCaptureAllOpaque && _shadowCasterListFrame == _frameIndex)
                return;

            _shadowCasterEntitiesScratch.Clear();
            const int maskRenderable = ECSRegistry.MaskRenderable;
            for (int e = 0; e < registry.EntityCount; e++)
            {
                if (!registry.EntityActive[e] || (registry.ComponentMask[e] & maskRenderable) == 0)
                    continue;

                ref var renderable = ref registry.Renderables[e];
                if (_rainHeightCaptureAllOpaque)
                {
                    if (renderable.Mesh == null)
                        continue;
                    // Include floors that do not cast shadows. Only skip the editor grid
                    // (and sky spheres) so the collision map still sees ground planes.
                    var gridMesh = GetGridMesh?.Invoke();
                    if (gridMesh != null && ReferenceEquals(renderable.Mesh, gridMesh))
                        continue;
                }
                else if (!IsRasterShadowCaster(renderable))
                    continue;

                _shadowCasterEntitiesScratch.Add(e);
            }

            if (!_rainHeightCaptureAllOpaque)
                _shadowCasterListFrame = _frameIndex;
        }

        /// <summary>
        /// Rebuild the caster AABB hierarchy when geometry, pose, or the lightmap-exclude
        /// filter changes. Point faces and directional/spot cascades query this instead of
        /// the flat list.
        /// </summary>
        private void EnsureShadowCasterBvh(ECSRegistry registry)
        {
            EnsureShadowCasterEntityList(registry);
            bool excludeLm = _excludeLightmappedShadowCasters;
            int count = _shadowCasterEntitiesScratch.Count;
            if (_shadowCasterBvhGeoEpoch == _shadowGeometryEpoch
                && _shadowCasterBvhPoseSerial == GameGraph.ShadowPoseSerial
                && _shadowCasterBvhExcludeLm == excludeLm
                && _shadowCasterBvhEntityCount == count
                && !_shadowCasterBvh.IsEmpty)
                return;

            _shadowCasterBoundsScratch.Clear();
            for (int i = 0; i < count; i++)
            {
                int e = _shadowCasterEntitiesScratch[i];
                ref var renderable = ref registry.Renderables[e];
                ref var transform = ref registry.Transforms[e];
                _shadowCasterBoundsScratch.Add(ResolveShadowCasterWorldAabb(renderable, transform));
            }

            _shadowCasterBvh.Build(_shadowCasterEntitiesScratch, _shadowCasterBoundsScratch);
            _shadowCasterBvhGeoEpoch = _shadowGeometryEpoch;
            _shadowCasterBvhPoseSerial = GameGraph.ShadowPoseSerial;
            _shadowCasterBvhExcludeLm = excludeLm;
            _shadowCasterBvhEntityCount = count;
        }

        /// <summary>
        /// Point-face candidates: light sphere ∩ face frustum via the caster BVH.
        /// Falls back to the flat list when the BVH is empty.
        /// </summary>
        private List<int> GatherPointShadowCasterCandidates(ECSRegistry registry, Vector3 lightPos, float shadowRange)
        {
            EnsureShadowCasterBvh(registry);
            _shadowCasterBvhCandidates.Clear();
            if (_shadowCasterBvh.IsEmpty)
            {
                for (int i = 0; i < _shadowCasterEntitiesScratch.Count; i++)
                    _shadowCasterBvhCandidates.Add(_shadowCasterEntitiesScratch[i]);
                return _shadowCasterBvhCandidates;
            }

            float radius = Math.Max(shadowRange, 0.11f) * 1.5f;
            _shadowCasterBvh.GatherInSphereAndFrustum(lightPos, radius, _shadowFrustum, _shadowCasterBvhCandidates);
            return _shadowCasterBvhCandidates;
        }

        /// <summary>
        /// Directional / spot cascade candidates: view frustum via the caster BVH.
        /// Falls back to the flat list when the BVH is empty.
        /// </summary>
        private List<int> GatherDirectionalShadowCasterCandidates(ECSRegistry registry)
        {
            EnsureShadowCasterBvh(registry);
            _shadowCasterBvhCandidates.Clear();
            if (_shadowCasterBvh.IsEmpty)
            {
                for (int i = 0; i < _shadowCasterEntitiesScratch.Count; i++)
                    _shadowCasterBvhCandidates.Add(_shadowCasterEntitiesScratch[i]);
                return _shadowCasterBvhCandidates;
            }

            _shadowCasterBvh.GatherInFrustum(_shadowFrustum, _shadowCasterBvhCandidates);
            return _shadowCasterBvhCandidates;
        }

        private void DrawShadowCastersECS(CommandBuffer cmd, in ShadowPushConstants basePush, ECSRegistry registry, Vector3 lightPos, float shadowRange)
        {
            // Translucent color cubes are still the C# walker. They must not hide the
            // opaque indirect draws, which are what the (C++) tag is measuring.
            if (_pointShadowCasterFilter != PointShadowCasterFilter.TranslucentOnly)
                _shadowCpuCasterDraws++;

            var viewProj = basePush.View * basePush.Proj;
            if (viewProj != _shadowFrustumKey)
            {
                _shadowFrustum.Extract(viewProj);
                _shadowFrustumKey = viewProj;
            }

            // Point faces: BVH sphere ∩ frustum. Directional/spot: BVH frustum. Rain keeps the flat list.
            bool pointSplitFace = _pointShadowCasterFilter == PointShadowCasterFilter.StaticOpaque
                || _pointShadowCasterFilter == PointShadowCasterFilter.DynamicOpaque;
            bool directionalOrSpot = (basePush.LightType == 1 || basePush.LightType == 2)
                && !_rainHeightCaptureAllOpaque;
            List<int> casterList;
            bool bvhPreCulled = false;
            if (pointSplitFace && basePush.LightType == 0 && !_rainHeightCaptureAllOpaque)
            {
                casterList = GatherPointShadowCasterCandidates(registry, lightPos, shadowRange);
                bvhPreCulled = !_shadowCasterBvh.IsEmpty;
            }
            else if (directionalOrSpot)
            {
                casterList = GatherDirectionalShadowCasterCandidates(registry);
                bvhPreCulled = !_shadowCasterBvh.IsEmpty;
            }
            else
            {
                EnsureShadowCasterEntityList(registry);
                casterList = _shadowCasterEntitiesScratch;
            }

            DescriptorSet* customDsScratch = stackalloc DescriptorSet[1];

            for (int i = 0; i < casterList.Count; i++)
            {
                int e = casterList[i];
                ref var renderable = ref registry.Renderables[e];
                if (!_rainHeightCaptureAllOpaque && !IsRasterShadowCaster(renderable))
                    continue;

                bool staticCaster = renderable.MovementType != MovementType.Dynamic;
                if (_pointShadowCasterFilter == PointShadowCasterFilter.StaticOpaque && !staticCaster)
                    continue;
                if (_pointShadowCasterFilter == PointShadowCasterFilter.DynamicOpaque && staticCaster)
                    continue;

                var entityTransform = registry.Transforms[e];
                var worldAABB = ResolveShadowCasterWorldAabb(renderable, entityTransform);
                if (_rainHeightCaptureAllOpaque
                    && renderable.Material is not MaterialTerrain
                    && IsRainHeightSkyProxy(worldAABB, _rainHeightYTop, _rainHeightYBottom, _rainGpu?.MapWorldSize ?? 48f))
                    continue;
                // Water planes are drawn in the water pass (depth only) — never stamp them
                // into the rain height map or puddles treat the river as ground.
                if (_rainHeightCaptureAllOpaque && renderable.Material is MaterialWater)
                    continue;
                // Debris / tiny props do not form rain roofs; skip them in the height map.
                // Moving entities (craft, characters, tumbling props) must not stamp — that
                // dried the deck under them and smeared puddles. Stationary meshes, including
                // stopped skeletal craft, still contribute.
                if (_rainHeightCaptureAllOpaque && renderable.IsMoving)
                    continue;
                if (_rainHeightCaptureAllOpaque && renderable.Material is not MaterialTerrain)
                {
                    float dx = worldAABB.Max.X - worldAABB.Min.X;
                    float dy = worldAABB.Max.Y - worldAABB.Min.Y;
                    float dz = worldAABB.Max.Z - worldAABB.Min.Z;
                    if (dx < 0.5f && dy < 0.5f && dz < 0.5f)
                        continue;
                }
                if (!bvhPreCulled && !ShadowCasterIntersectsLightRange(lightPos, worldAABB, shadowRange, basePush.LightType))
                    continue;

                bool isTerrain = renderable.Material is MaterialTerrain;
                // Spot + directional: cull against the light/cascade view frustum (Silvennoinen
                // receiver/caster cull lite). Point split faces already BVH-culled.
                bool faceCull = !bvhPreCulled
                    && (_pointShadowCasterFilter == PointShadowCasterFilter.DynamicOpaque
                        || _pointShadowCasterFilter == PointShadowCasterFilter.StaticOpaque
                        || ((basePush.LightType == 1 || basePush.LightType == 2) && !isTerrain));
                if (faceCull && !isTerrain && !_shadowFrustum.Intersects(worldAABB))
                    continue;

                if (_sunShadowMaskBake && SunShadowMaskSkipVolume(worldAABB))
                    continue;

                // Far directional casters that are tiny in world space contribute almost no
                // visible shadow texels at cascade scale — skip (UE VSM distant-bias spirit).
                // The static sun bake keeps them: the map is not recentered on the camera.
                if (basePush.LightType == 1 && !_rainHeightCaptureAllOpaque && !_sunShadowMaskBake)
                {
                    float dx = worldAABB.Max.X - worldAABB.Min.X;
                    float dy = worldAABB.Max.Y - worldAABB.Min.Y;
                    float dz = worldAABB.Max.Z - worldAABB.Min.Z;
                    float extent = Math.Max(dx, Math.Max(dy, dz));
                    Vector3 center = (worldAABB.Min + worldAABB.Max) * 0.5f;
                    float distSq = (center - _rt.CurrentCamPos).LengthSquared;
                    if (extent < 0.4f && distSq > 80f * 80f)
                        continue;
                }

                Mesh drawMesh = _rainHeightCaptureAllOpaque
                    ? ResolveRainHeightMesh(renderable.Mesh!)
                    : ResolveShadowLodMesh(renderable.Mesh!, entityTransform.WorldMatrix, basePush.View, out _);
                _rt.GetOrImportMesh(drawMesh);

                // Dual-map filter: opaque depth vs translucent color vs skip-translucent for CSM/VSM.
                bool isTranslucent = (renderable.Material is UserMaterial umFilter && umFilter.UsesAlphaBlend)
                    || (renderable.Material is MaterialPBR pbrTrans && pbrTrans.Transparent);
                if (_pointShadowCasterFilter == PointShadowCasterFilter.OpaqueOnly && isTranslucent)
                    continue;
                if (_pointShadowCasterFilter == PointShadowCasterFilter.TranslucentOnly && !isTranslucent)
                    continue;
                if (_pointShadowCasterFilter == PointShadowCasterFilter.SkipTranslucent && isTranslucent)
                    continue;

                uint indexCount;
                uint firstIndex;
                Vivid3D.Graphics.GPUBuffer indexBufferHandle;
                ulong indexBufferOffset;

                if (!TryResolveShadowDrawBuffers(renderable, drawMesh, out ulong vertexAddress, out indexCount, out firstIndex, out indexBufferHandle, out indexBufferOffset))
                    continue;

                int albedoMapIdx = -1;
                Vector4 albedoColor = Vector4.One;
                int translucentCaster = 0;
                Material? mat = renderable.Material;
                CustomResolvePipelineData? customShadowPipe = null;
                UserMaterial? translucentUserMat = null;
                if (mat is MaterialPBR pbr)
                {
                    albedoColor = pbr.AlbedoColor;
                    if (pbr.AlbedoMap != null) albedoMapIdx = _rt.GetOrImportTexture(pbr.AlbedoMap);
                }
                else if (mat is MaterialTerrain terrainMat)
                {
                    if (terrainMat.Terrain?.Layers[0].AlbedoMap != null)
                        albedoMapIdx = _rt.GetOrImportTexture(terrainMat.Terrain.Layers[0].AlbedoMap);
                }
                else if (mat is MaterialSimple simple)
                {
                    albedoColor = simple.Color;
                    if (simple.DiffuseTexture != null) albedoMapIdx = _rt.GetOrImportTexture(simple.DiffuseTexture);
                }
                else if (mat is UserMaterial userMat)
                {
                    ResolveUserMaterialShadowAlbedo(userMat, out albedoMapIdx, out albedoColor);
                    if (_pointShadowCasterFilter == PointShadowCasterFilter.TranslucentOnly && userMat.UsesAlphaBlend)
                    {
                        customShadowPipe = TryGetShadowColorPipeline(userMat);
                        if (customShadowPipe == null)
                            continue;
                        translucentCaster = 1;
                        translucentUserMat = userMat;
                    }
                }

                int gpuCount = Math.Max(1, renderable.GpuInstanceGridCount);
                float gpuSpacing = renderable.GpuInstanceSpacing > 1e-4f ? renderable.GpuInstanceSpacing : 2.5f;
                for (int gi = 0; gi < gpuCount; gi++)
                {
                    var currentPush = basePush;
                    currentPush.Model = gpuCount == 1
                        ? entityTransform.WorldMatrix
                        : GpuInstanceGrid.WorldMatrix(entityTransform.WorldMatrix, gi, gpuCount, gpuSpacing);
                    currentPush.VertexAddress = vertexAddress;
                    currentPush.AlbedoMapIdx = albedoMapIdx;
                    currentPush.AlbedoColor = albedoColor;
                    currentPush.TranslucentCaster = translucentCaster;

                    if (customShadowPipe != null && translucentUserMat != null)
                    {
                        var spvPath = ResolveUserMaterialSpvPath(translucentUserMat.VulkanShadowColorSpvPath);
                        var matDS = customShadowPipe.DescriptorSets[_frameIndex];
                        UpdateCustomDescriptorSetsForMaterial(_frameIndex, translucentUserMat, spvPath!, matDS);
                        Hal(cmd).BindPipeline(customShadowPipe.HalPipeline);
                        if (customShadowPipe.DescriptorSetLayout.Handle != 0)
                        {
                            customDsScratch[0] = matDS;
                            BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, customShadowPipe.HalPipeline, 0, 1, customDsScratch);
                        }
                        Hal(cmd).PushConstants(Vivid3D.Graphics.ShaderStage.Vertex | Vivid3D.Graphics.ShaderStage.Fragment, 0, (uint)sizeof(ShadowPushConstants), &currentPush);
                        Hal(cmd).BindIndexBuffer(indexBufferHandle, indexBufferOffset, Vivid3D.Graphics.IndexType.UInt32);
                        Hal(cmd).DrawIndexed(indexCount, 1, firstIndex, 0, 0);
                        NotePointShadowDraw(indexCount);
                        Hal(cmd).BindPipeline(_halShadowCubeTranslucentPipeline);
                        var texDS = _rt.TextureDescriptorSet;
                        BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, _halShadowCubeTranslucentPipeline, 0, 1, &texDS);
                    }
                    else
                    {
                        Hal(cmd).PushConstants(Vivid3D.Graphics.ShaderStage.Vertex | Vivid3D.Graphics.ShaderStage.Fragment, 0, (uint)sizeof(ShadowPushConstants), &currentPush);
                        Hal(cmd).BindIndexBuffer(indexBufferHandle, indexBufferOffset, Vivid3D.Graphics.IndexType.UInt32);
                        Hal(cmd).DrawIndexed(indexCount, 1, firstIndex, 0, 0);
                        NotePointShadowDraw(indexCount);
                    }
                }
            }
        }

        private void ResolveUserMaterialShadowAlbedo(UserMaterial userMat, out int albedoMapIdx, out Vector4 albedoColor)
        {
            albedoMapIdx = -1;
            albedoColor = Vector4.One;
            if (userMat.Textures.TryGetValue("AlbedoMap", out var texVal) && texVal != null)
                albedoMapIdx = _rt.GetOrImportTexture(texVal);
            else if (userMat.Textures.TryGetValue("uAlbedoMap", out texVal) && texVal != null)
                albedoMapIdx = _rt.GetOrImportTexture(texVal);
            else
            {
                foreach (var kvp in userMat.Textures)
                {
                    if (kvp.Value != null && (kvp.Key.Contains("Albedo") || kvp.Key.Contains("Diffuse") || kvp.Key.Contains("tex") || kvp.Key.Contains("Tex")))
                    {
                        albedoMapIdx = _rt.GetOrImportTexture(kvp.Value);
                        break;
                    }
                }
                if (albedoMapIdx == -1)
                {
                    foreach (var kvp in userMat.Textures)
                    {
                        if (kvp.Value != null)
                        {
                            albedoMapIdx = _rt.GetOrImportTexture(kvp.Value);
                            break;
                        }
                    }
                }
            }

            var type = userMat.GetType();
            var albedoProp = type.GetProperty("AlbedoColor") ?? type.GetProperty("uAlbedoColor");
            if (albedoProp != null) albedoColor = (Vector4)(albedoProp.GetValue(userMat) ?? Vector4.One);
        }

        private CustomResolvePipelineData? TryGetShadowColorPipeline(UserMaterial userMat)
        {
            EnsureUserMaterialShadowColorSpv(userMat);
            var spvPath = ResolveUserMaterialSpvPath(userMat.VulkanShadowColorSpvPath);
            if (string.IsNullOrEmpty(spvPath) || !File.Exists(spvPath))
                return null;
            try
            {
                return GetOrCreateCustomShadowColorPipeline(spvPath, userMat);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[VulkanRasterManager] Shadow color pipeline failed for {spvPath}: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Fills <see cref="UserMaterial.VulkanShadowColorSpvPath"/> from a sibling of the
        /// forward-alpha SPV when the material was exported before colored shadows existed.
        /// Compiles <c>*_shadow.frag</c> on demand if the source is present.
        /// </summary>
        private static void EnsureUserMaterialShadowColorSpv(UserMaterial userMat)
        {
            var existing = ResolveUserMaterialSpvPath(userMat.VulkanShadowColorSpvPath);
            if (!string.IsNullOrEmpty(existing) && File.Exists(existing))
            {
                userMat.VulkanShadowColorSpvPath = existing;
                return;
            }

            string? alpha = ResolveUserMaterialSpvPath(userMat.VulkanForwardAlphaSpvPath);
            if (string.IsNullOrEmpty(alpha))
                return;

            string shadowSpv = alpha
                .Replace("_alpha.frag.spv", "_shadow.frag.spv", StringComparison.OrdinalIgnoreCase)
                .Replace("_alpha.frag.SPV", "_shadow.frag.spv", StringComparison.OrdinalIgnoreCase);
            if (string.Equals(shadowSpv, alpha, StringComparison.OrdinalIgnoreCase))
                return;

            string shadowFrag = shadowSpv.EndsWith(".spv", StringComparison.OrdinalIgnoreCase)
                ? shadowSpv[..^4]
                : shadowSpv;

            if (!File.Exists(shadowSpv) && File.Exists(shadowFrag))
            {
                if (!VulkanShaderCompiler.CompileShader(shadowFrag, shadowSpv, out string errors))
                {
                    Console.WriteLine($"[VulkanRasterManager] Failed to compile colored shadow shader: {errors}");
                    return;
                }
            }

            if (File.Exists(shadowSpv))
                userMat.VulkanShadowColorSpvPath = shadowSpv;
        }

        private unsafe CustomResolvePipelineData GetOrCreateCustomShadowColorPipeline(string spvPath, UserMaterial userMat)
        {
            if (_customShadowColorPipelines.TryGetValue(spvPath, out var existing))
                return existing;

            var data = new CustomResolvePipelineData();
            string fragSourcePath = ResourceManager.GetPath(spvPath.Replace(".frag.spv", ".frag"));
            if (!File.Exists(fragSourcePath))
                fragSourcePath = spvPath.Replace(".frag.spv", ".frag");
            var shaderBindings = ParseShaderBindings(fragSourcePath, userMat);
            int numBindings = shaderBindings.TextureBindings.Count + (shaderBindings.UniformBlockBinding.HasValue ? 1 : 0);

            if (numBindings > 0)
            {
                var bindings = stackalloc DescriptorSetLayoutBinding[numBindings];
                int bIdx = 0;
                foreach (var kvp in shaderBindings.TextureBindings)
                {
                    bindings[bIdx++] = new DescriptorSetLayoutBinding
                    {
                        Binding = kvp.Value,
                        DescriptorType = DescriptorType.CombinedImageSampler,
                        DescriptorCount = 1,
                        StageFlags = ShaderStageFlags.FragmentBit
                    };
                }
                if (shaderBindings.UniformBlockBinding.HasValue)
                {
                    bindings[bIdx++] = new DescriptorSetLayoutBinding
                    {
                        Binding = shaderBindings.UniformBlockBinding.Value,
                        DescriptorType = DescriptorType.UniformBuffer,
                        DescriptorCount = 1,
                        StageFlags = ShaderStageFlags.FragmentBit
                    };
                }

                var layoutInfo = new DescriptorSetLayoutCreateInfo
                {
                    SType = StructureType.DescriptorSetLayoutCreateInfo,
                    BindingCount = (uint)numBindings,
                    PBindings = bindings
                };
                if (_vk.CreateDescriptorSetLayout(_device, &layoutInfo, null, out data.DescriptorSetLayout) != Result.Success)
                    throw new InvalidOperationException("Failed to create shadow color descriptor layout.");

                var dsLayouts = stackalloc DescriptorSetLayout[2] { data.DescriptorSetLayout, data.DescriptorSetLayout };
                var allocInfo = new DescriptorSetAllocateInfo
                {
                    SType = StructureType.DescriptorSetAllocateInfo,
                    DescriptorPool = _descriptorPool,
                    DescriptorSetCount = 2,
                    PSetLayouts = dsLayouts
                };
                fixed (DescriptorSet* sets = data.DescriptorSets)
                {
                    if (_vk.AllocateDescriptorSets(_device, &allocInfo, sets) != Result.Success)
                        throw new InvalidOperationException("Failed to allocate shadow color descriptor sets.");
                }
            }

            var pushRange = new PushConstantRange
            {
                StageFlags = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
                Offset = 0,
                Size = (uint)sizeof(ShadowPushConstants)
            };
            int numLayouts = numBindings > 0 ? 1 : 0;
            var layouts = stackalloc DescriptorSetLayout[1];
            if (numLayouts == 1)
                layouts[0] = data.DescriptorSetLayout;

            var pipelineLayoutInfo = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = (uint)numLayouts,
                PSetLayouts = numLayouts > 0 ? layouts : null,
                PushConstantRangeCount = 1,
                PPushConstantRanges = &pushRange
            };
            if (_vk.CreatePipelineLayout(_device, &pipelineLayoutInfo, null, out data.PipelineLayout) != Result.Success)
                throw new InvalidOperationException("Failed to create shadow color pipeline layout.");

            var vertCode = VulkanShaderCompiler.LoadShaderBytes("shadow_bf.vert.spv");
            var fragCode = File.ReadAllBytes(spvPath);
            data.HalPipeline = CreateGraphicsPipeline(
                vertCode,
                fragCode,
                numLayouts == 1 ? new[] { data.DescriptorSetLayout } : Array.Empty<DescriptorSetLayout>(),
                1,
                depthTest: false,
                depthWrite: false,
                new[]
                {
                    new Vivid3D.Graphics.PushConstantRangeDesc
                    {
                        Stages = Vivid3D.Graphics.ShaderStage.Vertex | Vivid3D.Graphics.ShaderStage.Fragment,
                        Offset = 0,
                        Size = (uint)sizeof(ShadowPushConstants)
                    }
                },
                writeAlpha: true,
                additiveBlend: false,
                colorFormat: Format.R16G16B16A16Sfloat,
                cull: Vivid3D.Graphics.CullMode.None,
                colorBlends: [Vivid3D.Graphics.BlendState.Opaque],
                depthCompare: Vivid3D.Graphics.CompareOp.Less,
                hasDepthAttachment: true);

            _customShadowColorPipelines[spvPath] = data;
            return data;
        }

        private void DrawShadowCastersPreCulledECS(
            CommandBuffer cmd,
            in ShadowPushConstants basePush,
            ECSRegistry registry,
            int[] visibleCasterIndices,
            int startOffset,
            int count)
        {
            for (int i = 0; i < count; i++)
            {
                int casterIdx = visibleCasterIndices[startOffset + i];
                if ((uint)casterIdx >= (uint)_shadowCasterEntitiesScratch.Count)
                    continue;
                int e = _shadowCasterEntitiesScratch[casterIdx];
                ref var renderable = ref registry.Renderables[e];
                if (!IsRasterShadowCaster(renderable))
                    continue;

                var entityTransform = registry.Transforms[e];

                Mesh drawMesh = ResolveShadowLodMesh(renderable.Mesh!, entityTransform.WorldMatrix, basePush.View, out _);

                // Transparent Path only casts into translucent color cubes (dual-map pass 2).
                if (renderable.Material is UserMaterial skipUm && skipUm.UsesAlphaBlend)
                    continue;
                if (renderable.Material is MaterialPBR skipPbr && skipPbr.Transparent)
                    continue;

                var currentPush = basePush;
                currentPush.Model = entityTransform.WorldMatrix;

                uint indexCount;
                uint firstIndex;
                Vivid3D.Graphics.GPUBuffer indexBufferHandle;
                ulong indexBufferOffset;

                if (!TryResolveShadowDrawBuffers(renderable, drawMesh, out ulong vertexAddress, out indexCount, out firstIndex, out indexBufferHandle, out indexBufferOffset))
                    continue;

                currentPush.VertexAddress = vertexAddress;

                int albedoMapIdx = -1;
                Vector4 albedoColor = Vector4.One;
                Material? mat = renderable.Material;
                if (mat is MaterialPBR pbr)
                {
                    albedoColor = pbr.AlbedoColor;
                    if (pbr.AlbedoMap != null) albedoMapIdx = _rt.GetOrImportTexture(pbr.AlbedoMap);
                }
                else if (mat is MaterialTerrain terrainMat)
                {
                    if (terrainMat.Terrain?.Layers[0].AlbedoMap != null)
                        albedoMapIdx = _rt.GetOrImportTexture(terrainMat.Terrain.Layers[0].AlbedoMap);
                }
                else if (mat is MaterialSimple simple)
                {
                    albedoColor = simple.Color;
                    if (simple.DiffuseTexture != null) albedoMapIdx = _rt.GetOrImportTexture(simple.DiffuseTexture);
                }
                else if (mat is UserMaterial userMat)
                {
                    if (userMat.Textures.TryGetValue("AlbedoMap", out var texVal) && texVal != null)
                        albedoMapIdx = _rt.GetOrImportTexture(texVal);
                    else if (userMat.Textures.TryGetValue("uAlbedoMap", out texVal) && texVal != null)
                        albedoMapIdx = _rt.GetOrImportTexture(texVal);
                    else
                    {
                        foreach (var kvp in userMat.Textures)
                        {
                            if (kvp.Value != null && (kvp.Key.Contains("Albedo") || kvp.Key.Contains("Diffuse") || kvp.Key.Contains("tex") || kvp.Key.Contains("Tex")))
                            {
                                albedoMapIdx = _rt.GetOrImportTexture(kvp.Value);
                                break;
                            }
                        }
                        if (albedoMapIdx == -1)
                        {
                            foreach (var kvp in userMat.Textures)
                            {
                                if (kvp.Value != null)
                                {
                                    albedoMapIdx = _rt.GetOrImportTexture(kvp.Value);
                                    break;
                                }
                            }
                        }
                    }

                    var type = userMat.GetType();
                    var albedoProp = type.GetProperty("AlbedoColor") ?? type.GetProperty("uAlbedoColor");
                    if (albedoProp != null) albedoColor = (Vector4)(albedoProp.GetValue(userMat) ?? Vector4.One);
                }
                currentPush.AlbedoMapIdx = albedoMapIdx;
                currentPush.AlbedoColor = albedoColor;

                Hal(cmd).PushConstants(Vivid3D.Graphics.ShaderStage.Vertex | Vivid3D.Graphics.ShaderStage.Fragment, 0, (uint)sizeof(ShadowPushConstants), &currentPush);
                Hal(cmd).BindIndexBuffer(indexBufferHandle, indexBufferOffset, Vivid3D.Graphics.IndexType.UInt32);
                Hal(cmd).DrawIndexed(indexCount, 1, firstIndex, 0, 0);
            }
        }

        /// <summary>Face size for a point light's cube. Slot mode: every slot is the same pool size.</summary>
        private uint PointShadowFaceFor(ELight light)
        {
            if (VulkanShadowBudget.SlotModeActive)
                return (uint)EngineSettings.ResolveShadowMapPixels(Light3DType.Point, LightShadowQualityUtil.MidPixels);
            return (uint)EngineSettings.ResolveShadowMapPixels(
                Light3DType.Point,
                light.EffectiveShadowResolution > 0 ? light.EffectiveShadowResolution
                    : light.ShadowResolution > 0 ? light.ShadowResolution : LightShadowQualityUtil.MidPixels);
        }

        /// <summary>Allocate slots 0..count-1 once; release cubes above <paramref name="count"/>.</summary>
        private void EnsurePointSlotPool(int count)
        {
            uint face = PointShadowFaceFor(default);
            for (int s = 0; s < count; s++)
                EnsureShadowCubemap(s, face);

            for (int s = count; s < _shadowCubemaps.Count; s++)
            {
                if (_shadowCubemaps[s].ColorImage.Handle == 0 && _shadowCubemaps[s].Image.Handle == 0)
                    continue;
                DestroyShadowCubemap(_shadowCubemaps[s]);
                // Empty placeholder (no images): EnsureShadowCubemap recreates it if the slot is used again.
                _shadowCubemaps[s] = new VulkanShadowCubemap();
                _shadowCubemapLayouts[s] = ImageLayout.Undefined;
                _shadowColorCubemapLayouts[s] = ImageLayout.Undefined;
            }
        }

        /// <summary>Spot 2D maps for pool slots base..base+count-1; release any above that in the pool range.</summary>
        private void EnsureSpotSlotPool(int baseIdx, int count)
        {
            uint face = (uint)EngineSettings.ResolveShadowMapPixels(Light3DType.Spot, LightShadowQualityUtil.MidPixels);
            for (int s = baseIdx; s < baseIdx + count; s++)
                EnsureShadow2DMap(s, face);
        }

        /// <summary>Spot pool slot changed owner (pool-local slot index).</summary>
        private void InvalidateSpotSlot(int slot)
        {
            int abs = _spotSlotBase + slot;
            if (abs < 0 || abs >= MaxShadowSlots)
                return;
            _shadowMapValid[abs] = false;
            _shadowsDirty[0] = true;
            _shadowsDirty[1] = true;
        }

        /// <summary>A slot changed owner: drop everything cached for it so the new light renders fresh.</summary>
        private void InvalidatePointSlot(int slot)
        {
            if (slot < 0 || slot >= MaxShadowSlots)
                return;
            ClearPointFaceSlot(_pointDynamicFaceValid, _pointDynamicFaceHash, slot);
            ClearPointFaceSlot(_pointStaticFaceValid, _pointStaticFaceHash, slot);
            if ((uint)slot < (uint)_pointDynamicLightValid.Length)
                _pointDynamicLightValid[slot] = false;
            _shadowMapValid[slot] = false;
            _shadowsDirty[0] = true;
            _shadowsDirty[1] = true;
        }

        private VulkanShadowCubemap EnsureShadowCubemap(int slot, uint size)
        {
            while (_shadowCubemaps.Count <= slot)
            {
                _shadowCubemaps.Add(CreateShadowCubemap(size));
                _shadowCubemapLayouts.Add(ImageLayout.Undefined);
                _shadowColorCubemapLayouts.Add(ImageLayout.Undefined);
            }

            if (_shadowCubemaps[slot].Size != size || _shadowCubemaps[slot].ColorImage.Handle == 0)
            {
                DestroyShadowCubemap(_shadowCubemaps[slot]);
                _shadowCubemaps[slot] = CreateShadowCubemap(size);
                _shadowCubemapLayouts[slot] = ImageLayout.Undefined;
                _shadowColorCubemapLayouts[slot] = ImageLayout.Undefined;
                ClearPointFaceSlot(_pointDynamicFaceValid, _pointDynamicFaceHash, slot);
                if ((uint)slot < (uint)_pointDynamicLightValid.Length)
                    _pointDynamicLightValid[slot] = false;
                _shadowsDirty[0] = true;
                _shadowsDirty[1] = true;
            }

            return _shadowCubemaps[slot];
        }

        private VulkanShadow2DMap EnsureShadow2DMap(int slot, uint size)
        {
            while (_shadow2DMaps.Count <= slot)
            {
                _shadow2DMaps.Add(CreateShadow2DMap(size));
                _shadow2DLayouts.Add(ImageLayout.Undefined);
            }

            if (_shadow2DMaps[slot].Size != size)
            {
                DestroyShadow2DMap(_shadow2DMaps[slot]);
                _shadow2DMaps[slot] = CreateShadow2DMap(size);
                _shadow2DLayouts[slot] = ImageLayout.Undefined;
                _shadowsDirty[0] = true;
                _shadowsDirty[1] = true;
                InvalidateCsmStaticCache(slot);
            }

            return _shadow2DMaps[slot];
        }

        private VulkanShadow2DMap EnsureCsmStaticCacheMap(int slot, uint size)
        {
            while (_csmStaticCacheMaps.Count <= slot)
            {
                _csmStaticCacheMaps.Add(CreateShadow2DMap(size));
                _csmStaticCacheLayouts.Add(ImageLayout.Undefined);
            }

            if (_csmStaticCacheMaps[slot].Size != size)
            {
                DestroyShadow2DMap(_csmStaticCacheMaps[slot]);
                _csmStaticCacheMaps[slot] = CreateShadow2DMap(size);
                _csmStaticCacheLayouts[slot] = ImageLayout.Undefined;
                InvalidateCsmStaticCache(slot);
            }

            return _csmStaticCacheMaps[slot];
        }

        private void DestroyShadow2DMap(VulkanShadow2DMap map)
        {
            try { ResourceLoadTrace.ClearGpuResourcesByNamePrefix($"shadow.2d.depth 0x{map.Image.Handle:x};"); }
            catch { /* ignore */ }
            if (map.DepthView.Handle != 0)
                _vk.DestroyImageView(_device, map.DepthView, null);
            if (map.Image.Handle != 0)
                _vk.DestroyImage(_device, map.Image, null);
            if (map.Memory.Handle != 0)
                _vk.FreeMemory(_device, map.Memory, null);
            map.DepthView = default;
            map.Image = default;
            map.Memory = default;
            map.Size = 0;
        }

        private void RenderShadowsECS(CommandBuffer cmd, List<int> lightIndices, ECSRegistry registry)
        {
            NotePointShadowDiagStart();
            _shadowCpuCasterDraws = 0;
            _shadowIndirectUsed = false;
            _shadowIndirectReady = false;
            if (_appliedShadow2DViewportConvention != Shadow2DViewportConvention)
            {
                Array.Fill(_shadowMapValid, false);
                _appliedShadow2DViewportConvention = Shadow2DViewportConvention;
            }

            bool vsmEnabled = UseVirtualShadowMaps;
            bool mixedMode = vsmEnabled && GameRenderer.VsmPointLightsOnly;
            bool csmDirectional = !_minimalToolPreview && GameRenderer.EnableDirectionalCSM;

            // Full VSM without point-only: still render directional CSM when enabled.
            // Otherwise celestial sun gets Pad2=1 / no map and stays fully lit.
            if (vsmEnabled && !mixedMode && !csmDirectional)
            {
                WriteSceneGpuSpan(cmd, SceneGpuStamp.CsmStart, SceneGpuStamp.CsmEnd);
                _psLights.AppendLine("  path=vsm (traditional cubes skipped)");
                FlushPointShadowDiag();
                return;
            }

            // Flax/Olo-style: no shadow-casting lights → skip atlas setup + caster lists.
            bool anyShadowLight = false;
            for (int si = 0; si < lightIndices.Count; si++)
            {
                var sl = registry.Lights[lightIndices[si]];
                if (sl.CastShadows && sl.ShadowMapIdx >= 0)
                {
                    anyShadowLight = true;
                    break;
                }
            }
            if (!anyShadowLight)
            {
                WriteSceneGpuSpan(cmd, SceneGpuStamp.CsmStart, SceneGpuStamp.CsmEnd);
                FlushPointShadowDiag();
                return;
            }

            var zRemap = new Matrix4(
                1, 0, 0, 0,
                0, 1, 0, 0,
                0, 0, 0.5f, 0,
                0, 0, 0.5f, 1
            );

            int shadowMapsSkipped = 0;
            int pointShadowDepthFacesSkipped = 0;
            int pointShadowColorFacesSkipped = 0;
            bool csmGpuStamped = false;

            // Traditional spot maps cache by light params only. Invalidate when Dynamic casters
            // move (MovementType.Static pose is ignored — same policy as directional clipmaps).
            // Structure / mesh edits bump the geometry epoch separately.
            if (_shadowPoseSerialSeen != GameGraph.ShadowDynamicPoseSerial)
            {
                InvalidateTraditionalShadowMapsIfCastersMoved(registry);
                _shadowPoseSerialSeen = GameGraph.ShadowDynamicPoseSerial;
            }
            if (_shadowClassEpoch != _shadowGeometryEpoch)
            {
                _shadowClassTranslucent = HasTranslucentShadowCasters(registry);
                _shadowClassEpoch = _shadowGeometryEpoch;
            }
            // Dynamic movers can appear without a geometry-epoch bump — re-evaluate each frame.
            _shadowClassDynamic = HasDynamicPointShadowPose(registry);
            bool translucentShadowCasters = _shadowClassTranslucent;
            bool dynamicShadowPose = _shadowClassDynamic;
            InvalidatePointSplitFacesOnPlayBoundary();
            bool needLegacyShadowPass = false;
            for (int li = 0; li < lightIndices.Count; li++)
            {
                var probe = registry.Lights[lightIndices[li]];
                if (!probe.CastShadows || probe.ShadowMapIdx < 0)
                    continue;
                bool splitPoint = probe.Type == Light3DType.Point
                    && probe.Mobility != LightMobility.Moving
                    && !translucentShadowCasters;
                if (probe.Type == Light3DType.Directional && GameRenderer.EnableDirectionalCSM)
                    continue;
                if (!splitPoint)
                {
                    needLegacyShadowPass = true;
                    break;
                }
            }
            if (needLegacyShadowPass)
            {
                PrepareShadowIndirect(registry);
                EnsurePointFaceIndirectCapacity();
            }

            for (int i = 0; i < lightIndices.Count; i++)
            {
                int entityIdx = lightIndices[i];
                var light = registry.Lights[entityIdx];
                if (!light.CastShadows || light.ShadowMapIdx < 0)
                    continue;

                // In mixed/full-VSM+CSM mode, point lights are handled by VSM — unless translucent
                // casters force traditional colored cubemaps.
                if (vsmEnabled && light.Type == Light3DType.Point && !GameRenderer.ForceTraditionalPointShadowCubes)
                    continue;

                // Full VSM without CSM: skip non-directional traditional maps.
                if (vsmEnabled && !mixedMode && light.Type != Light3DType.Directional)
                    continue;

                var transform = registry.Transforms[entityIdx];
                var lightPos = transform.WorldMatrix.ExtractTranslation();
                float far = light.Type == Light3DType.Directional
                    ? Math.Max(light.Range, 100f)
                    : Math.Max(light.Range, 0.11f);
                uint shadowRes = light.Type == Light3DType.Point
                    ? PointShadowFaceFor(light)
                    : light.Type == Light3DType.Spot && VulkanShadowBudget.SlotModeActive
                    ? (uint)EngineSettings.ResolveShadowMapPixels(Light3DType.Spot, LightShadowQualityUtil.MidPixels)
                    : (uint)EngineSettings.ResolveShadowMapPixels(
                        light.Type,
                        light.ShadowResolution > 0 ? light.ShadowResolution : LightShadowQualityUtil.MidPixels);
                int slot = light.ShadowMapIdx;

                // Split point cubes decide per face. The light-parameter cache would skip that
                // check and freeze a mover whose root pose is still inside the cache threshold.
                if (light.Type == Light3DType.Point
                    && light.Mobility != LightMobility.Moving
                    && !translucentShadowCasters)
                {
                    // Cubes are already filled and neither the light nor a caster has moved.
                    // Re-hashing every face still walks the whole scene, which is the cost
                    // left after the GPU draws themselves have stopped.
                    if (!dynamicShadowPose
                        && PointSplitCubesReady(slot)
                        && TryReuseShadowMap(slot, light, transform, shadowRes))
                    {
                        NotePointShadowLight(light, slot, shadowRes, "split-held");
                        NotePointShadowSkipped();
                        continue;
                    }
                    NotePointShadowLight(light, slot, shadowRes, "split");
                    RenderSplitPointShadowCubes(cmd, slot, shadowRes, lightPos, far, zRemap, registry);
                    StoreShadowMapCache(slot, light, transform, shadowRes);
                    continue;
                }

                // Directional clipmap owns its own dirty detection (pose hash / scroll).
                // Never skip it via TryReuseShadowMap — that cache is light+camera only and
                // missed static gizmo moves (especially after FreezeTraditionalShadowCache).
                bool directionalClipmap = light.Type == Light3DType.Directional
                    && !_minimalToolPreview
                    && GameRenderer.EnableDirectionalCSM;
                if (directionalClipmap)
                {
                    NotePointShadowLight(light, slot, shadowRes, "directional-clipmap");
                    NotePointShadowDirectional();
                    if (!csmGpuStamped)
                    {
                        bool deferFluxShadows = GameRenderer.MeshletsEnabled && GameRenderer.MeshletFlux
                            && _clusterLodReady && _rt.Context.SupportsMeshShaders
                            && !_clusterDispatchThisFrame && !_waterPlanarPassActive;
                        if (deferFluxShadows)
                            _fluxDirectionalDeferred = true;
                        else
                        {
                            WriteSceneGpuStamp(cmd, SceneGpuStamp.CsmStart);
                            RenderDirectionalClipmaps(cmd, registry, lightIndices);
                            WriteSceneGpuStamp(cmd, SceneGpuStamp.CsmEnd);
                        }
                        csmGpuStamped = true;
                    }
                    if (!_loggedDirectionalCsmOnce)
                    {
                        _loggedDirectionalCsmOnce = true;
                        bool celestial = Math.Abs(light.SourceRadius - (-7777f)) < 0.1f;
                        Console.WriteLine(
                            $"[CSM] Directional shadows active (slot={slot}, res={shadowRes}, " +
                            $"celestial={celestial}, VSM={GameRenderer.EnableVirtualShadowMaps}, " +
                            $"VsmPointOnly={GameRenderer.VsmPointLightsOnly}).");
                    }
                    StoreShadowMapCache(slot, light, transform, shadowRes);
                    continue;
                }

                if (TryReuseShadowMap(slot, light, transform, shadowRes)
                    && (light.Type != Light3DType.Directional || TryReuseDirectionalCsmView(slot)))
                {
                    if (light.Type == Light3DType.Directional || light.Type == Light3DType.Spot)
                    {
                        light.ShadowView = _lastShadowView[slot];
                        light.ShadowProj = _lastShadowProj[slot];
                        registry.Lights[entityIdx] = light;
                    }
                    NotePointShadowLight(light, slot, shadowRes, "cached");
                    NotePointShadowSkipped();
                    shadowMapsSkipped++;
                    continue;
                }

                if (light.Type == Light3DType.Point)
                {
                    NotePointShadowLight(light, slot, shadowRes, light.Mobility == LightMobility.Moving ? "brute-moving" : "brute-translucent");
                    NotePointShadowBruteFaces(6);
                    var cubemap = EnsureShadowCubemap(slot, shadowRes);
                    var shadowOldLayout = _shadowCubemapLayouts[slot];
                    TransitionImageLayout(cmd, cubemap.Image, Format.D32Sfloat, shadowOldLayout, ImageLayout.DepthStencilAttachmentOptimal, ImageAspectFlags.DepthBit, 1, 6);
                    _shadowCubemapLayouts[slot] = ImageLayout.DepthStencilAttachmentOptimal;

                    // No Transparent Path casters: one white clear for the whole cube, skip 6 color passes.
                    bool needTranslucentFaces = HasTranslucentShadowCasters(registry);
                    if (needTranslucentFaces)
                    {
                        var colorOldLayout = _shadowColorCubemapLayouts[slot];
                        TransitionImageLayout(cmd, cubemap.ColorImage, Format.R16G16B16A16Sfloat, colorOldLayout, ImageLayout.ColorAttachmentOptimal, ImageAspectFlags.ColorBit, 1, 6);
                        _shadowColorCubemapLayouts[slot] = ImageLayout.ColorAttachmentOptimal;
                    }
                    else
                    {
                        var colorOldLayout = _shadowColorCubemapLayouts[slot];
                        TransitionImageLayout(cmd, cubemap.ColorImage, Format.R16G16B16A16Sfloat, colorOldLayout, ImageLayout.TransferDstOptimal, ImageAspectFlags.ColorBit, 1, 6);
                        ClearColorImageWhite(cmd, cubemap.ColorImage, 6);
                        TransitionImageLayout(cmd, cubemap.ColorImage, Format.R16G16B16A16Sfloat, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal, ImageAspectFlags.ColorBit, 1, 6);
                        _shadowColorCubemapLayouts[slot] = ImageLayout.ShaderReadOnlyOptimal;
                    }

                    float shadowFar = far * PointShadowFarScale;
                    var proj = Matrix4.CreatePerspectiveFieldOfView(MathHelper.PiOver2, 1.0f, PointShadowNearPlane, shadowFar) * zRemap;
                    Vector3[] targets = { lightPos + Vector3.UnitX, lightPos - Vector3.UnitX, lightPos + Vector3.UnitY, lightPos - Vector3.UnitY, lightPos + Vector3.UnitZ, lightPos - Vector3.UnitZ };
                    Vector3[] ups = { -Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ, -Vector3.UnitY, -Vector3.UnitY };

                    int facesDepthSkipped = 0;
                    int facesColorSkipped = 0;

                    // Dual maps: (1) opaque-only depth cube (2) translucent-only RGB T cube.
                    // Multiply at shade time so objects behind glass still cast hard umbras.
                    for (int f = 0; f < 6; f++)
                    {
                        var view = Matrix4.LookAt(lightPos, targets[f], ups[f]);
                        var push2 = new ShadowPushConstants { Model = Matrix4.Identity, View = view, Proj = proj, LightPos = lightPos, FarPlane = shadowFar, LightType = 0 };

                        // Pass 1 — canonical six-pass omnidirectional depth cube.
                        // Submit every in-range opaque caster; projection clipping owns
                        // face boundaries. This is intentionally authoritative rather
                        // than relying on the old indirect/AABB face-skip heuristics.
                        var depthAttachment = new RenderingAttachmentInfo
                        {
                            SType = StructureType.RenderingAttachmentInfo,
                            ImageView = cubemap.FaceViews[f],
                            ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
                            LoadOp = AttachmentLoadOp.Clear,
                            StoreOp = AttachmentStoreOp.Store,
                            ClearValue = new ClearValue { DepthStencil = new ClearDepthStencilValue(1.0f, 0) }
                        };
                        var depthOnlyInfo = new RenderingInfo
                        {
                            SType = StructureType.RenderingInfo,
                            RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D(shadowRes, shadowRes)),
                            LayerCount = 1,
                            PDepthAttachment = &depthAttachment
                        };
                        BeginHalRendering(cmd, &depthOnlyInfo);
                        Hal(cmd).BindPipeline(_halShadowPipeline);
                        var texDSDepth = _rt.TextureDescriptorSet;
                        BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, _halShadowPipeline, 0, 1, &texDSDepth);
                        var viewport2 = new Viewport(0, 0, shadowRes, shadowRes, 0, 1);
                        SetViewport(cmd, in viewport2);
                        var scissor2 = new Rect2D(new Offset2D(0, 0), new Extent2D(shadowRes, shadowRes));
                        SetScissor(cmd, in scissor2);
                        _pointShadowCasterFilter = PointShadowCasterFilter.OpaqueOnly;
                        DrawShadowCastersECS(cmd, push2, registry, lightPos, far);
                        Hal(cmd).EndRendering();

                        if (!needTranslucentFaces)
                            continue;

                        // Pass 2 — translucent color (preserve opaque depth; no depth writes)
                        var colorAttachment = new RenderingAttachmentInfo
                        {
                            SType = StructureType.RenderingAttachmentInfo,
                            ImageView = cubemap.ColorFaceViews[f],
                            ImageLayout = ImageLayout.ColorAttachmentOptimal,
                            LoadOp = AttachmentLoadOp.Clear,
                            StoreOp = AttachmentStoreOp.Store,
                            ClearValue = new ClearValue { Color = new ClearColorValue(1f, 1f, 1f, 1f) }
                        };
                        var depthLoad = new RenderingAttachmentInfo
                        {
                            SType = StructureType.RenderingAttachmentInfo,
                            ImageView = cubemap.FaceViews[f],
                            ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
                            LoadOp = AttachmentLoadOp.Load,
                            StoreOp = AttachmentStoreOp.Store,
                            ClearValue = new ClearValue { DepthStencil = new ClearDepthStencilValue(1.0f, 0) }
                        };
                        var colorInfo = new RenderingInfo
                        {
                            SType = StructureType.RenderingInfo,
                            RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D(shadowRes, shadowRes)),
                            LayerCount = 1,
                            ColorAttachmentCount = 1,
                            PColorAttachments = &colorAttachment,
                            PDepthAttachment = &depthLoad
                        };
                        BeginHalRendering(cmd, &colorInfo);
                        Hal(cmd).BindPipeline(_halShadowCubeTranslucentPipeline);
                        var texDSColor = _rt.TextureDescriptorSet;
                        BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, _halShadowCubeTranslucentPipeline, 0, 1, &texDSColor);
                        var viewportColor = new Viewport(0, 0, shadowRes, shadowRes, 0, 1);
                        SetViewport(cmd, in viewportColor);
                        var scissorColor = new Rect2D(new Offset2D(0, 0), new Extent2D(shadowRes, shadowRes));
                        SetScissor(cmd, in scissorColor);
                        _pointShadowCasterFilter = PointShadowCasterFilter.TranslucentOnly;
                        DrawShadowCastersECS(cmd, push2, registry, lightPos, far);
                        _pointShadowCasterFilter = PointShadowCasterFilter.SkipTranslucent;
                        Hal(cmd).EndRendering();
                    }

                    _pointShadowCasterFilter = PointShadowCasterFilter.SkipTranslucent;
                    TransitionImageLayout(cmd, cubemap.Image, Format.D32Sfloat, ImageLayout.DepthStencilAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal, ImageAspectFlags.DepthBit, 1, 6);
                    _shadowCubemapLayouts[slot] = ImageLayout.ShaderReadOnlyOptimal;
                    if (needTranslucentFaces)
                    {
                        TransitionImageLayout(cmd, cubemap.ColorImage, Format.R16G16B16A16Sfloat, ImageLayout.ColorAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal, ImageAspectFlags.ColorBit, 1, 6);
                        _shadowColorCubemapLayouts[slot] = ImageLayout.ShaderReadOnlyOptimal;
                        pointShadowColorFacesSkipped += facesColorSkipped;
                    }
                    else
                        pointShadowColorFacesSkipped += 6;
                    pointShadowDepthFacesSkipped += facesDepthSkipped;
                }
                else
                {
                    Vector3 lightDir = light.Direction.LengthSquared > 1e-6f ? Vector3.Normalize(light.Direction) : -Vector3.UnitZ;
                    Vector3 up = Math.Abs(Vector3.Dot(lightDir, Vector3.UnitY)) > 0.99f ? Vector3.UnitZ : Vector3.UnitY;

                    NotePointShadowLight(light, slot, shadowRes, light.Type == Light3DType.Spot ? "spot" : "directional-2d");
                    NotePointShadowSpot();
                    var map2D = EnsureShadow2DMap(slot, shadowRes);
                    var shadowOldLayout = _shadow2DLayouts[slot];
                    TransitionImageLayout(cmd, map2D.Image, Format.D32Sfloat, shadowOldLayout, ImageLayout.DepthStencilAttachmentOptimal, ImageAspectFlags.DepthBit);
                    _shadow2DLayouts[slot] = ImageLayout.DepthStencilAttachmentOptimal;

                    Matrix4 view;
                    Matrix4 proj;
                    int lightType;

                    if (light.Type == Light3DType.Spot)
                    {
                        view = Matrix4.LookAt(lightPos, lightPos + lightDir, up);
                        float fov = MathHelper.DegreesToRadians(Math.Max(light.OuterAngle, 5f) * 2f);
                        proj = Matrix4.CreatePerspectiveFieldOfView(fov, 1.0f, 0.1f, far * 1.5f) * zRemap;
                        lightType = 2;
                    }
                    else
                    {
                        float orthoSize = GetDirectionalShadowOrthoSize(light);
                        var focus = ComputeDirectionalShadowFocusWithCasters(registry, lightDir, up, orthoSize, shadowRes);
                        var shadowOrigin = focus - lightDir * orthoSize;
                        view = Matrix4.LookAt(shadowOrigin, focus, up);
                        proj = Matrix4.CreateOrthographicOffCenter(-orthoSize, orthoSize, -orthoSize, orthoSize, 0.1f, orthoSize * 4f) * zRemap;
                        lightType = 1;
                        lightPos = focus;
                        far = orthoSize * 4f;
                    }

                    // Keep view/proj separate (same as VSM / shadow_bf_2d.vert). Combined packing
                    // fights OpenTK row-major → GLSL column-major upload and breaks spot shadows.
                    light.ShadowView = view;
                    light.ShadowProj = proj;
                    _lastShadowView[slot] = light.ShadowView;
                    _lastShadowProj[slot] = light.ShadowProj;
                    registry.Lights[entityIdx] = light;

                    bool renderedByRust = false;
                    if (_rustRasterDispatchReady && GameRendererRust.Current != null)
                    {
                        renderedByRust = TryRecordDirectional2DShadowRust(cmd, map2D, shadowRes, view, proj, lightPos, far, lightType, registry);
                    }

                    if (!renderedByRust)
                    {
                        var depthAttachment = new RenderingAttachmentInfo { SType = StructureType.RenderingAttachmentInfo, ImageView = map2D.DepthView, ImageLayout = ImageLayout.DepthStencilAttachmentOptimal, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store, ClearValue = new ClearValue { DepthStencil = new ClearDepthStencilValue(1.0f, 0) } };
                        var renderingInfo = new RenderingInfo { SType = StructureType.RenderingInfo, RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D(shadowRes, shadowRes)), LayerCount = 1, PDepthAttachment = &depthAttachment };

                        BeginHalRendering(cmd, &renderingInfo);
                        Hal(cmd).BindPipeline(_halShadow2DPipeline);
                        var texDS = _rt.TextureDescriptorSet;
                        BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, _halShadow2DPipeline, 0, 1, &texDS);

                        // Positive viewport matches Shadow2D sampling (ndc * 0.5 + 0.5).
                        // A flipped viewport was inverting blocker rows vs. projective UVs and
                        // produced streaky/sheared spot shadows (CSM uses positive too).
                        var viewport = new Viewport(0, 0, shadowRes, shadowRes, 0, 1);
                        SetViewport(cmd, in viewport);
                        var scissor = new Rect2D(new Offset2D(0, 0), new Extent2D(shadowRes, shadowRes));
                        SetScissor(cmd, in scissor);

                        var push = new ShadowPushConstants { Model = Matrix4.Identity, View = view, Proj = proj, LightPos = lightPos, FarPlane = far, LightType = lightType };
                        bool drewIndirect = (lightType == 1 || lightType == 2)
                            ? DrawDirectionalCascadeIndirect(cmd, push, registry)
                            : DrawShadowMapIndirect(cmd, push);
                        if (!drewIndirect)
                            DrawShadowCastersECS(cmd, push, registry, lightPos, far);
                        Hal(cmd).EndRendering();
                    }

                    TransitionImageLayout(cmd, map2D.Image, Format.D32Sfloat, ImageLayout.DepthStencilAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal, ImageAspectFlags.DepthBit);
                    _shadow2DLayouts[slot] = ImageLayout.ShaderReadOnlyOptimal;
                }

                _shadowsDirty[0] = true;
                _shadowsDirty[1] = true;
                StoreShadowMapCache(slot, light, transform, shadowRes);
            }

            if (!csmGpuStamped)
                WriteSceneGpuSpan(cmd, SceneGpuStamp.CsmStart, SceneGpuStamp.CsmEnd);
            FlushPointShadowDiag();
        }

        private void PreUpdateShadowsECS(List<int> lightIndices, ECSRegistry registry)
        {
            if (_disposed || _device.Handle == 0)
                return;
            int shadowIdx = 0;
            _vsmShadowLightCount = 0;
            bool vsmEnabled = UseVirtualShadowMaps;
            bool mixedMode = vsmEnabled && GameRenderer.VsmPointLightsOnly;
            int maxSlots = vsmEnabled ? (int)VsmSettings.MaxLights : 16;

            // VSM permanently off — point lights always use traditional cubemaps.
            _vsmShadowLightCount = 0;

            bool slotMode = VulkanShadowBudget.SlotModeActive;
            if (slotMode)
            {
                // Fixed point-shadow pool: N cubes, reused. The closest / brightest lights hold the slots.
                int slots = Math.Clamp(EngineSettings.ShadowBudgetSlots, 1, 16);
                int spotSlots = Math.Clamp(EngineSettings.ShadowBudgetSpotSlots, 1, 16);
                // Index layout: point cubes 0..N-1, spot 2D maps N..N+M-1, everything else after.
                _spotSlotBase = slots;
                _shadowBudget.AssignSlots(lightIndices, registry, _rt.CurrentCamPos, slots, Light3DType.Point, InvalidatePointSlot);
                _spotBudget.AssignSlots(lightIndices, registry, _rt.CurrentCamPos, spotSlots, Light3DType.Spot, InvalidateSpotSlot);
                EnsurePointSlotPool(slots);
                EnsureSpotSlotPool(_spotSlotBase, spotSlots);
                shadowIdx = slots + spotSlots;
                maxSlots = Math.Min(MaxShadowSlots, shadowIdx + 16);
            }
            else
            {
                // VRAM-governed point-light face sizes (writes ELight.EffectiveShadowResolution).
                ulong usedVram = 0, totalVram = 0;
                if (!Vivid3D.Graphics.GpuVramMonitor.TryGet(out usedVram, out totalVram))
                    usedVram = 0;
                _shadowBudget.Update(lightIndices, registry, _rt.CurrentCamPos,
                    VulkanShadowBudget.Enabled ? GpuGraphicsCaps.DeviceLocalHeapBytes : ulong.MaxValue,
                    usedVram);
            }

            for (int i = 0; i < lightIndices.Count; i++)
            {
                int entityIdx = lightIndices[i];
                var light = registry.Lights[entityIdx];

                light.ShadowMapIdx = -1;
                light.ShadowView = Matrix4.Identity;
                light.ShadowProj = Matrix4.Identity;

                if (slotMode && light.Type == Light3DType.Point)
                {
                    if (light.CastShadows && _shadowBudget.SlotOfEntity.TryGetValue(entityIdx, out int slot))
                        light.ShadowMapIdx = slot;
                }
                else if (slotMode && light.Type == Light3DType.Spot)
                {
                    if (light.CastShadows && _spotBudget.SlotOfEntity.TryGetValue(entityIdx, out int spotSlot))
                        light.ShadowMapIdx = _spotSlotBase + spotSlot;
                }
                else if (light.CastShadows && shadowIdx < maxSlots)
                {
                    light.ShadowMapIdx = shadowIdx++;
                }

                if (light.CastShadows && light.Type == Light3DType.Point && light.Mobility != LightMobility.Moving && light.ShadowMapIdx >= 0)
                {
                    uint face = PointShadowFaceFor(light);
                    EnsureShadowCubemap(light.ShadowMapIdx, face);
                    EnsureStaticShadowCubemap(light.ShadowMapIdx, face);
                }

                registry.Lights[entityIdx] = light;
            }

        }

        private bool HasTranslucentShadowCasters(ECSRegistry registry)
        {
            EnsureShadowCasterEntityList(registry);
            for (int i = 0; i < _shadowCasterEntitiesScratch.Count; i++)
            {
                int e = _shadowCasterEntitiesScratch[i];
                if (registry.Renderables[e].Material is UserMaterial um && um.UsesAlphaBlend)
                    return true;
            }
            return false;
        }

        private void RenderNodeShadowRecursive(CommandBuffer cmd, GraphNode currentNode, ShadowPushConstants push)
        {
            if (!currentNode.IsActive || !currentNode.IsVisible) return;
            var currentPush = push;
            currentPush.Model = currentNode.WorldMatrix;

            foreach (var comp in currentNode.Components)
            {
                if (comp.IsEnabled)
                {
                    Mesh? mesh = (comp is StaticMeshComponent smc) ? smc.Mesh : (comp is SkeletalMeshComponent skmc) ? skmc.Mesh : null;
                    if (mesh == null) continue;

                    var res = _rt.GetOrImportMesh(mesh);
                    currentPush.Model = currentNode.WorldMatrix;
                    
                    ulong vAddr = res.VertexBuffer.GetDeviceAddress();
                    if (comp is SkeletalMeshComponent skmc2)
                    {
                        var skInst = _rt.TryGetCachedSkeletalInstance(skmc2, out var inst) ? inst : null;
                        if (skInst != null)
                            vAddr = skInst.CurrentBuffer.GetDeviceAddress();
                    }
                    currentPush.VertexAddress = vAddr;

                    Material? mat = (comp is StaticMeshComponent smcMat) ? smcMat.Material : (comp is SkeletalMeshComponent skmcMat) ? skmcMat.Material : null;
                    int albedoMapIdx = -1;
                    Vector4 albedoColor = Vector4.One;
                    if (mat is MaterialPBR pbr)
                    {
                        albedoColor = pbr.AlbedoColor;
                        if (pbr.AlbedoMap != null) albedoMapIdx = _rt.GetOrImportTexture(pbr.AlbedoMap);
                    }
                    else if (mat is MaterialTerrain terrainMat)
                    {
                        if (terrainMat.Terrain?.Layers[0].AlbedoMap != null)
                            albedoMapIdx = _rt.GetOrImportTexture(terrainMat.Terrain.Layers[0].AlbedoMap);
                    }
                    else if (mat is MaterialSimple simple)
                    {
                        albedoColor = simple.Color;
                        if (simple.DiffuseTexture != null) albedoMapIdx = _rt.GetOrImportTexture(simple.DiffuseTexture);
                    }
                    else if (mat is UserMaterial userMat)
                    {
                        if (userMat.Textures.TryGetValue("AlbedoMap", out var texVal) && texVal != null)
                        {
                            albedoMapIdx = _rt.GetOrImportTexture(texVal);
                        }
                        else if (userMat.Textures.TryGetValue("uAlbedoMap", out texVal) && texVal != null)
                        {
                            albedoMapIdx = _rt.GetOrImportTexture(texVal);
                        }
                        else
                        {
                            foreach (var kvp in userMat.Textures)
                            {
                                if (kvp.Value != null && (kvp.Key.Contains("Albedo") || kvp.Key.Contains("Diffuse") || kvp.Key.Contains("tex") || kvp.Key.Contains("Tex")))
                                {
                                    albedoMapIdx = _rt.GetOrImportTexture(kvp.Value);
                                    break;
                                }
                            }
                            if (albedoMapIdx == -1 && userMat.Textures.Count > 0)
                            {
                                foreach (var kvp in userMat.Textures)
                                {
                                    if (kvp.Value != null)
                                    {
                                        albedoMapIdx = _rt.GetOrImportTexture(kvp.Value);
                                        break;
                                    }
                                }
                            }
                        }

                        var type = userMat.GetType();
                        var albedoProp = type.GetProperty("AlbedoColor") ?? type.GetProperty("uAlbedoColor");
                        if (albedoProp != null) albedoColor = (Vector4)(albedoProp.GetValue(userMat) ?? Vector4.One);
                    }
                    currentPush.AlbedoMapIdx = albedoMapIdx;
                    currentPush.AlbedoColor = albedoColor;

                    Hal(cmd).PushConstants(Vivid3D.Graphics.ShaderStage.Vertex | Vivid3D.Graphics.ShaderStage.Fragment, 0, (uint)sizeof(ShadowPushConstants), &currentPush);
                    Hal(cmd).BindIndexBuffer(HalBuffer(res.IndexBuffer, Vivid3D.Graphics.GPUBufferUsage.Index), 0, Vivid3D.Graphics.IndexType.UInt32);
                    Hal(cmd).DrawIndexed(res.IndexCount, 1, 0, 0, 0);
                }
            }

            foreach (var child in currentNode.Children)
            {
                if (child is GraphNode gn) RenderNodeShadowRecursive(cmd, gn, currentPush);
            }
        }

        private void CollectLights(GameGraph graph, List<GameLight3D> lights)
        {
            foreach (var root in graph.Roots) CollectLightsRecursive(root, lights);
        }

        private void CollectLightsRecursive(GameObject node, List<GameLight3D> lights)
        {
            if (!node.IsActive) return;
            if (node is GraphNode gn && !gn.IsVisible) return;

            foreach (var child in node.Children)
            {
                if (child is GameLight3D l && l.IsEnabled && l.IsActive)
                    lights.Add(l);
                else if (child is not NodeComponent)
                    CollectLightsRecursive(child, lights);
            }
        }

        private DescriptorSet GetMaterialDescriptorSet(MaterialPBR mat)
        {
            if (mat.AlbedoMap != null) _rt.GetOrImportTexture(mat.AlbedoMap);
            if (mat.NormalMap != null) _rt.GetOrImportTexture(mat.NormalMap);
            if (mat.MetallicMap != null) _rt.GetOrImportTexture(mat.MetallicMap);
            if (mat.RoughnessMap != null) _rt.GetOrImportTexture(mat.RoughnessMap);
            if (mat.AOMap != null) _rt.GetOrImportTexture(mat.AOMap);
            if (mat.EmissiveMap != null) _rt.GetOrImportTexture(mat.EmissiveMap);
            if (mat.HeightMap != null) _rt.GetOrImportTexture(mat.HeightMap);
            if (mat.LightmapMap != null) _rt.GetOrImportTexture(mat.LightmapMap);

            Span<ulong> currentHandles = stackalloc ulong[5];
            currentHandles[0] = mat.AlbedoMap?.VulkanTexture?.Handle.Handle ?? 0;
            currentHandles[1] = mat.NormalMap?.VulkanTexture?.Handle.Handle ?? 0;
            currentHandles[2] = mat.MetallicMap?.VulkanTexture?.Handle.Handle ?? 0;
            currentHandles[3] = mat.RoughnessMap?.VulkanTexture?.Handle.Handle ?? 0;
            currentHandles[4] = mat.LightmapMap?.VulkanTexture?.Handle.Handle ?? 0;

            if (_materialDescriptorSets.TryGetValue(mat, out var cached))
            {
                bool changed = false;
                for (int i = 0; i < 5; i++)
                {
                    if (cached.ImageHandles[i] != currentHandles[i])
                    {
                        changed = true;
                        break;
                    }
                }

                if (!changed) return cached.Set;

                // Handle changed! Update the existing descriptor set
                UpdateMaterialDescriptorSet(cached.Set, mat);
                currentHandles.CopyTo(cached.ImageHandles);
                _materialDescriptorSets[mat] = (cached.Set, cached.ImageHandles);
                return cached.Set;
            }

            // Allocate new set
            var dsLayout = _descriptorSetLayout;
            var allocInfo = new DescriptorSetAllocateInfo
            {
                SType = StructureType.DescriptorSetAllocateInfo,
                DescriptorPool = _descriptorPool,
                DescriptorSetCount = 1,
                PSetLayouts = &dsLayout
            };

            DescriptorSet ds;
            if (_vk.AllocateDescriptorSets(_device, &allocInfo, out ds) != Result.Success)
            {
                return default;
            }

            UpdateMaterialDescriptorSet(ds, mat);
            var storedHandles = new ulong[5];
            currentHandles.CopyTo(storedHandles);
            _materialDescriptorSets[mat] = (ds, storedHandles);
            return ds;
        }

        /// <summary>
        /// Force-rewrite every cached material descriptor so CombinedImageSampler picks up
        /// recreated VulkanTexture samplers (FSR mipLODBias toggle).
        /// </summary>
        public void RefreshMaterialSamplersForFsrBias()
        {
            if (_materialDescriptorSets.Count == 0)
                return;
            foreach (var kv in _materialDescriptorSets)
            {
                if (kv.Value.Set.Handle != 0)
                    UpdateMaterialDescriptorSet(kv.Value.Set, kv.Key);
            }
        }

        private void UpdateMaterialDescriptorSet(DescriptorSet ds, MaterialPBR mat)
        {
            var imageInfos = stackalloc DescriptorImageInfo[5];

            for (int i = 0; i < 5; i++)
            {
                Tex2D? tex = i switch
                {
                    0 => mat.AlbedoMap,
                    1 => mat.NormalMap,
                    2 => mat.MetallicMap,
                    3 => mat.RoughnessMap,
                    _ => mat.LightmapMap
                };
                ImageView view = Sampled2DView(
                    tex?.VulkanTexture != null ? tex.VulkanTexture.ImageView : default,
                    _rt.Dummy2DView);
                Sampler sampler = (tex?.VulkanTexture != null && tex.VulkanTexture.Sampler.Handle != 0)
                    ? tex.VulkanTexture.Sampler
                    : GetSampler();

                imageInfos[i] = new DescriptorImageInfo
                {
                    ImageLayout = ImageLayout.ShaderReadOnlyOptimal,
                    ImageView = view,
                    Sampler = sampler
                };
            }

            var write = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = ds,
                DstBinding = 0,
                DstArrayElement = 0,
                DescriptorCount = 5,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = imageInfos
            };

            UpdateDeferredDescriptorSet(ds, new ReadOnlySpan<WriteDescriptorSet>(&write, 1));
        }

        /// <summary>
        /// ImageView is a struct — <c>tex?.VulkanTexture?.ImageView ?? fallback</c> does NOT
        /// fall back when the view exists but has Handle==0 (destroyed / detached GPU resource).
        /// </summary>
        private ImageView Sampled2DView(ImageView preferred, ImageView fallback)
        {
            if (preferred.Handle != 0) return preferred;
            if (fallback.Handle != 0) return fallback;
            return _rt.Dummy2DView;
        }

        private ImageView SampledCubeView(ImageView preferred, ImageView fallback)
        {
            if (preferred.Handle != 0) return preferred;
            if (fallback.Handle != 0) return fallback;
            return _rt.DummyCubeView;
        }

        private void UpdateClusteredGDescriptors(int frameIdx)
        {
            bool useHalfGBuffer = GameRenderer.HalfResResolve && GameRenderer.HalfResShading && _gbufferUpsampleReady;
            var imageInfos = stackalloc DescriptorImageInfo[9];
            imageInfos[0] = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = Sampled2DView(useHalfGBuffer ? _rt.HalfAlbedoView : _rt.MainAlbedoView, _rt.Dummy2DView), ImageLayout = ImageLayout.General };
            imageInfos[1] = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = Sampled2DView(useHalfGBuffer ? _rt.HalfNormalView : _rt.MainNormalView, _rt.Dummy2DView), ImageLayout = ImageLayout.General };
            imageInfos[2] = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = Sampled2DView(useHalfGBuffer ? _rt.HalfVelocityView : _rt.MainVelocityView, _rt.Dummy2DView), ImageLayout = ImageLayout.General };
            imageInfos[3] = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = Sampled2DView(HalImageView(GBuffer.DepthView), _rt.Dummy2DView), ImageLayout = ImageLayout.ShaderReadOnlyOptimal };

            // Split-sum IBL: irradiance (4), prefilter (5), BRDF LUT (6).
            // Fall back to the raw environment cube while probes bake so metals aren't black.
            // NOTE: ImageView is a value type — never use `?.ImageView ?? fallback` alone.
            // When EnableIBL is off, bind DummyCube so deferred ambient stays zero (push is 0);
            // CubeMap sky still uses the real EnvironmentMap on the skybox pass.
            var envFallback = SampledCubeView(
                Renderer.EnvironmentMap?.VulkanTexture?.ImageView ?? default,
                _rt.DummyCubeView);
            ImageView irrView;
            ImageView prefView;
            if (GameRenderer.EnableIBL)
            {
                irrView = SampledCubeView(
                    Renderer.IrradianceMap?.VulkanTexture?.ImageView ?? default,
                    envFallback);
                prefView = SampledCubeView(
                    Renderer.PrefilterMap?.VulkanTexture?.ImageView ?? default,
                    envFallback);
            }
            else
            {
                irrView = _rt.DummyCubeView;
                prefView = _rt.DummyCubeView;
            }
            var brdfView = Sampled2DView(
                Renderer.BrdfLUT?.VulkanTexture?.ImageView ?? default,
                _rt.Dummy2DView);
            imageInfos[4] = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = irrView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            imageInfos[5] = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = prefView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            // BRDF LUT must clamp — repeat would smear the integration edges
            var brdfSampler = _rt.BloomSampler.Handle != 0 ? _rt.BloomSampler : _rt.Sampler;
            imageInfos[6] = new DescriptorImageInfo { Sampler = brdfSampler, ImageView = brdfView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            // Froxel inject (unshadowed) for deferred pixel-XY shadow march — never Dummy2DView.
            var froxelView = GetFroxelInjectView();
            if (froxelView.Handle == 0)
                froxelView = _rt.FroxelView.Handle != 0 ? _rt.FroxelView : _rt.FroxelBlurredView;
            imageInfos[7] = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = froxelView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            imageInfos[8] = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = Sampled2DView(HalImageView(GBuffer.GtaoView), _rt.Dummy2DView), ImageLayout = ImageLayout.General };

            _rt.EnvMapView = envFallback;

            Silk.NET.Vulkan.Buffer shBuf = _dummySkyShBuffer;
            ulong shRange = VulkanAtmosphereLuts.SkyShBufferBytesConst;
            // Only bind live clear-sky SH while PBR sky + IBL are active; otherwise useSkySh stays 0
            // and deferred uses hemisphere (and HDR irradiance when EnableIBL).
            var atm = (Renderer.UsesPbrSky && GameRenderer.EnableIBL) ? GameRenderer.Atmosphere : null;
            if (atm != null && atm.SkyShNativeHandle != 0)
            {
                shBuf = new Silk.NET.Vulkan.Buffer { Handle = (ulong)(long)atm.SkyShNativeHandle };
                shRange = atm.SkyShBufferBytes;
            }
            var shInfo = new DescriptorBufferInfo { Buffer = shBuf, Offset = 0, Range = shRange };

            EnsureAmbientBuffer();
            var ambientInfo = new DescriptorBufferInfo { Buffer = _ambientBuffer, Offset = 0, Range = 16 };

            var writes = stackalloc WriteDescriptorSet[11];
            for (int i = 0; i < 9; i++)
            {
                writes[i] = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = _clusteredGDescriptorSets[frameIdx],
                    DstBinding = (uint)i,
                    DescriptorCount = 1,
                    DescriptorType = DescriptorType.CombinedImageSampler,
                    PImageInfo = &imageInfos[i]
                };
            }
            writes[10] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _clusteredGDescriptorSets[frameIdx],
                DstBinding = 10,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageBuffer,
                PBufferInfo = &ambientInfo
            };
            writes[9] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _clusteredGDescriptorSets[frameIdx],
                DstBinding = 9,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageBuffer,
                PBufferInfo = &shInfo
            };

            UpdateDeferredDescriptorSet(_clusteredGDescriptorSets[frameIdx], new ReadOnlySpan<WriteDescriptorSet>(writes, 11));
        }

        /// <summary>Host-visible, persistently mapped 16-byte buffer holding the flat ambient term (rgb + pad).</summary>
        private void EnsureAmbientBuffer()
        {
            if (_ambientBuffer.Handle != 0) return;
            const ulong size = 16;
            var info = new BufferCreateInfo
            {
                SType = StructureType.BufferCreateInfo,
                Size = size,
                Usage = BufferUsageFlags.StorageBufferBit,
                SharingMode = SharingMode.Exclusive
            };
            _vk.CreateBuffer(_device, &info, null, out _ambientBuffer);
            _vk.GetBufferMemoryRequirements(_device, _ambientBuffer, out var reqs);
            var alloc = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                AllocationSize = reqs.Size,
                MemoryTypeIndex = _rt.Context.FindMemoryType(
                    reqs.MemoryTypeBits,
                    MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit)
            };
            _vk.AllocateMemory(_device, &alloc, null, out _ambientMemory);
            _vk.BindBufferMemory(_device, _ambientBuffer, _ambientMemory, 0);
            void* mapped;
            _vk.MapMemory(_device, _ambientMemory, 0, size, 0, &mapped);
            _ambientMapped = mapped;
            new Span<byte>(mapped, (int)size).Clear();
        }

        /// <summary>
        /// Reads the scene's directional light (a visible one if any, else any enabled one) and publishes its
        /// Ambient Lighting toggle + Ambient Color: the renderer statics gate hemisphere/IBL ambient (via the
        /// environment-intensity push) and the flat term is written to the lighting pass buffer.
        /// No directional light = ambient stays on with no flat term (previous behaviour).
        /// Set every frame by each manager just before it records lighting, so previews cannot leak into the scene.
        /// </summary>
        private void UpdateSceneAmbientFromLights(GameGraph graph)
        {
            // Same rule as GameGraph's ECS sync: ambient exists only while a directional light is live; if the scene's
            // directional light(s) are all disabled/hidden there is no ambient; no directional light at all = legacy (on).
            GameLight3D? live = null;
            bool anyDisabledSun = false;
            void Find(GameObject node, bool parentVisible)
            {
                if (live != null) return;
                bool vis = parentVisible && node.IsActive && !(node is GraphNode gn && !gn.IsVisible);
                foreach (var child in node.Children)
                {
                    if (child is GameLight3D l)
                    {
                        if (l.Type != Light3DType.Directional) continue;
                        if (l.IsEnabled && l.IsActive && vis) { live = l; return; }
                        anyDisabledSun = true;
                    }
                    else if (child is not NodeComponent)
                        Find(child, vis);
                }
            }
            foreach (var root in graph.Roots) Find(root, true);

            // Directional light(s) exist but none is live = ambient OFF; no directional light at all = scene settings decide.
            if (live != null)
                PublishSceneAmbient(live.AmbientEnabled, live.AmbientColor);
            else
                PublishSceneAmbient(!anyDisabledSun, Vector3.Zero);
        }

        /// <summary>
        /// Applies the scene ambient for this manager's frame: gates sky/IBL/hemisphere ambient through the renderer
        /// statics and writes the flat term (Ambient Color / 255, zero when off) for the lighting pass.
        /// Called by RenderECS (from the ECS registry the scene graph fills) and by the legacy RenderScene path.
        /// </summary>
        private void PublishSceneAmbient(bool enabled, Vector3 color255)
        {
            Vector3 term = enabled ? Vector3.ComponentMax(color255, Vector3.Zero) / 255f : Vector3.Zero;
            if (enabled != Renderer.AmbientEnabled || term != Renderer.AmbientTerm)
                Console.WriteLine($"[Ambient] Ambient Lighting {(enabled ? "ON" : "OFF")}, flat term {term.X * 255f:0},{term.Y * 255f:0},{term.Z * 255f:0}");
            Renderer.AmbientEnabled = enabled;
            Renderer.AmbientTerm = term;

            EnsureAmbientBuffer();
            if (_ambientMapped != null)
                *(Vector4*)_ambientMapped = new Vector4(term, enabled ? 0f : 1f); // w = 1: ambient forced off
        }

        private void EnsureDummySkyShBuffer()
        {
            if (_dummySkyShBuffer.Handle != 0) return;
            ulong size = VulkanAtmosphereLuts.SkyShBufferBytesConst;
            var info = new BufferCreateInfo
            {
                SType = StructureType.BufferCreateInfo,
                Size = size,
                Usage = BufferUsageFlags.StorageBufferBit,
                SharingMode = SharingMode.Exclusive
            };
            _vk.CreateBuffer(_device, &info, null, out _dummySkyShBuffer);
            _vk.GetBufferMemoryRequirements(_device, _dummySkyShBuffer, out var reqs);
            var alloc = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                AllocationSize = reqs.Size,
                MemoryTypeIndex = _rt.Context.FindMemoryType(
                    reqs.MemoryTypeBits,
                    MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit)
            };
            _vk.AllocateMemory(_device, &alloc, null, out _dummySkyShMemory);
            _vk.BindBufferMemory(_device, _dummySkyShBuffer, _dummySkyShMemory, 0);
            void* mapped;
            _vk.MapMemory(_device, _dummySkyShMemory, 0, size, 0, &mapped);
            new Span<byte>(mapped, (int)size).Clear(); // useSkySh = 0 → sample irradiance cube
            _vk.UnmapMemory(_device, _dummySkyShMemory);
        }

        /// <summary>
        /// Integrated froxel volume (rgb=inscatter, a=T) for skybox composite.
        /// </summary>
        private ImageView GetFroxelSampleView()
        {
            if (_volumetricFogActiveThisFrame && _rt.FroxelBlurredView.Handle != 0)
                return _rt.FroxelBlurredView;

            if (_rt.FroxelView.Handle != 0)
                return _rt.FroxelView;

            return _rt.FroxelBlurredView;
        }

        /// <summary>
        /// Blurred unshadowed inject field for deferred pixel-rate shadow march.
        /// After the volumetric pass, FroxelImage holds Z-blurred inject; FroxelBlurred is integrated.
        /// </summary>
        private ImageView GetFroxelInjectView()
        {
            if (_volumetricFogActiveThisFrame && _rt.FroxelView.Handle != 0)
                return _rt.FroxelView;
            return GetFroxelSampleView();
        }

        /// <summary>
        /// Pack froxel Z + volumetric light count + shadow softness + umbra-floor flag into FroxelGridZ.
        /// bits 0-7 = froxel Z (≤128), 8-15 = lightCount, 16-23 = soft×255,
        /// bit 24 = SoftShadowUmbraFloor — bit 31 stays clear so signed GLSL shifts stay safe.
        /// </summary>
        private int PackVolumetricDeferredFroxelGridZ()
        {
            int packed = 0;
            int froxelZ = (!_waterPlanarPassActive) ? EffectiveFroxelGridZ() : 0;
            if (froxelZ > 0)
            {
                int lightCount = Math.Clamp(_currentLightCount, 0, 255);
                int softI = (int)(Math.Clamp(GameRenderer.VolumetricShadowSoftness, 0f, 1f) * 255f + 0.5f);
                packed = (froxelZ & 0xFF) | ((lightCount & 0xFF) << 8) | ((softI & 0xFF) << 16);
            }
            // Always pack even when volumetric fog is off (froxelZ==0) so hard umbras work.
            if (GameRenderer.SoftShadowUmbraFloor)
                packed |= 1 << 24;
            return packed;
        }

        private void InitVRSPipeline()
        {
            if (!_rt.Context.VRSSupported) return;

            // 1. Descriptor Set Layout
            var bindings = stackalloc DescriptorSetLayoutBinding[5];
            bindings[0] = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit }; // uVRSImage
            bindings[1] = new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit }; // uVelocityTex
            bindings[2] = new DescriptorSetLayoutBinding { Binding = 2, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit }; // uNormalTex
            bindings[3] = new DescriptorSetLayoutBinding { Binding = 3, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit }; // uDepthTex
            bindings[4] = new DescriptorSetLayoutBinding { Binding = 4, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit }; // uAlbedoTex

            var layoutInfo = new DescriptorSetLayoutCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount = 5,
                PBindings = bindings
            };
            _vk.CreateDescriptorSetLayout(_device, &layoutInfo, null, out _vrsDescriptorSetLayout);

            // 2. Pipeline Layout
            var layout = _vrsDescriptorSetLayout;
            var layoutInfoPipeline = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 1,
                PSetLayouts = &layout,
                PushConstantRangeCount = 0
            };
            _vk.CreatePipelineLayout(_device, &layoutInfoPipeline, null, out _vrsPipelineLayout);

            // 3. Compute Pipeline
            var shaderCode = VulkanShaderCompiler.LoadShaderBytes("vrs_generate.comp.spv");
            _halVrsPipeline = CreateComputePipeline(shaderCode, new[] { _vrsDescriptorSetLayout });
            _vrsPipeline = ((PipelineStateVK)_halVrsPipeline).VkPipeline;

            // 4. Allocate Descriptor Sets
            fixed (DescriptorSet* pDS = _vrsDescriptorSets)
            {
                var layouts = stackalloc DescriptorSetLayout[2] { _vrsDescriptorSetLayout, _vrsDescriptorSetLayout };
                var allocInfo = new DescriptorSetAllocateInfo
                {
                    SType = StructureType.DescriptorSetAllocateInfo,
                    DescriptorPool = _descriptorPool,
                    DescriptorSetCount = 2,
                    PSetLayouts = layouts
                };
                if (_vk.AllocateDescriptorSets(_device, &allocInfo, pDS) != Result.Success)
                {
                    throw new Exception("Failed to allocate VRS descriptor sets.");
                }
            }
        }

        private void UpdateVRSDescriptorSet(int frameIdx)
        {
            if (!_rt.Context.VRSSupported) return;

            // Binding 0: Storage image uVRSImage
            var vrsImageInfo = new DescriptorImageInfo
            {
                ImageView = _rt.VRSView,
                ImageLayout = ImageLayout.General
            };

            // Binding 1: Sampler2D uVelocityTex
            var velInfo = new DescriptorImageInfo
            {
                Sampler = _rt.Sampler,
                ImageView = HalImageView(GBuffer.VelocityView),
                ImageLayout = ImageLayout.General
            };

            // Binding 2: Sampler2D uNormalTex
            var normInfo = new DescriptorImageInfo
            {
                Sampler = _rt.Sampler,
                ImageView = HalImageView(GBuffer.NormalView),
                ImageLayout = ImageLayout.General
            };

            // Binding 3: Sampler2D uDepthTex
            var depthInfo = new DescriptorImageInfo
            {
                Sampler = _rt.Sampler,
                ImageView = HalImageView(GBuffer.LinearDepthView),
                ImageLayout = ImageLayout.General
            };

            // Binding 4: Sampler2D uAlbedoTex
            var albedoInfo = new DescriptorImageInfo
            {
                Sampler = _rt.Sampler,
                ImageView = HalImageView(GBuffer.AlbedoView),
                ImageLayout = ImageLayout.General
            };

            var writes = stackalloc WriteDescriptorSet[5];
            writes[0] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _vrsDescriptorSets[frameIdx],
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageImage,
                PImageInfo = &vrsImageInfo
            };
            writes[1] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _vrsDescriptorSets[frameIdx],
                DstBinding = 1,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &velInfo
            };
            writes[2] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _vrsDescriptorSets[frameIdx],
                DstBinding = 2,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &normInfo
            };
            writes[3] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _vrsDescriptorSets[frameIdx],
                DstBinding = 3,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &depthInfo
            };
            writes[4] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _vrsDescriptorSets[frameIdx],
                DstBinding = 4,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &albedoInfo
            };

            UpdateDeferredDescriptorSet(_vrsDescriptorSets[frameIdx], new ReadOnlySpan<WriteDescriptorSet>(writes, 5));
        }

        private void UpdateVolumetricLightDescriptorSet(int frameIdx)
        {
            var lightBuffer = _rt.LightBuffer;
            if (lightBuffer == null) return;

            var bInfo = new DescriptorBufferInfo { Buffer = lightBuffer.Buffer, Offset = 0, Range = lightBuffer.Size };
            var write = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _volumetricLightDescriptorSets[frameIdx],
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageBuffer,
                PBufferInfo = &bInfo
            };
            UpdateDeferredDescriptorSet(_volumetricLightDescriptorSets[frameIdx], new ReadOnlySpan<WriteDescriptorSet>(&write, 1));
        }

        private void UpdateVolumetricDescriptorSet(int frameIdx)
        {
            // Inject pass writes per-froxel light sources into FroxelBlurred
            var imageInfo0 = new DescriptorImageInfo { Sampler = default, ImageView = _rt.FroxelBlurredView, ImageLayout = ImageLayout.General };
            var imageInfo1 = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = HalImageView(GBuffer.DepthView), ImageLayout = ImageLayout.ShaderReadOnlyOptimal };

            var writes = stackalloc WriteDescriptorSet[2];
            writes[0] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _volumetricDescriptorSets[frameIdx],
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageImage,
                PImageInfo = &imageInfo0
            };
            writes[1] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _volumetricDescriptorSets[frameIdx],
                DstBinding = 1,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &imageInfo1
            };
            UpdateDeferredDescriptorSet(_volumetricDescriptorSets[frameIdx], new ReadOnlySpan<WriteDescriptorSet>(writes, 2));
        }

        private void UpdateVolumetricIntegrateDescriptorSet(int frameIdx)
        {
            // Blurred inject lives in FroxelImage after the separable blur; integrated result goes to FroxelBlurred.
            var integratedInfo = new DescriptorImageInfo { Sampler = default, ImageView = _rt.FroxelBlurredView, ImageLayout = ImageLayout.General };
            var depthInfo = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = HalImageView(GBuffer.DepthView), ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            var injectInfo = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = _rt.FroxelView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            var blueNoiseInfo = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = _rt.VolBlueNoiseView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };

            var writes = stackalloc WriteDescriptorSet[4];
            writes[0] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _volumetricIntegrateDescriptorSets[frameIdx],
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageImage,
                PImageInfo = &integratedInfo
            };
            writes[1] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _volumetricIntegrateDescriptorSets[frameIdx],
                DstBinding = 1,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &depthInfo
            };
            writes[2] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _volumetricIntegrateDescriptorSets[frameIdx],
                DstBinding = 2,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &injectInfo
            };
            writes[3] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _volumetricIntegrateDescriptorSets[frameIdx],
                DstBinding = 3,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &blueNoiseInfo
            };
            UpdateDeferredDescriptorSet(_volumetricIntegrateDescriptorSets[frameIdx], new ReadOnlySpan<WriteDescriptorSet>(writes, 4));
        }

        private void UpdateVolumetricBlurDescriptorSet(int frameIdx)
        {
            var horizInput = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = _rt.FroxelBlurredView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            var horizOutput = new DescriptorImageInfo { Sampler = default, ImageView = _rt.FroxelView, ImageLayout = ImageLayout.General };
            var horizWrites = stackalloc WriteDescriptorSet[2];
            horizWrites[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _volumetricBlurHorizDescriptorSets[frameIdx], DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &horizInput };
            horizWrites[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _volumetricBlurHorizDescriptorSets[frameIdx], DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &horizOutput };
            UpdateDeferredDescriptorSet(_volumetricBlurHorizDescriptorSets[frameIdx], new ReadOnlySpan<WriteDescriptorSet>(horizWrites, 2));

            var vertInput = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = _rt.FroxelView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            var vertOutput = new DescriptorImageInfo { Sampler = default, ImageView = _rt.FroxelBlurredView, ImageLayout = ImageLayout.General };
            var vertWrites = stackalloc WriteDescriptorSet[2];
            vertWrites[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _volumetricBlurVertDescriptorSets[frameIdx], DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &vertInput };
            vertWrites[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _volumetricBlurVertDescriptorSets[frameIdx], DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &vertOutput };
            UpdateDeferredDescriptorSet(_volumetricBlurVertDescriptorSets[frameIdx], new ReadOnlySpan<WriteDescriptorSet>(vertWrites, 2));

            // After temporal: copy FroxelImage → FroxelBlurred so the blur chain starts as before.
            var copyInput = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = _rt.FroxelView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            var copyOutput = new DescriptorImageInfo { Sampler = default, ImageView = _rt.FroxelBlurredView, ImageLayout = ImageLayout.General };
            var copyWrites = stackalloc WriteDescriptorSet[2];
            copyWrites[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _volumetricBlurCopyDescriptorSets[frameIdx], DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &copyInput };
            copyWrites[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _volumetricBlurCopyDescriptorSets[frameIdx], DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &copyOutput };
            UpdateDeferredDescriptorSet(_volumetricBlurCopyDescriptorSets[frameIdx], new ReadOnlySpan<WriteDescriptorSet>(copyWrites, 2));

            var histOut = new DescriptorImageInfo { Sampler = default, ImageView = _rt.FroxelHistoryView, ImageLayout = ImageLayout.General };
            var histWrites = stackalloc WriteDescriptorSet[2];
            histWrites[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _volumetricBlurHistoryCopyDescriptorSets[frameIdx], DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &copyInput };
            histWrites[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _volumetricBlurHistoryCopyDescriptorSets[frameIdx], DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &histOut };
            UpdateDeferredDescriptorSet(_volumetricBlurHistoryCopyDescriptorSets[frameIdx], new ReadOnlySpan<WriteDescriptorSet>(histWrites, 2));
        }

        private void EnsureVolumetricTemporalParamBuffer(int frameIdx)
        {
            ulong size = (ulong)sizeof(VolumetricTemporalUBO);
            var existing = _volumetricTemporalParamBuffers[frameIdx];
            if (existing != null && existing.SizeBytes >= size) return;
            existing?.Dispose();
            _volumetricTemporalParamBuffers[frameIdx] = CreateBuffer(
                size, BufferUsageFlags.UniformBufferBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        }

        private void UpdateVolumetricTemporalDescriptorSet(int frameIdx, Matrix4 invProj, Matrix4 invView, Matrix4 view, Matrix4 vulkanProj, int jitterFrame)
        {
            EnsureVolumetricTemporalParamBuffer(frameIdx);
            var paramsBuffer = _volumetricTemporalParamBuffers[frameIdx]!;
            float blend = Math.Clamp(GameRenderer.VolumetricTemporalBlend, 0.04f, 1f);
            var ubo = new VolumetricTemporalUBO
            {
                PrevView = _volPrevView,
                PrevProj = _volPrevProj,
                CurrInvProj = invProj,
                CurrInvView = invView,
                VolNearFarBlendHasHist = new Vector4(
                    VulkanRTManager.VolNear,
                    EffectiveVolFar(),
                    blend,
                    _volHistoryValid && GameRenderer.EnableVolumetricTemporal ? 1f : 0f),
                // .z must match inject Halton frame or temporal cannot converge.
                ResolutionFrame = new Vector4(_rt.RenderWidth, _rt.RenderHeight, jitterFrame, _volCameraMotion)
            };
            paramsBuffer.Write(0, &ubo, (ulong)sizeof(VolumetricTemporalUBO));

            var currentInfo = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = _rt.FroxelBlurredView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            var historyInfo = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = _rt.FroxelHistoryView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            var outputInfo = new DescriptorImageInfo { Sampler = default, ImageView = _rt.FroxelView, ImageLayout = ImageLayout.General };
            var blueNoiseInfo = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = _rt.VolBlueNoiseView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            var bufInfo = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)paramsBuffer).Inner.Buffer, Offset = 0, Range = (ulong)sizeof(VolumetricTemporalUBO) };

            var writes = stackalloc WriteDescriptorSet[5];
            writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _volumetricTemporalDescriptorSets[frameIdx], DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &currentInfo };
            writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _volumetricTemporalDescriptorSets[frameIdx], DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &historyInfo };
            writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _volumetricTemporalDescriptorSets[frameIdx], DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &outputInfo };
            writes[3] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _volumetricTemporalDescriptorSets[frameIdx], DstBinding = 3, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &blueNoiseInfo };
            writes[4] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _volumetricTemporalDescriptorSets[frameIdx], DstBinding = 4, DescriptorCount = 1, DescriptorType = DescriptorType.UniformBuffer, PBufferInfo = &bufInfo };
            UpdateDeferredDescriptorSet(_volumetricTemporalDescriptorSets[frameIdx], new ReadOnlySpan<WriteDescriptorSet>(writes, 5));

            _volPrevView = view;
            _volPrevProj = vulkanProj;
        }

        private void RenderVolumetricFogECS(CommandBuffer cmd, Matrix4 view, Matrix4 proj, Matrix4 vulkanProj, Matrix4 invProj, Matrix4 invView, Vector3 cameraPos)
        {
            NoteVolumetricCameraCut(view);

            // Depth from visibility pass must be visible to integrate compute
            var depthReadBarrier = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                SrcAccessMask = AccessFlags.DepthStencilAttachmentWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit,
                OldLayout = ImageLayout.ShaderReadOnlyOptimal,
                NewLayout = ImageLayout.ShaderReadOnlyOptimal,
                Image = _rt.MainDepthImage,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, 1)
            };
            Hal(cmd).TransitionImage((nint)(long)_rt.MainDepthImage.Handle, Vivid3D.Graphics.ResourceState.DepthRead, Vivid3D.Graphics.ResourceState.DepthRead, depthAspect: true);

            if (_volFroxelClearPending)
                ClearVolumetricFroxels(cmd);

            if (TryRecordVolumetricFogRust(cmd, view, invProj, invView, invView.ExtractTranslation(), _frameIndex))
            {
                // Rust recorded all five passes; update tracked layouts to match.
                _froxelImageLayout = ImageLayout.ShaderReadOnlyOptimal;
                _froxelBlurredLayout = ImageLayout.ShaderReadOnlyOptimal;
                return;
            }

            int volFrame = unchecked(_volumetricFrameIndex++) & 0xFFFF;
            // Always advance Halton — Frostbite temporal froxel AA needs a new sample
            // every frame so froxel columns dissolve under EMA (holding jitter = permanent banding).
            int jitterFrame = volFrame;
            float contrast = Math.Clamp(GameRenderer.VolumetricShadowContrast, 0.5f, 4f);
            var push = new ClusterPushConstants
            {
                InverseProjection = invProj,
                View = view,
                InverseView = invView,
                CamPos = cameraPos,
                Near = _currentNear,
                Far = Math.Clamp(GameRenderer.VolumetricScatteringScale, 0.05f, 8f),
                LightCount = _currentLightCount,
                Resolution = new Vector2(_rt.RenderWidth, _rt.RenderHeight),
                Jitter = new Vector2(
                    (_volHistoryValid && GameRenderer.EnableVolumetricTemporal) ? 1f : 0f,
                    Math.Clamp(GameRenderer.VolumetricShadowSoftness, 0f, 1f)),
                FroxelGridZ = VulkanRTManager.FroxelDepth,
                VolNear = VulkanRTManager.VolNear,
                VolFar = EffectiveVolFar(),
                // .x=frame .y=contrast*100 (authoritative) .z=floor*1000
                GridSize = new Vector3i(
                    jitterFrame,
                    (int)(contrast * 100f + 0.5f),
                    (int)Math.Clamp(GameRenderer.VolumetricShadowFloor * 1000f, 0f, 150f))
            };

            int froxelW = _rt.FroxelWidth;
            int froxelH = _rt.FroxelHeight;
            int froxelD = VulkanRTManager.FroxelDepth;
            uint dispatchX = (uint)Math.Ceiling(froxelW / 8.0);
            uint dispatchY = (uint)Math.Ceiling(froxelH / 8.0);

            UpdateVolumetricTemporalDescriptorSet(_frameIndex, invProj, invView, view, vulkanProj, jitterFrame);
            UpdateVolumetricBlurDescriptorSet(_frameIndex);
            UpdateVolumetricIntegrateDescriptorSet(_frameIndex);

            // Pass 1: Light injection into froxel grid
            TransitionTrackedLayout(cmd, _rt.FroxelBlurredImage, Format.R16G16B16A16Sfloat, ref _froxelBlurredLayout, ImageLayout.General);

            Hal(cmd).BindComputePipeline(_halVolumetricInjectPipeline);

            var injectDsArr = stackalloc DescriptorSet[3];
            injectDsArr[0] = _volumetricLightDescriptorSets[_frameIndex];
            injectDsArr[1] = _volumetricDescriptorSets[_frameIndex];
            injectDsArr[2] = _shadowDescriptorSets[_frameIndex];
            BindHalDescriptorSets(cmd, PipelineBindPoint.Compute, _halVolumetricInjectPipeline, 0, 3, injectDsArr);
            Hal(cmd).PushConstants(Vivid3D.Graphics.ShaderStage.Compute | Vivid3D.Graphics.ShaderStage.Fragment, 0, (uint)sizeof(ClusterPushConstants), &push);
            Hal(cmd).Dispatch(dispatchX, dispatchY, (uint)froxelD);

            TransitionTrackedLayout(cmd, _rt.FroxelBlurredImage, Format.R16G16B16A16Sfloat, ref _froxelBlurredLayout, ImageLayout.ShaderReadOnlyOptimal);

            // Pass 1b: Temporal EMA + variance clip → FroxelImage, then copy to History + Blurred
            if (GameRenderer.EnableVolumetricTemporal && _halVolumetricTemporalPipeline != null)
            {
                TransitionTrackedLayout(cmd, _rt.FroxelImage, Format.R16G16B16A16Sfloat, ref _froxelImageLayout, ImageLayout.General);
                // History must be readable for temporal sample
                if (_froxelHistoryLayout == ImageLayout.Undefined)
                    TransitionTrackedLayout(cmd, _rt.FroxelHistoryImage, Format.R16G16B16A16Sfloat, ref _froxelHistoryLayout, ImageLayout.ShaderReadOnlyOptimal);
                else
                    TransitionTrackedLayout(cmd, _rt.FroxelHistoryImage, Format.R16G16B16A16Sfloat, ref _froxelHistoryLayout, ImageLayout.ShaderReadOnlyOptimal);

                Hal(cmd).BindComputePipeline(_halVolumetricTemporalPipeline);
                var tempSet = _volumetricTemporalDescriptorSets[_frameIndex];
                BindHalDescriptorSets(cmd, PipelineBindPoint.Compute, _halVolumetricTemporalPipeline, 0, 1, &tempSet);
                Hal(cmd).Dispatch(dispatchX, dispatchY, (uint)froxelD);

                TransitionTrackedLayout(cmd, _rt.FroxelImage, Format.R16G16B16A16Sfloat, ref _froxelImageLayout, ImageLayout.ShaderReadOnlyOptimal);

                // Copy blended inject → history
                TransitionTrackedLayout(cmd, _rt.FroxelHistoryImage, Format.R16G16B16A16Sfloat, ref _froxelHistoryLayout, ImageLayout.General);
                Hal(cmd).BindComputePipeline(_halVolumetricBlurPipeline);
                var histCopyPush = new VolumetricBlurPushConstants { BlurAxis = 2 };
                var histCopySet = _volumetricBlurHistoryCopyDescriptorSets[_frameIndex];
                BindHalDescriptorSets(cmd, PipelineBindPoint.Compute, _halVolumetricBlurPipeline, 0, 1, &histCopySet);
                Hal(cmd).PushConstants(Vivid3D.Graphics.ShaderStage.Compute, 0, (uint)sizeof(VolumetricBlurPushConstants), &histCopyPush);
                Hal(cmd).Dispatch(dispatchX, dispatchY, (uint)froxelD);
                TransitionTrackedLayout(cmd, _rt.FroxelHistoryImage, Format.R16G16B16A16Sfloat, ref _froxelHistoryLayout, ImageLayout.ShaderReadOnlyOptimal);
                // History is always written; mark valid unless this was a hard cut.
                // (Previously required motion≈0 which fought RMB-hold float noise.)
                _volHistoryValid = !_volCameraCutThisFrame;

                // Copy blended inject → Blurred (blur chain input)
                TransitionTrackedLayout(cmd, _rt.FroxelBlurredImage, Format.R16G16B16A16Sfloat, ref _froxelBlurredLayout, ImageLayout.General);
                var blurCopySet = _volumetricBlurCopyDescriptorSets[_frameIndex];
                BindHalDescriptorSets(cmd, PipelineBindPoint.Compute, _halVolumetricBlurPipeline, 0, 1, &blurCopySet);
                Hal(cmd).PushConstants(Vivid3D.Graphics.ShaderStage.Compute, 0, (uint)sizeof(VolumetricBlurPushConstants), &histCopyPush);
                Hal(cmd).Dispatch(dispatchX, dispatchY, (uint)froxelD);
                TransitionTrackedLayout(cmd, _rt.FroxelBlurredImage, Format.R16G16B16A16Sfloat, ref _froxelBlurredLayout, ImageLayout.ShaderReadOnlyOptimal);
            }

            // Pass 2: Separable 5-tap Gaussian blur of inject field (H then V)
            TransitionTrackedLayout(cmd, _rt.FroxelImage, Format.R16G16B16A16Sfloat, ref _froxelImageLayout, ImageLayout.General);

            Hal(cmd).BindComputePipeline(_halVolumetricBlurPipeline);

            var blurHorizPush = new VolumetricBlurPushConstants { BlurAxis = 0 };
            var blurHorizSet = _volumetricBlurHorizDescriptorSets[_frameIndex];
            BindHalDescriptorSets(cmd, PipelineBindPoint.Compute, _halVolumetricBlurPipeline, 0, 1, &blurHorizSet);
            Hal(cmd).PushConstants(Vivid3D.Graphics.ShaderStage.Compute, 0, (uint)sizeof(VolumetricBlurPushConstants), &blurHorizPush);
            Hal(cmd).Dispatch(dispatchX, dispatchY, (uint)froxelD);

            TransitionTrackedLayout(cmd, _rt.FroxelImage, Format.R16G16B16A16Sfloat, ref _froxelImageLayout, ImageLayout.ShaderReadOnlyOptimal);
            TransitionTrackedLayout(cmd, _rt.FroxelBlurredImage, Format.R16G16B16A16Sfloat, ref _froxelBlurredLayout, ImageLayout.General);

            var blurVertPush = new VolumetricBlurPushConstants { BlurAxis = 1 };
            var blurVertSet = _volumetricBlurVertDescriptorSets[_frameIndex];
            BindHalDescriptorSets(cmd, PipelineBindPoint.Compute, _halVolumetricBlurPipeline, 0, 1, &blurVertSet);
            Hal(cmd).PushConstants(Vivid3D.Graphics.ShaderStage.Compute, 0, (uint)sizeof(VolumetricBlurPushConstants), &blurVertPush);
            Hal(cmd).Dispatch(dispatchX, dispatchY, (uint)froxelD);

            TransitionTrackedLayout(cmd, _rt.FroxelBlurredImage, Format.R16G16B16A16Sfloat, ref _froxelBlurredLayout, ImageLayout.ShaderReadOnlyOptimal);
            TransitionTrackedLayout(cmd, _rt.FroxelImage, Format.R16G16B16A16Sfloat, ref _froxelImageLayout, ImageLayout.General);

            var blurZPush = new VolumetricBlurPushConstants { BlurAxis = 2 };
            var blurZSet = _volumetricBlurHorizDescriptorSets[_frameIndex];
            BindHalDescriptorSets(cmd, PipelineBindPoint.Compute, _halVolumetricBlurPipeline, 0, 1, &blurZSet);
            Hal(cmd).PushConstants(Vivid3D.Graphics.ShaderStage.Compute, 0, (uint)sizeof(VolumetricBlurPushConstants), &blurZPush);
            Hal(cmd).Dispatch(dispatchX, dispatchY, (uint)froxelD);

            TransitionTrackedLayout(cmd, _rt.FroxelImage, Format.R16G16B16A16Sfloat, ref _froxelImageLayout, ImageLayout.ShaderReadOnlyOptimal);

            // Pass 3: Energy-conserving integration along view rays → composite source
            TransitionTrackedLayout(cmd, _rt.FroxelBlurredImage, Format.R16G16B16A16Sfloat, ref _froxelBlurredLayout, ImageLayout.General);

            Hal(cmd).BindComputePipeline(_halVolumetricIntegratePipeline);
            var integrateDsArr = stackalloc DescriptorSet[3];
            integrateDsArr[0] = _shadowDescriptorSets[_frameIndex];
            integrateDsArr[1] = _volumetricLightDescriptorSets[_frameIndex];
            integrateDsArr[2] = _volumetricIntegrateDescriptorSets[_frameIndex];
            BindHalDescriptorSets(cmd, PipelineBindPoint.Compute, _halVolumetricIntegratePipeline, 0, 3, integrateDsArr);
            Hal(cmd).PushConstants(Vivid3D.Graphics.ShaderStage.Compute | Vivid3D.Graphics.ShaderStage.Fragment, 0, (uint)sizeof(ClusterPushConstants), &push);
            Hal(cmd).Dispatch(dispatchX, dispatchY, 1);

            TransitionTrackedLayout(cmd, _rt.FroxelBlurredImage, Format.R16G16B16A16Sfloat, ref _froxelBlurredLayout, ImageLayout.ShaderReadOnlyOptimal);

        }

        private bool _shadowsInitialized = false;
        private void UpdateShadowDescriptors(int frameIdx)
        {
            // Ensure dummy is in correct layout if used as fallback
            // (Dummy image is initialized to ShaderReadOnlyOptimal in VulkanRTManager)
            
            // We must update every frame or handle dirty flags per-frame set
            // Since shadow mapping is dynamic, updating both sets ensures they stay in sync
            var targetSet = _shadowDescriptorSets[frameIdx];
            // Mixed mode: point lights use VSM but directional/spot still need traditional 2D maps.
            // Full VSM + directional CSM also needs real 2D atlases for the sun.
            bool bindReal2DMaps = !UseVirtualShadowMaps
                || GameRenderer.VsmPointLightsOnly
                || GameRenderer.EnableDirectionalCSM;
            bool bindRealCubeMaps = !UseVirtualShadowMaps || GameRenderer.ForceTraditionalPointShadowCubes;
            bool vsmPointActive = UseVirtualShadowMaps && _vsmShadowLightCount > 0;

            var imageInfos = stackalloc DescriptorImageInfo[16];
            var dummyCube = _dummyShadowCubemap?.CubeView ?? _rt.DummyCubeView;
            for (int i = 0; i < 16; i++)
            {
                var view = bindRealCubeMaps
                    ? ((i < _shadowCubemaps.Count && _shadowCubemaps[i] != null && _shadowCubemaps[i].CubeView.Handle != 0) ? _shadowCubemaps[i].CubeView : dummyCube)
                    : dummyCube;
                
                imageInfos[i] = new DescriptorImageInfo
                {
                    Sampler = _shadowSampler,
                    ImageView = view,
                    ImageLayout = ImageLayout.ShaderReadOnlyOptimal
                };
            }

            var writeCube = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = targetSet,
                DstBinding = 0,
                DstArrayElement = 0,
                DescriptorCount = 16,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = imageInfos
            };

            var imageInfos2D = stackalloc DescriptorImageInfo[16];
            var dummy2D = _dummyShadow2D?.DepthView ?? _rt.Dummy2DView;
            for (int i = 0; i < 16; i++)
            {
                var view2D = bindReal2DMaps
                    ? ((i < _shadow2DMaps.Count) ? _shadow2DMaps[i].DepthView : dummy2D)
                    : dummy2D;
                imageInfos2D[i] = new DescriptorImageInfo
                {
                    Sampler = _shadowSampler,
                    ImageView = view2D,
                    ImageLayout = ImageLayout.ShaderReadOnlyOptimal
                };
            }

            var write2D = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = targetSet,
                DstBinding = 1,
                DstArrayElement = 0,
                DescriptorCount = 16,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = imageInfos2D
            };

            var imageInfosStatic = stackalloc DescriptorImageInfo[16];
            for (int i = 0; i < 16; i++)
            {
                var view = bindRealCubeMaps
                    ? ((i < _shadowStaticCubemaps.Count) ? _shadowStaticCubemaps[i].CubeView : dummyCube)
                    : dummyCube;
                imageInfosStatic[i] = new DescriptorImageInfo
                {
                    Sampler = _shadowSampler,
                    ImageView = view,
                    ImageLayout = ImageLayout.ShaderReadOnlyOptimal
                };
            }

            var writeStaticCube = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = targetSet,
                DstBinding = 11,
                DstArrayElement = 0,
                DescriptorCount = 16,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = imageInfosStatic
            };

            var writes = stackalloc WriteDescriptorSet[3] { writeCube, write2D, writeStaticCube };
            UpdateDeferredDescriptorSet(targetSet, new ReadOnlySpan<WriteDescriptorSet>(writes, 3));

            if (vsmPointActive)
                UpdateVsmShadowDescriptors(frameIdx);

            if (GameRenderer.EnableDirectionalCSM)
            {
                UpdateDirectionalCsmDescriptors(frameIdx);
                EnsureDirectionalClipmap()?.WriteLightingDescriptors(targetSet);
            }

            // Always bind cloud shadow slots (white dummy when inactive) so set 2 stays valid.
            UpdateCloudShadowDescriptors(frameIdx);

            var imageInfosColor = stackalloc DescriptorImageInfo[16];
            var dummyColorCube = _dummyShadowCubemap?.ColorCubeView ?? _rt.DummyCubeView;
            for (int i = 0; i < 16; i++)
            {
                var view = bindRealCubeMaps
                    ? ((i < _shadowCubemaps.Count && _shadowCubemaps[i].ColorCubeView.Handle != 0)
                        ? _shadowCubemaps[i].ColorCubeView
                        : dummyColorCube)
                    : dummyColorCube;

                imageInfosColor[i] = new DescriptorImageInfo
                {
                    Sampler = _shadowSampler,
                    ImageView = view,
                    ImageLayout = ImageLayout.ShaderReadOnlyOptimal
                };
            }

            var writeColorCube = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = targetSet,
                DstBinding = 10,
                DstArrayElement = 0,
                DescriptorCount = 16,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = imageInfosColor
            };
            UpdateDeferredDescriptorSet(targetSet, new ReadOnlySpan<WriteDescriptorSet>(&writeColorCube, 1));

            _shadowsInitialized = true;
            _shadowsDirty[frameIdx] = false;
        }

        private DescriptorSet GetGlobalDescriptorSet()
        {
            var lightBuffer = _rt.LightBuffer;
            if (lightBuffer == null) return default;

            // If the buffer handle has changed, we must update the descriptor set
            if (_globalDescriptorSet.Handle != 0 && _lastGlobalBufferHandle == lightBuffer.Buffer.Handle)
            {
                return _globalDescriptorSet;
            }

            if (_globalDescriptorSet.Handle == 0)
            {
                var dsLayout = _globalDescriptorSetLayout;
                var allocInfo = new DescriptorSetAllocateInfo
                {
                    SType = StructureType.DescriptorSetAllocateInfo,
                    DescriptorPool = _descriptorPool,
                    DescriptorSetCount = 1,
                    PSetLayouts = &dsLayout
                };

                if (_vk.AllocateDescriptorSets(_device, &allocInfo, out _globalDescriptorSet) != Result.Success)
                {
                    return default;
                }
            }

            _lastGlobalBufferHandle = lightBuffer.Buffer.Handle;

            var bufferInfo = new DescriptorBufferInfo
            {
                Buffer = lightBuffer.Buffer,
                Offset = 0,
                Range = lightBuffer.Size
            };

            var write = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _globalDescriptorSet,
                DstBinding = 0,
                DstArrayElement = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageBuffer,
                PBufferInfo = &bufferInfo
            };

            UpdateDeferredDescriptorSet(_globalDescriptorSet, new ReadOnlySpan<WriteDescriptorSet>(&write, 1));
            return _globalDescriptorSet;
        }

        private Sampler GetSampler()
        {
            return _rt.Sampler;
        }

        private void TransitionTrackedLayout(CommandBuffer cmd, Image image, Format format, ref ImageLayout tracked, ImageLayout newLayout, ImageAspectFlags aspect = ImageAspectFlags.ColorBit, uint mipLevels = 1, uint layerCount = 1)
        {
            if (tracked == newLayout)
                return;
            TransitionImageLayout(cmd, image, format, tracked, newLayout, aspect, mipLevels, layerCount);
            tracked = newLayout;
        }

        private void TransitionImageLayout(CommandBuffer cmd, Image image, Format format, ImageLayout oldLayout, ImageLayout newLayout, ImageAspectFlags aspect = ImageAspectFlags.ColorBit, uint mipLevels = 1, uint layerCount = 1)
        {
            bool isComputeCmd =
                ((CommandBufferVK)_halComputeCommandBuffers[0]).VkHandle.Handle == cmd.Handle ||
                ((CommandBufferVK)_halComputeCommandBuffers[1]).VkHandle.Handle == cmd.Handle;
            VulkanSync.TransitionImageLayout(_vk, cmd, image, format, oldLayout, newLayout, aspect, mipLevels, layerCount, isComputeCmd);
        }

        /// <summary>
        /// Renders an isolated linear-depth buffer containing only the selected entities.
        /// Used by the editor selection outline pass.
        /// </summary>
        public unsafe void RenderEditorSelectionDepth(
            CommandBuffer cmd,
            ReadOnlySpan<int> selectedEntityIds,
            ImageView linearDepthView,
            Image linearDepthImage,
            Image depthImage,
            ImageView depthStencilView,
            Matrix4 view,
            Matrix4 proj,
            ECSRegistry? registry = null,
            int frameIdx = -1)
        {
            if (selectedEntityIds.Length == 0)
                return;

            if (frameIdx < 0)
                frameIdx = _frameIndex;

            try
            {
                EnsureEditorSelectionDepthPipeline();
                BuildEditorSelectionFilteredDraws(selectedEntityIds, registry, view);

                bool hasDraws = _editorSelInstanceData.Count > 0
                    && _globalVertexBuffer != null
                    && _globalIndexBuffer != null
                    && _meshDataBuffer != null
                    && _globalVertexBuffer.DeviceAddress != 0
                    && _globalIndexBuffer.NativeHandle != 0;
                if (hasDraws)
                {
                    // Drop instances whose vertex buffer addresses never resolved (avoids GPU AVs).
                    for (int i = 0; i < _editorSelInstanceData.Count; i++)
                    {
                        if (_editorSelInstanceData[i].VertexAddress == 0)
                        {
                            hasDraws = false;
                            break;
                        }
                    }
                }

                if (hasDraws)
                {
                    int slot = frameIdx & 1;
                    UpdateBuffer(ref _editorSelInstanceDataBuffers[slot], _editorSelInstanceData, BufferUsageFlags.StorageBufferBit);
                    UpdateBuffer(ref _editorSelCulledBuffers[slot], _editorSelCulledInstances, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.VertexBufferBit);
                    UpdateBuffer(ref _editorSelNoCullBuffers[slot], _editorSelNoCullInstances, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.VertexBufferBit);
                    UpdateBuffer(ref _editorSelIndirectBuffers[slot], _editorSelIndirect, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.IndirectBufferBit);
                    UpdateBuffer(ref _editorSelNoCullIndirectBuffers[slot], _editorSelNoCullIndirect, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.IndirectBufferBit);
                    if (!TryUpdateEditorSelectionDescriptorSet(ref frameIdx))
                        hasDraws = false;

                    slot = frameIdx & 1;
                    if (_editorSelIndirectBuffers[slot] == null || _editorSelIndirectBuffers[slot]!.NativeHandle == 0)
                        hasDraws = false;
                }

                var vulkanProj = proj * Matrix4.CreateScale(1, 1, 0.5f) * Matrix4.CreateTranslation(0, 0, 0.5f);
                var push = new EditorSelectionDepthPushConstants
                {
                    ViewProj = view * vulkanProj,
                    View = view
                };

                var depthClear = new ClearValue { DepthStencil = new ClearDepthStencilValue(1.0f, 0) };
                var colorClear = new ClearValue { Color = new ClearColorValue(10000.0f, 0, 0, 0) };

                var colorAttachment = new RenderingAttachmentInfo
                {
                    SType = StructureType.RenderingAttachmentInfo,
                    ImageView = linearDepthView,
                    ImageLayout = ImageLayout.General,
                    LoadOp = AttachmentLoadOp.Clear,
                    StoreOp = AttachmentStoreOp.Store,
                    ClearValue = colorClear
                };

                var depthAttachment = new RenderingAttachmentInfo
                {
                    SType = StructureType.RenderingAttachmentInfo,
                    ImageView = depthStencilView,
                    ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
                    LoadOp = AttachmentLoadOp.Clear,
                    StoreOp = AttachmentStoreOp.Store,
                    ClearValue = depthClear
                };

                var renderingInfo = new RenderingInfo
                {
                    SType = StructureType.RenderingInfo,
                    RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight)),
                    LayerCount = 1,
                    ColorAttachmentCount = 1,
                    PColorAttachments = &colorAttachment,
                    PDepthAttachment = &depthAttachment
                };

                BeginHalRendering(cmd, &renderingInfo);

                if (hasDraws
                    && _halEditorSelectionDepthPipeline != null
                    && _editorSelCulledBuffers[frameIdx & 1] != null
                    && (_editorSelIndirect.Count > 0 || _editorSelNoCullIndirect.Count > 0))
                {
                    var viewport = new Viewport(0, (float)_rt.RenderHeight, (float)_rt.RenderWidth, -(float)_rt.RenderHeight, 0, 1);
                    SetViewport(cmd, in viewport);
                    var scissor = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight));
                    SetScissor(cmd, in scissor);

                    Hal(cmd).BindPipeline(_halEditorSelectionDepthPipeline);
                    // Binding 0 is declared by the pipeline but unused by attributes; bind the global VB anyway.
                    Hal(cmd).BindVertexBuffer(0, _globalVertexBuffer!, 0);
                    Hal(cmd).BindIndexBuffer(_globalIndexBuffer!, 0, Vivid3D.Graphics.IndexType.UInt32);

                    var dsArr = stackalloc DescriptorSet[2];
                    dsArr[0] = _editorSelDescriptorSets[frameIdx];
                    dsArr[1] = _rt.TextureDescriptorSet;
                    BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, _halEditorSelectionDepthPipeline, 0, 2, dsArr);
                    Hal(cmd).PushConstants(Vivid3D.Graphics.ShaderStage.Vertex | Vivid3D.Graphics.ShaderStage.Fragment, 0, (uint)sizeof(EditorSelectionDepthPushConstants), &push);

                    int slot = frameIdx & 1;
                    if (_editorSelIndirect.Count > 0 && _editorSelCulledInstances.Count > 0 && _editorSelIndirectBuffers[slot] != null)
                    {
                        Hal(cmd).BindVertexBuffer(1, _editorSelCulledBuffers[slot]!, 0);
                        Hal(cmd).DrawIndexedIndirect(_editorSelIndirectBuffers[slot]!, 0, (uint)_editorSelIndirect.Count, (uint)sizeof(DrawIndexedIndirectCommand));
                    }

                    if (_editorSelNoCullIndirect.Count > 0 && _editorSelNoCullInstances.Count > 0
                        && _editorSelNoCullBuffers[slot] != null && _editorSelNoCullIndirectBuffers[slot] != null)
                    {
                        Hal(cmd).BindVertexBuffer(1, _editorSelNoCullBuffers[slot]!, 0);
                        Hal(cmd).DrawIndexedIndirect(_editorSelNoCullIndirectBuffers[slot]!, 0, (uint)_editorSelNoCullIndirect.Count, (uint)sizeof(DrawIndexedIndirectCommand));
                    }
                }

                Hal(cmd).EndRendering();

                // Keep linear depth in General for the outline compute pass. Leave the depth-stencil
                // attachment in DepthStencilAttachmentOptimal so the next frame can render into it.
                TransitionImageLayout(cmd, linearDepthImage, Format.R32Sfloat, ImageLayout.General, ImageLayout.General, ImageAspectFlags.ColorBit);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[VulkanRaster] RenderEditorSelectionDepth failed: {ex.Message}");
            }
            finally
            {
                ReleaseTransientExternalHal();
            }
        }

        private void EnsureEditorSelectionDepthPipeline()
        {
            if (_editorSelectionDepthPipelineReady)
                return;

            string vertPath = ResolveEditorShaderPath("editor_selection_depth.vert.spv");
            string fragPath = ResolveEditorShaderPath("editor_selection_depth.frag.spv");
            EnsureEditorShaderCompiled("editor_selection_depth.vert", vertPath);
            EnsureEditorShaderCompiled("editor_selection_depth.frag", fragPath);
            if (!File.Exists(vertPath))
                throw new FileNotFoundException("editor_selection_depth.vert.spv not found.", vertPath);
            if (!File.Exists(fragPath))
                throw new FileNotFoundException("editor_selection_depth.frag.spv not found.", fragPath);

            var pushRange = new PushConstantRange
            {
                StageFlags = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
                Offset = 0,
                Size = (uint)sizeof(EditorSelectionDepthPushConstants)
            };
            var layouts = stackalloc DescriptorSetLayout[2];
            layouts[0] = _resolveDescriptorSetLayout;
            layouts[1] = _rt.TextureDescriptorSetLayout;
            var pipelineLayoutInfo = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 2,
                PSetLayouts = layouts,
                PushConstantRangeCount = 1,
                PPushConstantRanges = &pushRange
            };
            _vk.CreatePipelineLayout(_device, &pipelineLayoutInfo, null, out _editorSelectionDepthPipelineLayout);

            var vertModule = CreateShaderModule(File.ReadAllBytes(vertPath));
            var fragModule = CreateShaderModule(File.ReadAllBytes(fragPath));

            var entryPoint = SilkMarshal.StringToPtr("main");
            var shaderStages = stackalloc PipelineShaderStageCreateInfo[2];
            shaderStages[0] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.VertexBit, Module = vertModule, PName = (byte*)entryPoint };
            shaderStages[1] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.FragmentBit, Module = fragModule, PName = (byte*)entryPoint };

            var bindingDescs = stackalloc VertexInputBindingDescription[2];
            bindingDescs[0] = new VertexInputBindingDescription { Binding = 0, Stride = (uint)sizeof(RTVertex), InputRate = VertexInputRate.Vertex };
            bindingDescs[1] = new VertexInputBindingDescription { Binding = 1, Stride = (uint)sizeof(CulledInstanceData), InputRate = VertexInputRate.Instance };

            var attributeDescs = stackalloc VertexInputAttributeDescription[5];
            attributeDescs[0] = new VertexInputAttributeDescription { Binding = 1, Location = 1, Format = Format.R32G32B32A32Sfloat, Offset = 0 };
            attributeDescs[1] = new VertexInputAttributeDescription { Binding = 1, Location = 2, Format = Format.R32G32B32A32Sfloat, Offset = 16 };
            attributeDescs[2] = new VertexInputAttributeDescription { Binding = 1, Location = 3, Format = Format.R32G32B32A32Sfloat, Offset = 32 };
            attributeDescs[3] = new VertexInputAttributeDescription { Binding = 1, Location = 4, Format = Format.R32G32B32A32Sfloat, Offset = 48 };
            attributeDescs[4] = new VertexInputAttributeDescription { Binding = 1, Location = 5, Format = Format.R32Uint, Offset = 64 };

            var vertexInputInfo = new PipelineVertexInputStateCreateInfo { SType = StructureType.PipelineVertexInputStateCreateInfo, VertexBindingDescriptionCount = 2, PVertexBindingDescriptions = bindingDescs, VertexAttributeDescriptionCount = 5, PVertexAttributeDescriptions = attributeDescs };
            var inputAssembly = new PipelineInputAssemblyStateCreateInfo { SType = StructureType.PipelineInputAssemblyStateCreateInfo, Topology = PrimitiveTopology.TriangleList };
            var viewportState = new PipelineViewportStateCreateInfo { SType = StructureType.PipelineViewportStateCreateInfo, ViewportCount = 1, ScissorCount = 1 };
            var rasterizer = new PipelineRasterizationStateCreateInfo { SType = StructureType.PipelineRasterizationStateCreateInfo, PolygonMode = PolygonMode.Fill, LineWidth = 1.0f, CullMode = CullModeFlags.None, FrontFace = FrontFace.CounterClockwise };
            var multisampling = new PipelineMultisampleStateCreateInfo { SType = StructureType.PipelineMultisampleStateCreateInfo, RasterizationSamples = SampleCountFlags.Count1Bit };
            var depthStencil = new PipelineDepthStencilStateCreateInfo { SType = StructureType.PipelineDepthStencilStateCreateInfo, DepthTestEnable = true, DepthWriteEnable = true, DepthCompareOp = CompareOp.Less };

            var colorBlendAttachment = new PipelineColorBlendAttachmentState { ColorWriteMask = ColorComponentFlags.RBit, BlendEnable = false };
            var colorBlending = new PipelineColorBlendStateCreateInfo { SType = StructureType.PipelineColorBlendStateCreateInfo, AttachmentCount = 1, PAttachments = &colorBlendAttachment };

            var dynamicStates = stackalloc DynamicState[2] { DynamicState.Viewport, DynamicState.Scissor };
            var dynamicStateInfo = new PipelineDynamicStateCreateInfo { SType = StructureType.PipelineDynamicStateCreateInfo, DynamicStateCount = 2, PDynamicStates = dynamicStates };

            var pipelineInfo = new GraphicsPipelineCreateInfo
            {
                SType = StructureType.GraphicsPipelineCreateInfo,
                StageCount = 2,
                PStages = shaderStages,
                PVertexInputState = &vertexInputInfo,
                PInputAssemblyState = &inputAssembly,
                PViewportState = &viewportState,
                PRasterizationState = &rasterizer,
                PMultisampleState = &multisampling,
                PDepthStencilState = &depthStencil,
                PColorBlendState = &colorBlending,
                PDynamicState = &dynamicStateInfo,
                Layout = _editorSelectionDepthPipelineLayout,
                RenderPass = default,
                Subpass = 0
            };

            var depthFormat = Format.R32Sfloat;
            var pipelineRenderingInfo = new PipelineRenderingCreateInfo
            {
                SType = StructureType.PipelineRenderingCreateInfo,
                ColorAttachmentCount = 1,
                PColorAttachmentFormats = &depthFormat,
                DepthAttachmentFormat = Format.D32Sfloat
            };
            pipelineInfo.PNext = &pipelineRenderingInfo;

            var editorSelectionVertexLayout = new Vivid3D.Graphics.VertexLayout
            {
                Bindings = new[]
                {
                    new Vivid3D.Graphics.VertexBindingDesc { Binding = 0, Stride = (uint)sizeof(RTVertex) },
                    new Vivid3D.Graphics.VertexBindingDesc { Binding = 1, Stride = (uint)sizeof(CulledInstanceData), PerInstance = true }
                },
                Attributes = new[]
                {
                    new Vivid3D.Graphics.VertexAttributeDesc { Binding = 1, Location = 1, Format = Vivid3D.Graphics.GPUFormat.R32G32B32A32Sfloat, Offset = 0 },
                    new Vivid3D.Graphics.VertexAttributeDesc { Binding = 1, Location = 2, Format = Vivid3D.Graphics.GPUFormat.R32G32B32A32Sfloat, Offset = 16 },
                    new Vivid3D.Graphics.VertexAttributeDesc { Binding = 1, Location = 3, Format = Vivid3D.Graphics.GPUFormat.R32G32B32A32Sfloat, Offset = 32 },
                    new Vivid3D.Graphics.VertexAttributeDesc { Binding = 1, Location = 4, Format = Vivid3D.Graphics.GPUFormat.R32G32B32A32Sfloat, Offset = 48 },
                    new Vivid3D.Graphics.VertexAttributeDesc { Binding = 1, Location = 5, Format = Vivid3D.Graphics.GPUFormat.R32Uint, Offset = 64 }
                }
            };
            _halEditorSelectionDepthPipeline = CreateGraphicsPipeline(
                File.ReadAllBytes(vertPath), File.ReadAllBytes(fragPath),
                new[] { _resolveDescriptorSetLayout, _rt.TextureDescriptorSetLayout }, 1, true, true,
                new[] { new Vivid3D.Graphics.PushConstantRangeDesc { Stages = Vivid3D.Graphics.ShaderStage.Vertex | Vivid3D.Graphics.ShaderStage.Fragment, Offset = 0, Size = (uint)sizeof(EditorSelectionDepthPushConstants) } },
                colorFormat: Format.R32Sfloat, vertexLayout: editorSelectionVertexLayout,
                cull: Vivid3D.Graphics.CullMode.None,
                additiveBlend: false);
            _editorSelectionDepthPipeline = ((PipelineStateVK)_halEditorSelectionDepthPipeline).VkPipeline;

            fixed (DescriptorSet* editorSelSets = _editorSelDescriptorSets)
            {
                for (int i = 0; i < 2; i++)
                {
                    var layout = _resolveDescriptorSetLayout;
                    var allocInfo = new DescriptorSetAllocateInfo
                    {
                        SType = StructureType.DescriptorSetAllocateInfo,
                        DescriptorPool = _descriptorPool,
                        DescriptorSetCount = 1,
                        PSetLayouts = &layout
                    };
                    Result allocRes = _vk.AllocateDescriptorSets(_device, &allocInfo, &editorSelSets[i]);
                    if (allocRes != Result.Success || editorSelSets[i].Handle == 0)
                        throw new Exception($"[VulkanRaster] Failed to allocate editor selection descriptor set[{i}]: {allocRes}");
                }
            }

            _vk.DestroyShaderModule(_device, vertModule, null);
            _vk.DestroyShaderModule(_device, fragModule, null);
            SilkMarshal.FreeString(entryPoint);

            // Only mark ready after pipelines + descriptor sets exist — an early flag left
            // UpdateEditorSelectionDescriptorSet reading default(DescriptorSet) / null buffers.
            _editorSelectionDepthPipelineReady = true;
        }

        private static void EnsureEditorShaderCompiled(string sourceName, string spvPath)
        {
            string srcPath = Path.Combine(VulkanShaderCompiler.EDITOR_SHADER_DIR, sourceName);
            if (!File.Exists(srcPath))
                return;
            if (!File.Exists(spvPath) || File.GetLastWriteTime(srcPath) > File.GetLastWriteTime(spvPath))
                VulkanShaderCompiler.CompileShader(srcPath, spvPath, out _);
        }

        private static string ResolveEditorShaderPath(string filename)
        {
            string rel = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ShadersVK", filename);
            if (File.Exists(rel))
                return rel;
            string dev = Path.Combine(VulkanShaderCompiler.EDITOR_SHADER_DIR, filename);
            if (File.Exists(dev))
                return dev;
            return rel;
        }

        private bool TryUpdateEditorSelectionDescriptorSet(ref int frameIdx)
        {
            if ((uint)frameIdx >= 2)
                frameIdx = 0;

            // Outline can run on the main thread against LastSubmitFrameIndex while that slot's
            // material/resolve buffers were disposed/resized, or before descriptor sets exist.
            if (!_editorSelectionDepthPipelineReady
                || Graphics == null
                || _meshDataBuffer is not GPUBufferVK meshBuf || meshBuf.NativeHandle == 0
                || _globalIndexBuffer is not GPUBufferVK indexBuf || indexBuf.NativeHandle == 0
                || _editorSelInstanceDataBuffers[frameIdx] is not GPUBufferVK instBuf || instBuf.NativeHandle == 0)
                return false;

            if (_materialDataBuffers[frameIdx] is not GPUBufferVK matBuf || matBuf.NativeHandle == 0
                || _resolveDataBuffers[frameIdx] is not GPUBufferVK resolveBuf || resolveBuf.NativeHandle == 0
                || _editorSelDescriptorSets[frameIdx].Handle == 0)
                return false;

            var bufferInfos = stackalloc DescriptorBufferInfo[7];
            bufferInfos[0] = new DescriptorBufferInfo { Buffer = meshBuf.Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            bufferInfos[1] = new DescriptorBufferInfo { Buffer = indexBuf.Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            bufferInfos[2] = new DescriptorBufferInfo { Buffer = meshBuf.Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            bufferInfos[3] = new DescriptorBufferInfo { Buffer = instBuf.Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            bufferInfos[4] = new DescriptorBufferInfo { Buffer = matBuf.Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            bufferInfos[5] = new DescriptorBufferInfo { Buffer = meshBuf.Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            bufferInfos[6] = new DescriptorBufferInfo { Buffer = resolveBuf.Inner.Buffer, Offset = 0, Range = (ulong)sizeof(ResolveData) };

            var ds = _editorSelDescriptorSets[frameIdx];
            var bufferWrites = stackalloc WriteDescriptorSet[7];
            for (int i = 0; i < 6; i++)
            {
                bufferWrites[i] = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = ds,
                    DstBinding = (uint)i,
                    DescriptorCount = 1,
                    DescriptorType = DescriptorType.StorageBuffer,
                    PBufferInfo = &bufferInfos[i]
                };
            }
            bufferWrites[6] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = ds,
                DstBinding = 6,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.UniformBuffer,
                PBufferInfo = &bufferInfos[6]
            };
            UpdateDeferredDescriptorSet(ds, new ReadOnlySpan<WriteDescriptorSet>(bufferWrites, 7));
            return true;
        }

        private void BuildEditorSelectionFilteredDraws(ReadOnlySpan<int> selectedEntityIds, ECSRegistry? registry, Matrix4 view)
        {
            _editorSelInstanceData.Clear();
            _editorSelCulledInstances.Clear();
            _editorSelNoCullInstances.Clear();
            _editorSelIndirect.Clear();
            _editorSelNoCullIndirect.Clear();

            int regularCount = _instanceVertexList.Count;
            var entityIds = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_instanceEntityIds);

            for (int i = 0; i < regularCount; i++)
            {
                if (!ContainsSelectedEntity(entityIds[i], selectedEntityIds))
                    continue;

                uint newIdx = (uint)_editorSelInstanceData.Count;
                _editorSelInstanceData.Add(_instanceDataList[i]);
                _editorSelCulledInstances.Add(new CulledInstanceData
                {
                    ModelView = _instanceDataList[i].Model,
                    InstanceID = newIdx
                });
            }

            for (int j = 0; j < _noCullInstanceVertexList.Count; j++)
            {
                int srcIdx = regularCount + j;
                if (srcIdx >= entityIds.Length || !ContainsSelectedEntity(entityIds[srcIdx], selectedEntityIds))
                    continue;

                uint newIdx = (uint)_editorSelInstanceData.Count;
                _editorSelInstanceData.Add(_instanceDataList[srcIdx]);
                _editorSelNoCullInstances.Add(new CulledInstanceData
                {
                    ModelView = _instanceDataList[srcIdx].Model,
                    InstanceID = newIdx
                });
            }

            if (registry != null)
            {
                _editorSelOdoEntityScratch.Clear();
                for (int o = 0; o < _odoCandidateList.Count; o++)
                {
                    var cand = _odoCandidateList[o];
                    int entityIdx = (int)cand.InstanceKey;
                    if (!ContainsSelectedEntity(entityIdx, selectedEntityIds))
                        continue;
                    if (!_editorSelOdoEntityScratch.Add(entityIdx))
                        continue;

                    AppendEditorSelectionFromOdoCandidate(entityIdx, cand, registry);
                }

                AppendMissingEditorSelectionFromRegistry(selectedEntityIds, registry, view);
            }

            RebuildEditorSelectionIndirect(_editorSelCulledInstances, _editorSelInstanceData, _editorSelIndirect);
            RebuildEditorSelectionIndirect(_editorSelNoCullInstances, _editorSelInstanceData, _editorSelNoCullIndirect);
        }

        private void AppendEditorSelectionFromOdoCandidate(int entityIdx, OdoInstanceRef candidate, ECSRegistry registry)
        {
            if (!registry.EntityActive[entityIdx] || (registry.ComponentMask[entityIdx] & ECSRegistry.MaskRenderable) == 0)
                return;

            var renderable = registry.Renderables[entityIdx];
            if (renderable.Mesh == null)
                return;

            Mesh sourceMesh = renderable.Mesh;
            if (!_globalMeshToIndex.TryGetValue(sourceMesh, out uint meshIdx))
                return;

            uint matIdx = candidate.MaterialIndex;
            if (matIdx == 0 && renderable.Material != null)
                _materialToIndex.TryGetValue(renderable.Material, out matIdx);

            if (!TryResolveVertexAddresses(renderable, sourceMesh, out ulong vertexAddr, out ulong prevVertexAddr))
                return;

            uint newIdx = (uint)_editorSelInstanceData.Count;
            _editorSelInstanceData.Add(new InstanceData
            {
                Model = candidate.Model,
                NormalMatrix = candidate.NormalMatrix,
                PrevModel = candidate.PrevModel,
                MeshIndex = meshIdx,
                MaterialIndex = matIdx,
                VertexAddress = vertexAddr,
                PrevVertexAddress = prevVertexAddr,
                Flags = PackInstanceFlags(in renderable)
            });
            _editorSelNoCullInstances.Add(new CulledInstanceData
            {
                ModelView = candidate.Model,
                InstanceID = newIdx
            });
        }

        private void AppendMissingEditorSelectionFromRegistry(ReadOnlySpan<int> selectedEntityIds, ECSRegistry registry, Matrix4 view)
        {
            int regularCount = _instanceVertexList.Count;
            var entityIds = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_instanceEntityIds);

            for (int s = 0; s < selectedEntityIds.Length; s++)
            {
                int target = selectedEntityIds[s];
                bool foundInRasterPool = false;

                for (int i = 0; i < regularCount; i++)
                {
                    if (entityIds[i] == target)
                    {
                        foundInRasterPool = true;
                        break;
                    }
                }

                if (!foundInRasterPool)
                {
                    for (int j = 0; j < _noCullInstanceVertexList.Count; j++)
                    {
                        int srcIdx = regularCount + j;
                        if (srcIdx < entityIds.Length && entityIds[srcIdx] == target)
                        {
                            foundInRasterPool = true;
                            break;
                        }
                    }
                }

                if (!foundInRasterPool && _editorSelOdoEntityScratch.Contains(target))
                    foundInRasterPool = true;

                if (!foundInRasterPool)
                    AppendEditorSelectionFromRegistry(target, registry, view);
            }
        }

        private void AppendEditorSelectionFromRegistry(int entityIdx, ECSRegistry registry, Matrix4 view)
        {
            if (!registry.EntityActive[entityIdx] || (registry.ComponentMask[entityIdx] & ECSRegistry.MaskRenderable) == 0)
                return;

            var renderable = registry.Renderables[entityIdx];
            if (renderable.Mesh == null)
                return;

            var model = registry.Transforms[entityIdx].WorldMatrix;
            Mesh mesh = ResolveRegisteredLodMesh(renderable.Mesh, model, view, out _, out _);
            if (!_globalMeshToIndex.TryGetValue(mesh, out uint meshIdx))
                return;

            uint matIdx = 0;
            if (renderable.Material != null)
                _materialToIndex.TryGetValue(renderable.Material, out matIdx);

            var normalMatrix = model;
            normalMatrix.Invert();
            normalMatrix.Transpose();

            if (!TryResolveVertexAddresses(renderable, mesh, out ulong vertexAddr, out ulong prevVertexAddr))
                return;

            var prevModel = registry.Transforms[entityIdx].PrevMatrix;

            uint newIdx = (uint)_editorSelInstanceData.Count;
            _editorSelInstanceData.Add(new InstanceData
            {
                Model = model,
                NormalMatrix = normalMatrix,
                PrevModel = prevModel,
                MeshIndex = meshIdx,
                MaterialIndex = matIdx,
                VertexAddress = vertexAddr,
                PrevVertexAddress = prevVertexAddr,
                Flags = PackInstanceFlags(in renderable)
            });
            _editorSelNoCullInstances.Add(new CulledInstanceData
            {
                ModelView = model,
                InstanceID = newIdx
            });
        }

        private static bool ContainsSelectedEntity(int entityId, ReadOnlySpan<int> selectedEntityIds)
        {
            for (int i = 0; i < selectedEntityIds.Length; i++)
            {
                if (selectedEntityIds[i] == entityId)
                    return true;
            }
            return false;
        }

        private void RebuildEditorSelectionIndirect(List<CulledInstanceData> instances, List<InstanceData> instanceData, List<DrawIndexedIndirectCommand> indirectOut)
        {
            indirectOut.Clear();
            if (instances.Count == 0)
                return;

            Mesh? grpMesh = null;
            int grpStart = 0;
            for (int j = 0; j <= instances.Count; j++)
            {
                Mesh? curMesh = null;
                if (j < instances.Count)
                {
                    uint instIdx = instances[j].InstanceID;
                    uint midx = instanceData[(int)instIdx].MeshIndex;
                    if (midx < _globalMeshes.Count)
                        curMesh = _globalMeshes[(int)midx];
                }

                if (curMesh != grpMesh || j == instances.Count)
                {
                    if (grpMesh != null && j > grpStart && _globalMeshToIndex.TryGetValue(grpMesh, out uint meshIdx))
                    {
                        var meshData = _globalMeshData[(int)meshIdx];
                        indirectOut.Add(new DrawIndexedIndirectCommand
                        {
                            IndexCount = _globalMeshIndexCounts[(int)meshIdx],
                            InstanceCount = (uint)(j - grpStart),
                            FirstIndex = meshData.IndexOffset,
                            VertexOffset = 0,
                            FirstInstance = (uint)grpStart
                        });
                    }
                    grpMesh = curMesh;
                    grpStart = j;
                }
            }
        }


        public void Dispose()
        {
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[VulkanRaster] Dispose begin");
            _disposed = true;
            DisposeClusterLod();
            // Drop static resolve hooks before destroying GPU objects (SceneView exit).
            ParticleTextureGpu.ResolveIndex = null;
            ParticleTextureGpu.DefaultGpuIndex = 0;
            try { VirtualRenderNative.SuspendForTeardown(); } catch { }

            lock (_instances)
            {
                _instances.Remove(this);
                if (_instance == this)
                {
                    _instance = null;
                    // Prefer the manager bound to the active SceneView RT over an arbitrary leftover.
                    var preferred = FindForRt(VulkanRTManager.Current);
                    if (preferred != null)
                        _instance = preferred;
                    else
                    {
                        foreach (var other in _instances)
                        {
                            _instance = other;
                            break;
                        }
                    }
                }
            }
            if (_device.Handle == 0)
            {
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[VulkanRaster] Dispose: device already null");
                return;
            }

            // Never SafeDeviceWaitIdle here during SceneView exit — that + FrameSync reset
            // raced VirtualRender/native resolve and aborted with 0xc0000409. Fence waits only.
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[VulkanRaster] Dispose: waiting frame fences");
            try
            {
                WaitForFrameGpuComplete(0);
                WaitForFrameGpuComplete(1);
            }
            catch (Exception ex)
            {
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[VulkanRaster] Fence wait on dispose: {ex.Message}");
            }

            try
            {
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[VulkanRaster] Dispose: HAL command buffers");
                for (int i = 0; i < 2; i++)
                {
                    try { _halCommandBuffers[i]?.Dispose(); } catch { }
                    try { _halShadowCommandBuffers[i]?.Dispose(); } catch { }
                    try { _halShadowFences[i]?.Dispose(); } catch { }
                    try { _halComputeCommandBuffers[i]?.Dispose(); } catch { }
                    try { _halRenderFences[i]?.Dispose(); } catch { }
                    try { _halComputeFences[i]?.Dispose(); } catch { }
                    _shadowCbRecorded[i] = false;
                }
                try { _halCommandPool?.Dispose(); } catch { }
                try { _halShadowCommandPool?.Dispose(); } catch { }
                try { _halComputeCommandPool?.Dispose(); } catch { }
                foreach (var wrapper in _externalHalCommandBuffers.Values)
                {
                    try { wrapper.Dispose(); } catch { }
                }
                _externalHalCommandBuffers.Clear();
                try { ReleaseTransientExternalHal(); } catch { }

                global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[VulkanRaster] Dispose: custom resolve + particles");
                try { CleanupCustomResolveResources(); } catch (Exception ex) { global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[VulkanRaster] CleanupCustomResolve: {ex.Message}"); }
                try { _rainSystem?.Unregister(); } catch { }
                if (_ownsRainGpu)
                {
                    try { _rainGpu?.Dispose(); } catch { }
                }
                _rainGpu = null;
                _ownsRainGpu = true;
                try { _particleSystem?.Dispose(); } catch { }
                _particleSystem = null;
                try { DisposeForwardResources(); } catch { }
                try { DestroyEmissiveBloomResources(); } catch { }
                try { DestroyToneMapResources(); } catch { }

                global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[VulkanRaster] Dispose: shadows + buffers");
                foreach (var cube in _shadowCubemaps)
                {
                    try { cube.Dispose(); } catch { }
                }
                foreach (var cube in _shadowStaticCubemaps)
                {
                    try { cube.Dispose(); } catch { }
                }
                foreach (var map in _shadow2DMaps)
                {
                    try { DestroyShadow2DMap(map); } catch { }
                }
                foreach (var map in _csmStaticCacheMaps)
                {
                    try { DestroyShadow2DMap(map); } catch { }
                }
                _csmStaticCacheMaps.Clear();
                _csmStaticCacheLayouts.Clear();
                try { _dummyShadowCubemap?.Dispose(); } catch { }
                try { _dummyShadow2D?.Dispose(); } catch { }
                try { _directionalCsmBuffer?.Dispose(); } catch { }

                for (int i = 0; i < 2; i++)
                {
                    try { _instanceDataBuffers[i]?.Dispose(); } catch { }
                    try { _instanceVertexBuffers[i]?.Dispose(); } catch { }
                    try { _culledInstanceBuffers[i]?.Dispose(); } catch { }
                    try { _indirectDrawBuffers[i]?.Dispose(); } catch { }
                    try { _meshBoundsBuffers[i]?.Dispose(); } catch { }
                    try { _meshletSphereBuffers[i]?.Dispose(); } catch { }
                    try { _materialDataBuffers[i]?.Dispose(); } catch { }
                    try { _resolveDataBuffers[i]?.Dispose(); } catch { }
                    try { _clusterAABBBuffers[i]?.Dispose(); } catch { }
                    try { _lightIndexListBuffers[i]?.Dispose(); } catch { }
                    try { _clusterLightListBuffers[i]?.Dispose(); } catch { }
                    try { _globalCounterBuffers[i]?.Dispose(); } catch { }
                    try { _cullCounterBuffers[i]?.Dispose(); } catch { }
                    try { _noCullInstanceVertexBuffers[i]?.Dispose(); } catch { }
                    try { _noCullIndirectDrawBuffers[i]?.Dispose(); } catch { }
                    try { _odoCandidateBuffers[i]?.Dispose(); } catch { }
                    try { _odoVisibleClusterBuffers[i]?.Dispose(); } catch { }
                    try { _odoDrawBuffers[i]?.Dispose(); } catch { }
                    try { _odoDrawCountBuffers[i]?.Dispose(); } catch { }
                    try { _odoMeshTaskDispatchBuffers[i]?.Dispose(); } catch { }
                }
                try { _cullVisibilityHistoryBuffer?.Dispose(); } catch { }
                _cullVisibilityHistoryBuffer = null;
                _cullVisibilityHistoryCapacity = 0;

                try { _globalVertexBuffer?.Dispose(); } catch { }
                try { _globalIndexBuffer?.Dispose(); } catch { }
                try { _meshDataBuffer?.Dispose(); } catch { }
                try { _odoGroupDataBuffer?.Dispose(); } catch { }
                try { _odoClusterDataBuffer?.Dispose(); } catch { }
                try { _odoClusterVertexBuffer?.Dispose(); } catch { }
                try { _odoIndexBuffer?.Dispose(); } catch { }
                try { DisposeOdoGpuProfiling(); } catch { }
                for (int i = 0; i < _sceneGpuQueryPools.Length; i++)
                {
                    if (_sceneGpuQueryPools[i].Handle != 0)
                    {
                        try { _vk.DestroyQueryPool(_device, _sceneGpuQueryPools[i], null); } catch { }
                        _sceneGpuQueryPools[i] = default;
                    }
                }

                // HAL PipelineState owns the VkPipeline. Never DestroyPipeline the Silk aliases
                // and then Dispose the HAL wrapper — that double-free was 0xc0000409 on exit.
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[VulkanRaster] Dispose: HAL pipelines");
                _halSkyboxPipeline = DisposeHalPipeline(_halSkyboxPipeline, ref _skyboxPipeline)!;
                _halSkyboxPipelineVol = DisposeHalPipeline(_halSkyboxPipelineVol, ref _skyboxPipelineVol);
                SafeDestroyPipelineLayout(ref _skyboxLayout);
                SafeDestroyDescriptorSetLayout(ref _skyboxDescriptorLayout);

                try { DestroyOverlayMsaaResources(); } catch { }
                try { DestroyTerrainMsaaResources(); } catch { }
                try { DestroyMsaaDepthMinResolve(); } catch { }
                try { DestroyForwardMsaaResources(); } catch { }
                try { DestroyRefractionGrabResources(); } catch { }
                try { DestroyWaterPipeline(); } catch { }

                _halGridPipeline = DisposeHalPipeline(_halGridPipeline, ref _gridPipeline)!;
                _halGizmoPipeline = DisposeHalPipeline(_halGizmoPipeline, ref _gizmoPipeline)!;
                _halNotesPipeline = DisposeHalPipeline(_halNotesPipeline);
                _halMeshEditWirePipeline = DisposeHalPipeline(_halMeshEditWirePipeline);
                _halMeshEditLinePipeline = DisposeHalPipeline(_halMeshEditLinePipeline);
                _halMeshEditPointPipeline = DisposeHalPipeline(_halMeshEditPointPipeline);
                _halMeshEditSolidPipeline = DisposeHalPipeline(_halMeshEditSolidPipeline);
                SafeDestroyPipelineLayout(ref _gridLayout);

                SafeDestroySampler(ref _shadowSampler);
                SafeDestroySampler(ref _visMsaaNearestSampler);
                if (_dummyVisMsaaView.Handle != 0)
                {
                    try { _rt.DestroyPublicImage(_dummyVisMsaaImage, _dummyVisMsaaMemory, _dummyVisMsaaView); } catch { }
                    _dummyVisMsaaView = default;
                    _dummyVisMsaaImage = default;
                    _dummyVisMsaaMemory = default;
                }
                if (_dummyDepthMsaaView.Handle != 0)
                {
                    try { _rt.DestroyPublicImage(_dummyDepthMsaaImage, _dummyDepthMsaaMemory, _dummyDepthMsaaView); } catch { }
                    _dummyDepthMsaaView = default;
                    _dummyDepthMsaaImage = default;
                    _dummyDepthMsaaMemory = default;
                }
                _halShadowPipeline = DisposeHalPipeline(_halShadowPipeline, ref _shadowPipeline)!;
                _halShadow2DPipeline = DisposeHalPipeline(_halShadow2DPipeline, ref _shadow2DPipeline)!;
                _halRainHeightPipeline = DisposeHalPipeline(_halRainHeightPipeline)!;
                _halShadowCubeColorPipeline = DisposeHalPipeline(_halShadowCubeColorPipeline)!;
                _halShadowCubeTranslucentPipeline = DisposeHalPipeline(_halShadowCubeTranslucentPipeline)!;
                _halShadowIndirectPipeline = DisposeHalPipeline(_halShadowIndirectPipeline, ref _shadowIndirectPipeline)!;
                SafeDestroyPipelineLayout(ref _shadowPipelineLayout);

                _halEditorSelectionDepthPipeline = DisposeHalPipeline(_halEditorSelectionDepthPipeline, ref _editorSelectionDepthPipeline)!;
                SafeDestroyPipelineLayout(ref _editorSelectionDepthPipelineLayout);
                for (int i = 0; i < 2; i++)
                {
                    try { _editorSelInstanceDataBuffers[i]?.Dispose(); } catch { }
                    try { _editorSelCulledBuffers[i]?.Dispose(); } catch { }
                    try { _editorSelNoCullBuffers[i]?.Dispose(); } catch { }
                    try { _editorSelIndirectBuffers[i]?.Dispose(); } catch { }
                    try { _editorSelNoCullIndirectBuffers[i]?.Dispose(); } catch { }
                }

                _halVisPipeline = DisposeHalPipeline(_halVisPipeline, ref _visPipeline)!;
                _halVisPipelineNoCull = DisposeHalPipeline(_halVisPipelineNoCull, ref _visPipelineNoCull)!;
                _halVisWireframePipeline = DisposeHalPipeline(_halVisWireframePipeline, ref _visWireframePipeline);
                _halVisWireframePipelineNoCull = DisposeHalPipeline(_halVisWireframePipelineNoCull, ref _visWireframePipelineNoCull);
                SafeDestroyPipelineLayout(ref _visPipelineLayout);
                _halResolvePipeline = DisposeHalPipeline(_halResolvePipeline, ref _resolvePipeline)!;
                SafeDestroyPipelineLayout(ref _resolvePipelineLayout);
                SafeDestroyPipeline(ref _terrainPipeline);
                SafeDestroyPipelineLayout(ref _terrainPipelineLayout);
                SafeDestroyDescriptorSetLayout(ref _terrainDescriptorLayout);
                for (int i = 0; i < 2; i++)
                {
                    try { _terrainLayerUniformBuffers[i]?.Dispose(); } catch { }
                    try { _terrainFrameUniformBuffers[i]?.Dispose(); } catch { }
                }

                SafeDestroyDescriptorSetLayout(ref _resolveDescriptorSetLayout);
                SafeDestroyDescriptorSetLayout(ref _visBufferDescriptorSetLayout);
                SafeDestroyDescriptorSetLayout(ref _clusterDataLayout);
                SafeDestroyDescriptorSetLayout(ref _clusteredGLayout);
                SafeDestroyDescriptorSetLayout(ref _shadowDescriptorSetLayout);
                SafeDestroyDescriptorSetLayout(ref _volumetricLightDescriptorSetLayout);
                SafeDestroyDescriptorSetLayout(ref _volumetricDescriptorSetLayout);
                SafeDestroyDescriptorSetLayout(ref _volumetricIntegrateDescriptorSetLayout);

                try { DestroyVsmResources(); } catch { }
                try { DisposePbrSky(); } catch { }

                _halClusterGenPipeline = DisposeHalPipeline(_halClusterGenPipeline, ref _clusterGenPipeline)!;
                SafeDestroyPipelineLayout(ref _clusterGenLayout);
                _halClusterCullPipeline = DisposeHalPipeline(_halClusterCullPipeline, ref _clusterCullPipeline)!;
                SafeDestroyPipelineLayout(ref _clusterCullLayout);
                _halClusterLightPipeline = DisposeHalPipeline(_halClusterLightPipeline, ref _clusterLightPipeline)!;
                _halClusterLightPipelineVol = DisposeHalPipeline(_halClusterLightPipelineVol, ref _clusterLightPipelineVol);
                SafeDestroyPipelineLayout(ref _clusterLightLayout);
                _halVolumetricInjectPipeline = DisposeHalPipeline(_halVolumetricInjectPipeline, ref _volumetricInjectPipeline)!;
                _halVolumetricIntegratePipeline = DisposeHalPipeline(_halVolumetricIntegratePipeline, ref _volumetricIntegratePipeline)!;
                SafeDestroyPipelineLayout(ref _volumetricPipelineLayout);
                SafeDestroyPipelineLayout(ref _volumetricIntegratePipelineLayout);
                _halVolumetricBlurPipeline = DisposeHalPipeline(_halVolumetricBlurPipeline, ref _volumetricBlurPipeline)!;
                SafeDestroyPipelineLayout(ref _volumetricBlurPipelineLayout);
                SafeDestroyDescriptorSetLayout(ref _volumetricBlurDescriptorSetLayout);
                _halVolumetricTemporalPipeline = DisposeHalPipeline(_halVolumetricTemporalPipeline, ref _volumetricTemporalPipeline)!;
                SafeDestroyPipelineLayout(ref _volumetricTemporalPipelineLayout);
                SafeDestroyDescriptorSetLayout(ref _volumetricTemporalDescriptorSetLayout);
                for (int i = 0; i < _volumetricTemporalParamBuffers.Length; i++)
                {
                    try { _volumetricTemporalParamBuffers[i]?.Dispose(); } catch { }
                    _volumetricTemporalParamBuffers[i] = null;
                }

                _halCullPipeline = DisposeHalPipeline(_halCullPipeline, ref _cullPipeline)!;
                SafeDestroyPipelineLayout(ref _cullPipelineLayout);
                SafeDestroyDescriptorSetLayout(ref _cullDescriptorSetLayout);
                DisposeGpuBvhCull();
                // ODO vis pipelines may be raw or HAL depending on path — destroy safely once.
                SafeDestroyPipeline(ref _odoVisPipeline);
                SafeDestroyPipeline(ref _odoVisWireframePipeline);
                SafeDestroyPipeline(ref _odoVisMeshPipeline);
                SafeDestroyPipeline(ref _odoCullPipeline);
                SafeDestroyPipelineLayout(ref _odoCullPipelineLayout);
                SafeDestroyDescriptorSetLayout(ref _odoCullDescriptorSetLayout);

                _halHiZPipeline = DisposeHalPipeline(_halHiZPipeline, ref _hiZPipeline)!;
                SafeDestroyPipelineLayout(ref _hiZPipelineLayout);
                SafeDestroyDescriptorSetLayout(ref _hiZDescriptorSetLayout);
                SafeDestroyDescriptorPool(ref _hiZDescriptorPool);

                if (_rt != null && _rt.Context != null && _rt.Context.VRSSupported)
                {
                    _halVrsPipeline = DisposeHalPipeline(_halVrsPipeline, ref _vrsPipeline)!;
                    SafeDestroyPipelineLayout(ref _vrsPipelineLayout);
                    SafeDestroyDescriptorSetLayout(ref _vrsDescriptorSetLayout);
                }

                _halPipeline = DisposeHalPipeline(_halPipeline)!;
                SafeDestroyDescriptorPool(ref _descriptorPool);
                if (_dummySkyShBuffer.Handle != 0)
                {
                    try { _vk.DestroyBuffer(_device, _dummySkyShBuffer, null); } catch { }
                    _dummySkyShBuffer = default;
                }
                if (_dummySkyShMemory.Handle != 0)
                {
                    try { _vk.FreeMemory(_device, _dummySkyShMemory, null); } catch { }
                    _dummySkyShMemory = default;
                }
                if (_ambientBuffer.Handle != 0)
                {
                    try { _vk.DestroyBuffer(_device, _ambientBuffer, null); } catch { }
                    _ambientBuffer = default;
                }
                if (_ambientMemory.Handle != 0)
                {
                    try { _vk.FreeMemory(_device, _ambientMemory, null); } catch { }
                    _ambientMemory = default;
                    _ambientMapped = null;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[VulkanRaster] Dispose failed: {ex}");
            }

            global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[VulkanRaster] Dispose done");
        }

        private void SafeDestroyPipeline(ref Pipeline pipeline)
        {
            if (pipeline.Handle == 0) return;
            try { _vk.DestroyPipeline(_device, pipeline, null); } catch { }
            pipeline = default;
        }

        // NRT: PipelineState vs PipelineState? are not distinct overloads — take by value, return null.
        private static Vivid3D.Graphics.PipelineState? DisposeHalPipeline(Vivid3D.Graphics.PipelineState? hal)
        {
            try { hal?.Dispose(); } catch { }
            return null;
        }

        private static Vivid3D.Graphics.PipelineState? DisposeHalPipeline(Vivid3D.Graphics.PipelineState? hal, ref Pipeline alias)
        {
            try { hal?.Dispose(); } catch { }
            alias = default;
            return null;
        }

        private void SafeDestroyPipelineLayout(ref PipelineLayout layout)
        {
            if (layout.Handle == 0) return;
            try { _vk.DestroyPipelineLayout(_device, layout, null); } catch { }
            layout = default;
        }

        private void SafeDestroyDescriptorSetLayout(ref DescriptorSetLayout layout)
        {
            if (layout.Handle == 0) return;
            try { _vk.DestroyDescriptorSetLayout(_device, layout, null); } catch { }
            layout = default;
        }

        private void SafeDestroyDescriptorPool(ref DescriptorPool pool)
        {
            if (pool.Handle == 0) return;
            try { _vk.DestroyDescriptorPool(_device, pool, null); } catch { }
            pool = default;
        }

        private void SafeDestroySampler(ref Sampler sampler)
        {
            if (sampler.Handle == 0) return;
            try { _vk.DestroySampler(_device, sampler, null); } catch { }
            sampler = default;
        }

        public unsafe void SetCustomResolveShader(string? spvPath, UserMaterial? userMat)
        {
            if (spvPath != null && userMat != null)
            {
                spvPath = ResolveUserMaterialSpvPath(spvPath);
                if (string.IsNullOrEmpty(spvPath) || !File.Exists(spvPath))
                {
                    _customResolveShaderPath = null;
                    _customUserMaterial = null;
                    _customResolveActive = false;
                    return;
                }
            }

            // Store intent — actual Vulkan work happens at the start of the next frame
            // so we never touch pipelines while the GPU might be using them.
            _customResolveShaderPath = spvPath;
            _customUserMaterial = userMat;
            _customResolveActive = (spvPath != null && userMat != null);

            if (spvPath != null && userMat != null && !_customResolvePipelines.ContainsKey(spvPath))
            {
                // Queue the pipeline build — will be executed on the render thread before next recording
                _pendingCustomPipelineBuilds.Enqueue((spvPath, userMat));
            }

            // Enqueue a full recreate of the standard resolve pipeline too (for legacy set 3 compat)
            // This runs on the render thread start-of-frame via ProcessPendingPipelineBuilds()
        }

        /// <summary>
        /// Builds the custom resolve pipeline immediately after waiting for the GPU to finish.
        /// Call from ApplyMaterial / CompileGraph so the first preview frame never replays resolve
        /// without the custom graph (avoids black patches when normal maps are connected).
        /// </summary>
        public void EnsureCustomResolvePipelineReady(UserMaterial userMat)
        {
            string spvPath = ResolveUserMaterialSpvPath(userMat.VulkanResolveSpvPath);
            if (string.IsNullOrEmpty(spvPath) || !spvPath.EndsWith(".spv", StringComparison.OrdinalIgnoreCase) || !File.Exists(spvPath))
                return;

            if (_customResolvePipelines.ContainsKey(spvPath))
            {
                _customResolveShaderPath = spvPath;
                _customUserMaterial = userMat;
                _customResolveActive = true;
                return;
            }

            WaitForFrameGpuComplete(0);
            if (!_minimalToolPreview)
                WaitForFrameGpuComplete(1);

            try
            {
                GetOrCreateCustomResolvePipeline(spvPath, userMat);
                _customResolveShaderPath = spvPath;
                _customUserMaterial = userMat;
                _customResolveActive = true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[VulkanRasterManager] EnsureCustomResolvePipelineReady failed for {spvPath}: {ex.Message}");
            }
        }

        /// <summary>
        /// Called at the very start of each frame, before command buffer recording begins.
        /// Safely builds any queued custom pipelines and frees deferred-destroyed ones.
        /// This ensures Vulkan objects are never created or destroyed while a command buffer
        /// that references them is in-flight.
        /// </summary>
        private unsafe void ProcessPendingPipelineBuilds()
        {
            // 1. Tick down deferred-destroy queue (free resources after enough frames have passed)
            int count = _deferredDestroyQueue.Count;
            for (int i = 0; i < count; i++)
            {
                var (framesLeft, data) = _deferredDestroyQueue.Dequeue();
                framesLeft--;
                if (framesLeft <= 0)
                {
                    // Safe to destroy now â€” GPU has moved on
                    if (data.Pipeline.Handle != 0) _vk.DestroyPipeline(_device, data.Pipeline, null);
                    if (data.PipelineLayout.Handle != 0) _vk.DestroyPipelineLayout(_device, data.PipelineLayout, null);
                    if (data.DescriptorSetLayout.Handle != 0) _vk.DestroyDescriptorSetLayout(_device, data.DescriptorSetLayout, null);
                    if (data.UniformBuffers != null)
                        for (int j = 0; j < 2; j++) data.UniformBuffers[j]?.Dispose();
                }
                else
                {
                    _deferredDestroyQueue.Enqueue((framesLeft, data));
                }
            }

            // 2. Drain the pending build queue â€” create pipelines before any recording this frame
            while (_pendingCustomPipelineBuilds.TryDequeue(out var pending))
            {
                var (spvPath, userMat) = pending;
                spvPath = ResolveUserMaterialSpvPath(spvPath);
                if (string.IsNullOrEmpty(spvPath) || !File.Exists(spvPath))
                    continue;
                if (_customResolvePipelines.ContainsKey(spvPath))
                    continue;

                // If we already have a pipeline for this path, move the old one to the deferred-destroy queue
                if (_customResolvePipelines.TryGetValue(spvPath, out var old))
                {
                    _deferredDestroyQueue.Enqueue((2, old));  // destroy after 2 frames
                    _customResolvePipelines.Remove(spvPath);
                }

                try
                {
                    GetOrCreateCustomResolvePipeline(spvPath, userMat);
                    if (userMat.UsesAlphaBlend && !string.IsNullOrEmpty(userMat.VulkanForwardAlphaSpvPath))
                    {
                        InvalidateForwardAlphaPipelinesFor(userMat.VulkanForwardAlphaSpvPath);
                        QueueUserMaterialForwardAlphaPipelineBuild(userMat);
                    }
                    if (userMat.UsesRefraction && !string.IsNullOrEmpty(userMat.VulkanRefractionSpvPath))
                    {
                        InvalidateForwardAlphaPipelinesFor(userMat.VulkanRefractionSpvPath);
                        QueueUserMaterialRefractionPipelineBuild(userMat);
                    }
                    if (userMat.UsesAlphaBlend && !string.IsNullOrEmpty(userMat.VulkanShadowColorSpvPath))
                    {
                        InvalidateShadowColorPipelinesFor(userMat.VulkanShadowColorSpvPath);
                    }
                    GameRenderer.InvalidateAllCaches();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[VulkanRasterManager] Failed to build custom pipeline for {spvPath}: {ex.Message}");
                }
            }
        }

        private void InvalidateForwardAlphaPipelinesFor(string? alphaSpvPath)
        {
            if (string.IsNullOrEmpty(alphaSpvPath))
                return;

            string resolved = ResolveUserMaterialSpvPath(alphaSpvPath) ?? alphaSpvPath;
            var toRemove = new System.Collections.Generic.List<string>();
            foreach (var key in _customForwardAlphaPipelines.Keys)
            {
                if (key.StartsWith(resolved, StringComparison.OrdinalIgnoreCase)
                    || key.StartsWith(alphaSpvPath, StringComparison.OrdinalIgnoreCase))
                    toRemove.Add(key);
            }

            foreach (var key in toRemove)
            {
                if (_customForwardAlphaPipelines.TryGetValue(key, out var old))
                {
                    _deferredDestroyQueue.Enqueue((2, old));
                    _customForwardAlphaPipelines.Remove(key);
                }
            }
        }

        private void InvalidateShadowColorPipelinesFor(string? shadowSpvPath)
        {
            if (string.IsNullOrEmpty(shadowSpvPath))
                return;

            string resolved = ResolveUserMaterialSpvPath(shadowSpvPath) ?? shadowSpvPath;
            if (_customShadowColorPipelines.TryGetValue(resolved, out var old))
            {
                _deferredDestroyQueue.Enqueue((2, old));
                _customShadowColorPipelines.Remove(resolved);
            }
            if (!string.Equals(resolved, shadowSpvPath, StringComparison.OrdinalIgnoreCase)
                && _customShadowColorPipelines.TryGetValue(shadowSpvPath, out var old2))
            {
                _deferredDestroyQueue.Enqueue((2, old2));
                _customShadowColorPipelines.Remove(shadowSpvPath);
            }
        }

        private void DestroyCustomResolvePipelineData(CustomResolvePipelineData data)
        {
            // HalPipeline owns the VkPipeline — do not DestroyPipeline(data.Pipeline) as well.
            try { data.HalPipeline?.Dispose(); } catch { }
            data.HalPipeline = null!;
            data.Pipeline = default;
            if (data.PipelineLayout.Handle != 0)
            {
                try { _vk.DestroyPipelineLayout(_device, data.PipelineLayout, null); } catch { }
                data.PipelineLayout = default;
            }
            if (data.DescriptorSetLayout.Handle != 0)
            {
                try { _vk.DestroyDescriptorSetLayout(_device, data.DescriptorSetLayout, null); } catch { }
                data.DescriptorSetLayout = default;
            }
            if (data.UniformBuffers != null)
            {
                for (int i = 0; i < data.UniformBuffers.Length; i++)
                {
                    try { data.UniformBuffers[i]?.Dispose(); } catch { }
                    data.UniformBuffers[i] = null;
                }
            }
        }

        private unsafe void CleanupCustomResolveResources()
        {
            // Flush deferred destroy queue immediately
            while (_deferredDestroyQueue.Count > 0)
            {
                var (_, data) = _deferredDestroyQueue.Dequeue();
                DestroyCustomResolvePipelineData(data);
            }

            // Discard any pending build requests since we are cleaning up/disposing
            while (_pendingCustomPipelineBuilds.TryDequeue(out _)) { }

            foreach (var kvp in _customResolvePipelines)
                DestroyCustomResolvePipelineData(kvp.Value);
            _customResolvePipelines.Clear();

            foreach (var kvp in _customForwardAlphaPipelines)
                DestroyCustomResolvePipelineData(kvp.Value);
            _customForwardAlphaPipelines.Clear();

            foreach (var kvp in _customShadowColorPipelines)
                DestroyCustomResolvePipelineData(kvp.Value);
            _customShadowColorPipelines.Clear();

            for (int i = 0; i < 2; i++)
            {
                if (_customUniformBuffers[i] != null)
                {
                    _customUniformBuffers[i]!.Dispose();
                    _customUniformBuffers[i] = null;
                }
                _customDescriptorSets[i] = default;
            }

            if (_customDescriptorSetLayout.Handle != 0)
            {
                _vk.DestroyDescriptorSetLayout(_device, _customDescriptorSetLayout, null);
                _customDescriptorSetLayout = default;
            }
        }

        private struct ShaderBindings
        {
            public Dictionary<string, uint> TextureBindings;
            public uint? UniformBlockBinding;
        }

        private readonly struct UserMaterialResolveDraw
        {
            public readonly string spvPath;
            public readonly UserMaterial mat;
            public readonly uint matIdx;
            public readonly bool batchAllMaterials;

            public UserMaterialResolveDraw(string spvPath, UserMaterial mat, uint matIdx, bool batchAllMaterials)
            {
                this.spvPath = spvPath;
                this.mat = mat;
                this.matIdx = matIdx;
                this.batchAllMaterials = batchAllMaterials;
            }
        }

        private System.Collections.Generic.List<UserMaterialResolveDraw> BuildUserMaterialResolveDraws()
        {
            var draws = _userMaterialResolveDrawsScratch;
            draws.Clear();
            var bySpv = _userMaterialBySpvScratch;
            foreach (var group in bySpv.Values)
                group.Clear();

            foreach (var (userMat, matIdx) in _activeUserMaterials)
            {
                var spvPath = ResolveUserMaterialSpvPath(userMat.VulkanResolveSpvPath);
                if (string.IsNullOrEmpty(spvPath) || !spvPath.EndsWith(".spv", StringComparison.OrdinalIgnoreCase) || !File.Exists(spvPath))
                {
                    if (_customResolveActive && _customResolveShaderPath != null && File.Exists(_customResolveShaderPath))
                        spvPath = _customResolveShaderPath;
                    else
                        continue;
                }

                if (!bySpv.TryGetValue(spvPath, out var group))
                {
                    group = new System.Collections.Generic.List<(UserMaterial, uint)>(4);
                    bySpv[spvPath] = group;
                }
                group.Add((userMat, matIdx));
            }

            foreach (var kvp in bySpv)
            {
                var spvPath = kvp.Key;
                var group = kvp.Value;
                if (group.Count == 0)
                    continue;
                if (group.Count == 1)
                {
                    draws.Add(new UserMaterialResolveDraw(spvPath, group[0].mat, group[0].matIdx, false));
                    continue;
                }

                // Same compiled SPV for multiple material indices — one draw, filter in shader via instance.materialIndex.
                draws.Add(new UserMaterialResolveDraw(spvPath, group[0].mat, group[0].matIdx, true));
            }

            return draws;
        }

        private static string ResolveUserMaterialSpvPath(string? spvPath)
        {
            if (string.IsNullOrEmpty(spvPath))
                return "";

            // Disk first, then extract packed project SPIR-V from data.content (GamePlayer).
            string materialized = ResourceManager.MaterializeProjectAssetPath(spvPath);
            if (!string.IsNullOrEmpty(materialized) && File.Exists(materialized))
                return materialized;

            string resolved = ResourceManager.GetPath(spvPath);
            if (File.Exists(resolved))
                return resolved;

            return Path.IsPathRooted(spvPath) && File.Exists(spvPath) ? spvPath : resolved;
        }

        private static string MakeForwardAlphaPipelineKey(string spvPath, bool cullBackface, int sampleCount = 1, bool opaque = false) =>
            spvPath + (cullBackface ? "|cull|straight" : "|nocull|straight") + "|msaa" + Math.Max(1, sampleCount) + (opaque ? "|opaq" : "");

        /// <summary>Avoid re-running Prepare every frame when glslang is missing / compile fails.</summary>
        private static readonly HashSet<UserMaterial> _userMatSpvPrepAttempted = new();

        public void QueueUserMaterialPipelineBuild(UserMaterial userMat)
        {
            // Missing .frag.spv → CustomGraph pixels skip standard resolve (sky hole). Prep once.
            string spvPath = ResolveUserMaterialSpvPath(userMat.VulkanResolveSpvPath);
            if (string.IsNullOrEmpty(spvPath) || !spvPath.EndsWith(".spv", StringComparison.OrdinalIgnoreCase) || !File.Exists(spvPath))
            {
                if (_userMatSpvPrepAttempted.Add(userMat))
                {
                    try { ResourceManager.PrepareUserMaterialForVulkan(userMat); }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[VulkanRaster] PrepareUserMaterialForVulkan failed: {ex.Message}");
                    }
                }
                spvPath = ResolveUserMaterialSpvPath(userMat.VulkanResolveSpvPath);
            }

            if (string.IsNullOrEmpty(spvPath) || !spvPath.EndsWith(".spv", StringComparison.OrdinalIgnoreCase) || !File.Exists(spvPath))
                return;

            if (!string.Equals(userMat.VulkanResolveSpvPath, spvPath, StringComparison.OrdinalIgnoreCase))
                userMat.VulkanResolveSpvPath = spvPath;

            if (_customResolvePipelines.ContainsKey(spvPath))
                return;

            _pendingCustomPipelineBuilds.Enqueue((spvPath, userMat));
            GameRenderer.InvalidateAllCaches();
        }

        public bool HasPendingUserMaterialPipelines =>
            !_pendingCustomPipelineBuilds.IsEmpty;

        public int BypassHiZFrames => _bypassHiZFrames;

        private static ShaderBindings ParseShaderBindings(string fragPath, UserMaterial userMat)
        {
            string resolvedFragPath = ResourceManager.MaterializeProjectAssetPath(fragPath);
            if (string.IsNullOrEmpty(resolvedFragPath) || !File.Exists(resolvedFragPath))
            {
                resolvedFragPath = ResourceManager.GetPath(fragPath);
                if (!File.Exists(resolvedFragPath) && File.Exists(fragPath))
                    resolvedFragPath = fragPath;
            }

            if (File.Exists(resolvedFragPath))
            {
                DateTime writeUtc = File.GetLastWriteTimeUtc(resolvedFragPath);
                lock (s_shaderBindingsCache)
                {
                    if (s_shaderBindingsCache.TryGetValue(resolvedFragPath, out var cached)
                        && cached.writeUtc == writeUtc)
                        return cached.bindings;
                }
            }

            var bindings = new ShaderBindings
            {
                TextureBindings = new Dictionary<string, uint>(),
                UniformBlockBinding = null
            };

            if (!File.Exists(resolvedFragPath))
            {
                // Fallback sequentially using userMat textures
                int tIdx = 0;
                if (userMat != null)
                {
                    foreach (var kvp in userMat.Textures)
                    {
                        bindings.TextureBindings[kvp.Key] = (uint)tIdx++;
                    }
                    bool hasUniformProps = false;
                    foreach (var p in userMat.GetType().GetProperties())
                    {
                        if (System.Attribute.IsDefined(p, typeof(Vivid3D.Graphs.GraphVariableAttribute))
                            && p.PropertyType.Name != "Tex2D")
                        {
                            hasUniformProps = true;
                            break;
                        }
                    }
                    if (hasUniformProps)
                        bindings.UniformBlockBinding = (uint)tIdx;
                }
                return bindings;
            }

            try
            {
                var lines = File.ReadAllLines(resolvedFragPath);
                foreach (var line in lines)
                {
                    var trimmed = line.Trim();
                    if (!trimmed.Contains("set = 3") && !trimmed.Contains("set = 0")) continue;

                    // Parse binding index
                    // E.g. layout(set = 3, binding = 2)
                    int bindingIdx = trimmed.IndexOf("binding");
                    if (bindingIdx == -1) continue;

                    int eqIdx = trimmed.IndexOf('=', bindingIdx);
                    if (eqIdx == -1) continue;

                    // Read digits after '='
                    int start = eqIdx + 1;
                    while (start < trimmed.Length && char.IsWhiteSpace(trimmed[start]))
                        start++;

                    int end = start;
                    while (end < trimmed.Length && char.IsDigit(trimmed[end]))
                        end++;

                    if (end == start) continue;
                    if (!uint.TryParse(trimmed.Substring(start, end - start), out uint binding))
                        continue;

                    // Now check if it's a sampler2D or MaterialParams
                    if (trimmed.Contains("uniform sampler2D"))
                    {
                        // E.g. layout(...) uniform sampler2D myTexture;
                        int typeIdx = trimmed.IndexOf("sampler2D");
                        int nameStart = typeIdx + "sampler2D".Length;
                        while (nameStart < trimmed.Length && char.IsWhiteSpace(trimmed[nameStart]))
                            nameStart++;

                        int nameEnd = nameStart;
                        while (nameEnd < trimmed.Length && (char.IsLetterOrDigit(trimmed[nameEnd]) || trimmed[nameEnd] == '_'))
                            nameEnd++;

                        if (nameEnd > nameStart)
                        {
                            string name = trimmed.Substring(nameStart, nameEnd - nameStart);
                            bindings.TextureBindings[name] = binding;
                        }
                    }
                    else if (trimmed.Contains("uniform MaterialParams"))
                    {
                        bindings.UniformBlockBinding = binding;
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[VulkanRasterManager] Error parsing shader bindings from {fragPath}: {ex.Message}");
            }

            try
            {
                DateTime writeUtc = File.GetLastWriteTimeUtc(resolvedFragPath);
                lock (s_shaderBindingsCache)
                    s_shaderBindingsCache[resolvedFragPath] = (writeUtc, bindings);
            }
            catch { /* ignore cache write failures */ }

            return bindings;
        }

        /// <summary>
        /// Returns (or creates) a dedicated Vulkan pipeline for the given custom SPV path + UserMaterial.
        /// Each unique shader gets its own pipeline so multiple custom materials can coexist in the same frame.
        /// </summary>
        private unsafe CustomResolvePipelineData GetOrCreateCustomResolvePipeline(string spvPath, UserMaterial userMat)
        {
            if (_customResolvePipelines.TryGetValue(spvPath, out var existing))
                return existing;

            var data = new CustomResolvePipelineData();

            // 1. Determine bindings from the shader
            string fragSourcePath = ResourceManager.GetPath(spvPath.Replace(".frag.spv", ".frag"));
            if (!File.Exists(fragSourcePath))
                fragSourcePath = spvPath.Replace(".frag.spv", ".frag");
            var shaderBindings = ParseShaderBindings(fragSourcePath, userMat);
            int numBindings = shaderBindings.TextureBindings.Count + (shaderBindings.UniformBlockBinding.HasValue ? 1 : 0);

            // 2. Descriptor Set Layout (Set 3: custom)
            if (numBindings > 0)
            {
                var bindings = stackalloc DescriptorSetLayoutBinding[numBindings];
                int bIdx = 0;
                foreach (var kvp in shaderBindings.TextureBindings)
                {
                    bindings[bIdx++] = new DescriptorSetLayoutBinding
                    {
                        Binding = kvp.Value,
                        DescriptorType = DescriptorType.CombinedImageSampler,
                        DescriptorCount = 1,
                        StageFlags = ShaderStageFlags.FragmentBit
                    };
                }
                if (shaderBindings.UniformBlockBinding.HasValue)
                {
                    bindings[bIdx++] = new DescriptorSetLayoutBinding
                    {
                        Binding = shaderBindings.UniformBlockBinding.Value,
                        DescriptorType = DescriptorType.UniformBuffer,
                        DescriptorCount = 1,
                        StageFlags = ShaderStageFlags.FragmentBit
                    };
                }

                var layoutInfo = new DescriptorSetLayoutCreateInfo
                {
                    SType = StructureType.DescriptorSetLayoutCreateInfo,
                    BindingCount = (uint)numBindings,
                    PBindings = bindings
                };
                
                Result res = _vk.CreateDescriptorSetLayout(_device, &layoutInfo, null, out data.DescriptorSetLayout);
                if (res != Result.Success)
                    throw new Exception($"[VulkanRasterManager] Failed to create custom descriptor set layout: {res}");

                var dsLayouts = stackalloc DescriptorSetLayout[2] { data.DescriptorSetLayout, data.DescriptorSetLayout };
                var allocInfo = new DescriptorSetAllocateInfo
                {
                    SType = StructureType.DescriptorSetAllocateInfo,
                    DescriptorPool = _descriptorPool,
                    DescriptorSetCount = 2,
                    PSetLayouts = dsLayouts
                };
                fixed (DescriptorSet* pSets = data.DescriptorSets)
                {
                    res = _vk.AllocateDescriptorSets(_device, &allocInfo, pSets);
                    if (res != Result.Success)
                        throw new Exception($"[VulkanRasterManager] Failed to allocate custom descriptor sets: {res}");
                }

                bool hasUniforms = shaderBindings.UniformBlockBinding.HasValue;
                data.HasUniforms = hasUniforms;
                if (hasUniforms)
                {
                    for (int i = 0; i < 2; i++)
                    {
                        data.UniformBuffers[i] = CreateBuffer(1024, BufferUsageFlags.UniformBufferBit, MemoryPropertyFlags.DeviceLocalBit | MemoryPropertyFlags.HostVisibleBit);
                    }
                }
            }
            else
            {
                data.HasUniforms = false;
            }

            // 3. Pipeline Layout
            var pushRange = new PushConstantRange { StageFlags = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, Offset = 0, Size = (uint)sizeof(ResolvePushConstants) };
            int numLayouts = (numBindings > 0) ? 4 : 3;
            var layouts = stackalloc DescriptorSetLayout[4];
            layouts[0] = _resolveDescriptorSetLayout;
            layouts[1] = _rt.TextureDescriptorSetLayout;
            layouts[2] = _visBufferDescriptorSetLayout;
            if (numLayouts == 4) layouts[3] = data.DescriptorSetLayout;

            var pipelineLayoutInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = (uint)numLayouts, PSetLayouts = layouts, PushConstantRangeCount = 1, PPushConstantRanges = &pushRange };
            
            Result layoutRes = _vk.CreatePipelineLayout(_device, &pipelineLayoutInfo, null, out data.PipelineLayout);
            if (layoutRes != Result.Success)
                throw new Exception($"[VulkanRasterManager] Failed to create custom pipeline layout: {layoutRes}");

            // 4. Pipeline from custom SPV
            var vertCode = VulkanShaderCompiler.LoadShaderBytes("fullscreen.vert.spv");
            var fragCode = File.ReadAllBytes(spvPath);
            var vertModule = CreateShaderModule(vertCode);
            var fragModule = CreateShaderModule(fragCode);

            var entryPoint = SilkMarshal.StringToPtr("main");
            try
            {
                var shaderStages = new PipelineShaderStageCreateInfo[2];
                shaderStages[0] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.VertexBit, Module = vertModule, PName = (byte*)entryPoint };
                shaderStages[1] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.FragmentBit, Module = fragModule, PName = (byte*)entryPoint };

                var vertexInputInfo = new PipelineVertexInputStateCreateInfo { SType = StructureType.PipelineVertexInputStateCreateInfo };
                var inputAssembly = new PipelineInputAssemblyStateCreateInfo { SType = StructureType.PipelineInputAssemblyStateCreateInfo, Topology = PrimitiveTopology.TriangleList };
                var viewportState = new PipelineViewportStateCreateInfo { SType = StructureType.PipelineViewportStateCreateInfo, ViewportCount = 1, ScissorCount = 1 };
                var rasterizer = new PipelineRasterizationStateCreateInfo { SType = StructureType.PipelineRasterizationStateCreateInfo, PolygonMode = PolygonMode.Fill, LineWidth = 1.0f, CullMode = CullModeFlags.None };
                var multisampling = new PipelineMultisampleStateCreateInfo { SType = StructureType.PipelineMultisampleStateCreateInfo, RasterizationSamples = SampleCountFlags.Count1Bit };
                var depthStencil = new PipelineDepthStencilStateCreateInfo { SType = StructureType.PipelineDepthStencilStateCreateInfo, DepthTestEnable = false, DepthWriteEnable = false };
                var colorFormatsArr = new Format[5] { Format.R16G16B16A16Sfloat, Format.R16G16B16A16Sfloat, Format.R16G16B16A16Sfloat, Format.R16G16B16A16Sfloat, Format.R32Sfloat };
                var colorBlendAttachmentsArr = new PipelineColorBlendAttachmentState[5];
                for (int i = 0; i < 5; i++)
                    colorBlendAttachmentsArr[i] = new PipelineColorBlendAttachmentState { ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit, BlendEnable = false };
                var dynamicStatesArr = new DynamicState[2] { DynamicState.Viewport, DynamicState.Scissor };

                fixed (PipelineShaderStageCreateInfo* pStages = shaderStages)
                fixed (PipelineColorBlendAttachmentState* pAttachments = colorBlendAttachmentsArr)
                fixed (Format* pFormats = colorFormatsArr)
                fixed (DynamicState* pDynamicStates = dynamicStatesArr)
                {
                    var colorBlending = new PipelineColorBlendStateCreateInfo { SType = StructureType.PipelineColorBlendStateCreateInfo, AttachmentCount = 5, PAttachments = pAttachments };
                    var dynamicStateInfo = new PipelineDynamicStateCreateInfo { SType = StructureType.PipelineDynamicStateCreateInfo, DynamicStateCount = 2, PDynamicStates = pDynamicStates };
                    var pipelineInfo = new GraphicsPipelineCreateInfo
                    {
                        SType = StructureType.GraphicsPipelineCreateInfo, StageCount = 2, PStages = pStages,
                        PVertexInputState = &vertexInputInfo, PInputAssemblyState = &inputAssembly,
                        PViewportState = &viewportState, PRasterizationState = &rasterizer,
                        PMultisampleState = &multisampling, PDepthStencilState = &depthStencil,
                        PColorBlendState = &colorBlending, PDynamicState = &dynamicStateInfo,
                        Layout = data.PipelineLayout, RenderPass = default, Subpass = 0, BasePipelineHandle = default, BasePipelineIndex = -1
                    };
                    var pipelineRenderingInfo = new PipelineRenderingCreateInfo { SType = StructureType.PipelineRenderingCreateInfo, ColorAttachmentCount = 5, PColorAttachmentFormats = pFormats, DepthAttachmentFormat = Format.D32Sfloat };
                    pipelineInfo.PNext = &pipelineRenderingInfo;

                    data.HalPipeline = CreateGraphicsPipeline(
                        vertCode, fragCode,
                        numLayouts == 4
                            ? new[] { _resolveDescriptorSetLayout, _rt.TextureDescriptorSetLayout, _visBufferDescriptorSetLayout, data.DescriptorSetLayout }
                            : new[] { _resolveDescriptorSetLayout, _rt.TextureDescriptorSetLayout, _visBufferDescriptorSetLayout },
                        5, false, false,
                        new[] { new Vivid3D.Graphics.PushConstantRangeDesc { Stages = Vivid3D.Graphics.ShaderStage.Vertex | Vivid3D.Graphics.ShaderStage.Fragment, Offset = 0, Size = (uint)sizeof(ResolvePushConstants) } },
                        additiveBlend: false,
                        cull: Vivid3D.Graphics.CullMode.None,
                        colorFormats: new[]
                        {
                            Vivid3D.Graphics.GPUFormat.R16G16B16A16Sfloat, Vivid3D.Graphics.GPUFormat.R16G16B16A16Sfloat,
                            Vivid3D.Graphics.GPUFormat.R16G16B16A16Sfloat, Vivid3D.Graphics.GPUFormat.R16G16B16A16Sfloat,
                            Vivid3D.Graphics.GPUFormat.R32Sfloat
                        });
                    data.Pipeline = ((PipelineStateVK)data.HalPipeline).VkPipeline;
                }
            }
            finally
            {
                SilkMarshal.FreeString(entryPoint);
            }

            _vk.DestroyShaderModule(_device, vertModule, null);
            _vk.DestroyShaderModule(_device, fragModule, null);

            _customResolvePipelines[spvPath] = data;
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[VulkanRasterManager] Created custom resolve pipeline for: {System.IO.Path.GetFileName(spvPath)}");
            return data;
        }

        private readonly List<int> _transparentUserEntities = new(64);

        [StructLayout(LayoutKind.Sequential)]
        private struct UserMatForwardAlphaPush
        {
            public Matrix4 Model;
            public Matrix4 View;
            public Matrix4 Proj;
            public Vector4 CamPosPad;
        }

        private void GatherTransparentUserEntities(
            ECSRegistry registry,
            IReadOnlyList<int>? visibleEntities)
        {
            _transparentUserEntities.Clear();
            if (visibleEntities == null)
                return;

            for (int i = 0; i < visibleEntities.Count; i++)
            {
                int entity = visibleEntities[i];
                if ((uint)entity >= (uint)registry.EntityCount
                    || !registry.EntityActive[entity]
                    || (registry.ComponentMask[entity] & ECSRegistry.MaskRenderable) == 0)
                    continue;

                ref var renderable = ref registry.Renderables[entity];
                if (IsRasterVisibleKind(renderable.RenderKind)
                    && IsTransparentUserMaterial(renderable))
                {
                    _transparentUserEntities.Add(entity);
                    if (renderable.Material is UserMaterial um)
                        QueueUserMaterialForwardAlphaPipelineBuild(um);
                }
            }
        }

        private unsafe void RenderTransparentUserMaterials(
            CommandBuffer cmd,
            ECSRegistry registry,
            Matrix4 view,
            Matrix4 vulkanProj)
        {
            if (_transparentUserEntities.Count == 0 && _transparentPbrEntities.Count == 0)
                return;

            _forwardAlphaDrawCounts.Clear();
            if (ForwardMsaaReady)
            {
                RenderTransparentUserMaterialsMsaa(cmd, registry, view, vulkanProj);
                return;
            }

            TransitionTrackedLayout(
                cmd,
                _rt.MainDepthImage,
                Format.D32Sfloat,
                ref _mainDepthLayout,
                ImageLayout.DepthStencilAttachmentOptimal,
                ImageAspectFlags.DepthBit);

            var colorAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = _rt.RenderColorView,
                ImageLayout = ImageLayout.General,
                LoadOp = AttachmentLoadOp.Load,
                StoreOp = AttachmentStoreOp.Store
            };
            var depthAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = HalImageView(GBuffer.DepthView),
                ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
                LoadOp = AttachmentLoadOp.Load,
                StoreOp = AttachmentStoreOp.Store
            };
            var renderingInfo = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight)),
                LayerCount = 1,
                ColorAttachmentCount = 1,
                PColorAttachments = &colorAttachment,
                PDepthAttachment = &depthAttachment
            };

            BeginHalRendering(cmd, &renderingInfo);
            var viewport = new Viewport(0, _rt.RenderHeight, _rt.RenderWidth, -_rt.RenderHeight, 0, 1);
            SetViewport(cmd, in viewport);
            var scissor = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight));
            SetScissor(cmd, in scissor);
            SetGraphicsDepthCullState(cmd, true, false, CullModeFlags.None);

            Vector3 camPos = view.Inverted().ExtractTranslation();

            for (int i = 0; i < _transparentUserEntities.Count; i++)
            {
                int entity = _transparentUserEntities[i];
                ref var renderable = ref registry.Renderables[entity];
                if (renderable.Material is not UserMaterial userMat || renderable.Mesh == null)
                    continue;

                var spvPath = ResolveUserMaterialSpvPath(userMat.VulkanForwardAlphaSpvPath);
                if (string.IsNullOrEmpty(spvPath) || !File.Exists(spvPath))
                    continue;

                string pipelineKey = MakeForwardAlphaPipelineKey(spvPath, userMat.CullBackface);
                if (!_customForwardAlphaPipelines.TryGetValue(pipelineKey, out var matPipeline))
                {
                    try { matPipeline = GetOrCreateCustomForwardAlphaPipeline(spvPath, userMat, userMat.CullBackface); }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[VulkanRasterManager] Forward alpha pipeline failed for {spvPath}: {ex.Message}");
                        continue;
                    }
                }

                _forwardAlphaDrawCounts.TryGetValue(matPipeline, out int drawIdx);
                _forwardAlphaDrawCounts[matPipeline] = drawIdx + 1;
                var (matDS, matUniformBuf) = GetDrawSet(matPipeline, _frameIndex, drawIdx);
                UpdateCustomDescriptorSetsForMaterial(_frameIndex, userMat, spvPath, matDS, matUniformBuf);

                Hal(cmd).BindPipeline(matPipeline.HalPipeline);
                if (matPipeline.DescriptorSetLayout.Handle != 0)
                {
                    DescriptorSet* dsArr = stackalloc DescriptorSet[1] { matDS };
                    BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, matPipeline.HalPipeline, 0, 1, dsArr);
                }

                var push = new UserMatForwardAlphaPush
                {
                    Model = registry.Transforms[entity].WorldMatrix,
                    View = view,
                    Proj = vulkanProj,
                    CamPosPad = new Vector4(camPos, 0f)
                };
                Hal(cmd).PushConstants(
                    matPipeline.HalPipeline,
                    Vivid3D.Graphics.ShaderStage.Vertex | Vivid3D.Graphics.ShaderStage.Fragment,
                    0,
                    (uint)sizeof(UserMatForwardAlphaPush),
                    &push);

                var meshResource = _rt.GetOrImportMesh(renderable.Mesh);
                Hal(cmd).BindVertexBuffer(0, HalBuffer(meshResource.VertexBuffer, Vivid3D.Graphics.GPUBufferUsage.Vertex), 0);
                Hal(cmd).BindIndexBuffer(HalBuffer(meshResource.IndexBuffer, Vivid3D.Graphics.GPUBufferUsage.Index), 0, Vivid3D.Graphics.IndexType.UInt32);
                Hal(cmd).DrawIndexed(meshResource.IndexCount, 1, 0, 0, 0);
            }

            DrawTransparentPbrMaterials(cmd, registry, view, vulkanProj, 1);

            Hal(cmd).EndRendering();

            TransitionTrackedLayout(
                cmd,
                _rt.MainDepthImage,
                Format.D32Sfloat,
                ref _mainDepthLayout,
                ImageLayout.ShaderReadOnlyOptimal,
                ImageAspectFlags.DepthBit);
        }

        private void RenderTransparentUserMaterialsMsaa(
            CommandBuffer cmd,
            ECSRegistry registry,
            Matrix4 view,
            Matrix4 vulkanProj)
        {
            BeginForwardMsaaColorDepth(cmd, depthWrite: false);
            SetGraphicsDepthCullState(cmd, true, false, CullModeFlags.None);
            Vector3 camPos = view.Inverted().ExtractTranslation();
            int samples = ForwardMsaaSampleCount;

            for (int i = 0; i < _transparentUserEntities.Count; i++)
            {
                int entity = _transparentUserEntities[i];
                ref var renderable = ref registry.Renderables[entity];
                if (renderable.Material is not UserMaterial userMat || renderable.Mesh == null)
                    continue;

                var spvPath = ResolveUserMaterialSpvPath(userMat.VulkanForwardAlphaSpvPath);
                if (string.IsNullOrEmpty(spvPath) || !File.Exists(spvPath))
                    continue;

                string pipelineKey = MakeForwardAlphaPipelineKey(spvPath, userMat.CullBackface, samples);
                if (!_customForwardAlphaPipelines.TryGetValue(pipelineKey, out var matPipeline))
                {
                    try { matPipeline = GetOrCreateCustomForwardAlphaPipeline(spvPath, userMat, userMat.CullBackface, samples); }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[VulkanRasterManager] Forward alpha MSAA pipeline failed for {spvPath}: {ex.Message}");
                        continue;
                    }
                }

                _forwardAlphaDrawCounts.TryGetValue(matPipeline, out int drawIdx);
                _forwardAlphaDrawCounts[matPipeline] = drawIdx + 1;
                var (matDS, matUniformBuf) = GetDrawSet(matPipeline, _frameIndex, drawIdx);
                UpdateCustomDescriptorSetsForMaterial(_frameIndex, userMat, spvPath, matDS, matUniformBuf);

                Hal(cmd).BindPipeline(matPipeline.HalPipeline);
                if (matPipeline.DescriptorSetLayout.Handle != 0)
                {
                    DescriptorSet* dsArr = stackalloc DescriptorSet[1] { matDS };
                    BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, matPipeline.HalPipeline, 0, 1, dsArr);
                }

                var push = new UserMatForwardAlphaPush
                {
                    Model = registry.Transforms[entity].WorldMatrix,
                    View = view,
                    Proj = vulkanProj,
                    CamPosPad = new Vector4(camPos, 0f)
                };
                Hal(cmd).PushConstants(
                    matPipeline.HalPipeline,
                    Vivid3D.Graphics.ShaderStage.Vertex | Vivid3D.Graphics.ShaderStage.Fragment,
                    0,
                    (uint)sizeof(UserMatForwardAlphaPush),
                    &push);

                var meshResource = _rt.GetOrImportMesh(renderable.Mesh);
                Hal(cmd).BindVertexBuffer(0, HalBuffer(meshResource.VertexBuffer, Vivid3D.Graphics.GPUBufferUsage.Vertex), 0);
                Hal(cmd).BindIndexBuffer(HalBuffer(meshResource.IndexBuffer, Vivid3D.Graphics.GPUBufferUsage.Index), 0, Vivid3D.Graphics.IndexType.UInt32);
                Hal(cmd).DrawIndexed(meshResource.IndexCount, 1, 0, 0, 0);
            }

            DrawTransparentPbrMaterials(cmd, registry, view, vulkanProj, samples);

            EndForwardMsaaAndComposite(cmd);
        }

        private void QueueUserMaterialForwardAlphaPipelineBuild(UserMaterial userMat)
        {
            string spvPath = ResolveUserMaterialSpvPath(userMat.VulkanForwardAlphaSpvPath);
            if (string.IsNullOrEmpty(spvPath) || !spvPath.EndsWith(".spv", StringComparison.OrdinalIgnoreCase) || !File.Exists(spvPath))
                return;
            string pipelineKey = MakeForwardAlphaPipelineKey(spvPath, userMat.CullBackface);
            if (_customForwardAlphaPipelines.ContainsKey(pipelineKey))
                return;

            try
            {
                GetOrCreateCustomForwardAlphaPipeline(spvPath, userMat, userMat.CullBackface);
                GameRenderer.InvalidateAllCaches();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[VulkanRasterManager] Failed to build forward alpha pipeline for {spvPath}: {ex.Message}");
            }
        }

        private unsafe CustomResolvePipelineData GetOrCreateCustomForwardAlphaPipeline(string spvPath, UserMaterial userMat, bool cullBackface, int sampleCount = 1, bool opaqueColor = false)
        {
            string pipelineKey = MakeForwardAlphaPipelineKey(spvPath, cullBackface, sampleCount, opaqueColor);
            if (_customForwardAlphaPipelines.TryGetValue(pipelineKey, out var existing))
                return existing;

            var data = new CustomResolvePipelineData();
            string fragSourcePath = ResourceManager.GetPath(spvPath.Replace(".frag.spv", ".frag"));
            if (!File.Exists(fragSourcePath))
                fragSourcePath = spvPath.Replace(".frag.spv", ".frag");
            var shaderBindings = ParseShaderBindings(fragSourcePath, userMat);
            int numBindings = shaderBindings.TextureBindings.Count + (shaderBindings.UniformBlockBinding.HasValue ? 1 : 0);

            if (numBindings > 0)
            {
                var bindings = stackalloc DescriptorSetLayoutBinding[numBindings];
                int bIdx = 0;
                foreach (var kvp in shaderBindings.TextureBindings)
                {
                    bindings[bIdx++] = new DescriptorSetLayoutBinding
                    {
                        Binding = kvp.Value,
                        DescriptorType = DescriptorType.CombinedImageSampler,
                        DescriptorCount = 1,
                        StageFlags = ShaderStageFlags.FragmentBit
                    };
                }
                if (shaderBindings.UniformBlockBinding.HasValue)
                {
                    bindings[bIdx++] = new DescriptorSetLayoutBinding
                    {
                        Binding = shaderBindings.UniformBlockBinding.Value,
                        DescriptorType = DescriptorType.UniformBuffer,
                        DescriptorCount = 1,
                        StageFlags = ShaderStageFlags.FragmentBit
                    };
                }

                var layoutInfo = new DescriptorSetLayoutCreateInfo
                {
                    SType = StructureType.DescriptorSetLayoutCreateInfo,
                    BindingCount = (uint)numBindings,
                    PBindings = bindings
                };
                if (_vk.CreateDescriptorSetLayout(_device, &layoutInfo, null, out data.DescriptorSetLayout) != Result.Success)
                    throw new InvalidOperationException("Failed to create forward alpha descriptor layout.");

                var dsLayouts = stackalloc DescriptorSetLayout[2] { data.DescriptorSetLayout, data.DescriptorSetLayout };
                var allocInfo = new DescriptorSetAllocateInfo
                {
                    SType = StructureType.DescriptorSetAllocateInfo,
                    DescriptorPool = _descriptorPool,
                    DescriptorSetCount = 2,
                    PSetLayouts = dsLayouts
                };
                fixed (DescriptorSet* pSets = data.DescriptorSets)
                {
                    if (_vk.AllocateDescriptorSets(_device, &allocInfo, pSets) != Result.Success)
                        throw new InvalidOperationException("Failed to allocate forward alpha descriptor sets.");
                }

                data.HasUniforms = shaderBindings.UniformBlockBinding.HasValue;
                if (data.HasUniforms)
                {
                    for (int i = 0; i < 2; i++)
                        data.UniformBuffers[i] = CreateBuffer(1024, BufferUsageFlags.UniformBufferBit, MemoryPropertyFlags.DeviceLocalBit | MemoryPropertyFlags.HostVisibleBit);
                }
            }

            var pushRange = new PushConstantRange
            {
                StageFlags = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
                Offset = 0,
                Size = (uint)sizeof(UserMatForwardAlphaPush)
            };
            int numLayouts = numBindings > 0 ? 1 : 0;
            var layouts = stackalloc DescriptorSetLayout[1];
            if (numLayouts == 1)
                layouts[0] = data.DescriptorSetLayout;

            var pipelineLayoutInfo = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = (uint)numLayouts,
                PSetLayouts = numLayouts > 0 ? layouts : null,
                PushConstantRangeCount = 1,
                PPushConstantRanges = &pushRange
            };
            if (_vk.CreatePipelineLayout(_device, &pipelineLayoutInfo, null, out data.PipelineLayout) != Result.Success)
                throw new InvalidOperationException("Failed to create forward alpha pipeline layout.");

            string vertSpvPath = spvPath.Replace(".frag.spv", ".vert.spv", StringComparison.OrdinalIgnoreCase);
            if (!File.Exists(vertSpvPath))
            {
                string alt = ResourceManager.GetPath(vertSpvPath);
                if (File.Exists(alt))
                    vertSpvPath = alt;
            }
            if (!File.Exists(vertSpvPath))
                throw new FileNotFoundException($"Forward alpha vertex SPV missing: {vertSpvPath}");

            var vertCode = File.ReadAllBytes(vertSpvPath);
            var fragCode = File.ReadAllBytes(spvPath);
            var vertexLayout = new Vivid3D.Graphics.VertexLayout
            {
                Bindings =
                [
                    new Vivid3D.Graphics.VertexBindingDesc
                    {
                        Binding = 0,
                        Stride = (uint)sizeof(RTVertex),
                        PerInstance = false
                    }
                ],
                Attributes =
                [
                    new Vivid3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 0, Format = Vivid3D.Graphics.GPUFormat.R32G32B32Sfloat, Offset = 0 },
                    new Vivid3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 1, Format = Vivid3D.Graphics.GPUFormat.A2B10G10R10UnormPack32, Offset = 12 },
                    new Vivid3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 2, Format = Vivid3D.Graphics.GPUFormat.R32G32Sfloat, Offset = 16 },
                    new Vivid3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 3, Format = Vivid3D.Graphics.GPUFormat.A2B10G10R10UnormPack32, Offset = 24 },
                    new Vivid3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 4, Format = Vivid3D.Graphics.GPUFormat.R8G8B8A8Unorm, Offset = 28 },
                    new Vivid3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 5, Format = Vivid3D.Graphics.GPUFormat.R32G32B32A32Sint, Offset = 32 },
                    new Vivid3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 6, Format = Vivid3D.Graphics.GPUFormat.R32G32B32A32Sfloat, Offset = 48 }
                ]
            };

            data.HalPipeline = CreateGraphicsPipeline(
                vertCode,
                fragCode,
                numLayouts == 1 ? new[] { data.DescriptorSetLayout } : Array.Empty<DescriptorSetLayout>(),
                1,
                depthTest: true,
                depthWrite: false,
                new[]
                {
                    new Vivid3D.Graphics.PushConstantRangeDesc
                    {
                        Stages = Vivid3D.Graphics.ShaderStage.Vertex | Vivid3D.Graphics.ShaderStage.Fragment,
                        Offset = 0,
                        Size = (uint)sizeof(UserMatForwardAlphaPush)
                    }
                },
                writeAlpha: true,
                additiveBlend: false,
                vertexLayout: vertexLayout,
                cull: cullBackface ? Vivid3D.Graphics.CullMode.Back : Vivid3D.Graphics.CullMode.None,
                colorBlends: [opaqueColor ? Vivid3D.Graphics.BlendState.Opaque : Vivid3D.Graphics.BlendState.Alpha],
                colorFormats: [Vivid3D.Graphics.GPUFormat.R16G16B16A16Sfloat],
                depthCompare: Vivid3D.Graphics.CompareOp.LessOrEqual,
                hasDepthAttachment: true,
                dynamicDepthCull: true,
                sampleCount: Math.Max(1, sampleCount));
            data.Pipeline = ((PipelineStateVK)data.HalPipeline).VkPipeline;

            _customForwardAlphaPipelines[pipelineKey] = data;
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[VulkanRasterManager] Created mesh {(opaqueColor ? "refraction" : "forward alpha")} pipeline for: {System.IO.Path.GetFileName(spvPath)}");
            return data;
        }

        private unsafe void RecreateResolvePipeline()
        {
            // Destroy old pipeline & layout
            if (_resolvePipeline.Handle != 0)
            {
                _vk.DestroyPipeline(_device, _resolvePipeline, null);
                _resolvePipeline = default;
            }
            if (_resolvePipelineLayout.Handle != 0)
            {
                _vk.DestroyPipelineLayout(_device, _resolvePipelineLayout, null);
                _resolvePipelineLayout = default;
            }

            // Create Descriptor Set Layout for set = 3 if active
            int numLayouts = 3;
            if (_customResolveActive && _customUserMaterial != null)
            {
                numLayouts = 4;
                
                int numTextures = _customUserMaterial.Textures.Count;
                var props = System.Linq.Enumerable.ToList(System.Linq.Enumerable.Where(_customUserMaterial.GetType().GetProperties(),
                    p => System.Attribute.IsDefined(p, typeof(Vivid3D.Graphs.GraphVariableAttribute)) && p.PropertyType.Name != "Tex2D"));
                
                // Let's also check if we need a uniform buffer for engine or custom uniforms
                var engineUniforms = new List<string>();
                var fragSourcePath = _customResolveShaderPath?.Replace(".frag.spv", ".frag");
                if (fragSourcePath != null && File.Exists(fragSourcePath))
                {
                    var lines = File.ReadAllLines(fragSourcePath);
                    bool inParams = false;
                    foreach (var line in lines)
                    {
                        var trimmed = line.Trim();
                        if (trimmed.Contains("uniform MaterialParams"))
                        {
                            inParams = true;
                            continue;
                        }
                        if (inParams)
                        {
                            if (trimmed.Contains("};"))
                            {
                                break;
                            }
                            if (trimmed.StartsWith("float ") || trimmed.StartsWith("vec2 ") || trimmed.StartsWith("vec3 ") || trimmed.StartsWith("vec4 "))
                            {
                                var parts = trimmed.Split(new[] { ' ', ';' }, StringSplitOptions.RemoveEmptyEntries);
                                if (parts.Length >= 2)
                                {
                                    var uName = parts[parts.Length - 1];
                                    if (uName == "uTime" || uName == "uDeltaTime" || uName == "uObjectPos")
                                    {
                                        engineUniforms.Add(uName);
                                    }
                                }
                            }
                        }
                    }
                }

                bool hasUniforms = (props.Count > 0) || (engineUniforms.Count > 0);
                int numBindings = numTextures + (hasUniforms ? 1 : 0);

                var bindings = stackalloc DescriptorSetLayoutBinding[numBindings];
                int bIdx = 0;
                for (int i = 0; i < numTextures; i++)
                {
                    bindings[bIdx++] = new DescriptorSetLayoutBinding
                    {
                        Binding = (uint)i,
                        DescriptorType = DescriptorType.CombinedImageSampler,
                        DescriptorCount = 1,
                        StageFlags = ShaderStageFlags.FragmentBit
                    };
                }
                if (hasUniforms)
                {
                    bindings[bIdx++] = new DescriptorSetLayoutBinding
                    {
                        Binding = (uint)numTextures,
                        DescriptorType = DescriptorType.UniformBuffer,
                        DescriptorCount = 1,
                        StageFlags = ShaderStageFlags.FragmentBit
                    };
                }

                var customLayoutInfo = new DescriptorSetLayoutCreateInfo
                {
                    SType = StructureType.DescriptorSetLayoutCreateInfo,
                    BindingCount = (uint)numBindings,
                    PBindings = bindings
                };
                _vk.CreateDescriptorSetLayout(_device, &customLayoutInfo, null, out _customDescriptorSetLayout);

                // Allocate Descriptor Sets
                var customLayouts = stackalloc DescriptorSetLayout[2] { _customDescriptorSetLayout, _customDescriptorSetLayout };
                var allocInfo = new DescriptorSetAllocateInfo
                {
                    SType = StructureType.DescriptorSetAllocateInfo,
                    DescriptorPool = _descriptorPool,
                    DescriptorSetCount = 2,
                    PSetLayouts = customLayouts
                };
                fixed (DescriptorSet* sets = _customDescriptorSets)
                {
                    _vk.AllocateDescriptorSets(_device, &allocInfo, sets);
                }

                // Allocate Uniform Buffers
                if (hasUniforms)
                {
                    for (int i = 0; i < 2; i++)
                    {
                        _customUniformBuffers[i] = CreateBuffer(1024, BufferUsageFlags.UniformBufferBit, MemoryPropertyFlags.DeviceLocalBit | MemoryPropertyFlags.HostVisibleBit);
                    }
                }
            }

            // Recreate Pipeline Layout
            var pushRange = new PushConstantRange { StageFlags = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, Offset = 0, Size = (uint)sizeof(ResolvePushConstants) };
            var layouts = stackalloc DescriptorSetLayout[numLayouts];
            layouts[0] = _resolveDescriptorSetLayout;
            layouts[1] = _rt.TextureDescriptorSetLayout; 
            layouts[2] = _visBufferDescriptorSetLayout;
            if (numLayouts == 4)
            {
                layouts[3] = _customDescriptorSetLayout;
            }

            var pipelineLayoutInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = (uint)numLayouts, PSetLayouts = layouts, PushConstantRangeCount = 1, PPushConstantRanges = &pushRange };
            _vk.CreatePipelineLayout(_device, &pipelineLayoutInfo, null, out _resolvePipelineLayout);

            // Recreate Pipeline
            var vertCode = VulkanShaderCompiler.LoadShaderBytes("fullscreen.vert.spv");
            byte[] fragCode;
            if (_customResolveActive && _customResolveShaderPath != null && File.Exists(_customResolveShaderPath))
            {
                fragCode = File.ReadAllBytes(_customResolveShaderPath);
            }
            else
            {
                fragCode = VulkanShaderCompiler.LoadShaderBytes("vis_resolve.frag.spv");
            }

            var vertModule = CreateShaderModule(vertCode);
            var fragModule = CreateShaderModule(fragCode);

            var entryPoint = SilkMarshal.StringToPtr("main");
            try
            {
                var shaderStages = new PipelineShaderStageCreateInfo[2];
                shaderStages[0] = new PipelineShaderStageCreateInfo
                {
                    SType = StructureType.PipelineShaderStageCreateInfo,
                    Stage = ShaderStageFlags.VertexBit,
                    Module = vertModule,
                    PName = (byte*)entryPoint
                };
                shaderStages[1] = new PipelineShaderStageCreateInfo
                {
                    SType = StructureType.PipelineShaderStageCreateInfo,
                    Stage = ShaderStageFlags.FragmentBit,
                    Module = fragModule,
                    PName = (byte*)entryPoint
                };

                var vertexInputInfo = new PipelineVertexInputStateCreateInfo { SType = StructureType.PipelineVertexInputStateCreateInfo };
                var inputAssembly = new PipelineInputAssemblyStateCreateInfo { SType = StructureType.PipelineInputAssemblyStateCreateInfo, Topology = PrimitiveTopology.TriangleList };
                var viewportState = new PipelineViewportStateCreateInfo { SType = StructureType.PipelineViewportStateCreateInfo, ViewportCount = 1, ScissorCount = 1 };
                var rasterizer = new PipelineRasterizationStateCreateInfo { SType = StructureType.PipelineRasterizationStateCreateInfo, PolygonMode = PolygonMode.Fill, LineWidth = 1.0f, CullMode = CullModeFlags.None, FrontFace = FrontFace.CounterClockwise };
                var multisampling = new PipelineMultisampleStateCreateInfo { SType = StructureType.PipelineMultisampleStateCreateInfo, RasterizationSamples = SampleCountFlags.Count1Bit };
                var depthStencil = new PipelineDepthStencilStateCreateInfo { SType = StructureType.PipelineDepthStencilStateCreateInfo, DepthTestEnable = false, DepthWriteEnable = false };

                var colorFormatsArr = new Format[5] { Format.R16G16B16A16Sfloat, Format.R16G16B16A16Sfloat, Format.R16G16B16A16Sfloat, Format.R16G16B16A16Sfloat, Format.R32Sfloat };
                var colorBlendAttachmentsArr = new PipelineColorBlendAttachmentState[5];
                for (int i = 0; i < 5; i++) colorBlendAttachmentsArr[i] = new PipelineColorBlendAttachmentState { ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit, BlendEnable = false };

                var dynamicStatesArr = new DynamicState[2] { DynamicState.Viewport, DynamicState.Scissor };

                fixed (PipelineShaderStageCreateInfo* pStages = shaderStages)
                fixed (PipelineColorBlendAttachmentState* pAttachments = colorBlendAttachmentsArr)
                fixed (Format* pFormats = colorFormatsArr)
                fixed (DynamicState* pDynamicStates = dynamicStatesArr)
                {
                    var colorBlending = new PipelineColorBlendStateCreateInfo { SType = StructureType.PipelineColorBlendStateCreateInfo, AttachmentCount = 5, PAttachments = pAttachments };
                    var dynamicStateInfo = new PipelineDynamicStateCreateInfo { SType = StructureType.PipelineDynamicStateCreateInfo, DynamicStateCount = 2, PDynamicStates = pDynamicStates };

                    var pipelineInfo = new GraphicsPipelineCreateInfo
                    {
                        SType = StructureType.GraphicsPipelineCreateInfo,
                        StageCount = 2,
                        PStages = pStages,
                        PVertexInputState = &vertexInputInfo,
                        PInputAssemblyState = &inputAssembly,
                        PViewportState = &viewportState,
                        PRasterizationState = &rasterizer,
                        PMultisampleState = &multisampling,
                        PDepthStencilState = &depthStencil,
                        PColorBlendState = &colorBlending,
                        PDynamicState = &dynamicStateInfo,
                        Layout = _resolvePipelineLayout,
                        RenderPass = default,
                        Subpass = 0,
                        BasePipelineHandle = default,
                        BasePipelineIndex = -1
                    };

                    var pipelineRenderingInfo = new PipelineRenderingCreateInfo
                    {
                        SType = StructureType.PipelineRenderingCreateInfo,
                        ColorAttachmentCount = 5,
                        PColorAttachmentFormats = pFormats,
                        DepthAttachmentFormat = Format.D32Sfloat
                    };
                    pipelineInfo.PNext = &pipelineRenderingInfo;

                    _halResolvePipeline = CreateGraphicsPipeline(
                        vertCode, fragCode,
                        numLayouts == 4
                            ? new[] { _resolveDescriptorSetLayout, _rt.TextureDescriptorSetLayout, _visBufferDescriptorSetLayout, _customDescriptorSetLayout }
                            : new[] { _resolveDescriptorSetLayout, _rt.TextureDescriptorSetLayout, _visBufferDescriptorSetLayout },
                        5, false, false,
                        new[] { new Vivid3D.Graphics.PushConstantRangeDesc { Stages = Vivid3D.Graphics.ShaderStage.Vertex | Vivid3D.Graphics.ShaderStage.Fragment, Offset = 0, Size = (uint)sizeof(ResolvePushConstants) } },
                        cull: Vivid3D.Graphics.CullMode.None,
                        colorFormats: new[]
                        {
                            Vivid3D.Graphics.GPUFormat.R16G16B16A16Sfloat, Vivid3D.Graphics.GPUFormat.R16G16B16A16Sfloat,
                            Vivid3D.Graphics.GPUFormat.R16G16B16A16Sfloat, Vivid3D.Graphics.GPUFormat.R16G16B16A16Sfloat,
                            Vivid3D.Graphics.GPUFormat.R32Sfloat
                        },
                        dynamicDepthCull: true);
                    _resolvePipeline = ((PipelineStateVK)_halResolvePipeline).VkPipeline;
                }
            }
            finally
            {
                SilkMarshal.FreeString(entryPoint);
            }

            _vk.DestroyShaderModule(_device, vertModule, null);
            _vk.DestroyShaderModule(_device, fragModule, null);
        }

        private unsafe void UpdateCustomDescriptorSets(int frameIdx, UserMaterial userMat)
        {
            UpdateCustomDescriptorSetsForMaterial(frameIdx, userMat, _customResolveShaderPath ?? "");
        }

        private unsafe void UpdateCustomDescriptorSetsForMaterial(int frameIdx, UserMaterial userMat, string customShaderPath)
        {
            // Look up the pipeline data to get the right descriptor set
            if (_customResolvePipelines.TryGetValue(customShaderPath, out var pipelineData))
                UpdateCustomDescriptorSetsForMaterial(frameIdx, userMat, customShaderPath, pipelineData.DescriptorSets[frameIdx]);
            else
                UpdateCustomDescriptorSetsForMaterial(frameIdx, userMat, customShaderPath, _customDescriptorSets[frameIdx]);
        }

        private unsafe void UpdateCustomDescriptorSetsForMaterial(int frameIdx, UserMaterial userMat, string customShaderPath, DescriptorSet targetDs, Vivid3D.Graphics.GPUBuffer? uniformOverride = null)
        {
            if (targetDs.Handle == 0) return;

            var context = _rt.Context;
            var vk = context.Vk;
            var ds = targetDs;

            string fragSourcePath = customShaderPath.Replace(".frag.spv", ".frag");
            fragSourcePath = ResourceManager.GetPath(fragSourcePath);
            if (!File.Exists(fragSourcePath))
                fragSourcePath = customShaderPath.Replace(".frag.spv", ".frag");
            var shaderBindings = ParseShaderBindings(fragSourcePath, userMat);

            int numTextures = shaderBindings.TextureBindings.Count;
            bool hasUniforms = shaderBindings.UniformBlockBinding.HasValue;
            int numBindings = numTextures + (hasUniforms ? 1 : 0);

            if (numBindings == 0) return;

            var writes = stackalloc WriteDescriptorSet[numBindings];
            var imageInfos = stackalloc DescriptorImageInfo[numTextures > 0 ? numTextures : 1];
            var bufferInfo = new DescriptorBufferInfo();

            int writeCount = 0;
            int imgIdx = 0;

            foreach (var kvp in shaderBindings.TextureBindings)
            {
                string textureName = kvp.Key;
                uint binding = kvp.Value;

                Tex2D? tex = null;
                if (textureName == "uRefractionScene")
                {
                    imageInfos[imgIdx] = _refractionGrabView.Handle != 0
                        ? new DescriptorImageInfo
                        {
                            ImageLayout = ImageLayout.General,
                            ImageView = _refractionGrabView,
                            Sampler = _rt.BloomSampler.Handle != 0 ? _rt.BloomSampler : _rt.Sampler
                        }
                        : CreateCustomTextureDescriptor(null);
                }
                else if (textureName == "uRefractionDepth")
                {
                    var depthSampler = _rt.NearestSampler.Handle != 0 ? _rt.NearestSampler : _rt.Sampler;
                    imageInfos[imgIdx] = _refractionDepthGrabView.Handle != 0
                        ? new DescriptorImageInfo
                        {
                            ImageLayout = ImageLayout.General,
                            ImageView = _refractionDepthGrabView,
                            Sampler = depthSampler
                        }
                        : CreateCustomTextureDescriptor(null);
                }
                else if (userMat.Textures.TryGetValue(textureName, out var foundTex))
                {
                    tex = foundTex;
                    imageInfos[imgIdx] = CreateCustomTextureDescriptor(tex);
                }
                else
                {
                    foreach (var tKvp in userMat.Textures)
                    {
                        if (string.Equals(tKvp.Key, textureName, StringComparison.OrdinalIgnoreCase))
                        {
                            tex = tKvp.Value;
                            break;
                        }
                    }
                    imageInfos[imgIdx] = CreateCustomTextureDescriptor(tex);
                }

                writes[writeCount++] = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = ds,
                    DstBinding = binding,
                    DescriptorCount = 1,
                    DescriptorType = DescriptorType.CombinedImageSampler,
                    PImageInfo = &imageInfos[imgIdx]
                };
                imgIdx++;
            }

            if (hasUniforms)
            {
                uint binding = shaderBindings.UniformBlockBinding!.Value;

                var props = System.Linq.Enumerable.ToList(System.Linq.Enumerable.Where(
                    userMat.GetType().GetProperties(),
                    p => System.Attribute.IsDefined(p, typeof(Vivid3D.Graphs.GraphVariableAttribute)) && p.PropertyType.Name != "Tex2D"));

                var engineUniforms = new List<string>();
                if (File.Exists(fragSourcePath))
                {
                    var lines = File.ReadAllLines(fragSourcePath);
                    bool inParams = false;
                    foreach (var line in lines)
                    {
                        var trimmed = line.Trim();
                        if (trimmed.Contains("uniform MaterialParams")) { inParams = true; continue; }
                        if (inParams)
                        {
                            if (trimmed.Contains("};")) break;
                            if (trimmed.StartsWith("float ") || trimmed.StartsWith("vec2 ") || trimmed.StartsWith("vec3 ") || trimmed.StartsWith("vec4 "))
                            {
                                var parts = trimmed.Split(new[] { ' ', ';' }, StringSplitOptions.RemoveEmptyEntries);
                                if (parts.Length >= 2)
                                {
                                    var uName = parts[parts.Length - 1];
                                    if (uName == "uTime" || uName == "uDeltaTime" || uName == "uObjectPos")
                                        engineUniforms.Add(uName);
                                }
                            }
                        }
                    }
                }

                Vivid3D.Graphics.GPUBuffer? uBuf = uniformOverride;
                if (uBuf != null) { }
                else if (_customForwardAlphaPipelines.TryGetValue(MakeForwardAlphaPipelineKey(customShaderPath, userMat.CullBackface), out var forwardPipelineData))
                    uBuf = forwardPipelineData.UniformBuffers[frameIdx];
                else if (_customForwardAlphaPipelines.TryGetValue(MakeForwardAlphaPipelineKey(customShaderPath, userMat.CullBackface, 1, opaque: true), out var refractionPipelineData))
                    uBuf = refractionPipelineData.UniformBuffers[frameIdx];
                else if (_customResolvePipelines.TryGetValue(customShaderPath, out var pipelineData))
                    uBuf = pipelineData.UniformBuffers[frameIdx];
                else
                    uBuf = _customUniformBuffers[frameIdx];

                if (uBuf != null)
                {
                    byte[] bytes = PackUniformsStd140(props, engineUniforms, userMat);
                    fixed (byte* pBytes = bytes)
                    {
                        uBuf.Write(0, pBytes, (ulong)bytes.Length);
                    }

                    bufferInfo = new DescriptorBufferInfo
                    {
                        Buffer = ((GPUBufferVK)uBuf).Inner.Buffer,
                        Offset = 0,
                        Range = (ulong)bytes.Length
                    };

                    writes[writeCount++] = new WriteDescriptorSet
                    {
                        SType = StructureType.WriteDescriptorSet,
                        DstSet = ds,
                        DstBinding = binding,
                        DescriptorCount = 1,
                        DescriptorType = DescriptorType.UniformBuffer,
                        PBufferInfo = &bufferInfo
                    };
                }
            }

            if (writeCount > 0)
            {
                vk.UpdateDescriptorSets(_device, (uint)writeCount, writes, 0, null);
            }
        }

        private DescriptorImageInfo CreateCustomTextureDescriptor(Tex2D? tex)
        {
            if (tex != null)
            {
                int textureIndex = _rt.GetOrImportTexture(tex);
                if (textureIndex >= 0)
                {
                    var resources = _rt.VulkanTextures;
                    if (textureIndex < resources.Count)
                    {
                        var res = resources[textureIndex];
                        if (res.Image.Handle != 0 && res.ImageView.Handle != 0 && res.Width > 0 && res.Height > 0)
                        {
                            return new DescriptorImageInfo
                            {
                                ImageLayout = res.PreferredLayout,
                                ImageView = res.ImageView,
                                Sampler = _rt.Sampler
                            };
                        }
                    }
                }
            }

            return new DescriptorImageInfo
            {
                ImageLayout = ImageLayout.ShaderReadOnlyOptimal,
                ImageView = Sampled2DView(_rt.Dummy2DView, default),
                Sampler = _rt.Sampler
            };
        }


        private byte[] PackUniformsStd140(System.Collections.Generic.List<System.Reflection.PropertyInfo> props, System.Collections.Generic.List<string> engineUniforms, UserMaterial userMat)
        {
            var list = new System.Collections.Generic.List<byte>();

            // 1. Pack engine uniforms first
            foreach (var u in engineUniforms)
            {
                if (u == "uTime")
                {
                    AlignBytes(list, 4);
                    list.AddRange(BitConverter.GetBytes(userMat.Time));
                }
                else if (u == "uDeltaTime")
                {
                    AlignBytes(list, 4);
                    list.AddRange(BitConverter.GetBytes((float)GameManager.DeltaTime));
                }
                else if (u == "uObjectPos")
                {
                    AlignBytes(list, 16);
                    list.AddRange(BitConverter.GetBytes(0.0f));
                    list.AddRange(BitConverter.GetBytes(0.0f));
                    list.AddRange(BitConverter.GetBytes(0.0f));
                }
            }

            // 2. Pack custom properties
            foreach (var prop in props)
            {
                object val = prop.GetValue(userMat) ?? 0.0f;
                var type = prop.PropertyType;
                
                if (type == typeof(float))
                {
                    AlignBytes(list, 4);
                    list.AddRange(BitConverter.GetBytes((float)val));
                }
                else if (type == typeof(int))
                {
                    AlignBytes(list, 4);
                    list.AddRange(BitConverter.GetBytes((int)val));
                }
                else if (type == typeof(Vector2))
                {
                    AlignBytes(list, 8);
                    var vec = (Vector2)val;
                    list.AddRange(BitConverter.GetBytes(vec.X));
                    list.AddRange(BitConverter.GetBytes(vec.Y));
                }
                else if (type == typeof(Vector3))
                {
                    AlignBytes(list, 16);
                    var vec = (Vector3)val;
                    list.AddRange(BitConverter.GetBytes(vec.X));
                    list.AddRange(BitConverter.GetBytes(vec.Y));
                    list.AddRange(BitConverter.GetBytes(vec.Z));
                }
                else if (type == typeof(Vector4))
                {
                    AlignBytes(list, 16);
                    var vec = (Vector4)val;
                    list.AddRange(BitConverter.GetBytes(vec.X));
                    list.AddRange(BitConverter.GetBytes(vec.Y));
                    list.AddRange(BitConverter.GetBytes(vec.Z));
                    list.AddRange(BitConverter.GetBytes(vec.W));
                }
                else if (type == typeof(Matrix4))
                {
                    AlignBytes(list, 16);
                    var mat = (Matrix4)val;
                    for (int r = 0; r < 4; r++)
                    {
                        list.AddRange(BitConverter.GetBytes(mat[r, 0]));
                        list.AddRange(BitConverter.GetBytes(mat[r, 1]));
                        list.AddRange(BitConverter.GetBytes(mat[r, 2]));
                        list.AddRange(BitConverter.GetBytes(mat[r, 3]));
                    }
                }
            }
            
            AlignBytes(list, 16);
            return list.ToArray();
        }

        private void AlignBytes(System.Collections.Generic.List<byte> list, int alignment)
        {
            int rem = list.Count % alignment;
            if (rem != 0)
            {
                int pad = alignment - rem;
                for (int i = 0; i < pad; i++) list.Add(0);
            }
        }
    }
}
