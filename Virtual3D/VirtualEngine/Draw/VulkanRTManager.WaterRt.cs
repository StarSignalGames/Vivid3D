using System;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Virtual3D.Vulkan;
using Virtual3D.World;
using Virtual3D.Core;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Screen-space water RT pass: plane intersect + normal-map ripples, then reflection /
    /// refraction TraceRays against Raytraced|RasterizerRT (mask 0x03).
    /// </summary>
    public unsafe partial class VulkanRTManager
    {
        private Pipeline _waterRtPipeline;
        private PipelineLayout _waterRtPipelineLayout;
        private VulkanBuffer? _waterSbtBuffer;
        private StridedDeviceAddressRegionKHR _waterRaygenRegion;
        private StridedDeviceAddressRegionKHR _waterMissRegion;
        private StridedDeviceAddressRegionKHR _waterHitRegion;
        private StridedDeviceAddressRegionKHR _waterCallableRegion;
        private readonly DescriptorSet[] _waterRtDescriptorSets = new DescriptorSet[2];
        private bool _waterRtPipelineReady;
        private bool _loggedWaterRtMapsMissing;

        private void EnsureWaterRtPipeline()
        {
            if (_waterRtPipelineReady && _waterRtPipeline.Handle != 0)
                return;
            if (_toolPreview || _ctx.RTPipeline == null)
                return;

            try
            {
                InitWaterRtPipeline();
                _waterRtPipelineReady = _waterRtPipeline.Handle != 0;
            }
            catch (Exception ex)
            {
                EngineDiagnostics.PrintEditorError($"[VulkanRT] Water RT pipeline failed: {ex.Message}");
                _waterRtPipelineReady = false;
            }
        }

        private void InitWaterRtPipeline()
        {
            DestroyWaterRtPipeline();

            // Reuse the main RT descriptor / texture layouts + 256-byte push block.
            var pushRange = new PushConstantRange
            {
                StageFlags = ShaderStageFlags.RaygenBitKhr | ShaderStageFlags.ClosestHitBitKhr | ShaderStageFlags.MissBitKhr,
                Offset = 0,
                Size = 256
            };
            var layouts = stackalloc DescriptorSetLayout[2] { _rtDescriptorLayout, _textureDescriptorLayout };
            var pipelineLayoutInfo = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 2,
                PSetLayouts = layouts,
                PushConstantRangeCount = 1,
                PPushConstantRanges = &pushRange
            };
            _ctx.Vk.CreatePipelineLayout(_ctx.Device, &pipelineLayoutInfo, null, out _waterRtPipelineLayout);

            var rGenCode = VulkanShaderCompiler.LoadShaderBytes("water_rt.rgen.spv");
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
                var rtPipelineInfo = new RayTracingPipelineCreateInfoKHR
                {
                    SType = StructureType.RayTracingPipelineCreateInfoKhr,
                    StageCount = (uint)stages.Length,
                    PStages = pStages,
                    GroupCount = (uint)groups.Length,
                    PGroups = pGroups,
                    // Must be >= 2: rt_chit still contains shadow TraceRayEXT (even when
                    // EnableShadows=0 at runtime). Depth 1 → DeviceLost on TraceRays.
                    MaxPipelineRayRecursionDepth = 2,
                    Layout = _waterRtPipelineLayout
                };
                var res = _ctx.RTPipeline.CreateRayTracingPipelines(_ctx.Device, default, default, 1, &rtPipelineInfo, null, out _waterRtPipeline);
                if (res != Result.Success || _waterRtPipeline.Handle == 0)
                    throw new Exception($"Water RT pipeline create failed: {res}");
            }

            _ctx.Vk.DestroyShaderModule(_ctx.Device, rGenModule, null);
            _ctx.Vk.DestroyShaderModule(_ctx.Device, rMissModule, null);
            _ctx.Vk.DestroyShaderModule(_ctx.Device, shadowMissModule, null);
            _ctx.Vk.DestroyShaderModule(_ctx.Device, rChitModule, null);
            _ctx.Vk.DestroyShaderModule(_ctx.Device, rSkelChitModule, null);
            _ctx.Vk.DestroyShaderModule(_ctx.Device, rParticleChitModule, null);
            foreach (var s in stages)
                SilkMarshal.Free((IntPtr)s.PName);

            BuildWaterSBT((uint)groups.Length);

            // Own descriptor sets — never rewrite the main RT set after TraceRays is recorded
            // (that made primary rays write into water maps at submit → black buildings when idle).
            for (int i = 0; i < 2; i++)
            {
                if (_waterRtDescriptorSets[i].Handle == 0)
                    _waterRtDescriptorSets[i] = AllocateSet(_rtDescriptorLayout);
            }
        }

        private void UpdateWaterRtDescriptors(
            int frameIdx,
            ImageView reflectView,
            ImageView refractView,
            ImageView depthView,
            ImageView sceneColorView)
        {
            var ds = _waterRtDescriptorSets[frameIdx];
            if (ds.Handle == 0)
                return;

            var tlas = _asManager.GetTLAS(frameIdx);
            var reflectInfo = new DescriptorImageInfo { ImageView = reflectView, ImageLayout = ImageLayout.General };
            var refractInfo = new DescriptorImageInfo { ImageView = refractView, ImageLayout = ImageLayout.General };
            var depthInfo = new DescriptorImageInfo
            {
                Sampler = _sampler,
                ImageView = depthView.Handle != 0 ? depthView : _dummy2DView,
                ImageLayout = ImageLayout.ShaderReadOnlyOptimal
            };
            // Dummy storage for unused chit/rgen slots (must be valid views).
            var dummyStorage = new DescriptorImageInfo
            {
                ImageView = _rayResultView.Handle != 0 ? _rayResultView : reflectView,
                ImageLayout = ImageLayout.General
            };
            var normalStorage = new DescriptorImageInfo
            {
                ImageView = _renderNormalView.Handle != 0 ? _renderNormalView : dummyStorage.ImageView,
                ImageLayout = ImageLayout.General
            };
            var albedoStorage = new DescriptorImageInfo
            {
                ImageView = _renderAlbedoView.Handle != 0 ? _renderAlbedoView : dummyStorage.ImageView,
                ImageLayout = ImageLayout.General
            };
            // Binding 8: pre-water scene HDR for hybrid SSR (imageLoad in water_rt.rgen).
            var sceneColorStorage = new DescriptorImageInfo
            {
                ImageView = sceneColorView.Handle != 0 ? sceneColorView : dummyStorage.ImageView,
                ImageLayout = ImageLayout.General
            };

            ImageView envView = _dummyCubeView;
            bool needEnvCube = RtSettings.EnvIntensity > 0f
                || (RtSettings.EnableSkyboxReflections && GameRenderer.UsesCubeMapSky);
            if (needEnvCube)
            {
                var envTex = GameRenderer.EnvironmentMap?.VulkanTexture;
                if (envTex != null && envTex.IsCube && envTex.ImageView.Handle != 0)
                    envView = envTex.ImageView;
            }
            var envInfo = new DescriptorImageInfo
            {
                Sampler = _sampler,
                ImageView = envView,
                ImageLayout = ImageLayout.ShaderReadOnlyOptimal
            };

            var writes = stackalloc WriteDescriptorSet[12];
            int n = 0;
            writes[n++] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &reflectInfo };
            writes[n++] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &depthInfo };
            writes[n++] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 3, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &normalStorage };
            writes[n++] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 5, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &refractInfo };
            writes[n++] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 6, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &normalStorage };
            writes[n++] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 7, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &albedoStorage };
            writes[n++] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 8, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &sceneColorStorage };
            writes[n++] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 9, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &dummyStorage };
            writes[n++] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 10, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &dummyStorage };
            writes[n++] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 11, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &albedoStorage };
            writes[n++] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = ds, DstBinding = 12, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &envInfo };

            if (tlas.Handle != 0)
            {
                var asHandles = stackalloc AccelerationStructureKHR[1] { tlas };
                var asWriteInfo = new WriteDescriptorSetAccelerationStructureKHR
                {
                    SType = StructureType.WriteDescriptorSetAccelerationStructureKhr,
                    AccelerationStructureCount = 1,
                    PAccelerationStructures = asHandles
                };
                writes[n] = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = ds,
                    DstBinding = 0,
                    DescriptorCount = 1,
                    DescriptorType = DescriptorType.AccelerationStructureKhr,
                    PNext = &asWriteInfo
                };
                n++;
                _ctx.Vk.UpdateDescriptorSets(_ctx.Device, (uint)n, writes, 0, null);
            }
            else
            {
                _ctx.Vk.UpdateDescriptorSets(_ctx.Device, (uint)n, writes, 0, null);
            }
        }

        private void BuildWaterSBT(uint groupCount)
        {
            var props = new PhysicalDeviceRayTracingPipelinePropertiesKHR { SType = StructureType.PhysicalDeviceRayTracingPipelinePropertiesKhr };
            var devProps = new PhysicalDeviceProperties2 { SType = StructureType.PhysicalDeviceProperties2, PNext = &props };
            _ctx.Vk.GetPhysicalDeviceProperties2(_ctx.PhysicalDevice, &devProps);
            uint handleSize = props.ShaderGroupHandleSize;
            uint handleAlignment = props.ShaderGroupBaseAlignment;
            uint alignedSize = (handleSize + handleAlignment - 1) & ~(handleAlignment - 1);
            ulong sbtSize = (ulong)alignedSize * groupCount;

            _waterSbtBuffer?.Dispose();
            _waterSbtBuffer = new VulkanBuffer(
                _ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, sbtSize,
                BufferUsageFlags.ShaderBindingTableBitKhr | BufferUsageFlags.ShaderDeviceAddressBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

            byte[] handles = new byte[handleSize * groupCount];
            fixed (byte* pHandles = handles)
                _ctx.RTPipeline.GetRayTracingShaderGroupHandles(_ctx.Device, _waterRtPipeline, 0, groupCount, (nuint)handles.Length, pHandles);

            byte[] alignedHandles = new byte[sbtSize];
            for (int i = 0; i < (int)groupCount; i++)
                Array.Copy(handles, i * (int)handleSize, alignedHandles, i * (int)alignedSize, (int)handleSize);
            fixed (void* pAH = alignedHandles)
                _waterSbtBuffer.CopyFrom(pAH, sbtSize);

            ulong baseAddr = _waterSbtBuffer.GetDeviceAddress();
            _waterRaygenRegion = new StridedDeviceAddressRegionKHR { DeviceAddress = baseAddr, Stride = alignedSize, Size = alignedSize };
            _waterMissRegion = new StridedDeviceAddressRegionKHR { DeviceAddress = baseAddr + alignedSize, Stride = alignedSize, Size = alignedSize * 2 };
            _waterHitRegion = new StridedDeviceAddressRegionKHR { DeviceAddress = baseAddr + alignedSize * 3, Stride = alignedSize, Size = alignedSize * (groupCount - 3) };
            _waterCallableRegion = default;
        }

        private void DestroyWaterRtPipeline()
        {
            if (_waterRtPipeline.Handle != 0)
            {
                _ctx.Vk.DestroyPipeline(_ctx.Device, _waterRtPipeline, null);
                _waterRtPipeline = default;
            }
            if (_waterRtPipelineLayout.Handle != 0)
            {
                _ctx.Vk.DestroyPipelineLayout(_ctx.Device, _waterRtPipelineLayout, null);
                _waterRtPipelineLayout = default;
            }
            _waterSbtBuffer?.Dispose();
            _waterSbtBuffer = null;
            _waterRaygenRegion = default;
            _waterMissRegion = default;
            _waterHitRegion = default;
            _waterRtPipelineReady = false;
        }

        /// <summary>
        /// Trace water reflection/refraction into the planar water maps, then redraw water into HybridHdr.
        /// Always redraws deferred water so the surface is not missing when TLAS is empty.
        /// </summary>
        /// <returns>True when water RT maps were traced this frame.</returns>
        private bool RecordWaterRtPass(
            CommandBuffer cmd,
            Matrix4 view,
            Matrix4 proj,
            Vector3 camPos,
            int frameIdx,
            int lightCount)
        {
            var raster = VulkanRasterManager.FindForRt(this);
            if (raster == null || !raster.WantsRtWater)
                return false;

            var zRemap = Matrix4.CreateScale(1, 1, 0.5f) * Matrix4.CreateTranslation(0, 0, 0.5f);
            var vProj = proj * zRemap;

            bool traced = false;
            if (raster.PrepareRtWaterTargets(out float waterY, out float uvScale, out float time, out Tex2D? normalMap)
                && raster.TryGetWaterRtImages(
                    out Image reflectImg, out ImageView reflectView,
                    out Image refractImg, out ImageView refractView,
                    out int mapW, out int mapH))
            {
                EnsureWaterRtPipeline();
                if (_waterRtPipelineReady
                    && _waterRtPipeline.Handle != 0
                    && _waterRaygenRegion.DeviceAddress != 0
                    && _asManager.GetTLAS(frameIdx).Handle != 0
                    && _ctx.RTPipeline != null
                    && mapW > 0 && mapH > 0)
                {
                    int normalIdx = -1;
                    if (normalMap != null)
                        normalIdx = GetOrImportTexture(normalMap);

                    // Pre-water scene for hybrid SSR (ComposeHybrid already ran).
                    bool useHybridScene = LastOutputIsHybrid && _hybridHdrView.Handle != 0;
                    Image sceneColorImg = useHybridScene ? _hybridHdrImage : _renderColorImage;
                    ImageView sceneColorView = useHybridScene ? _hybridHdrView : _renderColorView;

                    UpdateTextureDescriptors();
                    UpdateWaterRtDescriptors(
                        frameIdx, reflectView, refractView,
                        _renderLinearDepthView.Handle != 0 ? _renderLinearDepthView : _dummy2DView,
                        sceneColorView);

                    InsertRTImageBarrier(cmd, reflectImg, ImageLayout.General, ImageLayout.General,
                        AccessFlags.ShaderReadBit, AccessFlags.ShaderWriteBit, ColorSubresource);
                    InsertRTImageBarrier(cmd, refractImg, ImageLayout.General, ImageLayout.General,
                        AccessFlags.ShaderReadBit, AccessFlags.ShaderWriteBit, ColorSubresource);
                    if (_renderLinearDepthImage.Handle != 0)
                    {
                        InsertRTImageBarrier(cmd, _renderLinearDepthImage, ImageLayout.General, ImageLayout.ShaderReadOnlyOptimal,
                            AccessFlags.ShaderWriteBit | AccessFlags.ColorAttachmentWriteBit, AccessFlags.ShaderReadBit, ColorSubresource);
                    }
                    if (sceneColorImg.Handle != 0)
                    {
                        InsertRTImageBarrier(cmd, sceneColorImg, ImageLayout.General, ImageLayout.General,
                            AccessFlags.ShaderWriteBit | AccessFlags.ColorAttachmentWriteBit,
                            AccessFlags.ShaderReadBit, ColorSubresource);
                    }

                    var constants = new RTConstants
                    {
                        InvView = Matrix4.Invert(view),
                        InvProj = Matrix4.Invert(vProj),
                        CamPos = new Vector4(camPos, waterY),
                        LightCount = lightCount,
                        LightBufferAddress = _lightBuffer?.GetDeviceAddress() ?? 0,
                        MaterialBufferAddress = _materialBuffer?.GetDeviceAddress() ?? 0,
                        GeometryBufferAddress = _geometryBuffer?.GetDeviceAddress() ?? 0,
                        BoneBufferAddress = _boneBuffer?.GetDeviceAddress() ?? 0
                    };
                    constants.ApplyRtSettings();
                    // Water-only packs (rgen reads these; chit must keep real material biases):
                    // camPos.w = waterY, frameIndex = floatBits(uvScale), reflectionSoftness = time,
                    // enableBillboardReflections = normal map idx.
                    // enableReflections bit0 = hybrid SSR before TraceRay.
                    // Single-hit reflect TraceRay; no bounce/shadow TraceRays.
                    // Maps equal size; launch may be half-res (see EnsureWaterPlanarResourcesForRt).
                    constants.ReflectionSoftness = time;
                    constants.FrameIndex = BitConverter.SingleToInt32Bits(uvScale);
                    constants.EnableTemporal = 0; // frameIndex holds uvScale, not a frame seed
                    constants.BounceCount = 1;
                    constants.EnableReflections = RtSettings.UseRtWaterHybridSsr ? 1 : 0;
                    constants.EnableShadows = 0;
                    constants.EnvIntensity = Math.Max(RtSettings.EnvIntensity, 1.15f);
                    constants.EnableBillboardReflections = normalIdx;
                    constants.GeometryCount = _rtGeometryCount;

                    _ctx.Vk.CmdBindPipeline(cmd, PipelineBindPoint.RayTracingKhr, _waterRtPipeline);
                    var waterDs = stackalloc DescriptorSet[2]
                    {
                        _waterRtDescriptorSets[frameIdx],
                        _textureDescriptorSet
                    };
                    _ctx.Vk.CmdBindDescriptorSets(
                        cmd, PipelineBindPoint.RayTracingKhr, _waterRtPipelineLayout,
                        0, 2, waterDs, 0, null);
                    _ctx.Vk.CmdPushConstants(
                        cmd, _waterRtPipelineLayout,
                        ShaderStageFlags.RaygenBitKhr | ShaderStageFlags.ClosestHitBitKhr | ShaderStageFlags.MissBitKhr,
                        0, (uint)sizeof(RTConstants), &constants);

                    fixed (StridedDeviceAddressRegionKHR* pRaygen = &_waterRaygenRegion)
                    fixed (StridedDeviceAddressRegionKHR* pMiss = &_waterMissRegion)
                    fixed (StridedDeviceAddressRegionKHR* pHit = &_waterHitRegion)
                    fixed (StridedDeviceAddressRegionKHR* pCallable = &_waterCallableRegion)
                    {
                        // Launch must match water map extent (half-res when enabled).
                        _ctx.RTPipeline.CmdTraceRays(
                            cmd, pRaygen, pMiss, pHit, pCallable,
                            (uint)mapW, (uint)mapH, 1);
                    }

                    InsertRTImageBarrier(cmd, reflectImg, ImageLayout.General, ImageLayout.ShaderReadOnlyOptimal,
                        AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit, ColorSubresource);
                    InsertRTImageBarrier(cmd, refractImg, ImageLayout.General, ImageLayout.ShaderReadOnlyOptimal,
                        AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit, ColorSubresource);

                    raster.NotifyWaterRtMapsReady();
                    traced = true;
                }
            }

            if (!traced)
            {
                if (!_loggedWaterRtMapsMissing)
                {
                    _loggedWaterRtMapsMissing = true;
                    EngineDiagnostics.PrintEditor("[VulkanRT] RT Water: draw without RT maps (TLAS/pipeline unavailable)");
                }
            }
            else
            {
                _loggedWaterRtMapsMissing = false;
            }

            // Only draw onto HybridHdr when maps were actually traced this frame.
            ImageView colorTarget = (_hybridHdrView.Handle != 0 && LastOutputIsHybrid && traced)
                ? _hybridHdrView
                : _renderColorView;
            raster.RenderWaterSurfacesAfterRt(cmd, view, vProj, colorTarget);
            return traced;
        }
    }
}
