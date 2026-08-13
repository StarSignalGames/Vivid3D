using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Virtual3D.Vulkan;
using Virtual3D.World;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Camera-attached depth of field (scatter-as-gather bokeh).
    /// Runs in the post-process chain; GPU recording is delegated to GameRendererRust when available.
    /// </summary>
    public sealed unsafe class CameraDepthOfFieldPass : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct DoFPushConstants
        {
            public Vector2 InvFullRes;
            public Vector2 InvHalfRes;
            public float FocusDistance;
            public float FocusRange;
            public float MaxBlurSize;
            public float Intensity;
            public float Near;
            public float Far;
            public int SampleCount;
            public int Pad;
        }

        private Pipeline _prefilterPipeline;
        private Pipeline _blurPipeline;
        private Pipeline _compositePipeline;
        private PipelineLayout _prefilterLayout;
        private PipelineLayout _blurLayout;
        private PipelineLayout _compositeLayout;
        private DescriptorSetLayout _prefilterDescriptorLayout;
        private DescriptorSetLayout _blurDescriptorLayout;
        private DescriptorSetLayout _compositeDescriptorLayout;
        private DescriptorSet[] _prefilterSets = new DescriptorSet[2];
        private DescriptorSet[] _blurSets = new DescriptorSet[2];
        private DescriptorSet[] _compositeSets = new DescriptorSet[2];
        private Sampler _sampler;
        private bool _pipelinesReady;

        private Image[] _halfColorImages = new Image[2];
        private DeviceMemory[] _halfColorMemories = new DeviceMemory[2];
        private ImageView[] _halfColorViews = new ImageView[2];
        private Image[] _blurColorImages = new Image[2];
        private DeviceMemory[] _blurColorMemories = new DeviceMemory[2];
        private ImageView[] _blurColorViews = new ImageView[2];
        private int _width;
        private int _height;

        public void Apply(
            VulkanRTManager rt,
            CommandBuffer cmd,
            Image sourceImage,
            ImageView sourceView,
            Image dstImage,
            ImageView dstView,
            CameraComponent camera,
            int frameIdx)
        {
            if (!camera.EnableDepthOfField || camera.DoFIntensity <= 0.001f)
                return;

            int width = rt.RenderWidth;
            int height = rt.RenderHeight;
            if (width <= 0 || height <= 0 || sourceImage.Handle == 0 || dstImage.Handle == 0)
                return;

            EnsureTargets(rt, width, height, frameIdx);
            if (!_pipelinesReady)
                InitPipelines(rt);

            UpdateDescriptors(rt, sourceView, dstView, frameIdx);

            uint halfW = Math.Max(1, (uint)(width / 2));
            uint halfH = Math.Max(1, (uint)(height / 2));

            var push = new DoFPushConstants
            {
                InvFullRes = new Vector2(1.0f / width, 1.0f / height),
                InvHalfRes = new Vector2(1.0f / halfW, 1.0f / halfH),
                FocusDistance = Math.Max(0.01f, camera.FocusDistance),
                FocusRange = Math.Max(0.01f, camera.FocusRange),
                MaxBlurSize = Math.Max(0.5f, camera.MaxBlurSize),
                Intensity = Math.Clamp(camera.DoFIntensity, 0.0f, 1.0f),
                Near = camera.NearPlane,
                Far = camera.FarPlane,
                SampleCount = Math.Clamp(camera.DoFSampleCount, 4, 64),
            };

            if (VirtualRustIO.IsAvailable && GameRendererRust.Current != null)
            {
                var p = new VirtualRustIO.CameraDofPassParams
                {
                    Cmd = (ulong)cmd.Handle,
                    PrefilterPipeline = (ulong)_prefilterPipeline.Handle,
                    PrefilterPipelineLayout = (ulong)_prefilterLayout.Handle,
                    PrefilterDs = (ulong)_prefilterSets[frameIdx].Handle,
                    BlurPipeline = (ulong)_blurPipeline.Handle,
                    BlurPipelineLayout = (ulong)_blurLayout.Handle,
                    BlurDs = (ulong)_blurSets[frameIdx].Handle,
                    CompositePipeline = (ulong)_compositePipeline.Handle,
                    CompositePipelineLayout = (ulong)_compositeLayout.Handle,
                    CompositeDs = (ulong)_compositeSets[frameIdx].Handle,
                    SourceImage = (ulong)sourceImage.Handle,
                    LinearDepthImage = (ulong)rt.MainLinearDepthImage.Handle,
                    HalfColorImage = (ulong)_halfColorImages[frameIdx].Handle,
                    BlurColorImage = (ulong)_blurColorImages[frameIdx].Handle,
                    DstImage = (ulong)dstImage.Handle,
                    PrefilterDx = (halfW + 7) / 8,
                    PrefilterDy = (halfH + 7) / 8,
                    BlurDx = (halfW + 7) / 8,
                    BlurDy = (halfH + 7) / 8,
                    CompositeDx = (uint)(width + 7) / 8,
                    CompositeDy = (uint)(height + 7) / 8,
                    Push = new VirtualRustIO.CameraDofPushRust
                    {
                        InvFullResX = push.InvFullRes.X,
                        InvFullResY = push.InvFullRes.Y,
                        InvHalfResX = push.InvHalfRes.X,
                        InvHalfResY = push.InvHalfRes.Y,
                        FocusDistance = push.FocusDistance,
                        FocusRange = push.FocusRange,
                        MaxBlurSize = push.MaxBlurSize,
                        Intensity = push.Intensity,
                        Near = push.Near,
                        Far = push.Far,
                        SampleCount = push.SampleCount,
                    },
                };
                VirtualRustIO.Raster_RecordCameraDof(&p);
                return;
            }

            RecordCsFallback(rt, cmd, sourceImage, dstImage, frameIdx, push, halfW, halfH, width, height);
        }

        private void RecordCsFallback(
            VulkanRTManager rt,
            CommandBuffer cmd,
            Image sourceImage,
            Image dstImage,
            int frameIdx,
            DoFPushConstants push,
            uint halfW,
            uint halfH,
            int width,
            int height)
        {
            var vk = rt.Context.Vk;
            var barriers = stackalloc ImageMemoryBarrier[3];
            barriers[0] = Barrier(sourceImage, AccessFlags.ColorAttachmentWriteBit | AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit);
            barriers[1] = Barrier(rt.MainLinearDepthImage, AccessFlags.ColorAttachmentWriteBit | AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit);
            barriers[2] = Barrier(_halfColorImages[frameIdx], 0, AccessFlags.ShaderWriteBit);
            VulkanSync.SubmitBarriers(vk, cmd, 0, 0, null, 0, null, 3, barriers);

            vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _prefilterPipeline);
            var preDs = _prefilterSets[frameIdx];
            vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _prefilterLayout, 0, 1, &preDs, 0, null);
            vk.CmdPushConstants(cmd, _prefilterLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(DoFPushConstants), &push);
            vk.CmdDispatch(cmd, (halfW + 7) / 8, (halfH + 7) / 8, 1);

            barriers[0] = Barrier(_halfColorImages[frameIdx], AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit);
            barriers[1] = Barrier(_blurColorImages[frameIdx], 0, AccessFlags.ShaderWriteBit);
            VulkanSync.SubmitBarriers(vk, cmd, 0, 0, null, 0, null, 2, barriers);

            vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _blurPipeline);
            var blurDs = _blurSets[frameIdx];
            vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _blurLayout, 0, 1, &blurDs, 0, null);
            vk.CmdPushConstants(cmd, _blurLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(DoFPushConstants), &push);
            vk.CmdDispatch(cmd, (halfW + 7) / 8, (halfH + 7) / 8, 1);

            barriers[0] = Barrier(sourceImage, AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit);
            barriers[1] = Barrier(rt.MainLinearDepthImage, AccessFlags.ColorAttachmentWriteBit | AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit);
            barriers[2] = Barrier(_blurColorImages[frameIdx], AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit);
            var dstBarrier = Barrier(dstImage, AccessFlags.ShaderReadBit, AccessFlags.ShaderWriteBit);
            var compBarriers = stackalloc ImageMemoryBarrier[4] { barriers[0], barriers[1], barriers[2], dstBarrier };
            VulkanSync.SubmitBarriers(vk, cmd, 0, 0, null, 0, null, 4, compBarriers);

            vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _compositePipeline);
            var compDs = _compositeSets[frameIdx];
            vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _compositeLayout, 0, 1, &compDs, 0, null);
            vk.CmdPushConstants(cmd, _compositeLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(DoFPushConstants), &push);
            vk.CmdDispatch(cmd, (uint)(width + 7) / 8, (uint)(height + 7) / 8, 1);
        }

        private static ImageMemoryBarrier Barrier(Image image, AccessFlags src, AccessFlags dst) =>
            new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = ImageLayout.General,
                NewLayout = ImageLayout.General,
                Image = image,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                SrcAccessMask = src,
                DstAccessMask = dst,
            };

        private void EnsureTargets(VulkanRTManager rt, int width, int height, int frameIdx)
        {
            if (_width == width && _height == height && _halfColorImages[frameIdx].Handle != 0)
                return;

            _width = width;
            _height = height;
            for (int i = 0; i < 2; i++)
            {
                DestroyImage(rt, ref _halfColorImages[i], ref _halfColorMemories[i], ref _halfColorViews[i]);
                DestroyImage(rt, ref _blurColorImages[i], ref _blurColorMemories[i], ref _blurColorViews[i]);

                uint hw = Math.Max(1, (uint)(width / 2));
                uint hh = Math.Max(1, (uint)(height / 2));
                (_halfColorImages[i], _halfColorMemories[i], _) = rt.CreatePublicInternalImage(hw, hh, Format.R16G16B16A16Sfloat, ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit);
                _halfColorViews[i] = rt.CreatePublicView(_halfColorImages[i], Format.R16G16B16A16Sfloat);
                (_blurColorImages[i], _blurColorMemories[i], _) = rt.CreatePublicInternalImage(hw, hh, Format.R16G16B16A16Sfloat, ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit);
                _blurColorViews[i] = rt.CreatePublicView(_blurColorImages[i], Format.R16G16B16A16Sfloat);

                rt.ExecuteOneTimeCommands(cmd =>
                {
                    rt.TransitionPublicImageLayout(cmd, _halfColorImages[i], Format.R16G16B16A16Sfloat, ImageLayout.Undefined, ImageLayout.General);
                    rt.TransitionPublicImageLayout(cmd, _blurColorImages[i], Format.R16G16B16A16Sfloat, ImageLayout.Undefined, ImageLayout.General);
                });
            }
        }

        private void UpdateDescriptors(VulkanRTManager rt, ImageView sourceView, ImageView dstView, int frameIdx)
        {
            var vk = rt.Context.Vk;
            var device = rt.Context.Device;

            var depthInfo = new DescriptorImageInfo { Sampler = _sampler, ImageView = rt.MainLinearDepthView, ImageLayout = ImageLayout.General };
            var sourceInfo = new DescriptorImageInfo { ImageView = sourceView, ImageLayout = ImageLayout.General };
            var halfInfo = new DescriptorImageInfo { ImageView = _halfColorViews[frameIdx], ImageLayout = ImageLayout.General };
            var blurInfo = new DescriptorImageInfo { Sampler = _sampler, ImageView = _blurColorViews[frameIdx], ImageLayout = ImageLayout.General };
            var dstInfo = new DescriptorImageInfo { ImageView = dstView, ImageLayout = ImageLayout.General };

            var preWrites = stackalloc WriteDescriptorSet[3];
            preWrites[0] = WriteImage(_prefilterSets[frameIdx], 0, DescriptorType.StorageImage, &sourceInfo);
            preWrites[1] = WriteImage(_prefilterSets[frameIdx], 1, DescriptorType.CombinedImageSampler, &depthInfo);
            preWrites[2] = WriteImage(_prefilterSets[frameIdx], 2, DescriptorType.StorageImage, &halfInfo);
            vk.UpdateDescriptorSets(device, 3, preWrites, 0, null);

            var blurWrites = stackalloc WriteDescriptorSet[2];
            blurWrites[0] = WriteImage(_blurSets[frameIdx], 0, DescriptorType.StorageImage, &halfInfo);
            var blurOut = new DescriptorImageInfo { ImageView = _blurColorViews[frameIdx], ImageLayout = ImageLayout.General };
            blurWrites[1] = WriteImage(_blurSets[frameIdx], 1, DescriptorType.StorageImage, &blurOut);
            vk.UpdateDescriptorSets(device, 2, blurWrites, 0, null);

            var compWrites = stackalloc WriteDescriptorSet[4];
            compWrites[0] = WriteImage(_compositeSets[frameIdx], 0, DescriptorType.StorageImage, &sourceInfo);
            compWrites[1] = WriteImage(_compositeSets[frameIdx], 1, DescriptorType.CombinedImageSampler, &depthInfo);
            compWrites[2] = WriteImage(_compositeSets[frameIdx], 2, DescriptorType.CombinedImageSampler, &blurInfo);
            compWrites[3] = WriteImage(_compositeSets[frameIdx], 3, DescriptorType.StorageImage, &dstInfo);
            vk.UpdateDescriptorSets(device, 4, compWrites, 0, null);
        }

        private static WriteDescriptorSet WriteImage(DescriptorSet set, uint binding, DescriptorType type, DescriptorImageInfo* info) =>
            new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = set,
                DstBinding = binding,
                DescriptorCount = 1,
                DescriptorType = type,
                PImageInfo = info,
            };

        private void InitPipelines(VulkanRTManager rt)
        {
            if (_pipelinesReady) return;
            _pipelinesReady = true;

            var vk = rt.Context.Vk;
            var device = rt.Context.Device;

            var samplerInfo = new SamplerCreateInfo
            {
                SType = StructureType.SamplerCreateInfo,
                MagFilter = Filter.Linear,
                MinFilter = Filter.Linear,
                AddressModeU = SamplerAddressMode.ClampToEdge,
                AddressModeV = SamplerAddressMode.ClampToEdge,
                AddressModeW = SamplerAddressMode.ClampToEdge,
            };
            vk.CreateSampler(device, &samplerInfo, null, out _sampler);

            CreateComputePipeline(rt, "camera_dof_prefilter.comp.spv", out _prefilterPipeline, out _prefilterLayout, out _prefilterDescriptorLayout,
                new DescriptorSetLayoutBinding[]
                {
                    new() { Binding = 0, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                    new() { Binding = 1, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                    new() { Binding = 2, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                });

            CreateComputePipeline(rt, "camera_dof_blur.comp.spv", out _blurPipeline, out _blurLayout, out _blurDescriptorLayout,
                new DescriptorSetLayoutBinding[]
                {
                    new() { Binding = 0, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                    new() { Binding = 1, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                });

            CreateComputePipeline(rt, "camera_dof_composite.comp.spv", out _compositePipeline, out _compositeLayout, out _compositeDescriptorLayout,
                new DescriptorSetLayoutBinding[]
                {
                    new() { Binding = 0, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                    new() { Binding = 1, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                    new() { Binding = 2, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                    new() { Binding = 3, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                });

            _prefilterSets[0] = rt.AllocatePublicSet(_prefilterDescriptorLayout);
            _prefilterSets[1] = rt.AllocatePublicSet(_prefilterDescriptorLayout);
            _blurSets[0] = rt.AllocatePublicSet(_blurDescriptorLayout);
            _blurSets[1] = rt.AllocatePublicSet(_blurDescriptorLayout);
            _compositeSets[0] = rt.AllocatePublicSet(_compositeDescriptorLayout);
            _compositeSets[1] = rt.AllocatePublicSet(_compositeDescriptorLayout);
        }

        private void CreateComputePipeline(
            VulkanRTManager rt,
            string spvName,
            out Pipeline pipeline,
            out PipelineLayout pipelineLayout,
            out DescriptorSetLayout descriptorLayout,
            DescriptorSetLayoutBinding[] bindings)
        {
            var vk = rt.Context.Vk;
            var device = rt.Context.Device;

            fixed (DescriptorSetLayoutBinding* pBindings = bindings)
            {
                var layoutInfo = new DescriptorSetLayoutCreateInfo
                {
                    SType = StructureType.DescriptorSetLayoutCreateInfo,
                    BindingCount = (uint)bindings.Length,
                    PBindings = pBindings,
                };
                vk.CreateDescriptorSetLayout(device, &layoutInfo, null, out descriptorLayout);
            }

            var pushRange = new PushConstantRange
            {
                StageFlags = ShaderStageFlags.ComputeBit,
                Offset = 0,
                Size = (uint)sizeof(DoFPushConstants),
            };
            var setLayout = descriptorLayout;
            var pipeLayoutInfo = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 1,
                PSetLayouts = &setLayout,
                PushConstantRangeCount = 1,
                PPushConstantRanges = &pushRange,
            };
            vk.CreatePipelineLayout(device, &pipeLayoutInfo, null, out pipelineLayout);

            CompileDoFShaderIfNeeded(spvName, rt);
            byte[] code = VulkanShaderCompiler.LoadShaderBytes(spvName);
            var module = rt.CreatePublicShaderModule(code);
            var entry = Silk.NET.Core.Native.SilkMarshal.StringToPtr("main");
            var stage = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = ShaderStageFlags.ComputeBit,
                Module = module,
                PName = (byte*)entry,
            };
            var pipeInfo = new ComputePipelineCreateInfo
            {
                SType = StructureType.ComputePipelineCreateInfo,
                Stage = stage,
                Layout = pipelineLayout,
            };
            vk.CreateComputePipelines(device, default, 1, &pipeInfo, null, out pipeline);
            vk.DestroyShaderModule(device, module, null);
            Silk.NET.Core.Native.SilkMarshal.Free(entry);
        }

        private static string CompileDoFShaderIfNeeded(string spvName, VulkanRTManager rt)
        {
            string spvPath = rt.ResolvePublicShaderPath(spvName);
            string srcPath = spvPath.Replace(".comp.spv", ".comp");
            if (File.Exists(srcPath) && (!File.Exists(spvPath) || File.GetLastWriteTime(srcPath) > File.GetLastWriteTime(spvPath)))
                VulkanShaderCompiler.CompileShader(srcPath, spvPath, out _);
            return spvPath;
        }

        private static void DestroyImage(VulkanRTManager rt, ref Image image, ref DeviceMemory memory, ref ImageView view)
        {
            if (image.Handle == 0) return;
            rt.DestroyPublicImage(image, memory, view);
            image = default;
            memory = default;
            view = default;
        }

        public void Dispose()
        {
            var rt = VulkanRTManager.Current;
            if (rt == null) return;

            for (int i = 0; i < 2; i++)
            {
                DestroyImage(rt, ref _halfColorImages[i], ref _halfColorMemories[i], ref _halfColorViews[i]);
                DestroyImage(rt, ref _blurColorImages[i], ref _blurColorMemories[i], ref _blurColorViews[i]);
            }

            var vk = rt.Context.Vk;
            var device = rt.Context.Device;
            if (_prefilterPipeline.Handle != 0) vk.DestroyPipeline(device, _prefilterPipeline, null);
            if (_blurPipeline.Handle != 0) vk.DestroyPipeline(device, _blurPipeline, null);
            if (_compositePipeline.Handle != 0) vk.DestroyPipeline(device, _compositePipeline, null);
            if (_prefilterLayout.Handle != 0) vk.DestroyPipelineLayout(device, _prefilterLayout, null);
            if (_blurLayout.Handle != 0) vk.DestroyPipelineLayout(device, _blurLayout, null);
            if (_compositeLayout.Handle != 0) vk.DestroyPipelineLayout(device, _compositeLayout, null);
            if (_prefilterDescriptorLayout.Handle != 0) vk.DestroyDescriptorSetLayout(device, _prefilterDescriptorLayout, null);
            if (_blurDescriptorLayout.Handle != 0) vk.DestroyDescriptorSetLayout(device, _blurDescriptorLayout, null);
            if (_compositeDescriptorLayout.Handle != 0) vk.DestroyDescriptorSetLayout(device, _compositeDescriptorLayout, null);
            if (_sampler.Handle != 0) vk.DestroySampler(device, _sampler, null);
            _pipelinesReady = false;
        }
    }
}
