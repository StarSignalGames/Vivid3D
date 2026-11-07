using System;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Virtual3D.Core;
using Virtual3D.Vulkan;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Bruneton atmosphere LUT baker + clear-sky SH diffuse + rare env cubemap for specular IBL.
    /// Implements <see cref="IAtmosphereProvider"/> so volumetric clouds can sample LUTs/SH without
    /// touching specular rebakes.
    /// </summary>
    public sealed unsafe class VulkanAtmosphereLuts : IAtmosphereProvider, IDisposable
    {
        public const int TransmittanceWidth = 256;
        public const int TransmittanceHeight = 64;
        public const int MultiScatterSize = 32;
        public const int EnvCubeSize = 128;
        /// <summary>9×vec4 coeffs + float useSkySh + 3×pad.</summary>
        public const ulong SkyShBufferBytesConst = 160;

        private readonly VulkanRTContext _ctx;
        private readonly Silk.NET.Vulkan.Sampler _sampler;

        /// <summary>Stable pool for transmittance / multiscatter / SH — never reset by IBL bake.</summary>
        private DescriptorPool _lutPool;
        /// <summary>Transient pool for env-cube bake only.</summary>
        private DescriptorPool _iblPool;

        private DescriptorSetLayout _transmittanceLayout;
        private DescriptorSetLayout _multiScatterLayout;
        private DescriptorSetLayout _skyCubeLayout;
        private DescriptorSetLayout _skyShLayout;
        private PipelineLayout _transmittancePipeLayout;
        private PipelineLayout _multiScatterPipeLayout;
        private PipelineLayout _skyCubePipeLayout;
        private PipelineLayout _skyShPipeLayout;
        private Pipeline _transmittancePipeline;
        private Pipeline _multiScatterPipeline;
        private Pipeline _skyCubePipeline;
        private Pipeline _skyShPipeline;

        private Silk.NET.Vulkan.Buffer _shBuffer;
        private DeviceMemory _shMemory;
        private DescriptorSet _skyShSet;
        private bool _shDescriptorsReady;

        public VulkanTexture? Transmittance { get; private set; }
        public VulkanTexture? MultiScatter { get; private set; }
        public VulkanTexture? EnvCube { get; private set; }
        public bool LutsReady { get; private set; }
        public bool SkyShReady { get; private set; }

        Virtual3D.Graphics.Texture? IAtmosphereProvider.Transmittance => null;
        Virtual3D.Graphics.Texture? IAtmosphereProvider.MultiScatter => null;
        Virtual3D.Graphics.GPUBuffer? IAtmosphereProvider.SkyShBuffer => null;
        Virtual3D.Graphics.Sampler? IAtmosphereProvider.LutSampler => null;
        public nint SkyShNativeHandle => _shBuffer.Handle != 0 ? (nint)(long)_shBuffer.Handle : 0;
        public ulong SkyShBufferBytes => SkyShBufferBytesConst;

        [StructLayout(LayoutKind.Sequential)]
        private struct SkyCubePush
        {
            public Vector3 SunDir;
            public float SunIntensity;
            public Vector3 MoonDir;
            public float MoonIntensity;
            public Vector3 MoonTint;
            public float MoonPhase;
            public float NightFactor;
            public float StarSeed;
            public float Pad0;
            public float Pad1;
        }

        public VulkanAtmosphereLuts(VulkanRTContext ctx, Silk.NET.Vulkan.Sampler sampler)
        {
            _ctx = ctx;
            _sampler = sampler;
            InitPipelines();
        }

        private void InitPipelines()
        {
            var tBind = new DescriptorSetLayoutBinding
            {
                Binding = 0,
                DescriptorType = DescriptorType.StorageImage,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.ComputeBit
            };
            var tInfo = new DescriptorSetLayoutCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount = 1,
                PBindings = &tBind
            };
            _ctx.Vk.CreateDescriptorSetLayout(_ctx.Device, &tInfo, null, out _transmittanceLayout);
            _transmittancePipeLayout = CreatePipeLayout(_transmittanceLayout, 0);
            _transmittancePipeline = CreateCompute("atmosphere_transmittance.comp.spv", _transmittancePipeLayout);

            var mBinds = stackalloc DescriptorSetLayoutBinding[2];
            mBinds[0] = new DescriptorSetLayoutBinding
            {
                Binding = 0,
                DescriptorType = DescriptorType.CombinedImageSampler,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.ComputeBit
            };
            mBinds[1] = new DescriptorSetLayoutBinding
            {
                Binding = 1,
                DescriptorType = DescriptorType.StorageImage,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.ComputeBit
            };
            var mInfo = new DescriptorSetLayoutCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount = 2,
                PBindings = mBinds
            };
            _ctx.Vk.CreateDescriptorSetLayout(_ctx.Device, &mInfo, null, out _multiScatterLayout);
            _multiScatterPipeLayout = CreatePipeLayout(_multiScatterLayout, 0);
            _multiScatterPipeline = CreateCompute("atmosphere_multiscatter.comp.spv", _multiScatterPipeLayout);

            var cBinds = stackalloc DescriptorSetLayoutBinding[3];
            cBinds[0] = new DescriptorSetLayoutBinding
            {
                Binding = 0,
                DescriptorType = DescriptorType.CombinedImageSampler,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.ComputeBit
            };
            cBinds[1] = new DescriptorSetLayoutBinding
            {
                Binding = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.ComputeBit
            };
            cBinds[2] = new DescriptorSetLayoutBinding
            {
                Binding = 2,
                DescriptorType = DescriptorType.StorageImage,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.ComputeBit
            };
            var cInfo = new DescriptorSetLayoutCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount = 3,
                PBindings = cBinds
            };
            _ctx.Vk.CreateDescriptorSetLayout(_ctx.Device, &cInfo, null, out _skyCubeLayout);
            _skyCubePipeLayout = CreatePipeLayout(_skyCubeLayout, (uint)sizeof(SkyCubePush));
            _skyCubePipeline = CreateCompute("atmosphere_sky_cube.comp.spv", _skyCubePipeLayout);

            var shBinds = stackalloc DescriptorSetLayoutBinding[3];
            shBinds[0] = new DescriptorSetLayoutBinding
            {
                Binding = 0,
                DescriptorType = DescriptorType.CombinedImageSampler,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.ComputeBit
            };
            shBinds[1] = new DescriptorSetLayoutBinding
            {
                Binding = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.ComputeBit
            };
            shBinds[2] = new DescriptorSetLayoutBinding
            {
                Binding = 2,
                DescriptorType = DescriptorType.StorageBuffer,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.ComputeBit
            };
            var shInfo = new DescriptorSetLayoutCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount = 3,
                PBindings = shBinds
            };
            _ctx.Vk.CreateDescriptorSetLayout(_ctx.Device, &shInfo, null, out _skyShLayout);
            _skyShPipeLayout = CreatePipeLayout(_skyShLayout, (uint)sizeof(SkyCubePush));
            _skyShPipeline = CreateCompute("atmosphere_sky_sh.comp.spv", _skyShPipeLayout);

            _lutPool = CreatePool(32, 32, 16, 16);
            _iblPool = CreatePool(16, 16, 16, 0);
            CreateShBuffer();
        }

        private DescriptorPool CreatePool(uint maxSets, uint combined, uint storageImg, uint storageBuf)
        {
            int count = 0;
            var sizes = stackalloc DescriptorPoolSize[3];
            if (combined > 0)
                sizes[count++] = new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, DescriptorCount = combined };
            if (storageImg > 0)
                sizes[count++] = new DescriptorPoolSize { Type = DescriptorType.StorageImage, DescriptorCount = storageImg };
            if (storageBuf > 0)
                sizes[count++] = new DescriptorPoolSize { Type = DescriptorType.StorageBuffer, DescriptorCount = storageBuf };
            var poolInfo = new DescriptorPoolCreateInfo
            {
                SType = StructureType.DescriptorPoolCreateInfo,
                MaxSets = maxSets,
                PoolSizeCount = (uint)count,
                PPoolSizes = sizes
            };
            _ctx.Vk.CreateDescriptorPool(_ctx.Device, &poolInfo, null, out var pool);
            return pool;
        }

        private void CreateShBuffer()
        {
            uint gfx = _ctx.QueueFamilyIndex;
            uint compute = _ctx.ComputeQueueFamilyIndex;
            bool concurrent = gfx != compute;
            var families = stackalloc uint[2] { gfx, compute };

            var info = new BufferCreateInfo
            {
                SType = StructureType.BufferCreateInfo,
                Size = SkyShBufferBytesConst,
                Usage = BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit,
                SharingMode = concurrent ? SharingMode.Concurrent : SharingMode.Exclusive,
                QueueFamilyIndexCount = concurrent ? 2u : 0u,
                PQueueFamilyIndices = concurrent ? families : null
            };
            _ctx.Vk.CreateBuffer(_ctx.Device, &info, null, out _shBuffer);
            _ctx.Vk.GetBufferMemoryRequirements(_ctx.Device, _shBuffer, out var reqs);
            var alloc = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                AllocationSize = reqs.Size,
                MemoryTypeIndex = _ctx.FindMemoryType(reqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
            };
            _ctx.Vk.AllocateMemory(_ctx.Device, &alloc, null, out _shMemory);
            Virtual3D.Core.ResourceLoadTrace.NoteDeviceMemory(_shMemory.Handle, (long)alloc.AllocationSize, "atmo.sh");
            _ctx.Vk.BindBufferMemory(_ctx.Device, _shBuffer, _shMemory, 0);
        }

        private void EnsureShDescriptors()
        {
            if (_shDescriptorsReady || Transmittance == null || MultiScatter == null) return;

            if (!TryAllocLutSet(_skyShLayout, out _skyShSet))
            {
                ResetLutPool();
                if (!TryAllocLutSet(_skyShLayout, out _skyShSet))
                    throw new InvalidOperationException("VulkanAtmosphereLuts: SH descriptor allocation failed.");
            }

            var shImgs = stackalloc DescriptorImageInfo[2];
            shImgs[0] = new DescriptorImageInfo
            {
                Sampler = _sampler,
                ImageView = Transmittance.ImageView,
                ImageLayout = ImageLayout.ShaderReadOnlyOptimal
            };
            shImgs[1] = new DescriptorImageInfo
            {
                Sampler = _sampler,
                ImageView = MultiScatter.ImageView,
                ImageLayout = ImageLayout.ShaderReadOnlyOptimal
            };
            var shBuf = new DescriptorBufferInfo { Buffer = _shBuffer, Offset = 0, Range = SkyShBufferBytesConst };
            var shWrites = stackalloc WriteDescriptorSet[3];
            shWrites[0] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _skyShSet,
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &shImgs[0]
            };
            shWrites[1] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _skyShSet,
                DstBinding = 1,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &shImgs[1]
            };
            shWrites[2] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _skyShSet,
                DstBinding = 2,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageBuffer,
                PBufferInfo = &shBuf
            };
            _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 3, shWrites, 0, null);
            _shDescriptorsReady = true;
        }

        private PipelineLayout CreatePipeLayout(DescriptorSetLayout dsl, uint pushSize)
        {
            var push = new PushConstantRange
            {
                StageFlags = ShaderStageFlags.ComputeBit,
                Offset = 0,
                Size = pushSize
            };
            var layout = dsl;
            var info = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 1,
                PSetLayouts = &layout,
                PushConstantRangeCount = pushSize > 0 ? 1u : 0u,
                PPushConstantRanges = pushSize > 0 ? &push : null
            };
            _ctx.Vk.CreatePipelineLayout(_ctx.Device, &info, null, out var pl);
            return pl;
        }

        private Pipeline CreateCompute(string shaderName, PipelineLayout layout)
        {
            byte[] code = VulkanShaderCompiler.LoadShaderBytes(shaderName);
            fixed (byte* pCode = code)
            {
                var modInfo = new ShaderModuleCreateInfo
                {
                    SType = StructureType.ShaderModuleCreateInfo,
                    CodeSize = (nuint)code.Length,
                    PCode = (uint*)pCode
                };
                _ctx.Vk.CreateShaderModule(_ctx.Device, &modInfo, null, out var module);
                byte* namePtr = (byte*)SilkMarshal.StringToPtr("main");
                var stage = new PipelineShaderStageCreateInfo
                {
                    SType = StructureType.PipelineShaderStageCreateInfo,
                    Stage = ShaderStageFlags.ComputeBit,
                    Module = module,
                    PName = namePtr
                };
                var pipeInfo = new ComputePipelineCreateInfo
                {
                    SType = StructureType.ComputePipelineCreateInfo,
                    Stage = stage,
                    Layout = layout
                };
                _ctx.Vk.CreateComputePipelines(_ctx.Device, default, 1, &pipeInfo, null, out var pipeline);
                _ctx.Vk.DestroyShaderModule(_ctx.Device, module, null);
                SilkMarshal.Free((nint)namePtr);
                return pipeline;
            }
        }

        public void EnsureLuts()
        {
            if (LutsReady && Transmittance != null && MultiScatter != null)
                return;

            InvalidateShDescriptors();
            ResetLutPool();
            Transmittance?.Dispose();
            MultiScatter?.Dispose();

            Transmittance = CreateImage2D(TransmittanceWidth, TransmittanceHeight, Format.R16G16B16A16Sfloat);
            MultiScatter = CreateImage2D(MultiScatterSize, MultiScatterSize, Format.R16G16B16A16Sfloat);

            BakeTransmittance();
            BakeMultiScatter();
            LutsReady = true;
            Console.WriteLine("[PbrSky] Atmosphere LUTs baked.");
        }

        private VulkanTexture CreateImage2D(uint w, uint h, Format format)
        {
            var imgInfo = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                ImageType = ImageType.Type2D,
                Format = format,
                Extent = new Extent3D(w, h, 1),
                MipLevels = 1,
                ArrayLayers = 1,
                Samples = SampleCountFlags.Count1Bit,
                Tiling = ImageTiling.Optimal,
                Usage = ImageUsageFlags.SampledBit | ImageUsageFlags.StorageBit | ImageUsageFlags.TransferSrcBit
            };
            _ctx.Vk.CreateImage(_ctx.Device, &imgInfo, null, out var image);
            _ctx.Vk.GetImageMemoryRequirements(_ctx.Device, image, out var reqs);
            var alloc = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                AllocationSize = reqs.Size,
                MemoryTypeIndex = _ctx.FindMemoryType(reqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
            };
            _ctx.Vk.AllocateMemory(_ctx.Device, &alloc, null, out var memory);
            _ctx.Vk.BindImageMemory(_ctx.Device, image, memory, 0);
            try
            {
                ResourceLoadTrace.NoteGpuResourceLive($"atm.Lut {w}x{h} {format}", (long)reqs.Size, "atmosphere LUT");
            }
            catch { /* ignore */ }
            var viewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = image,
                ViewType = ImageViewType.Type2D,
                Format = format,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };
            _ctx.Vk.CreateImageView(_ctx.Device, &viewInfo, null, out var view);
            return new VulkanTexture(_ctx, image, memory, view, w, h, 1, format, false);
        }

        private VulkanTexture CreateEnvCube(uint size)
        {
            uint mips = (uint)Math.Floor(Math.Log2(size)) + 1;
            var imgInfo = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                ImageType = ImageType.Type2D,
                Format = Format.R16G16B16A16Sfloat,
                Extent = new Extent3D(size, size, 1),
                MipLevels = mips,
                ArrayLayers = 6,
                Samples = SampleCountFlags.Count1Bit,
                Tiling = ImageTiling.Optimal,
                Usage = ImageUsageFlags.SampledBit | ImageUsageFlags.StorageBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit,
                Flags = ImageCreateFlags.CreateCubeCompatibleBit
            };
            _ctx.Vk.CreateImage(_ctx.Device, &imgInfo, null, out var image);
            _ctx.Vk.GetImageMemoryRequirements(_ctx.Device, image, out var reqs);
            var alloc = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                AllocationSize = reqs.Size,
                MemoryTypeIndex = _ctx.FindMemoryType(reqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
            };
            _ctx.Vk.AllocateMemory(_ctx.Device, &alloc, null, out var memory);
            _ctx.Vk.BindImageMemory(_ctx.Device, image, memory, 0);
            try
            {
                ResourceLoadTrace.NoteGpuResourceLive($"atm.EnvCube {size}^2 mips={mips}", (long)reqs.Size, "atmosphere env cube");
            }
            catch { /* ignore */ }
            var viewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = image,
                ViewType = ImageViewType.TypeCube,
                Format = Format.R16G16B16A16Sfloat,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, mips, 0, 6)
            };
            _ctx.Vk.CreateImageView(_ctx.Device, &viewInfo, null, out var view);
            return new VulkanTexture(_ctx, image, memory, view, size, size, mips, Format.R16G16B16A16Sfloat, true);
        }

        private DescriptorSet AllocLutSet(DescriptorSetLayout layout)
        {
            if (!TryAllocLutSet(layout, out var set))
            {
                ResetLutPool();
                if (!TryAllocLutSet(layout, out set))
                    throw new InvalidOperationException("VulkanAtmosphereLuts: LUT descriptor allocation failed.");
            }
            return set;
        }

        private DescriptorSet AllocIblSet(DescriptorSetLayout layout)
        {
            if (!TryAllocIblSet(layout, out var set))
            {
                ResetIblPool();
                if (!TryAllocIblSet(layout, out set))
                    throw new InvalidOperationException("VulkanAtmosphereLuts: IBL descriptor allocation failed.");
            }
            return set;
        }

        private bool TryAllocLutSet(DescriptorSetLayout layout, out DescriptorSet set)
            => TryAllocFromPool(_lutPool, layout, out set);

        private bool TryAllocIblSet(DescriptorSetLayout layout, out DescriptorSet set)
            => TryAllocFromPool(_iblPool, layout, out set);

        private bool TryAllocFromPool(DescriptorPool pool, DescriptorSetLayout layout, out DescriptorSet set)
        {
            set = default;
            var dsl = layout;
            var alloc = new DescriptorSetAllocateInfo
            {
                SType = StructureType.DescriptorSetAllocateInfo,
                DescriptorPool = pool,
                DescriptorSetCount = 1,
                PSetLayouts = &dsl
            };
            Result res = _ctx.Vk.AllocateDescriptorSets(_ctx.Device, &alloc, out set);
            if (res != Result.Success || set.Handle == 0)
            {
                set = default;
                return false;
            }
            return true;
        }

        private void ResetLutPool()
        {
            if (_lutPool.Handle == 0) return;
            _ctx.Vk.ResetDescriptorPool(_ctx.Device, _lutPool, 0);
            InvalidateShDescriptors();
        }

        private void ResetIblPool()
        {
            if (_iblPool.Handle == 0) return;
            // Clear-sky specular bake only — must not touch LUT/SH descriptor sets.
            _ctx.Vk.ResetDescriptorPool(_ctx.Device, _iblPool, 0);
        }

        private void InvalidateShDescriptors()
        {
            _shDescriptorsReady = false;
            _skyShSet = default;
        }

        private void OneShot(Action<CommandBuffer> record)
        {
            var poolInfo = new CommandPoolCreateInfo
            {
                SType = StructureType.CommandPoolCreateInfo,
                QueueFamilyIndex = _ctx.QueueFamilyIndex,
                Flags = CommandPoolCreateFlags.TransientBit
            };
            _ctx.Vk.CreateCommandPool(_ctx.Device, &poolInfo, null, out var pool);
            var allocInfo = new CommandBufferAllocateInfo
            {
                SType = StructureType.CommandBufferAllocateInfo,
                CommandPool = pool,
                Level = CommandBufferLevel.Primary,
                CommandBufferCount = 1
            };
            _ctx.Vk.AllocateCommandBuffers(_ctx.Device, &allocInfo, out var cmd);
            var begin = new CommandBufferBeginInfo
            {
                SType = StructureType.CommandBufferBeginInfo,
                Flags = CommandBufferUsageFlags.OneTimeSubmitBit
            };
            _ctx.Vk.BeginCommandBuffer(cmd, &begin);
            record(cmd);
            _ctx.Vk.EndCommandBuffer(cmd);
            var submit = new SubmitInfo
            {
                SType = StructureType.SubmitInfo,
                CommandBufferCount = 1,
                PCommandBuffers = &cmd
            };
            lock (_ctx.QueueLock)
            {
                _ctx.Vk.QueueSubmit(_ctx.Queue, 1, &submit, default);
                _ctx.Vk.QueueWaitIdle(_ctx.Queue);
            }
            _ctx.Vk.DestroyCommandPool(_ctx.Device, pool, null);
        }

        private static void Transition(Vk vk, CommandBuffer cmd, Image image, ImageLayout oldL, ImageLayout newL, uint mips, uint layers)
        {
            AccessFlags src = 0, dst = 0;
            PipelineStageFlags srcStage = PipelineStageFlags.TopOfPipeBit;
            PipelineStageFlags dstStage = PipelineStageFlags.BottomOfPipeBit;
            if (newL == ImageLayout.General)
            {
                dst = AccessFlags.ShaderWriteBit;
                dstStage = PipelineStageFlags.ComputeShaderBit;
            }
            else if (newL == ImageLayout.ShaderReadOnlyOptimal)
            {
                src = AccessFlags.ShaderWriteBit;
                dst = AccessFlags.ShaderReadBit;
                srcStage = PipelineStageFlags.ComputeShaderBit;
                dstStage = PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.FragmentShaderBit;
            }
            var barrier = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = oldL,
                NewLayout = newL,
                Image = image,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, mips, 0, layers),
                SrcAccessMask = src,
                DstAccessMask = dst
            };
            vk.CmdPipelineBarrier(cmd, srcStage, dstStage, 0, 0, null, 0, null, 1, &barrier);
        }

        private void BakeTransmittance()
        {
            var set = AllocLutSet(_transmittanceLayout);
            var img = new DescriptorImageInfo
            {
                ImageView = Transmittance!.ImageView,
                ImageLayout = ImageLayout.General
            };
            var write = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = set,
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageImage,
                PImageInfo = &img
            };
            _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 1, &write, 0, null);

            OneShot(cmd =>
            {
                Transition(_ctx.Vk, cmd, Transmittance.Handle, ImageLayout.Undefined, ImageLayout.General, 1, 1);
                var ds = set;
                _ctx.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _transmittancePipeline);
                _ctx.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _transmittancePipeLayout, 0, 1, &ds, 0, null);
                _ctx.Vk.CmdDispatch(cmd, (TransmittanceWidth + 7) / 8, (TransmittanceHeight + 7) / 8, 1);
                Transition(_ctx.Vk, cmd, Transmittance.Handle, ImageLayout.General, ImageLayout.ShaderReadOnlyOptimal, 1, 1);
            });
        }

        private void BakeMultiScatter()
        {
            var set = AllocLutSet(_multiScatterLayout);
            var imgs = stackalloc DescriptorImageInfo[2];
            imgs[0] = new DescriptorImageInfo
            {
                Sampler = _sampler,
                ImageView = Transmittance!.ImageView,
                ImageLayout = ImageLayout.ShaderReadOnlyOptimal
            };
            imgs[1] = new DescriptorImageInfo
            {
                ImageView = MultiScatter!.ImageView,
                ImageLayout = ImageLayout.General
            };
            var writes = stackalloc WriteDescriptorSet[2];
            writes[0] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = set,
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &imgs[0]
            };
            writes[1] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = set,
                DstBinding = 1,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageImage,
                PImageInfo = &imgs[1]
            };
            _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 2, writes, 0, null);

            OneShot(cmd =>
            {
                Transition(_ctx.Vk, cmd, MultiScatter.Handle, ImageLayout.Undefined, ImageLayout.General, 1, 1);
                var ds = set;
                _ctx.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _multiScatterPipeline);
                _ctx.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _multiScatterPipeLayout, 0, 1, &ds, 0, null);
                _ctx.Vk.CmdDispatch(cmd, (MultiScatterSize + 7) / 8, (MultiScatterSize + 7) / 8, 1);
                Transition(_ctx.Vk, cmd, MultiScatter.Handle, ImageLayout.General, ImageLayout.ShaderReadOnlyOptimal, 1, 1);
            });
        }

        /// <summary>
        /// Record clear-sky → SH L2 into an existing command buffer (async compute or graphics).
        /// No QueueWaitIdle — caller owns submit/sync. Deferred evaluates SH in-shader.
        /// </summary>
        public void RecordSkyDiffuseSh(CommandBuffer cmd, in PbrSkyAstronomy.CelestialState celestial)
        {
            EnsureLuts();
            EnsureShDescriptors();

            var push = new SkyCubePush
            {
                SunDir = celestial.SunDir,
                SunIntensity = Math.Max(celestial.SunLightIntensity / 4.5f, celestial.SunElevation > -0.05f ? 0.35f : 0f),
                MoonDir = celestial.MoonDir,
                MoonIntensity = celestial.MoonElevation > 0f
                    ? Math.Max(celestial.MoonLightIntensity * 4f, 0.3f)
                    : 0f,
                MoonTint = celestial.MoonLightColor,
                MoonPhase = celestial.MoonPhase,
                NightFactor = celestial.NightFactor,
                StarSeed = 16f,
                Pad0 = 0f,
                Pad1 = 0f
            };

            var shSet = _skyShSet;
            _ctx.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _skyShPipeline);
            _ctx.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _skyShPipeLayout, 0, 1, &shSet, 0, null);
            _ctx.Vk.CmdPushConstants(cmd, _skyShPipeLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(SkyCubePush), &push);
            _ctx.Vk.CmdDispatch(cmd, 1, 1, 1);

            // Compute-only queue: dstStageMask must not include FRAGMENT_SHADER.
            // Graphics already waits on the compute timeline at FragmentShader for SH visibility.
            var bufBarrier = new BufferMemoryBarrier
            {
                SType = StructureType.BufferMemoryBarrier,
                SrcAccessMask = AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Buffer = _shBuffer,
                Offset = 0,
                Size = SkyShBufferBytesConst
            };
            _ctx.Vk.CmdPipelineBarrier(cmd,
                PipelineStageFlags.ComputeShaderBit,
                PipelineStageFlags.ComputeShaderBit,
                0, 0, null, 1, &bufBarrier, 0, null);

            SkyShReady = true;
        }

        /// <summary>
        /// Clear-sky env cubemap for specular prefilter (IBL-safe: no stars, hot-pixel clamp).
        /// Does not include volumetric clouds — those stay display/AO only.
        /// </summary>
        public VulkanTexture BakeEnvCubemap(in PbrSkyAstronomy.CelestialState celestial)
        {
            EnsureLuts();
            ResetIblPool();

            EnvCube?.Dispose();
            EnvCube = CreateEnvCube(EnvCubeSize);

            var storageViewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = EnvCube.Handle,
                ViewType = ImageViewType.Type2DArray,
                Format = Format.R16G16B16A16Sfloat,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 6)
            };
            _ctx.Vk.CreateImageView(_ctx.Device, &storageViewInfo, null, out var storageView);

            var set = AllocIblSet(_skyCubeLayout);
            var imgs = stackalloc DescriptorImageInfo[3];
            imgs[0] = new DescriptorImageInfo
            {
                Sampler = _sampler,
                ImageView = Transmittance!.ImageView,
                ImageLayout = ImageLayout.ShaderReadOnlyOptimal
            };
            imgs[1] = new DescriptorImageInfo
            {
                Sampler = _sampler,
                ImageView = MultiScatter!.ImageView,
                ImageLayout = ImageLayout.ShaderReadOnlyOptimal
            };
            imgs[2] = new DescriptorImageInfo
            {
                ImageView = storageView,
                ImageLayout = ImageLayout.General
            };
            var writes = stackalloc WriteDescriptorSet[3];
            writes[0] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = set,
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &imgs[0]
            };
            writes[1] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = set,
                DstBinding = 1,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &imgs[1]
            };
            writes[2] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = set,
                DstBinding = 2,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageImage,
                PImageInfo = &imgs[2]
            };
            _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 3, writes, 0, null);

            var push = new SkyCubePush
            {
                SunDir = celestial.SunDir,
                SunIntensity = Math.Max(celestial.SunLightIntensity / 4.5f, celestial.SunElevation > -0.05f ? 0.35f : 0f),
                MoonDir = celestial.MoonDir,
                MoonIntensity = celestial.MoonElevation > 0f
                    ? Math.Max(celestial.MoonLightIntensity * 4f, 0.3f)
                    : 0f,
                MoonTint = celestial.MoonLightColor,
                MoonPhase = celestial.MoonPhase,
                NightFactor = celestial.NightFactor,
                StarSeed = PbrSkySettings.StarSeed,
                Pad0 = 1f, // IBL-safe: skip stars + clamp
                Pad1 = 0f
            };

            {
                var poolInfo = new CommandPoolCreateInfo
                {
                    SType = StructureType.CommandPoolCreateInfo,
                    QueueFamilyIndex = _ctx.QueueFamilyIndex,
                    Flags = CommandPoolCreateFlags.TransientBit
                };
                _ctx.Vk.CreateCommandPool(_ctx.Device, &poolInfo, null, out var pool);
                var allocInfo = new CommandBufferAllocateInfo
                {
                    SType = StructureType.CommandBufferAllocateInfo,
                    CommandPool = pool,
                    Level = CommandBufferLevel.Primary,
                    CommandBufferCount = 1
                };
                _ctx.Vk.AllocateCommandBuffers(_ctx.Device, &allocInfo, out var cmd);
                var begin = new CommandBufferBeginInfo
                {
                    SType = StructureType.CommandBufferBeginInfo,
                    Flags = CommandBufferUsageFlags.OneTimeSubmitBit
                };
                _ctx.Vk.BeginCommandBuffer(cmd, &begin);
                Transition(_ctx.Vk, cmd, EnvCube.Handle, ImageLayout.Undefined, ImageLayout.General, 1, 6);
                var ds = set;
                _ctx.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _skyCubePipeline);
                _ctx.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _skyCubePipeLayout, 0, 1, &ds, 0, null);
                _ctx.Vk.CmdPushConstants(cmd, _skyCubePipeLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(SkyCubePush), &push);
                uint gx = (EnvCubeSize + 7) / 8;
                _ctx.Vk.CmdDispatch(cmd, gx, gx, 6);
                _ctx.Vk.EndCommandBuffer(cmd);
                var submit = new SubmitInfo
                {
                    SType = StructureType.SubmitInfo,
                    CommandBufferCount = 1,
                    PCommandBuffers = &cmd
                };
                lock (_ctx.QueueLock)
                {
                    _ctx.Vk.QueueSubmit(_ctx.Queue, 1, &submit, default);
                    _ctx.Vk.QueueWaitIdle(_ctx.Queue);
                }
                _ctx.Vk.DestroyCommandPool(_ctx.Device, pool, null);
            }

            _ctx.Vk.DestroyImageView(_ctx.Device, storageView, null);
            IBLProcessor.GenerateCubeMipmapsPublic(EnvCube);
            return EnvCube;
        }

        public void Dispose()
        {
            InvalidateShDescriptors();
            Transmittance?.Dispose();
            MultiScatter?.Dispose();
            EnvCube?.Dispose();
            Transmittance = null;
            MultiScatter = null;
            EnvCube = null;
            LutsReady = false;
            SkyShReady = false;

            if (_shBuffer.Handle != 0)
            {
                _ctx.Vk.DestroyBuffer(_ctx.Device, _shBuffer, null);
                _shBuffer = default;
            }
            if (_shMemory.Handle != 0)
            {
                Virtual3D.Core.ResourceLoadTrace.ReleaseDeviceMemory(_shMemory.Handle);
                _ctx.Vk.FreeMemory(_ctx.Device, _shMemory, null);
                _shMemory = default;
            }

            if (_transmittancePipeline.Handle != 0) _ctx.Vk.DestroyPipeline(_ctx.Device, _transmittancePipeline, null);
            if (_multiScatterPipeline.Handle != 0) _ctx.Vk.DestroyPipeline(_ctx.Device, _multiScatterPipeline, null);
            if (_skyCubePipeline.Handle != 0) _ctx.Vk.DestroyPipeline(_ctx.Device, _skyCubePipeline, null);
            if (_skyShPipeline.Handle != 0) _ctx.Vk.DestroyPipeline(_ctx.Device, _skyShPipeline, null);
            if (_transmittancePipeLayout.Handle != 0) _ctx.Vk.DestroyPipelineLayout(_ctx.Device, _transmittancePipeLayout, null);
            if (_multiScatterPipeLayout.Handle != 0) _ctx.Vk.DestroyPipelineLayout(_ctx.Device, _multiScatterPipeLayout, null);
            if (_skyCubePipeLayout.Handle != 0) _ctx.Vk.DestroyPipelineLayout(_ctx.Device, _skyCubePipeLayout, null);
            if (_skyShPipeLayout.Handle != 0) _ctx.Vk.DestroyPipelineLayout(_ctx.Device, _skyShPipeLayout, null);
            if (_transmittanceLayout.Handle != 0) _ctx.Vk.DestroyDescriptorSetLayout(_ctx.Device, _transmittanceLayout, null);
            if (_multiScatterLayout.Handle != 0) _ctx.Vk.DestroyDescriptorSetLayout(_ctx.Device, _multiScatterLayout, null);
            if (_skyCubeLayout.Handle != 0) _ctx.Vk.DestroyDescriptorSetLayout(_ctx.Device, _skyCubeLayout, null);
            if (_skyShLayout.Handle != 0) _ctx.Vk.DestroyDescriptorSetLayout(_ctx.Device, _skyShLayout, null);
            if (_lutPool.Handle != 0) _ctx.Vk.DestroyDescriptorPool(_ctx.Device, _lutPool, null);
            if (_iblPool.Handle != 0) _ctx.Vk.DestroyDescriptorPool(_ctx.Device, _iblPool, null);
        }
    }
}
