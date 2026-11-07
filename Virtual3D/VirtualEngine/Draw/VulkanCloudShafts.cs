using System;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Virtual3D.Vulkan;

namespace Virtual3D.Draw
{
    /// <summary>
    /// True volumetric light shafts through cloud gaps: a per-pixel forward
    /// raymarch through open air, sampling the existing cloud shadow cookie
    /// (a real light-space transmittance map baked from the actual cloud
    /// density volume) at each 3D sample point. Because the shaft signal comes
    /// from the same density-derived cookie that shapes the visible clouds,
    /// there is no separate 2D screen-space proxy to misalign, and no
    /// temporal accumulation of a mask to ghost.
    /// </summary>
    public unsafe sealed class VulkanCloudShafts : IDisposable
    {
        private const int ScaleDiv = 2;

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

        private Image _marchImage;
        private DeviceMemory _marchMemory;
        private ImageView _marchView;
        private Sampler _sampler;
        private int _shaftW;
        private int _shaftH;

        [StructLayout(LayoutKind.Sequential, Size = 192)]
        private struct MarchPush
        {
            public Matrix4 InvView;
            public Matrix4 InvProj;
            public Vector4 CamNear;     // xyz cam pos, w near
            public Vector4 SunDirFar;   // xyz sun dir toward sun, w max march distance
            public Vector4 SunColorInt; // rgb sun color, a intensity
            public Vector4 Params;      // x cookie contrast, y phase g, z haze sigma, w unused
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ResolvePush
        {
            public Vector2 Resolution;
            public float Near;
            public float Far;
        }

        public VulkanCloudShafts(VulkanRTContext ctx)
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
                Console.WriteLine($"[CloudShafts] Init failed: {ex.Message}");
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
            sizes[1] = new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, DescriptorCount = 8 };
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

        private static DescriptorSetLayoutBinding Bind(uint binding, DescriptorType type) => new()
        {
            Binding = binding,
            DescriptorType = type,
            DescriptorCount = 1,
            StageFlags = ShaderStageFlags.ComputeBit
        };

        private void CreateLocalLayouts()
        {
            var m0 = stackalloc DescriptorSetLayoutBinding[2];
            m0[0] = Bind(0, DescriptorType.StorageImage);
            m0[1] = Bind(1, DescriptorType.CombinedImageSampler);
            _marchSetLayout = CreateSetLayout(m0, 2);

            var r0 = stackalloc DescriptorSetLayoutBinding[3];
            r0[0] = Bind(0, DescriptorType.StorageImage);
            r0[1] = Bind(1, DescriptorType.CombinedImageSampler);
            r0[2] = Bind(2, DescriptorType.CombinedImageSampler);
            _resolveSetLayout = CreateSetLayout(r0, 3);
        }

        /// <summary>
        /// <paramref name="shadowSetLayout"/> is the shared shadow descriptor set layout
        /// (bindings 8/9 hold the cloud shadow cookie + params, already populated every
        /// frame by UpdateCloudShadowDescriptors regardless of this pass).
        /// </summary>
        public void FinishPipelines(DescriptorSetLayout shadowSetLayout)
        {
            if (!_ready || _pipelinesFinished)
                return;
            if (shadowSetLayout.Handle == 0)
                return;

            CreateMarchPipe(shadowSetLayout);
            CreateSimplePipe(ref _resolvePipeLayout, ref _resolvePipeline, _resolveSetLayout,
                (uint)sizeof(ResolvePush), "cloud_shaft_resolve.comp.spv");

            _marchSet = AllocSet(_marchSetLayout);
            _resolveSet = AllocSet(_resolveSetLayout);
            _pipelinesFinished = true;
            Console.WriteLine("[CloudShafts] Ready (volumetric raymarch via cloud shadow cookie).");
        }

        private void CreateMarchPipe(DescriptorSetLayout shadowSetLayout)
        {
            var sets = stackalloc DescriptorSetLayout[2] { _marchSetLayout, shadowSetLayout };
            var plInfo = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 2,
                PSetLayouts = sets
            };
            var push = new PushConstantRange
            {
                StageFlags = ShaderStageFlags.ComputeBit,
                Offset = 0,
                Size = (uint)sizeof(MarchPush)
            };
            plInfo.PushConstantRangeCount = 1;
            plInfo.PPushConstantRanges = &push;
            _ctx.Vk.CreatePipelineLayout(_ctx.Device, &plInfo, null, out _marchPipeLayout);
            _marchPipeline = CreateCompute("cloud_shaft_march.comp.spv", _marchPipeLayout);
        }

        private void CreateSimplePipe(ref PipelineLayout layout, ref Pipeline pipeline, DescriptorSetLayout dsl, uint pushSize, string shader)
        {
            var dslLocal = dsl;
            var plInfo = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 1,
                PSetLayouts = &dslLocal
            };
            var push = new PushConstantRange
            {
                StageFlags = ShaderStageFlags.ComputeBit,
                Offset = 0,
                Size = pushSize
            };
            plInfo.PushConstantRangeCount = 1;
            plInfo.PPushConstantRanges = &push;
            _ctx.Vk.CreatePipelineLayout(_ctx.Device, &plInfo, null, out layout);
            pipeline = CreateCompute(shader, layout);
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

        private void DestroyOne(ref ImageView view, ref Image image, ref DeviceMemory mem)
        {
            if (view.Handle != 0) { _ctx.Vk.DestroyImageView(_ctx.Device, view, null); view = default; }
            if (image.Handle != 0) { _ctx.Vk.DestroyImage(_ctx.Device, image, null); image = default; }
            if (mem.Handle != 0) { Virtual3D.Core.ResourceLoadTrace.ReleaseDeviceMemory(mem.Handle); _ctx.Vk.FreeMemory(_ctx.Device, mem, null); mem = default; }
        }

        private void DestroyShaftTargets()
        {
            DestroyOne(ref _marchView, ref _marchImage, ref _marchMemory);
            _shaftW = _shaftH = 0;
        }

        private void CreateTarget(out Image image, out DeviceMemory memory, out ImageView view, int w, int h)
        {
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
            _ctx.Vk.CreateImage(_ctx.Device, &imgInfo, null, out image);
            _ctx.Vk.GetImageMemoryRequirements(_ctx.Device, image, out var memReq);
            var alloc = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                AllocationSize = memReq.Size,
                MemoryTypeIndex = FindMemoryType(memReq.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
            };
            _ctx.Vk.AllocateMemory(_ctx.Device, &alloc, null, out memory);
            Virtual3D.Core.ResourceLoadTrace.NoteDeviceMemory(memory.Handle, (long)alloc.AllocationSize, "cloud.shafts");
            _ctx.Vk.BindImageMemory(_ctx.Device, image, memory, 0);
            var viewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = image,
                ViewType = ImageViewType.Type2D,
                Format = Format.R16G16B16A16Sfloat,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };
            _ctx.Vk.CreateImageView(_ctx.Device, &viewInfo, null, out view);
        }

        private void EnsureShaftTargets(int fullW, int fullH)
        {
            int w = Math.Max(1, fullW / ScaleDiv);
            int h = Math.Max(1, fullH / ScaleDiv);
            if (_marchImage.Handle != 0 && _shaftW == w && _shaftH == h)
                return;

            DestroyShaftTargets();
            _shaftW = w;
            _shaftH = h;
            CreateTarget(out _marchImage, out _marchMemory, out _marchView, w, h);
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
            throw new Exception("CloudShafts: no memory type");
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

        private void WriteStorage(DescriptorSet set, uint binding, ImageView view)
        {
            var img = new DescriptorImageInfo { ImageView = view, ImageLayout = ImageLayout.General };
            var write = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = set,
                DstBinding = binding,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageImage,
                PImageInfo = &img
            };
            _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 1, &write, 0, null);
        }

        private void WriteSampled(DescriptorSet set, uint binding, ImageView view, ImageLayout layout)
        {
            var img = new DescriptorImageInfo
            {
                Sampler = _sampler,
                ImageView = view,
                ImageLayout = layout
            };
            var write = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = set,
                DstBinding = binding,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &img
            };
            _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 1, &write, 0, null);
        }

        public void Record(
            CommandBuffer cmd,
            DescriptorSet shadowSet,
            ImageView hdrView,
            ImageView linearDepthView,
            Matrix4 invView,
            Matrix4 invProj,
            Vector3 camPos,
            float nearPlane,
            float farPlane,
            Vector3 sunDirToward,
            Vector3 sunColor,
            float intensity,
            float cookieContrast,
            float phaseG,
            float hazeSigma,
            float maxMarchDistance,
            int renderWidth,
            int renderHeight)
        {
            if (!Ready || intensity < 1e-4f)
                return;
            if (shadowSet.Handle == 0 || hdrView.Handle == 0 || linearDepthView.Handle == 0)
                return;
            if (renderWidth <= 0 || renderHeight <= 0)
                return;

            EnsureShaftTargets(renderWidth, renderHeight);
            if (_marchView.Handle == 0)
                return;

            Transition(_ctx, cmd, _marchImage, ImageLayout.Undefined, ImageLayout.General);
            WriteStorage(_marchSet, 0, _marchView);
            WriteSampled(_marchSet, 1, linearDepthView, ImageLayout.General);

            var marchPush = new MarchPush
            {
                InvView = invView,
                InvProj = invProj,
                CamNear = new Vector4(camPos, nearPlane),
                SunDirFar = new Vector4(sunDirToward, Math.Max(maxMarchDistance, 100f)),
                SunColorInt = new Vector4(sunColor, intensity),
                Params = new Vector4(Math.Max(cookieContrast, 1f), Math.Clamp(phaseG, 0f, 0.95f), Math.Max(hazeSigma, 0f), 0f)
            };

            var sets = stackalloc DescriptorSet[2] { _marchSet, shadowSet };
            _ctx.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _marchPipeline);
            _ctx.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _marchPipeLayout, 0, 2, sets, 0, null);
            _ctx.Vk.CmdPushConstants(cmd, _marchPipeLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(MarchPush), &marchPush);
            _ctx.Vk.CmdDispatch(cmd, ((uint)_shaftW + 7u) / 8u, ((uint)_shaftH + 7u) / 8u, 1);
            Transition(_ctx, cmd, _marchImage, ImageLayout.General, ImageLayout.ShaderReadOnlyOptimal);

            WriteStorage(_resolveSet, 0, hdrView);
            WriteSampled(_resolveSet, 1, _marchView, ImageLayout.ShaderReadOnlyOptimal);
            WriteSampled(_resolveSet, 2, linearDepthView, ImageLayout.General);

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
            DestroyShaftTargets();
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
