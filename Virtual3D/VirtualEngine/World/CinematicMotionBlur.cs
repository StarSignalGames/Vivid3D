using System;
using System.ComponentModel;
using OpenTK.Mathematics;
using Virtual3D.Draw;
using Silk.NET.Vulkan;
using Virtual3D.Vulkan;
using Virtual3D.ECS;

namespace Virtual3D.World
{
    /// <summary>
    /// CinematicMotionBlur: Advanced McGuire et al. (2012) Reconstruction Filter.
    /// Hardened for production with robust pathfinding and diagnostic modes.
    /// </summary>
    public class CinematicMotionBlur : PostProcess
    {
        public override string Name => "Cinematic Motion Blur";

        [Category("Motion Blur")]
        [Description("The shutter angle determines the blur duration. 0.5 is 180 degrees (Cinematic).")]
        public float ShutterAngle { get; set; } = 0.5f;

        [Category("Motion Blur")]
        [Description("Number of samples for the gather filter. 64 is ideal for smooth streaks.")]
        public int SampleCount { get; set; } = 64;

        [Category("Motion Blur")]
        [Description("Scales perceived motion intensity.")]
        public float Strength { get; set; } = 1.0f;

        public enum CMBlurDebugMode
        {
            Off = 0,
            Velocity = 1,
            NeighborMax = 2,
            ColorInput = 3,
            DepthInput = 4,
            VelocityMag = 5
        }

        [Category("Motion Blur")]
        [Description("Diagnostic mode to visualize internal motion data.")]
        public CMBlurDebugMode DebugMode { get; set; } = CMBlurDebugMode.Velocity;

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        public struct DilateConstants
        {
            public Vector2 uTexelSize;
            public float uNear;
            public float uFar;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        public struct ReconstructConstants
        {
            public float uShutterAngle;
            public float uStrength;
            public int uSampleCount;
            public float uNear;
            public float uFar;
            public float uFpsScale;
            public Vector2 uTexelSize;
            public int uDebugMode;
        }

        private Pipeline _dilatePipeline;
        private PipelineLayout _dilatePipelineLayout;
        private DescriptorSetLayout _dilateDescriptorLayout;
        private DescriptorSet[] _dilateDescriptorSets = new DescriptorSet[2];

        private Pipeline _reconstructPipeline;
        private PipelineLayout _reconstructPipelineLayout;
        private DescriptorSetLayout _reconstructDescriptorLayout;
        private DescriptorSet[] _reconstructDescriptorSets = new DescriptorSet[2];
        private Sampler _sampler;

        private Image[] _vkDilateImages = new Image[2];
        private DeviceMemory[] _vkDilateMemories = new DeviceMemory[2];
        private ImageView[] _vkDilateViews = new ImageView[2];
        private int _vkWidth, _vkHeight;

        public CinematicMotionBlur()
        {
            Enabled = true;
        }

        public override void Resize(int width, int height)
        {
        }

        public override void Apply(Draw2D renderer, RenderTarget2D source, RenderTarget2D? destination, Action<Draw2D, string>? maskRequest = null)
        {
            if (destination != null) DirectDraw.Blit(source.Handle, destination);
        }

        public override unsafe void ApplyVulkan(VulkanRTManager rt, CommandBuffer cmd, Image sourceImage, ImageView sourceView, Image dstImage, ImageView dstView, CameraComponent camera)
        {
            if (!Enabled) return;

            int width = rt.RenderWidth;
            int height = rt.RenderHeight;

            uint tw = (uint)(width / 2);
            uint th = (uint)(height / 2);
            if (tw == 0) tw = 1; if (th == 0) th = 1;

            int fIdx = Virtual3D.Draw.GameRenderer.FrameIndex;

            if (_vkWidth != width || _vkHeight != height || _vkDilateImages[fIdx].Handle == 0)
            {
                _vkWidth = width;
                _vkHeight = height;

                if (_vkDilateImages[fIdx].Handle != 0) rt.DestroyPublicImage(_vkDilateImages[fIdx], _vkDilateMemories[fIdx], _vkDilateViews[fIdx]);

                (_vkDilateImages[fIdx], _vkDilateMemories[fIdx], _) = rt.CreatePublicInternalImage(tw, th, Format.R16G16Sfloat, ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit);
                _vkDilateViews[fIdx] = rt.CreatePublicView(_vkDilateImages[fIdx], Format.R16G16Sfloat);

                rt.TransitionPublicImageLayout(cmd, _vkDilateImages[fIdx], Format.R16G16Sfloat, ImageLayout.Undefined, ImageLayout.General);
            }

            if (_dilatePipeline.Handle == 0) InitVulkanPipelines(rt);

            // Update Descriptors
            UpdateVulkanDescriptors(rt, sourceView, dstView);

            float dt = Virtual3D.Core.GameManager.DeltaTime;
            if (dt < 0.0001f) dt = 0.0166667f;
            float fpsScale = Math.Clamp((1.0f / 60.0f) / dt, 0.2f, 5.0f);

            float near = camera?.NearPlane ?? 0.1f;
            float far  = camera?.FarPlane  ?? 1000.0f;

            if (VirtualRustIO.IsAvailable && GameRendererRust.Current != null)
            {
                var p = new VirtualRustIO.CinematicMotionBlurPassParams
                {
                    Cmd = (ulong)cmd.Handle,

                    DilatePipeline        = (ulong)_dilatePipeline.Handle,
                    DilatePipelineLayout  = (ulong)_dilatePipelineLayout.Handle,
                    DilateDs              = (ulong)_dilateDescriptorSets[fIdx].Handle,

                    ReconstructPipeline        = (ulong)_reconstructPipeline.Handle,
                    ReconstructPipelineLayout  = (ulong)_reconstructPipelineLayout.Handle,
                    ReconstructDs              = (ulong)_reconstructDescriptorSets[fIdx].Handle,

                    VelocityImage     = (ulong)rt.RenderVelocityImage.Handle,
                    LinearDepthImage  = (ulong)rt.MainLinearDepthImage.Handle,
                    DilateImage       = (ulong)_vkDilateImages[fIdx].Handle,
                    SourceImage       = (ulong)sourceImage.Handle,
                    DstImage          = (ulong)dstImage.Handle,

                    DilateDispatchX     = (tw + 15) / 16,
                    DilateDispatchY     = (th + 15) / 16,
                    ReconstructDispatchX = (uint)(_vkWidth  + 15) / 16,
                    ReconstructDispatchY = (uint)(_vkHeight + 15) / 16,

                    DilatePush = new VirtualRustIO.CMBlurDilatePushRust
                    {
                        TexelSizeX = 1.0f / tw,
                        TexelSizeY = 1.0f / th,
                        Near       = near,
                        Far        = far,
                    },
                    ReconstructPush = new VirtualRustIO.CMBlurReconstructPushRust
                    {
                        ShutterAngle = ShutterAngle,
                        Strength     = Strength,
                        SampleCount  = SampleCount,
                        Near         = near,
                        Far          = far,
                        FpsScale     = fpsScale,
                        TexelSizeX   = 1.0f / _vkWidth,
                        TexelSizeY   = 1.0f / _vkHeight,
                        DebugMode    = (int)DebugMode,
                    },
                };
                VirtualRustIO.Raster_RecordCinematicMotionBlur(&p);
                return;
            }

            // ── C# fallback ───────────────────────────────────────────────────

            // 1. Dilate Pass
            var dilateBarriers = stackalloc ImageMemoryBarrier[3];
            dilateBarriers[0] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = rt.RenderVelocityImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.ColorAttachmentWriteBit | AccessFlags.ShaderWriteBit, DstAccessMask = AccessFlags.ShaderReadBit };
            dilateBarriers[1] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = rt.MainLinearDepthImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.ColorAttachmentWriteBit | AccessFlags.ShaderWriteBit, DstAccessMask = AccessFlags.ShaderReadBit };
            dilateBarriers[2] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = _vkDilateImages[fIdx], SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.ShaderReadBit, DstAccessMask = AccessFlags.ShaderWriteBit };
            VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 3, dilateBarriers);

            rt.Context.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _dilatePipeline);
            var dsDilate = _dilateDescriptorSets[fIdx];
            rt.Context.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _dilatePipelineLayout, 0, 1, &dsDilate, 0, null);

            var dilateConsts = new DilateConstants { uTexelSize = new Vector2(1.0f / tw, 1.0f / th), uNear = near, uFar = far };
            rt.Context.Vk.CmdPushConstants(cmd, _dilatePipelineLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(DilateConstants), &dilateConsts);
            rt.Context.Vk.CmdDispatch(cmd, (tw + 15) / 16, (th + 15) / 16, 1);

            // 2. Reconstruct Pass
            var reconBarriers = stackalloc ImageMemoryBarrier[4];
            reconBarriers[0] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = _vkDilateImages[fIdx], SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.ShaderWriteBit, DstAccessMask = AccessFlags.ShaderReadBit };
            reconBarriers[1] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = sourceImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.ShaderWriteBit | AccessFlags.ColorAttachmentWriteBit, DstAccessMask = AccessFlags.ShaderReadBit };
            reconBarriers[2] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = rt.MainLinearDepthImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.ColorAttachmentWriteBit | AccessFlags.ShaderWriteBit, DstAccessMask = AccessFlags.ShaderReadBit };
            reconBarriers[3] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = dstImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1), SrcAccessMask = AccessFlags.ShaderReadBit, DstAccessMask = AccessFlags.ShaderWriteBit };
            VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 4, reconBarriers);

            rt.Context.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _reconstructPipeline);
            var dsRecon = _reconstructDescriptorSets[fIdx];
            rt.Context.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _reconstructPipelineLayout, 0, 1, &dsRecon, 0, null);

            var reconConsts = new ReconstructConstants {
                uShutterAngle = ShutterAngle, uStrength = Strength, uSampleCount = SampleCount,
                uNear = near, uFar = far, uFpsScale = fpsScale,
                uTexelSize = new Vector2(1.0f / _vkWidth, 1.0f / _vkHeight),
                uDebugMode = (int)DebugMode
            };
            rt.Context.Vk.CmdPushConstants(cmd, _reconstructPipelineLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(ReconstructConstants), &reconConsts);
            rt.Context.Vk.CmdDispatch(cmd, (uint)(_vkWidth + 15) / 16, (uint)(_vkHeight + 15) / 16, 1);
        }

        private unsafe void InitVulkanPipelines(VulkanRTManager rt)
        {
            var samplerInfo = new SamplerCreateInfo
            {
                SType = StructureType.SamplerCreateInfo,
                MagFilter = Filter.Linear,
                MinFilter = Filter.Linear,
                AddressModeU = SamplerAddressMode.ClampToEdge,
                AddressModeV = SamplerAddressMode.ClampToEdge,
                AddressModeW = SamplerAddressMode.ClampToEdge,
                MipmapMode = SamplerMipmapMode.Linear,
                MaxLod = 0.0f
            };
            rt.Context.Vk.CreateSampler(rt.Context.Device, &samplerInfo, null, out _sampler);

            // 1. Dilate Pipeline
            var dilateCode = VulkanShaderCompiler.LoadShaderBytes("cmblur_dilate.comp.spv");
            var dilateModule = rt.CreatePublicShaderModule(dilateCode);
            var dilateStage = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ComputeBit, Module = dilateModule, PName = (byte*)Silk.NET.Core.Native.SilkMarshal.StringToPtr("main") };

            var dilateBindings = new DescriptorSetLayoutBinding[]
            {
                new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 2, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit }
            };

            fixed (DescriptorSetLayoutBinding* pBindings = dilateBindings)
            {
                var layoutInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = (uint)dilateBindings.Length, PBindings = pBindings };
                rt.Context.Vk.CreateDescriptorSetLayout(rt.Context.Device, &layoutInfo, null, out _dilateDescriptorLayout);
            }

            var dilatePush = new PushConstantRange { StageFlags = ShaderStageFlags.ComputeBit, Offset = 0, Size = (uint)sizeof(DilateConstants) };
            var dLayout = _dilateDescriptorLayout;
            var dPipeLayoutInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &dLayout, PushConstantRangeCount = 1, PPushConstantRanges = &dilatePush };
            rt.Context.Vk.CreatePipelineLayout(rt.Context.Device, &dPipeLayoutInfo, null, out _dilatePipelineLayout);

            var dPipeInfo = new ComputePipelineCreateInfo { SType = StructureType.ComputePipelineCreateInfo, Stage = dilateStage, Layout = _dilatePipelineLayout };
            rt.Context.Vk.CreateComputePipelines(rt.Context.Device, default, 1, &dPipeInfo, null, out _dilatePipeline);
            rt.Context.Vk.DestroyShaderModule(rt.Context.Device, dilateModule, null);
            Silk.NET.Core.Native.SilkMarshal.Free((IntPtr)dilateStage.PName);

            _dilateDescriptorSets[0] = rt.AllocatePublicSet(_dilateDescriptorLayout);
            _dilateDescriptorSets[1] = rt.AllocatePublicSet(_dilateDescriptorLayout);

            // 2. Reconstruct Pipeline
            var reconCode = VulkanShaderCompiler.LoadShaderBytes("cmblur_reconstruct.comp.spv");
            var reconModule = rt.CreatePublicShaderModule(reconCode);
            var reconStage = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ComputeBit, Module = reconModule, PName = (byte*)Silk.NET.Core.Native.SilkMarshal.StringToPtr("main") };

            var reconBindings = new DescriptorSetLayoutBinding[]
            {
                new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 2, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 3, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                new DescriptorSetLayoutBinding { Binding = 4, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit }
            };

            fixed (DescriptorSetLayoutBinding* pBindings = reconBindings)
            {
                var layoutInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = (uint)reconBindings.Length, PBindings = pBindings };
                rt.Context.Vk.CreateDescriptorSetLayout(rt.Context.Device, &layoutInfo, null, out _reconstructDescriptorLayout);
            }

            var reconPush = new PushConstantRange { StageFlags = ShaderStageFlags.ComputeBit, Offset = 0, Size = (uint)sizeof(ReconstructConstants) };
            var rLayout = _reconstructDescriptorLayout;
            var rPipeLayoutInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &rLayout, PushConstantRangeCount = 1, PPushConstantRanges = &reconPush };
            rt.Context.Vk.CreatePipelineLayout(rt.Context.Device, &rPipeLayoutInfo, null, out _reconstructPipelineLayout);

            var rPipeInfo = new ComputePipelineCreateInfo { SType = StructureType.ComputePipelineCreateInfo, Stage = reconStage, Layout = _reconstructPipelineLayout };
            rt.Context.Vk.CreateComputePipelines(rt.Context.Device, default, 1, &rPipeInfo, null, out _reconstructPipeline);
            rt.Context.Vk.DestroyShaderModule(rt.Context.Device, reconModule, null);
            Silk.NET.Core.Native.SilkMarshal.Free((IntPtr)reconStage.PName);

            _reconstructDescriptorSets[0] = rt.AllocatePublicSet(_reconstructDescriptorLayout);
            _reconstructDescriptorSets[1] = rt.AllocatePublicSet(_reconstructDescriptorLayout);
        }

        private unsafe void UpdateVulkanDescriptors(VulkanRTManager rt, ImageView sourceView, ImageView dstView)
        {
            int fIdx = Virtual3D.Draw.GameRenderer.FrameIndex;
            var sampler = _sampler;
            // Use the pre-linearized R32Sfloat depth image (safe to sample as float)
            // NOT the raw D32Sfloat depth-stencil image which cannot be sampled as sampler2D
            var depthInfo = new DescriptorImageInfo { Sampler = sampler, ImageView = rt.RenderLinearDepthView, ImageLayout = ImageLayout.General };
            var velInfo = new DescriptorImageInfo { Sampler = sampler, ImageView = rt.RenderVelocityView, ImageLayout = ImageLayout.General };
            
            // Dilate Descriptors
            var dilateOutInfo = new DescriptorImageInfo { ImageView = _vkDilateViews[fIdx], ImageLayout = ImageLayout.General };

            var dilateWrites = stackalloc WriteDescriptorSet[3];
            dilateWrites[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _dilateDescriptorSets[fIdx], DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &velInfo };
            dilateWrites[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _dilateDescriptorSets[fIdx], DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &depthInfo };
            dilateWrites[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _dilateDescriptorSets[fIdx], DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &dilateOutInfo };
            rt.Context.Vk.UpdateDescriptorSets(rt.Context.Device, 3, dilateWrites, 0, null);

            // Reconstruct Descriptors
            var colorInfo = new DescriptorImageInfo { Sampler = sampler, ImageView = sourceView, ImageLayout = ImageLayout.General };
            var dilateGuideInfo = new DescriptorImageInfo { Sampler = sampler, ImageView = _vkDilateViews[fIdx], ImageLayout = ImageLayout.General };
            var reconOutInfo = new DescriptorImageInfo { ImageView = dstView, ImageLayout = ImageLayout.General };

            var reconWrites = stackalloc WriteDescriptorSet[5];
            reconWrites[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _reconstructDescriptorSets[fIdx], DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &colorInfo };
            reconWrites[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _reconstructDescriptorSets[fIdx], DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &depthInfo };
            reconWrites[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _reconstructDescriptorSets[fIdx], DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &velInfo };
            reconWrites[3] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _reconstructDescriptorSets[fIdx], DstBinding = 3, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &dilateGuideInfo };
            reconWrites[4] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _reconstructDescriptorSets[fIdx], DstBinding = 4, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &reconOutInfo };
            rt.Context.Vk.UpdateDescriptorSets(rt.Context.Device, 5, reconWrites, 0, null);
        }

        public override unsafe void Dispose()
        {
            base.Dispose();

            for (int i = 0; i < 2; i++)
            {
                if (_vkDilateImages[i].Handle != 0 && VulkanRTManager.Current != null)
                {
                    VulkanRTManager.Current.DestroyPublicImage(_vkDilateImages[i], _vkDilateMemories[i], _vkDilateViews[i]);
                    _vkDilateImages[i] = default; _vkDilateMemories[i] = default; _vkDilateViews[i] = default;
                }
            }

            if (_sampler.Handle != 0 && VulkanRTManager.Current != null)
            {
                VulkanRTManager.Current.Context.Vk.DestroySampler(VulkanRTManager.Current.Context.Device, _sampler, null);
                _sampler = default;
            }
        }
    }
}
