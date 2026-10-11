using System;
using System.Collections.Generic;
using Silk.NET.Vulkan;
using Virtual3D.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Virtual3D.World;
using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    public unsafe class VulkanASManager : IDisposable
    {
        private const int FrameSlots = 2;
        private const ulong BlasFenceTimeoutNs = 5_000_000_000UL;

        private VulkanRTContext _ctx;
        private readonly AccelerationStructureKHR[] _tlas = new AccelerationStructureKHR[FrameSlots];
        private readonly VulkanBuffer?[] _tlasBuffer = new VulkanBuffer?[FrameSlots];
        private readonly VulkanBuffer?[] _instanceBuffer = new VulkanBuffer?[FrameSlots];
        private readonly VulkanBuffer?[] _tlasScratchBuffer = new VulkanBuffer?[FrameSlots];
        private CommandPool _tlasCommandPool;
        private Dictionary<ulong, VulkanBuffer> _blasBufferMap = new Dictionary<ulong, VulkanBuffer>();
        private Fence _blasFence;
        private bool _blasSubmitLive;
        private CommandPool _blasLivePool;
        private CommandBuffer _blasLiveCmd;
        private VulkanBuffer? _blasLiveScratch;
        private AccelerationStructureKHR _blasLiveHandle;
        /// <summary>Mesh waiting for <see cref="_blasLiveHandle"/> once the fence signals.</summary>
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
                VertexData = new DeviceOrHostAddressConstKHR { DeviceAddress = vertexAddress },
                VertexStride = (ulong)sizeof(RTVertex),
                MaxVertex = vertexCount - 1,
                IndexType = IndexType.Uint32,
                IndexData = new DeviceOrHostAddressConstKHR { DeviceAddress = indexAddress }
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
            AccelerationStructureBuildSizesInfoKHR sizeInfo = new AccelerationStructureBuildSizesInfoKHR { SType = StructureType.AccelerationStructureBuildSizesInfoKhr };
            _ctx.ASExtension.GetAccelerationStructureBuildSizes(_ctx.Device, AccelerationStructureBuildTypeKHR.DeviceKhr, &buildInfo, &triCount, &sizeInfo);

            var asBuffer = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, sizeInfo.AccelerationStructureSize, BufferUsageFlags.AccelerationStructureStorageBitKhr | BufferUsageFlags.ShaderDeviceAddressBit, MemoryPropertyFlags.DeviceLocalBit, "as.BLAS");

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

            var scratchBuffer = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, sizeInfo.BuildScratchSize, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit, MemoryPropertyFlags.DeviceLocalBit, "as.BLAS.Scratch");

            var buildInfoLocal = buildInfo;
            buildInfoLocal.DstAccelerationStructure = handle;
            buildInfoLocal.ScratchData.DeviceAddress = scratchBuffer.GetDeviceAddress();

            var rangeInfo = new AccelerationStructureBuildRangeInfoKHR
            {
                PrimitiveCount = triCount,
                PrimitiveOffset = 0,
                FirstVertex = 0,
                TransformOffset = 0
            };

            var poolInfo = new CommandPoolCreateInfo { SType = StructureType.CommandPoolCreateInfo, QueueFamilyIndex = _ctx.QueueFamilyIndex, Flags = CommandPoolCreateFlags.TransientBit };
            _ctx.Vk.CreateCommandPool(_ctx.Device, &poolInfo, null, out var pool);
            var allocInfo = new CommandBufferAllocateInfo { SType = StructureType.CommandBufferAllocateInfo, CommandPool = pool, Level = CommandBufferLevel.Primary, CommandBufferCount = 1 };
            _ctx.Vk.AllocateCommandBuffers(_ctx.Device, &allocInfo, out var cmd);
            var beginInfo = new CommandBufferBeginInfo { SType = StructureType.CommandBufferBeginInfo, Flags = CommandBufferUsageFlags.OneTimeSubmitBit };
            _ctx.Vk.BeginCommandBuffer(cmd, &beginInfo);

            var geometries = new AccelerationStructureGeometryKHR[] { geometry };
            var ranges = new AccelerationStructureBuildRangeInfoKHR[] { rangeInfo };
            fixed (AccelerationStructureGeometryKHR* pGeos = geometries)
            fixed (AccelerationStructureBuildRangeInfoKHR* pRanges = ranges)
            {
                // Host-visible vertex/index uploads must be visible before the build reads them.
                var hostBarrier = new MemoryBarrier
                {
                    SType = StructureType.MemoryBarrier,
                    SrcAccessMask = AccessFlags.HostWriteBit,
                    DstAccessMask = AccessFlags.AccelerationStructureReadBitKhr
                };
                VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 1, &hostBarrier, 0, null, 0, null);

                var bInfo = buildInfoLocal;
                bInfo.PGeometries = pGeos;
                var pRInfo = pRanges;
                _ctx.ASExtension.CmdBuildAccelerationStructures(cmd, 1, &bInfo, &pRInfo);
                var barrier = new MemoryBarrier { SType = StructureType.MemoryBarrier, SrcAccessMask = AccessFlags.AccelerationStructureWriteBitKhr, DstAccessMask = AccessFlags.AccelerationStructureReadBitKhr };
                VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 1, &barrier, 0, null, 0, null);
            }

            _ctx.Vk.EndCommandBuffer(cmd);

            // Do not block the UI for BlasFenceTimeoutNs. A previous build that has not
            // signaled yet must be left alone; waiting here froze the editor for 5s.
            // Also refuse while a completed BLAS is still quarantined (must be Taken first).
            var fence = _blasFence;
            if (_ctx.Vk.GetFenceStatus(_ctx.Device, fence) != Result.Success
                || _blasLiveHandle.Handle != 0)
            {
                _ctx.Vk.FreeCommandBuffers(_ctx.Device, pool, 1, &cmd);
                _ctx.Vk.DestroyCommandPool(_ctx.Device, pool, null);
                scratchBuffer.Dispose();
                DestroyBLAS(handle);
                return default;
            }

            FreeQuarantinedBlasResources(destroyAs: false);
            _ctx.Vk.ResetFences(_ctx.Device, 1, &fence);
            _ctx.SafeSubmit(cmd, fence);

            // Always quarantine. Returning the handle when GetFenceStatus is already Success
            // right after submit is unsafe: a still-signaled fence (failed reset) or a
            // same-tick race would publish a half-built BLAS into the TLAS and hang TraceRays.
            _blasSubmitLive = true;
            _blasLivePool = pool;
            _blasLiveCmd = cmd;
            _blasLiveScratch = scratchBuffer;
            _blasLiveHandle = handle;
            _blasLiveOwner = owner;
            return default;
        }

        /// <summary>True while a BLAS submit is in flight or waiting to be taken.</summary>
        public bool HasQuarantinedBlas => _blasLiveHandle.Handle != 0;

        /// <summary>
        /// When a previous <see cref="CreateBLAS"/> finished, returns its AS and clears quarantine.
        /// Does not destroy the AS — the caller owns it.
        /// </summary>
        public bool TryTakeCompletedBlas(out AccelerationStructureKHR blas, out Mesh? owner)
        {
            blas = default;
            owner = null;
            if (!_blasSubmitLive || _blasLiveHandle.Handle == 0)
                return false;
            if (_ctx.Vk.GetFenceStatus(_ctx.Device, _blasFence) != Result.Success)
                return false;

            blas = _blasLiveHandle;
            owner = _blasLiveOwner;
            _blasLiveHandle = default;
            _blasLiveOwner = null;
            FreeQuarantinedBlasResources(destroyAs: false);
            return blas.Handle != 0;
        }

        private void FreeQuarantinedBlasResources(bool destroyAs)
        {
            if (!_blasSubmitLive && _blasLiveCmd.Handle == 0 && _blasLivePool.Handle == 0
                && _blasLiveScratch == null && _blasLiveHandle.Handle == 0)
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
            if (destroyAs && _blasLiveHandle.Handle != 0)
                DestroyBLAS(_blasLiveHandle);
            if (destroyAs)
            {
                _blasLiveHandle = default;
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

                var trans = new TransformMatrixKHR();
                var m = Matrix4.Transpose(modelMatrix);
                float* pMat = (float*)&m;
                for (int row = 0; row < 3; row++) for (int col = 0; col < 4; col++) trans.Matrix[row * 4 + col] = pMat[row * 4 + col];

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
                || _blasLiveHandle.Handle != 0)
            {
                Console.WriteLine("[VulkanAS] ExecuteCommands skipped — BLAS fence/quarantine still live.");
                _ctx.Vk.FreeCommandBuffers(_ctx.Device, _tlasCommandPool, 1, &cmd);
                return;
            }
            FreeQuarantinedBlasResources(destroyAs: false);
            _ctx.Vk.ResetFences(_ctx.Device, 1, &fence);
            _ctx.SafeSubmit(cmd, fence);
            var waited = _ctx.Vk.WaitForFences(_ctx.Device, 1, &fence, true, BlasFenceTimeoutNs);
            if (waited != Result.Success)
            {
                Console.WriteLine($"[VulkanAS] ExecuteCommands fence wait failed ({waited}).");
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
