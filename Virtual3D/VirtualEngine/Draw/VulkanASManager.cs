using System;
using System.Collections.Generic;
using Silk.NET.Vulkan;
using Virtual3D.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Virtual3D.World;
using Virtual3D.Core;
using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    public unsafe class VulkanASManager : IDisposable
    {
        private const int FrameSlots = 2;
        private const ulong BlasFenceTimeoutNs = 5_000_000_000UL;
        private const int MaxBlasCompactQueries = 16;

        private VulkanRTContext _ctx;
        private readonly AccelerationStructureKHR[] _tlas = new AccelerationStructureKHR[FrameSlots];
        private readonly VulkanBuffer?[] _tlasBuffer = new VulkanBuffer?[FrameSlots];
        private readonly VulkanBuffer?[] _instanceBuffer = new VulkanBuffer?[FrameSlots];
        private readonly VulkanBuffer?[] _tlasScratchBuffer = new VulkanBuffer?[FrameSlots];
        private CommandPool _tlasCommandPool;
        private Dictionary<ulong, VulkanBuffer> _blasBufferMap = new Dictionary<ulong, VulkanBuffer>();
        private Fence _blasFence;
        private QueryPool _blasCompactQueryPool;
        private bool _blasSubmitLive;
        private CommandPool _blasLivePool;
        private CommandBuffer _blasLiveCmd;
        private VulkanBuffer? _blasLiveScratch;
        /// <summary>One or more BLAS handles waiting on <see cref="_blasFence"/> (batch chunk builds).</summary>
        private AccelerationStructureKHR[]? _blasLiveHandles;
        private ulong[]? _blasLiveAllocatedSizes;
        private bool _blasLiveAllowCompact;
        /// <summary>Mesh waiting for <see cref="_blasLiveHandles"/> once the fence signals.</summary>
        private Mesh? _blasLiveOwner;

        /// <summary>TLAS for the active frame slot (defaults to 0).</summary>
        public AccelerationStructureKHR TLAS => _tlas[0];

        public AccelerationStructureKHR GetTLAS(int frameIdx)
        {
            int slot = FrameSlot(frameIdx);
            return _tlas[slot];
        }

        public VulkanASManager(VulkanRTContext ctx)
        {
            _ctx = ctx;

            var poolInfo = new CommandPoolCreateInfo
            {
                SType = StructureType.CommandPoolCreateInfo,
                QueueFamilyIndex = _ctx.QueueFamilyIndex,
                Flags = CommandPoolCreateFlags.ResetCommandBufferBit
            };
            _ctx.Vk.CreateCommandPool(_ctx.Device, &poolInfo, null, out _tlasCommandPool);

            var fenceInfo = new FenceCreateInfo
            {
                SType = StructureType.FenceCreateInfo,
                Flags = FenceCreateFlags.SignaledBit
            };
            _ctx.Vk.CreateFence(_ctx.Device, &fenceInfo, null, out _blasFence);

            var queryInfo = new QueryPoolCreateInfo
            {
                SType = StructureType.QueryPoolCreateInfo,
                QueryType = QueryType.AccelerationStructureCompactedSizeKhr,
                QueryCount = MaxBlasCompactQueries
            };
            if (_ctx.Vk.CreateQueryPool(_ctx.Device, &queryInfo, null, out _blasCompactQueryPool) != Result.Success)
                _blasCompactQueryPool = default;
        }

        private static int FrameSlot(int frameIdx)
        {
            if (frameIdx < 0) return 0;
            return frameIdx % FrameSlots;
        }

        public ulong GetBLASDeviceAddress(AccelerationStructureKHR blas)
        {
            var addressInfo = new AccelerationStructureDeviceAddressInfoKHR
            {
                SType = StructureType.AccelerationStructureDeviceAddressInfoKhr,
                AccelerationStructure = blas
            };
            return _ctx.ASExtension.GetAccelerationStructureDeviceAddress(_ctx.Device, &addressInfo);
        }

        /// <summary>
        /// Create BLAS storage only (no GPU build). For callers that rebuild on the
        /// render command buffer via <see cref="CmdBuildSkeletalBLAS"/> (particle reflections).
        /// Must not use <see cref="CreateBLAS"/> — that path quarantines and returns a null handle.
        /// </summary>
        public AccelerationStructureKHR AllocateBLAS(uint vertexCount, uint indexCount, bool allowUpdate = false)
        {
            if (vertexCount == 0 || indexCount < 3)
                return default;

            var geometry = new AccelerationStructureGeometryKHR
            {
                SType = StructureType.AccelerationStructureGeometryKhr,
                GeometryType = GeometryTypeKHR.TrianglesKhr,
                Flags = GeometryFlagsKHR.OpaqueBitKhr
            };

            geometry.Geometry.Triangles = new AccelerationStructureGeometryTrianglesDataKHR
            {
                SType = StructureType.AccelerationStructureGeometryTrianglesDataKhr,
                VertexFormat = Format.R32G32B32Sfloat,
                VertexStride = (ulong)sizeof(RTVertex),
                MaxVertex = vertexCount - 1,
                IndexType = IndexType.Uint32
            };

            var flags = BuildAccelerationStructureFlagsKHR.PreferFastTraceBitKhr;
            if (allowUpdate) flags |= BuildAccelerationStructureFlagsKHR.AllowUpdateBitKhr;

            var buildInfo = new AccelerationStructureBuildGeometryInfoKHR
            {
                SType = StructureType.AccelerationStructureBuildGeometryInfoKhr,
                Type = AccelerationStructureTypeKHR.BottomLevelKhr,
                Flags = flags,
                Mode = BuildAccelerationStructureModeKHR.BuildKhr,
                GeometryCount = 1,
                PGeometries = &geometry
            };

            uint triCount = indexCount / 3;
            AccelerationStructureBuildSizesInfoKHR sizeInfo = new AccelerationStructureBuildSizesInfoKHR
            {
                SType = StructureType.AccelerationStructureBuildSizesInfoKhr
            };
            _ctx.ASExtension.GetAccelerationStructureBuildSizes(
                _ctx.Device, AccelerationStructureBuildTypeKHR.DeviceKhr, &buildInfo, &triCount, &sizeInfo);

            var asBuffer = new VulkanBuffer(
                _ctx.Vk, _ctx.Device, _ctx.PhysicalDevice,
                sizeInfo.AccelerationStructureSize,
                BufferUsageFlags.AccelerationStructureStorageBitKhr | BufferUsageFlags.ShaderDeviceAddressBit,
                MemoryPropertyFlags.DeviceLocalBit,
                "as.BLAS.Alloc");

            var createInfo = new AccelerationStructureCreateInfoKHR
            {
                SType = StructureType.AccelerationStructureCreateInfoKhr,
                Buffer = asBuffer.Buffer,
                Size = sizeInfo.AccelerationStructureSize,
                Type = AccelerationStructureTypeKHR.BottomLevelKhr
            };

            AccelerationStructureKHR handle;
            _ctx.ASExtension.CreateAccelerationStructure(_ctx.Device, &createInfo, null, &handle);
            _blasBufferMap[handle.Handle] = asBuffer;
            return handle;
        }

        /// <param name="owner">
        /// When the build cannot finish immediately, the AS is held until
        /// <see cref="TryTakeCompletedBlas"/> — never expose an in-flight BLAS to the TLAS.
        /// </param>
        public AccelerationStructureKHR CreateBLAS(ulong vertexAddress, ulong indexAddress, uint vertexCount, uint indexCount, bool allowUpdate = false, Mesh? owner = null)
        {
            if (!TryEnqueueBlasBuilds(owner, new[]
                {
                    (vertexAddress, indexAddress, vertexCount, indexCount)
                }, allowUpdate))
                return default;
            return default;
        }

        /// <summary>
        /// Build several BLAS in one submit (spatial chunks). Quarantines all handles until
        /// <see cref="TryTakeCompletedBlasBatch"/>. Returns false if the fence/quarantine is busy.
        /// </summary>
        public bool TryEnqueueBlasBuilds(
            Mesh? owner,
            (ulong vertexAddress, ulong indexAddress, uint vertexCount, uint indexCount)[] parts,
            bool allowUpdate = false)
        {
            if (parts == null || parts.Length == 0)
                return false;

            var fence = _blasFence;
            if (_ctx.Vk.GetFenceStatus(_ctx.Device, fence) != Result.Success
                || (_blasLiveHandles != null && _blasLiveHandles.Length > 0))
                return false;

            if (parts.Length > MaxBlasCompactQueries)
                return false;

            var flags = BuildAccelerationStructureFlagsKHR.PreferFastTraceBitKhr;
            if (allowUpdate)
                flags |= BuildAccelerationStructureFlagsKHR.AllowUpdateBitKhr;
            else
                flags |= BuildAccelerationStructureFlagsKHR.AllowCompactionBitKhr;

            var handles = new AccelerationStructureKHR[parts.Length];
            var allocatedSizes = new ulong[parts.Length];
            var geometries = new AccelerationStructureGeometryKHR[parts.Length];
            var ranges = new AccelerationStructureBuildRangeInfoKHR[parts.Length];
            var buildInfos = new AccelerationStructureBuildGeometryInfoKHR[parts.Length];
            ulong maxScratch = 0;

            for (int i = 0; i < parts.Length; i++)
            {
                var (vertexAddress, indexAddress, vertexCount, indexCount) = parts[i];
                if (vertexCount == 0 || indexCount < 3)
                {
                    for (int j = 0; j < i; j++)
                        DestroyBLAS(handles[j]);
                    return false;
                }

                var geometry = new AccelerationStructureGeometryKHR
                {
                    SType = StructureType.AccelerationStructureGeometryKhr,
                    GeometryType = GeometryTypeKHR.TrianglesKhr,
                    Flags = GeometryFlagsKHR.OpaqueBitKhr
                };
                geometry.Geometry.Triangles = new AccelerationStructureGeometryTrianglesDataKHR
                {
                    SType = StructureType.AccelerationStructureGeometryTrianglesDataKhr,
                    VertexFormat = Format.R32G32B32Sfloat,
                    VertexData = new DeviceOrHostAddressConstKHR { DeviceAddress = vertexAddress },
                    VertexStride = (ulong)sizeof(RTVertex),
                    MaxVertex = vertexCount - 1,
                    IndexType = IndexType.Uint32,
                    IndexData = new DeviceOrHostAddressConstKHR { DeviceAddress = indexAddress }
                };

                var buildInfo = new AccelerationStructureBuildGeometryInfoKHR
                {
                    SType = StructureType.AccelerationStructureBuildGeometryInfoKhr,
                    Type = AccelerationStructureTypeKHR.BottomLevelKhr,
                    Flags = flags,
                    Mode = BuildAccelerationStructureModeKHR.BuildKhr,
                    GeometryCount = 1,
                    PGeometries = &geometry
                };

                uint triCount = indexCount / 3;
                var sizeInfo = new AccelerationStructureBuildSizesInfoKHR
                {
                    SType = StructureType.AccelerationStructureBuildSizesInfoKhr
                };
                _ctx.ASExtension.GetAccelerationStructureBuildSizes(
                    _ctx.Device, AccelerationStructureBuildTypeKHR.DeviceKhr, &buildInfo, &triCount, &sizeInfo);

                var asBuffer = new VulkanBuffer(
                    _ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, sizeInfo.AccelerationStructureSize,
                    BufferUsageFlags.AccelerationStructureStorageBitKhr | BufferUsageFlags.ShaderDeviceAddressBit,
                    MemoryPropertyFlags.DeviceLocalBit, "as.BLAS");
                var createInfo = new AccelerationStructureCreateInfoKHR
                {
                    SType = StructureType.AccelerationStructureCreateInfoKhr,
                    Buffer = asBuffer.Buffer,
                    Size = sizeInfo.AccelerationStructureSize,
                    Type = AccelerationStructureTypeKHR.BottomLevelKhr
                };
                AccelerationStructureKHR handle;
                _ctx.ASExtension.CreateAccelerationStructure(_ctx.Device, &createInfo, null, &handle);
                _blasBufferMap[handle.Handle] = asBuffer;
                handles[i] = handle;
                allocatedSizes[i] = sizeInfo.AccelerationStructureSize;
                geometries[i] = geometry;
                ranges[i] = new AccelerationStructureBuildRangeInfoKHR
                {
                    PrimitiveCount = triCount,
                    PrimitiveOffset = 0,
                    FirstVertex = 0,
                    TransformOffset = 0
                };
                buildInfos[i] = buildInfo;
                if (sizeInfo.BuildScratchSize > maxScratch)
                    maxScratch = sizeInfo.BuildScratchSize;
            }

            var scratchBuffer = new VulkanBuffer(
                _ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, maxScratch,
                BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit,
                MemoryPropertyFlags.DeviceLocalBit, "as.BLAS.Scratch");
            ulong scratchAddr = scratchBuffer.GetDeviceAddress();

            var poolInfo = new CommandPoolCreateInfo
            {
                SType = StructureType.CommandPoolCreateInfo,
                QueueFamilyIndex = _ctx.QueueFamilyIndex,
                Flags = CommandPoolCreateFlags.TransientBit
            };
            _ctx.Vk.CreateCommandPool(_ctx.Device, &poolInfo, null, out var pool);
            var allocInfo = new CommandBufferAllocateInfo
            {
                SType = StructureType.CommandBufferAllocateInfo,
                CommandPool = pool,
                Level = CommandBufferLevel.Primary,
                CommandBufferCount = 1
            };
            _ctx.Vk.AllocateCommandBuffers(_ctx.Device, &allocInfo, out var cmd);
            var beginInfo = new CommandBufferBeginInfo
            {
                SType = StructureType.CommandBufferBeginInfo,
                Flags = CommandBufferUsageFlags.OneTimeSubmitBit
            };
            _ctx.Vk.BeginCommandBuffer(cmd, &beginInfo);

            var hostBarrier = new MemoryBarrier
            {
                SType = StructureType.MemoryBarrier,
                SrcAccessMask = AccessFlags.HostWriteBit,
                DstAccessMask = AccessFlags.AccelerationStructureReadBitKhr
            };
            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 1, &hostBarrier, 0, null, 0, null);

            fixed (AccelerationStructureGeometryKHR* pGeos = geometries)
            fixed (AccelerationStructureBuildRangeInfoKHR* pRanges = ranges)
            {
                for (int i = 0; i < parts.Length; i++)
                {
                    var bInfo = buildInfos[i];
                    bInfo.DstAccelerationStructure = handles[i];
                    bInfo.ScratchData.DeviceAddress = scratchAddr;
                    bInfo.PGeometries = pGeos + i;
                    var pRInfo = pRanges + i;
                    _ctx.ASExtension.CmdBuildAccelerationStructures(cmd, 1, &bInfo, &pRInfo);
                    var barrier = new MemoryBarrier
                    {
                        SType = StructureType.MemoryBarrier,
                        SrcAccessMask = AccessFlags.AccelerationStructureWriteBitKhr,
                        DstAccessMask = AccessFlags.AccelerationStructureReadBitKhr
                            | AccessFlags.AccelerationStructureWriteBitKhr
                    };
                    VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 1, &barrier, 0, null, 0, null);
                }
            }

            bool canCompact = !allowUpdate && _blasCompactQueryPool.Handle != 0;
            if (canCompact)
            {
                _ctx.Vk.CmdResetQueryPool(cmd, _blasCompactQueryPool, 0, (uint)parts.Length);
                fixed (AccelerationStructureKHR* pHandles = handles)
                {
                    _ctx.ASExtension.CmdWriteAccelerationStructuresProperties(
                        cmd, (uint)parts.Length, pHandles,
                        QueryType.AccelerationStructureCompactedSizeKhr,
                        _blasCompactQueryPool, 0);
                }
            }

            _ctx.Vk.EndCommandBuffer(cmd);

            FreeQuarantinedBlasResources(destroyAs: false);
            _ctx.Vk.ResetFences(_ctx.Device, 1, &fence);
            _ctx.SafeSubmit(cmd, fence);

            _blasSubmitLive = true;
            _blasLivePool = pool;
            _blasLiveCmd = cmd;
            _blasLiveScratch = scratchBuffer;
            _blasLiveHandles = handles;
            _blasLiveAllocatedSizes = allocatedSizes;
            _blasLiveAllowCompact = canCompact;
            _blasLiveOwner = owner;
            return true;
        }

        /// <summary>True while a BLAS submit is in flight or waiting to be taken.</summary>
        public bool HasQuarantinedBlas => _blasLiveHandles != null && _blasLiveHandles.Length > 0;

        /// <summary>
        /// When a previous single <see cref="CreateBLAS"/> finished, returns its AS.
        /// For batches use <see cref="TryTakeCompletedBlasBatch"/>.
        /// </summary>
        public bool TryTakeCompletedBlas(out AccelerationStructureKHR blas, out Mesh? owner)
        {
            blas = default;
            owner = null;
            if (!TryTakeCompletedBlasBatch(out var batch, out owner) || batch.Length == 0)
                return false;
            blas = batch[0];
            // Orphan extras if a single-take path drained a batch — destroy leftovers.
            for (int i = 1; i < batch.Length; i++)
            {
                if (batch[i].Handle != 0)
                    DestroyBLAS(batch[i]);
            }
            return blas.Handle != 0;
        }

        /// <summary>
        /// When a previous BLAS submit finished, returns all AS handles (1 for single, N for chunk batch).
        /// Static builds may be compacted in-place before return (AllowCompaction).
        /// </summary>
        public bool TryTakeCompletedBlasBatch(out AccelerationStructureKHR[] blases, out Mesh? owner)
        {
            blases = Array.Empty<AccelerationStructureKHR>();
            owner = null;
            if (!_blasSubmitLive || _blasLiveHandles == null || _blasLiveHandles.Length == 0)
                return false;
            if (_ctx.Vk.GetFenceStatus(_ctx.Device, _blasFence) != Result.Success)
                return false;

            blases = _blasLiveHandles;
            owner = _blasLiveOwner;
            bool allowCompact = _blasLiveAllowCompact;
            ulong[]? allocated = _blasLiveAllocatedSizes;
            _blasLiveHandles = null;
            _blasLiveOwner = null;
            _blasLiveAllocatedSizes = null;
            _blasLiveAllowCompact = false;
            FreeQuarantinedBlasResources(destroyAs: false);

            if (allowCompact && allocated != null && blases.Length > 0)
                CompactBlasBatch(blases, allocated);

            return blases.Length > 0;
        }

        /// <summary>
        /// Replace uncompacted BLAS with smaller copies when the driver reports a win.
        /// Runs a short sync submit — only after the build fence already signaled.
        /// </summary>
        private void CompactBlasBatch(AccelerationStructureKHR[] handles, ulong[] allocatedSizes)
        {
            if (_blasCompactQueryPool.Handle == 0 || handles.Length == 0)
                return;

            int n = handles.Length;
            var compacted = new ulong[n];
            fixed (ulong* pSizes = compacted)
            {
                var qr = _ctx.Vk.GetQueryPoolResults(
                    _ctx.Device, _blasCompactQueryPool, 0, (uint)n,
                    (nuint)(sizeof(ulong) * n), pSizes, sizeof(ulong),
                    QueryResultFlags.Result64Bit);
                if (qr != Result.Success)
                    return;
            }

            bool any = false;
            for (int i = 0; i < n; i++)
            {
                if (compacted[i] > 0 && compacted[i] < allocatedSizes[i])
                {
                    any = true;
                    break;
                }
            }
            if (!any)
                return;

            var dstHandles = new AccelerationStructureKHR[n];
            for (int i = 0; i < n; i++)
            {
                ulong destSize = compacted[i] > 0 && compacted[i] < allocatedSizes[i]
                    ? compacted[i]
                    : allocatedSizes[i];
                if (destSize == allocatedSizes[i] || destSize == 0)
                {
                    dstHandles[i] = default; // keep original
                    continue;
                }

                var asBuffer = new VulkanBuffer(
                    _ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, destSize,
                    BufferUsageFlags.AccelerationStructureStorageBitKhr | BufferUsageFlags.ShaderDeviceAddressBit,
                    MemoryPropertyFlags.DeviceLocalBit, "as.BLAS.Compact");
                var createInfo = new AccelerationStructureCreateInfoKHR
                {
                    SType = StructureType.AccelerationStructureCreateInfoKhr,
                    Buffer = asBuffer.Buffer,
                    Size = destSize,
                    Type = AccelerationStructureTypeKHR.BottomLevelKhr
                };
                AccelerationStructureKHR dst;
                _ctx.ASExtension.CreateAccelerationStructure(_ctx.Device, &createInfo, null, &dst);
                _blasBufferMap[dst.Handle] = asBuffer;
                dstHandles[i] = dst;
            }

            var poolInfo = new CommandPoolCreateInfo
            {
                SType = StructureType.CommandPoolCreateInfo,
                QueueFamilyIndex = _ctx.QueueFamilyIndex,
                Flags = CommandPoolCreateFlags.TransientBit
            };
            _ctx.Vk.CreateCommandPool(_ctx.Device, &poolInfo, null, out var pool);
            var allocInfo = new CommandBufferAllocateInfo
            {
                SType = StructureType.CommandBufferAllocateInfo,
                CommandPool = pool,
                Level = CommandBufferLevel.Primary,
                CommandBufferCount = 1
            };
            _ctx.Vk.AllocateCommandBuffers(_ctx.Device, &allocInfo, out var cmd);
            var beginInfo = new CommandBufferBeginInfo
            {
                SType = StructureType.CommandBufferBeginInfo,
                Flags = CommandBufferUsageFlags.OneTimeSubmitBit
            };
            _ctx.Vk.BeginCommandBuffer(cmd, &beginInfo);

            int compactCount = 0;
            for (int i = 0; i < n; i++)
            {
                if (dstHandles[i].Handle == 0)
                    continue;
                var info = new CopyAccelerationStructureInfoKHR
                {
                    SType = StructureType.CopyAccelerationStructureInfoKhr,
                    Src = handles[i],
                    Dst = dstHandles[i],
                    Mode = CopyAccelerationStructureModeKHR.CompactKhr
                };
                _ctx.ASExtension.CmdCopyAccelerationStructure(cmd, &info);
                compactCount++;
            }

            if (compactCount == 0)
            {
                _ctx.Vk.EndCommandBuffer(cmd);
                _ctx.Vk.FreeCommandBuffers(_ctx.Device, pool, 1, &cmd);
                _ctx.Vk.DestroyCommandPool(_ctx.Device, pool, null);
                return;
            }

            var barrier = new MemoryBarrier
            {
                SType = StructureType.MemoryBarrier,
                SrcAccessMask = AccessFlags.AccelerationStructureWriteBitKhr,
                DstAccessMask = AccessFlags.AccelerationStructureReadBitKhr
            };
            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 1, &barrier, 0, null, 0, null);
            _ctx.Vk.EndCommandBuffer(cmd);

            var fence = _blasFence;
            if (_ctx.Vk.GetFenceStatus(_ctx.Device, fence) != Result.Success)
            {
                // Should be idle after take — abort compact and destroy dsts.
                for (int i = 0; i < n; i++)
                {
                    if (dstHandles[i].Handle != 0)
                        DestroyBLAS(dstHandles[i]);
                }
                _ctx.Vk.FreeCommandBuffers(_ctx.Device, pool, 1, &cmd);
                _ctx.Vk.DestroyCommandPool(_ctx.Device, pool, null);
                return;
            }

            _ctx.Vk.ResetFences(_ctx.Device, 1, &fence);
            _ctx.SafeSubmit(cmd, fence);
            var waited = _ctx.Vk.WaitForFences(_ctx.Device, 1, &fence, true, BlasFenceTimeoutNs);
            _ctx.Vk.FreeCommandBuffers(_ctx.Device, pool, 1, &cmd);
            _ctx.Vk.DestroyCommandPool(_ctx.Device, pool, null);

            if (waited != Result.Success)
            {
                EngineDiagnostics.PrintEditorWarning($"[VulkanAS] BLAS compact wait failed ({waited}) — keeping uncompacted.");
                for (int i = 0; i < n; i++)
                {
                    if (dstHandles[i].Handle != 0)
                        DestroyBLAS(dstHandles[i]);
                }
                return;
            }

            ulong saved = 0;
            for (int i = 0; i < n; i++)
            {
                if (dstHandles[i].Handle == 0)
                    continue;
                saved += allocatedSizes[i] - compacted[i];
                DestroyBLAS(handles[i]);
                handles[i] = dstHandles[i];
            }
            if (saved > 0)
                EngineDiagnostics.PrintEditor($"[VulkanAS] BLAS compacted {compactCount} AS, saved ~{saved / 1024} KB");
        }

        private void FreeQuarantinedBlasResources(bool destroyAs)
        {
            bool hasHandles = _blasLiveHandles != null && _blasLiveHandles.Length > 0;
            if (!_blasSubmitLive && _blasLiveCmd.Handle == 0 && _blasLivePool.Handle == 0
                && _blasLiveScratch == null && !hasHandles)
                return;

            _blasSubmitLive = false;
            if (_blasLiveCmd.Handle != 0 && _blasLivePool.Handle != 0)
            {
                var liveCmd = _blasLiveCmd;
                _ctx.Vk.FreeCommandBuffers(_ctx.Device, _blasLivePool, 1, &liveCmd);
            }
            if (_blasLivePool.Handle != 0)
                _ctx.Vk.DestroyCommandPool(_ctx.Device, _blasLivePool, null);
            _blasLiveCmd = default;
            _blasLivePool = default;
            _blasLiveScratch?.Dispose();
            _blasLiveScratch = null;
            if (destroyAs && _blasLiveHandles != null)
            {
                for (int i = 0; i < _blasLiveHandles.Length; i++)
                {
                    if (_blasLiveHandles[i].Handle != 0)
                        DestroyBLAS(_blasLiveHandles[i]);
                }
            }
            if (destroyAs)
            {
                _blasLiveHandles = null;
                _blasLiveOwner = null;
            }
        }

        private void ReleaseQuarantinedBlas()
            => FreeQuarantinedBlasResources(destroyAs: true);

        public bool IsBlasFenceIdle()
        {
            if (_blasFence.Handle == 0)
                return true;
            return _ctx.Vk.GetFenceStatus(_ctx.Device, _blasFence) == Result.Success;
        }

        /// <summary>
        /// Destroy a BLAS created by <see cref="CreateBLAS"/> and remove it from ownership tracking.
        /// Callers must not DestroyAccelerationStructure directly or Dispose will double-free.
        /// </summary>
        public void DestroyBLAS(AccelerationStructureKHR blas)
        {
            if (blas.Handle == 0)
                return;

            if (_blasBufferMap.TryGetValue(blas.Handle, out var buffer))
            {
                _blasBufferMap.Remove(blas.Handle);
                _ctx.ASExtension.DestroyAccelerationStructure(_ctx.Device, blas, null);
                buffer.Dispose();
            }
            else
            {
                _ctx.ASExtension.DestroyAccelerationStructure(_ctx.Device, blas, null);
            }
        }

        public void CmdBuildSkeletalBLAS(CommandBuffer cmd, AccelerationStructureKHR blas, ulong vertexAddress, uint vertexCount, uint indexCount, ulong indexAddress, VulkanBuffer scratch)
        {
            if (blas.Handle == 0 || vertexCount == 0 || indexCount < 3 || scratch == null)
                return;

            var geometry = new AccelerationStructureGeometryKHR
            {
                SType = StructureType.AccelerationStructureGeometryKhr,
                GeometryType = GeometryTypeKHR.TrianglesKhr,
                Flags = GeometryFlagsKHR.OpaqueBitKhr
            };

            geometry.Geometry.Triangles = new AccelerationStructureGeometryTrianglesDataKHR
            {
                SType = StructureType.AccelerationStructureGeometryTrianglesDataKhr,
                VertexFormat = Format.R32G32B32Sfloat,
                VertexData = new DeviceOrHostAddressConstKHR { DeviceAddress = vertexAddress },
                VertexStride = (ulong)sizeof(RTVertex),
                MaxVertex = vertexCount - 1,
                IndexType = IndexType.Uint32,
                IndexData = new DeviceOrHostAddressConstKHR { DeviceAddress = indexAddress }
            };

            var buildInfo = new AccelerationStructureBuildGeometryInfoKHR
            {
                SType = StructureType.AccelerationStructureBuildGeometryInfoKhr,
                Type = AccelerationStructureTypeKHR.BottomLevelKhr,
                Flags = BuildAccelerationStructureFlagsKHR.PreferFastTraceBitKhr,
                Mode = BuildAccelerationStructureModeKHR.BuildKhr,
                SrcAccelerationStructure = default,
                DstAccelerationStructure = blas,
                GeometryCount = 1,
                PGeometries = &geometry,
                ScratchData = new DeviceOrHostAddressKHR { DeviceAddress = scratch.GetDeviceAddress() }
            };

            var rangeInfo = new AccelerationStructureBuildRangeInfoKHR
            {
                PrimitiveCount = indexCount / 3,
                PrimitiveOffset = 0,
                FirstVertex = 0,
                TransformOffset = 0
            };

            var bInfo = buildInfo;
            var pRange = rangeInfo;
            var pPRange = &pRange;
            _ctx.ASExtension.CmdBuildAccelerationStructures(cmd, 1, &bInfo, &pPRange);
        }

        public uint GetBLASBuildScratchSize(uint vertexCount, uint indexCount, bool allowUpdate = false)
        {
            var geometry = new AccelerationStructureGeometryKHR { SType = StructureType.AccelerationStructureGeometryKhr, GeometryType = GeometryTypeKHR.TrianglesKhr };
            geometry.Geometry.Triangles = new AccelerationStructureGeometryTrianglesDataKHR { SType = StructureType.AccelerationStructureGeometryTrianglesDataKhr, VertexFormat = Format.R32G32B32Sfloat, IndexType = IndexType.Uint32, MaxVertex = vertexCount - 1 };

            var flags = BuildAccelerationStructureFlagsKHR.PreferFastTraceBitKhr;
            if (allowUpdate) flags |= BuildAccelerationStructureFlagsKHR.AllowUpdateBitKhr;

            var buildInfo = new AccelerationStructureBuildGeometryInfoKHR
            {
                SType = StructureType.AccelerationStructureBuildGeometryInfoKhr,
                Type = AccelerationStructureTypeKHR.BottomLevelKhr,
                Flags = flags,
                Mode = BuildAccelerationStructureModeKHR.BuildKhr,
                GeometryCount = 1,
                PGeometries = &geometry
            };

            uint triCount = indexCount / 3;
            AccelerationStructureBuildSizesInfoKHR sizeInfo = new AccelerationStructureBuildSizesInfoKHR { SType = StructureType.AccelerationStructureBuildSizesInfoKhr };
            _ctx.ASExtension.GetAccelerationStructureBuildSizes(_ctx.Device, AccelerationStructureBuildTypeKHR.DeviceKhr, &buildInfo, &triCount, &sizeInfo);
            return (uint)sizeInfo.BuildScratchSize;
        }

        public void CmdBuildTLAS(CommandBuffer cmd, List<(Matrix4 transform, AccelerationStructureKHR blas, uint sbtOffset, uint mask)> instancesData, List<int> geoIndices)
            => CmdBuildTLAS(cmd, instancesData, geoIndices, frameIdx: 0);

        public void CmdBuildTLAS(CommandBuffer cmd, List<(Matrix4 transform, AccelerationStructureKHR blas, uint sbtOffset, uint mask)> instancesData, List<int> geoIndices, int frameIdx)
        {
            if (instancesData.Count == 0) return;

            int slot = FrameSlot(frameIdx);

            int validCount = 0;
            for (int i = 0; i < instancesData.Count; i++)
            {
                if (instancesData[i].blas.Handle != 0 && instancesData[i].mask != 0)
                    validCount++;
            }
            if (validCount == 0) return;

            var instances = stackalloc AccelerationStructureInstanceKHR[validCount];
            int outIdx = 0;
            for (int i = 0; i < instancesData.Count; i++)
            {
                var (modelMatrix, blas, sbtOffset, mask) = instancesData[i];
                if (blas.Handle == 0 || mask == 0)
                    continue;

                ulong blasAddr = GetBLASDeviceAddress(blas);
                if (blasAddr == 0)
                    continue;

                // OpenTK Matrix4 is row-vector (translation in M41..M43). Vulkan RT expects a
                // 3×4 object-to-world for column vectors (translation in the 4th column).
                // Write elements explicitly — do not depend on Transpose + float* memory layout.
                var trans = new TransformMatrixKHR();
                trans.Matrix[0] = modelMatrix.M11;
                trans.Matrix[1] = modelMatrix.M21;
                trans.Matrix[2] = modelMatrix.M31;
                trans.Matrix[3] = modelMatrix.M41;
                trans.Matrix[4] = modelMatrix.M12;
                trans.Matrix[5] = modelMatrix.M22;
                trans.Matrix[6] = modelMatrix.M32;
                trans.Matrix[7] = modelMatrix.M42;
                trans.Matrix[8] = modelMatrix.M13;
                trans.Matrix[9] = modelMatrix.M23;
                trans.Matrix[10] = modelMatrix.M33;
                trans.Matrix[11] = modelMatrix.M43;

                instances[outIdx] = new AccelerationStructureInstanceKHR
                {
                    Transform = trans,
                    InstanceCustomIndex = (uint)(geoIndices.Count > i ? geoIndices[i] : 0),
                    Mask = mask,
                    InstanceShaderBindingTableRecordOffset = sbtOffset,
                    Flags = GeometryInstanceFlagsKHR.TriangleFacingCullDisableBitKhr,
                    AccelerationStructureReference = blasAddr
                };
                outIdx++;
            }

            if (outIdx == 0) return;
            validCount = outIdx;

            ulong instanceSize = (ulong)(validCount * sizeof(AccelerationStructureInstanceKHR));
            if (_instanceBuffer[slot] == null || _instanceBuffer[slot]!.Size < instanceSize)
            {
                _instanceBuffer[slot]?.Dispose();
                _instanceBuffer[slot] = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, Math.Max(instanceSize, 1024), BufferUsageFlags.ShaderDeviceAddressBit | BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            }
            _instanceBuffer[slot]!.CopyFrom(instances, instanceSize);

            var geometry = new AccelerationStructureGeometryKHR { SType = StructureType.AccelerationStructureGeometryKhr, GeometryType = GeometryTypeKHR.InstancesKhr, Flags = GeometryFlagsKHR.OpaqueBitKhr };
            geometry.Geometry.Instances = new AccelerationStructureGeometryInstancesDataKHR { SType = StructureType.AccelerationStructureGeometryInstancesDataKhr, Data = new DeviceOrHostAddressConstKHR { DeviceAddress = _instanceBuffer[slot]!.GetDeviceAddress() } };

            var buildInfo = new AccelerationStructureBuildGeometryInfoKHR { SType = StructureType.AccelerationStructureBuildGeometryInfoKhr, Type = AccelerationStructureTypeKHR.TopLevelKhr, Flags = BuildAccelerationStructureFlagsKHR.PreferFastTraceBitKhr, Mode = BuildAccelerationStructureModeKHR.BuildKhr, GeometryCount = 1, PGeometries = &geometry };

            uint instanceCount = (uint)validCount;
            AccelerationStructureBuildSizesInfoKHR sizeInfo = new AccelerationStructureBuildSizesInfoKHR { SType = StructureType.AccelerationStructureBuildSizesInfoKhr };
            _ctx.ASExtension.GetAccelerationStructureBuildSizes(_ctx.Device, AccelerationStructureBuildTypeKHR.DeviceKhr, &buildInfo, &instanceCount, &sizeInfo);

            // Per-frame TLAS: only destroy THIS slot (the other frame may still TraceRays).
            if (_tlas[slot].Handle == 0 || _tlasBuffer[slot] == null || _tlasBuffer[slot]!.Size < sizeInfo.AccelerationStructureSize)
            {
                DestroyTLASSlot(slot);
                _tlasBuffer[slot] = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, sizeInfo.AccelerationStructureSize, BufferUsageFlags.AccelerationStructureStorageBitKhr | BufferUsageFlags.ShaderDeviceAddressBit, MemoryPropertyFlags.DeviceLocalBit);
                var createInfo = new AccelerationStructureCreateInfoKHR { SType = StructureType.AccelerationStructureCreateInfoKhr, Buffer = _tlasBuffer[slot]!.Buffer, Size = sizeInfo.AccelerationStructureSize, Type = AccelerationStructureTypeKHR.TopLevelKhr };
                _ctx.ASExtension.CreateAccelerationStructure(_ctx.Device, &createInfo, null, out _tlas[slot]);
            }

            if (_tlasScratchBuffer[slot] == null || _tlasScratchBuffer[slot]!.Size < sizeInfo.BuildScratchSize)
            {
                _tlasScratchBuffer[slot]?.Dispose();
                _tlasScratchBuffer[slot] = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, sizeInfo.BuildScratchSize, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit, MemoryPropertyFlags.DeviceLocalBit);
            }

            var finalInfo = buildInfo;
            finalInfo.DstAccelerationStructure = _tlas[slot];
            finalInfo.ScratchData.DeviceAddress = _tlasScratchBuffer[slot]!.GetDeviceAddress();

            // Host-visible instance buffer must be visible before the TLAS build reads it.
            var hostBarrier = new MemoryBarrier
            {
                SType = StructureType.MemoryBarrier,
                SrcAccessMask = AccessFlags.HostWriteBit,
                DstAccessMask = AccessFlags.AccelerationStructureReadBitKhr
            };
            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 1, &hostBarrier, 0, null, 0, null);

            var rangeInfo = new AccelerationStructureBuildRangeInfoKHR { PrimitiveCount = instanceCount };
            var pRangeInfo = &rangeInfo;
            _ctx.ASExtension.CmdBuildAccelerationStructures(cmd, 1, &finalInfo, &pRangeInfo);

            var barrier = new MemoryBarrier { SType = StructureType.MemoryBarrier, SrcAccessMask = AccessFlags.AccelerationStructureWriteBitKhr, DstAccessMask = AccessFlags.AccelerationStructureReadBitKhr | AccessFlags.ShaderReadBit };
            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 1, &barrier, 0, null, 0, null);
        }

        /// <summary>Drop this frame slot's TLAS so TraceRays cannot walk a stale BVH.</summary>
        public void ClearTLASSlot(int frameIdx)
            => DestroyTLASSlot(FrameSlot(frameIdx));

        public void CmdBuildTLAS(CommandBuffer cmd, List<(NodeComponent component, AccelerationStructureKHR blas, uint sbtOffset, uint mask, SkeletalMeshComponent? skeletal)> renderables, List<int> geoIndices, int frameIdx = 0)
        {
            var data = new List<(Matrix4 transform, AccelerationStructureKHR blas, uint sbtOffset, uint mask)>();
            foreach (var r in renderables) data.Add((r.component.Owner?.WorldMatrix ?? Matrix4.Identity, r.blas, r.sbtOffset, r.mask));
            CmdBuildTLAS(cmd, data, geoIndices, frameIdx);
        }

        public void BuildTLAS(List<(NodeComponent component, AccelerationStructureKHR blas, uint sbtOffset, uint mask, SkeletalMeshComponent? skeletal)> renderables, List<int> geoIndices)
        {
            ExecuteCommands(cmd => CmdBuildTLAS(cmd, renderables, geoIndices));
        }

        public bool WouldRecreateTLAS(uint instanceCount, int frameIdx = 0)
        {
            if (instanceCount == 0) return false;
            int slot = FrameSlot(frameIdx);
            return _tlas[slot].Handle == 0 || _tlasBuffer[slot] == null;
        }

        public void DestroyTLAS()
        {
            for (int i = 0; i < FrameSlots; i++)
                DestroyTLASSlot(i);
        }

        private void DestroyTLASSlot(int slot)
        {
            if (_tlas[slot].Handle != 0)
            {
                _ctx.ASExtension.DestroyAccelerationStructure(_ctx.Device, _tlas[slot], null);
                _tlas[slot] = default;
            }
            _tlasBuffer[slot]?.Dispose();
            _tlasBuffer[slot] = null;
        }

        private void ExecuteCommands(Action<CommandBuffer> action)
        {
            var allocInfo = new CommandBufferAllocateInfo { SType = StructureType.CommandBufferAllocateInfo, CommandPool = _tlasCommandPool, Level = CommandBufferLevel.Primary, CommandBufferCount = 1 };
            _ctx.Vk.AllocateCommandBuffers(_ctx.Device, &allocInfo, out var cmd);
            var beginInfo = new CommandBufferBeginInfo { SType = StructureType.CommandBufferBeginInfo, Flags = CommandBufferUsageFlags.OneTimeSubmitBit };
            _ctx.Vk.BeginCommandBuffer(cmd, &beginInfo);
            action(cmd);
            _ctx.Vk.EndCommandBuffer(cmd);

            var fence = _blasFence;
            if (_ctx.Vk.GetFenceStatus(_ctx.Device, fence) != Result.Success
                || HasQuarantinedBlas)
            {
                EngineDiagnostics.PrintEditor("[VulkanAS] ExecuteCommands skipped — BLAS fence/quarantine still live.");
                _ctx.Vk.FreeCommandBuffers(_ctx.Device, _tlasCommandPool, 1, &cmd);
                return;
            }
            FreeQuarantinedBlasResources(destroyAs: false);
            _ctx.Vk.ResetFences(_ctx.Device, 1, &fence);
            _ctx.SafeSubmit(cmd, fence);
            var waited = _ctx.Vk.WaitForFences(_ctx.Device, 1, &fence, true, BlasFenceTimeoutNs);
            if (waited != Result.Success)
            {
                EngineDiagnostics.PrintEditor($"[VulkanAS] ExecuteCommands fence wait failed ({waited}).");
                return;
            }
            _ctx.Vk.FreeCommandBuffers(_ctx.Device, _tlasCommandPool, 1, &cmd);
        }

        public void Dispose()
        {
            DestroyTLAS();
            FreeQuarantinedBlasResources(destroyAs: true);
            for (int i = 0; i < FrameSlots; i++)
            {
                _instanceBuffer[i]?.Dispose();
                _instanceBuffer[i] = null;
                _tlasScratchBuffer[i]?.Dispose();
                _tlasScratchBuffer[i] = null;
            }
            if (_tlasCommandPool.Handle != 0)
            {
                _ctx.Vk.DestroyCommandPool(_ctx.Device, _tlasCommandPool, null);
                _tlasCommandPool = default;
            }
            if (_blasFence.Handle != 0)
            {
                _ctx.Vk.DestroyFence(_ctx.Device, _blasFence, null);
                _blasFence = default;
            }
            if (_blasCompactQueryPool.Handle != 0)
            {
                _ctx.Vk.DestroyQueryPool(_ctx.Device, _blasCompactQueryPool, null);
                _blasCompactQueryPool = default;
            }

            foreach (var kv in _blasBufferMap)
            {
                var blas = new AccelerationStructureKHR { Handle = kv.Key };
                if (blas.Handle != 0)
                    _ctx.ASExtension.DestroyAccelerationStructure(_ctx.Device, blas, null);
                kv.Value.Dispose();
            }
            _blasBufferMap.Clear();
        }
    }
}
