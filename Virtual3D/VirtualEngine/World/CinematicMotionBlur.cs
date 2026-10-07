using System;
using System.ComponentModel;
using System.IO;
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
        [Description("Scales perceived motion intensity (clamped 0–4; higher values stick after the camera stops).")]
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
        public CMBlurDebugMode DebugMode { get; set; } = CMBlurDebugMode.Off;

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
            if (width <= 0 || height <= 0 ||
                sourceImage.Handle == 0 || dstImage.Handle == 0 ||
                rt.RenderVelocityImage.Handle == 0 || rt.MainLinearDepthImage.Handle == 0 ||
                rt.RenderVelocityView.Handle == 0 || rt.RenderLinearDepthView.Handle == 0)
            {
                CopyThrough(rt, cmd, sourceImage, dstImage, width, height);
                return;
            }

            uint tw = (uint)(width / 2);
            uint th = (uint)(height / 2);
            if (tw == 0) tw = 1; if (th == 0) th = 1;

            int fIdx = rt.PostProcessFrameIndex & 1;
            int otherIdx = fIdx ^ 1;

            // Keep both frame slots in sync. NEVER destroy dilate images while the
            // OTHER post-process CB may still reference them.
            // Do NOT WaitForPostProcessGpuComplete(fIdx) here: DispatchPostProcessing
            // already waited+reset that fence before recording — waiting again deadlocks
            // (resize hang after RT recreate).
            bool needDilate = _vkWidth != width || _vkHeight != height
                || _vkDilateImages[0].Handle == 0 || _vkDilateImages[1].Handle == 0;
            if (needDilate)
            {
                bool hadOld = _vkDilateImages[0].Handle != 0 || _vkDilateImages[1].Handle != 0;
                if (hadOld)
                {
                    try { rt.WaitForPostProcessGpuComplete(otherIdx); }
                    catch { /* fences may not exist yet on first frames */ }
                }

                _vkWidth = width;
                _vkHeight = height;

                for (int i = 0; i < 2; i++)
                {
                    if (_vkDilateImages[i].Handle != 0)
                    {
                        rt.DestroyPublicImage(_vkDilateImages[i], _vkDilateMemories[i], _vkDilateViews[i]);
                        _vkDilateImages[i] = default;
                        _vkDilateMemories[i] = default;
                        _vkDilateViews[i] = default;
                    }

                    (_vkDilateImages[i], _vkDilateMemories[i], _) = rt.CreatePublicInternalImage(tw, th, Format.R16G16Sfloat, ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit);
                    _vkDilateViews[i] = rt.CreatePublicView(_vkDilateImages[i], Format.R16G16Sfloat);
                    if (_vkDilateImages[i].Handle == 0 || _vkDilateViews[i].Handle == 0)
                    {
                        CopyThrough(rt, cmd, sourceImage, dstImage, width, height);
                        return;
                    }
                    rt.TransitionPublicImageLayout(cmd, _vkDilateImages[i], Format.R16G16Sfloat, ImageLayout.Undefined, ImageLayout.General);
                }
            }

            // Recreate compute pipelines when SPIR-V on disk is newer (dev iteration).
            if (!EnsureVulkanPipelines(rt, otherIdx))
            {
                CopyThrough(rt, cmd, sourceImage, dstImage, width, height);
                return;
            }

            // Update Descriptors
            UpdateVulkanDescriptors(rt, sourceView, dstView);

            // Wall-clock dt between ApplyVulkan calls — GameManager.DeltaTime can disagree
            // with the editor's uncapped 300+ FPS present loop, which under-scales shutter.
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            float dt;
            if (_lastApplyTimestamp == 0)
                dt = 1f / 60f;
            else
                dt = (float)(now - _lastApplyTimestamp) / System.Diagnostics.Stopwatch.Frequency;
            _lastApplyTimestamp = now;
            if (dt < 0.00005f) dt = 0.00005f;
            if (dt > 0.1f) dt = 0.1f;
            // Normalize exposure to 60 Hz. Uncapped at high FPS so 300 FPS pans still blur.
            float fpsScale = (1.0f / 60.0f) / dt;
            fpsScale = Math.Clamp(fpsScale, 0.5f, 8.0f);

            float near = camera?.NearPlane ?? 0.1f;
            float far  = camera?.FarPlane  ?? 1000.0f;
            // Scene files / property drag could leave Strength at 90+ — that amplifies float
            // residual velocity so blur never settles when the camera stops.
            float shutter = Math.Clamp(ShutterAngle, 0f, 1f);
            float strength = Math.Clamp(Strength, 0f, 4f);
            int samples = Math.Clamp(SampleCount, 8, 64);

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
                    ReconstructDispatchX = (uint)(width + 15) / 16,
                    ReconstructDispatchY = (uint)(height + 15) / 16,

                    DilatePush = new VirtualRustIO.CMBlurDilatePushRust
                    {
                        TexelSizeX = 1.0f / tw,
                        TexelSizeY = 1.0f / th,
                        Near       = near,
                        Far        = far,
                    },
                    ReconstructPush = new VirtualRustIO.CMBlurReconstructPushRust
                    {
                        ShutterAngle = shutter,
                        Strength     = strength,
                        SampleCount  = samples,
                        Near         = near,
                        Far          = far,
                        FpsScale     = fpsScale,
                        TexelSizeX   = 1.0f / width,
                        TexelSizeY   = 1.0f / height,
                        DebugMode    = (int)DebugMode,
                    },
                };
                if (VirtualRustIO.Raster_RecordCinematicMotionBlur(&p) != 0)
                    return;
            }

            // ── C# fallback ───────────────────────────────────────────────────

            // 1. Dilate Pass
            var dilateBarriers = stackalloc ImageMemoryBarrier[3];
            dilateBarriers[0] = Barrier(rt.RenderVelocityImage, AccessFlags.ColorAttachmentWriteBit | AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit);
            dilateBarriers[1] = Barrier(rt.MainLinearDepthImage, AccessFlags.ColorAttachmentWriteBit | AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit);
            dilateBarriers[2] = Barrier(_vkDilateImages[fIdx], AccessFlags.ShaderReadBit, AccessFlags.ShaderWriteBit);
            VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 3, dilateBarriers);

            rt.Context.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _dilatePipeline);
            var dsDilate = _dilateDescriptorSets[fIdx];
            rt.Context.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _dilatePipelineLayout, 0, 1, &dsDilate, 0, null);

            var dilateConsts = new DilateConstants { uTexelSize = new Vector2(1.0f / tw, 1.0f / th), uNear = near, uFar = far };
            rt.Context.Vk.CmdPushConstants(cmd, _dilatePipelineLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(DilateConstants), &dilateConsts);
            rt.Context.Vk.CmdDispatch(cmd, (tw + 15) / 16, (th + 15) / 16, 1);

            // 2. Reconstruct Pass
            var reconBarriers = stackalloc ImageMemoryBarrier[4];
            reconBarriers[0] = Barrier(_vkDilateImages[fIdx], AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit);
            reconBarriers[1] = Barrier(sourceImage, AccessFlags.ShaderWriteBit | AccessFlags.ColorAttachmentWriteBit, AccessFlags.ShaderReadBit);
            reconBarriers[2] = Barrier(rt.MainLinearDepthImage, AccessFlags.ColorAttachmentWriteBit | AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit);
            reconBarriers[3] = Barrier(dstImage, AccessFlags.ShaderReadBit, AccessFlags.ShaderWriteBit);
            VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 4, reconBarriers);

            rt.Context.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _reconstructPipeline);
            var dsRecon = _reconstructDescriptorSets[fIdx];
            rt.Context.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _reconstructPipelineLayout, 0, 1, &dsRecon, 0, null);

            var reconConsts = new ReconstructConstants {
                uShutterAngle = shutter, uStrength = strength, uSampleCount = samples,
                uNear = near, uFar = far, uFpsScale = fpsScale,
                uTexelSize = new Vector2(1.0f / width, 1.0f / height),
                uDebugMode = (int)DebugMode
            };
            rt.Context.Vk.CmdPushConstants(cmd, _reconstructPipelineLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(ReconstructConstants), &reconConsts);
            rt.Context.Vk.CmdDispatch(cmd, (uint)(width + 15) / 16, (uint)(height + 15) / 16, 1);
        }

        private static ImageMemoryBarrier Barrier(Image image, AccessFlags src, AccessFlags dst) =>
            new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = ImageLayout.General,
                NewLayout = ImageLayout.General,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Image = image,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                SrcAccessMask = src,
                DstAccessMask = dst,
            };

        private static unsafe void CopyThrough(VulkanRTManager rt, CommandBuffer cmd, Image sourceImage, Image dstImage, int width, int height)
        {
            if (sourceImage.Handle == 0 || dstImage.Handle == 0 || width <= 0 || height <= 0)
                return;
            if (sourceImage.Handle == dstImage.Handle)
                return;

            var barriers = stackalloc ImageMemoryBarrier[2];
            barriers[0] = Barrier(sourceImage, AccessFlags.ShaderWriteBit | AccessFlags.ColorAttachmentWriteBit, AccessFlags.TransferReadBit);
            barriers[1] = Barrier(dstImage, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit, AccessFlags.TransferWriteBit);
            VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 2, barriers);

            var subresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1);
            var region = new ImageCopy
            {
                SrcSubresource = subresource,
                DstSubresource = subresource,
                Extent = new Extent3D((uint)width, (uint)height, 1)
            };
            rt.Context.Vk.CmdCopyImage(cmd, sourceImage, ImageLayout.General, dstImage, ImageLayout.General, 1, &region);

            var restore = Barrier(dstImage, AccessFlags.TransferWriteBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);
            VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 1, &restore);
        }

        private long _loadedReconstructSpvTicks;
        private long _loadedDilateSpvTicks;
        private long _lastApplyTimestamp;

        private unsafe bool EnsureVulkanPipelines(VulkanRTManager rt, int otherFrameIdx)
        {
            // Hot-reload: recompile .comp → .spv when source is newer, then rebuild pipelines.
            try
            {
                string dilateComp = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "cmblur_dilate.comp");
                string reconComp = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "cmblur_reconstruct.comp");
                string dilateSpv = dilateComp + ".spv";
                string reconSpv = reconComp + ".spv";
                if (File.Exists(dilateComp) && (!File.Exists(dilateSpv) || File.GetLastWriteTimeUtc(dilateComp) > File.GetLastWriteTimeUtc(dilateSpv)))
                    VulkanShaderCompiler.CompileShader(dilateComp, dilateSpv, out _);
                if (File.Exists(reconComp) && (!File.Exists(reconSpv) || File.GetLastWriteTimeUtc(reconComp) > File.GetLastWriteTimeUtc(reconSpv)))
                    VulkanShaderCompiler.CompileShader(reconComp, reconSpv, out _);
            }
            catch { /* keep existing pipelines */ }

            long dilateTicks = 0, reconTicks = 0;
            string? dilatePath = FindSpvPath("cmblur_dilate.comp.spv");
            string? reconPath = FindSpvPath("cmblur_reconstruct.comp.spv");
            if (dilatePath != null && File.Exists(dilatePath))
                dilateTicks = File.GetLastWriteTimeUtc(dilatePath).Ticks;
            if (reconPath != null && File.Exists(reconPath))
                reconTicks = File.GetLastWriteTimeUtc(reconPath).Ticks;

            bool needInit = _dilatePipeline.Handle == 0 || _reconstructPipeline.Handle == 0
                || dilateTicks != _loadedDilateSpvTicks || reconTicks != _loadedReconstructSpvTicks;

            if (!needInit)
                return _dilatePipeline.Handle != 0 && _reconstructPipeline.Handle != 0;

            bool hadPipelines = _dilatePipeline.Handle != 0 || _reconstructPipeline.Handle != 0;
            if (hadPipelines)
            {
                // Only the other frame's fence — current was already reset for this CB.
                try { rt.WaitForPostProcessGpuComplete(otherFrameIdx); }
                catch { }
            }

            DestroyVulkanPipelines(rt);
            try
            {
                InitVulkanPipelines(rt);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CinematicMotionBlur] Pipeline init failed: {ex.Message}");
                DestroyVulkanPipelines(rt);
                return false;
            }

            _loadedDilateSpvTicks = dilateTicks;
            _loadedReconstructSpvTicks = reconTicks;
            return _dilatePipeline.Handle != 0 && _reconstructPipeline.Handle != 0;
        }

        private static string? FindSpvPath(string fileName)
        {
            try
            {
                string dev = Path.Combine(VulkanShaderCompiler.SHADER_DIR, fileName);
                if (File.Exists(dev)) return dev;
                string local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ShadersVK", fileName);
                if (File.Exists(local)) return local;
            }
            catch { }
            return null;
        }

        private unsafe void DestroyVulkanPipelines(VulkanRTManager rt)
        {
            var vk = rt.Context.Vk;
            var device = rt.Context.Device;
            if (_dilatePipeline.Handle != 0) { vk.DestroyPipeline(device, _dilatePipeline, null); _dilatePipeline = default; }
            if (_reconstructPipeline.Handle != 0) { vk.DestroyPipeline(device, _reconstructPipeline, null); _reconstructPipeline = default; }
            if (_dilatePipelineLayout.Handle != 0) { vk.DestroyPipelineLayout(device, _dilatePipelineLayout, null); _dilatePipelineLayout = default; }
            if (_reconstructPipelineLayout.Handle != 0) { vk.DestroyPipelineLayout(device, _reconstructPipelineLayout, null); _reconstructPipelineLayout = default; }
            if (_dilateDescriptorLayout.Handle != 0) { vk.DestroyDescriptorSetLayout(device, _dilateDescriptorLayout, null); _dilateDescriptorLayout = default; }
            if (_reconstructDescriptorLayout.Handle != 0) { vk.DestroyDescriptorSetLayout(device, _reconstructDescriptorLayout, null); _reconstructDescriptorLayout = default; }
            if (_sampler.Handle != 0) { vk.DestroySampler(device, _sampler, null); _sampler = default; }
            _dilateDescriptorSets[0] = default;
            _dilateDescriptorSets[1] = default;
            _reconstructDescriptorSets[0] = default;
            _reconstructDescriptorSets[1] = default;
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
            int fIdx = rt.PostProcessFrameIndex & 1;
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
                DestroyVulkanPipelines(VulkanRTManager.Current);
            }
        }
    }
}
