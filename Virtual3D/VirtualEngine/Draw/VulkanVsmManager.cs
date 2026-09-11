using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Virtual3D.Core;
using Virtual3D.ECS;
using Virtual3D.World;
using Light3DType = Virtual3D.World.Light3DType;

namespace Virtual3D.Draw
{
    [Flags]
    public enum VsmPageFlags : uint
    {
        Valid = 1u << 24,
        Dirty = 1u << 25,
        Static = 1u << 26,
        Request = 1u << 27,
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct VsmGlobalsGpu
    {
        public uint PhysicalAtlasRes;
        public uint PhysicalTilesXY;
        public uint TileSize;
        public uint MaxLights;
        public uint PageTableCapacity;
        public uint DemandBitsCapacity;
        public uint FrameIndex;
        public uint Pad0;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct VsmPageEntry
    {
        public uint Packed;
        public uint LastFrame;
        public uint Meta;
        public uint Pad;

        public static uint PackPhysAndFlags(uint physX, uint physY, VsmPageFlags flags) =>
            (physX & 0xFFFu) | ((physY & 0xFFFu) << 12) | (uint)flags;
    }

    /// <summary>
    /// std430 SSBO array stride is roundUp(216, 16) = 224. CPU upload must match or vsmLights[1+] is misread.
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Size = 224)]
    public struct VsmLightDesc
    {
        [FieldOffset(0)] public Matrix4 ShadowView;
        [FieldOffset(64)] public Matrix4 ShadowProj;
        [FieldOffset(128)] public Vector4 ClipPlanes;
        [FieldOffset(144)] public uint VirtualOriginX;
        [FieldOffset(148)] public uint VirtualOriginY;
        [FieldOffset(152)] public uint LightType;
        [FieldOffset(156)] public uint PageTableBase;
        [FieldOffset(160)] public uint PageCount;
        [FieldOffset(164)] public uint VirtualTilesXY;
        [FieldOffset(168)] public uint PagesPerFace;
        [FieldOffset(172)] public float DepthBias;
        [FieldOffset(176)] public float SlopeBias;
        [FieldOffset(192)] public Vector3 LightPos;
        [FieldOffset(204)] public float Range;
        [FieldOffset(208)] public uint PointFaceBase;
        [FieldOffset(212)] public float SourceRadius;
        [FieldOffset(216)] public uint Pad1;
        [FieldOffset(220)] public uint Pad2;
    }

    public static class VsmGpuLayout
    {
        public const int LightDescStride = 224;
        public const int LightDescCount = (int)VsmSettings.MaxLights;
        public const int LightDescBufferBytes = LightDescStride * LightDescCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    /// <summary>
    /// Six axis-aligned shadow projections for omnidirectional VSM (not legacy cubemap textures).
    /// </summary>
    public struct VsmPointFace
    {
        public Matrix4 View;
        public Matrix4 Proj;
    }

    public struct VsmDirtyTile
    {
        public int LightSlot;
        public uint PhysTileX;
        public uint PhysTileY;
        public uint VirtTileX;
        public uint VirtTileY;
        public uint VirtualRes;
        public uint VirtualTilesXY;
        public Matrix4 ShadowView;
        public Matrix4 TileProj;
        public Vector3 LightPos;
        public float FarPlane;
        public int LightType;
        public int CubeFace;
        public bool ClearDepth;
    }

    [StructLayout(LayoutKind.Explicit, Size = 192)]
    public struct VsmMarkPushConstants
    {
        [FieldOffset(0)] public Matrix4 InverseProjection;
        [FieldOffset(64)] public Matrix4 InverseView;
        [FieldOffset(128)] public float Near;
        [FieldOffset(132)] public float Far;
        [FieldOffset(136)] public int GridSizeX;
        [FieldOffset(140)] public int GridSizeY;
        [FieldOffset(144)] public int GridSizeZ;
        [FieldOffset(148)] public int FroxelGridZ;
        [FieldOffset(152)] public Vector2 Resolution;
        [FieldOffset(160)] public Vector2 Jitter;
        [FieldOffset(168)] public uint Downsample;
        [FieldOffset(172)] public uint FrameIndex;
        [FieldOffset(176)] public uint ShadowLightCount;
        [FieldOffset(180)] public uint Pad1;
    }

    public sealed unsafe class VulkanVsmManager : IDisposable
    {
        private readonly Vk _vk;
        private readonly Device _device;
        private readonly PhysicalDevice _physicalDevice;
        private readonly VulkanRTContext _ctx;

        public Image DepthAtlasImage;
        public DeviceMemory DepthAtlasMemory;
        public ImageView DepthAtlasView;
        public ImageLayout DepthAtlasLayout = ImageLayout.Undefined;

        public VulkanBuffer PageTableBuffer = null!;
        public VulkanBuffer DemandBuffer = null!;
        public VulkanBuffer LightDescBuffer = null!;
        public VulkanBuffer GlobalsBuffer = null!;
        public VulkanBuffer PointFaceBuffer = null!;

        public Sampler DepthSampler;

        private VsmPageEntry[] _pageTableCpu = Array.Empty<VsmPageEntry>();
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


        public IReadOnlyList<VsmDirtyTile> DirtyTiles => _dirtyTiles;
        public uint AtlasRes => _atlasRes;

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

        public VulkanVsmManager(Vk vk, Device device, PhysicalDevice physicalDevice, VulkanRTContext ctx)
        {
            _vk = vk;
            _device = device;
            _physicalDevice = physicalDevice;
            _ctx = ctx;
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
            if (lights != _activeShadowLightCount && _initialized)
            {
                _activeShadowLightCount = lights;
                InitPhysTilePartition(Math.Max(1, lights));
                InvalidateAllPageEntries();
                Array.Clear(_slotPrimed);
                Array.Clear(_pageEverRasterized);
            }

            if (!_initialized || atlasRes != _atlasRes)
            {
                bool wasInitialized = _initialized;
                DestroyGpuResources();
                _atlasRes = atlasRes;
                CreateDepthAtlas(_atlasRes);
                CreateSampler();
                if (wasInitialized)
                    ResetPhysicalPool();
            }

            EnsurePageTableCapacity();
            if (!_initialized)
            {
                CreateBuffers();
                if (DepthSampler.Handle == 0)
                    CreateSampler();
                ResetPhysicalPool();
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
            _pageEverRasterized = new bool[cap];
            _lightDescCpu = new VsmLightDesc[VsmSettings.MaxLights];
            _pointFaceCpu = new VsmPointFace[VsmSettings.MaxLights * VsmSettings.PointFaceCount];

            PageTableBuffer?.Dispose();
            DemandBuffer?.Dispose();
            LightDescBuffer?.Dispose();
            GlobalsBuffer?.Dispose();
            PointFaceBuffer?.Dispose();

            PageTableBuffer = new VulkanBuffer(_vk, _device, _physicalDevice,
                cap * 16u, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

            DemandBuffer = new VulkanBuffer(_vk, _device, _physicalDevice,
                _demandBitsCapacity * sizeof(uint), BufferUsageFlags.StorageBufferBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

            LightDescBuffer = new VulkanBuffer(_vk, _device, _physicalDevice,
                (ulong)VsmGpuLayout.LightDescBufferBytes,
                BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

            GlobalsBuffer = new VulkanBuffer(_vk, _device, _physicalDevice,
                (ulong)Marshal.SizeOf<VsmGlobalsGpu>(),
                BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

            PointFaceBuffer = new VulkanBuffer(_vk, _device, _physicalDevice,
                (ulong)(_pointFaceCpu.Length * Marshal.SizeOf<VsmPointFace>()),
                BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

            _pageTableGpuDirty = true;
            _lightDescDirty = true;
            _pointFacesDirty = true;
        }

        private void CreateDepthAtlas(uint res)
        {
            var imageInfo = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                ImageType = ImageType.Type2D,
                Extent = new Extent3D(res, res, 1),
                MipLevels = 1,
                ArrayLayers = 1,
                Format = Format.D32Sfloat,
                Tiling = ImageTiling.Optimal,
                Samples = SampleCountFlags.Count1Bit,
                SharingMode = SharingMode.Exclusive,
                InitialLayout = ImageLayout.Undefined,
                Usage = ImageUsageFlags.DepthStencilAttachmentBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit
            };
            if (_vk.CreateImage(_device, &imageInfo, null, out DepthAtlasImage) != Result.Success)
                throw new Exception("VSM: failed to create depth atlas image.");

            MemoryRequirements memReqs;
            _vk.GetImageMemoryRequirements(_device, DepthAtlasImage, out memReqs);
            var allocInfo = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                AllocationSize = memReqs.Size,
                MemoryTypeIndex = _ctx.FindMemoryType(memReqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
            };
            _vk.AllocateMemory(_device, &allocInfo, null, out DepthAtlasMemory);
            _vk.BindImageMemory(_device, DepthAtlasImage, DepthAtlasMemory, 0);

            try
            {
                ResourceLoadTrace.NoteGpuResourceLive("vsm.DepthAtlas", (long)memReqs.Size, $"{res}x{res} D32");
            }
            catch { /* ignore */ }

            var viewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = DepthAtlasImage,
                ViewType = ImageViewType.Type2D,
                Format = Format.D32Sfloat,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, 1)
            };
            _vk.CreateImageView(_device, &viewInfo, null, out DepthAtlasView);
            DepthAtlasLayout = ImageLayout.Undefined;
        }

        private void CreateBuffers() { /* created in EnsurePageTableCapacity */ }

        private void CreateSampler()
        {
            var info = new SamplerCreateInfo
            {
                SType = StructureType.SamplerCreateInfo,
                MagFilter = Filter.Nearest,
                MinFilter = Filter.Nearest,
                AddressModeU = SamplerAddressMode.ClampToEdge,
                AddressModeV = SamplerAddressMode.ClampToEdge,
                MipmapMode = SamplerMipmapMode.Nearest
            };
            _vk.CreateSampler(_device, &info, null, out DepthSampler);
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

            if (n != _activeShadowLightCount)
            {
                _activeShadowLightCount = n;
                InitPhysTilePartition(Math.Max(1, n));
                InvalidateAllPageEntries();
                Array.Clear(_slotPrimed);
                Array.Clear(_pageEverRasterized);
            }
        }

        private void InitPhysTilePartition(int activeLights)
        {
            activeLights = Math.Max(1, activeLights);
            uint total = VsmSettings.PhysicalTilesXY * VsmSettings.PhysicalTilesXY;
            _physTilesPerSlot = Math.Max(1u, total / (uint)activeLights);

            for (int s = 0; s < activeLights; s++)
            {
                _freePhysTilesPerSlot[s].Clear();
                uint baseIdx = (uint)s * _physTilesPerSlot;
                for (uint i = 0; i < _physTilesPerSlot; i++)
                    _freePhysTilesPerSlot[s].Push(baseIdx + i);
            }

            for (int s = activeLights; s < VsmSettings.MaxLights; s++)
                _freePhysTilesPerSlot[s].Clear();

            _physPartitionValid = true;
        }

        private void InvalidateAllPageEntries()
        {
            for (int i = 0; i < _pageTableCpu.Length; i++)
                _pageTableCpu[i].Packed &= 0x00FFFFFFu;

            if (PageTableBuffer?.MappedData != null)
            {
                var pages = (VsmPageEntry*)PageTableBuffer.MappedData;
                for (uint i = 0; i < _pageTableCapacity; i++)
                    pages[i].Packed &= 0x00FFFFFFu;
            }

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
            uint slotPhysBase = (uint)slot * _physTilesPerSlot;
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

            if (PageTableBuffer?.MappedData != null)
            {
                var pages = (VsmPageEntry*)PageTableBuffer.MappedData;
                for (uint i = 0; i < pageCount; i++)
                {
                    uint pageIdx = pageBase + i;
                    if (pageIdx < _pageTableCapacity)
                        pages[pageIdx].Packed &= 0x00FFFFFFu;
                }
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
            GlobalsBuffer.CopyFrom(&g, (ulong)Marshal.SizeOf<VsmGlobalsGpu>());
        }

        public void ClearDemand()
        {
            if (DemandBuffer?.MappedData == null) return;
            new Span<uint>((void*)DemandBuffer.MappedData, (int)_demandBitsCapacity).Clear();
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
                Console.WriteLine($"[VSM] Page table overflow for light slot {slot}; increase MaxPageTableEntries.");
                return;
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

            uint virtualRes = VsmSettings.VirtualResPointFace;
            uint tilesXY = VsmSettings.VirtualTilesXY(virtualRes);
            uint pagesPerFace = VsmSettings.PagesPer2DLight(virtualRes);
            uint pageCount = VsmSettings.PagesPerPointLight();
            uint pageBase = PageTableBaseForSlot(slot);
            if (pageBase + pageCount > _pageTableCapacity)
            {
                Console.WriteLine($"[VSM] Page table overflow for point light slot {slot}.");
                return;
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
            if (DemandBuffer?.MappedData == null || PageTableBuffer?.MappedData == null)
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
            if (DemandBuffer?.MappedData == null) return;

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
            if (DemandBuffer?.MappedData == null || PageTableBuffer?.MappedData == null)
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
            if (PageTableBuffer?.MappedData == null || _activePageRangeEnd <= _activePageRangeStart)
                return 0;

            uint count = 0;
            var pages = (VsmPageEntry*)PageTableBuffer.MappedData;
            for (uint pageIdx = _activePageRangeStart; pageIdx < _activePageRangeEnd; pageIdx++)
            {
                if ((pages[pageIdx].Packed & (uint)VsmPageFlags.Request) != 0)
                    count++;
            }
            return count;
        }

        public uint CountDemandBits()
        {
            if (DemandBuffer?.MappedData == null || _activePageRangeEnd <= _activePageRangeStart)
                return 0;

            uint count = 0;
            var demand = (uint*)DemandBuffer.MappedData;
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
            return count;
        }

        public uint CountValidPages()
        {
            if (PageTableBuffer?.MappedData == null || _activePageRangeEnd <= _activePageRangeStart)
                return 0;

            uint count = 0;
            var pages = (VsmPageEntry*)PageTableBuffer.MappedData;
            for (uint pageIdx = _activePageRangeStart; pageIdx < _activePageRangeEnd; pageIdx++)
            {
                if ((pages[pageIdx].Packed & (uint)VsmPageFlags.Valid) != 0)
                    count++;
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
            if (PageTableBuffer?.MappedData == null) return;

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
            if (PageTableBuffer?.MappedData == null) return;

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
                    LightDescBuffer.CopyFrom(pL, (ulong)VsmGpuLayout.LightDescBufferBytes);
                _lightDescDirty = false;
            }

            if (_pointFacesDirty)
            {
                fixed (VsmPointFace* pF = _pointFaceCpu)
                    PointFaceBuffer.CopyFrom(pF, (ulong)(_pointFaceCpu.Length * Marshal.SizeOf<VsmPointFace>()));
                _pointFacesDirty = false;
            }

            // Globals always re-upload (contains FrameIndex which advances every frame).
            UploadGlobals();
        }

        public void UploadGpuTables()
        {
            UploadLightTablesOnly();
            if (_pageTableGpuDirty)
                UploadPageTable();
        }

        public void UploadPageTable()
        {
            uint rangeStart = _activePageRangeStart;
            uint rangeEnd = _activePageRangeEnd;
            _pageTableGpuDirty = false;

            if (rangeEnd <= rangeStart)
                return;

            // Upload only the active page range rather than the entire page table.
            // With MaxLights=64 and PagesPerSlot=256 the full table is 256 KB, but the active
            // range for 2 lights is only ~8 KB. This is a 32x reduction in write-combined writes.
            const ulong EntryStride = 16UL; // sizeof(VsmPageEntry)
            ulong byteOffset = (ulong)rangeStart * EntryStride;
            ulong byteSize   = (ulong)(rangeEnd - rangeStart) * EntryStride;

            fixed (VsmPageEntry* p = _pageTableCpu)
                PageTableBuffer.CopyFromAt(p + rangeStart, byteOffset, byteSize);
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
            if (DemandBuffer?.MappedData == null || PageTableBuffer?.MappedData == null)
                return;
            if (_activePageRangeEnd <= _activePageRangeStart)
                return;

            var pages = (VsmPageEntry*)PageTableBuffer.MappedData;
            var demand = (uint*)DemandBuffer.MappedData;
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

        public void ProcessPageRequests()
        {
            if (!_resolveLayoutValid)
            {
                EngineDiagnostics.LogVerbose("[VSM] ProcessPageRequests skipped: resolve layout not committed.");
                return;
            }

            if (!_physPartitionValid)
                InitPhysTilePartition(Math.Max(1, _activeShadowLightCount));

            if (DemandBuffer?.MappedData == null || PageTableBuffer?.MappedData == null)
                return;

            uint rangeStart = _activePageRangeStart;
            uint rangeEnd   = _activePageRangeEnd;
            var demand = (uint*)DemandBuffer.MappedData;
            var pages  = (VsmPageEntry*)PageTableBuffer.MappedData;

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

                // ── Write-back: flush snapshot changes to GPU-mapped memory + CPU mirror ──
                // Writes to write-combined memory are fast (buffered by hardware). Reading
                // *back* from mapped memory (old pattern) was the bottleneck; now we source
                // all writes from the cache-friendly heap snapshot.
                if (anyChange)
                {
                    for (int i = 0; i < _changedPageIndices.Count; i++)
                    {
                        uint pageIdx = _changedPageIndices[i];
                        VsmPageEntry val = pSnap[pageIdx - rangeStart];
                        pages[pageIdx]        = val; // GPU-mapped write (fast, write-combined)
                        _pageTableCpu[pageIdx] = val; // CPU mirror write (fast, heap)
                    }
                    _pageTableGpuDirty = true;
                }
            }

            if (resolveFailures > 0 && _dirtyTiles.Count == 0)
                EngineDiagnostics.LogVerbose($"[VSM] ProcessPageRequests: {resolveFailures} page(s) failed TryResolveDirtyTile.");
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

        public void FlushPageTableIfDirty()
        {
            if (_pageTableGpuDirty)
                UploadPageTable();
        }

        public void RequestPageCpu(uint pageIdx)
        {
            if (pageIdx >= _pageTableCapacity || DemandBuffer?.MappedData == null) return;

            ((uint*)DemandBuffer.MappedData)[pageIdx >> 5] |= 1u << (int)(pageIdx & 31);

            ref var entry = ref _pageTableCpu[pageIdx];
            entry.Packed |= (uint)VsmPageFlags.Request;

            var pages = (VsmPageEntry*)PageTableBuffer.MappedData;
            pages[pageIdx] = entry;
            _pageTableGpuDirty = true;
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
            uint slotBase = (uint)slot * _physTilesPerSlot;
            uint best = slotBase;
            uint oldest = uint.MaxValue;
            for (uint i = 0; i < _physTilesPerSlot; i++)
            {
                uint physIdx = slotBase + i;
                if (_lruStamp[physIdx] < oldest)
                {
                    oldest = _lruStamp[physIdx];
                    best = physIdx;
                }
            }

            uint evictX = best % VsmSettings.PhysicalTilesXY;
            uint evictY = best / VsmSettings.PhysicalTilesXY;
            ref var ld = ref _resolveLightDesc[slot];
            var table = (VsmPageEntry*)PageTableBuffer.MappedData;
            for (uint i = ld.PageTableBase; i < ld.PageTableBase + ld.PageCount; i++)
            {
                ref VsmPageEntry e = ref table[i];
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
        /// Bake tile bias for traditional MVP paths. OpenTK row-vector order is <c>proj * bias</c>
        /// (matches shadow_bf post-multiply). Prefer shadow_bf with separate bias when available.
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
            if (DepthSampler.Handle != 0)
            {
                _vk.DestroySampler(_device, DepthSampler, null);
                DepthSampler = default;
            }
            if (DepthAtlasView.Handle != 0)
            {
                _vk.DestroyImageView(_device, DepthAtlasView, null);
                DepthAtlasView = default;
            }
            if (DepthAtlasImage.Handle != 0)
            {
                _vk.DestroyImage(_device, DepthAtlasImage, null);
                DepthAtlasImage = default;
            }
            if (DepthAtlasMemory.Handle != 0)
            {
                _vk.FreeMemory(_device, DepthAtlasMemory, null);
                DepthAtlasMemory = default;
            }
        }

        public void Dispose()
        {
            DestroyGpuResources();
            PageTableBuffer?.Dispose();
            DemandBuffer?.Dispose();
            LightDescBuffer?.Dispose();
            GlobalsBuffer?.Dispose();
            PointFaceBuffer?.Dispose();
            _initialized = false;
        }
    }
}
