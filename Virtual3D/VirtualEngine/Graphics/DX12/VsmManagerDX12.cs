// VsmManagerDX12 — DX12 port of VulkanVsmManager (see Virtual3D.Draw.VulkanVsmManager).
//
// All CPU-side page-table/demand/LRU logic is a line-for-line port of VulkanVsmManager and
// must be kept behaviorally identical. Only the GPU resource layer differs. Shared CPU-facing
// structs (VsmSettings, VsmPageEntry, VsmLightDesc, VsmGlobalsGpu, VsmPointFace, VsmDirtyTile,
// VsmPageFlags, VsmGpuLayout, VsmCasterCulling) live in Virtual3D.Draw and are reused as-is —
// they are NOT redefined here.
//
// Vulkan-only bits intentionally adapted for DX12:
//   - Image/DeviceMemory/ImageView/ImageLayout (VkImage + manual VkDeviceMemory alloc/bind) are
//     replaced by a single HAL `Texture` (DepthAtlas) created via GraphicsAPIDX12.CreateTexture.
//     TextureDX12 already allocates its own committed GPU memory, so there is no separate
//     "DepthAtlasMemory" field, and no manual ImageView creation — DepthAtlasDsv/DepthAtlasSrv
//     are just the texture's DefaultView (DSV) and SampledView (SRV) since the texture is
//     created with DepthStencil|Sampled usage.
//   - There is no "DepthAtlasLayout" field/tracking here: DX12 resource-state transitions
//     (DEPTH_WRITE <-> shader-read) are the raster manager's responsibility via
//     CommandBuffer.TransitionTexture(DepthAtlas, ...), mirroring how VulkanRasterManager.Vsm.cs
//     (not VulkanVsmManager) owns image-layout transitions for the Vulkan path.
//   - VulkanBuffer (VkBuffer + VkDeviceMemory, host-visible+coherent) is replaced by the HAL
//     `GPUBuffer` abstraction. LightDescBuffer/GlobalsBuffer/PointFaceBuffer are CPU-write/GPU-read
//     only, so they stay GPUBufferUsage.Vertex + GPUMemoryUsage.HostVisible (UPLOAD heap,
//     persistently mapped) exactly like the original design — GPUBuffer.MappedData is a
//     persistent host pointer exactly like VulkanBuffer.MappedData for these three buffers.
//   - PageTableBuffer/DemandBuffer are different: the GPU mark compute pass must UAV-write
//     (InterlockedOr demand bits, set the VSM_FLAG_REQUEST page-table bit), and D3D12 UPLOAD-heap
//     resources can never be UAV targets. So these two are GPUBufferUsage.Storage +
//     GPUMemoryUsage.DeviceLocal (DEFAULT heap, ALLOW_UNORDERED_ACCESS, not host-mapped).
//     CPU-side page-table/demand logic is instead kept authoritative in two managed arrays —
//     `_pageTableCpu` (already existed) and `_demandCpu` (new) — and the DeviceLocal GPU buffers
//     are synced explicitly:
//       * UploadPageTable()/UploadDemand() (or the combined UploadCpuTablesForMark()) push
//         `_pageTableCpu`/`_demandCpu` to the GPU buffers via GPUBuffer.Write, which internally
//         stages through a temporary UPLOAD buffer + CopyBufferRegion for DeviceLocal
//         destinations (see GPUBufferDX12.Write) — call this before dispatching the mark pass.
//       * PullGpuMarkResults() copies the GPU buffers into small internal READBACK-heap
//         resources (plain committed ID3D12Resource — GPUMemoryUsage has no Readback option,
//         so these are managed directly here with Silk.NET.Direct3D12, mirroring the raw
//         resource-creation style already used by GPUBufferDX12/TextureDX12) and OR-merges the
//         VSM_FLAG_REQUEST bits / demand words into `_pageTableCpu`/`_demandCpu`. It is called
//         automatically from BeginFrame() (see call-order notes below) and is also safe to call
//         again manually — it only ORs, never clobbers, CPU-side state.
//     All other CPU logic (ProcessPageRequests, RequestPageCpu, EvictLruInSlot, counters, etc.)
//     now reads/writes `_pageTableCpu`/`_demandCpu` directly (via `fixed` pointers where the
//     original code used raw pointers into VulkanBuffer/GPUBuffer.MappedData) instead of the
//     buffers' MappedData, since PageTableBuffer/DemandBuffer are no longer host-mapped.
//   - VkSampler is replaced by the HAL `Sampler` created via GraphicsAPIDX12.CreateSampler.
//   - No unsafe Vulkan struct interop (ImageCreateInfo, MemoryAllocateInfo, SamplerCreateInfo,
//     etc.) — TextureDesc/SamplerDesc HAL structs are used instead.
//
// APIs the raster manager (RasterManagerDX12) will need to call, mirroring
// VulkanRasterManager.Vsm.cs 1:1:
//   - Construct with `new VsmManagerDX12(_api)`, call EnsureResources(...) once per frame
//     (same signature/semantics as VulkanVsmManager.EnsureResources).
//   - Bind PageTableBuffer/LightDescBuffer/GlobalsBuffer/PointFaceBuffer/DemandBuffer into the
//     VSM mark-pass compute descriptor set and the deferred-lighting shadow descriptor set via
//     DescriptorWrite { Type = DescriptorType.StorageBuffer, Buffer = ..., StructureStride = ... }
//     — this replaces the existing EnsureVsmStubs() placeholder buffers in
//     RasterManagerDX12.ShadowsIbl.cs (bindings 2/3/5/6 = page/light/globals/pointface, binding 4
//     = DepthAtlasSrv + DepthSampler as a CombinedImageSampler), exactly like
//     UpdateVsmMarkDescriptors/UpdateVsmShadowDescriptors do for Vulkan.
//   - Call cmd.TransitionTexture(vsm.DepthAtlas, ResourceState.X, ResourceState.Y) around the
//     VSM tile raster pass (DepthAttachment while rendering dirty tiles, ShaderRead otherwise) —
//     DX12 equivalent of TransitionTrackedLayout(...DepthAtlasImage...DepthAtlasLayout...) in the
//     Vulkan path. Bind DepthAtlasDsv as the depth attachment (RenderAttachment.View) when
//     recording the tile raster pass.
//   - Per-frame call order is mostly unchanged from Vulkan, with one DX12-only addition:
//     BeginFrame (internally calls PullGpuMarkResults() — merges last frame's GPU mark-pass
//     writes into _pageTableCpu/_demandCpu before any CPU demand is (re-)computed this frame)
//     -> BeginLightLayout -> ConfigureLightPoint/ConfigureLight2D per light -> FinalizeLightLayout
//     -> EnsurePageDemandForActiveLights -> DemandPagesFromSceneGeometry ->
//     DemandAllPointFacePages -> DemandPagesForDynamicShadowCasters -> UploadLightTablesOnly ->
//     CommitResolveLayoutSnapshot -> UploadCpuTablesForMark() [DX12-only: pushes
//     _pageTableCpu/_demandCpu to the DeviceLocal GPU buffers] -> (dispatch mark pass, once
//     wired: raster manager must transition PageTableBuffer/DemandBuffer to UNORDERED_ACCESS
//     before dispatch and back to COMMON afterward — D3D12 buffers do not implicitly decay out
//     of UAV state) -> ProcessPageRequests -> FlushPageTableIfDirty -> (raster dirty tiles) ->
//     MarkPagesRasterized(DirtyTiles) -> FlushPageTableIfDirty -> CommitSlotRasterCache ->
//     ClearDemand (clears _demandCpu and uploads the cleared buffer) -> ClearDirtyFlags.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D12;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.ECS;
using Virtual3D.World;
using Light3DType = Virtual3D.World.Light3DType;

namespace Virtual3D.Graphics.DX12
{
    public sealed unsafe class VsmManagerDX12 : IDisposable
    {
        private readonly GraphicsAPIDX12 _api;

        public Texture DepthAtlas = null!;
        public TextureView DepthAtlasDsv = null!;
        public TextureView DepthAtlasSrv = null!;

        public GPUBuffer PageTableBuffer = null!;
        public GPUBuffer DemandBuffer = null!;
        public GPUBuffer LightDescBuffer = null!;
        public GPUBuffer GlobalsBuffer = null!;
        public GPUBuffer PointFaceBuffer = null!;

        public Sampler DepthSampler = null!;

        private VsmPageEntry[] _pageTableCpu = Array.Empty<VsmPageEntry>();
        private uint[] _demandCpu = Array.Empty<uint>();
        private VsmLightDesc[] _lightDescCpu = Array.Empty<VsmLightDesc>();
        private VsmPointFace[] _pointFaceCpu = Array.Empty<VsmPointFace>();
        private uint[] _lruStamp = Array.Empty<uint>();
        private readonly Stack<uint>[] _freePhysTilesPerSlot = new Stack<uint>[VsmSettings.MaxLights];
        private readonly List<VsmDirtyTile> _dirtyTiles = new();
        private readonly Dictionary<int, CachedCasterBounds> _dynamicCasterCache = new();
        private readonly HashSet<int> _dynamicCasterScratch = new();

        private struct CachedCasterBounds
        {
            public Matrix4 WorldMatrix;
            public Vector3 LocalMin;
            public Vector3 LocalMax;
        }
        private readonly List<uint> _changedPageIndices = new();
        private readonly bool[] _lightActive = new bool[VsmSettings.MaxLights];
        private readonly bool[] _slotPrimed = new bool[VsmSettings.MaxLights];
        private readonly Vector3[] _configuredLightPos = new Vector3[VsmSettings.MaxLights];
        private readonly float[] _configuredLightFar = new float[VsmSettings.MaxLights];
        private readonly Vector3[] _lightPos = new Vector3[VsmSettings.MaxLights];
        private readonly float[] _lightFar = new float[VsmSettings.MaxLights];
        private readonly Matrix4[] _lightView = new Matrix4[VsmSettings.MaxLights];
        private readonly Matrix4[] _lightProj = new Matrix4[VsmSettings.MaxLights];
        private readonly uint[] _lightVirtualRes = new uint[VsmSettings.MaxLights];

        // Layout used to resolve page requests from the previous frame's mark pass.
        private readonly bool[] _resolveLightActive = new bool[VsmSettings.MaxLights];
        private readonly VsmLightDesc[] _resolveLightDesc = new VsmLightDesc[VsmSettings.MaxLights];
        private readonly Vector3[] _resolveLightPos = new Vector3[VsmSettings.MaxLights];
        private readonly float[] _resolveLightFar = new float[VsmSettings.MaxLights];
        private readonly Matrix4[] _resolveLightView = new Matrix4[VsmSettings.MaxLights];
        private readonly Matrix4[] _resolveLightProj = new Matrix4[VsmSettings.MaxLights];
        private readonly uint[] _resolveLightVirtualRes = new uint[VsmSettings.MaxLights];
        private readonly VsmPointFace[] _resolvePointFaces = new VsmPointFace[VsmSettings.MaxLights * VsmSettings.PointFaceCount];
        private readonly Matrix4[] _slotLastRasterView = new Matrix4[VsmSettings.MaxLights];
        private readonly Matrix4[] _slotLastRasterProj = new Matrix4[VsmSettings.MaxLights];
        private readonly Vector3[] _slotLastRasterLightPos = new Vector3[VsmSettings.MaxLights];
        private readonly uint[] _slotLastRasterGeometryEpoch = new uint[VsmSettings.MaxLights];
        private readonly bool[] _slotProjectionDirty = new bool[VsmSettings.MaxLights];
        private uint _shadowGeometryEpoch;
        public void SetShadowGeometryEpoch(uint epoch) => _shadowGeometryEpoch = epoch;

        public void CommitSlotRasterCache()
        {
            for (int slot = 0; slot < VsmSettings.MaxLights; slot++)
            {
                if (!_resolveLightActive[slot])
                    continue;

                // Keep projection dirty until every page in the slot has been rasterized
                // (avoids sampling new face matrices against a partially stale atlas).
                if (_slotProjectionDirty[slot] && !IsSlotFullyRasterized(slot))
                    continue;

                _slotLastRasterGeometryEpoch[slot] = _shadowGeometryEpoch;
                _slotLastRasterView[slot] = _resolveLightView[slot];
                _slotLastRasterProj[slot] = _resolveLightProj[slot];
                _slotLastRasterLightPos[slot] = _resolveLightPos[slot];
                _slotProjectionDirty[slot] = false;
            }
        }

        private void MarkSlotProjectionDirty(int slot)
        {
            if (slot < 0 || slot >= VsmSettings.MaxLights)
                return;

            _slotProjectionDirty[slot] = true;
            _slotLastRasterGeometryEpoch[slot] = uint.MaxValue;
        }

        private void ApplyLightConfigurationChange(int slot, Vector3 lightPos, float far, Matrix4 view, Matrix4 proj,
            Light3DType lightType)
        {
            // BeginLightLayout() clears _lightActive before ConfigureLight* runs — use persisted slot state.
            bool wasConfigured = _slotPrimed[slot] || _configuredLightFar[slot] > 0f;
            bool farChanged = wasConfigured && Math.Abs(far - _configuredLightFar[slot]) > 1e-4f;
            bool posChanged = wasConfigured && Vector3.DistanceSquared(lightPos, _configuredLightPos[slot]) > 1e-8f;
            bool viewChanged = wasConfigured && view != _lightView[slot];
            bool projChanged = wasConfigured && proj != _lightProj[slot];

            if (farChanged)
            {
                InvalidateSlotPages(slot);
                _slotPrimed[slot] = false;
            }
            else if (lightType == Light3DType.Point)
            {
                // Point faces are derived from position — only position/proj/far changes matter.
                if (posChanged || projChanged)
                {
                    InvalidateSlotPages(slot);
                    _slotPrimed[slot] = false;
                }
            }
            else if (lightType == Light3DType.Spot)
            {
                if (posChanged || viewChanged || projChanged)
                {
                    InvalidateSlotPages(slot);
                    _slotPrimed[slot] = false;
                }
            }
            else if (viewChanged || projChanged)
            {
                // Directional: frustum follows the camera each frame — invalidate incrementally via mark pass.
                MarkSlotProjectionDirty(slot);
            }
        }

        private bool TrySkipCachedPageRaster(int slot, uint pageIdx, bool wasValid, bool markRequested)
        {
            if (markRequested || _slotProjectionDirty[slot] || !_slotPrimed[slot])
                return false;
            if (!GameRenderer.EnableShadowMapCache || !wasValid)
                return false;
            if (pageIdx >= _pageEverRasterized.Length || !_pageEverRasterized[pageIdx])
                return false;
            if (_slotLastRasterGeometryEpoch[slot] != _shadowGeometryEpoch)
                return false;

            if (_resolveLightDesc[slot].LightType == 0)
            {
                if (_resolveLightPos[slot] != _slotLastRasterLightPos[slot]
                    || _resolveLightProj[slot] != _slotLastRasterProj[slot])
                    return false;
            }
            else if (_resolveLightView[slot] != _slotLastRasterView[slot]
                || _resolveLightProj[slot] != _slotLastRasterProj[slot])
            {
                return false;
            }

            return true;
        }

        private static void TouchPageLru(ref VsmPageEntry entry, uint physTilesXY, uint frameIndex, uint[] lruStamp)
        {
            uint physX = entry.Packed & 0xFFFu;
            uint physY = (entry.Packed >> 12) & 0xFFFu;
            lruStamp[physY * physTilesXY + physX] = frameIndex;
        }

        private bool _resolveLayoutValid;
        private bool _pageTableGpuDirty;
        private bool[] _pageEverRasterized = Array.Empty<bool>();
        private int _activeShadowLightCount;
        private uint _physTilesPerSlot;
        private bool _physPartitionValid;
        private uint _activePageRangeStart;
        private uint _activePageRangeEnd;

        // One point light at 2048 res = 1536 pages (6 faces x 16x16 tiles); allow room for multiple slot refreshes.
        private const int MaxDirtyTilesPerFrame = 8192;

        private uint _frameIndex;
        private uint _pageTableCapacity;
        private uint _demandBitsCapacity;
        private uint _atlasRes;
        private bool _initialized;
        private uint _cachedPagesPerSlotAllocation;
        private uint _cachedVirtualResPointFace;
        private uint _cachedVirtualResDirectional;
        private uint _cachedVirtualResSpot;

        /// <summary>True when both light-descriptor and point-face GPU buffers reflect the current CPU state.</summary>
        private bool _lightDescDirty;
        private bool _pointFacesDirty;

        /// <summary>Pre-allocated per-slot dirty tile budget. Reused each frame to avoid a
        /// heap allocation inside ProcessPageRequests.</summary>
        private readonly int[] _slotDirtyBudget = new int[VsmSettings.MaxLights];

        /// <summary>Per-frame snapshot of the active GPU-mapped page range, copied into heap
        /// memory so that all reads in ProcessPageRequests use cached CPU memory rather than
        /// scattered uncached reads from write-combined GPU-mapped pages.</summary>
        private VsmPageEntry[] _pageTableSnapshot = Array.Empty<VsmPageEntry>();

        /// <summary>True once RequestPageCpu (or anything else) has mutated `_demandCpu` since
        /// the last UploadDemand() call. UploadGpuTables()/ClearDemand() consult this so demand
        /// isn't unnecessarily re-uploaded to the DeviceLocal buffer every frame.</summary>
        private bool _demandGpuDirty;

        // GPU->CPU readback path for PullGpuMarkResults(). PageTableBuffer/DemandBuffer are
        // DeviceLocal (see EnsurePageTableCapacity), so they cannot be host-mapped; instead we
        // copy them into small persistently-mapped READBACK-heap resources after the mark pass
        // runs. GPUMemoryUsage has no Readback option, so these are plain committed
        // ID3D12Resource handles managed directly here (same raw-resource style as
        // GPUBufferDX12/TextureDX12) rather than HAL GPUBuffer instances.
        private ComPtr<ID3D12Resource> _pageTableReadback;
        private void* _pageTableReadbackMapped;
        private ulong _pageTableReadbackBytes;
        private ComPtr<ID3D12Resource> _demandReadback;
        private void* _demandReadbackMapped;
        private ulong _demandReadbackBytes;

        // Host-visible staging for DeviceLocal page/demand uploads. MUST be copied on the
        // in-flight frame command list — never via ExecuteImmediate mid-frame (that resets the
        // shared push-CBV ring and corrupts already-recorded vis/resolve draws).
        private GPUBuffer? _pageTableUpload;
        private GPUBuffer? _demandUpload;
        private bool _markReadbackPending;

        public IReadOnlyList<VsmDirtyTile> DirtyTiles => _dirtyTiles;
        public uint AtlasRes => _atlasRes;

        /// <summary>Set when the depth atlas is (re)created; raster manager must clear then reset.</summary>
        public bool AtlasNeedsClear { get; set; }

        /// <summary>True when every currently active shadow slot has been fully rasterized at least once.</summary>
        public bool AllSlotsPrimed
        {
            get
            {
                for (int i = 0; i < VsmSettings.MaxLights; i++)
                    if (_lightActive[i] && !_slotPrimed[i]) return false;
                return true;
            }
        }

        /// <summary>True when any active shadow slot has a stale projection that needs re-rasterization.</summary>
        public bool AnySlotProjectionDirty
        {
            get
            {
                for (int i = 0; i < VsmSettings.MaxLights; i++)
                    if (_lightActive[i] && _slotProjectionDirty[i]) return true;
                return false;
            }
        }

        public VsmManagerDX12(GraphicsAPIDX12 api)
        {
            _api = api;
            for (int i = 0; i < _freePhysTilesPerSlot.Length; i++)
                _freePhysTilesPerSlot[i] = new Stack<uint>();
        }

        public void EnsureResources(int renderWidth, int renderHeight, int shadowLightCount, uint pagesPerShadowLight)
        {
            uint slotPages = VsmSettings.PagesPerSlotAllocation;
            if (_initialized && (slotPages != _cachedPagesPerSlotAllocation
                || VsmSettings.VirtualResPointFace != _cachedVirtualResPointFace
                || VsmSettings.VirtualResDirectional != _cachedVirtualResDirectional
                || VsmSettings.VirtualResSpot != _cachedVirtualResSpot))
            {
                InvalidateVirtualLayout();
            }

            _cachedPagesPerSlotAllocation = slotPages;
            _cachedVirtualResPointFace = VsmSettings.VirtualResPointFace;
            _cachedVirtualResDirectional = VsmSettings.VirtualResDirectional;
            _cachedVirtualResSpot = VsmSettings.VirtualResSpot;

            VsmSettings.AutoConfigureAtlas(renderWidth, renderHeight, shadowLightCount, pagesPerShadowLight);
            if (VsmSettings.EnableAutoAtlas && pagesPerShadowLight >= VsmSettings.PagesPerPointLight()
                && VsmSettings.PhysicalAtlasRes < 4096u)
            {
                VsmSettings.PhysicalAtlasRes = 4096u;
            }
            uint atlasRes = VsmSettings.PhysicalAtlasRes;
            int lights = Math.Max(shadowLightCount, 0);
            // Always keep the active-light count in sync — including the first EnsureResources
            // call before _initialized flips true (otherwise FinalizeLightLayout sees 0→N and
            // wipes page state mid-prepare).
            if (lights != _activeShadowLightCount)
            {
                bool wasInit = _initialized;
                _activeShadowLightCount = lights;
                if (wasInit)
                {
                    InitPhysTilePartition(Math.Max(1, lights));
                    InvalidateAllPageEntries();
                    Array.Clear(_slotPrimed);
                    Array.Clear(_pageEverRasterized);
                }
            }

            if (!_initialized || atlasRes != _atlasRes)
            {
                bool wasInitialized = _initialized;
                DestroyGpuResources();
                _atlasRes = atlasRes;
                CreateDepthAtlas(_atlasRes);
                CreateSampler();
                // New depth resource starts undefined — raster manager must clear before LoadOp.Load tiles.
                AtlasNeedsClear = true;
                if (wasInitialized)
                    ResetPhysicalPool();
            }

            EnsurePageTableCapacity();
            if (!_initialized)
            {
                CreateBuffers();
                if (DepthSampler == null)
                    CreateSampler();
                ResetPhysicalPool();
                AtlasNeedsClear = true;
                _initialized = true;
            }

            UploadGlobals();
        }

        /// <summary>Drop all resident pages when virtual layout settings change (e.g. point-face resolution).</summary>
        public void InvalidateVirtualLayout()
        {
            if (!_initialized)
                return;

            InvalidateAllPageEntries();
            Array.Clear(_slotPrimed);
            if (_pageEverRasterized.Length > 0)
                Array.Clear(_pageEverRasterized);
            for (int i = 0; i < _slotProjectionDirty.Length; i++)
                _slotProjectionDirty[i] = false;
            _resolveLayoutValid = false;
            ResetPhysicalPool();
            ClearDemand();
        }

        private void EnsurePageTableCapacity()
        {
            uint cap = VsmSettings.MaxPageTableEntries;
            if (_pageTableCapacity == cap) return;

            _pageTableCapacity = cap;
            _demandBitsCapacity = (cap + 31) / 32;
            _pageTableCpu = new VsmPageEntry[cap];
            _demandCpu = new uint[_demandBitsCapacity];
            _pageEverRasterized = new bool[cap];
            _lightDescCpu = new VsmLightDesc[VsmSettings.MaxLights];
            _pointFaceCpu = new VsmPointFace[VsmSettings.MaxLights * VsmSettings.PointFaceCount];

            PageTableBuffer?.Dispose();
            DemandBuffer?.Dispose();
            LightDescBuffer?.Dispose();
            GlobalsBuffer?.Dispose();
            PointFaceBuffer?.Dispose();

            // PageTableBuffer/DemandBuffer must be UAV-writable by the GPU mark compute pass, so
            // they live on the DEFAULT heap (DeviceLocal) rather than UPLOAD (HostVisible). CPU
            // logic reads/writes the `_pageTableCpu`/`_demandCpu` mirrors instead of MappedData;
            // see UploadPageTable/UploadDemand/PullGpuMarkResults for the explicit GPU sync.
            PageTableBuffer = _api.CreateBuffer(cap * 16u, GPUBufferUsage.Storage, GPUMemoryUsage.DeviceLocal);

            DemandBuffer = _api.CreateBuffer(_demandBitsCapacity * sizeof(uint), GPUBufferUsage.Storage, GPUMemoryUsage.DeviceLocal);

            // LightDesc/Globals/PointFace are CPU-write/GPU-read only (never UAV-written), so they
            // can stay on the UPLOAD heap and keep using the persistent MappedData pointer.
            LightDescBuffer = _api.CreateBuffer((ulong)VsmGpuLayout.LightDescBufferBytes, GPUBufferUsage.Vertex, GPUMemoryUsage.HostVisible);

            GlobalsBuffer = _api.CreateBuffer((ulong)Marshal.SizeOf<VsmGlobalsGpu>(), GPUBufferUsage.Vertex, GPUMemoryUsage.HostVisible);

            PointFaceBuffer = _api.CreateBuffer((ulong)(_pointFaceCpu.Length * Marshal.SizeOf<VsmPointFace>()), GPUBufferUsage.Vertex, GPUMemoryUsage.HostVisible);

            CreateReadback(ref _pageTableReadback, ref _pageTableReadbackMapped, ref _pageTableReadbackBytes, cap * 16UL);
            CreateReadback(ref _demandReadback, ref _demandReadbackMapped, ref _demandReadbackBytes, (ulong)_demandBitsCapacity * sizeof(uint));

            _pageTableUpload?.Dispose();
            _demandUpload?.Dispose();
            _pageTableUpload = _api.CreateBuffer(cap * 16u, GPUBufferUsage.Staging, GPUMemoryUsage.HostVisible);
            _demandUpload = _api.CreateBuffer(_demandBitsCapacity * sizeof(uint), GPUBufferUsage.Staging, GPUMemoryUsage.HostVisible);

            _pageTableGpuDirty = true;
            _demandGpuDirty = true;
            _lightDescDirty = true;
            _pointFacesDirty = true;
            _markReadbackPending = false;
        }

        /// <summary>Creates (or recreates) a persistently-mapped committed resource on the
        /// READBACK heap, used by PullGpuMarkResults() to copy DeviceLocal GPU-buffer contents
        /// back to the CPU. READBACK-heap resources must always stay in COPY_DEST state and can
        /// be Map()'d for the lifetime of the resource.</summary>
        private void CreateReadback(ref ComPtr<ID3D12Resource> resource, ref void* mapped, ref ulong currentBytes, ulong sizeBytes)
        {
            DisposeReadback(ref resource, ref mapped, ref currentBytes);
            sizeBytes = Math.Max(1UL, sizeBytes);

            var heapProps = new HeapProperties { Type = HeapType.HeapTypeReadback };
            var resourceDesc = new ResourceDesc
            {
                Dimension = ResourceDimension.ResourceDimensionBuffer,
                Alignment = 0,
                Width = sizeBytes,
                Height = 1,
                DepthOrArraySize = 1,
                MipLevels = 1,
                Format = Silk.NET.DXGI.Format.FormatUnknown,
                SampleDesc = new Silk.NET.DXGI.SampleDesc(1, 0),
                Layout = TextureLayout.TextureLayoutRowMajor,
                Flags = ResourceFlags.ResourceFlagNone
            };

            int hr = _api.Device.CreateCommittedResource(&heapProps, HeapFlags.HeapFlagNone, &resourceDesc,
                ResourceStates.ResourceStateCopyDest, null, out resource);
            SilkMarshal.ThrowHResult(hr);

            void* ptr = null;
            resource.Handle->Map(0, (Silk.NET.Direct3D12.Range*)null, &ptr);
            mapped = ptr;
            currentBytes = sizeBytes;
        }

        private static void DisposeReadback(ref ComPtr<ID3D12Resource> resource, ref void* mapped, ref ulong currentBytes)
        {
            if (resource.Handle != null)
            {
                if (mapped != null)
                    resource.Handle->Unmap(0, (Silk.NET.Direct3D12.Range*)null);
                resource.Dispose();
            }
            resource = default;
            mapped = null;
            currentBytes = 0;
        }

        private void CreateDepthAtlas(uint res)
        {
            DepthAtlas = _api.CreateTexture(new TextureDesc
            {
                Width = res,
                Height = res,
                Depth = 1,
                MipLevels = 1,
                ArrayLayers = 1,
                Format = GPUFormat.D32Sfloat,
                Usage = TextureUsage.DepthStencil | TextureUsage.Sampled | TextureUsage.TransferDst,
                Dimension = TextureDimension.Tex2D
            });
            // TextureDX12 already creates a full-resource DSV as its DefaultView (DepthStencil
            // usage) and a full-resource SRV as its SampledView (Sampled usage combined with an
            // attachment usage) — no separate CreateTextureView call needed for the whole-atlas
            // views used here.
            DepthAtlasDsv = DepthAtlas.DefaultView;
            DepthAtlasSrv = DepthAtlas.SampledView;
        }

        private void CreateBuffers() { /* created in EnsurePageTableCapacity */ }

        private void CreateSampler()
        {
            DepthSampler = _api.CreateSampler(new SamplerDesc
            {
                MagFilter = FilterMode.Nearest,
                MinFilter = FilterMode.Nearest,
                MipFilter = FilterMode.Nearest,
                AddressU = AddressMode.ClampToEdge,
                AddressV = AddressMode.ClampToEdge,
                AddressW = AddressMode.ClampToEdge
            });
        }

        public void ResetPhysicalPool()
        {
            uint total = VsmSettings.PhysicalTilesXY * VsmSettings.PhysicalTilesXY;
            _lruStamp = new uint[total];
            for (uint i = 0; i < total; i++)
                _lruStamp[i] = 0;

            InitPhysTilePartition(Math.Max(1, _activeShadowLightCount));

            Array.Clear(_pageTableCpu);
            for (int i = 0; i < _lightActive.Length; i++)
                _lightActive[i] = false;

            Array.Clear(_slotPrimed);
            _resolveLayoutValid = false;
            _pageTableGpuDirty = true;
            _lightDescDirty = true;
            _pointFacesDirty = true;
            Array.Clear(_pageEverRasterized);
            ClearDemand();
        }

        /// <summary>Call after all shadow lights are configured for the frame.</summary>
        public void FinalizeLightLayout()
        {
            int n = 0;
            for (int i = 0; i < VsmSettings.MaxLights; i++)
            {
                if (_lightActive[i]) n++;
            }

            // Repartition when light count changes OR an active ShadowMapIdx was never given a tile pool
            // (dense 0..N-1 init misses sparse slots when CSM owns index 0 and a point is at 1).
            bool needRepartition = n != _activeShadowLightCount;
            if (!needRepartition)
            {
                for (int i = 0; i < VsmSettings.MaxLights; i++)
                {
                    if (!_lightActive[i]) continue;
                    if (_freePhysTilesPerSlot[i].Count == 0 && !_slotPrimed[i])
                    {
                        needRepartition = true;
                        break;
                    }
                }
            }

            if (needRepartition)
            {
                _activeShadowLightCount = Math.Max(1, n);
                InitPhysTilePartition(_activeShadowLightCount);
                InvalidateAllPageEntries();
                Array.Clear(_slotPrimed);
                Array.Clear(_pageEverRasterized);
            }
        }

        private readonly uint[] _physTileBasePerSlot = new uint[VsmSettings.MaxLights];

        private void InitPhysTilePartition(int activeLights)
        {
            activeLights = Math.Max(1, activeLights);
            uint total = VsmSettings.PhysicalTilesXY * VsmSettings.PhysicalTilesXY;

            for (int s = 0; s < VsmSettings.MaxLights; s++)
            {
                _freePhysTilesPerSlot[s].Clear();
                _physTileBasePerSlot[s] = 0;
            }

            // Partition by actual ShadowMapIdx slots (sparse when CSM owns low indices).
            var slots = new List<int>(activeLights);
            for (int s = 0; s < VsmSettings.MaxLights; s++)
            {
                if (_lightActive[s] || _resolveLightActive[s])
                    slots.Add(s);
            }
            if (slots.Count == 0)
            {
                for (int s = 0; s < activeLights; s++)
                    slots.Add(s);
            }

            _physTilesPerSlot = Math.Max(1u, total / (uint)slots.Count);
            for (int i = 0; i < slots.Count; i++)
            {
                int s = slots[i];
                uint baseIdx = (uint)i * _physTilesPerSlot;
                _physTileBasePerSlot[s] = baseIdx;
                for (uint t = 0; t < _physTilesPerSlot && baseIdx + t < total; t++)
                    _freePhysTilesPerSlot[s].Push(baseIdx + t);
            }

            _physPartitionValid = true;
        }

        private void InvalidateAllPageEntries()
        {
            // `_pageTableCpu` is the sole authoritative copy now (PageTableBuffer is DeviceLocal,
            // not host-mapped); `_pageTableGpuDirty` ensures the next UploadPageTable() call
            // pushes the active range to the GPU buffer before it's needed.
            for (int i = 0; i < _pageTableCpu.Length; i++)
                _pageTableCpu[i].Packed &= 0x00FFFFFFu;

            _pageTableGpuDirty = true;
            _lightDescDirty = true;
            _pointFacesDirty = true;
        }

        private void InvalidateSlotPages(int slot)
        {
            if (slot < 0 || slot >= VsmSettings.MaxLights) return;

            uint pageBase = PageTableBaseForSlot(slot);
            uint pageCount = _lightDescCpu[slot].PageCount;
            if (pageCount == 0)
                pageCount = VsmSettings.PagesPerSlotAllocation;

            uint physTilesXY = VsmSettings.PhysicalTilesXY;
            uint slotPhysBase = _physTileBasePerSlot[slot];
            uint slotPhysEnd = slotPhysBase + _physTilesPerSlot;

            for (uint i = 0; i < pageCount; i++)
            {
                uint pageIdx = pageBase + i;
                if (pageIdx >= _pageTableCapacity) continue;

                ref var entry = ref _pageTableCpu[pageIdx];
                bool wasValid = (entry.Packed & (uint)VsmPageFlags.Valid) != 0;
                if (wasValid && _physPartitionValid)
                {
                    uint physX = entry.Packed & 0xFFFu;
                    uint physY = (entry.Packed >> 12) & 0xFFFu;
                    uint physIdx = physY * physTilesXY + physX;
                    if (physIdx >= slotPhysBase && physIdx < slotPhysEnd)
                        _freePhysTilesPerSlot[slot].Push(physIdx);
                }

                entry.Packed &= 0x00FFFFFFu;
                if (pageIdx < _pageEverRasterized.Length)
                    _pageEverRasterized[pageIdx] = false;
            }

            _pageTableGpuDirty = true;
            _slotLastRasterGeometryEpoch[slot] = uint.MaxValue;
            _slotProjectionDirty[slot] = true;
        }

        private bool SlotGeometryChanged(int slot, Vector3 pos, float far)
        {
            return Vector3.DistanceSquared(pos, _configuredLightPos[slot]) > 1e-8f
                || Math.Abs(far - _configuredLightFar[slot]) > 1e-4f;
        }

        private void RememberSlotGeometry(int slot, Vector3 pos, float far)
        {
            _configuredLightPos[slot] = pos;
            _configuredLightFar[slot] = far;
        }

        public void BeginFrame(uint frameIndex)
        {
            _frameIndex = frameIndex;
            _dirtyTiles.Clear();
            // Pull the previous mark-pass dispatch's GPU writes into _pageTableCpu/_demandCpu
            // before any of this frame's CPU-side demand (ConfigureLight*/Demand*) is computed,
            // matching the Vulkan latency where ProcessPageRequests observes the prior frame's
            // mark results. PullGpuMarkResults only ORs bits in, so calling it here can never
            // discard CPU-side state.
            PullGpuMarkResults();
            UploadGlobals();
        }

        public void CommitResolveLayoutSnapshot()
        {
            Array.Copy(_lightActive, _resolveLightActive, VsmSettings.MaxLights);
            Array.Copy(_lightDescCpu, _resolveLightDesc, VsmSettings.MaxLights);
            Array.Copy(_lightPos, _resolveLightPos, VsmSettings.MaxLights);
            Array.Copy(_lightFar, _resolveLightFar, VsmSettings.MaxLights);
            Array.Copy(_lightView, _resolveLightView, VsmSettings.MaxLights);
            Array.Copy(_lightProj, _resolveLightProj, VsmSettings.MaxLights);
            Array.Copy(_lightVirtualRes, _resolveLightVirtualRes, VsmSettings.MaxLights);
            Array.Copy(_pointFaceCpu, _resolvePointFaces, _pointFaceCpu.Length);
            _resolveLayoutValid = true;
            UpdateActivePageRangeFromResolveLayout();
        }

        private void UpdateActivePageRangeFromResolveLayout()
        {
            _activePageRangeStart = uint.MaxValue;
            _activePageRangeEnd = 0;
            for (int slot = 0; slot < VsmSettings.MaxLights; slot++)
            {
                if (!_resolveLightActive[slot]) continue;
                ref var ld = ref _resolveLightDesc[slot];
                if (ld.PageCount == 0) continue;
                _activePageRangeStart = Math.Min(_activePageRangeStart, ld.PageTableBase);
                _activePageRangeEnd = Math.Max(_activePageRangeEnd, ld.PageTableBase + ld.PageCount);
            }

            if (_activePageRangeEnd < _activePageRangeStart)
            {
                _activePageRangeStart = 0;
                _activePageRangeEnd = 0;
            }
        }

        private static uint DemandMaskForRangeWord(uint wordIndex, uint rangeStart, uint rangeEnd)
        {
            uint wordBase = wordIndex << 5;
            if (rangeEnd <= wordBase || rangeStart >= wordBase + 32)
                return 0;

            uint startBit = Math.Max(rangeStart, wordBase) - wordBase;
            uint endBit = Math.Min(rangeEnd, wordBase + 32) - wordBase;
            if (endBit <= startBit)
                return 0;

            uint mask = endBit >= 32 ? uint.MaxValue : ((1u << (int)endBit) - 1u);
            if (startBit > 0)
                mask &= uint.MaxValue << (int)startBit;
            return mask;
        }

        private static uint PageTableBaseForSlot(int slot) =>
            (uint)slot * VsmSettings.PagesPerSlotAllocation;

        private void UploadGlobals()
        {
            var g = new VsmGlobalsGpu
            {
                PhysicalAtlasRes = _atlasRes,
                PhysicalTilesXY = VsmSettings.PhysicalTilesXY,
                TileSize = VsmSettings.TileSize,
                MaxLights = VsmSettings.MaxLights,
                PageTableCapacity = _pageTableCapacity,
                DemandBitsCapacity = _demandBitsCapacity,
                FrameIndex = _frameIndex,
                Pad0 = GameRenderer.VsmDebugPad0
            };
            GlobalsBuffer.Write(0, &g, (ulong)Marshal.SizeOf<VsmGlobalsGpu>());
        }

        public void ClearDemand()
        {
            if (_demandCpu.Length == 0) return;
            Array.Clear(_demandCpu);
            // Defer GPU upload to UploadCpuTablesForMark(cmd) on the frame command list.
            // Never ExecuteImmediate mid-frame (shared push-CBV ring).
            _demandGpuDirty = true;
        }

        public void BeginLightLayout()
        {
            for (int i = 0; i < _lightActive.Length; i++)
            {
                _lightActive[i] = false;
                _lightDescCpu[i].PageCount = 0;
            }
        }

        /// <summary>Mark light descriptor and point-face GPU tables as needing re-upload next frame.</summary>
        public void InvalidateLightTables()
        {
            _lightDescDirty = true;
            _pointFacesDirty = true;
        }

        public void ConfigureLight2D(int slot, Light3DType type, Matrix4 view, Matrix4 proj,
            in ELight light, Vector3 lightPos, float far)
        {
            if (slot < 0 || slot >= VsmSettings.MaxLights) return;

            ApplyLightConfigurationChange(slot, lightPos, far, view, proj, type);

            uint virtualRes = VsmSettings.VirtualResForLightType(type);
            uint tilesXY = VsmSettings.VirtualTilesXY(virtualRes);
            uint pageCount = VsmSettings.PageCountForLight(type);
            uint pageBase = PageTableBaseForSlot(slot);
            if (pageBase + pageCount > _pageTableCapacity)
            {
                throw new InvalidOperationException(
                    $"[VSM-DX12] Page table overflow for light slot {slot}; increase MaxPageTableEntries " +
                    $"(capacity={_pageTableCapacity}).");
            }

            _lightActive[slot] = true;
            _lightPos[slot] = lightPos;
            _lightFar[slot] = far;
            _lightView[slot] = view;
            _lightProj[slot] = proj;
            _lightVirtualRes[slot] = virtualRes;
            _lightDescDirty = true;

            uint lightType = type == Light3DType.Directional ? 1u : 2u;
            // Terrain (especially noise) is a worst-case receiver for self-shadow acne.
            // Scale bias by virtual resolution: lower-res virtual maps need more bias to
            // avoid repeating alias/acne bands across large slopes.
            float resScale = 2048f / Math.Max(virtualRes, 256u);
            float depthBias = 0.00025f * resScale;
            float slopeBias = 0.00008f * resScale;
            _lightDescCpu[slot] = new VsmLightDesc
            {
                ShadowView = view,
                ShadowProj = proj,
                ClipPlanes = Vector4.Zero,
                LightType = lightType,
                PageTableBase = pageBase,
                PageCount = pageCount,
                VirtualTilesXY = tilesXY,
                PagesPerFace = pageCount,
                LightPos = lightPos,
                Range = far,
                SourceRadius = Math.Max(0f, light.SourceRadius),
                PointFaceBase = (uint)slot * VsmSettings.PointFaceCount,
                DepthBias = depthBias,
                SlopeBias = slopeBias
            };
            RememberSlotGeometry(slot, lightPos, far);
        }

        public void ConfigureLightPoint(int slot, Vector3 lightPos, float far, float sourceRadius, Matrix4 proj,
            Matrix4[] faceViews)
        {
            if (slot < 0 || slot >= VsmSettings.MaxLights) return;

            ApplyLightConfigurationChange(slot, lightPos, far, faceViews[0], proj, Light3DType.Point);

            // DX12's 2048 (16x16 pages/face) path currently exhibits page-row depth
            // corruption on receivers, while 1024 and below are stable. Keep the user-facing
            // Ultra tier above High without entering that broken layout. This is DX12-only;
            // Vulkan retains the full configured 2048 resolution.
            uint virtualRes = Math.Min(VsmSettings.VirtualResPointFace, 1536u);
            uint tilesXY = VsmSettings.VirtualTilesXY(virtualRes);
            uint pagesPerFace = VsmSettings.PagesPer2DLight(virtualRes);
            uint pageCount = VsmSettings.PointFaceCount * pagesPerFace;
            uint pageBase = PageTableBaseForSlot(slot);
            if (pageBase + pageCount > _pageTableCapacity)
            {
                throw new InvalidOperationException(
                    $"[VSM-DX12] Page table overflow for point light slot {slot}: " +
                    $"pageBase={pageBase}, pageCount={pageCount}, capacity={_pageTableCapacity}.");
            }

            _lightActive[slot] = true;
            _lightPos[slot] = lightPos;
            _lightFar[slot] = far;
            _lightView[slot] = faceViews[0];
            _lightProj[slot] = proj;
            _lightVirtualRes[slot] = virtualRes;
            _lightDescDirty = true;
            _pointFacesDirty = true;

            uint faceBase = (uint)slot * VsmSettings.PointFaceCount;
            for (int f = 0; f < 6; f++)
            {
                _pointFaceCpu[faceBase + f] = new VsmPointFace
                {
                    View = faceViews[f],
                    Proj = proj
                };
            }

            _lightDescCpu[slot] = new VsmLightDesc
            {
                ShadowView = faceViews[0],
                ShadowProj = proj,
                LightType = 0,
                PageTableBase = pageBase,
                PageCount = pageCount,
                VirtualTilesXY = tilesXY,
                PagesPerFace = pagesPerFace,
                LightPos = lightPos,
                Range = far,
                SourceRadius = Math.Max(0f, sourceRadius),
                PointFaceBase = faceBase,
                DepthBias = 0.002f,
                SlopeBias = 0.0002f
            };
            RememberSlotGeometry(slot, lightPos, far);
        }

        /// <summary>
        /// Prime each light slot once when the atlas can hold all pages; otherwise bootstrap.
        /// Incremental mark + scene geometry handle updates after priming.
        /// </summary>
        public void EnsurePageDemandForActiveLights()
        {
            if (_demandCpu.Length == 0 || _pageTableCpu.Length == 0)
                return;

            uint physTiles = VsmSettings.PhysicalTilesXY * VsmSettings.PhysicalTilesXY;
            uint pagesNeeded = 0;
            for (int slot = 0; slot < VsmSettings.MaxLights; slot++)
            {
                if (!_lightActive[slot]) continue;
                pagesNeeded += _lightDescCpu[slot].PageCount;
            }

            if (pagesNeeded == 0) return;

            if (pagesNeeded > physTiles)
            {
                EngineDiagnostics.LogVerbose(
                    $"[VSM] Atlas too small ({physTiles} tiles, need {pagesNeeded}). Grow PhysicalAtlasRes in render settings.");
            }

            for (int slot = 0; slot < VsmSettings.MaxLights; slot++)
            {
                if (!_lightActive[slot]) continue;
                if (_slotPrimed[slot] && IsSlotFullyRasterized(slot)) continue;
                DemandAllPagesForSlot(slot);
                if (IsSlotFullyRasterized(slot))
                    _slotPrimed[slot] = true;
            }
        }

        private bool IsSlotFullyRasterized(int slot)
        {
            if (!_lightActive[slot]) return true;

            ref var ld = ref _lightDescCpu[slot];
            if (ld.PageCount == 0) return false;

            for (uint i = 0; i < ld.PageCount; i++)
            {
                uint pageIdx = ld.PageTableBase + i;
                if (pageIdx >= _pageEverRasterized.Length || !_pageEverRasterized[pageIdx])
                    return false;
            }

            return true;
        }

        private void DemandAllPagesForSlot(int slot)
        {
            ref var ld = ref _lightDescCpu[slot];
            uint tilesXY = ld.VirtualTilesXY;

            if (ld.LightType == 0)
            {
                for (uint face = 0; face < VsmSettings.PointFaceCount; face++)
                {
                    uint faceBase = ld.PageTableBase + face * ld.PagesPerFace;
                    for (uint ty = 0; ty < tilesXY; ty++)
                        for (uint tx = 0; tx < tilesXY; tx++)
                            RequestPageIfNeedsRaster(faceBase + ty * tilesXY + tx);
                }
            }
            else
            {
                for (uint ty = 0; ty < tilesXY; ty++)
                    for (uint tx = 0; tx < tilesXY; tx++)
                        RequestPageIfNeedsRaster(ld.PageTableBase + ty * tilesXY + tx);
            }
        }

        /// <summary>
        /// Refresh every resident point-light face page each frame so depth never goes stale.
        /// Multi-tile (>128) point lights otherwise rely on incremental demand, which leaves
        /// pages holding shallow depth from a lower light position → tile-sized dark blocks that
        /// only clear on a full atlas rebuild (viewport resize). Re-demanding all tiles per face
        /// keeps the atlas current, matching the single-tile (128) path that always worked.
        /// </summary>
        public void DemandAllPointFacePages()
        {
            if (_demandCpu.Length == 0) return;

            for (int slot = 0; slot < VsmSettings.MaxLights; slot++)
            {
                if (!_lightActive[slot]) continue;
                ref var ld = ref _lightDescCpu[slot];
                if (ld.LightType != 0) continue;

                // For a primed, stationary point light the GPU mark pass accurately marks which
                // face tiles are needed. Re-demanding all tiles every frame is redundant and
                // generates unnecessary page-processing work. Only force-demand when the light
                // has moved or the slot hasn't been fully rasterized yet.
                if (_slotPrimed[slot] && !_slotProjectionDirty[slot]) continue;

                uint tilesXY = ld.VirtualTilesXY;
                for (uint face = 0; face < VsmSettings.PointFaceCount; face++)
                {
                    uint faceBase = ld.PageTableBase + face * ld.PagesPerFace;
                    for (uint ty = 0; ty < tilesXY; ty++)
                        for (uint tx = 0; tx < tilesXY; tx++)
                            RequestPageCpu(faceBase + ty * tilesXY + tx);
                }
            }
        }

        /// <summary>
        /// Seed pages so shadow sampling can resolve via mip fallback (0..2).
        /// Point lights: all mip-1 tiles per cubemap face (16×6) cover the full face
        /// at mip 1/2; mark pass adds mip-0 tiles for fine detail.
        /// </summary>
        public void EnsureBootstrapPageDemand()
        {
            if (_demandCpu.Length == 0 || _pageTableCpu.Length == 0)
                return;

            for (int slot = 0; slot < VsmSettings.MaxLights; slot++)
            {
                if (!_lightActive[slot]) continue;
                ref var ld = ref _lightDescCpu[slot];
                uint tilesXY = ld.VirtualTilesXY;

                if (ld.LightType == 0)
                {
                    // Mip-1 tile coordinates map to page indices 0..(tilesXY>>1)-1.
                    uint mip1Tiles = Math.Max(tilesXY >> 1, 1u);
                    for (uint face = 0; face < VsmSettings.PointFaceCount; face++)
                    {
                        uint faceBase = ld.PageTableBase + face * ld.PagesPerFace;
                        for (uint ty = 0; ty < mip1Tiles; ty++)
                        {
                            for (uint tx = 0; tx < mip1Tiles; tx++)
                                RequestPageIfNeedsRaster(faceBase + ty * tilesXY + tx);
                        }
                    }
                }
                else
                {
                    uint mip1Tiles = Math.Max(tilesXY >> 1, 1u);
                    for (uint ty = 0; ty < mip1Tiles; ty++)
                    {
                        for (uint tx = 0; tx < mip1Tiles; tx++)
                            RequestPageIfNeedsRaster(ld.PageTableBase + ty * tilesXY + tx);
                    }
                }
            }
        }

        public uint CountPageRequestFlags()
        {
            if (_pageTableCpu.Length == 0 || _activePageRangeEnd <= _activePageRangeStart)
                return 0;

            uint count = 0;
            fixed (VsmPageEntry* pages = _pageTableCpu)
            {
                for (uint pageIdx = _activePageRangeStart; pageIdx < _activePageRangeEnd; pageIdx++)
                {
                    if ((pages[pageIdx].Packed & (uint)VsmPageFlags.Request) != 0)
                        count++;
                }
            }
            return count;
        }

        public uint CountDemandBits()
        {
            if (_demandCpu.Length == 0 || _activePageRangeEnd <= _activePageRangeStart)
                return 0;

            uint count = 0;
            fixed (uint* demand = _demandCpu)
            {
                uint wordStart = _activePageRangeStart >> 5;
                uint wordEnd = (_activePageRangeEnd - 1) >> 5;
                for (uint wordIndex = wordStart; wordIndex <= wordEnd; wordIndex++)
                {
                    uint word = demand[wordIndex] & DemandMaskForRangeWord(wordIndex, _activePageRangeStart, _activePageRangeEnd);
                    while (word != 0)
                    {
                        word &= word - 1;
                        count++;
                    }
                }
            }
            return count;
        }

        public uint CountValidPages()
        {
            if (_pageTableCpu.Length == 0 || _activePageRangeEnd <= _activePageRangeStart)
                return 0;

            uint count = 0;
            fixed (VsmPageEntry* pages = _pageTableCpu)
            {
                for (uint pageIdx = _activePageRangeStart; pageIdx < _activePageRangeEnd; pageIdx++)
                {
                    if ((pages[pageIdx].Packed & (uint)VsmPageFlags.Valid) != 0)
                        count++;
                }
            }
            return count;
        }

        /// <summary>
        /// CPU page demand from all renderable world AABBs (casters + receivers).
        /// Receiver tiles must be allocated/rasterized or sampling returns no valid page.
        /// </summary>
        public void ClearDynamicCasterCache() => _dynamicCasterCache.Clear();

        public void DemandPagesFromSceneGeometry(ECSRegistry registry)
        {
            if (_pageTableCpu.Length == 0) return;

            const int maskRenderable = ECSRegistry.MaskRenderable;

            for (int e = 0; e < registry.EntityCount; e++)
            {
                if (!registry.EntityActive[e] || (registry.ComponentMask[e] & maskRenderable) == 0)
                    continue;

                ref var renderable = ref registry.Renderables[e];
                if (renderable.Mesh == null)
                    continue;

                var world = registry.Transforms[e].WorldMatrix;
                DemandWorldBoundsPages(world, renderable.Mesh.AABBMin, renderable.Mesh.AABBMax, forceRedraw: false);
            }
        }

        /// <summary>
        /// Re-requests VSM pages touched by moved or animated shadow casters (old + new bounds).
        /// Static geometry relies on the full scene-geometry pass; this path is incremental.
        /// </summary>
        public void DemandPagesForDynamicShadowCasters(ECSRegistry registry)
        {
            if (_pageTableCpu.Length == 0) return;

            const int maskRenderable = ECSRegistry.MaskRenderable;
            _dynamicCasterScratch.Clear();

            for (int e = 0; e < registry.EntityCount; e++)
            {
                if (!registry.EntityActive[e] || (registry.ComponentMask[e] & maskRenderable) == 0)
                    continue;

                ref var renderable = ref registry.Renderables[e];
                if (!renderable.CastShadows || renderable.Mesh == null || renderable.Mesh.ExcludeFromShadows)
                    continue;

                _dynamicCasterScratch.Add(e);

                ref var transform = ref registry.Transforms[e];
                var world = transform.WorldMatrix;
                var localMin = renderable.Mesh.AABBMin;
                var localMax = renderable.Mesh.AABBMax;

                bool skeletal = renderable.IsSkeletal;
                bool hasCache = _dynamicCasterCache.TryGetValue(e, out var prev);
                bool moved = !hasCache || prev.WorldMatrix != world;

                if (!skeletal && !moved)
                    continue;

                if (hasCache && moved)
                {
                    DemandWorldBoundsPages(prev.WorldMatrix, prev.LocalMin, prev.LocalMax, forceRedraw: true);
                }

                DemandWorldBoundsPages(world, localMin, localMax, forceRedraw: true);

                _dynamicCasterCache[e] = new CachedCasterBounds
                {
                    WorldMatrix = world,
                    LocalMin = localMin,
                    LocalMax = localMax
                };
            }

            if (_dynamicCasterCache.Count > _dynamicCasterScratch.Count)
            {
                var stale = new List<int>();
                foreach (var key in _dynamicCasterCache.Keys)
                {
                    if (!_dynamicCasterScratch.Contains(key))
                        stale.Add(key);
                }
                for (int i = 0; i < stale.Count; i++)
                    _dynamicCasterCache.Remove(stale[i]);
            }
        }

        private void DemandWorldBoundsPages(Matrix4 world, Vector3 localMin, Vector3 localMax, bool forceRedraw)
        {
            Span<Vector3> corners = stackalloc Vector3[8];
            FillWorldAabbCorners(world, localMin, localMax, corners);

            for (int slot = 0; slot < VsmSettings.MaxLights; slot++)
            {
                if (!_lightActive[slot]) continue;
                ref var ld = ref _lightDescCpu[slot];
                uint virtualRes = ld.VirtualTilesXY * VsmSettings.TileSize;

                if (ld.LightType == 0)
                    DemandPointLightBoundsPages(ld, corners, virtualRes, forceRedraw);
                else
                    Demand2DLightBoundsPages(ld, ld.ShadowView, ld.ShadowProj, corners, virtualRes, forceRedraw);
            }
        }

        private void Demand2DLightBoundsPages(in VsmLightDesc ld, Matrix4 view, Matrix4 proj,
            Span<Vector3> worldCorners, uint virtualRes, bool forceRedraw, uint tilePad = 1)
        {
            if (!TryComputeVirtTileBounds(worldCorners, view, proj, virtualRes, VsmSettings.TileSize,
                    out uint minVX, out uint minVY, out uint maxVX, out uint maxVY, clampNdc: forceRedraw))
                return;

            uint tilesXY = ld.VirtualTilesXY;
            minVX = minVX > tilePad ? minVX - tilePad : 0;
            minVY = minVY > tilePad ? minVY - tilePad : 0;
            maxVX = Math.Min(maxVX + tilePad, tilesXY - 1);
            maxVY = Math.Min(maxVY + tilePad, tilesXY - 1);

            for (uint ty = minVY; ty <= maxVY; ty++)
            {
                for (uint tx = minVX; tx <= maxVX; tx++)
                {
                    uint pageIdx = ld.PageTableBase + ty * tilesXY + tx;
                    if (forceRedraw)
                        RequestPageRedraw(pageIdx);
                    else
                        RequestPageCpu(pageIdx);
                }
            }
        }

        private void DemandPointLightBoundsPages(in VsmLightDesc ld, Span<Vector3> worldCorners, uint virtualRes,
            bool forceRedraw, uint tilePad = 1)
        {
            uint tilesXY = ld.VirtualTilesXY;
            for (uint face = 0; face < VsmSettings.PointFaceCount; face++)
            {
                ref var pf = ref _pointFaceCpu[ld.PointFaceBase + face];
                if (!TryComputeVirtTileBounds(worldCorners, pf.View, pf.Proj, virtualRes, VsmSettings.TileSize,
                        out uint minVX, out uint minVY, out uint maxVX, out uint maxVY, clampNdc: forceRedraw))
                    continue;

                minVX = minVX > tilePad ? minVX - tilePad : 0;
                minVY = minVY > tilePad ? minVY - tilePad : 0;
                maxVX = Math.Min(maxVX + tilePad, tilesXY - 1);
                maxVY = Math.Min(maxVY + tilePad, tilesXY - 1);

                uint faceBase = ld.PageTableBase + face * ld.PagesPerFace;
                for (uint ty = minVY; ty <= maxVY; ty++)
                {
                    for (uint tx = minVX; tx <= maxVX; tx++)
                    {
                        uint pageIdx = faceBase + ty * tilesXY + tx;
                        if (forceRedraw)
                            RequestPageRedraw(pageIdx);
                        else
                            RequestPageCpu(pageIdx);
                    }
                }
            }
        }

        private static bool TryComputeVirtTileBounds(Span<Vector3> worldCorners, Matrix4 view, Matrix4 proj,
            uint virtualRes, uint tileSize, out uint minVX, out uint minVY, out uint maxVX, out uint maxVY,
            bool clampNdc = false)
        {
            minVX = uint.MaxValue;
            minVY = uint.MaxValue;
            maxVX = 0;
            maxVY = 0;
            bool any = false;

            for (int c = 0; c < worldCorners.Length; c++)
            {
                if (!TryProjectToVirtTile(worldCorners[c], view, proj, virtualRes, tileSize, out uint vx, out uint vy, clampNdc))
                    continue;

                any = true;
                minVX = Math.Min(minVX, vx);
                minVY = Math.Min(minVY, vy);
                maxVX = Math.Max(maxVX, vx);
                maxVY = Math.Max(maxVY, vy);
            }

            return any;
        }

        private void DemandPointLightPage(in VsmLightDesc ld, Vector3 worldPos, uint virtualRes, bool forceRedraw = false)
        {
            if (Vector3.Distance(worldPos, ld.LightPos) > ld.Range)
                return;

            Vector3 dir = worldPos - ld.LightPos;
            if (dir.LengthSquared < 1e-8f) return;
            dir = Vector3.Normalize(dir);

            int face = SelectCubeFace(dir);
            ref var pf = ref _pointFaceCpu[ld.PointFaceBase + face];
            if (!TryProjectToVirtTile(worldPos, pf.View, pf.Proj, virtualRes, VsmSettings.TileSize,
                    out uint virtX, out uint virtY))
                return;

            uint local = (uint)face * ld.PagesPerFace + virtY * ld.VirtualTilesXY + virtX;
            uint pageIdx = ld.PageTableBase + local;
            if (forceRedraw)
                RequestPageRedraw(pageIdx);
            else
                RequestPageCpu(pageIdx);
        }

        private void Demand2DLightPage(in VsmLightDesc ld, Vector3 worldPos, uint virtualRes, bool forceRedraw = false)
        {
            if (!TryProjectToVirtTile(worldPos, ld.ShadowView, ld.ShadowProj, virtualRes, VsmSettings.TileSize,
                    out uint virtX, out uint virtY))
                return;

            uint local = virtY * ld.VirtualTilesXY + virtX;
            uint pageIdx = ld.PageTableBase + local;
            if (forceRedraw)
                RequestPageRedraw(pageIdx);
            else
                RequestPageCpu(pageIdx);
        }

        private static void FillWorldAabbCorners(Matrix4 world, Vector3 localMin, Vector3 localMax, Span<Vector3> corners)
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

        private static int SelectCubeFace(Vector3 dir)
        {
            Vector3 a = new(Math.Abs(dir.X), Math.Abs(dir.Y), Math.Abs(dir.Z));
            if (a.X >= a.Y && a.X >= a.Z) return dir.X >= 0 ? 0 : 1;
            if (a.Y >= a.Z) return dir.Y >= 0 ? 2 : 3;
            return dir.Z >= 0 ? 4 : 5;
        }

        private static bool TryProjectToVirtTile(Vector3 worldPos, Matrix4 view, Matrix4 proj,
            uint virtualRes, uint tileSize, out uint virtX, out uint virtY, bool clampNdc = false)
        {
            virtX = virtY = 0;
            // Row-vector order (matches shadow push matrices on GPU).
            Vector4 clip = new Vector4(worldPos, 1f) * view * proj;
            if (Math.Abs(clip.W) < 1e-6f) return false;

            float ndcX = clip.X / clip.W * 0.5f + 0.5f;
            float ndcY = clip.Y / clip.W * 0.5f + 0.5f;
            if (clampNdc)
            {
                ndcX = Math.Clamp(ndcX, 0f, 1f);
                ndcY = Math.Clamp(ndcY, 0f, 1f);
            }
            else if (ndcX < 0f || ndcX > 1f || ndcY < 0f || ndcY > 1f)
            {
                return false;
            }

            uint texX = (uint)Math.Clamp((int)(ndcX * virtualRes), 0, (int)virtualRes - 1);
            uint texY = (uint)Math.Clamp((int)(ndcY * virtualRes), 0, (int)virtualRes - 1);
            virtX = texX / tileSize;
            virtY = texY / tileSize;
            return true;
        }

        private void RequestPageIfNeedsRaster(uint pageIdx)
        {
            if (pageIdx >= _pageTableCapacity) return;

            ref var entry = ref _pageTableCpu[pageIdx];
            bool valid = (entry.Packed & (uint)VsmPageFlags.Valid) != 0;
            if (valid && pageIdx < _pageEverRasterized.Length && _pageEverRasterized[pageIdx])
                return;

            RequestPageCpu(pageIdx);
        }

        public void MarkPagesRasterized(IReadOnlyList<VsmDirtyTile> tiles)
        {
            for (int i = 0; i < tiles.Count; i++)
            {
                var tile = tiles[i];
                if (tile.LightSlot < 0 || tile.LightSlot >= VsmSettings.MaxLights)
                    continue;

                ref var ld = ref _resolveLightDesc[tile.LightSlot];
                uint local = ComputePageLocalIndex(ld, tile.VirtTileX, tile.VirtTileY, tile.CubeFace);
                uint pageIdx = ld.PageTableBase + local;
                if (pageIdx < _pageEverRasterized.Length)
                    _pageEverRasterized[pageIdx] = true;
            }
        }

        private static uint ComputePageLocalIndex(in VsmLightDesc ld, uint virtTileX, uint virtTileY, int cubeFace)
        {
            if (ld.LightType == 0)
            {
                uint face = cubeFace >= 0 ? (uint)cubeFace : 0u;
                return face * ld.PagesPerFace + virtTileY * ld.VirtualTilesXY + virtTileX;
            }
            return virtTileY * ld.VirtualTilesXY + virtTileX;
        }

        public void UploadLightTablesOnly()
        {
            // Only re-upload the light descriptor and point-face tables when they have changed.
            // In steady state (no light movement or scene changes) these are identical to last frame.
            if (_lightDescDirty)
            {
                fixed (VsmLightDesc* pL = _lightDescCpu)
                    LightDescBuffer.Write(0, pL, (ulong)VsmGpuLayout.LightDescBufferBytes);
                _lightDescDirty = false;
            }

            if (_pointFacesDirty)
            {
                fixed (VsmPointFace* pF = _pointFaceCpu)
                    PointFaceBuffer.Write(0, pF, (ulong)(_pointFaceCpu.Length * Marshal.SizeOf<VsmPointFace>()));
                _pointFacesDirty = false;
            }

            // Globals always re-upload (contains FrameIndex which advances every frame).
            UploadGlobals();
        }

        public void UploadGpuTables()
        {
            UploadLightTablesOnly();
            // DeviceLocal page/demand require UploadCpuTablesForMark(cmd) on the frame list.
        }

        /// <summary>
        /// Pushes CPU page/demand to DeviceLocal buffers via staging copies on <paramref name="cmd"/>.
        /// Never uses ExecuteImmediate (would reset the shared push-CBV ring mid-frame).
        /// </summary>
        public void UploadCpuTablesForMark(CommandBuffer cmd)
        {
            UploadPageTable(cmd);
            UploadDemand(cmd);
        }

        public void UploadPageTable(CommandBuffer cmd)
        {
            uint rangeStart = _activePageRangeStart;
            uint rangeEnd = _activePageRangeEnd;

            if (rangeEnd <= rangeStart)
            {
                if (_pageTableGpuDirty)
                {
                    throw new InvalidOperationException(
                        "[VSM-DX12] Page table dirty but active page range is empty — " +
                        "CommitResolveLayoutSnapshot/ConfigureLight* failed to establish a range.");
                }
                return;
            }

            if (_pageTableUpload == null)
            {
                throw new InvalidOperationException(
                    "[VSM-DX12] Page table upload staging buffer is null — EnsureResources/CreateBuffers did not run.");
            }

            const ulong EntryStride = 16UL;
            ulong byteOffset = (ulong)rangeStart * EntryStride;
            ulong byteSize = (ulong)(rangeEnd - rangeStart) * EntryStride;

            fixed (VsmPageEntry* p = _pageTableCpu)
                _pageTableUpload.Write(byteOffset, p + rangeStart, byteSize);

            // CopyBuffer transitions DeviceLocal dest → COPY_DEST; promote to SRV for lighting / UAV for mark.
            cmd.CopyBuffer(_pageTableUpload, PageTableBuffer, byteOffset, byteOffset, byteSize);
            cmd.PipelineBarrier(new[]
            {
                new Barrier { Buffer = PageTableBuffer, After = ResourceState.ShaderRead }
            });
            _pageTableGpuDirty = false;
        }

        public void UploadDemand(CommandBuffer cmd)
        {
            _demandGpuDirty = false;
            if (_demandCpu.Length == 0 || _demandUpload == null)
                return;

            ulong bytes = (ulong)_demandCpu.Length * sizeof(uint);
            fixed (uint* p = _demandCpu)
                _demandUpload.Write(0, p, bytes);

            cmd.CopyBuffer(_demandUpload, DemandBuffer, 0, 0, bytes);
            // Mark pass UAV-writes demand; leave in UAV-capable state.
            cmd.PipelineBarrier(new[]
            {
                new Barrier { Buffer = DemandBuffer, After = ResourceState.ShaderWrite }
            });
        }

        /// <summary>
        /// CPU-only merge of previous-frame mark results from the READBACK heap.
        /// GPU→readback copy is recorded by <see cref="RecordMarkResultsToReadback"/>.
        /// </summary>
        public void PullGpuMarkResults()
        {
            if (!_initialized || _pageTableCpu.Length == 0 || !_markReadbackPending)
                return;
            if (_pageTableReadbackMapped == null || _demandReadbackMapped == null)
                return;

            _markReadbackPending = false;

            var gpuPages = (VsmPageEntry*)_pageTableReadbackMapped;
            fixed (VsmPageEntry* cpuPages = _pageTableCpu)
            {
                for (uint i = 0; i < _pageTableCapacity; i++)
                {
                    uint req = gpuPages[i].Packed & (uint)VsmPageFlags.Request;
                    if (req != 0)
                        cpuPages[i].Packed |= req;
                }
            }

            var gpuDemand = (uint*)_demandReadbackMapped;
            fixed (uint* cpuDemand = _demandCpu)
            {
                for (uint i = 0; i < _demandBitsCapacity; i++)
                    cpuDemand[i] |= gpuDemand[i];
            }
        }

        /// <summary>
        /// After mark compute, copy DeviceLocal page/demand into READBACK on the frame cmd list.
        /// </summary>
        public unsafe void RecordMarkResultsToReadback(CommandBuffer cmd)
        {
            if (!_initialized || PageTableBuffer is not GPUBufferDX12 pageTableDx || DemandBuffer is not GPUBufferDX12 demandDx)
                return;
            if (_pageTableReadback.Handle == null || _demandReadback.Handle == null)
                return;

            ulong pageTableBytes = (ulong)_pageTableCapacity * 16UL;
            ulong demandBytes = (ulong)_demandBitsCapacity * sizeof(uint);
            var list = ((CommandBufferDX12)cmd).NativeList;

            // UAV → COPY_SOURCE for the DeviceLocal buffers (tracked via PipelineBarrier).
            cmd.PipelineBarrier(new[]
            {
                new Barrier { Buffer = PageTableBuffer, After = ResourceState.TransferSrc },
                new Barrier { Buffer = DemandBuffer, After = ResourceState.TransferSrc },
            });

            if (pageTableBytes > 0)
                list.Handle->CopyBufferRegion(_pageTableReadback.Handle, 0, pageTableDx.Resource.Handle, 0, pageTableBytes);
            if (demandBytes > 0)
                list.Handle->CopyBufferRegion(_demandReadback.Handle, 0, demandDx.Resource.Handle, 0, demandBytes);

            _markReadbackPending = true;
        }

        // Removed parameterless UploadPageTable/UploadDemand/UploadCpuTablesForMark that used ExecuteImmediate.

        private void UploadPageTable()
        {
            // Kept for FlushPageTableIfDirty callers — no-op without cmd; use FlushPageTableIfDirty(cmd).
        }

        private void UploadDemand()
        {
        }

        /// <summary>
        /// The mark compute pass sets VSM_FLAG_REQUEST on page-table entries. Demand-buffer
        /// atomics on host-visible memory are unreliable on some drivers, so merge REQUEST
        /// flags from the page-table snapshot into the CPU demand bitfield before allocation.
        /// This overload reads from the heap snapshot (populated at the start of
        /// ProcessPageRequests) rather than from GPU-mapped write-combined memory directly.
        /// </summary>
        public void MergePageTableRequestFlagsIntoDemand()
        {
            // The snapshot-based path inside ProcessPageRequests supersedes this method.
            // Kept for backwards compatibility; direct callers should prefer
            // ProcessPageRequests which drives the full pipeline.
            if (_demandCpu.Length == 0 || _pageTableCpu.Length == 0)
                return;
            if (_activePageRangeEnd <= _activePageRangeStart)
                return;

            fixed (VsmPageEntry* pages = _pageTableCpu)
            fixed (uint* demand = _demandCpu)
            {
                uint wordStart = _activePageRangeStart >> 5;
                uint wordEnd = (_activePageRangeEnd - 1) >> 5;
                for (uint wordIndex = wordStart; wordIndex <= wordEnd; wordIndex++)
                {
                    uint rangeMask = DemandMaskForRangeWord(wordIndex, _activePageRangeStart, _activePageRangeEnd);
                    if (rangeMask == 0)
                        continue;

                    uint pageBase = wordIndex << 5;
                    uint mask = rangeMask;
                    while (mask != 0)
                    {
                        int bit = System.Numerics.BitOperations.TrailingZeroCount(mask);
                        uint pageIdx = pageBase + (uint)bit;
                        if ((pages[pageIdx].Packed & (uint)VsmPageFlags.Request) != 0)
                            demand[wordIndex] |= 1u << bit;
                        mask &= ~(1u << bit);
                    }
                }
            }
        }

        public void ProcessPageRequests()
        {
            if (!_resolveLayoutValid)
            {
                throw new InvalidOperationException(
                    "[VSM-DX12] ProcessPageRequests: resolve layout not committed (CommitResolveLayoutSnapshot was skipped).");
            }

            if (!_physPartitionValid)
                InitPhysTilePartition(Math.Max(1, _activeShadowLightCount));

            if (_demandCpu.Length == 0 || _pageTableCpu.Length == 0)
            {
                throw new InvalidOperationException(
                    "[VSM-DX12] ProcessPageRequests: CPU page/demand mirrors are empty — EnsureResources failed.");
            }

            ProcessPageRequestsCore();
        }

        /// <summary>
        /// Core of ProcessPageRequests, split out so `demand`/`pages` can be fixed pointers into
        /// `_demandCpu`/`_pageTableCpu` (PageTableBuffer/DemandBuffer are DeviceLocal — no
        /// MappedData — for the lifetime of the whole method body, matching how the original
        /// Vulkan/host-visible code held raw pointers into GPU-mapped memory for the duration).
        /// </summary>
        private void ProcessPageRequestsCore()
        {
            fixed (uint* demand = _demandCpu)
            fixed (VsmPageEntry* pages = _pageTableCpu)
            {
            uint rangeStart = _activePageRangeStart;
            uint rangeEnd   = _activePageRangeEnd;

            // ── Snapshot active page range ──────────────────────────────────────────
            // Reading scattered entries from write-combined GPU-mapped memory is slow on
            // discrete GPUs. A single sequential memcpy into a heap array is far cheaper
            // than many random uncached reads scattered across the hot loop below.
            uint snapshotCount = rangeEnd > rangeStart ? rangeEnd - rangeStart : 0;
            if (snapshotCount > 0)
            {
                if (_pageTableSnapshot.Length < snapshotCount)
                    _pageTableSnapshot = new VsmPageEntry[snapshotCount];

                fixed (VsmPageEntry* pSnap = _pageTableSnapshot)
                    System.Buffer.MemoryCopy(
                        (byte*)pages + (ulong)rangeStart * 16UL,
                        pSnap,
                        (ulong)snapshotCount * 16UL,
                        (ulong)snapshotCount * 16UL);
            }

            // ── Merge GPU-written Request flags into demand (reads from heap snapshot) ──
            if (snapshotCount > 0)
            {
                fixed (VsmPageEntry* pSnap = _pageTableSnapshot)
                {
                    uint wordStart0 = rangeStart >> 5;
                    uint wordEnd0   = (rangeEnd - 1) >> 5;
                    for (uint wi = wordStart0; wi <= wordEnd0; wi++)
                    {
                        uint rangeMask0 = DemandMaskForRangeWord(wi, rangeStart, rangeEnd);
                        if (rangeMask0 == 0) continue;
                        uint pb0 = wi << 5;
                        uint m0 = rangeMask0;
                        while (m0 != 0)
                        {
                            int b0 = System.Numerics.BitOperations.TrailingZeroCount(m0);
                            uint pi0 = pb0 + (uint)b0;
                            // Read from heap snapshot — not from write-combined mapped memory.
                            if ((pSnap[pi0 - rangeStart].Packed & (uint)VsmPageFlags.Request) != 0)
                                demand[wi] |= 1u << b0;
                            m0 &= ~(1u << b0);
                        }
                    }
                }
            }

            _dirtyTiles.Clear();
            _changedPageIndices.Clear();
            if (rangeEnd <= rangeStart)
                return;

            uint physTilesXY = VsmSettings.PhysicalTilesXY;
            bool anyChange   = false;
            int resolveFailures = 0;

            // ── Per-slot dirty budget (reuse pre-allocated array, no heap alloc) ────
            int[] slotDirtyBudget = _slotDirtyBudget;
            int sharedBudget = MaxDirtyTilesPerFrame / Math.Max(1, _activeShadowLightCount);
            for (int s = 0; s < VsmSettings.MaxLights; s++)
            {
                if (!_resolveLightActive[s]) { slotDirtyBudget[s] = 0; continue; }
                uint pageCount = _resolveLightDesc[s].PageCount;
                slotDirtyBudget[s] = (_slotProjectionDirty[s] || !_slotPrimed[s])
                    ? (int)Math.Max(pageCount, 1u)
                    : sharedBudget;
            }

            // ── Main demand processing loop (reads from heap snapshot) ───────────────
            uint wordStart = rangeStart >> 5;
            uint wordEnd   = (rangeEnd - 1) >> 5;

            fixed (VsmPageEntry* pSnap = _pageTableSnapshot)
            {
                for (uint wordIndex = wordStart; wordIndex <= wordEnd; wordIndex++)
                {
                    uint rangeMask = DemandMaskForRangeWord(wordIndex, rangeStart, rangeEnd);
                    uint word = demand[wordIndex] & rangeMask;
                    if (word == 0) continue;

                    uint pageBase = wordIndex << 5;
                    while (word != 0)
                    {
                        int bit = System.Numerics.BitOperations.TrailingZeroCount(word);
                        uint pageIdx = pageBase + (uint)bit;
                        word &= ~(1u << bit);

                        int slot = SlotForPageIndex(pageIdx);
                        if (slot < 0) { demand[wordIndex] &= ~(1u << bit); continue; }

                        // All reads from heap snapshot (fast) instead of GPU-mapped memory.
                        ref VsmPageEntry entry = ref pSnap[pageIdx - rangeStart];
                        bool wasValid      = (entry.Packed & (uint)VsmPageFlags.Valid)   != 0;
                        bool markRequested = (entry.Packed & (uint)VsmPageFlags.Request) != 0;

                        if (TrySkipCachedPageRaster(slot, pageIdx, wasValid, markRequested))
                        {
                            demand[wordIndex] &= ~(1u << bit);
                            entry.Packed &= ~(uint)VsmPageFlags.Request;
                            TouchPageLru(ref entry, physTilesXY, _frameIndex, _lruStamp);
                            _changedPageIndices.Add(pageIdx);
                            anyChange = true;
                            continue;
                        }

                        bool slotRefreshing = _slotProjectionDirty[slot] || !_slotPrimed[slot];
                        if ((!slotRefreshing && _dirtyTiles.Count >= MaxDirtyTilesPerFrame) || slotDirtyBudget[slot] <= 0)
                        {
                            demand[wordIndex] |= 1u << bit;
                            entry.Packed |= (uint)VsmPageFlags.Request;
                            _changedPageIndices.Add(pageIdx);
                            anyChange = true;
                            continue;
                        }

                        demand[wordIndex] &= ~(1u << bit);

                        uint physIdx;
                        if (wasValid)
                        {
                            uint physX = entry.Packed & 0xFFFu;
                            uint physY = (entry.Packed >> 12) & 0xFFFu;
                            physIdx = physY * physTilesXY + physX;
                        }
                        else
                        {
                            physIdx = AllocPhysTileForSlot(slot);
                            uint physX = physIdx % physTilesXY;
                            uint physY = physIdx / physTilesXY;
                            entry.Packed = VsmPageEntry.PackPhysAndFlags(physX, physY, VsmPageFlags.Valid | VsmPageFlags.Dirty);
                            anyChange = true;
                        }

                        entry.Packed = (entry.Packed & ~(uint)VsmPageFlags.Request)
                            | (uint)VsmPageFlags.Valid | (uint)VsmPageFlags.Dirty;
                        entry.LastFrame = _frameIndex;
                        anyChange = true;

                        uint physTileX = physIdx % physTilesXY;
                        uint physTileY = physIdx / physTilesXY;
                        _lruStamp[physIdx] = _frameIndex;

                        // Pass the already-computed slot — avoids an O(MaxLights) loop inside.
                        if (!TryResolveDirtyTile(slot, pageIdx, physTileX, physTileY, clearDepth: true, out var dirty))
                        {
                            // Page could not be resolved — clear and re-request next frame.
                            entry.Packed  &= 0x00FFFFFFu;               // clear phys + flags
                            entry.Packed  |= (uint)VsmPageFlags.Request; // re-request
                            demand[pageIdx >> 5] |= 1u << (int)(pageIdx & 31); // keep in demand
                            anyChange = true;
                            resolveFailures++;
                            _changedPageIndices.Add(pageIdx);
                            continue;
                        }

                        _dirtyTiles.Add(dirty);
                        slotDirtyBudget[slot]--;
                        _changedPageIndices.Add(pageIdx);
                    }
                }

                // ── Write-back: flush snapshot changes into `_pageTableCpu` (== `pages`) ──
                // `pages` is a fixed pointer directly into `_pageTableCpu`, so this single write
                // is both the CPU-authoritative update and (once UploadPageTable/FlushPageTableIfDirty
                // runs) the source of the next GPU upload — no separate GPU-mapped write needed.
                if (anyChange)
                {
                    for (int i = 0; i < _changedPageIndices.Count; i++)
                    {
                        uint pageIdx = _changedPageIndices[i];
                        pages[pageIdx] = pSnap[pageIdx - rangeStart];
                    }
                    _pageTableGpuDirty = true;
                }
            }

            if (resolveFailures > 0 && _dirtyTiles.Count == 0)
                EngineDiagnostics.LogVerbose($"[VSM] ProcessPageRequests: {resolveFailures} page(s) failed TryResolveDirtyTile.");
            } // fixed (demand, pages)
        }

        private int SlotForPageIndex(uint pageIdx)
        {
            uint slot = pageIdx / VsmSettings.PagesPerSlotAllocation;
            if (slot >= VsmSettings.MaxLights)
                return -1;

            int s = (int)slot;
            if (!_resolveLightActive[s])
                return -1;

            ref var ld = ref _resolveLightDesc[s];
            if (pageIdx < ld.PageTableBase || pageIdx >= ld.PageTableBase + ld.PageCount)
                return -1;

            return s;
        }

        private uint AllocPhysTileForSlot(int slot)
        {
            if (slot < 0 || slot >= VsmSettings.MaxLights)
                return 0;

            var stack = _freePhysTilesPerSlot[slot];
            if (stack.Count > 0)
                return stack.Pop();

            return EvictLruInSlot(slot);
        }

        public void FlushPageTableIfDirty(CommandBuffer cmd)
        {
            if (_pageTableGpuDirty)
                UploadPageTable(cmd);
        }

        /// <summary>Parameterless flush must not be used on DX12 (DeviceLocal page table).</summary>
        public void FlushPageTableIfDirty()
        {
            if (_pageTableGpuDirty)
            {
                throw new InvalidOperationException(
                    "[VSM-DX12] FlushPageTableIfDirty() called without a command buffer while the page table is dirty. " +
                    "Use FlushPageTableIfDirty(CommandBuffer) on the frame command list.");
            }
        }

        /// <summary>
        /// Hard-fail checks after Prepare + ProcessPageRequests. Catches silent "fully lit" VSM failures.
        /// </summary>
        public void ValidateFrameOrThrow(int expectedActiveLights)
        {
            if (expectedActiveLights <= 0)
                return;

            if (!_initialized)
                throw new InvalidOperationException("[VSM-DX12] ValidateFrame: manager not initialized.");

            if (!_resolveLayoutValid)
                throw new InvalidOperationException("[VSM-DX12] ValidateFrame: resolve layout was never committed.");

            if (_activePageRangeEnd <= _activePageRangeStart)
            {
                throw new InvalidOperationException(
                    $"[VSM-DX12] ValidateFrame: empty active page range with {expectedActiveLights} VSM light(s).");
            }

            int activeConfigured = 0;
            for (int slot = 0; slot < VsmSettings.MaxLights; slot++)
            {
                if (!_resolveLightActive[slot]) continue;
                activeConfigured++;
                ref var ld = ref _resolveLightDesc[slot];
                if (ld.PageCount == 0)
                {
                    throw new InvalidOperationException(
                        $"[VSM-DX12] ValidateFrame: slot {slot} is active but PageCount==0 (Pad2=1 would sample nothing).");
                }
                if (ld.LightType == 0 && ld.PagesPerFace == 0)
                {
                    throw new InvalidOperationException(
                        $"[VSM-DX12] ValidateFrame: point slot {slot} has PagesPerFace==0.");
                }
            }

            if (activeConfigured == 0)
            {
                throw new InvalidOperationException(
                    $"[VSM-DX12] ValidateFrame: expected {expectedActiveLights} VSM light(s) but none were configured.");
            }

            uint demand = CountDemandBits();
            uint valid = CountValidPages();
            int dirty = _dirtyTiles.Count;

            // With Pad2=1, invalid pages return fully lit. Zero Valid and zero Dirty means
            // demand/resolve never produced resident pages — hard failure, not a soft miss.
            if (valid == 0 && dirty == 0)
            {
                throw new InvalidOperationException(
                    $"[VSM-DX12] ValidateFrame: no valid pages and no dirty tiles " +
                    $"(demandBits={demand}, activeLights={activeConfigured}, range=[{_activePageRangeStart},{_activePageRangeEnd})). " +
                    "Page demand/resolve is broken — ShadowVsm would return fully lit.");
            }

            if (_pageTableGpuDirty)
            {
                throw new InvalidOperationException(
                    "[VSM-DX12] ValidateFrame: page table still marked GPU-dirty after Flush — lighting would sample stale/empty pages.");
            }
        }

        public bool IsSlotActive(int slot) =>
            slot >= 0 && slot < VsmSettings.MaxLights && _lightActive[slot];

        public uint GetSlotPageCount(int slot) =>
            slot >= 0 && slot < VsmSettings.MaxLights ? _lightDescCpu[slot].PageCount : 0;

        public void RequestPageCpu(uint pageIdx)
        {
            if (pageIdx >= _pageTableCapacity || _demandCpu.Length == 0) return;

            _demandCpu[pageIdx >> 5] |= 1u << (int)(pageIdx & 31);

            ref var entry = ref _pageTableCpu[pageIdx];
            entry.Packed |= (uint)VsmPageFlags.Request;

            _pageTableGpuDirty = true;
            _demandGpuDirty = true;
        }

        /// <summary>Force a cached page to rasterize again (moved / animated casters).</summary>
        public void RequestPageRedraw(uint pageIdx)
        {
            RequestPageCpu(pageIdx);
            if (pageIdx < _pageEverRasterized.Length)
                _pageEverRasterized[pageIdx] = false;
        }

        private bool TryResolveDirtyTile(int slot, uint pageIdx, uint physTileX, uint physTileY, bool clearDepth, out VsmDirtyTile dirty)
        {
            dirty = default;
            if (slot < 0 || slot >= VsmSettings.MaxLights || !_resolveLightActive[slot])
                return false;

            ref var ld = ref _resolveLightDesc[slot];
            if (pageIdx < ld.PageTableBase || pageIdx >= ld.PageTableBase + ld.PageCount)
                return false;

            uint local = pageIdx - ld.PageTableBase;
            uint virtTileX, virtTileY;
            int cubeFace = -1;
            Matrix4 view;
            Matrix4 proj;

            if (ld.LightType == 0)
            {
                uint face = local / ld.PagesPerFace;
                uint faceLocal = local - face * ld.PagesPerFace;
                virtTileX = faceLocal % ld.VirtualTilesXY;
                virtTileY = faceLocal / ld.VirtualTilesXY;
                cubeFace = (int)face;
                var pf = _resolvePointFaces[ld.PointFaceBase + face];
                view = pf.View;
                proj = pf.Proj;
            }
            else
            {
                virtTileX = local % ld.VirtualTilesXY;
                virtTileY = local / ld.VirtualTilesXY;
                view = _resolveLightView[slot];
                proj = _resolveLightProj[slot];
            }

            dirty = new VsmDirtyTile
            {
                LightSlot   = slot,
                PhysTileX   = physTileX,
                PhysTileY   = physTileY,
                VirtTileX   = virtTileX,
                VirtTileY   = virtTileY,
                VirtualRes  = _resolveLightVirtualRes[slot],
                VirtualTilesXY = ld.VirtualTilesXY,
                ShadowView  = view,
                TileProj    = proj,
                LightPos    = _resolveLightPos[slot],
                FarPlane    = _resolveLightFar[slot],
                LightType   = (int)ld.LightType,
                CubeFace    = cubeFace,
                ClearDepth  = clearDepth
            };
            return true;
        }


        public void ClearDirtyFlags()
        {
            bool changed = false;
            for (int i = 0; i < _pageTableCpu.Length; i++)
            {
                if ((_pageTableCpu[i].Packed & (uint)VsmPageFlags.Dirty) != 0)
                {
                    _pageTableCpu[i].Packed &= ~(uint)VsmPageFlags.Dirty;
                    changed = true;
                }
            }
            if (changed)
                _pageTableGpuDirty = true;
        }

        private uint EvictLruInSlot(int slot)
        {
            uint slotBase = _physTileBasePerSlot[slot];
            uint best = slotBase;
            uint oldest = uint.MaxValue;
            for (uint i = 0; i < _physTilesPerSlot; i++)
            {
                uint physIdx = slotBase + i;
                if (physIdx >= _lruStamp.Length)
                    break;
                if (_lruStamp[physIdx] < oldest)
                {
                    oldest = _lruStamp[physIdx];
                    best = physIdx;
                }
            }

            uint evictX = best % VsmSettings.PhysicalTilesXY;
            uint evictY = best / VsmSettings.PhysicalTilesXY;
            ref var ld = ref _resolveLightDesc[slot];
            for (uint i = ld.PageTableBase; i < ld.PageTableBase + ld.PageCount; i++)
            {
                ref VsmPageEntry e = ref _pageTableCpu[i];
                uint px = e.Packed & 0xFFFu;
                uint py = (e.Packed >> 12) & 0xFFFu;
                if (px == evictX && py == evictY && (e.Packed & (uint)VsmPageFlags.Valid) != 0)
                {
                    e.Packed &= 0x00FFFFFFu;
                    if (i < _pageEverRasterized.Length)
                        _pageEverRasterized[i] = false;
                }
            }
            _pageTableGpuDirty = true;
            return best;
        }

        /// <summary>
        /// Bake <see cref="BuildTileBiasMat"/> into the face projection for traditional MVP paths
        /// (shadow_mesh). OpenTK uses row vectors, so composition is <c>proj * bias</c> to match
        /// shadow_bf's column-vector <c>mul(bias, mul(proj, ...))</c> post-multiply. Using
        /// <c>bias * proj</c> here projects multi-tile point faces outside the phys-tile scissor
        /// and leaves the atlas cleared → VSM samples as fully lit.
        /// </summary>
        public static Matrix4 BuildTileRasterProj(Matrix4 proj, uint virtTileX, uint virtTileY, uint virtualRes,
            float guardTexels = TileGuardTexels) =>
            proj * BuildTileBiasMat(virtTileX, virtTileY, virtualRes, guardTexels);

        public static Matrix4 BuildTileBiasMat(uint virtTileX, uint virtTileY, uint virtualRes, float guardTexels = 0f)
        {
            float ts = VsmSettings.TileSize;
            float virtualResF = virtualRes;
            float padded = ts + 2f * guardTexels;
            float ox = Math.Max(virtTileX * ts - guardTexels, 0f) / virtualResF;
            float oy = Math.Max(virtTileY * ts - guardTexels, 0f) / virtualResF;
            float sx = Math.Min(padded / virtualResF, Math.Max(1f - ox, 1e-6f));
            float sy = Math.Min(padded / virtualResF, Math.Max(1f - oy, 1e-6f));
            // No Y flip: must match vsmTileBiasMat in vsm_coords.glsl (Y increases with face UV.y).
            return new Matrix4(
                1f / sx, 0, 0, 0,
                0, 1f / sy, 0, 0,
                0, 0, 1, 0,
                (1f - 2f * ox - sx) / sx, (1f - 2f * oy - sy) / sy, 0, 1);
        }

        public const float TileGuardTexels = 4f;

        [Obsolete("Use BuildTileBiasMat; bias post-multiplies clip in shadow_bf.vert.")]
        public static Matrix4 BuildTileBiasProj(Matrix4 proj,
            uint virtTileX, uint virtTileY, uint virtualRes) =>
            proj * BuildTileBiasMat(virtTileX, virtTileY, virtualRes);

        public static Matrix4 BuildTileViewProj(Matrix4 view, Matrix4 proj,
            uint virtTileX, uint virtTileY, uint virtualRes) =>
            view * BuildTileBiasProj(proj, virtTileX, virtTileY, virtualRes);

        public static void BuildPointFaceMatrices(Vector3 lightPos, float far, Matrix4 zRemap,
            out Matrix4 proj, Matrix4[] faceViews)
        {
            // Use the correct Vulkan depth-range zRemap matrix that scales depth to [0, 1]
            var vulkanZRemap = new Matrix4(
                1, 0, 0, 0,
                0, 1, 0, 0,
                0, 0, 0.5f, 0,
                0, 0, 0.5f, 1
            );
            proj = Matrix4.CreatePerspectiveFieldOfView(MathHelper.PiOver2, 1.0f, 0.1f, far * 1.5f) * vulkanZRemap;
            Vector3[] targets =
            {
                lightPos + Vector3.UnitX, lightPos - Vector3.UnitX,
                lightPos + Vector3.UnitY, lightPos - Vector3.UnitY,
                lightPos + Vector3.UnitZ, lightPos - Vector3.UnitZ
            };
            Vector3[] ups =
            {
                -Vector3.UnitY, -Vector3.UnitY,
                Vector3.UnitZ, -Vector3.UnitZ,
                -Vector3.UnitY, -Vector3.UnitY
            };
            for (int f = 0; f < 6; f++)
                faceViews[f] = Matrix4.LookAt(lightPos, targets[f], ups[f]);
        }

        private void DestroyGpuResources()
        {
            DepthSampler?.Dispose();
            DepthSampler = null!;

            // Disposing the texture also disposes its owned DefaultView/SampledView, so
            // DepthAtlasDsv/DepthAtlasSrv are cleared here rather than disposed separately.
            DepthAtlas?.Dispose();
            DepthAtlas = null!;
            DepthAtlasDsv = null!;
            DepthAtlasSrv = null!;
        }

        public void Dispose()
        {
            DestroyGpuResources();
            PageTableBuffer?.Dispose();
            DemandBuffer?.Dispose();
            LightDescBuffer?.Dispose();
            GlobalsBuffer?.Dispose();
            PointFaceBuffer?.Dispose();
            _pageTableUpload?.Dispose();
            _demandUpload?.Dispose();
            _pageTableUpload = null;
            _demandUpload = null;
            DisposeReadback(ref _pageTableReadback, ref _pageTableReadbackMapped, ref _pageTableReadbackBytes);
            DisposeReadback(ref _demandReadback, ref _demandReadbackMapped, ref _demandReadbackBytes);
            _initialized = false;
        }
    }
}
