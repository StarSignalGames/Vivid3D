using System;
using System.IO;
using System.Collections.Generic;
using Virtual3D.Core;
using System.Threading.Tasks;
using Silk.NET.Vulkan;
using Silk.NET.Core.Native;
using OpenTK.Mathematics;
using Virtual3D.Vulkan;

namespace Virtual3D.Draw
{
    public enum IBLState
    {
        None,
        CheckingCache,   
        GeneratingEqui,  
        GeneratingIrr,   
        GeneratingPref,  
        GeneratingLUT,   
        Finished
    }

    public class IBLTask
    {
        public string SourcePath { get; set; } = "";
        public IBLState State { get; set; } = IBLState.None;
        
        public VulkanTexture? EnvMap { get; set; }
        public VulkanTexture? IrradianceMap { get; set; }
        public VulkanTexture? PrefilterMap { get; set; }
        public VulkanTexture? BrdfLUT { get; set; }

        /// <summary>DX12 / HAL environment cubemap (mip chain).</summary>
        public Virtual3D.Graphics.Texture? EnvMapHal { get; set; }
        public Virtual3D.Graphics.Texture? IrradianceMapHal { get; set; }
        public Virtual3D.Graphics.Texture? PrefilterMapHal { get; set; }
        public Virtual3D.Graphics.Texture? BrdfLUTHal { get; set; }

        internal float[][]? EnvData;
        internal float[][]? IrrData;
        internal float[][]? PrefData;
        internal float[]? LutData;
        internal int EnvRes, IrrRes, PrefRes, LutRes;
        internal bool LoadFailed = false;
        /// <summary>True when HDR source load / bake failed and the task will not finish.</summary>
        public bool HasFailed => LoadFailed;
        internal bool IsFromCache = false;

        public void Dispose()
        {
            EnvMap?.Dispose();
            IrradianceMap?.Dispose();
            PrefilterMap?.Dispose();
            BrdfLUT?.Dispose();
            EnvMapHal?.Dispose();
            IrradianceMapHal?.Dispose();
            PrefilterMapHal?.Dispose();
            BrdfLUTHal?.Dispose();
        }
    }

    public static unsafe class IBLProcessor
    {
        private static VulkanRTContext _ctx;
        /// <summary>Serializes descriptor-pool alloc + one-time compute (SceneView HDR vs PBR sky rebake).</summary>
        private static readonly object GpuLock = new object();
        
        private static Pipeline _equiToCubePipeline;
        private static PipelineLayout _equiToCubeLayout;
        private static Pipeline _irradiancePipeline;
        private static PipelineLayout _irradianceLayout;
        private static Pipeline _prefilterPipeline;
        private static PipelineLayout _prefilterLayout;
        private static Pipeline _brdfLutPipeline;
        private static PipelineLayout _brdfLutLayout;
        private static DescriptorSetLayout _brdfDescriptorLayout;

        private static DescriptorSetLayout _computeDescriptorLayout;
        private static DescriptorPool _descriptorPool;
        private static int _descriptorSetsAllocated;

        public static void Init(VulkanRTContext ctx)
        {
            if (_ctx != null) return;
            _ctx = ctx;
            InitPipelines();
        }

        private static void InitPipelines()
        {
            // Descriptor Set Layout for Compute (Binding 0: Sampler, Binding 1: Storage Image)
            var bindings = stackalloc DescriptorSetLayoutBinding[2];
            bindings[0] = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            bindings[1] = new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            
            var layoutInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 2, PBindings = bindings };
            _ctx.Vk.CreateDescriptorSetLayout(_ctx.Device, &layoutInfo, null, out _computeDescriptorLayout);

            // Pool must cover one full bake (irradiance + ~8 prefilter mips + BRDF) many times;
            // sets are never freed individually — we reset the pool between bakes.
            const uint maxSets = 256;
            var poolSizes = stackalloc DescriptorPoolSize[2];
            poolSizes[0] = new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, DescriptorCount = maxSets };
            poolSizes[1] = new DescriptorPoolSize { Type = DescriptorType.StorageImage, DescriptorCount = maxSets };
            var poolInfo = new DescriptorPoolCreateInfo
            {
                SType = StructureType.DescriptorPoolCreateInfo,
                MaxSets = maxSets,
                PoolSizeCount = 2,
                PPoolSizes = poolSizes
            };
            _ctx.Vk.CreateDescriptorPool(_ctx.Device, &poolInfo, null, out _descriptorPool);
            _descriptorSetsAllocated = 0;

            // Pipelines
            _equiToCubeLayout = CreatePipelineLayout(_computeDescriptorLayout, 0);
            _equiToCubePipeline = CreateComputePipeline("equi_to_cube.comp.spv", _equiToCubeLayout);

            _irradianceLayout = CreatePipelineLayout(_computeDescriptorLayout, 0);
            _irradiancePipeline = CreateComputePipeline("irradiance.comp.spv", _irradianceLayout);

            _prefilterLayout = CreatePipelineLayout(_computeDescriptorLayout, sizeof(float));
            _prefilterPipeline = CreateComputePipeline("prefilter.comp.spv", _prefilterLayout);

            // BRDF LUT layout (Only one binding needed: Storage Image)
            var lutBindings = stackalloc DescriptorSetLayoutBinding[1];
            lutBindings[0] = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            var lutLayoutInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 1, PBindings = lutBindings };
            _ctx.Vk.CreateDescriptorSetLayout(_ctx.Device, &lutLayoutInfo, null, out _brdfDescriptorLayout);
            
            _brdfLutLayout = CreatePipelineLayout(_brdfDescriptorLayout, 0);
            _brdfLutPipeline = CreateComputePipeline("brdf_lut.comp.spv", _brdfLutLayout);
        }

        private static PipelineLayout CreatePipelineLayout(DescriptorSetLayout dsl, uint pushSize)
        {
            var pushRange = new PushConstantRange { StageFlags = ShaderStageFlags.ComputeBit, Offset = 0, Size = pushSize };
            var layoutInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &dsl, PushConstantRangeCount = pushSize > 0 ? 1u : 0u, PPushConstantRanges = pushSize > 0 ? &pushRange : null };
            _ctx.Vk.CreatePipelineLayout(_ctx.Device, &layoutInfo, null, out var layout);
            return layout;
        }

        private static Pipeline CreateComputePipeline(string shaderName, PipelineLayout layout)
        {
            byte[] code = VulkanShaderCompiler.LoadShaderBytes(shaderName);
            var shaderModule = CreateShaderModule(code);
            var stageInfo = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ComputeBit, Module = shaderModule, PName = (byte*)SilkMarshal.StringToPtr("main") };
            var pipelineInfo = new ComputePipelineCreateInfo { SType = StructureType.ComputePipelineCreateInfo, Stage = stageInfo, Layout = layout };
            _ctx.Vk.CreateComputePipelines(_ctx.Device, default, 1, &pipelineInfo, null, out var pipeline);
            _ctx.Vk.DestroyShaderModule(_ctx.Device, shaderModule, null);
            SilkMarshal.Free((IntPtr)stageInfo.PName);
            return pipeline;
        }

        private static ShaderModule CreateShaderModule(byte[] code)
        {
            fixed (byte* pCode = code)
            {
                var createInfo = new ShaderModuleCreateInfo { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)code.Length, PCode = (uint*)pCode };
                _ctx.Vk.CreateShaderModule(_ctx.Device, &createInfo, null, out var module);
                return module;
            }
        }

        public static IBLTask CreateTask(string sourcePath)
        {
            var task = new IBLTask { SourcePath = sourcePath, State = IBLState.GeneratingEqui };

            Task.Run(() =>
            {
                try
                {
                    // Cache disabled by user request
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[IBLProcessor] Background Cache Load Error: {ex.Message}");
                }
            });

            return task;
        }

        public static bool Update(IBLTask task)
        {
            if (task.State == IBLState.Finished) return true;

            // GPU descriptor work must not race with PBR sky rebakes on the render thread.
            lock (GpuLock)
            {
                switch (task.State)
                {
                    case IBLState.CheckingCache:
                        if (task.IsFromCache)
                        {
                            task.EnvMap = UploadToGPU(task.EnvRes, task.EnvData!, true);
                            task.IrradianceMap = UploadToGPU(task.IrrRes, task.IrrData!, false);
                            task.PrefilterMap = UploadToGPU(task.PrefRes, task.PrefData!, true);
                            task.BrdfLUT = UploadLUTToGPU(task.LutRes, task.LutData!);
                            task.State = IBLState.Finished;
                            Console.WriteLine("[IBLProcessor] Loaded from Cache.");
                            return true;
                        }
                        else if (task.LoadFailed) return false;
                        else
                        {
                            task.State = IBLState.GeneratingEqui;
                        }
                        break;

                    case IBLState.GeneratingEqui:
                        Console.WriteLine("[IBLProcessor] Generating Cubemap...");
                        ResetDescriptorPool();
                        GenerateEquiToCube(task);
                        if (task.LoadFailed)
                        {
                            task.State = IBLState.Finished;
                            Console.WriteLine($"[IBLProcessor] HDR environment load failed: {task.SourcePath}");
                            return false;
                        }
                        task.State = IBLState.GeneratingIrr;
                        break;

                    case IBLState.GeneratingIrr:
                        Console.WriteLine("[IBLProcessor] Generating Irradiance...");
                        ResetDescriptorPool();
                        GenerateIrradiance(task);
                        task.State = IBLState.GeneratingPref;
                        break;

                    case IBLState.GeneratingPref:
                        Console.WriteLine("[IBLProcessor] Generating Prefilter...");
                        ResetDescriptorPool();
                        GeneratePrefilter(task);
                        task.State = IBLState.GeneratingLUT;
                        break;

                    case IBLState.GeneratingLUT:
                        Console.WriteLine("[IBLProcessor] Generating BRDF LUT...");
                        ResetDescriptorPool();
                        GenerateBRDFLUT(task);
                        task.State = IBLState.Finished;
                        return true;
                }
            }

            return false;
        }

        /// <summary>Build mip chain on an existing cube already written to GENERAL at mip 0.</summary>
        public static void GenerateCubeMipmapsPublic(VulkanTexture cube)
        {
            if (_ctx == null || cube == null) return;
            lock (GpuLock)
            {
                uint res = cube.Width;
                uint mips = cube.MipLevels;
                ExecuteOneTimeCommands(cmd =>
                {
                    GenerateCubeMipmaps(cmd, cube.Handle, cube.Format, res, mips);
                });
            }
        }

        /// <summary>
        /// Given task.EnvMap (shader-read, with mips), generate irradiance + prefilter (+ BRDF LUT if missing).
        /// </summary>
        public static void BakeFilteredMapsFromEnv(IBLTask task, bool ensureBrdfLut = true, bool bakeIrradiance = true)
        {
            if (_ctx == null || task.EnvMap == null)
                throw new InvalidOperationException("IBLProcessor not ready or EnvMap missing.");

            lock (GpuLock)
            {
                // Each DispatchCompute allocates a set; without reset the 64/256 pool exhausts
                // after a handful of PBR sky time-of-day rebakes → VK_NULL_HANDLE dstSet crash.
                ResetDescriptorPool();

                task.IrradianceMap?.Dispose();
                task.IrradianceMap = null;
                task.PrefilterMap?.Dispose();
                task.PrefilterMap = null;

                // PBR sky uses per-frame SH L2 for diffuse; skip the slow cube irradiance pass.
                if (bakeIrradiance)
                    GenerateIrradiance(task);
                GeneratePrefilter(task);
                if (ensureBrdfLut && task.BrdfLUT == null && GameRenderer.BrdfLUT?.VulkanTexture == null)
                {
                    GenerateBRDFLUT(task);
                }
                else if (ensureBrdfLut && task.BrdfLUT == null && GameRenderer.BrdfLUT?.VulkanTexture != null)
                {
                    task.BrdfLUT = null;
                }
                task.State = IBLState.Finished;
            }
        }

        private static void ResetDescriptorPool()
        {
            if (_ctx == null || _descriptorPool.Handle == 0) return;
            _ctx.Vk.ResetDescriptorPool(_ctx.Device, _descriptorPool, 0);
            _descriptorSetsAllocated = 0;
        }

        private static void GenerateEquiToCube(IBLTask task)
        {
            // Load source HDR using Tex2D (which we know works)
            var hdr = new Tex2D(task.SourcePath);
            const int maxWaitMs = 120_000;
            int waited = 0;
            while (hdr.IsLoading)
            {
                if (waited >= maxWaitMs)
                {
                    Console.WriteLine($"[IBLProcessor] HDR load timed out: {task.SourcePath}");
                    task.LoadFailed = true;
                    try { hdr.Dispose(); } catch { }
                    return;
                }
                System.Threading.Thread.Sleep(1);
                waited++;
            }
            if (hdr.Width <= 0 || hdr.Height <= 0)
            {
                Console.WriteLine($"[IBLProcessor] HDR decode empty: {task.SourcePath}");
                task.LoadFailed = true;
                try { hdr.Dispose(); } catch { }
                return;
            }
            hdr.PrepareVulkanTexture();
            
            if (hdr.VulkanTexture == null) { task.LoadFailed = true; return; }

            // Match material TextureQuality so Low/Mid do not pay for a 1024³ HDR cube (~64 MB).
            int res = EngineSettings.Current.TextureQuality switch
            {
                TextureQuality.Low => 256,
                TextureQuality.Mid => 512,
                TextureQuality.High => 512,
                _ => 1024
            };
            uint mips = (uint)Math.Floor(Math.Log2(res)) + 1;
            task.EnvMap = CreateVulkanImage(
                (uint)res, (uint)res, mips, 6, Format.R16G16B16A16Sfloat,
                ImageUsageFlags.SampledBit | ImageUsageFlags.StorageBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit,
                true);
            
            // Transition to General for storage
            ExecuteOneTimeCommands(cmd => {
                // Only mip 0 is written by equirect conversion; higher mips are generated below.
                TransitionImageLayout(cmd, task.EnvMap.Handle, task.EnvMap.Format, ImageLayout.Undefined, ImageLayout.General, 1, 6);
            });

            DispatchCompute(_equiToCubePipeline, _equiToCubeLayout, hdr.VulkanTexture, task.EnvMap, (uint)res / 16, (uint)res / 16, 6);
            
            // Build a filtered source mip chain before GGX prefiltering. Sampling a sharp
            // HDR sun at every roughness level produces the visible white Monte-Carlo dots.
            ExecuteOneTimeCommands(cmd => {
                GenerateCubeMipmaps(cmd, task.EnvMap.Handle, task.EnvMap.Format, (uint)res, mips);
            });
            
            hdr.Dispose();
        }

        /// <summary>
        /// Generates all six cubemap faces together. The equirect compute pass writes mip 0
        /// in GENERAL; each subsequent mip is linearly filtered from the prior one.
        /// </summary>
        private static void GenerateCubeMipmaps(CommandBuffer cmd, Image image, Format format, uint resolution, uint mipLevels)
        {
            var baseToSource = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = ImageLayout.General,
                NewLayout = ImageLayout.TransferSrcOptimal,
                Image = image,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 6),
                SrcAccessMask = AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.TransferReadBit
            };
            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &baseToSource);

            if (mipLevels > 1)
            {
                var initializeMips = new ImageMemoryBarrier
                {
                    SType = StructureType.ImageMemoryBarrier,
                    OldLayout = ImageLayout.Undefined,
                    NewLayout = ImageLayout.TransferDstOptimal,
                    Image = image,
                    SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 1, mipLevels - 1, 0, 6),
                    DstAccessMask = AccessFlags.TransferWriteBit
                };
                VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &initializeMips);
            }

            uint size = resolution;
            for (uint mip = 1; mip < mipLevels; mip++)
            {
                uint nextSize = Math.Max(1u, size >> 1);
                var blit = new ImageBlit
                {
                    SrcOffsets = new ImageBlit.SrcOffsetsBuffer
                    {
                        Element0 = new Offset3D(0, 0, 0),
                        Element1 = new Offset3D((int)size, (int)size, 1)
                    },
                    SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, mip - 1, 0, 6),
                    DstOffsets = new ImageBlit.DstOffsetsBuffer
                    {
                        Element0 = new Offset3D(0, 0, 0),
                        Element1 = new Offset3D((int)nextSize, (int)nextSize, 1)
                    },
                    DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, mip, 0, 6)
                };
                _ctx.Vk.CmdBlitImage(cmd, image, ImageLayout.TransferSrcOptimal, image, ImageLayout.TransferDstOptimal, 1, &blit, Filter.Linear);

                if (mip < mipLevels - 1)
                {
                    var promoteMip = new ImageMemoryBarrier
                    {
                        SType = StructureType.ImageMemoryBarrier,
                        OldLayout = ImageLayout.TransferDstOptimal,
                        NewLayout = ImageLayout.TransferSrcOptimal,
                        Image = image,
                        SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, mip, 1, 0, 6),
                        SrcAccessMask = AccessFlags.TransferWriteBit,
                        DstAccessMask = AccessFlags.TransferReadBit
                    };
                    VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &promoteMip);
                }
                size = nextSize;
            }

            var sampledSourceMips = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = ImageLayout.TransferSrcOptimal,
                NewLayout = ImageLayout.ShaderReadOnlyOptimal,
                Image = image,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, mipLevels - 1, 0, 6),
                SrcAccessMask = AccessFlags.TransferReadBit,
                DstAccessMask = AccessFlags.ShaderReadBit
            };
            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &sampledSourceMips);

            var sampledLastMip = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = ImageLayout.TransferDstOptimal,
                NewLayout = ImageLayout.ShaderReadOnlyOptimal,
                Image = image,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, mipLevels - 1, 1, 0, 6),
                SrcAccessMask = AccessFlags.TransferWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit
            };
            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &sampledLastMip);
        }

        private static void GenerateIrradiance(IBLTask task)
        {
            int res = 32;
            Console.WriteLine("[IBLProcessor] GenerateIrradiance: Creating IrradianceMap Vulkan Image...");
            task.IrradianceMap = CreateVulkanImage((uint)res, (uint)res, 1, 6, Format.R16G16B16A16Sfloat, ImageUsageFlags.SampledBit | ImageUsageFlags.StorageBit | ImageUsageFlags.TransferSrcBit, true);
            
            Console.WriteLine("[IBLProcessor] GenerateIrradiance: Transitioning to General layout...");
            // Transition to General for storage
            ExecuteOneTimeCommands(cmd => {
                TransitionImageLayout(cmd, task.IrradianceMap.Handle, task.IrradianceMap.Format, ImageLayout.Undefined, ImageLayout.General, 1, 6);
            });

            Console.WriteLine("[IBLProcessor] GenerateIrradiance: Dispatching compute shader...");
            DispatchCompute(_irradiancePipeline, _irradianceLayout, task.EnvMap!, task.IrradianceMap, (uint)res / 16, (uint)res / 16, 6);
            
            Console.WriteLine("[IBLProcessor] GenerateIrradiance: Transitioning to ShaderReadOnly layout...");
            ExecuteOneTimeCommands(cmd => {
                TransitionImageLayout(cmd, task.IrradianceMap.Handle, task.IrradianceMap.Format, ImageLayout.General, ImageLayout.ShaderReadOnlyOptimal, 1, 6);
            });
            Console.WriteLine("[IBLProcessor] GenerateIrradiance: Complete.");
        }

        private static void GeneratePrefilter(IBLTask task)
        {
            int res = 512;
            uint mips = 8;
            task.PrefilterMap = CreateVulkanImage((uint)res, (uint)res, mips, 6, Format.R16G16B16A16Sfloat, ImageUsageFlags.SampledBit | ImageUsageFlags.StorageBit | ImageUsageFlags.TransferSrcBit, true);
            
            // Transition the entire image to General once
            ExecuteOneTimeCommands(cmd => {
                TransitionImageLayout(cmd, task.PrefilterMap.Handle, task.PrefilterMap.Format, ImageLayout.Undefined, ImageLayout.General, mips, 6);
            });

            for (uint m = 0; m < mips; m++)
            {
                uint size = (uint)(res >> (int)m);
                float roughness = (float)m / (float)(mips - 1);
                
                // Create a temporary view for this mip level to use as storage
                var viewInfo = new ImageViewCreateInfo
                {
                    SType = StructureType.ImageViewCreateInfo,
                    Image = task.PrefilterMap.Handle,
                    ViewType = ImageViewType.Type2DArray,
                    Format = task.PrefilterMap.Format,
                    SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, m, 1, 0, 6)
                };
                _ctx.Vk.CreateImageView(_ctx.Device, &viewInfo, null, out var mipView);
                
                var mipTex = new VulkanTexture(_ctx, task.PrefilterMap.Handle, default, mipView, size, size, 1, task.PrefilterMap.Format, true);
                
                DispatchCompute(_prefilterPipeline, _prefilterLayout, task.EnvMap!, mipTex, Math.Max(1, size / 16), Math.Max(1, size / 16), 6, roughness, outputViewIsArray: true);
                
                _ctx.Vk.DestroyImageView(_ctx.Device, mipView, null);
            }
            
            ExecuteOneTimeCommands(cmd => {
                TransitionImageLayout(cmd, task.PrefilterMap.Handle, task.PrefilterMap.Format, ImageLayout.General, ImageLayout.ShaderReadOnlyOptimal, mips, 6);
            });
        }

        private static void GenerateBRDFLUT(IBLTask task)
        {
            int res = 512;
            task.BrdfLUT = CreateVulkanImage((uint)res, (uint)res, 1, 1, Format.R16G16Sfloat, ImageUsageFlags.SampledBit | ImageUsageFlags.StorageBit | ImageUsageFlags.TransferSrcBit, false);
            
            var set = AllocateDescriptorSet(_brdfDescriptorLayout);
            var imgInfo = stackalloc DescriptorImageInfo[1];
            imgInfo[0] = new DescriptorImageInfo { Sampler = default, ImageView = task.BrdfLUT.ImageView, ImageLayout = ImageLayout.General };
            
            var write = stackalloc WriteDescriptorSet[1];
            write[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = imgInfo };
            _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 1, write, 0, null);
            
            ExecuteOneTimeCommands(cmd => {
                var ds = stackalloc DescriptorSet[1];
                ds[0] = set;
                TransitionImageLayout(cmd, task.BrdfLUT.Handle, task.BrdfLUT.Format, ImageLayout.Undefined, ImageLayout.General, 1, 1);
                _ctx.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _brdfLutPipeline);
                _ctx.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _brdfLutLayout, 0, 1, ds, 0, null);
                _ctx.Vk.CmdDispatch(cmd, (uint)res / 16, (uint)res / 16, 1);
                TransitionImageLayout(cmd, task.BrdfLUT.Handle, task.BrdfLUT.Format, ImageLayout.General, ImageLayout.ShaderReadOnlyOptimal, 1, 1);
            });
        }

        private static void DispatchCompute(
            Pipeline pipeline, PipelineLayout layout, VulkanTexture input, VulkanTexture output,
            uint x, uint y, uint z, float? roughness = null, bool outputViewIsArray = false)
        {
            var set = AllocateDescriptorSet(_computeDescriptorLayout);
            var sampler = VulkanRTManager.Current?.Sampler ?? default;
            
            var inInfo = stackalloc DescriptorImageInfo[1];
            inInfo[0] = new DescriptorImageInfo { Sampler = sampler, ImageView = input.ImageView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            
            ImageView storageView = output.ImageView;
            bool createdView = false;
            if (output.IsCube && !outputViewIsArray)
            {
                // Storage image2DArray requires Type2DArray, whereas the normal sampled
                // VulkanTexture view is TypeCube. Prefilter passes their restricted per-mip
                // Type2DArray view directly so each roughness level writes the right mip.
                var viewInfo = new ImageViewCreateInfo
                {
                    SType = StructureType.ImageViewCreateInfo,
                    Image = output.Handle,
                    ViewType = ImageViewType.Type2DArray,
                    Format = output.Format,
                    // Compute output shaders write one mip at a time. Limiting this storage
                    // view avoids requiring uninitialized future source mips to be GENERAL.
                    SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 6)
                };
                _ctx.Vk.CreateImageView(_ctx.Device, &viewInfo, null, out storageView);
                createdView = true;
            }

            var outInfo = stackalloc DescriptorImageInfo[1];
            outInfo[0] = new DescriptorImageInfo { Sampler = default, ImageView = storageView, ImageLayout = ImageLayout.General };
            
            var writes = stackalloc WriteDescriptorSet[2];
            writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = inInfo };
            writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = outInfo };
            
            _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 2, writes, 0, null);
            
            ExecuteOneTimeCommands(cmd => {
                var ds = stackalloc DescriptorSet[1];
                ds[0] = set;
                
                _ctx.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, pipeline);
                _ctx.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, layout, 0, 1, ds, 0, null);
                
                if (roughness.HasValue)
                {
                    float r = roughness.Value;
                    _ctx.Vk.CmdPushConstants(cmd, layout, ShaderStageFlags.ComputeBit, 0, 4, &r);
                }
                
                _ctx.Vk.CmdDispatch(cmd, x, y, z);
            });

            if (createdView)
                _ctx.Vk.DestroyImageView(_ctx.Device, storageView, null);
        }

        private static DescriptorSet AllocateDescriptorSet(DescriptorSetLayout dsl)
        {
            if (!TryAllocateDescriptorSet(dsl, out var set))
            {
                // Pool exhausted (common after many PBR sky rebakes) — reclaim and retry once.
                ResetDescriptorPool();
                if (!TryAllocateDescriptorSet(dsl, out set))
                    throw new InvalidOperationException("IBLProcessor: failed to allocate descriptor set after pool reset.");
            }
            return set;
        }

        private static bool TryAllocateDescriptorSet(DescriptorSetLayout dsl, out DescriptorSet set)
        {
            set = default;
            var layout = dsl;
            var allocInfo = new DescriptorSetAllocateInfo
            {
                SType = StructureType.DescriptorSetAllocateInfo,
                DescriptorPool = _descriptorPool,
                DescriptorSetCount = 1,
                PSetLayouts = &layout
            };

            Result res = _ctx.Vk.AllocateDescriptorSets(_ctx.Device, in allocInfo, out set);
            if (res != Result.Success || set.Handle == 0)
            {
                set = default;
                return false;
            }
            _descriptorSetsAllocated++;
            return true;
        }

        private static void SaveToCache(IBLTask task)
        {
            try
            {
                string cacheDir = Path.Combine(Path.GetDirectoryName(task.SourcePath) ?? "", "cache");
                if (!Directory.Exists(cacheDir)) Directory.CreateDirectory(cacheDir);
                
                string name = Path.GetFileNameWithoutExtension(task.SourcePath);
                
                Console.WriteLine("[IBLProcessor] Reading back from GPU for cache...");
                if (task.EnvMap != null) SaveCacheData(Path.Combine(cacheDir, $"{name}_env.bin"), (int)task.EnvMap.Width, ReadbackTexture(task.EnvMap));
                if (task.IrradianceMap != null) SaveCacheData(Path.Combine(cacheDir, $"{name}_irr.bin"), (int)task.IrradianceMap.Width, ReadbackTexture(task.IrradianceMap));
                if (task.PrefilterMap != null) SaveCacheData(Path.Combine(cacheDir, $"{name}_pref.bin"), (int)task.PrefilterMap.Width, ReadbackTexture(task.PrefilterMap));
                if (task.BrdfLUT != null) SaveLUTData(Path.Combine(cacheDir, "brdf_lut.bin"), (int)task.BrdfLUT.Width, ReadbackTexture(task.BrdfLUT)[0]);
                
                Console.WriteLine("[IBLProcessor] Saved to Cache.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[IBLProcessor] Cache Save Error: {ex.Message}");
            }
        }

        private static void SaveCacheData(string path, int res, float[][] data)
        {
            using (var bw = new BinaryWriter(File.Create(path)))
            {
                bw.Write(res);
                bw.Write(data.Length / 6); // Mips
                foreach (var face in data)
                {
                    foreach (var f in face) bw.Write(f);
                }
            }
        }

        private static void SaveLUTData(string path, int res, float[] data)
        {
            using (var bw = new BinaryWriter(File.Create(path)))
            {
                bw.Write(res);
                bw.Write(res);
                foreach (var f in data) bw.Write(f);
            }
        }

        private static float[][] ReadbackTexture(VulkanTexture tex)
        {
            uint mipLevels = tex.MipLevels;
            uint layers = tex.IsCube ? 6u : 1u;
            int res = (int)tex.Width;
            
            float[][] result = new float[mipLevels * layers][];
            int bpp = (tex.Format == Format.R16G16Sfloat) ? 4 : 8;
            int components = (tex.Format == Format.R16G16Sfloat) ? 2 : 4;

            ulong totalSize = 0;
            for (int m = 0; m < mipLevels; m++)
            {
                int size = Math.Max(1, res >> m);
                totalSize += (ulong)(size * size * bpp * layers);
            }

            using (var staging = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, totalSize, BufferUsageFlags.TransferDstBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit))
            {
                ExecuteOneTimeCommands(cmd =>
                {
                    TransitionImageLayout(cmd, tex.Handle, tex.Format, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferSrcOptimal, mipLevels, layers);
                    
                    ulong offset = 0;
                    for (uint m = 0; m < mipLevels; m++)
                    {
                        uint size = (uint)Math.Max(1, res >> (int)m);
                        for (uint f = 0; f < layers; f++)
                        {
                            var region = new BufferImageCopy
                            {
                                BufferOffset = offset,
                                ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, m, f, 1),
                                ImageExtent = new Extent3D(size, size, 1)
                            };
                            _ctx.Vk.CmdCopyImageToBuffer(cmd, tex.Handle, ImageLayout.TransferSrcOptimal, staging.Buffer, 1, &region);
                            offset += (ulong)(size * size * bpp);
                        }
                    }
                    TransitionImageLayout(cmd, tex.Handle, tex.Format, ImageLayout.TransferSrcOptimal, ImageLayout.ShaderReadOnlyOptimal, mipLevels, layers);
                });

                byte* pSrc = (byte*)staging.MappedData;
                ulong srcOffset = 0;
                for (int m = 0; m < mipLevels; m++)
                {
                    int size = Math.Max(1, res >> m);
                    for (int f = 0; f < (int)layers; f++)
                    {
                        float[] faceData = new float[size * size * components];
                        for (int i = 0; i < faceData.Length; i++)
                        {
                            System.Half h = *(System.Half*)(pSrc + srcOffset);
                            faceData[i] = (float)h;
                            srcOffset += 2;
                        }
                        result[m * layers + f] = faceData;
                    }
                }
            }
            return result;
        }

        // --- Cache Loading Logic (Platform Independent) ---

        private static float[][]? LoadCacheData(string path, out int res)
        {
            res = 0;
            if (!File.Exists(path)) return null;
            try
            {
                using (var br = new BinaryReader(File.OpenRead(path)))
                {
                    res = br.ReadInt32();
                    int mips = br.ReadInt32();
                    float[][] data = new float[mips * 6][];
                    for (int m = 0; m < mips; m++)
                    {
                        int size = (int)(res * Math.Pow(0.5, m));
                        for (int f = 0; f < 6; f++)
                        {
                            float[] faceData = new float[size * size * 4];
                            for (int i = 0; i < faceData.Length; i++) faceData[i] = br.ReadSingle();
                            data[m * 6 + f] = faceData;
                        }
                    }
                    return data;
                }
            }
            catch { return null; }
        }

        private static float[]? LoadLUTData(string path, out int res)
        {
            res = 0;
            if (!File.Exists(path)) return null;
            try
            {
                using (var br = new BinaryReader(File.OpenRead(path)))
                {
                    int w = br.ReadInt32();
                    int h = br.ReadInt32();
                    res = w;
                    float[] data = new float[w * h * 2];
                    for (int i = 0; i < data.Length; i++) data[i] = br.ReadSingle();
                    return data;
                }
            }
            catch { return null; }
        }

        // --- Vulkan Upload & Management ---

        private static VulkanTexture UploadToGPU(int res, float[][] data, bool mips)
        {
            uint mipLevels = mips ? (uint)Math.Log2(res) + 1 : 1;
            var texture = CreateVulkanImage((uint)res, (uint)res, mipLevels, 6, Format.R16G16B16A16Sfloat, ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.StorageBit, true);
            
            ulong totalSize = 0;
            for (int m = 0; m < mipLevels; m++) totalSize += (ulong)((res >> m) * (res >> m) * 4 * 4 * 6);

            using (var staging = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, totalSize, BufferUsageFlags.TransferSrcBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit))
            {
                byte* pDest = (byte*)staging.MappedData;
                ulong offset = 0;
                for (int m = 0; m < mipLevels; m++)
                {
                    int size = res >> m;
                    uint faceSize = (uint)(size * size * 4 * 4);
                    for (int f = 0; f < 6; f++)
                    {
                        float[] faceData = data[m * 6 + f];
                        fixed (float* pSrc = faceData)
                        {
                            System.Buffer.MemoryCopy(pSrc, pDest + offset, faceSize, faceSize);
                        }
                        offset += faceSize;
                    }
                }

                ExecuteOneTimeCommands(cmd =>
                {
                    TransitionImageLayout(cmd, texture.Handle, texture.Format, ImageLayout.Undefined, ImageLayout.TransferDstOptimal, mipLevels, 6);
                    offset = 0;
                    for (uint m = 0; m < mipLevels; m++)
                    {
                        uint size = (uint)(res >> (int)m);
                        for (uint f = 0; f < 6; f++)
                        {
                            var region = new BufferImageCopy
                            {
                                BufferOffset = offset,
                                ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, m, f, 1),
                                ImageExtent = new Extent3D(size, size, 1)
                            };
                            _ctx.Vk.CmdCopyBufferToImage(cmd, staging.Buffer, texture.Handle, ImageLayout.TransferDstOptimal, 1, &region);
                            offset += size * size * 4 * 4;
                        }
                    }
                    TransitionImageLayout(cmd, texture.Handle, texture.Format, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal, mipLevels, 6);
                });
            }

            return texture;
        }

        private static VulkanTexture UploadLUTToGPU(int res, float[] data)
        {
            var texture = CreateVulkanImage((uint)res, (uint)res, 1, 1, Format.R32G32Sfloat, ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.StorageBit, false);
            ulong size = (ulong)(data.Length * 4);
            using (var staging = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, size, BufferUsageFlags.TransferSrcBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit))
            {
                fixed (float* pSrc = data) staging.CopyFrom(pSrc, size);
                ExecuteOneTimeCommands(cmd =>
                {
                    TransitionImageLayout(cmd, texture.Handle, texture.Format, ImageLayout.Undefined, ImageLayout.TransferDstOptimal, 1, 1);
                    var region = new BufferImageCopy { ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1), ImageExtent = new Extent3D((uint)res, (uint)res, 1) };
                    _ctx.Vk.CmdCopyBufferToImage(cmd, staging.Buffer, texture.Handle, ImageLayout.TransferDstOptimal, 1, &region);
                    TransitionImageLayout(cmd, texture.Handle, texture.Format, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal, 1, 1);
                });
            }
            return texture;
        }

        private static VulkanTexture CreateVulkanImage(uint w, uint h, uint mips, uint layers, Format format, ImageUsageFlags usage, bool isCube)
        {
            var imgInfo = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                ImageType = ImageType.Type2D,
                Format = format,
                Extent = new Extent3D(w, h, 1),
                MipLevels = mips,
                ArrayLayers = layers,
                Samples = SampleCountFlags.Count1Bit,
                Tiling = ImageTiling.Optimal,
                Usage = usage,
                Flags = isCube ? ImageCreateFlags.CreateCubeCompatibleBit : 0
            };
            _ctx.Vk.CreateImage(_ctx.Device, &imgInfo, null, out var image);
            
            MemoryRequirements reqs;
            _ctx.Vk.GetImageMemoryRequirements(_ctx.Device, image, out reqs);
            var allocInfo = new MemoryAllocateInfo { SType = StructureType.MemoryAllocateInfo, AllocationSize = reqs.Size, MemoryTypeIndex = _ctx.FindMemoryType(reqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit) };
            _ctx.Vk.AllocateMemory(_ctx.Device, &allocInfo, null, out var memory);
            _ctx.Vk.BindImageMemory(_ctx.Device, image, memory, 0);

            try
            {
                string kind = isCube ? "cube" : "2d";
                ResourceLoadTrace.NoteGpuResourceLive(
                    $"ibl.{kind} {w}x{h} mips={mips} layers={layers} {format}",
                    (long)reqs.Size,
                    isCube ? "IBL cube" : "IBL");
            }
            catch { /* ignore */ }

            var viewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = image,
                ViewType = isCube ? ImageViewType.TypeCube : ImageViewType.Type2D,
                Format = format,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, mips, 0, isCube ? 6u : 1u)
            };
            _ctx.Vk.CreateImageView(_ctx.Device, &viewInfo, null, out var view);

            return new VulkanTexture(_ctx, image, memory, view, w, h, mips, format, isCube);
        }

        private static void TransitionImageLayout(CommandBuffer cmd, Image image, Format format, ImageLayout oldLayout, ImageLayout newLayout, uint mips, uint layers)
        {
            // IBL images are written by compute shaders, then sampled by later compute or
            // fragment passes. The old helper always used TransferWrite access, which gave no
            // visibility guarantee for compute writes on strict Vulkan drivers.
            VulkanSync.TransitionImageLayout(
                _ctx.Vk, cmd, image, format, oldLayout, newLayout,
                ImageAspectFlags.ColorBit, mips, layers, isComputeCommandBuffer: true);
        }

        private static void ExecuteOneTimeCommands(Action<CommandBuffer> action)
        {
            var poolInfo = new CommandPoolCreateInfo { SType = StructureType.CommandPoolCreateInfo, QueueFamilyIndex = _ctx.QueueFamilyIndex, Flags = CommandPoolCreateFlags.TransientBit };
            _ctx.Vk.CreateCommandPool(_ctx.Device, &poolInfo, null, out var pool);
            var allocInfo = new CommandBufferAllocateInfo { SType = StructureType.CommandBufferAllocateInfo, CommandPool = pool, Level = CommandBufferLevel.Primary, CommandBufferCount = 1 };
            _ctx.Vk.AllocateCommandBuffers(_ctx.Device, &allocInfo, out var cmd);
            var beginInfo = new CommandBufferBeginInfo { SType = StructureType.CommandBufferBeginInfo, Flags = CommandBufferUsageFlags.OneTimeSubmitBit };
            _ctx.Vk.BeginCommandBuffer(cmd, &beginInfo);
            action(cmd);
            _ctx.Vk.EndCommandBuffer(cmd);
            _ctx.SafeSubmit(cmd);
            _ctx.SafeWaitIdle();
            
            _ctx.Vk.FreeCommandBuffers(_ctx.Device, pool, 1, &cmd);
            _ctx.Vk.DestroyCommandPool(_ctx.Device, pool, null);
        }
    }
}
