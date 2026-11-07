using System;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Virtual3D.Vulkan;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Crepuscular rays via quarter-res world-space march (CSM × cloud cookie).
    /// Off-screen sun works; no epipolar fan (that path produced hard wedge artifacts).
    /// Point/spot froxel volumetrics are untouched.
    /// </summary>
    public unsafe sealed class VulkanEpipolarShafts : IDisposable
    {
        private const int ScaleDiv = 4;

        private readonly VulkanRTContext _ctx;
        private bool _ready;
        private bool _pipelinesFinished;

        private DescriptorPool _pool;
        private DescriptorSetLayout _marchSetLayout;
        private DescriptorSetLayout _resolveSetLayout;
        private PipelineLayout _marchPipeLayout;
        private PipelineLayout _resolvePipeLayout;
        private Pipeline _marchPipeline;
        private Pipeline _resolvePipeline;
        private DescriptorSet _marchSet;
        private DescriptorSet _resolveSet;

        private Image _shaftImage;
        private DeviceMemory _shaftMemory;
        private ImageView _shaftView;
        private Sampler _sampler;
        private int _shaftW;
        private int _shaftH;

        [StructLayout(LayoutKind.Sequential, Size = 208)]
        private struct MarchPushPacked
        {
            public Matrix4 InvView;
            public Matrix4 InvProj;
            public Vector4 CamNear;
            public Vector4 SunVolFar;
            public Vector4 SunColorInt;
            public Vector4 Params;
            public int ShadowMapIdx;
            public int Pad0;
            public int Pad1;
            public int Pad2;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ResolvePush
        {
            public Vector2 Resolution;
            public float Near;
            public float Far;
        }

        public VulkanEpipolarShafts(VulkanRTContext ctx)
        {
            _ctx = ctx;
            try
            {
                CreateSampler();
                CreatePool();
                CreateLocalLayouts();
                _ready = true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[EpipolarShafts] Init failed: {ex.Message}");
                _ready = false;
            }
        }

        public bool Ready => _ready && _pipelinesFinished;

        private void CreateSampler()
        {
            var info = new SamplerCreateInfo
            {
                SType = StructureType.SamplerCreateInfo,
                MagFilter = Filter.Linear,
                MinFilter = Filter.Linear,
                AddressModeU = SamplerAddressMode.ClampToEdge,
                AddressModeV = SamplerAddressMode.ClampToEdge,
                AddressModeW = SamplerAddressMode.ClampToEdge,
                MaxLod = 1
            };
            _ctx.Vk.CreateSampler(_ctx.Device, &info, null, out _sampler);
        }

        private void CreatePool()
        {
            var sizes = stackalloc DescriptorPoolSize[2];
            sizes[0] = new DescriptorPoolSize { Type = DescriptorType.StorageImage, DescriptorCount = 8 };
            sizes[1] = new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, DescriptorCount = 16 };
            var info = new DescriptorPoolCreateInfo
            {
                SType = StructureType.DescriptorPoolCreateInfo,
                MaxSets = 8,
                PoolSizeCount = 2,
                PPoolSizes = sizes
            };
            _ctx.Vk.CreateDescriptorPool(_ctx.Device, &info, null, out _pool);
        }

        private DescriptorSetLayout CreateSetLayout(DescriptorSetLayoutBinding* binds, uint count)
        {
            var info = new DescriptorSetLayoutCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount = count,
                PBindings = binds
            };
            _ctx.Vk.CreateDescriptorSetLayout(_ctx.Device, &info, null, out var layout);
            return layout;
        }

        private void CreateLocalLayouts()
        {
            var m0 = stackalloc DescriptorSetLayoutBinding[2];
            m0[0] = new DescriptorSetLayoutBinding
            {
                Binding = 0,
                DescriptorType = DescriptorType.StorageImage,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.ComputeBit
            };
            m0[1] = new DescriptorSetLayoutBinding
            {
                Binding = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.ComputeBit
            };
            _marchSetLayout = CreateSetLayout(m0, 2);

            var r0 = stackalloc DescriptorSetLayoutBinding[3];
            r0[0] = new DescriptorSetLayoutBinding
            {
                Binding = 0,
                DescriptorType = DescriptorType.StorageImage,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.ComputeBit
            };
            r0[1] = new DescriptorSetLayoutBinding
            {
                Binding = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.ComputeBit
            };
            r0[2] = new DescriptorSetLayoutBinding
            {
                Binding = 2,
                DescriptorType = DescriptorType.CombinedImageSampler,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.ComputeBit
            };
            _resolveSetLayout = CreateSetLayout(r0, 3);
        }

        public void FinishPipelines(DescriptorSetLayout shadowSetLayout)
        {
            if (!_ready || _pipelinesFinished)
                return;

            var marchSets = stackalloc DescriptorSetLayout[2] { _marchSetLayout, shadowSetLayout };
            var marchPlInfo = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 2,
                PSetLayouts = marchSets
            };
            var marchPush = new PushConstantRange
            {
                StageFlags = ShaderStageFlags.ComputeBit,
                Offset = 0,
                Size = (uint)sizeof(MarchPushPacked)
            };
            marchPlInfo.PushConstantRangeCount = 1;
            marchPlInfo.PPushConstantRanges = &marchPush;
            _ctx.Vk.CreatePipelineLayout(_ctx.Device, &marchPlInfo, null, out _marchPipeLayout);
            _marchPipeline = CreateCompute("epipolar_shaft_march.comp.spv", _marchPipeLayout);

            var resolveDsl = _resolveSetLayout;
            var resolvePlInfo = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 1,
                PSetLayouts = &resolveDsl
            };
            var resolvePush = new PushConstantRange
            {
                StageFlags = ShaderStageFlags.ComputeBit,
                Offset = 0,
                Size = (uint)sizeof(ResolvePush)
            };
            resolvePlInfo.PushConstantRangeCount = 1;
            resolvePlInfo.PPushConstantRanges = &resolvePush;
            _ctx.Vk.CreatePipelineLayout(_ctx.Device, &resolvePlInfo, null, out _resolvePipeLayout);
            _resolvePipeline = CreateCompute("epipolar_shaft_resolve.comp.spv", _resolvePipeLayout);

            _marchSet = AllocSet(_marchSetLayout);
            _resolveSet = AllocSet(_resolveSetLayout);
            _pipelinesFinished = true;
            Console.WriteLine("[EpipolarShafts] Ready (quarter-res CSM × cookie march; off-screen sun OK).");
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

        private DescriptorSet AllocSet(DescriptorSetLayout layout)
        {
            var dsl = layout;
            var info = new DescriptorSetAllocateInfo
            {
                SType = StructureType.DescriptorSetAllocateInfo,
                DescriptorPool = _pool,
                DescriptorSetCount = 1,
                PSetLayouts = &dsl
            };
            DescriptorSet set;
            _ctx.Vk.AllocateDescriptorSets(_ctx.Device, &info, &set);
            return set;
        }

        private void DestroyShaftTarget()
        {
            if (_shaftView.Handle != 0) { _ctx.Vk.DestroyImageView(_ctx.Device, _shaftView, null); _shaftView = default; }
            if (_shaftImage.Handle != 0) { _ctx.Vk.DestroyImage(_ctx.Device, _shaftImage, null); _shaftImage = default; }
            if (_shaftMemory.Handle != 0) { Virtual3D.Core.ResourceLoadTrace.ReleaseDeviceMemory(_shaftMemory.Handle); _ctx.Vk.FreeMemory(_ctx.Device, _shaftMemory, null); _shaftMemory = default; }
            _shaftW = _shaftH = 0;
        }

        private void EnsureShaftTarget(int fullW, int fullH)
        {
            int w = Math.Max(1, fullW / ScaleDiv);
            int h = Math.Max(1, fullH / ScaleDiv);
            if (_shaftImage.Handle != 0 && _shaftW == w && _shaftH == h)
                return;

            DestroyShaftTarget();
            _shaftW = w;
            _shaftH = h;

            var imgInfo = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                ImageType = ImageType.Type2D,
                Format = Format.R16G16B16A16Sfloat,
                Extent = new Extent3D((uint)w, (uint)h, 1),
                MipLevels = 1,
                ArrayLayers = 1,
                Samples = SampleCountFlags.Count1Bit,
                Tiling = ImageTiling.Optimal,
                Usage = ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit,
                InitialLayout = ImageLayout.Undefined
            };
            _ctx.Vk.CreateImage(_ctx.Device, &imgInfo, null, out _shaftImage);
            _ctx.Vk.GetImageMemoryRequirements(_ctx.Device, _shaftImage, out var memReq);
            var alloc = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                AllocationSize = memReq.Size,
                MemoryTypeIndex = FindMemoryType(memReq.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
            };
            _ctx.Vk.AllocateMemory(_ctx.Device, &alloc, null, out _shaftMemory);
            Virtual3D.Core.ResourceLoadTrace.NoteDeviceMemory(_shaftMemory.Handle, (long)alloc.AllocationSize, "epipolar.shafts");
            _ctx.Vk.BindImageMemory(_ctx.Device, _shaftImage, _shaftMemory, 0);

            var viewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = _shaftImage,
                ViewType = ImageViewType.Type2D,
                Format = Format.R16G16B16A16Sfloat,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };
            _ctx.Vk.CreateImageView(_ctx.Device, &viewInfo, null, out _shaftView);
        }

        private uint FindMemoryType(uint typeBits, MemoryPropertyFlags flags)
        {
            _ctx.Vk.GetPhysicalDeviceMemoryProperties(_ctx.PhysicalDevice, out var props);
            for (uint i = 0; i < props.MemoryTypeCount; i++)
            {
                if ((typeBits & (1u << (int)i)) != 0 &&
                    (props.MemoryTypes[(int)i].PropertyFlags & flags) == flags)
                    return i;
            }
            throw new Exception("EpipolarShafts: no memory type");
        }

        private static void Transition(
            VulkanRTContext ctx, CommandBuffer cmd, Image image,
            ImageLayout oldLayout, ImageLayout newLayout)
        {
            var barrier = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = oldLayout,
                NewLayout = newLayout,
                Image = image,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                SrcAccessMask = AccessFlags.ShaderWriteBit | AccessFlags.ShaderReadBit,
                DstAccessMask = AccessFlags.ShaderWriteBit | AccessFlags.ShaderReadBit
            };
            ctx.Vk.CmdPipelineBarrier(cmd,
                PipelineStageFlags.ComputeShaderBit,
                PipelineStageFlags.ComputeShaderBit,
                0, 0, null, 0, null, 1, &barrier);
        }

        public void Record(
            CommandBuffer cmd,
            DescriptorSet shadowSet,
            ImageView hdrView,
            ImageView linearDepthView,
            Matrix4 invView,
            Matrix4 invProj,
            Matrix4 view,
            Matrix4 vulkanProj,
            Vector3 camPos,
            float nearPlane,
            float farPlane,
            Vector3 sunDirToward,
            Vector3 sunColor,
            float intensity,
            float volFar,
            int sunShadowMapIdx,
            int renderWidth,
            int renderHeight)
        {
            if (!Ready || intensity < 1e-4f)
                return;
            if (shadowSet.Handle == 0 || hdrView.Handle == 0 || linearDepthView.Handle == 0)
                return;
            if (renderWidth <= 0 || renderHeight <= 0)
                return;

            EnsureShaftTarget(renderWidth, renderHeight);
            if (_shaftView.Handle == 0)
                return;

            Transition(_ctx, cmd, _shaftImage, ImageLayout.Undefined, ImageLayout.General);

            var marchImgs = stackalloc DescriptorImageInfo[2];
            marchImgs[0] = new DescriptorImageInfo { ImageView = _shaftView, ImageLayout = ImageLayout.General };
            marchImgs[1] = new DescriptorImageInfo
            {
                Sampler = _sampler,
                ImageView = linearDepthView,
                ImageLayout = ImageLayout.General
            };
            var marchWrites = stackalloc WriteDescriptorSet[2];
            marchWrites[0] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _marchSet,
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageImage,
                PImageInfo = &marchImgs[0]
            };
            marchWrites[1] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _marchSet,
                DstBinding = 1,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &marchImgs[1]
            };
            _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 2, marchWrites, 0, null);

            float marchFar = Math.Clamp(volFar, 400f, 900f);
            var marchPush = new MarchPushPacked
            {
                InvView = invView,
                InvProj = invProj,
                CamNear = new Vector4(camPos, nearPlane),
                SunVolFar = new Vector4(sunDirToward, marchFar),
                SunColorInt = new Vector4(sunColor, intensity),
                Params = new Vector4(0.0055f, 0.0035f, 0.60f, farPlane),
                ShadowMapIdx = sunShadowMapIdx
            };

            var sets = stackalloc DescriptorSet[2] { _marchSet, shadowSet };
            _ctx.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _marchPipeline);
            _ctx.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _marchPipeLayout, 0, 2, sets, 0, null);
            _ctx.Vk.CmdPushConstants(cmd, _marchPipeLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(MarchPushPacked), &marchPush);
            _ctx.Vk.CmdDispatch(cmd, ((uint)_shaftW + 7u) / 8u, ((uint)_shaftH + 7u) / 8u, 1);

            Transition(_ctx, cmd, _shaftImage, ImageLayout.General, ImageLayout.ShaderReadOnlyOptimal);

            var resImgs = stackalloc DescriptorImageInfo[3];
            resImgs[0] = new DescriptorImageInfo { ImageView = hdrView, ImageLayout = ImageLayout.General };
            resImgs[1] = new DescriptorImageInfo
            {
                Sampler = _sampler,
                ImageView = _shaftView,
                ImageLayout = ImageLayout.ShaderReadOnlyOptimal
            };
            resImgs[2] = new DescriptorImageInfo
            {
                Sampler = _sampler,
                ImageView = linearDepthView,
                ImageLayout = ImageLayout.General
            };
            var resWrites = stackalloc WriteDescriptorSet[3];
            resWrites[0] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _resolveSet,
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageImage,
                PImageInfo = &resImgs[0]
            };
            resWrites[1] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _resolveSet,
                DstBinding = 1,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &resImgs[1]
            };
            resWrites[2] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _resolveSet,
                DstBinding = 2,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &resImgs[2]
            };
            _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 3, resWrites, 0, null);

            var resolvePush = new ResolvePush
            {
                Resolution = new Vector2(renderWidth, renderHeight),
                Near = nearPlane,
                Far = farPlane
            };
            var rset = _resolveSet;
            _ctx.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _resolvePipeline);
            _ctx.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _resolvePipeLayout, 0, 1, &rset, 0, null);
            _ctx.Vk.CmdPushConstants(cmd, _resolvePipeLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(ResolvePush), &resolvePush);
            _ctx.Vk.CmdDispatch(cmd, ((uint)renderWidth + 7u) / 8u, ((uint)renderHeight + 7u) / 8u, 1);
        }

        public void Dispose()
        {
            DestroyShaftTarget();
            if (_marchPipeline.Handle != 0) _ctx.Vk.DestroyPipeline(_ctx.Device, _marchPipeline, null);
            if (_resolvePipeline.Handle != 0) _ctx.Vk.DestroyPipeline(_ctx.Device, _resolvePipeline, null);
            if (_marchPipeLayout.Handle != 0) _ctx.Vk.DestroyPipelineLayout(_ctx.Device, _marchPipeLayout, null);
            if (_resolvePipeLayout.Handle != 0) _ctx.Vk.DestroyPipelineLayout(_ctx.Device, _resolvePipeLayout, null);
            if (_marchSetLayout.Handle != 0) _ctx.Vk.DestroyDescriptorSetLayout(_ctx.Device, _marchSetLayout, null);
            if (_resolveSetLayout.Handle != 0) _ctx.Vk.DestroyDescriptorSetLayout(_ctx.Device, _resolveSetLayout, null);
            if (_pool.Handle != 0) _ctx.Vk.DestroyDescriptorPool(_ctx.Device, _pool, null);
            if (_sampler.Handle != 0) _ctx.Vk.DestroySampler(_ctx.Device, _sampler, null);
        }
    }
}
