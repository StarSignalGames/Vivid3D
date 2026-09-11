using System;
using System.Collections.Generic;
using Silk.NET.Vulkan;
using Virtual3D.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Silk.NET.Core.Native;
using Virtual3D.World;
using System.Linq;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    public unsafe class VulkanASManager : IDisposable
    {
        private VulkanRTContext _ctx;
        private AccelerationStructureKHR _tlas;
        private VulkanBuffer? _tlasBuffer;
        private VulkanBuffer? _instanceBuffer;
        private VulkanBuffer? _tlasScratchBuffer;
        private CommandPool _tlasCommandPool;
        private CommandBuffer _tlasCommandBuffer;
        private Dictionary<ulong, VulkanBuffer> _blasBufferMap = new Dictionary<ulong, VulkanBuffer>();

        public AccelerationStructureKHR TLAS => _tlas;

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

            var allocInfo = new CommandBufferAllocateInfo
            {
                SType = StructureType.CommandBufferAllocateInfo,
                CommandPool = _tlasCommandPool,
                Level = CommandBufferLevel.Primary,
                CommandBufferCount = 1
            };
            _ctx.Vk.AllocateCommandBuffers(_ctx.Device, &allocInfo, out _tlasCommandBuffer);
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

        public AccelerationStructureKHR CreateBLAS(ulong vertexAddress, ulong indexAddress, uint vertexCount, uint indexCount, bool allowUpdate = false)
        {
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
                var bInfo = buildInfoLocal;
                bInfo.PGeometries = pGeos;
                var pRInfo = pRanges;
                _ctx.ASExtension.CmdBuildAccelerationStructures(cmd, 1, &bInfo, &pRInfo);
                var barrier = new MemoryBarrier { SType = StructureType.MemoryBarrier, SrcAccessMask = AccessFlags.AccelerationStructureWriteBitKhr, DstAccessMask = AccessFlags.AccelerationStructureReadBitKhr };
                VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 1, &barrier, 0, null, 0, null);
            }

            _ctx.Vk.EndCommandBuffer(cmd);
            _ctx.SafeSubmit(cmd, default);
            _ctx.SafeWaitIdle();
            _ctx.Vk.FreeCommandBuffers(_ctx.Device, pool, 1, &cmd);
            _ctx.Vk.DestroyCommandPool(_ctx.Device, pool, null);

            scratchBuffer.Dispose();
            return handle;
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
                // Unknown handle — still destroy to avoid leaks if something bypassed tracking.
                _ctx.ASExtension.DestroyAccelerationStructure(_ctx.Device, blas, null);
            }
        }

        public void CmdBuildSkeletalBLAS(CommandBuffer cmd, AccelerationStructureKHR blas, ulong vertexAddress, uint vertexCount, uint indexCount, ulong indexAddress, VulkanBuffer scratch)
        {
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

        public uint GetBLASBuildScratchSize(uint vertexCount, uint indexCount)
        {
            var geometry = new AccelerationStructureGeometryKHR { SType = StructureType.AccelerationStructureGeometryKhr, GeometryType = GeometryTypeKHR.TrianglesKhr };
            geometry.Geometry.Triangles = new AccelerationStructureGeometryTrianglesDataKHR { SType = StructureType.AccelerationStructureGeometryTrianglesDataKhr, VertexFormat = Format.R32G32B32Sfloat, IndexType = IndexType.Uint32, MaxVertex = vertexCount - 1 };
            
            var buildInfo = new AccelerationStructureBuildGeometryInfoKHR
            {
                SType = StructureType.AccelerationStructureBuildGeometryInfoKhr,
                Type = AccelerationStructureTypeKHR.BottomLevelKhr,
                Flags = BuildAccelerationStructureFlagsKHR.PreferFastTraceBitKhr,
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
        {
            if (instancesData.Count == 0) return;

            var instances = stackalloc AccelerationStructureInstanceKHR[instancesData.Count];
            for (int i = 0; i < instancesData.Count; i++)
            {
                var (modelMatrix, blas, sbtOffset, mask) = instancesData[i];
                var trans = new TransformMatrixKHR();
                var m = Matrix4.Transpose(modelMatrix);
                float* pMat = (float*)&m;
                for (int row = 0; row < 3; row++) for (int col = 0; col < 4; col++) trans.Matrix[row * 4 + col] = pMat[row * 4 + col];

                instances[i] = new AccelerationStructureInstanceKHR
                {
                    Transform = trans,
                    InstanceCustomIndex = (uint)(geoIndices.Count > i ? geoIndices[i] : 0),
                    Mask = mask,
                    InstanceShaderBindingTableRecordOffset = sbtOffset,
                    Flags = GeometryInstanceFlagsKHR.TriangleFacingCullDisableBitKhr,
                    AccelerationStructureReference = GetBLASDeviceAddress(blas)
                };
            }

            ulong instanceSize = (ulong)(instancesData.Count * sizeof(AccelerationStructureInstanceKHR));
            if (_instanceBuffer == null || _instanceBuffer.Size < instanceSize)
            {
                _instanceBuffer?.Dispose();
                _instanceBuffer = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, Math.Max(instanceSize, 1024), BufferUsageFlags.ShaderDeviceAddressBit | BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            }
            _instanceBuffer.CopyFrom(instances, instanceSize);

            var geometry = new AccelerationStructureGeometryKHR { SType = StructureType.AccelerationStructureGeometryKhr, GeometryType = GeometryTypeKHR.InstancesKhr, Flags = GeometryFlagsKHR.OpaqueBitKhr };
            geometry.Geometry.Instances = new AccelerationStructureGeometryInstancesDataKHR { SType = StructureType.AccelerationStructureGeometryInstancesDataKhr, Data = new DeviceOrHostAddressConstKHR { DeviceAddress = _instanceBuffer.GetDeviceAddress() } };

            var buildInfo = new AccelerationStructureBuildGeometryInfoKHR { SType = StructureType.AccelerationStructureBuildGeometryInfoKhr, Type = AccelerationStructureTypeKHR.TopLevelKhr, Flags = BuildAccelerationStructureFlagsKHR.PreferFastTraceBitKhr, Mode = BuildAccelerationStructureModeKHR.BuildKhr, GeometryCount = 1, PGeometries = &geometry };

            uint instanceCount = (uint)instancesData.Count;
            AccelerationStructureBuildSizesInfoKHR sizeInfo = new AccelerationStructureBuildSizesInfoKHR { SType = StructureType.AccelerationStructureBuildSizesInfoKhr };
            _ctx.ASExtension.GetAccelerationStructureBuildSizes(_ctx.Device, AccelerationStructureBuildTypeKHR.DeviceKhr, &buildInfo, &instanceCount, &sizeInfo);

            if (_tlas.Handle == 0 || _tlasBuffer == null || _tlasBuffer.Size < sizeInfo.AccelerationStructureSize)
            {
                if (_tlas.Handle != 0) _ctx.ASExtension.DestroyAccelerationStructure(_ctx.Device, _tlas, null);
                _tlasBuffer?.Dispose();
                _tlasBuffer = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, sizeInfo.AccelerationStructureSize, BufferUsageFlags.AccelerationStructureStorageBitKhr | BufferUsageFlags.ShaderDeviceAddressBit, MemoryPropertyFlags.DeviceLocalBit);
                var createInfo = new AccelerationStructureCreateInfoKHR { SType = StructureType.AccelerationStructureCreateInfoKhr, Buffer = _tlasBuffer.Buffer, Size = sizeInfo.AccelerationStructureSize, Type = AccelerationStructureTypeKHR.TopLevelKhr };
                _ctx.ASExtension.CreateAccelerationStructure(_ctx.Device, &createInfo, null, out _tlas);
            }

            if (_tlasScratchBuffer == null || _tlasScratchBuffer.Size < sizeInfo.BuildScratchSize)
            {
                _tlasScratchBuffer?.Dispose();
                _tlasScratchBuffer = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, sizeInfo.BuildScratchSize, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit, MemoryPropertyFlags.DeviceLocalBit);
            }

            var finalInfo = buildInfo;
            finalInfo.DstAccelerationStructure = _tlas;
            finalInfo.ScratchData.DeviceAddress = _tlasScratchBuffer.GetDeviceAddress();

            var rangeInfo = new AccelerationStructureBuildRangeInfoKHR { PrimitiveCount = instanceCount };
            var pRangeInfo = &rangeInfo;
            _ctx.ASExtension.CmdBuildAccelerationStructures(cmd, 1, &finalInfo, &pRangeInfo);
            
            var barrier = new MemoryBarrier { SType = StructureType.MemoryBarrier, SrcAccessMask = AccessFlags.AccelerationStructureWriteBitKhr, DstAccessMask = AccessFlags.AccelerationStructureReadBitKhr | AccessFlags.ShaderReadBit };
            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 1, &barrier, 0, null, 0, null);
        }

        public void CmdBuildTLAS(CommandBuffer cmd, List<(NodeComponent component, AccelerationStructureKHR blas, uint sbtOffset, uint mask, SkeletalMeshComponent? skeletal)> renderables, List<int> geoIndices)
        {
            var data = new List<(Matrix4 transform, AccelerationStructureKHR blas, uint sbtOffset, uint mask)>();
            foreach (var r in renderables) data.Add((r.component.Owner?.WorldMatrix ?? Matrix4.Identity, r.blas, r.sbtOffset, r.mask));
            CmdBuildTLAS(cmd, data, geoIndices);
        }

        public void BuildTLAS(List<(NodeComponent component, AccelerationStructureKHR blas, uint sbtOffset, uint mask, SkeletalMeshComponent? skeletal)> renderables, List<int> geoIndices)
        {
            ExecuteCommands(cmd => CmdBuildTLAS(cmd, renderables, geoIndices));
        }

        private void ExecuteCommands(Action<CommandBuffer> action)
        {
            var allocInfo = new CommandBufferAllocateInfo { SType = StructureType.CommandBufferAllocateInfo, CommandPool = _tlasCommandPool, Level = CommandBufferLevel.Primary, CommandBufferCount = 1 };
            _ctx.Vk.AllocateCommandBuffers(_ctx.Device, &allocInfo, out var cmd);
            var beginInfo = new CommandBufferBeginInfo { SType = StructureType.CommandBufferBeginInfo, Flags = CommandBufferUsageFlags.OneTimeSubmitBit };
            _ctx.Vk.BeginCommandBuffer(cmd, &beginInfo);
            action(cmd);
            _ctx.Vk.EndCommandBuffer(cmd);
            _ctx.SafeSubmit(cmd, default);
            _ctx.SafeWaitIdle();
            _ctx.Vk.FreeCommandBuffers(_ctx.Device, _tlasCommandPool, 1, &cmd);
        }

        public void Dispose()
        {
            if (_tlas.Handle != 0)
            {
                _ctx.ASExtension.DestroyAccelerationStructure(_ctx.Device, _tlas, null);
                _tlas = default;
            }
            _tlasBuffer?.Dispose();
            _tlasBuffer = null;
            _instanceBuffer?.Dispose();
            _instanceBuffer = null;
            _tlasScratchBuffer?.Dispose();
            _tlasScratchBuffer = null;
            if (_tlasCommandPool.Handle != 0)
            {
                _ctx.Vk.DestroyCommandPool(_ctx.Device, _tlasCommandPool, null);
                _tlasCommandPool = default;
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
