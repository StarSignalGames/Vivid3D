using System;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Virtual3D.World;

namespace Virtual3D.Draw.VSM
{
    /// <summary>
    /// One directional light: orientation -L, clipmap window, page table, and indirect draws.
    /// </summary>
    public sealed class VSMDirectionalLight
    {
        public int LightId { get; }
        public Vector3 Orientation { get; private set; }
        public Vector3 Right { get; private set; }
        public Vector3 Up { get; private set; }
        public float CenterR { get; private set; }
        public float CenterU { get; private set; }
        public float OriginD { get; private set; }
        public float DepthRange { get; } = 8192f;
        public float Level0Half { get; private set; } = VSMLimits.Level0Half;
        public LightShadowQuality Quality { get; private set; } = LightShadowQuality.Mid;
        public bool Smooth { get; set; }
        public SoftShadowsQuality SoftQuality { get; set; } = SoftShadowsQuality.Mid;
        /// <summary>Receiver bias in world units; uploaded as Level0.w for EvaluateDirectionalVSM.</summary>
        public float ShadowBias { get; set; } = 0.005f;
        /// <summary>Flux world error per meter of camera distance. 0 keeps the Quality-tight bias.</summary>
        public float FluxErrorPerMeter { get; set; }
        public bool Allocated { get; set; }
        public bool DepthShifted { get; private set; }
        /// <summary>True when pages must be cleared/redrawn even if world indices match (e.g. light rotated).</summary>
        public bool ForcePageRebuild { get; private set; }
        /// <summary>
        /// Camera scrolled the clipmap window: remap physical pages by world XY before allocate
        /// so only newly exposed edge pages clear+redraw (full wipe hitch on WASD).
        /// </summary>
        public bool NeedsScrollRemap { get; private set; }
        public uint FrameBudget { get; private set; } = VSMLimits.PagesPerLight;
        public bool RedrawPages { get; private set; }
        /// <summary>Leave the 1-page band only after this many page steps (was 1 → hitch every ~5–10 m).</summary>
        const int ScrollHysteresisPages = 2;

        public int Frame { get; set; }
        public VulkanBuffer? PageTable { get; private set; }
        private readonly VulkanBuffer?[] _requests = new VulkanBuffer[VSMLimits.Frames];
        private readonly VulkanBuffer?[] _staticPageList = new VulkanBuffer[VSMLimits.Frames];
        private readonly VulkanBuffer?[] _dynamicPageList = new VulkanBuffer[VSMLimits.Frames];
        private readonly VulkanBuffer?[] _staticCommands = new VulkanBuffer[VSMLimits.Frames];
        private readonly VulkanBuffer?[] _dynamicCommands = new VulkanBuffer[VSMLimits.Frames];
        private readonly VulkanBuffer?[] _staticRefs = new VulkanBuffer[VSMLimits.Frames];
        private readonly VulkanBuffer?[] _dynamicRefs = new VulkanBuffer[VSMLimits.Frames];
        private readonly VulkanBuffer?[] _staticPacked = new VulkanBuffer[VSMLimits.Frames];
        private readonly VulkanBuffer?[] _dynamicPacked = new VulkanBuffer[VSMLimits.Frames];
        private readonly VulkanBuffer?[] _clearCommands = new VulkanBuffer[VSMLimits.Frames];
        private readonly VulkanBuffer?[] _counters = new VulkanBuffer[VSMLimits.Frames];
        private readonly VulkanBuffer?[] _marks = new VulkanBuffer[VSMLimits.Frames];
        private readonly VulkanBuffer?[] _staticLodCommands = new VulkanBuffer[VSMLimits.Frames];
        private readonly VulkanBuffer?[] _dynamicLodCommands = new VulkanBuffer[VSMLimits.Frames];
        private readonly VulkanBuffer?[] _staticLodRefs = new VulkanBuffer[VSMLimits.Frames];
        private readonly VulkanBuffer?[] _dynamicLodRefs = new VulkanBuffer[VSMLimits.Frames];
        public VulkanBuffer? Requests => _requests[Frame];
        public VulkanBuffer? StaticPageList => _staticPageList[Frame];
        public VulkanBuffer? DynamicPageList => _dynamicPageList[Frame];
        public VulkanBuffer? StaticCommands => _staticCommands[Frame];
        public VulkanBuffer? DynamicCommands => _dynamicCommands[Frame];
        public VulkanBuffer? StaticRefs => _staticRefs[Frame];
        public VulkanBuffer? DynamicRefs => _dynamicRefs[Frame];
        public VulkanBuffer? StaticPacked => _staticPacked[Frame];
        public VulkanBuffer? DynamicPacked => _dynamicPacked[Frame];
        public VulkanBuffer? ClearCommands => _clearCommands[Frame];
        public VulkanBuffer? Counters => _counters[Frame];
        public VulkanBuffer? Marks => _marks[Frame];
        public VulkanBuffer? StaticLodCommands => _staticLodCommands[Frame];
        public VulkanBuffer? DynamicLodCommands => _dynamicLodCommands[Frame];
        public VulkanBuffer? StaticLodRefs => _staticLodRefs[Frame];
        public VulkanBuffer? DynamicLodRefs => _dynamicLodRefs[Frame];

        private readonly VSMPageRequest[] _cpuRequests = new VSMPageRequest[VSMLimits.PagesPerLight];
        /// <summary>Basis last written into the page atlas — lighting must sample with this, not a newer gizmo pose.</summary>
        private Vector3 _bakedOrientation = -Vector3.UnitY;
        private Vector3 _bakedRight = Vector3.UnitX;
        private Vector3 _bakedUp = Vector3.UnitZ;
        private float _bakedCenterR;
        private float _bakedCenterU;
        private float _bakedOriginD;
        private bool _hasBaked;
        private bool _hasDepth;
        private int _anchorPageX;
        private int _anchorPageY;
        private int _layoutVersion = -1;
        VSMPageGpu[]? _remapOldPages;
        VSMPageGpu[]? _remapNewPages;
        /// <summary>Shadow map updates snap to this step so gizmo drag does not rebuild every pixel.</summary>
        private const float OrientationSnapDegrees = 1.25f;

        public VSMDirectionalLight(int lightId) => LightId = lightId;

        public void CreateBuffers(Vk vk, Device device, PhysicalDevice physical)
        {
            PageTable = Create(vk, device, physical, (ulong)(VSMLimits.PagesPerLight * 16));
            ulong cmds = (ulong)VSMLimits.MaxCommands * 20u;
            ulong refs = (ulong)VSMLimits.MaxCommands * 8u;
            // The depth shader reads the instance buffer by slot. This binding stays
            // only so the cull set layout does not shift.
            ulong packed = 256u;
            for (int frame = 0; frame < VSMLimits.Frames; frame++)
            {
                _requests[frame] = Create(vk, device, physical, (ulong)(VSMLimits.PagesPerLight * 32));
                _staticPageList[frame] = Create(vk, device, physical, 256u * 4u);
                _dynamicPageList[frame] = Create(vk, device, physical, 256u * 4u);
                _staticCommands[frame] = Create(vk, device, physical, cmds, BufferUsageFlags.IndirectBufferBit);
                _dynamicCommands[frame] = Create(vk, device, physical, cmds, BufferUsageFlags.IndirectBufferBit);
                _staticRefs[frame] = Create(vk, device, physical, refs);
                _dynamicRefs[frame] = Create(vk, device, physical, refs);
                _staticPacked[frame] = Create(vk, device, physical, packed);
                _dynamicPacked[frame] = Create(vk, device, physical, packed);
                _clearCommands[frame] = Create(vk, device, physical, 256u * 16u, BufferUsageFlags.IndirectBufferBit);
                _counters[frame] = Create(vk, device, physical, VSMLimits.CounterBytes, BufferUsageFlags.IndirectBufferBit);
                _marks[frame] = Create(vk, device, physical, 256u * 4u);
                _staticLodCommands[frame] = Create(vk, device, physical, cmds, BufferUsageFlags.IndirectBufferBit);
                _dynamicLodCommands[frame] = Create(vk, device, physical, cmds, BufferUsageFlags.IndirectBufferBit);
                _staticLodRefs[frame] = Create(vk, device, physical, refs);
                _dynamicLodRefs[frame] = Create(vk, device, physical, refs);
            }

            var blank = new VSMPageGpu[VSMLimits.PagesPerLight];
            for (int i = 0; i < blank.Length; i++)
                blank[i].Physical = VSMLimits.PhysicalNone;
            Write(PageTable, blank);
        }

        public VSMPageRequest[] RequestsCpu => _cpuRequests;

        public void SetQuality(LightShadowQuality quality)
        {
            float half = VSMLimits.Level0HalfFor(quality);
            if (quality == Quality && MathF.Abs(half - Level0Half) < 0.01f)
                return;
            Quality = quality;
            Level0Half = half;
            Allocated = false;
            _hasBaked = false;
            _hasDepth = false;
            DepthShifted = true;
        }

        public bool Prepare(Vector3 orientation, Vector3 camera, Vector3 cameraForward, bool staticChanged, bool dynamicMoved)
        {
            NeedsScrollRemap = false;
            if (_layoutVersion != VSMLimits.ClipmapLayoutVersion)
            {
                _layoutVersion = VSMLimits.ClipmapLayoutVersion;
                Allocated = false;
                _hasBaked = false;
                _hasDepth = false;
                DepthShifted = true;
            }
            if (orientation.LengthSquared < 1e-8f)
                orientation = -Vector3.UnitZ;
            orientation.Normalize();
            // Snap so continuous gizmo drag only rebuilds when the map actually changes.
            Vector3 snapped = SnapDirection(orientation, OrientationSnapDegrees);
            bool dirChanged = !_hasBaked || Vector3.Dot(_bakedOrientation, snapped) < 0.99999f;

            Vector3 worldUp = MathF.Abs(Vector3.Dot(snapped, Vector3.UnitY)) > 0.99f ? Vector3.UnitZ : Vector3.UnitY;
            Vector3 right = Vector3.Normalize(Vector3.Cross(worldUp, snapped));
            Vector3 up = Vector3.Normalize(Vector3.Cross(snapped, right));

            // Scroll test uses the basis we will sample with (baked unless direction is changing).
            Vector3 scrollRight = dirChanged ? right : (_hasBaked ? _bakedRight : right);
            Vector3 scrollUp = dirChanged ? up : (_hasBaked ? _bakedUp : up);
            float page0 = VSMLimits.PageWorldSize(0, Level0Half);
            // Center on the camera (Unreal directional clipmaps do the same).
            // Pushing the focus forward left the wall/ceiling *behind* the camera
            // outside the near rings — those are the occluders for the far wall, so
            // looking ahead then strafing dropped their pages and lit the far end.
            Vector3 focus = camera;
            float camR = Vector3.Dot(focus, scrollRight);
            float camU = Vector3.Dot(focus, scrollUp);
            int pageX = (int)MathF.Floor(camR / page0);
            int pageY = (int)MathF.Floor(camU / page0);
            // Scroll when the camera leaves the hysteresis band around the anchor.
            bool scrolled = _hasBaked
                && (Math.Abs(pageX - _anchorPageX) > ScrollHysteresisPages
                    || Math.Abs(pageY - _anchorPageY) > ScrollHysteresisPages);

            float cameraDepth = Vector3.Dot(camera, dirChanged ? snapped : (_hasBaked ? _bakedOrientation : snapped));
            bool depthShift = false;
            if (dirChanged || !_hasDepth)
            {
                depthShift = true;
            }
            else
            {
                float slack = DepthRange * 0.15f;
                if (cameraDepth < OriginD + slack || cameraDepth > OriginD + DepthRange - slack)
                    depthShift = true;
            }

            // Unreal-style clipmap cache: scroll remaps resident pages by world XY and
            // only clears+draws the new edge. Static wall umbras stay in the atlas.
            // A full wipe on every hysteresis step raced in-flight frames and rebuilt
            // pages without the same occluders (hard lit diagonal after a small move).
            // Dir/depth/static still force a full rebuild. Dynamic dirty volumes unchanged.
            ForcePageRebuild = !Allocated || depthShift || dirChanged || staticChanged;
            if (scrolled || ForcePageRebuild)
            {
                if (scrolled || !_hasBaked || dirChanged)
                {
                    _anchorPageX = pageX;
                    _anchorPageY = pageY;
                }
                if (!dirChanged && _hasBaked)
                {
                    Orientation = _bakedOrientation;
                    Right = _bakedRight;
                    Up = _bakedUp;
                }
                else
                {
                    Orientation = snapped;
                    Right = right;
                    Up = up;
                }
                CenterR = _anchorPageX * page0;
                CenterU = _anchorPageY * page0;
                if (dirChanged || !_hasDepth || depthShift)
                {
                    OriginD = Vector3.Dot(camera, snapped) - DepthRange * 0.5f;
                    _hasDepth = true;
                }
                DepthShifted = depthShift || dirChanged;
                FillRequests();
                RedrawPages = true;
                // Full page budget on scroll — trickle left incomplete pages (broken bridge in FS).
                FrameBudget = (uint)VSMLimits.PagesPerLight;
                if (scrolled && !ForcePageRebuild && Allocated)
                {
                    NeedsScrollRemap = true;
                    ForcePageRebuild = false;
                }
                else
                {
                    NeedsScrollRemap = false;
                    ForcePageRebuild = true;
                }
                return true;
            }

            // Dynamic-only: keep baked light basis; allocate marks dirty pages from volumes.
            if (dynamicMoved && Allocated)
            {
                if (_hasBaked)
                {
                    Orientation = _bakedOrientation;
                    Right = _bakedRight;
                    Up = _bakedUp;
                    OriginD = _bakedOriginD;
                    CenterR = _bakedCenterR;
                    CenterU = _bakedCenterU;
                }
                else
                {
                    Orientation = snapped;
                    Right = right;
                    Up = up;
                    CenterR = _anchorPageX * page0;
                    CenterU = _anchorPageY * page0;
                }
                DepthShifted = false;
                ForcePageRebuild = false;
                FillRequests();
                RedrawPages = true;
                FrameBudget = (uint)VSMLimits.PagesPerLight;
                return true;
            }

            return false;
        }

        /// <summary>GPU lighting constants must match the atlas — use baked basis until pages finish redrawing.</summary>
        public VSMLightGpu ToGpuBaked()
        {
            if (!_hasBaked)
                return ToGpuCurrent();
            return BuildGpu(_bakedOrientation, _bakedRight, _bakedUp, _bakedOriginD, _bakedCenterR, _bakedCenterU);
        }

        /// <summary>Current basis for depth redraw / push constants.</summary>
        public VSMLightGpu ToGpuCurrent()
            => BuildGpu(Orientation, Right, Up, OriginD, CenterR, CenterU);

        public VSMLightGpu ToGpu() => ToGpuCurrent();

        public void CommitBake()
        {
            _bakedOrientation = Orientation;
            _bakedRight = Right;
            _bakedUp = Up;
            _bakedOriginD = OriginD;
            _bakedCenterR = CenterR;
            _bakedCenterU = CenterU;
            _hasBaked = true;
        }

        public void ClearRedrawFlags()
        {
            RedrawPages = false;
            ForcePageRebuild = false;
            DepthShifted = false;
        }

        private VSMLightGpu BuildGpu(Vector3 orientation, Vector3 right, Vector3 up, float originD, float centerR, float centerU)
        {
            // Orientation.w: 1 + softTier (0 hard, 1 Low, 2 Mid, 3 High). Still > 0.5 when active.
            float softTier = 0f;
            if (Smooth)
            {
                softTier = SoftQuality switch
                {
                    SoftShadowsQuality.Low => 1f,
                    SoftShadowsQuality.Mid => 2f,
                    SoftShadowsQuality.High => 3f,
                    _ => 2f
                };
            }
            var gpu = new VSMLightGpu
            {
                Orientation = new Vector4(orientation, 1f + softTier),
                Right = new Vector4(right, VSMLimits.PageResolution),
                Up = new Vector4(up, VSMLimits.AtlasPagesX),
                Depth = new Vector4(originD, DepthRange, centerR, centerU)
            };
            gpu.Level0 = LevelVectorAt(0, centerR, centerU);
            // Level0.w was unused half-page; carry ShadowBias for the lighting shader.
            gpu.Level0.W = ShadowBias > 1e-6f ? ShadowBias : 0.005f;
            gpu.Level1 = LevelVectorAt(1, centerR, centerU);
            gpu.Level1.W = MathF.Max(FluxErrorPerMeter, 0f);
            gpu.Level2 = LevelVectorAt(2, centerR, centerU);
            gpu.Level3 = LevelVectorAt(3, centerR, centerU);
            return gpu;
        }

        private static Vector3 SnapDirection(Vector3 direction, float stepDegrees)
        {
            direction.Normalize();
            float step = stepDegrees * (MathF.PI / 180f);
            if (step < 1e-5f)
                return direction;
            float elevation = MathF.Asin(Math.Clamp(direction.Y, -1f, 1f));
            float azimuth = MathF.Atan2(direction.X, direction.Z);
            elevation = MathF.Round(elevation / step) * step;
            azimuth = MathF.Round(azimuth / step) * step;
            float ce = MathF.Cos(elevation);
            var snapped = new Vector3(ce * MathF.Sin(azimuth), MathF.Sin(elevation), ce * MathF.Cos(azimuth));
            return snapped.LengthSquared > 1e-8f ? Vector3.Normalize(snapped) : direction;
        }

        private Vector4 LevelVectorAt(int level, float centerR, float centerU)
        {
            float pageWorld = VSMLimits.PageWorldSize(level, Level0Half);
            int originX = (int)MathF.Floor(centerR / pageWorld) - VSMLimits.VirtualPerAxis / 2;
            int originY = (int)MathF.Floor(centerU / pageWorld) - VSMLimits.VirtualPerAxis / 2;
            return new Vector4(originX, originY, pageWorld, pageWorld * 0.5f);
        }

        private void FillRequests()
        {
            for (int level = 0; level < VSMLimits.Levels; level++)
            {
                float pageWorld = VSMLimits.PageWorldSize(level, Level0Half);
                int camPageX = (int)MathF.Floor(CenterR / pageWorld);
                int camPageY = (int)MathF.Floor(CenterU / pageWorld);
                int originX = camPageX - VSMLimits.VirtualPerAxis / 2;
                int originY = camPageY - VSMLimits.VirtualPerAxis / 2;
                for (int ly = 0; ly < VSMLimits.VirtualPerAxis; ly++)
                {
                    for (int lx = 0; lx < VSMLimits.VirtualPerAxis; lx++)
                    {
                        int worldX = originX + lx;
                        int worldY = originY + ly;
                        // Window-linear slots (lx/ly), not world&7. Toroidal Mod only
                        // matched sampling when origin was 8-aligned; otherwise the page
                        // table entry and the eval lookup disagreed and read as lit holes.
                        int slot = level * VSMLimits.PagesPerLevel + ly * VSMLimits.VirtualPerAxis + lx;
                        _cpuRequests[slot] = new VSMPageRequest
                        {
                            WorldX = worldX,
                            WorldY = worldY,
                            CenterR = (worldX + 0.5f) * pageWorld,
                            CenterU = (worldY + 0.5f) * pageWorld,
                            Half = pageWorld * 0.5f * (1f + 1f / VSMLimits.PageResolution),
                            PageWorld = pageWorld,
                            Level = (uint)level
                        };
                    }
                }
            }
        }

        /// <summary>
        /// After a camera scroll, move physical atlas pages to the slots that now request the
        /// same world XY. Toroidal slot indices shift on scroll, so without this every page
        /// looks like a miss and allocate redraws the whole window.
        /// </summary>
        public unsafe void RemapPageTableToRequests(VSMPagePool pool)
        {
            NeedsScrollRemap = false;
            if (PageTable?.MappedData == null || pool.FreeList?.MappedData == null)
                return;

            int pageCount = VSMLimits.PagesPerLight;
            if (_remapOldPages == null || _remapOldPages.Length != pageCount)
                _remapOldPages = new VSMPageGpu[pageCount];
            if (_remapNewPages == null || _remapNewPages.Length != pageCount)
                _remapNewPages = new VSMPageGpu[pageCount];
            var oldPages = _remapOldPages;
            var newPages = _remapNewPages;
            Array.Clear(newPages, 0, pageCount);
            fixed (VSMPageGpu* dst = oldPages)
                System.Buffer.MemoryCopy(PageTable.MappedData, dst, (ulong)(pageCount * sizeof(VSMPageGpu)), (ulong)(pageCount * sizeof(VSMPageGpu)));

            // Per-level: (worldX, worldY) → old physical+state. Linear scan is fine (64/level).
            Span<bool> claimed = stackalloc bool[pageCount];
            claimed.Clear();
            for (int level = 0; level < VSMLimits.Levels; level++)
            {
                int begin = level * VSMLimits.PagesPerLevel;
                int end = begin + VSMLimits.PagesPerLevel;
                for (int slot = begin; slot < end; slot++)
                {
                    var req = _cpuRequests[slot];
                    int found = -1;
                    for (int old = begin; old < end; old++)
                    {
                        if (claimed[old])
                            continue;
                        var page = oldPages[old];
                        if (page.Physical == VSMLimits.PhysicalNone)
                            continue;
                        if (page.WorldX == req.WorldX && page.WorldY == req.WorldY)
                        {
                            found = old;
                            break;
                        }
                    }

                    if (found >= 0)
                    {
                        claimed[found] = true;
                        newPages[slot] = oldPages[found];
                    }
                    else
                    {
                        newPages[slot] = new VSMPageGpu
                        {
                            Physical = VSMLimits.PhysicalNone,
                            State = VSMLimits.StateEmpty,
                            WorldX = req.WorldX,
                            WorldY = req.WorldY
                        };
                    }
                }
            }

            // Return physicals that left the window so allocate can claim them for new edges.
            int* freeCountPtr = (int*)((byte*)pool.FreeList.MappedData + VSMLimits.PhysicalPages * sizeof(uint));
            uint* freeList = (uint*)pool.FreeList.MappedData;
            int freeCount = *freeCountPtr;
            for (int i = 0; i < pageCount; i++)
            {
                if (claimed[i])
                    continue;
                uint physical = oldPages[i].Physical;
                if (physical == VSMLimits.PhysicalNone)
                    continue;
                if ((uint)freeCount >= (uint)VSMLimits.PhysicalPages)
                    break;
                freeList[freeCount++] = physical;
            }
            *freeCountPtr = freeCount;

            // Coarse rings catch behind-camera walls/ceilings that occlude the far
            // end of the view. Mark those pages dirty so they re-draw without wiping
            // the sharp near cache (levels 0–1).
            int coarseBegin = Math.Max(0, VSMLimits.Levels - 2) * VSMLimits.PagesPerLevel;
            for (int i = coarseBegin; i < pageCount; i++)
            {
                if (newPages[i].Physical == VSMLimits.PhysicalNone)
                    continue;
                newPages[i].State = VSMLimits.StateDynamicNeedsUpdate;
            }
            Write(PageTable, newPages);
        }

        private static VulkanBuffer Create(Vk vk, Device device, PhysicalDevice physical, ulong size, BufferUsageFlags extra = 0)
        {
            return new VulkanBuffer(vk, device, physical, size,
                BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferSrcBit | BufferUsageFlags.TransferDstBit | extra,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, "vsm");
        }

        public static unsafe void Write<T>(VulkanBuffer buffer, T[] data) where T : unmanaged
            => Write(buffer, data.AsSpan());

        public static unsafe void Write<T>(VulkanBuffer buffer, ReadOnlySpan<T> data) where T : unmanaged
        {
            if (buffer.MappedData == null || data.Length == 0)
                return;
            fixed (T* src = data)
                System.Buffer.MemoryCopy(src, buffer.MappedData, buffer.Size, (ulong)(data.Length * sizeof(T)));
        }
    }

    /// <summary>Per-light owner used by <see cref="VSMSystemManager"/>.</summary>
    public sealed class VSMContext
    {
        public VSMDirectionalLight Light { get; }
        public VSMContext(int lightId) => Light = new VSMDirectionalLight(lightId);
    }
}
