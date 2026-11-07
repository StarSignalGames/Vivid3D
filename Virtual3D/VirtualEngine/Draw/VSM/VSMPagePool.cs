using Silk.NET.Vulkan;

namespace Virtual3D.Draw.VSM
{
    /// <summary>Shared physical atlas and the free-list of <see cref="VSMLimits.PageResolution"/>² pages.</summary>
    public unsafe sealed class VSMPagePool
    {
        public Image Atlas;
        public ImageView AtlasView;
        public Sampler Sampler;
        public ImageLayout Layout = ImageLayout.Undefined;
        public VulkanBuffer FreeList = null!;
        public VulkanBuffer LightingPages = null!;
        public VulkanBuffer LightingLights = null!;
        public bool Cleared;

        public void Create(Vk vk, Device device, PhysicalDevice physical, VulkanRTContext ctx)
        {
            uint w = (uint)(VSMLimits.AtlasPagesX * VSMLimits.PageResolution);
            uint h = (uint)(VSMLimits.AtlasPagesY * VSMLimits.PageResolution);
            var imageInfo = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                ImageType = ImageType.Type2D,
                Format = Format.D32Sfloat,
                Extent = new Extent3D(w, h, 1),
                MipLevels = 1,
                ArrayLayers = 1,
                Samples = SampleCountFlags.Count1Bit,
                Tiling = ImageTiling.Optimal,
                Usage = ImageUsageFlags.DepthStencilAttachmentBit | ImageUsageFlags.SampledBit,
                InitialLayout = ImageLayout.Undefined
            };
            vk.CreateImage(device, &imageInfo, null, out Atlas);
            vk.GetImageMemoryRequirements(device, Atlas, out var reqs);
            var alloc = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                AllocationSize = reqs.Size,
                MemoryTypeIndex = ctx.FindMemoryType(reqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
            };
            vk.AllocateMemory(device, &alloc, null, out var memory);
            Virtual3D.Core.ResourceLoadTrace.NoteDeviceMemory(memory.Handle, (long)alloc.AllocationSize, "vsm.pool");
            vk.BindImageMemory(device, Atlas, memory, 0);
            var viewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = Atlas,
                ViewType = ImageViewType.Type2D,
                Format = Format.D32Sfloat,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, 1)
            };
            vk.CreateImageView(device, &viewInfo, null, out AtlasView);
            var samplerInfo = new SamplerCreateInfo
            {
                SType = StructureType.SamplerCreateInfo,
                MagFilter = Filter.Nearest,
                MinFilter = Filter.Nearest,
                AddressModeU = SamplerAddressMode.ClampToEdge,
                AddressModeV = SamplerAddressMode.ClampToEdge,
                AddressModeW = SamplerAddressMode.ClampToEdge
            };
            vk.CreateSampler(device, &samplerInfo, null, out Sampler);

            FreeList = Host(vk, device, physical, (ulong)(VSMLimits.PhysicalPages * sizeof(uint) + 16));
            LightingPages = Host(vk, device, physical, (ulong)(16 * VSMLimits.PagesPerLight * 16));
            LightingLights = Host(vk, device, physical, (ulong)(16 * sizeof(VSMLightGpu)));

            var free = new uint[VSMLimits.PhysicalPages];
            for (int i = 0; i < free.Length; i++)
                free[i] = (uint)i;
            VSMDirectionalLight.Write(FreeList, free);
            if (FreeList.MappedData != null)
                System.Runtime.CompilerServices.Unsafe.Write((byte*)FreeList.MappedData + VSMLimits.PhysicalPages * sizeof(uint), VSMLimits.PhysicalPages);
            var emptyPages = new VSMPageGpu[16 * VSMLimits.PagesPerLight];
            for (int i = 0; i < emptyPages.Length; i++)
                emptyPages[i].Physical = VSMLimits.PhysicalNone;
            VSMDirectionalLight.Write(LightingPages, emptyPages);
        }

        private static VulkanBuffer Host(Vk vk, Device device, PhysicalDevice physical, ulong size)
        {
            return new VulkanBuffer(vk, device, physical, size,
                BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit | BufferUsageFlags.TransferSrcBit | BufferUsageFlags.IndirectBufferBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, "vsm-pool");
        }
    }
}
