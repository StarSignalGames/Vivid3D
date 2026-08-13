using System;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Virtual3D.Draw;
using Virtual3D.ECS;
using GraphicsHal = Virtual3D.Graphics;

namespace Virtual3D.World
{
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct CinematicSSRConstants
    {
        public Matrix4 uProjection;
        public Matrix4 uInvProjection;
        public Matrix4 uView;
        public float uIntensity;
        public int uMaxSteps;
        public float uThickness;
        public float uResolutionScale;
        public int uDebugMode;
    }

    public class CinematicSSR : PostProcess
    {
        public override string Name => "Cinematic SSR";

        public float Intensity { get; set; } = 1.0f;
        public int MaxSteps { get; set; } = 400; // Large step count is fine for 2D DDA
        public float Thickness { get; set; } = 0.5f;
        public int DebugMode { get; set; } = 0;


        private Pipeline _pipeline;
        private PipelineLayout _pipelineLayout;
        private DescriptorSetLayout _descriptorSetLayout;
        private DescriptorSet _descriptorSet;
        private bool _initialized;
        private VulkanRTManager? _rt;
        
        private Sampler _sampler;

        public override void Apply(Draw2D renderer, RenderTarget2D source, RenderTarget2D? destination, Action<Draw2D, string>? maskRequest = null)
        {
            // OpenGL not supported for this fresh post-process
        }

        public override void ApplyVulkan(VulkanRTManager rt, CommandBuffer cmd, Image sourceImage, ImageView sourceView, Image dstImage, ImageView dstView, CameraComponent camera)
        {
            ApplyVulkanCore(rt, cmd, sourceImage, sourceView, dstImage, dstView, camera);
        }

        /// <summary>HAL apply for DX12: SSR is recorded by RasterManagerDX12 when enabled.</summary>
        public void ApplyHal(GraphicsHal.IRenderContext ctx, GraphicsHal.CommandBuffer cmd, GraphicsHal.TextureView sourceColor, GraphicsHal.TextureView destination, CameraComponent camera)
        {
            _ = ctx; _ = cmd; _ = sourceColor; _ = destination; _ = camera;
        }

        private unsafe void ApplyVulkanCore(VulkanRTManager rt, CommandBuffer cmd, Image sourceImage, ImageView sourceView, Image dstImage, ImageView dstView, CameraComponent camera)
        {
            if (!_initialized)
            {
                InitializeVulkan(rt);
                _rt = rt;
                _initialized = true;
            }

            // Update Descriptor Set
            var colorInfo = new DescriptorImageInfo { Sampler = _sampler, ImageView = sourceView, ImageLayout = ImageLayout.General };
            var depthInfo = new DescriptorImageInfo { Sampler = _sampler, ImageView = rt.MainDepthView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            var normalInfo = new DescriptorImageInfo { Sampler = _sampler, ImageView = rt.MainNormalView, ImageLayout = ImageLayout.General };
            var albedoInfo = new DescriptorImageInfo { Sampler = _sampler, ImageView = rt.MainAlbedoView, ImageLayout = ImageLayout.General };
            var outInfo = new DescriptorImageInfo { ImageView = dstView, ImageLayout = ImageLayout.General };

            var writes = stackalloc WriteDescriptorSet[5];
            writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _descriptorSet, DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &colorInfo };
            writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _descriptorSet, DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &depthInfo };
            writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _descriptorSet, DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &normalInfo };
            writes[3] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _descriptorSet, DstBinding = 3, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &albedoInfo };
            writes[4] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _descriptorSet, DstBinding = 4, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &outInfo };

            rt.Context.Vk.UpdateDescriptorSets(rt.Context.Device, 5, writes, 0, null);

            // Projection setup (shared for both Rust and C# paths)
            var proj = camera.GetProjectionMatrix();
            var zRemap = new Matrix4(
                1,  0,    0,   0,
                0,  1,    0,   0,
                0,  0, 0.5f,   0,
                0,  0, 0.5f,   1
            );
            var vulkanProj    = proj * zRemap;
            var invVulkanProj = Matrix4.Invert(vulkanProj);
            var view          = camera.GetViewMatrix();
            uint groupX = (uint)(rt.RenderWidth  + 15) / 16;
            uint groupY = (uint)(rt.RenderHeight + 15) / 16;

            if (VirtualRustIO.IsAvailable && GameRendererRust.Current != null)
            {
                var p = new VirtualRustIO.CinematicSSRPassParams
                {
                    Cmd            = (ulong)cmd.Handle,
                    Pipeline       = (ulong)_pipeline.Handle,
                    PipelineLayout = (ulong)_pipelineLayout.Handle,
                    DescriptorSet  = (ulong)_descriptorSet.Handle,
                    DispatchX      = groupX,
                    DispatchY      = groupY,
                    Pad            = 0,
                    Push = new VirtualRustIO.CinematicSSRPushRust
                    {
                        Projection       = vulkanProj,
                        InvProjection    = invVulkanProj,
                        View             = view,
                        Intensity        = Intensity,
                        MaxSteps         = MaxSteps,
                        Thickness        = Thickness,
                        ResolutionScale  = 1.0f,
                        DebugMode        = DebugMode,
                    },
                };
                VirtualRustIO.Raster_RecordCinematicSSR(&p);
                return;
            }

            // ── C# fallback ───────────────────────────────────────────────────
            rt.TransitionPublicImageLayout(cmd, dstImage,    Format.R16G16B16A16Sfloat, ImageLayout.General, ImageLayout.General);
            rt.TransitionPublicImageLayout(cmd, sourceImage, Format.R16G16B16A16Sfloat, ImageLayout.General, ImageLayout.General);

            rt.Context.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _pipeline);
            rt.Context.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _pipelineLayout, 0, 1, in _descriptorSet, 0, null);

            var constants = new CinematicSSRConstants
            {
                uProjection    = vulkanProj,
                uInvProjection = invVulkanProj,
                uView          = view,
                uIntensity     = Intensity,
                uMaxSteps      = MaxSteps,
                uThickness     = Thickness,
                uResolutionScale = 1.0f,
                uDebugMode     = DebugMode
            };
            rt.Context.Vk.CmdPushConstants(cmd, _pipelineLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(CinematicSSRConstants), &constants);
            rt.Context.Vk.CmdDispatch(cmd, groupX, groupY, 1);

            rt.TransitionPublicImageLayout(cmd, dstImage, Format.R16G16B16A16Sfloat, ImageLayout.General, ImageLayout.General);
        }

        private unsafe void InitializeVulkan(VulkanRTManager rt)
        {
            var bindings = stackalloc DescriptorSetLayoutBinding[5];
            bindings[0] = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            bindings[1] = new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            bindings[2] = new DescriptorSetLayoutBinding { Binding = 2, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            bindings[3] = new DescriptorSetLayoutBinding { Binding = 3, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            bindings[4] = new DescriptorSetLayoutBinding { Binding = 4, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };

            var layoutInfo = new DescriptorSetLayoutCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount = 5,
                PBindings = bindings
            };
            rt.Context.Vk.CreateDescriptorSetLayout(rt.Context.Device, &layoutInfo, null, out _descriptorSetLayout);

            var pushConstant = new PushConstantRange
            {
                StageFlags = ShaderStageFlags.ComputeBit,
                Offset = 0,
                Size = (uint)sizeof(CinematicSSRConstants)
            };

            var pipelineLayoutInfo = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 1,
                PSetLayouts = (DescriptorSetLayout*)System.Runtime.CompilerServices.Unsafe.AsPointer(ref _descriptorSetLayout),
                PushConstantRangeCount = 1,
                PPushConstantRanges = &pushConstant
            };
            rt.Context.Vk.CreatePipelineLayout(rt.Context.Device, &pipelineLayoutInfo, null, out _pipelineLayout);

            var shaderCode = VulkanShaderCompiler.LoadShaderBytes("cinematic_ssr.comp.spv");
            var shaderModule = rt.CreatePublicShaderModule(shaderCode);

            var shaderStageInfo = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = ShaderStageFlags.ComputeBit,
                Module = shaderModule,
                PName = (byte*)Marshal.StringToHGlobalAnsi("main")
            };

            var pipelineInfo = new ComputePipelineCreateInfo
            {
                SType = StructureType.ComputePipelineCreateInfo,
                Layout = _pipelineLayout,
                Stage = shaderStageInfo
            };
            rt.Context.Vk.CreateComputePipelines(rt.Context.Device, default, 1, &pipelineInfo, null, out _pipeline);

            Marshal.FreeHGlobal((IntPtr)shaderStageInfo.PName);
            rt.Context.Vk.DestroyShaderModule(rt.Context.Device, shaderModule, null);

            var allocInfo = new DescriptorSetAllocateInfo
            {
                SType = StructureType.DescriptorSetAllocateInfo,
                DescriptorPool = rt.DescriptorPool,
                DescriptorSetCount = 1,
                PSetLayouts = (DescriptorSetLayout*)System.Runtime.CompilerServices.Unsafe.AsPointer(ref _descriptorSetLayout)
            };
            rt.Context.Vk.AllocateDescriptorSets(rt.Context.Device, &allocInfo, out _descriptorSet);

            var samplerInfo = new SamplerCreateInfo
            {
                SType = StructureType.SamplerCreateInfo,
                MagFilter = Filter.Linear,
                MinFilter = Filter.Linear,
                AddressModeU = SamplerAddressMode.ClampToEdge,
                AddressModeV = SamplerAddressMode.ClampToEdge,
                AddressModeW = SamplerAddressMode.ClampToEdge,
                MipmapMode = SamplerMipmapMode.Linear,
                MaxLod = 1.0f
            };
            rt.Context.Vk.CreateSampler(rt.Context.Device, &samplerInfo, null, out _sampler);
        }

        public override unsafe void Dispose()
        {
            if (!_initialized || _rt == null) return;
            _rt.Context.Vk.DestroySampler(_rt.Context.Device, _sampler, null);
            _rt.Context.Vk.DestroyPipeline(_rt.Context.Device, _pipeline, null);
            _rt.Context.Vk.DestroyPipelineLayout(_rt.Context.Device, _pipelineLayout, null);
            _rt.Context.Vk.DestroyDescriptorSetLayout(_rt.Context.Device, _descriptorSetLayout, null);
        }
    }
}
