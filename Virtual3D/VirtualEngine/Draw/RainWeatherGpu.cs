using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Virtual3D.Core;
using Virtual3D.Draw.Particles;
using Virtual3D.Vulkan;
using Virtual3D.World;

namespace Virtual3D.Draw
{
    /// <summary>
    /// GPU resources for camera-local rain: top-down ortho height map, basin mask, wave field,
    /// puddle composite, far-field rain layers, haze, and lens flecks.
    /// Height is captured with a 1024² orthographic depth pass (Remember Me / Unity rain),
    /// not OpenCL rays. Puddle wet shading runs at half-res then resolves (Godot SSR style).
    /// </summary>
    public sealed unsafe class RainWeatherGpu : IDisposable
    {
        public const int HeightRes = RainWeatherSettings.HeightMapResolution;
        public const int WaveRes = RainWeatherSettings.WaveMapResolution;
        public const int WetRes = RainWeatherSettings.WetMapResolution;

        public static RainWeatherGpu? Current { get; private set; }

        /// <summary>Restore the active rain GPU after sharing/disposal (export offscreen path).</summary>
        public static void Activate(RainWeatherGpu gpu)
        {
            if (gpu != null)
                Current = gpu;
        }

        private readonly VulkanRTManager _rt;
        private readonly Vk _vk;
        private readonly Device _device;

        private bool _ready;
        private Sampler _sampler;
        private Sampler _depthSampler;

        private Image _heightBits;
        private DeviceMemory _heightBitsMem;
        private ImageView _heightBitsView;

        private Image _topDownDepth;
        private DeviceMemory _topDownDepthMem;
        private ImageView _topDownDepthView;
        private ImageLayout _topDownDepthLayout = ImageLayout.Undefined;

        private Image _height;
        private DeviceMemory _heightMem;
        private ImageView _heightView;
        private ImageLayout _heightLayout = ImageLayout.Undefined;

        private Image _puddle;
        private DeviceMemory _puddleMem;
        private ImageView _puddleView;

        private Image[] _wet = new Image[2];
        private DeviceMemory[] _wetMem = new DeviceMemory[2];
        private ImageView[] _wetView = new ImageView[2];
        private int _wetPing;
        private Vector2 _wetPrevOriginXz;
        private float _wetPrevMapSize = 48f;
        private bool _wetOriginReady;
        private long _wetSimTick;

        private Image[] _wave = new Image[2];
        private DeviceMemory[] _waveMem = new DeviceMemory[2];
        private ImageView[] _waveView = new ImageView[2];
        private int _wavePing;

        // HDR snapshot taken before GPU particles so puddle reflections sample geo, not rain.
        // Fullscreen play records the next visit to a frame slot before that slot's post-process
        // has finished (the copy is in the raster CB; the puddle read is in the PP CB).
        // Two phases per slot: this visit writes one image, the previous visit's puddle still
        // reads the other. Half targets and descriptor sets stay one per slot — they are
        // written only after that slot's PP fence.
        private const int PuddleSlots = 2;
        private const int ReflectPhases = 2;
        private const int ReflectSlots = PuddleSlots * ReflectPhases;
        private readonly Image[] _reflectColor = new Image[ReflectSlots];
        private readonly DeviceMemory[] _reflectColorMem = new DeviceMemory[ReflectSlots];
        private readonly ImageView[] _reflectColorView = new ImageView[ReflectSlots];
        private int _reflectW, _reflectH;
        private bool _reflectReady;
        private readonly bool[] _reflectValid = new bool[ReflectSlots];
        private readonly bool[] _reflectNeedsInit = new bool[ReflectSlots];
        private readonly int[] _reflectPhase = new int[PuddleSlots];
        private readonly int[] _reflectRead = new int[PuddleSlots];

        // Half-res wet RGB+A for puddle (Godot/Diligent-style); full-res resolve composites.
        private readonly Image[] _puddleHalf = new Image[PuddleSlots];
        private readonly DeviceMemory[] _puddleHalfMem = new DeviceMemory[PuddleSlots];
        private readonly ImageView[] _puddleHalfView = new ImageView[PuddleSlots];
        private int _puddleHalfW, _puddleHalfH;
        private bool _puddleHalfReady;
        private readonly bool[] _puddleHalfNeedsInit = new bool[PuddleSlots];
        private readonly bool[] _puddleHalfValid = new bool[PuddleSlots];

        // Dual-buffered MainDepth snapshot for volume haze. Overlapped frames clear the
        // single MainDepth while the previous PP CB still reconstructs world positions.
        private readonly Image[] _volumeDepth = new Image[PuddleSlots];
        private readonly DeviceMemory[] _volumeDepthMem = new DeviceMemory[PuddleSlots];
        private readonly ImageView[] _volumeDepthView = new ImageView[PuddleSlots];
        private readonly bool[] _volumeDepthValid = new bool[PuddleSlots];
        private readonly bool[] _volumeDepthNeedsInit = new bool[PuddleSlots];
        private int _volumeDepthW, _volumeDepthH;
        private bool _volumeDepthReady;

        private bool _waveOriginReady;
        private bool _imagesInitialized;
        private int _puddleWarmFrames;
        private bool _puddleFrameValid;
        private Matrix4 _puddleFrameViewProj;
        private Matrix4 _puddleFrameInvViewProj;
        private Vector3 _puddleFrameCam;

        /// <summary>
        /// Matrices the depth buffer was actually drawn with. Cinematic playback
        /// keeps moving the camera on the main thread while post-process records,
        /// so a live GetViewMatrix() no longer matches the G-buffer and puddles vanish.
        /// </summary>
        public void SetPuddleFrame(Matrix4 viewProj, Matrix4 invViewProj, Vector3 camPos)
        {
            _puddleFrameViewProj = viewProj;
            _puddleFrameInvViewProj = invViewProj;
            _puddleFrameCam = camPos;
            _puddleFrameValid = true;
        }

        // Lens drip clock: advances only when not looking mostly up, so flecks freeze in place.
        private float _lensAnimTime;
        private float _lensLastWallSec = -1f;

        private Pipeline _clearPipe, _splatPipe, _preparePipe, _wetPipe, _wavePipe, _puddlePipe, _puddleResolvePipe, _lensPipe, _volumePipe;
        private PipelineLayout _clearLayout, _splatLayout, _prepareLayout, _wetLayout, _waveLayout, _puddleLayout, _puddleResolveLayout, _lensLayout, _volumeLayout;
        private DescriptorSetLayout _clearSetLayout, _splatSetLayout, _prepareSetLayout, _wetSetLayout, _waveSetLayout, _puddleSetLayout, _puddleResolveSetLayout, _lensSetLayout, _volumeSetLayout;
        private DescriptorSet _clearSet, _splatSet, _prepareSet, _wetSet, _waveSet;
        // Dual-buffered like puddle sets — a single shared set was updated while the previous
        // overlapped PP frame still sampled it (haze/lens flickers during cinematics).
        private readonly DescriptorSet[] _lensSet = new DescriptorSet[PuddleSlots];
        private readonly DescriptorSet[] _volumeSet = new DescriptorSet[PuddleSlots];
        private readonly DescriptorSet[] _puddleSet = new DescriptorSet[PuddleSlots];
        private readonly DescriptorSet[] _puddleResolveSet = new DescriptorSet[PuddleSlots];
        private DescriptorPool _pool;

        public Image HeightImage => _height;
        public ImageView HeightView => _heightView;
        public ImageLayout HeightLayout
        {
            get => _heightLayout;
            set => _heightLayout = value;
        }
        public Sampler HeightSampler => _depthSampler;
        public ImageView PuddleView => _puddleView;
        public Image TopDownDepthImage => _topDownDepth;
        public ImageView TopDownDepthView => _topDownDepthView;
        public ImageLayout TopDownDepthLayout
        {
            get => _topDownDepthLayout;
            set => _topDownDepthLayout = value;
        }
        public ImageView WaveView => _waveView[_wavePing];
        public bool Ready => _ready;

        public Vector2 MapOriginXz { get; private set; }
        public float MapWorldSize { get; private set; } = 48f;
        public Vector2 WetOriginXz { get; private set; }
        public float WetWorldSize { get; private set; } = RainWeatherSettings.WetMapWorldSize;
        public Vector3 BoxCenter { get; private set; }
        public Vector3 BoxHalfExtents { get; private set; } = new Vector3(16f, 9f, 16f);
        public float CaptureYTop { get; private set; }

        // Double so a large track coordinate can snap the rain map without float jitter
        // tearing puddle ripples (float ulp at long range is bigger than a texel).
        private double _originX;
        private double _originZ;
        private double _wavePrevOriginX;
        private double _wavePrevOriginZ;
        private bool _originInitialized;
        /// <summary>True when <see cref="UpdateBox"/> snapped the rain map origin this call.</summary>
        public bool OriginSnappedThisUpdate { get; private set; }

        public RainWeatherGpu(VulkanRTManager rt)
        {
            _rt = rt;
            _vk = rt.Context.Vk;
            _device = rt.Context.Device;
            Current = this;
        }

        public void Ensure()
        {
            if (_ready)
                return;
            try
            {
                CreateSampler(Filter.Linear, out _sampler);
                CreateSampler(Filter.Nearest, out _depthSampler);
                CreateImage(HeightRes, HeightRes, Format.R32Uint,
                    ImageUsageFlags.StorageBit | ImageUsageFlags.TransferDstBit,
                    out _heightBits, out _heightBitsMem, out _heightBitsView);
                CreateDepthImage(HeightRes, HeightRes,
                    out _topDownDepth, out _topDownDepthMem, out _topDownDepthView);
                _topDownDepthLayout = ImageLayout.Undefined;
                CreateImage(HeightRes, HeightRes, Format.R16G16B16A16Sfloat,
                    ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit | ImageUsageFlags.ColorAttachmentBit,
                    out _height, out _heightMem, out _heightView);
                _heightLayout = ImageLayout.Undefined;
                CreateImage(HeightRes, HeightRes, Format.R16Sfloat,
                    ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit,
                    out _puddle, out _puddleMem, out _puddleView);
                for (int i = 0; i < 2; i++)
                {
                    CreateImage(WetRes, WetRes, Format.R16G16Sfloat,
                        ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit,
                        out _wet[i], out _wetMem[i], out _wetView[i]);
                }
                for (int i = 0; i < 2; i++)
                {
                    CreateImage(WaveRes, WaveRes, Format.R16G16Sfloat,
                        ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit,
                        out _wave[i], out _waveMem[i], out _waveView[i]);
                }

                CreatePool();
                CreateClearPipe();
                CreateSplatPipe();
                CreatePreparePipe();
                CreateWetPipe();
                CreateWavePipe();
                CreatePuddlePipe();
                CreatePuddleResolvePipe();
                CreateLensPipe();
                CreateVolumePipe();
                RainSplashFlipbook.Get().EnsureGpuUpload();
                _ready = true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[RainWeather] GPU init failed: {ex.Message}");
                _ready = false;
            }
        }

        public void UpdateBox(Vector3 cameraPos) => UpdateBox(cameraPos, Vector3.Zero);

        public void UpdateBox(Vector3 cameraPos, Vector3 cameraForward)
        {
            _ = cameraForward;
            OriginSnappedThisUpdate = false;
            // Keep a tall column at every pitch so looking up isn't a slab above the near plane.
            // The top-down height capture uses its own vertical range (ground to roofs), not this box.
            double radius = Math.Max(176.0, RainWeatherSettings.PuddleRadius);
            double height = Math.Max(160.0, RainWeatherSettings.RainBoxHeight);
            BoxHalfExtents = new Vector3((float)radius, (float)(height * 0.5), (float)radius);
            // Camera sits inside the volume (slightly below center) so looking up
            // looks through rain, not at a slab floating above the near plane.
            BoxCenter = new Vector3(cameraPos.X, cameraPos.Y + 12f, cameraPos.Z);
            MapWorldSize = (float)(radius * 2.15);
            double desiredX = cameraPos.X;
            double desiredZ = cameraPos.Z;
            double texel = MapWorldSize / Math.Max(1, HeightRes);
            double snap = Math.Max(texel * 8.0, 0.12);
            double dx = desiredX - _originX;
            double dz = desiredZ - _originZ;
            // Soft follow: snap the rain map with the camera.
            // Do NOT wipe wet history here — large editor orbits were resetting wetness every
            // few seconds and leaving dark rectangular basins in the live Scene View.
            // Export start still calls InvalidateWetHistory() explicitly.
            if (!_originInitialized || dx * dx + dz * dz > snap * snap)
            {
                _originX = Math.Round(desiredX / texel) * texel;
                _originZ = Math.Round(desiredZ / texel) * texel;
                _originInitialized = true;
                OriginSnappedThisUpdate = true;
            }
            MapOriginXz = new Vector2((float)_originX, (float)_originZ);
            // Same world box as the height map so puddle UVs cannot drift and
            // history reprojects on the same snaps (fixes strip flicker).
            WetWorldSize = MapWorldSize;
            WetOriginXz = MapOriginXz;
        }

        /// <summary>Forget wet-map temporal state after a large camera cut.</summary>
        public void InvalidateWetHistory()
        {
            _wetOriginReady = false;
            _wetPrevMapSize = 0f;
            _wetSimTick = 0;
            _waveOriginReady = false;
            _puddleWarmFrames = 0;
        }

        private float ConsumeWetDt(float fadeSec)
        {
            if (GameManager.CineExportInProgress && GameManager.CineExportFrameDelta > 1e-5f)
                return Math.Clamp(GameManager.CineExportFrameDelta, 1e-5f, fadeSec);

            long now = Stopwatch.GetTimestamp();
            float elapsed = _wetSimTick == 0
                ? 1f / 60f
                : (float)((now - _wetSimTick) / (double)Stopwatch.Frequency);
            _wetSimTick = now;
            return Math.Clamp(elapsed, 1e-5f, fadeSec);
        }

        public void RecordHeightAndWaves(
            CommandBuffer cmd,
            Matrix4 invViewProj,
            float captureYTop,
            float orthoNear,
            float orthoFar,
            float dt,
            bool refineHeight = true)
        {
            if (!_ready)
                return;
            CaptureYTop = captureYTop;

            Transition(cmd, _puddle, Format.R16Sfloat, ImageLayout.General);
            Transition(cmd, _wet[0], Format.R16G16Sfloat, ImageLayout.General);
            Transition(cmd, _wet[1], Format.R16G16Sfloat, ImageLayout.General);
            Transition(cmd, _wave[0], Format.R16G16Sfloat, ImageLayout.General);
            Transition(cmd, _wave[1], Format.R16G16Sfloat, ImageLayout.General);

            uint groupsH = (uint)(HeightRes + 15) / 16;
            uint groupsW = (uint)(WaveRes + 15) / 16;

            // Height was just rasterized as world-Y (GPU Rainfall collision texture).
            // Refine normals + puddle mask; do not decode depth.
            if (refineHeight)
            {
                var hInfo = new DescriptorImageInfo { ImageView = _heightView, ImageLayout = ImageLayout.General };
                var pInfo = new DescriptorImageInfo { ImageView = _puddleView, ImageLayout = ImageLayout.General };
                var prepWrites = stackalloc WriteDescriptorSet[2];
                prepWrites[0] = StorageWrite(_prepareSet, 0, &hInfo);
                prepWrites[1] = StorageWrite(_prepareSet, 1, &pInfo);
                _vk.UpdateDescriptorSets(_device, 2, prepWrites, 0, null);
                _vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _preparePipe);
                _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _prepareLayout, 0, 1, in _prepareSet, 0, null);
                var prepPc = new PreparePush
                {
                    OriginSize = new Vector4(MapOriginXz.X, MapOriginXz.Y, MapWorldSize, HeightRes),
                    CamRadius = new Vector4(BoxCenter.X, BoxCenter.Y, BoxCenter.Z, BoxHalfExtents.X),
                    AmountIndoor = new Vector4(
                        RainWeatherSettings.PuddleAmount,
                        RainWeatherSettings.IndoorOcclusion ? 1f : 0f,
                        RainWeatherSettings.Wetness,
                        RainWeatherSettings.LiveIntensity)
                };
                _vk.CmdPushConstants(cmd, _prepareLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(PreparePush), &prepPc);
                _vk.CmdDispatch(cmd, groupsH, groupsH, 1);
                MemoryBarrier(cmd);
            }

            // Temporal wetness: linear 0.8s dry under a roof, 0.8s re-wet after it leaves.
            // Use wall time, not the caller's clamped frame dt — a slow height
            // pass at ~2 fps with dt=0.05 made this look like an 8s fade.
            float fadeSec = RainWeatherSettings.PuddleFadeSeconds > 0.15f
                ? RainWeatherSettings.PuddleFadeSeconds
                : 0.8f;
            float wetDt = ConsumeWetDt(fadeSec);
            int wetSrc = _wetPing;
            int wetDst = 1 - _wetPing;
            var hSamp = new DescriptorImageInfo { Sampler = _depthSampler, ImageView = _heightView, ImageLayout = ImageLayout.General };
            var wetPrev = new DescriptorImageInfo { Sampler = _depthSampler, ImageView = _wetView[wetSrc], ImageLayout = ImageLayout.General };
            var wetNext = new DescriptorImageInfo { ImageView = _wetView[wetDst], ImageLayout = ImageLayout.General };
            var wetWrites = stackalloc WriteDescriptorSet[3];
            wetWrites[0] = SampledWrite(_wetSet, 0, &hSamp);
            wetWrites[1] = SampledWrite(_wetSet, 1, &wetPrev);
            wetWrites[2] = StorageWrite(_wetSet, 2, &wetNext);
            _vk.UpdateDescriptorSets(_device, 3, wetWrites, 0, null);
            _vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _wetPipe);
            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _wetLayout, 0, 1, in _wetSet, 0, null);
            var prevOrigin = _wetOriginReady ? _wetPrevOriginXz : WetOriginXz;
            float prevSize = _wetOriginReady ? _wetPrevMapSize : 0f;
            var wetPc = new WetPush
            {
                OriginSize = new Vector4(WetOriginXz.X, WetOriginXz.Y, WetWorldSize, WetRes),
                PrevOriginDt = new Vector4(prevOrigin.X, prevOrigin.Y, prevSize, wetDt),
                IntensityTau = new Vector4(
                    RainWeatherSettings.LiveIntensity,
                    RainWeatherSettings.Wetness,
                    fadeSec,
                    0.45f),
                HeightOriginSize = new Vector4(
                    MapOriginXz.X,
                    MapOriginXz.Y,
                    MapWorldSize,
                    RainWeatherSettings.IndoorOcclusion ? 1f : 0f)
            };
            _vk.CmdPushConstants(cmd, _wetLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(WetPush), &wetPc);
            uint groupsWet = (uint)(WetRes + 15) / 16;
            _vk.CmdDispatch(cmd, groupsWet, groupsWet, 1);
            BarrierWetSample(cmd, _wet[wetDst]);
            _wetPing = wetDst;
            _wetPrevOriginXz = WetOriginXz;
            _wetPrevMapSize = WetWorldSize;
            _wetOriginReady = true;

            // Wave Verlet
            var pRead = new DescriptorImageInfo { ImageView = _puddleView, ImageLayout = ImageLayout.General };
            var waveWrites = stackalloc WriteDescriptorSet[3];
            float waveDt = Math.Clamp(dt, 0.001f, 0.016f);
            // One Verlet step per frame is stable at WaveRes 256; multi-step was
            // paying 2–3× barriers for ripples you can't resolve past a few meters.
            int steps = 1;
            for (int step = 0; step < steps; step++)
            {
                int src = _wavePing;
                int dst = 1 - _wavePing;
                var wSrc = new DescriptorImageInfo { ImageView = _waveView[src], ImageLayout = ImageLayout.General };
                var wDst = new DescriptorImageInfo { ImageView = _waveView[dst], ImageLayout = ImageLayout.General };
                waveWrites[0] = StorageWrite(_waveSet, 0, &wSrc);
                waveWrites[1] = StorageWrite(_waveSet, 1, &wDst);
                waveWrites[2] = StorageWrite(_waveSet, 2, &pRead);
                _vk.UpdateDescriptorSets(_device, 3, waveWrites, 0, null);
                _vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _wavePipe);
                _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _waveLayout, 0, 1, in _waveSet, 0, null);
                double mapSize = Math.Max(1.0, MapWorldSize);
                float scrollX = 0f;
                float scrollY = 0f;
                if (_waveOriginReady)
                {
                    double res = WaveRes;
                    scrollX = (float)((_originX - _wavePrevOriginX) / mapSize * res);
                    // Puddle UVs flip X and not Z: +Z origin moves the field the other way.
                    scrollY = (float)(-(_originZ - _wavePrevOriginZ) / mapSize * res);
                }
                var wavePc = new WavePush
                {
                    DtIntensity = new Vector4(
                        waveDt,
                        RainWeatherSettings.LiveIntensity,
                        (float)(DateTime.UtcNow.TimeOfDay.TotalSeconds % 1000.0),
                        WaveRes),
                    Scroll = new Vector4(scrollX, scrollY, 0f, 0f)
                };
                _vk.CmdPushConstants(cmd, _waveLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(WavePush), &wavePc);
                _vk.CmdDispatch(cmd, groupsW, groupsW, 1);
                MemoryBarrier(cmd);
                _wavePing = dst;
            }
            _wavePrevOriginX = _originX;
            _wavePrevOriginZ = _originZ;
            _waveOriginReady = true;
            _imagesInitialized = true;
        }

        public static bool PuddleReflectionsNeedSnapshot =>
            RainWeatherSettings.WantsPuddles;

        public static bool VolumeNeedsDepthSnapshot =>
            RainWeatherSettings.WantsVolumeHaze;

        /// <summary>
        /// Snapshot MainDepth into this frame's slot before the next overlapped frame clears it.
        /// Volume haze reconstructs world from this copy (not the live MainDepth).
        /// </summary>
        public void CaptureVolumeDepth(CommandBuffer cmd, Image depthSrc, VulkanRTManager renderRt, ImageLayout srcLayout)
        {
            if (!_ready || depthSrc.Handle == 0 || !VolumeNeedsDepthSnapshot)
                return;
            int w = renderRt.RenderWidth;
            int h = renderRt.RenderHeight;
            if (w <= 0 || h <= 0)
                return;
            int slot = PuddleSlot();
            EnsureVolumeDepth(w, h);
            if (!_volumeDepthReady || _volumeDepth[slot].Handle == 0)
                return;
            if (_volumeDepthNeedsInit[slot])
            {
                TransitionDepth(cmd, _volumeDepth[slot], ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
                    AccessFlags.None, AccessFlags.TransferWriteBit);
                _volumeDepthNeedsInit[slot] = false;
            }
            CopyDepth(renderRt, cmd, depthSrc, _volumeDepth[slot], w, h, srcLayout);
            _volumeDepthValid[slot] = true;
        }

        public ImageView VolumeDepthViewForCurrentSlot()
        {
            int slot = PuddleSlot();
            if ((uint)slot >= (uint)PuddleSlots || !_volumeDepthValid[slot])
                return default;
            return _volumeDepthView[slot];
        }

        private void EnsureVolumeDepth(int w, int h)
        {
            if (w <= 0 || h <= 0)
                return;
            if (_volumeDepthReady && _volumeDepthW == w && _volumeDepthH == h
                && _volumeDepth[0].Handle != 0 && _volumeDepth[1].Handle != 0)
                return;
            for (int i = 0; i < PuddleSlots; i++)
            {
                DestroyImage(ref _volumeDepth[i], ref _volumeDepthMem[i], ref _volumeDepthView[i]);
                CreateDepthImage(w, h, out _volumeDepth[i], out _volumeDepthMem[i], out _volumeDepthView[i]);
                _volumeDepthValid[i] = false;
                _volumeDepthNeedsInit[i] = true;
            }
            _volumeDepthW = w;
            _volumeDepthH = h;
            _volumeDepthReady = true;
        }

        /// <summary>Copy scene HDR before particles are drawn into it. Puddle reflections sample this.</summary>
        public void CaptureReflectColor(CommandBuffer cmd, Image src, VulkanRTManager renderRt)
        {
            if (!_ready || src.Handle == 0 || !PuddleReflectionsNeedSnapshot)
                return;
            int w = renderRt.RenderWidth;
            int h = renderRt.RenderHeight;
            if (w <= 0 || h <= 0)
                return;
            // Full-res grab: half-res linear/nearest still bled fog into dark silhouettes.
            int frame = PuddleSlot();
            int phase = _reflectPhase[frame] & 1;
            int slot = frame * ReflectPhases + phase;
            EnsureReflectColor(w, h);
            if (!_reflectReady || _reflectColor[slot].Handle == 0)
                return;
            if (_reflectNeedsInit[slot])
            {
                renderRt.TransitionPublicImageLayout(cmd, _reflectColor[slot], Format.R16G16B16A16Sfloat,
                    ImageLayout.Undefined, ImageLayout.General);
                _reflectNeedsInit[slot] = false;
            }
            CopyColor(renderRt, cmd, src, _reflectColor[slot], w, h);
            _reflectValid[slot] = true;
            _reflectRead[frame] = slot;
            _reflectPhase[frame] = phase ^ 1;
        }

        private static int PuddleSlot() => GameRenderer.FrameIndex & 1;

        private bool ReflectImagesReady()
        {
            for (int i = 0; i < ReflectSlots; i++)
            {
                if (_reflectColor[i].Handle == 0)
                    return false;
            }
            return true;
        }

        private void EnsureReflectColor(int w, int h)
        {
            if (w <= 0 || h <= 0)
                return;
            if (_reflectReady && _reflectW == w && _reflectH == h && ReflectImagesReady())
                return;
            for (int i = 0; i < ReflectSlots; i++)
            {
                DestroyImage(ref _reflectColor[i], ref _reflectColorMem[i], ref _reflectColorView[i]);
                CreateImage(w, h, Format.R16G16B16A16Sfloat,
                    ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit,
                    out _reflectColor[i], out _reflectColorMem[i], out _reflectColorView[i]);
                _reflectValid[i] = false;
                _reflectNeedsInit[i] = true;
            }
            _reflectW = w;
            _reflectH = h;
            _reflectReady = true;
        }

        public void RecordPuddle(
            CommandBuffer cmd,
            Image sourceImage,
            ImageView sourceView,
            Image dstImage,
            ImageView dstView,
            Matrix4 viewProj,
            Matrix4 invViewProj,
            Vector3 camPos,
            ImageView depthView,
            Vector2 screenSize,
            bool cinematicSsrOn,
            ImageView velocityView)
        {
            if (!_ready)
            {
                CopyColor(_rt, cmd, sourceImage, dstImage);
                return;
            }

            int fullW = Math.Max(1, (int)screenSize.X);
            int fullH = Math.Max(1, (int)screenSize.Y);
            int halfW = Math.Max(1, fullW / 2);
            int halfH = Math.Max(1, fullH / 2);
            int slot = PuddleSlot();
            EnsurePuddleHalf(halfW, halfH);
            if (!_puddleHalfReady || _puddleHalfView[slot].Handle == 0)
            {
                CopyColor(_rt, cmd, sourceImage, dstImage);
                return;
            }

            if (_puddleHalfNeedsInit[slot])
            {
                _rt.TransitionPublicImageLayout(cmd, _puddleHalf[slot], Format.R16G16B16A16Sfloat,
                    ImageLayout.Undefined, ImageLayout.General);
                _puddleHalfNeedsInit[slot] = false;
            }

            if (_puddleFrameValid)
            {
                viewProj = _puddleFrameViewProj;
                invViewProj = _puddleFrameInvViewProj;
                camPos = _puddleFrameCam;
            }

            TransitionSrcDst(cmd, sourceImage, dstImage);

            var puddleSet = _puddleSet[slot];
            var color = new DescriptorImageInfo { Sampler = _sampler, ImageView = sourceView, ImageLayout = ImageLayout.General };
            var depth = new DescriptorImageInfo { Sampler = _depthSampler, ImageView = depthView, ImageLayout = ImageLayout.DepthStencilReadOnlyOptimal };
            var height = new DescriptorImageInfo { Sampler = _sampler, ImageView = _heightView, ImageLayout = ImageLayout.General };
            var puddle = new DescriptorImageInfo { Sampler = _depthSampler, ImageView = _wetView[_wetPing], ImageLayout = ImageLayout.General };
            var wave = new DescriptorImageInfo { Sampler = _sampler, ImageView = _waveView[_wavePing], ImageLayout = ImageLayout.General };
            var halfOut = new DescriptorImageInfo { ImageView = _puddleHalfView[slot], ImageLayout = ImageLayout.General };
            int hist = slot ^ 1;
            // Screen history smears the deck under craft that move while the camera
            // is held, and it keeps a bright dropout up for the whole shot.
            float histBlend = 0f;
            if (_puddleHalfView[hist].Handle != 0 && _puddleHalfNeedsInit[hist])
            {
                _rt.TransitionPublicImageLayout(cmd, _puddleHalf[hist], Format.R16G16B16A16Sfloat,
                    ImageLayout.Undefined, ImageLayout.General);
                _puddleHalfNeedsInit[hist] = false;
            }
            ImageView histView = _puddleHalfView[hist].Handle != 0 ? _puddleHalfView[hist] : _puddleHalfView[slot];
            var histInfo = new DescriptorImageInfo { Sampler = _sampler, ImageView = histView, ImageLayout = ImageLayout.General };
            ImageView velView = velocityView.Handle != 0 ? velocityView : _rt.Dummy2DView;
            // Nearest: linear filtering smears the moving-pixel mark (AO+2) onto the deck.
            var velocity = new DescriptorImageInfo
            {
                Sampler = _depthSampler,
                ImageView = velView,
                ImageLayout = velocityView.Handle != 0 ? ImageLayout.General : ImageLayout.ShaderReadOnlyOptimal
            };
            int reflectSlot = _reflectRead[slot];
            ImageView reflectView = (_reflectValid[reflectSlot] && _reflectColorView[reflectSlot].Handle != 0)
                ? _reflectColorView[reflectSlot]
                : sourceView;
            var reflect = new DescriptorImageInfo { Sampler = _sampler, ImageView = reflectView, ImageLayout = ImageLayout.General };
            var writes = stackalloc WriteDescriptorSet[9];
            writes[0] = SampledWrite(puddleSet, 0, &color);
            writes[1] = SampledWrite(puddleSet, 1, &depth);
            writes[2] = SampledWrite(puddleSet, 2, &height);
            writes[3] = SampledWrite(puddleSet, 3, &puddle);
            writes[4] = SampledWrite(puddleSet, 4, &wave);
            writes[5] = StorageWrite(puddleSet, 5, &halfOut);
            writes[6] = SampledWrite(puddleSet, 6, &reflect);
            writes[7] = SampledWrite(puddleSet, 7, &histInfo);
            writes[8] = SampledWrite(puddleSet, 8, &velocity);
            _vk.UpdateDescriptorSets(_device, 9, writes, 0, null);

            _vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _puddlePipe);
            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _puddleLayout, 0, 1, in puddleSet, 0, null);
            var halfSize = new Vector2(halfW, halfH);
            var pc = new PuddlePush
            {
                InvViewProj = invViewProj,
                ViewProj = viewProj,
                OriginSize = new Vector4(MapOriginXz.X, MapOriginXz.Y, MapWorldSize, RainWeatherSettings.LiveIntensity),
                CamPos = new Vector4(camPos, (float)(DateTime.UtcNow.TimeOfDay.TotalSeconds % 1000.0)),
                ScreenSize = halfSize,
                DepthSky = 0.9999f,
                PuddleAmount = RainWeatherSettings.PuddleAmount,
                Indoor = RainWeatherSettings.IndoorOcclusion ? 1f : 0f,
                Wetness = RainWeatherSettings.Wetness,
                HasSsr = cinematicSsrOn ? 1f : 0f,
                Splashes = RainWeatherSettings.Splashes ? 1f : 0f,
                WetOriginSize = new Vector4(WetOriginXz.X, WetOriginXz.Y, WetWorldSize, histBlend)
            };
            _vk.CmdPushConstants(cmd, _puddleLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(PuddlePush), &pc);
            _vk.CmdDispatch(cmd, ((uint)halfW + 15) / 16, ((uint)halfH + 15) / 16, 1);
            _puddleHalfValid[slot] = true;
            MemoryBarrier(cmd);

            var resolveSet = _puddleResolveSet[slot];
            var halfSamp = new DescriptorImageInfo { Sampler = _sampler, ImageView = _puddleHalfView[slot], ImageLayout = ImageLayout.General };
            var fullOut = new DescriptorImageInfo { ImageView = dstView, ImageLayout = ImageLayout.General };
            var resolveWrites = stackalloc WriteDescriptorSet[4];
            resolveWrites[0] = SampledWrite(resolveSet, 0, &color);
            resolveWrites[1] = SampledWrite(resolveSet, 1, &halfSamp);
            resolveWrites[2] = SampledWrite(resolveSet, 2, &reflect);
            resolveWrites[3] = StorageWrite(resolveSet, 3, &fullOut);
            _vk.UpdateDescriptorSets(_device, 4, resolveWrites, 0, null);
            _vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _puddleResolvePipe);
            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _puddleResolveLayout, 0, 1, in resolveSet, 0, null);
            var resolvePc = new Vector4(screenSize.X, screenSize.Y, 0f, 0f);
            _vk.CmdPushConstants(cmd, _puddleResolveLayout, ShaderStageFlags.ComputeBit, 0, 16, &resolvePc);
            _vk.CmdDispatch(cmd, ((uint)fullW + 15) / 16, ((uint)fullH + 15) / 16, 1);
        }

        private void EnsurePuddleHalf(int w, int h)
        {
            if (w <= 0 || h <= 0)
                return;
            if (_puddleHalfReady && _puddleHalfW == w && _puddleHalfH == h
                && _puddleHalf[0].Handle != 0 && _puddleHalf[1].Handle != 0)
                return;
            for (int i = 0; i < PuddleSlots; i++)
            {
                DestroyImage(ref _puddleHalf[i], ref _puddleHalfMem[i], ref _puddleHalfView[i]);
                CreateImage(w, h, Format.R16G16B16A16Sfloat,
                    ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit,
                    out _puddleHalf[i], out _puddleHalfMem[i], out _puddleHalfView[i]);
                _puddleHalfNeedsInit[i] = true;
                _puddleHalfValid[i] = false;
            }
            _puddleHalfW = w;
            _puddleHalfH = h;
            _puddleHalfReady = true;
        }

        public void RecordLens(
            CommandBuffer cmd,
            ImageView sourceView,
            Image dstImage,
            ImageView dstView,
            Vector2 screenSize,
            float lookUp,
            Vector3 camPos)
        {
            if (!_ready)
                return;
            int lensSlot = PuddleSlot();
            ref DescriptorSet lensSet = ref _lensSet[lensSlot];
            var color = new DescriptorImageInfo { Sampler = _sampler, ImageView = sourceView, ImageLayout = ImageLayout.General };
            var output = new DescriptorImageInfo { ImageView = dstView, ImageLayout = ImageLayout.General };
            var height = new DescriptorImageInfo { Sampler = _sampler, ImageView = _heightView, ImageLayout = ImageLayout.General };
            var writes = stackalloc WriteDescriptorSet[3];
            writes[0] = SampledWrite(lensSet, 0, &color);
            writes[1] = StorageWrite(lensSet, 1, &output);
            writes[2] = SampledWrite(lensSet, 2, &height);
            _vk.UpdateDescriptorSets(_device, 3, writes, 0, null);
            _vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _lensPipe);
            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _lensLayout, 0, 1, in lensSet, 0, null);
            float aspect = screenSize.Y > 1f ? screenSize.X / screenSize.Y : 1f;
            float facing = Math.Clamp(lookUp, 0f, 1f);
            float wall = (float)DateTime.UtcNow.TimeOfDay.TotalSeconds;
            if (_lensLastWallSec < 0f)
            {
                _lensLastWallSec = wall;
                _lensAnimTime = wall;
            }
            else
            {
                float dt = wall - _lensLastWallSec;
                if (dt < 0f)
                    dt += 86400f;
                if (dt > 0.25f)
                    dt = 0.25f;
                _lensLastWallSec = wall;
                // Facing >= 0.9 (mostly looking up): freeze drip/ripple motion in place.
                if (facing < 0.9f)
                    _lensAnimTime += dt;
            }
            var pc = new LensPush
            {
                IntensityTime = new Vector4(
                    RainWeatherSettings.LiveIntensity * Math.Clamp(RainWeatherSettings.LensStrength, 0f, 2f),
                    _lensAnimTime,
                    facing,
                    aspect),
                ScreenSize = screenSize,
                OriginSize = new Vector4(
                    MapOriginXz.X,
                    MapOriginXz.Y,
                    MapWorldSize,
                    RainWeatherSettings.IndoorOcclusion ? 1f : 0f),
                CamPos = new Vector4(camPos, 1f)
            };
            _vk.CmdPushConstants(cmd, _lensLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(LensPush), &pc);
            _ = dstImage;
            _vk.CmdDispatch(cmd, ((uint)screenSize.X + 15) / 16, ((uint)screenSize.Y + 15) / 16, 1);
        }

        public void RecordVolume(
            CommandBuffer cmd,
            ImageView sourceView,
            ImageView depthView,
            Image dstImage,
            ImageView dstView,
            Matrix4 invViewProj,
            Vector2 screenSize,
            Vector3 camPos,
            Vector3 rainDir,
            Vector3 lightDir,
            bool cameraSheltered)
        {
            if (!_ready)
                return;
            // Same matrices the depth was drawn with (SetPuddleFrame). Live GetViewMatrix
            // during cine/overlapped PP no longer matches MainDepth → screen-wide haze flash.
            if (_puddleFrameValid)
            {
                invViewProj = _puddleFrameInvViewProj;
                camPos = _puddleFrameCam;
            }
            // Shelter from the depth-matched camera — live cam during cine disagrees with the G-buffer.
            if (RainWeatherSettings.IndoorOcclusion)
                cameraSheltered = Virtual3D.Audio.RainWeatherAudio.IsShelteredAt(camPos);
            else
                cameraSheltered = false;
            int volSlot = PuddleSlot();
            ref DescriptorSet volumeSet = ref _volumeSet[volSlot];
            ImageView depthForVolume = (_volumeDepthValid[volSlot] && _volumeDepthView[volSlot].Handle != 0)
                ? _volumeDepthView[volSlot]
                : depthView;
            bool snappedDepth = depthForVolume.Handle == _volumeDepthView[volSlot].Handle
                && _volumeDepthView[volSlot].Handle != 0;
            var color = new DescriptorImageInfo { Sampler = _sampler, ImageView = sourceView, ImageLayout = ImageLayout.General };
            var depth = new DescriptorImageInfo
            {
                Sampler = _depthSampler,
                ImageView = depthForVolume,
                ImageLayout = snappedDepth ? ImageLayout.ShaderReadOnlyOptimal : ImageLayout.DepthStencilReadOnlyOptimal
            };
            var height = new DescriptorImageInfo { Sampler = _sampler, ImageView = _heightView, ImageLayout = ImageLayout.General };
            var output = new DescriptorImageInfo { ImageView = dstView, ImageLayout = ImageLayout.General };

            Tex2D atlas = RainSplashFlipbook.Get();
            atlas.EnsureGpuUpload();
            var vkAtlas = atlas.VulkanTexture;
            bool haveAtlas = vkAtlas != null && vkAtlas.ImageView.Handle != 0;
            var splash = new DescriptorImageInfo
            {
                Sampler = _sampler,
                ImageView = haveAtlas ? vkAtlas!.ImageView : _heightView,
                ImageLayout = haveAtlas ? ImageLayout.ShaderReadOnlyOptimal : ImageLayout.General
            };

            var writes = stackalloc WriteDescriptorSet[5];
            writes[0] = SampledWrite(volumeSet, 0, &color);
            writes[1] = SampledWrite(volumeSet, 1, &depth);
            writes[2] = SampledWrite(volumeSet, 2, &height);
            writes[3] = StorageWrite(volumeSet, 3, &output);
            writes[4] = SampledWrite(volumeSet, 4, &splash);
            _vk.UpdateDescriptorSets(_device, 5, writes, 0, null);
            _vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _volumePipe);
            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _volumeLayout, 0, 1, in volumeSet, 0, null);
            if (rainDir.LengthSquared < 1e-8f)
                rainDir = new Vector3(0f, -1f, 0f);
            else
                rainDir.Normalize();
            // LightHaze.w = CPU shelter (stable). GPU height-map shelter raced overlapped height clears.
            var pc = new VolumePush
            {
                InvViewProj = invViewProj,
                OriginSize = new Vector4(
                    MapOriginXz.X,
                    MapOriginXz.Y,
                    MapWorldSize,
                    RainWeatherSettings.IndoorOcclusion ? 1f : 0f),
                CamPos = new Vector4(camPos, RainWeatherSettings.LiveIntensity * Math.Clamp(RainWeatherSettings.VolumeStrength, 0f, 2f)),
                RainDirTime = new Vector4(
                    rainDir.X,
                    rainDir.Y,
                    rainDir.Z,
                    (float)(DateTime.UtcNow.TimeOfDay.TotalSeconds % 1000.0)),
                LightHaze = new Vector4(lightDir, cameraSheltered ? 1f : 0f)
            };
            _vk.CmdPushConstants(cmd, _volumeLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(VolumePush), &pc);
            _ = dstImage;
            _vk.CmdDispatch(cmd, ((uint)screenSize.X + 15) / 16, ((uint)screenSize.Y + 15) / 16, 1);
        }

        /// <summary>
        /// True once height/reflect have settled after play start or a map clear.
        /// Applying puddles during the warm-up frames flashes the deck on/off.
        /// </summary>
        public bool PuddlesReady =>
            _ready
            && _imagesInitialized
            && _puddleWarmFrames >= 4
            && ReflectSlotReady(PuddleSlot());

        private bool ReflectSlotReady(int frameSlot)
        {
            if ((uint)frameSlot >= (uint)PuddleSlots)
                return false;
            int read = _reflectRead[frameSlot];
            return (uint)read < (uint)ReflectSlots
                && _reflectValid[read]
                && _reflectColorView[read].Handle != 0;
        }

        public void NoteHeightCapture(bool cleared)
        {
            if (cleared)
                _puddleWarmFrames = 0;
            else if (_puddleWarmFrames < 16)
                _puddleWarmFrames++;
        }

        private void Transition(CommandBuffer cmd, Image image, Format format, ImageLayout layout)
        {
            var oldLayout = _imagesInitialized ? ImageLayout.General : ImageLayout.Undefined;
            if (oldLayout == layout && _imagesInitialized)
                return;
            _rt.TransitionPublicImageLayout(cmd, image, format, oldLayout, layout);
        }

        public static unsafe void CopyColor(
            VulkanRTManager rt,
            CommandBuffer cmd,
            Image sourceImage,
            Image dstImage)
        {
            CopyColor(rt, cmd, sourceImage, dstImage, rt.RenderWidth, rt.RenderHeight);
        }

        public static unsafe void CopyColor(
            VulkanRTManager rt,
            CommandBuffer cmd,
            Image sourceImage,
            Image dstImage,
            int width,
            int height)
        {
            if (sourceImage.Handle == 0 || dstImage.Handle == 0 || sourceImage.Handle == dstImage.Handle)
                return;
            if (width <= 0 || height <= 0)
                return;

            var barriers = stackalloc ImageMemoryBarrier[2];
            barriers[0] = ColorBarrier(sourceImage, AccessFlags.ShaderWriteBit | AccessFlags.ColorAttachmentWriteBit, AccessFlags.TransferReadBit);
            barriers[1] = ColorBarrier(dstImage, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit, AccessFlags.TransferWriteBit);
            VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 2, barriers);

            var subresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1);
            var region = new ImageCopy
            {
                SrcSubresource = subresource,
                DstSubresource = subresource,
                Extent = new Extent3D((uint)width, (uint)height, 1)
            };
            rt.Context.Vk.CmdCopyImage(cmd, sourceImage, ImageLayout.General, dstImage, ImageLayout.General, 1, &region);

            var restore = ColorBarrier(dstImage, AccessFlags.TransferWriteBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);
            VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 1, &restore);
        }

        private static unsafe void CopyDepth(
            VulkanRTManager rt,
            CommandBuffer cmd,
            Image sourceImage,
            Image dstImage,
            int width,
            int height,
            ImageLayout srcLayout)
        {
            if (sourceImage.Handle == 0 || dstImage.Handle == 0 || sourceImage.Handle == dstImage.Handle)
                return;
            if (width <= 0 || height <= 0)
                return;

            var barriers = stackalloc ImageMemoryBarrier[2];
            barriers[0] = DepthBarrier(sourceImage, srcLayout, ImageLayout.TransferSrcOptimal,
                AccessFlags.DepthStencilAttachmentWriteBit | AccessFlags.ShaderReadBit,
                AccessFlags.TransferReadBit);
            barriers[1] = DepthBarrier(dstImage, ImageLayout.TransferDstOptimal, ImageLayout.TransferDstOptimal,
                AccessFlags.ShaderReadBit, AccessFlags.TransferWriteBit);
            // Destination may be ShaderReadOnly from a prior frame — force TransferDst.
            barriers[1].OldLayout = ImageLayout.Undefined;
            barriers[1].SrcAccessMask = AccessFlags.None;
            VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 2, barriers);

            var subresource = new ImageSubresourceLayers(ImageAspectFlags.DepthBit, 0, 0, 1);
            var region = new ImageCopy
            {
                SrcSubresource = subresource,
                DstSubresource = subresource,
                Extent = new Extent3D((uint)width, (uint)height, 1)
            };
            rt.Context.Vk.CmdCopyImage(cmd, sourceImage, ImageLayout.TransferSrcOptimal, dstImage, ImageLayout.TransferDstOptimal, 1, &region);

            barriers[0] = DepthBarrier(sourceImage, ImageLayout.TransferSrcOptimal, ImageLayout.ShaderReadOnlyOptimal,
                AccessFlags.TransferReadBit, AccessFlags.ShaderReadBit);
            barriers[1] = DepthBarrier(dstImage, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal,
                AccessFlags.TransferWriteBit, AccessFlags.ShaderReadBit);
            VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 2, barriers);
        }

        private void TransitionDepth(
            CommandBuffer cmd,
            Image image,
            ImageLayout oldLayout,
            ImageLayout newLayout,
            AccessFlags srcAccess,
            AccessFlags dstAccess)
        {
            var barrier = DepthBarrier(image, oldLayout, newLayout, srcAccess, dstAccess);
            _vk.CmdPipelineBarrier(cmd,
                PipelineStageFlags.AllCommandsBit,
                PipelineStageFlags.AllCommandsBit,
                0, 0, null, 0, null, 1, &barrier);
        }

        private static ImageMemoryBarrier DepthBarrier(
            Image image,
            ImageLayout oldLayout,
            ImageLayout newLayout,
            AccessFlags src,
            AccessFlags dst) =>
            new()
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = oldLayout,
                NewLayout = newLayout,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Image = image,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, 1),
                SrcAccessMask = src,
                DstAccessMask = dst,
            };

        /// <summary>Linear or nearest downscale blit for the puddle reflection snapshot.</summary>
        public static unsafe void BlitColor(
            VulkanRTManager rt,
            CommandBuffer cmd,
            Image sourceImage,
            Image dstImage,
            int srcW,
            int srcH,
            int dstW,
            int dstH,
            Filter filter = Filter.Linear)
        {
            if (sourceImage.Handle == 0 || dstImage.Handle == 0 || sourceImage.Handle == dstImage.Handle)
                return;
            if (srcW <= 0 || srcH <= 0 || dstW <= 0 || dstH <= 0)
                return;

            if (srcW == dstW && srcH == dstH)
            {
                CopyColor(rt, cmd, sourceImage, dstImage, srcW, srcH);
                return;
            }

            var barriers = stackalloc ImageMemoryBarrier[2];
            barriers[0] = ColorBarrier(sourceImage, AccessFlags.ShaderWriteBit | AccessFlags.ColorAttachmentWriteBit, AccessFlags.TransferReadBit);
            barriers[1] = ColorBarrier(dstImage, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit, AccessFlags.TransferWriteBit);
            VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 2, barriers);

            var blit = new ImageBlit
            {
                SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                SrcOffsets = new ImageBlit.SrcOffsetsBuffer
                {
                    Element0 = new Offset3D(0, 0, 0),
                    Element1 = new Offset3D(srcW, srcH, 1)
                },
                DstOffsets = new ImageBlit.DstOffsetsBuffer
                {
                    Element0 = new Offset3D(0, 0, 0),
                    Element1 = new Offset3D(dstW, dstH, 1)
                }
            };
            rt.Context.Vk.CmdBlitImage(
                cmd, sourceImage, ImageLayout.General, dstImage, ImageLayout.General,
                1, &blit, filter);

            var restore = ColorBarrier(dstImage, AccessFlags.TransferWriteBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);
            VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 1, &restore);
        }

        private void TransitionSrcDst(CommandBuffer cmd, Image src, Image dst)
        {
            _rt.TransitionPublicImageLayout(cmd, src, Format.R16G16B16A16Sfloat, ImageLayout.General, ImageLayout.General);
            _rt.TransitionPublicImageLayout(cmd, dst, Format.R16G16B16A16Sfloat, ImageLayout.General, ImageLayout.General);
        }

        private static ImageMemoryBarrier ColorBarrier(Image image, AccessFlags src, AccessFlags dst) =>
            new()
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = ImageLayout.General,
                NewLayout = ImageLayout.General,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Image = image,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                SrcAccessMask = src,
                DstAccessMask = dst,
            };

        private void MemoryBarrier(CommandBuffer cmd)
        {
            var b = new MemoryBarrier
            {
                SType = StructureType.MemoryBarrier,
                SrcAccessMask = AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit
            };
            _vk.CmdPipelineBarrier(cmd, PipelineStageFlags.ComputeShaderBit, PipelineStageFlags.ComputeShaderBit,
                0, 1, &b, 0, null, 0, null);
        }

        private void BarrierWetSample(CommandBuffer cmd, Image wetImage)
        {
            var img = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                SrcAccessMask = AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit,
                OldLayout = ImageLayout.General,
                NewLayout = ImageLayout.General,
                Image = wetImage,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };
            _vk.CmdPipelineBarrier(cmd, PipelineStageFlags.ComputeShaderBit, PipelineStageFlags.ComputeShaderBit,
                0, 0, null, 0, null, 1, &img);
        }

        private void CreateSampler(Filter filter, out Sampler sampler)
        {
            var info = new SamplerCreateInfo
            {
                SType = StructureType.SamplerCreateInfo,
                MagFilter = filter,
                MinFilter = filter,
                AddressModeU = SamplerAddressMode.ClampToEdge,
                AddressModeV = SamplerAddressMode.ClampToEdge,
                AddressModeW = SamplerAddressMode.ClampToEdge,
                MipmapMode = SamplerMipmapMode.Nearest,
                MaxLod = 1f
            };
            _vk.CreateSampler(_device, &info, null, out sampler);
        }

        private void CreateImage(int w, int h, Format format, ImageUsageFlags usage,
            out Image image, out DeviceMemory memory, out ImageView view)
        {
            var imgInfo = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                ImageType = ImageType.Type2D,
                Format = format,
                Extent = new Extent3D((uint)w, (uint)h, 1),
                MipLevels = 1,
                ArrayLayers = 1,
                Samples = SampleCountFlags.Count1Bit,
                Tiling = ImageTiling.Optimal,
                Usage = usage,
                SharingMode = SharingMode.Exclusive,
                InitialLayout = ImageLayout.Undefined
            };
            _vk.CreateImage(_device, &imgInfo, null, out image);
            _vk.GetImageMemoryRequirements(_device, image, out MemoryRequirements req);
            var alloc = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                AllocationSize = req.Size,
                MemoryTypeIndex = _rt.Context.FindMemoryType(req.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
            };
            _vk.AllocateMemory(_device, &alloc, null, out memory);
            Virtual3D.Core.ResourceLoadTrace.NoteDeviceMemory(memory.Handle, (long)alloc.AllocationSize, "rain.weather");
            _vk.BindImageMemory(_device, image, memory, 0);
            var viewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = image,
                ViewType = ImageViewType.Type2D,
                Format = format,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };
            _vk.CreateImageView(_device, &viewInfo, null, out view);
        }

        private void CreateDepthImage(int w, int h, out Image image, out DeviceMemory memory, out ImageView view)
        {
            var imgInfo = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                ImageType = ImageType.Type2D,
                Format = Format.D32Sfloat,
                Extent = new Extent3D((uint)w, (uint)h, 1),
                MipLevels = 1,
                ArrayLayers = 1,
                Samples = SampleCountFlags.Count1Bit,
                Tiling = ImageTiling.Optimal,
                Usage = ImageUsageFlags.DepthStencilAttachmentBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit,
                SharingMode = SharingMode.Exclusive,
                InitialLayout = ImageLayout.Undefined
            };
            _vk.CreateImage(_device, &imgInfo, null, out image);
            _vk.GetImageMemoryRequirements(_device, image, out MemoryRequirements req);
            var alloc = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                AllocationSize = req.Size,
                MemoryTypeIndex = _rt.Context.FindMemoryType(req.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
            };
            _vk.AllocateMemory(_device, &alloc, null, out memory);
            Virtual3D.Core.ResourceLoadTrace.NoteDeviceMemory(memory.Handle, (long)alloc.AllocationSize, "rain.weather");
            _vk.BindImageMemory(_device, image, memory, 0);
            var viewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = image,
                ViewType = ImageViewType.Type2D,
                Format = Format.D32Sfloat,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, 1)
            };
            _vk.CreateImageView(_device, &viewInfo, null, out view);
        }

        private void CreatePool()
        {
            var sizes = stackalloc DescriptorPoolSize[2];
            sizes[0] = new DescriptorPoolSize { Type = DescriptorType.StorageImage, DescriptorCount = 40 };
            sizes[1] = new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, DescriptorCount = 48 };
            var info = new DescriptorPoolCreateInfo
            {
                SType = StructureType.DescriptorPoolCreateInfo,
                PoolSizeCount = 2,
                PPoolSizes = sizes,
                MaxSets = 32,
                Flags = DescriptorPoolCreateFlags.FreeDescriptorSetBit
            };
            _vk.CreateDescriptorPool(_device, &info, null, out _pool);
        }

        private void CreateClearPipe()
        {
            _clearSetLayout = MakeLayout(
                Bind(0, DescriptorType.StorageImage));
            _clearLayout = MakePipeLayout(_clearSetLayout, 8);
            _clearSet = AllocSet(_clearSetLayout);
            _clearPipe = MakePipe("rain_height_clear.comp.spv", _clearLayout);
        }

        private void CreateSplatPipe()
        {
            _splatSetLayout = MakeLayout(
                Bind(0, DescriptorType.StorageImage),
                Bind(1, DescriptorType.CombinedImageSampler));
            _splatLayout = MakePipeLayout(_splatSetLayout, (uint)sizeof(SplatPush));
            _splatSet = AllocSet(_splatSetLayout);
            _splatPipe = MakePipe("rain_height_splat.comp.spv", _splatLayout);
        }

        private void CreatePreparePipe()
        {
            _prepareSetLayout = MakeLayout(
                Bind(0, DescriptorType.StorageImage),
                Bind(1, DescriptorType.StorageImage));
            _prepareLayout = MakePipeLayout(_prepareSetLayout, (uint)sizeof(PreparePush));
            _prepareSet = AllocSet(_prepareSetLayout);
            _preparePipe = MakePipe("rain_height_prepare.comp.spv", _prepareLayout);
        }

        private void CreateWetPipe()
        {
            _wetSetLayout = MakeLayout(
                Bind(0, DescriptorType.CombinedImageSampler),
                Bind(1, DescriptorType.CombinedImageSampler),
                Bind(2, DescriptorType.StorageImage));
            _wetLayout = MakePipeLayout(_wetSetLayout, (uint)sizeof(WetPush));
            _wetSet = AllocSet(_wetSetLayout);
            _wetPipe = MakePipe("rain_wet_sim.comp.spv", _wetLayout);
        }

        private void CreateWavePipe()
        {
            _waveSetLayout = MakeLayout(
                Bind(0, DescriptorType.StorageImage),
                Bind(1, DescriptorType.StorageImage),
                Bind(2, DescriptorType.StorageImage));
            _waveLayout = MakePipeLayout(_waveSetLayout, (uint)System.Runtime.InteropServices.Marshal.SizeOf<WavePush>());
            _waveSet = AllocSet(_waveSetLayout);
            _wavePipe = MakePipe("rain_wave_sim.comp.spv", _waveLayout);
        }

        private void CreatePuddlePipe()
        {
            _puddleSetLayout = MakeLayout(
                Bind(0, DescriptorType.CombinedImageSampler),
                Bind(1, DescriptorType.CombinedImageSampler),
                Bind(2, DescriptorType.CombinedImageSampler),
                Bind(3, DescriptorType.CombinedImageSampler),
                Bind(4, DescriptorType.CombinedImageSampler),
                Bind(5, DescriptorType.StorageImage),
                Bind(6, DescriptorType.CombinedImageSampler),
                Bind(7, DescriptorType.CombinedImageSampler),
                Bind(8, DescriptorType.CombinedImageSampler));
            _puddleLayout = MakePipeLayout(_puddleSetLayout, (uint)sizeof(PuddlePush));
            for (int i = 0; i < PuddleSlots; i++)
                _puddleSet[i] = AllocSet(_puddleSetLayout);
            _puddlePipe = MakePipe("rain_puddle.comp.spv", _puddleLayout);
        }

        private void CreatePuddleResolvePipe()
        {
            _puddleResolveSetLayout = MakeLayout(
                Bind(0, DescriptorType.CombinedImageSampler),
                Bind(1, DescriptorType.CombinedImageSampler),
                Bind(2, DescriptorType.CombinedImageSampler),
                Bind(3, DescriptorType.StorageImage));
            _puddleResolveLayout = MakePipeLayout(_puddleResolveSetLayout, 16);
            for (int i = 0; i < PuddleSlots; i++)
                _puddleResolveSet[i] = AllocSet(_puddleResolveSetLayout);
            _puddleResolvePipe = MakePipe("rain_puddle_resolve.comp.spv", _puddleResolveLayout);
        }

        private void CreateLensPipe()
        {
            _lensSetLayout = MakeLayout(
                Bind(0, DescriptorType.CombinedImageSampler),
                Bind(1, DescriptorType.StorageImage),
                Bind(2, DescriptorType.CombinedImageSampler));
            _lensLayout = MakePipeLayout(_lensSetLayout, (uint)sizeof(LensPush));
            for (int i = 0; i < PuddleSlots; i++)
                _lensSet[i] = AllocSet(_lensSetLayout);
            _lensPipe = MakePipe("rain_lens.comp.spv", _lensLayout);
        }

        private void CreateVolumePipe()
        {
            _volumeSetLayout = MakeLayout(
                Bind(0, DescriptorType.CombinedImageSampler),
                Bind(1, DescriptorType.CombinedImageSampler),
                Bind(2, DescriptorType.CombinedImageSampler),
                Bind(3, DescriptorType.StorageImage),
                Bind(4, DescriptorType.CombinedImageSampler));
            _volumeLayout = MakePipeLayout(_volumeSetLayout, (uint)sizeof(VolumePush));
            for (int i = 0; i < PuddleSlots; i++)
                _volumeSet[i] = AllocSet(_volumeSetLayout);
            _volumePipe = MakePipe("rain_volume.comp.spv", _volumeLayout);
        }

        private static DescriptorSetLayoutBinding Bind(uint b, DescriptorType t) => new()
        {
            Binding = b,
            DescriptorType = t,
            DescriptorCount = 1,
            StageFlags = ShaderStageFlags.ComputeBit
        };

        private DescriptorSetLayout MakeLayout(params DescriptorSetLayoutBinding[] bindings)
        {
            fixed (DescriptorSetLayoutBinding* p = bindings)
            {
                var info = new DescriptorSetLayoutCreateInfo
                {
                    SType = StructureType.DescriptorSetLayoutCreateInfo,
                    BindingCount = (uint)bindings.Length,
                    PBindings = p
                };
                _vk.CreateDescriptorSetLayout(_device, &info, null, out var layout);
                return layout;
            }
        }

        private PipelineLayout MakePipeLayout(DescriptorSetLayout setLayout, uint pushSize)
        {
            var range = new PushConstantRange
            {
                StageFlags = ShaderStageFlags.ComputeBit,
                Offset = 0,
                Size = pushSize
            };
            var sl = setLayout;
            var info = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 1,
                PSetLayouts = &sl,
                PushConstantRangeCount = 1,
                PPushConstantRanges = &range
            };
            _vk.CreatePipelineLayout(_device, &info, null, out var layout);
            return layout;
        }

        private DescriptorSet AllocSet(DescriptorSetLayout layout)
        {
            var sl = layout;
            var info = new DescriptorSetAllocateInfo
            {
                SType = StructureType.DescriptorSetAllocateInfo,
                DescriptorPool = _pool,
                DescriptorSetCount = 1,
                PSetLayouts = &sl
            };
            _vk.AllocateDescriptorSets(_device, &info, out var set);
            return set;
        }

        private Pipeline MakePipe(string spv, PipelineLayout layout)
        {
            var code = VulkanShaderCompiler.LoadShaderBytes(spv);
            var module = _rt.CreatePublicShaderModule(code);
            var name = System.Runtime.InteropServices.Marshal.StringToHGlobalAnsi("main");
            var stage = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = ShaderStageFlags.ComputeBit,
                Module = module,
                PName = (byte*)name
            };
            var info = new ComputePipelineCreateInfo
            {
                SType = StructureType.ComputePipelineCreateInfo,
                Layout = layout,
                Stage = stage
            };
            _vk.CreateComputePipelines(_device, default, 1, &info, null, out var pipe);
            System.Runtime.InteropServices.Marshal.FreeHGlobal(name);
            _vk.DestroyShaderModule(_device, module, null);
            if (pipe.Handle == 0)
                throw new InvalidOperationException($"Failed to create rain compute pipeline for {spv}");
            return pipe;
        }

        private static WriteDescriptorSet StorageWrite(DescriptorSet set, uint binding, DescriptorImageInfo* info) => new()
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = set,
            DstBinding = binding,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageImage,
            PImageInfo = info
        };

        private static WriteDescriptorSet SampledWrite(DescriptorSet set, uint binding, DescriptorImageInfo* info) => new()
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = set,
            DstBinding = binding,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler,
            PImageInfo = info
        };

        private void UpdateStorage(DescriptorSet set, uint binding, ImageView view, ImageLayout layout)
        {
            var info = new DescriptorImageInfo { ImageView = view, ImageLayout = layout };
            var write = StorageWrite(set, binding, &info);
            _vk.UpdateDescriptorSets(_device, 1, &write, 0, null);
        }

        public void Dispose()
        {
            if (Current == this)
                Current = null;
            if (_device.Handle == 0)
                return;
            DestroyPipe(ref _clearPipe, ref _clearLayout, ref _clearSetLayout);
            DestroyPipe(ref _splatPipe, ref _splatLayout, ref _splatSetLayout);
            DestroyPipe(ref _preparePipe, ref _prepareLayout, ref _prepareSetLayout);
            DestroyPipe(ref _wetPipe, ref _wetLayout, ref _wetSetLayout);
            DestroyPipe(ref _wavePipe, ref _waveLayout, ref _waveSetLayout);
            DestroyPipe(ref _puddlePipe, ref _puddleLayout, ref _puddleSetLayout);
            DestroyPipe(ref _puddleResolvePipe, ref _puddleResolveLayout, ref _puddleResolveSetLayout);
            DestroyPipe(ref _lensPipe, ref _lensLayout, ref _lensSetLayout);
            DestroyPipe(ref _volumePipe, ref _volumeLayout, ref _volumeSetLayout);
            if (_pool.Handle != 0) _vk.DestroyDescriptorPool(_device, _pool, null);
            if (_sampler.Handle != 0) _vk.DestroySampler(_device, _sampler, null);
            if (_depthSampler.Handle != 0) _vk.DestroySampler(_device, _depthSampler, null);
            DestroyImage(ref _heightBits, ref _heightBitsMem, ref _heightBitsView);
            DestroyImage(ref _height, ref _heightMem, ref _heightView);
            if (_topDownDepthView.Handle != 0) { _vk.DestroyImageView(_device, _topDownDepthView, null); _topDownDepthView = default; }
            if (_topDownDepth.Handle != 0) { _vk.DestroyImage(_device, _topDownDepth, null); _topDownDepth = default; }
            if (_topDownDepthMem.Handle != 0) { Virtual3D.Core.ResourceLoadTrace.ReleaseDeviceMemory(_topDownDepthMem.Handle); _vk.FreeMemory(_device, _topDownDepthMem, null); _topDownDepthMem = default; }
            DestroyImage(ref _puddle, ref _puddleMem, ref _puddleView);
            for (int i = 0; i < PuddleSlots; i++)
                DestroyImage(ref _puddleHalf[i], ref _puddleHalfMem[i], ref _puddleHalfView[i]);
            for (int i = 0; i < PuddleSlots; i++)
            {
                DestroyImage(ref _volumeDepth[i], ref _volumeDepthMem[i], ref _volumeDepthView[i]);
                _volumeDepthValid[i] = false;
            }
            _volumeDepthReady = false;
            for (int i = 0; i < ReflectSlots; i++)
            {
                DestroyImage(ref _reflectColor[i], ref _reflectColorMem[i], ref _reflectColorView[i]);
                _reflectValid[i] = false;
            }
            _puddleHalfReady = false;
            for (int i = 0; i < 2; i++)
                DestroyImage(ref _wet[i], ref _wetMem[i], ref _wetView[i]);
            for (int i = 0; i < 2; i++)
                DestroyImage(ref _wave[i], ref _waveMem[i], ref _waveView[i]);
            _reflectReady = false;
            _ready = false;
        }

        private void DestroyPipe(ref Pipeline p, ref PipelineLayout l, ref DescriptorSetLayout s)
        {
            if (p.Handle != 0) { _vk.DestroyPipeline(_device, p, null); p = default; }
            if (l.Handle != 0) { _vk.DestroyPipelineLayout(_device, l, null); l = default; }
            if (s.Handle != 0) { _vk.DestroyDescriptorSetLayout(_device, s, null); s = default; }
        }

        private void DestroyImage(ref Image img, ref DeviceMemory mem, ref ImageView view)
        {
            if (view.Handle != 0) { _vk.DestroyImageView(_device, view, null); view = default; }
            if (img.Handle != 0) { _vk.DestroyImage(_device, img, null); img = default; }
            if (mem.Handle != 0) { Virtual3D.Core.ResourceLoadTrace.ReleaseDeviceMemory(mem.Handle); _vk.FreeMemory(_device, mem, null); mem = default; }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WavePush
        {
            public Vector4 DtIntensity;
            public Vector4 Scroll;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct UInt2Pc { public uint A; public uint B; }

        [StructLayout(LayoutKind.Sequential)]
        private struct SplatPush
        {
            public Matrix4 InvViewProj;
            public Vector4 OriginSize;
            public Vector4 YNearFar;
            public Vector2 MapPixels;
            public float Pad0;
            public float Pad1;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PreparePush
        {
            public Vector4 OriginSize;
            public Vector4 CamRadius;
            public Vector4 AmountIndoor;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WetPush
        {
            public Vector4 OriginSize;
            public Vector4 PrevOriginDt;
            public Vector4 IntensityTau;
            public Vector4 HeightOriginSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PuddlePush
        {
            public Matrix4 InvViewProj;
            public Matrix4 ViewProj;
            public Vector4 OriginSize;
            public Vector4 CamPos;
            public Vector2 ScreenSize;
            public float DepthSky;
            public float PuddleAmount;
            public float Indoor;
            public float Wetness;
            public float HasSsr;
            public float Splashes;
            public Vector4 WetOriginSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LensPush
        {
            public Vector4 IntensityTime;
            public Vector2 ScreenSize;
            public float Pad0;
            public float Pad1;
            public Vector4 OriginSize;
            public Vector4 CamPos;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct VolumePush
        {
            public Matrix4 InvViewProj;
            public Vector4 OriginSize;
            public Vector4 CamPos;
            public Vector4 RainDirTime;
            public Vector4 LightHaze;
        }
    }
}
