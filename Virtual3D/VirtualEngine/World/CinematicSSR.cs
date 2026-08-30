using System;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Virtual3D.Draw;
using Virtual3D.ECS;
using Virtual3D.UI;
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
        public int uEnvironmentMode;
        public float uNightFactor;
        public float uSunDiscIntensity;
        public Vector4 uSunDir;
        public Vector4 uEnvironmentColor;
    }

    public class CinematicSSR : PostProcess
    {
        public override string Name => "Cinematic SSR";

        public float Intensity { get; set; } = 1.0f;
        [Range(1, 512)]
        public int MaxSteps { get; set; } = 300;
        public float Thickness { get; set; } = 0.5f;
        public int DebugMode { get; set; } = 0;


        private Pipeline _pipeline;
        private PipelineLayout _pipelineLayout;
        private DescriptorSetLayout _descriptorSetLayout;
        private DescriptorSet _descriptorSet;
        private bool _initialized;
        private VulkanRTManager? _rt;
        
        private Sampler _sampler;

        /// <summary>Sky fallback for SSR misses: cubemap, solid color, or Bruneton PBR LUTs.</summary>
        public static void FillSkyConstants(ref CinematicSSRConstants c)
        {
            bool colorSky = GameRenderer.ActiveEnvironmentType == EnvironmentType.Color;
            bool pbrSky = GameRenderer.UsesPbrSky;
            bool pbrLuts = pbrSky && GameRenderer.Atmosphere is { LutsReady: true };
            var cel = PbrSkySettings.Current;
            c.uEnvironmentMode = colorSky ? 1 : (pbrLuts ? 2 : 0);
            c.uNightFactor = cel.NightFactor;
            c.uSunDiscIntensity = Math.Max(cel.SunLightIntensity / 4.5f, cel.SunElevation > -0.05f ? 0.4f : 0f);
            c.uSunDir = new Vector4(cel.SunDir, 0f);
            var envCol = colorSky
                ? EnvironmentColorUtil.ToHdrForTonemap(GameRenderer.EnvironmentColor)
                : GameRenderer.EnvironmentColor;
            c.uEnvironmentColor = new Vector4(envCol, 0f);
        }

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

            ImageView cubeView = GameRenderer.EnvironmentMap?.VulkanTexture?.ImageView ?? default;
            if (cubeView.Handle == 0 && GameRenderer.Atmosphere is VulkanAtmosphereLuts atmCube && atmCube.EnvCube != null)
                cubeView = atmCube.EnvCube.ImageView;
            if (cubeView.Handle == 0)
                cubeView = rt.DummyCubeView;
            ImageView transView = rt.Dummy2DView;
            ImageView multiView = rt.Dummy2DView;
            if (GameRenderer.Atmosphere is VulkanAtmosphereLuts luts)
            {
                if (luts.Transmittance != null && luts.Transmittance.ImageView.Handle != 0)
                    transView = luts.Transmittance.ImageView;
                if (luts.MultiScatter != null && luts.MultiScatter.ImageView.Handle != 0)
                    multiView = luts.MultiScatter.ImageView;
            }
            var cubeInfo = new DescriptorImageInfo { Sampler = _sampler, ImageView = cubeView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            var transInfo = new DescriptorImageInfo { Sampler = _sampler, ImageView = transView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            var multiInfo = new DescriptorImageInfo { Sampler = _sampler, ImageView = multiView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };

            var writes = stackalloc WriteDescriptorSet[8];
            writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _descriptorSet, DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &colorInfo };
            writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _descriptorSet, DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &depthInfo };
            writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _descriptorSet, DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &normalInfo };
            writes[3] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _descriptorSet, DstBinding = 3, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &albedoInfo };
            writes[4] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _descriptorSet, DstBinding = 4, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &outInfo };
            writes[5] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _descriptorSet, DstBinding = 5, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &cubeInfo };
            writes[6] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _descriptorSet, DstBinding = 6, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &transInfo };
            writes[7] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _descriptorSet, DstBinding = 7, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &multiInfo };

            rt.Context.Vk.UpdateDescriptorSets(rt.Context.Device, 8, writes, 0, null);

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
                    Push = BuildRustPush(vulkanProj, invVulkanProj, view),
                };
                VirtualRustIO.Raster_RecordCinematicSSR(&p);
                return;
            }

            // ── C# fallback ───────────────────────────────────────────────────
            rt.TransitionPublicImageLayout(cmd, dstImage,    Format.R16G16B16A16Sfloat, ImageLayout.General, ImageLayout.General);
            rt.TransitionPublicImageLayout(cmd, sourceImage, Format.R16G16B16A16Sfloat, ImageLayout.General, ImageLayout.General);

            rt.Context.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _pipeline);
            rt.Context.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _pipelineLayout, 0, 1, in _descriptorSet, 0, null);

            var constants = BuildConstants(vulkanProj, invVulkanProj, view);
            rt.Context.Vk.CmdPushConstants(cmd, _pipelineLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(CinematicSSRConstants), &constants);
            rt.Context.Vk.CmdDispatch(cmd, groupX, groupY, 1);

            rt.TransitionPublicImageLayout(cmd, dstImage, Format.R16G16B16A16Sfloat, ImageLayout.General, ImageLayout.General);
        }

        private CinematicSSRConstants BuildConstants(Matrix4 vulkanProj, Matrix4 invVulkanProj, Matrix4 view)
        {
            var constants = new CinematicSSRConstants
            {
                uProjection = vulkanProj,
                uInvProjection = invVulkanProj,
                uView = view,
                uIntensity = Intensity,
                uMaxSteps = MaxSteps,
                uThickness = Thickness,
                uResolutionScale = 1.0f,
                uDebugMode = DebugMode
            };
            FillSkyConstants(ref constants);
            return constants;
        }

        private VirtualRustIO.CinematicSSRPushRust BuildRustPush(Matrix4 vulkanProj, Matrix4 invVulkanProj, Matrix4 view)
        {
            var c = BuildConstants(vulkanProj, invVulkanProj, view);
            return new VirtualRustIO.CinematicSSRPushRust
            {
                Projection = c.uProjection,
                InvProjection = c.uInvProjection,
                View = c.uView,
                Intensity = c.uIntensity,
                MaxSteps = c.uMaxSteps,
                Thickness = c.uThickness,
                ResolutionScale = c.uResolutionScale,
                DebugMode = c.uDebugMode,
                EnvironmentMode = c.uEnvironmentMode,
                NightFactor = c.uNightFactor,
                SunDiscIntensity = c.uSunDiscIntensity,
                SunDir = c.uSunDir,
                EnvironmentColor = c.uEnvironmentColor
            };
        }

        private unsafe void InitializeVulkan(VulkanRTManager rt)
        {
            var bindings = stackalloc DescriptorSetLayoutBinding[8];
            bindings[0] = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            bindings[1] = new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            bindings[2] = new DescriptorSetLayoutBinding { Binding = 2, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            bindings[3] = new DescriptorSetLayoutBinding { Binding = 3, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            bindings[4] = new DescriptorSetLayoutBinding { Binding = 4, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            bindings[5] = new DescriptorSetLayoutBinding { Binding = 5, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            bindings[6] = new DescriptorSetLayoutBinding { Binding = 6, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            bindings[7] = new DescriptorSetLayoutBinding { Binding = 7, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };

            var layoutInfo = new DescriptorSetLayoutCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount = 8,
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
                MaxLod = 16.0f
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
