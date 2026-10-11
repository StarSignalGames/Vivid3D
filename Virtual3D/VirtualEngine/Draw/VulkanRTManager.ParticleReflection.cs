using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Virtual3D.Draw.Particles;
using Virtual3D.Vulkan;

namespace Virtual3D.Draw
{
    public unsafe partial class VulkanRTManager
    {
        public const uint ParticleReflectionSbtOffset = 2;
        public const uint ParticleReflectionInstanceMask = 0x04;
        private const uint MaxParticleReflectionQuads = 65536;
        private const uint ParticleReflectionGeometryVersion = 4; // v4: sqrt(2) cube proxy + plane shading
        private const int ParticleReflectionFrameSlots = 2;

        // Per-frame BLAS/geometry — shared rebuild while the other slot TraceRays was DeviceLost
        // on muzzle FX / first laser (billboard reflections + BounceCount>1).
        private readonly VulkanBuffer?[] _particleRtVertexBuffer = new VulkanBuffer?[ParticleReflectionFrameSlots];
        private readonly VulkanBuffer?[] _particleRtIndexBuffer = new VulkanBuffer?[ParticleReflectionFrameSlots];
        private readonly VulkanBuffer?[] _particleRtScratchBuffer = new VulkanBuffer?[ParticleReflectionFrameSlots];
        private readonly AccelerationStructureKHR[] _particleRtBlas = new AccelerationStructureKHR[ParticleReflectionFrameSlots];
        private readonly uint[] _particleRtMaxQuads = new uint[ParticleReflectionFrameSlots];
        private readonly uint[] _particleRtGeometryVersion = new uint[ParticleReflectionFrameSlots];

        private Pipeline _particleRtBuildPipeline;
        private PipelineLayout _particleRtBuildPipelineLayout;
        private DescriptorSetLayout _particleRtBuildDescriptorLayout;
        private readonly DescriptorSet[] _particleRtBuildDescriptorSet = new DescriptorSet[ParticleReflectionFrameSlots];

        private void DestroyParticleReflectionSlot(int slot)
        {
            if ((uint)slot >= ParticleReflectionFrameSlots)
                return;

            if (_particleRtBlas[slot].Handle != 0)
            {
                _asManager.DestroyBLAS(_particleRtBlas[slot]);
                _particleRtBlas[slot] = default;
            }
            _particleRtVertexBuffer[slot]?.Dispose();
            _particleRtIndexBuffer[slot]?.Dispose();
            _particleRtScratchBuffer[slot]?.Dispose();
            _particleRtVertexBuffer[slot] = null;
            _particleRtIndexBuffer[slot] = null;
            _particleRtScratchBuffer[slot] = null;
            _particleRtMaxQuads[slot] = 0;
            _particleRtGeometryVersion[slot] = 0;
        }

        private void DestroyParticleReflectionResources()
        {
            if (_particleRtBuildPipeline.Handle != 0)
            {
                _ctx.Vk.DestroyPipeline(_ctx.Device, _particleRtBuildPipeline, null);
                _particleRtBuildPipeline = default;
            }
            if (_particleRtBuildPipelineLayout.Handle != 0)
            {
                _ctx.Vk.DestroyPipelineLayout(_ctx.Device, _particleRtBuildPipelineLayout, null);
                _particleRtBuildPipelineLayout = default;
            }
            if (_particleRtBuildDescriptorLayout.Handle != 0)
            {
                _ctx.Vk.DestroyDescriptorSetLayout(_ctx.Device, _particleRtBuildDescriptorLayout, null);
                _particleRtBuildDescriptorLayout = default;
            }

            for (int i = 0; i < ParticleReflectionFrameSlots; i++)
            {
                DestroyParticleReflectionSlot(i);
                _particleRtBuildDescriptorSet[i] = default;
            }
        }

        private void EnsureParticleReflectionCapacity(int frameIdx, uint quadCount)
        {
            int slot = frameIdx & 1;
            uint needed = Math.Min(Math.Max(quadCount, 1u), MaxParticleReflectionQuads);
            if (_particleRtMaxQuads[slot] >= needed
                && _particleRtBlas[slot].Handle != 0
                && _particleRtGeometryVersion[slot] == ParticleReflectionGeometryVersion)
                return;

            // Caller already waited this slot's RT fence before recording; still refuse if flagged live.
            if (_rtFenceSubmitted[slot])
            {
                if (!WaitForRtFenceIfSubmitted(slot))
                    return;
            }

            DestroyParticleReflectionSlot(slot);

            _particleRtMaxQuads[slot] = needed;
            _particleRtGeometryVersion[slot] = ParticleReflectionGeometryVersion;
            uint vertexCount = needed * 8;
            uint indexCount = needed * 36;
            var deviceLocal = MemoryPropertyFlags.DeviceLocalBit;
            var addrUsage = BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit | BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr;

            _particleRtVertexBuffer[slot] = new VulkanBuffer(
                _ctx.Vk, _ctx.Device, _ctx.PhysicalDevice,
                Math.Max(16ul, (ulong)vertexCount * (ulong)sizeof(RTVertex)),
                addrUsage,
                deviceLocal);
            _particleRtIndexBuffer[slot] = new VulkanBuffer(
                _ctx.Vk, _ctx.Device, _ctx.PhysicalDevice,
                Math.Max(16ul, (ulong)indexCount * sizeof(uint)),
                addrUsage,
                deviceLocal);

            uint scratchSize = _asManager.GetBLASBuildScratchSize(vertexCount, indexCount, allowUpdate: true);
            _particleRtScratchBuffer[slot] = new VulkanBuffer(
                _ctx.Vk, _ctx.Device, _ctx.PhysicalDevice,
                Math.Max(16ul, scratchSize),
                BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit,
                deviceLocal);

            // Allocate only — CreateBLAS quarantines and returns a null handle, which made
            // CmdBuildSkeletalBLAS DeviceLost as soon as billboard reflections saw particles
            // (muzzle FX, inventory FX, etc.). Build happens on the RT command buffer below.
            _particleRtBlas[slot] = _asManager.AllocateBLAS(vertexCount, indexCount, allowUpdate: true);
        }

        private void InitParticleReflectionBuildPipeline()
        {
            if (_particleRtBuildPipeline.Handle != 0)
                return;

            var code = VulkanShaderCompiler.LoadShaderBytes("particle_rt_reflection_build.comp.spv");
            var module = CreateShaderModule(code);
            var stageInfo = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = ShaderStageFlags.ComputeBit,
                Module = module,
                PName = (byte*)SilkMarshal.StringToPtr("main")
            };

            var bindings = new DescriptorSetLayoutBinding[]
            {
                new() { Binding = 0, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                new() { Binding = 4, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                new() { Binding = 8, DescriptorType = DescriptorType.UniformBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                new() { Binding = 11, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                new() { Binding = 16, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                new() { Binding = 17, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
            };

            fixed (DescriptorSetLayoutBinding* pBindings = bindings)
            {
                var layoutInfo = new DescriptorSetLayoutCreateInfo
                {
                    SType = StructureType.DescriptorSetLayoutCreateInfo,
                    BindingCount = (uint)bindings.Length,
                    PBindings = pBindings
                };
                _ctx.Vk.CreateDescriptorSetLayout(_ctx.Device, &layoutInfo, null, out _particleRtBuildDescriptorLayout);
            }

            var pushRange = new PushConstantRange { StageFlags = ShaderStageFlags.ComputeBit, Offset = 0, Size = 8 };
            var dsLayout = _particleRtBuildDescriptorLayout;
            var pipelineLayoutInfo = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 1,
                PSetLayouts = &dsLayout,
                PushConstantRangeCount = 1,
                PPushConstantRanges = &pushRange
            };
            _ctx.Vk.CreatePipelineLayout(_ctx.Device, &pipelineLayoutInfo, null, out _particleRtBuildPipelineLayout);

            var pipelineInfo = new ComputePipelineCreateInfo
            {
                SType = StructureType.ComputePipelineCreateInfo,
                Stage = stageInfo,
                Layout = _particleRtBuildPipelineLayout
            };
            _ctx.Vk.CreateComputePipelines(_ctx.Device, default, 1, &pipelineInfo, null, out _particleRtBuildPipeline);
            _ctx.Vk.DestroyShaderModule(_ctx.Device, module, null);
            SilkMarshal.Free((nint)stageInfo.PName);

            var layouts = stackalloc DescriptorSetLayout[ParticleReflectionFrameSlots];
            for (int i = 0; i < ParticleReflectionFrameSlots; i++)
                layouts[i] = _particleRtBuildDescriptorLayout;
            var allocInfo = new DescriptorSetAllocateInfo
            {
                SType = StructureType.DescriptorSetAllocateInfo,
                DescriptorPool = _descriptorPool,
                DescriptorSetCount = ParticleReflectionFrameSlots,
                PSetLayouts = layouts
            };
            fixed (DescriptorSet* pSets = _particleRtBuildDescriptorSet)
                _ctx.Vk.AllocateDescriptorSets(_ctx.Device, &allocInfo, pSets);
        }

        private void UpdateParticleReflectionBuildDescriptors(
            int frameIdx,
            VulkanBuffer particlePool,
            VulkanBuffer counterBlock,
            VulkanBuffer simParams,
            VulkanBuffer aliveQuadIndices)
        {
            int slot = frameIdx & 1;
            var infos = stackalloc DescriptorBufferInfo[6];
            infos[0] = new DescriptorBufferInfo { Buffer = particlePool.Buffer, Offset = 0, Range = Vk.WholeSize };
            infos[1] = new DescriptorBufferInfo { Buffer = counterBlock.Buffer, Offset = 0, Range = Vk.WholeSize };
            infos[2] = new DescriptorBufferInfo { Buffer = simParams.Buffer, Offset = 0, Range = Vk.WholeSize };
            infos[3] = new DescriptorBufferInfo { Buffer = aliveQuadIndices.Buffer, Offset = 0, Range = Vk.WholeSize };
            infos[4] = new DescriptorBufferInfo { Buffer = _particleRtVertexBuffer[slot]!.Buffer, Offset = 0, Range = Vk.WholeSize };
            infos[5] = new DescriptorBufferInfo { Buffer = _particleRtIndexBuffer[slot]!.Buffer, Offset = 0, Range = Vk.WholeSize };

            var bindings = stackalloc uint[] { 0u, 4u, 8u, 11u, 16u, 17u };
            var writes = stackalloc WriteDescriptorSet[6];
            for (int i = 0; i < 6; i++)
            {
                writes[i] = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = _particleRtBuildDescriptorSet[slot],
                    DstBinding = bindings[i],
                    DescriptorCount = 1,
                    DescriptorType = bindings[i] == 8 ? DescriptorType.UniformBuffer : DescriptorType.StorageBuffer,
                    PBufferInfo = &infos[i]
                };
            }
            _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 6, writes, 0, null);
        }

        /// <summary>
        /// Builds/refreshes billboard BLAS and appends TLAS instance + geometry info when enabled.
        /// </summary>
        private bool TryAppendParticleReflectionInstance(
            CommandBuffer cmd,
            ParticleSystemManager particles,
            List<RTGeometryInfo> geometryInfos,
            List<int> geoIndices,
            List<int> tlasGeoIndices,
            List<RTMaterialData> materials,
            List<(Matrix4 transform, AccelerationStructureKHR blas, uint sbtOffset, uint mask)> instList,
            int frameIdx)
        {
            if (!RtSettings.EnableBillboardReflections || RtSettings.BounceCount <= 1)
                return false;
            // Do not rebuild particle BLAS into a CB that will skip TraceRays — still races the
            // other slot if hold/quarantine clears mid-frame, and wastes GPU on Play/stop.
            if (_rtTraceSuspended || _rtPostReloadHold
                || (_asManager?.HasQuarantinedBlas ?? false)
                || !(_asManager?.IsBlasFenceIdle() ?? true))
                return false;
            if (!particles.TryGetRtBillboardReflectionSources(
                    out var particlePool,
                    out var aliveQuadIndices,
                    out var simParams,
                    out var counterBlock,
                    out var aliveQuadCount,
                    out _))
                return false;

            uint quadCount = Math.Min(aliveQuadCount, MaxParticleReflectionQuads);
            if (quadCount == 0)
                return false;

            int slot = frameIdx & 1;
            EnsureParticleReflectionCapacity(frameIdx, quadCount);
            if (_particleRtBlas[slot].Handle == 0
                || _particleRtVertexBuffer[slot] == null
                || _particleRtIndexBuffer[slot] == null
                || _particleRtScratchBuffer[slot] == null)
                return false;

            InitParticleReflectionBuildPipeline();
            if (_particleRtBuildDescriptorSet[slot].Handle == 0)
                return false;
            UpdateParticleReflectionBuildDescriptors(frameIdx, particlePool, counterBlock, simParams, aliveQuadIndices);

            _ctx.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _particleRtBuildPipeline);
            var ds = _particleRtBuildDescriptorSet[slot];
            _ctx.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _particleRtBuildPipelineLayout, 0, 1, &ds, 0, null);

            var push = stackalloc uint[2];
            push[0] = _particleRtMaxQuads[slot];
            push[1] = quadCount;
            _ctx.Vk.CmdPushConstants(cmd, _particleRtBuildPipelineLayout, ShaderStageFlags.ComputeBit, 0, 8, push);
            _ctx.Vk.CmdDispatch(cmd, (quadCount + 255) / 256, 1, 1);

            var barrier = new MemoryBarrier
            {
                SType = StructureType.MemoryBarrier,
                SrcAccessMask = AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.AccelerationStructureReadBitKhr | AccessFlags.ShaderReadBit
            };
            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 1, &barrier, 0, null, 0, null);

            uint vertexCount = quadCount * 8;
            uint indexCount = quadCount * 36;
            _asManager.CmdBuildSkeletalBLAS(
                cmd,
                _particleRtBlas[slot],
                _particleRtVertexBuffer[slot]!.GetDeviceAddress(),
                vertexCount,
                indexCount,
                _particleRtIndexBuffer[slot]!.GetDeviceAddress(),
                _particleRtScratchBuffer[slot]!);

            var asBarrier = new MemoryBarrier
            {
                SType = StructureType.MemoryBarrier,
                SrcAccessMask = AccessFlags.AccelerationStructureWriteBitKhr,
                DstAccessMask = AccessFlags.AccelerationStructureReadBitKhr
            };
            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 1, &asBarrier, 0, null, 0, null);

            int matIdx = materials.Count;
            materials.Add(new RTMaterialData
            {
                AlbedoColor = Vector4.One,
                EmissiveColor = Vector3.Zero,
                Metallic = 0f,
                Roughness = 1f,
                AO = 1f,
                AlbedoMapIdx = -1
            });

            int geoIdx = geometryInfos.Count;
            geometryInfos.Add(new RTGeometryInfo
            {
                VertexAddress = _particleRtVertexBuffer[slot]!.GetDeviceAddress(),
                IndexAddress = _particleRtIndexBuffer[slot]!.GetDeviceAddress(),
                MaterialIdx = matIdx,
                BoneOffset = -1,
                IndexCount = (int)indexCount,
                VertexCount = (int)vertexCount
            });

            geoIndices.Add(geoIdx);
            tlasGeoIndices.Add(geoIdx);
            instList.Add((Matrix4.Identity, _particleRtBlas[slot], ParticleReflectionSbtOffset, ParticleReflectionInstanceMask));
            RtHangDiag.NoteBlas($"ParticleReflect slot={slot} quads={quadCount} max={_particleRtMaxQuads[slot]}");
            return true;
        }
    }
}
