using System;
using Silk.NET.Vulkan;
using VkFormat = Silk.NET.Vulkan.Format;

namespace Virtual3D.Graphics.Vulkan
{
    internal static class VulkanConversions
    {
        public static VkFormat ToVk(GPUFormat format) => format switch
        {
            GPUFormat.R8G8B8A8Unorm => VkFormat.R8G8B8A8Unorm,
            GPUFormat.B8G8R8A8Unorm => VkFormat.B8G8R8A8Unorm,
            GPUFormat.R16G16B16A16Sfloat => VkFormat.R16G16B16A16Sfloat,
            GPUFormat.R32G32B32A32Sfloat => VkFormat.R32G32B32A32Sfloat,
            GPUFormat.R32G32B32Sfloat => VkFormat.R32G32B32Sfloat,
            GPUFormat.R32G32Sfloat => VkFormat.R32G32Sfloat,
            GPUFormat.R32G32Uint => VkFormat.R32G32Uint,
            GPUFormat.R32Uint => VkFormat.R32Uint,
            GPUFormat.R32Sfloat => VkFormat.R32Sfloat,
            GPUFormat.R16Sfloat => VkFormat.R16Sfloat,
            GPUFormat.R16G16Sfloat => VkFormat.R16G16Sfloat,
            GPUFormat.R8Uint => VkFormat.R8Uint,
            GPUFormat.R8Unorm => VkFormat.R8Unorm,
            GPUFormat.A2B10G10R10UnormPack32 => VkFormat.A2B10G10R10UnormPack32,
            GPUFormat.R32G32B32A32Sint => VkFormat.R32G32B32A32Sint,
            GPUFormat.D32Sfloat => VkFormat.D32Sfloat,
            GPUFormat.D24UnormS8Uint => VkFormat.D24UnormS8Uint,
            _ => VkFormat.Undefined
        };

        public static GPUFormat FromVk(VkFormat format) => format switch
        {
            VkFormat.R8G8B8A8Unorm => GPUFormat.R8G8B8A8Unorm,
            VkFormat.B8G8R8A8Unorm => GPUFormat.B8G8R8A8Unorm,
            VkFormat.R16G16B16A16Sfloat => GPUFormat.R16G16B16A16Sfloat,
            VkFormat.R32G32B32A32Sfloat => GPUFormat.R32G32B32A32Sfloat,
            VkFormat.R32G32B32Sfloat => GPUFormat.R32G32B32Sfloat,
            VkFormat.R32G32Sfloat => GPUFormat.R32G32Sfloat,
            VkFormat.R32G32Uint => GPUFormat.R32G32Uint,
            VkFormat.R32Uint => GPUFormat.R32Uint,
            VkFormat.R32Sfloat => GPUFormat.R32Sfloat,
            VkFormat.R16Sfloat => GPUFormat.R16Sfloat,
            VkFormat.R16G16Sfloat => GPUFormat.R16G16Sfloat,
            VkFormat.R8Uint => GPUFormat.R8Uint,
            VkFormat.R8Unorm => GPUFormat.R8Unorm,
            VkFormat.A2B10G10R10UnormPack32 => GPUFormat.A2B10G10R10UnormPack32,
            VkFormat.R32G32B32A32Sint => GPUFormat.R32G32B32A32Sint,
            VkFormat.D32Sfloat => GPUFormat.D32Sfloat,
            VkFormat.D24UnormS8Uint => GPUFormat.D24UnormS8Uint,
            _ => GPUFormat.Undefined
        };

        public static BufferUsageFlags ToVk(GPUBufferUsageFlags usage)
        {
            BufferUsageFlags flags = 0;
            if ((usage & GPUBufferUsageFlags.Vertex) != 0) flags |= BufferUsageFlags.VertexBufferBit;
            if ((usage & GPUBufferUsageFlags.Index) != 0) flags |= BufferUsageFlags.IndexBufferBit;
            if ((usage & GPUBufferUsageFlags.Uniform) != 0) flags |= BufferUsageFlags.UniformBufferBit;
            if ((usage & GPUBufferUsageFlags.Storage) != 0) flags |= BufferUsageFlags.StorageBufferBit;
            if ((usage & GPUBufferUsageFlags.Indirect) != 0) flags |= BufferUsageFlags.IndirectBufferBit;
            if ((usage & GPUBufferUsageFlags.TransferSrc) != 0) flags |= BufferUsageFlags.TransferSrcBit;
            if ((usage & GPUBufferUsageFlags.TransferDst) != 0) flags |= BufferUsageFlags.TransferDstBit;
            if ((usage & GPUBufferUsageFlags.ShaderDeviceAddress) != 0) flags |= BufferUsageFlags.ShaderDeviceAddressBit;
            return flags;
        }

        public static GPUBufferUsageFlags FromLegacy(GPUBufferUsage usage) => usage switch
        {
            GPUBufferUsage.Vertex => GPUBufferUsageFlags.Vertex,
            GPUBufferUsage.Index => GPUBufferUsageFlags.Index,
            GPUBufferUsage.Uniform => GPUBufferUsageFlags.Uniform,
            GPUBufferUsage.Staging => GPUBufferUsageFlags.TransferSrc | GPUBufferUsageFlags.TransferDst,
            _ => GPUBufferUsageFlags.Vertex
        };

        public static ImageUsageFlags ToVk(TextureUsage usage)
        {
            ImageUsageFlags flags = 0;
            if ((usage & TextureUsage.Sampled) != 0) flags |= ImageUsageFlags.SampledBit;
            if ((usage & TextureUsage.Storage) != 0) flags |= ImageUsageFlags.StorageBit;
            if ((usage & TextureUsage.ColorAttachment) != 0) flags |= ImageUsageFlags.ColorAttachmentBit;
            if ((usage & TextureUsage.DepthStencil) != 0) flags |= ImageUsageFlags.DepthStencilAttachmentBit;
            if ((usage & TextureUsage.TransferSrc) != 0) flags |= ImageUsageFlags.TransferSrcBit;
            if ((usage & TextureUsage.TransferDst) != 0) flags |= ImageUsageFlags.TransferDstBit;
            if ((usage & TextureUsage.FragmentShadingRate) != 0) flags |= ImageUsageFlags.FragmentShadingRateAttachmentBitKhr;
            return flags;
        }

        public static ImageLayout ToVk(ResourceState state)
        {
            ImageLayout layout = state switch
            {
                ResourceState.Undefined => ImageLayout.Undefined,
                ResourceState.General => ImageLayout.General,
                ResourceState.ShaderRead => ImageLayout.ShaderReadOnlyOptimal,
                ResourceState.ShaderWrite => ImageLayout.General,
                ResourceState.ColorAttachment => ImageLayout.ColorAttachmentOptimal,
                ResourceState.DepthAttachment => ImageLayout.DepthStencilAttachmentOptimal,
                ResourceState.TransferSrc => ImageLayout.TransferSrcOptimal,
                ResourceState.TransferDst => ImageLayout.TransferDstOptimal,
                ResourceState.Present => ImageLayout.PresentSrcKhr,
                ResourceState.DepthRead => ImageLayout.DepthStencilReadOnlyOptimal,
                _ => ImageLayout.Undefined
            };
            // Match barrier endpoints when VK_KHR_unified_image_layouts is enabled.
            return Virtual3D.Vulkan.VulkanSync.NormalizeLayout(layout);
        }

        public static PipelineStageFlags2 ToVk(PipelineStageMask mask)
        {
            PipelineStageFlags2 flags = 0;
            if ((mask & PipelineStageMask.TopOfPipe) != 0) flags |= PipelineStageFlags2.TopOfPipeBit;
            if ((mask & PipelineStageMask.DrawIndirect) != 0) flags |= PipelineStageFlags2.DrawIndirectBit;
            if ((mask & PipelineStageMask.VertexInput) != 0) flags |= PipelineStageFlags2.VertexInputBit;
            if ((mask & PipelineStageMask.VertexShader) != 0) flags |= PipelineStageFlags2.VertexShaderBit;
            if ((mask & PipelineStageMask.FragmentShader) != 0) flags |= PipelineStageFlags2.FragmentShaderBit;
            if ((mask & PipelineStageMask.ColorAttachmentOutput) != 0) flags |= PipelineStageFlags2.ColorAttachmentOutputBit;
            if ((mask & PipelineStageMask.ComputeShader) != 0) flags |= PipelineStageFlags2.ComputeShaderBit;
            if ((mask & PipelineStageMask.Transfer) != 0) flags |= PipelineStageFlags2.TransferBit;
            if ((mask & PipelineStageMask.EarlyFragmentTests) != 0) flags |= PipelineStageFlags2.EarlyFragmentTestsBit;
            if ((mask & PipelineStageMask.LateFragmentTests) != 0) flags |= PipelineStageFlags2.LateFragmentTestsBit;
            if ((mask & PipelineStageMask.AllGraphics) != 0) flags |= PipelineStageFlags2.AllGraphicsBit;
            if ((mask & PipelineStageMask.AllCommands) != 0) flags |= PipelineStageFlags2.AllCommandsBit;
            if (flags == 0) flags = PipelineStageFlags2.AllCommandsBit;
            return flags;
        }

        public static AccessFlags2 AccessFor(ResourceState state) => state switch
        {
            ResourceState.Undefined => 0,
            ResourceState.General => AccessFlags2.ShaderReadBit | AccessFlags2.ShaderWriteBit,
            ResourceState.ShaderRead => AccessFlags2.ShaderReadBit,
            ResourceState.ShaderWrite => AccessFlags2.ShaderWriteBit,
            ResourceState.ColorAttachment => AccessFlags2.ColorAttachmentWriteBit | AccessFlags2.ColorAttachmentReadBit,
            ResourceState.DepthAttachment => AccessFlags2.DepthStencilAttachmentWriteBit | AccessFlags2.DepthStencilAttachmentReadBit,
            ResourceState.TransferSrc => AccessFlags2.TransferReadBit,
            ResourceState.TransferDst => AccessFlags2.TransferWriteBit,
            ResourceState.Present => AccessFlags2.MemoryReadBit,
            ResourceState.DepthRead => AccessFlags2.DepthStencilAttachmentReadBit | AccessFlags2.ShaderReadBit,
            _ => AccessFlags2.MemoryReadBit | AccessFlags2.MemoryWriteBit
        };

        public static ShaderStageFlags ToVk(ShaderStage stages)
        {
            ShaderStageFlags flags = 0;
            if ((stages & ShaderStage.Vertex) != 0) flags |= ShaderStageFlags.VertexBit;
            if ((stages & ShaderStage.Fragment) != 0) flags |= ShaderStageFlags.FragmentBit;
            if ((stages & ShaderStage.Compute) != 0) flags |= ShaderStageFlags.ComputeBit;
            if ((stages & ShaderStage.Task) != 0) flags |= ShaderStageFlags.TaskBitExt;
            if ((stages & ShaderStage.Mesh) != 0) flags |= ShaderStageFlags.MeshBitExt;
            return flags;
        }

        public static Silk.NET.Vulkan.DescriptorType ToVkDescriptor(DescriptorType type) => type switch
        {
            DescriptorType.UniformBuffer => Silk.NET.Vulkan.DescriptorType.UniformBuffer,
            DescriptorType.StorageBuffer => Silk.NET.Vulkan.DescriptorType.StorageBuffer,
            DescriptorType.SampledImage => Silk.NET.Vulkan.DescriptorType.SampledImage,
            DescriptorType.StorageImage => Silk.NET.Vulkan.DescriptorType.StorageImage,
            DescriptorType.Sampler => Silk.NET.Vulkan.DescriptorType.Sampler,
            DescriptorType.CombinedImageSampler => Silk.NET.Vulkan.DescriptorType.CombinedImageSampler,
            _ => Silk.NET.Vulkan.DescriptorType.CombinedImageSampler
        };

        public static AttachmentLoadOp ToVk(LoadOp op) => op switch
        {
            LoadOp.Clear => AttachmentLoadOp.Clear,
            LoadOp.DontCare => AttachmentLoadOp.DontCare,
            _ => AttachmentLoadOp.Load
        };

        public static AttachmentStoreOp ToVk(StoreOp op) => op switch
        {
            StoreOp.DontCare => AttachmentStoreOp.DontCare,
            _ => AttachmentStoreOp.Store
        };

        public static CullModeFlags ToVk(CullMode mode) => mode switch
        {
            CullMode.Front => CullModeFlags.FrontBit,
            CullMode.Back => CullModeFlags.BackBit,
            CullMode.FrontAndBack => CullModeFlags.FrontAndBack,
            _ => CullModeFlags.None
        };

        public static Silk.NET.Vulkan.PrimitiveTopology ToVk(PrimitiveTopology topology) => topology switch
        {
            PrimitiveTopology.TriangleStrip => Silk.NET.Vulkan.PrimitiveTopology.TriangleStrip,
            PrimitiveTopology.LineList => Silk.NET.Vulkan.PrimitiveTopology.LineList,
            PrimitiveTopology.PointList => Silk.NET.Vulkan.PrimitiveTopology.PointList,
            _ => Silk.NET.Vulkan.PrimitiveTopology.TriangleList
        };

        public static Silk.NET.Vulkan.IndexType ToVk(IndexType type)
            => type == IndexType.UInt16 ? Silk.NET.Vulkan.IndexType.Uint16 : Silk.NET.Vulkan.IndexType.Uint32;

        public static Filter ToVkFilter(FilterMode mode)
            => mode == FilterMode.Nearest ? Filter.Nearest : Filter.Linear;

        public static SamplerAddressMode ToVk(AddressMode mode) => mode switch
        {
            AddressMode.ClampToEdge => SamplerAddressMode.ClampToEdge,
            AddressMode.ClampToBorder => SamplerAddressMode.ClampToBorder,
            AddressMode.MirroredRepeat => SamplerAddressMode.MirroredRepeat,
            _ => SamplerAddressMode.Repeat
        };

        public static Silk.NET.Vulkan.CompareOp ToVk(CompareOp op) => op switch
        {
            CompareOp.Never => Silk.NET.Vulkan.CompareOp.Never,
            CompareOp.Less => Silk.NET.Vulkan.CompareOp.Less,
            CompareOp.Equal => Silk.NET.Vulkan.CompareOp.Equal,
            CompareOp.LessOrEqual => Silk.NET.Vulkan.CompareOp.LessOrEqual,
            CompareOp.Greater => Silk.NET.Vulkan.CompareOp.Greater,
            _ => Silk.NET.Vulkan.CompareOp.Always
        };

        public static Silk.NET.Vulkan.BlendFactor ToVk(BlendFactor factor) => factor switch
        {
            BlendFactor.Zero => Silk.NET.Vulkan.BlendFactor.Zero,
            BlendFactor.One => Silk.NET.Vulkan.BlendFactor.One,
            BlendFactor.SrcAlpha => Silk.NET.Vulkan.BlendFactor.SrcAlpha,
            BlendFactor.OneMinusSrcAlpha => Silk.NET.Vulkan.BlendFactor.OneMinusSrcAlpha,
            BlendFactor.DstAlpha => Silk.NET.Vulkan.BlendFactor.DstAlpha,
            BlendFactor.OneMinusDstAlpha => Silk.NET.Vulkan.BlendFactor.OneMinusDstAlpha,
            BlendFactor.SrcColor => Silk.NET.Vulkan.BlendFactor.SrcColor,
            BlendFactor.OneMinusSrcColor => Silk.NET.Vulkan.BlendFactor.OneMinusSrcColor,
            BlendFactor.DstColor => Silk.NET.Vulkan.BlendFactor.DstColor,
            BlendFactor.OneMinusDstColor => Silk.NET.Vulkan.BlendFactor.OneMinusDstColor,
            _ => Silk.NET.Vulkan.BlendFactor.One
        };

        public static Silk.NET.Vulkan.BlendOp ToVk(BlendOp op) => op switch
        {
            BlendOp.Subtract => Silk.NET.Vulkan.BlendOp.Subtract,
            BlendOp.ReverseSubtract => Silk.NET.Vulkan.BlendOp.ReverseSubtract,
            BlendOp.Min => Silk.NET.Vulkan.BlendOp.Min,
            BlendOp.Max => Silk.NET.Vulkan.BlendOp.Max,
            _ => Silk.NET.Vulkan.BlendOp.Add
        };

        public static Silk.NET.Vulkan.PolygonMode ToVk(PolygonMode mode) => mode switch
        {
            PolygonMode.Line => Silk.NET.Vulkan.PolygonMode.Line,
            PolygonMode.Point => Silk.NET.Vulkan.PolygonMode.Point,
            _ => Silk.NET.Vulkan.PolygonMode.Fill
        };

        public static Silk.NET.Vulkan.FrontFace ToVk(FrontFace face)
            => face == FrontFace.Clockwise ? Silk.NET.Vulkan.FrontFace.Clockwise : Silk.NET.Vulkan.FrontFace.CounterClockwise;

        public static SampleCountFlags ToVkSampleCount(int samples) => samples switch
        {
            >= 8 => SampleCountFlags.Count8Bit,
            4 => SampleCountFlags.Count4Bit,
            2 => SampleCountFlags.Count2Bit,
            _ => SampleCountFlags.Count1Bit
        };

        public static ImageAspectFlags AspectFor(GPUFormat format)
            => format is GPUFormat.D32Sfloat or GPUFormat.D24UnormS8Uint
                ? ImageAspectFlags.DepthBit
                : ImageAspectFlags.ColorBit;
    }
}
