using System;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using System.Runtime.InteropServices;
using Semaphore = Silk.NET.Vulkan.Semaphore;

namespace Virtual3D.Draw
{
    public unsafe class VulkanInterop : IDisposable
    {
        private VulkanRTContext _ctx;
        
        public VulkanInterop(VulkanRTContext ctx)
        {
            _ctx = ctx;
        }

        public (Image image, DeviceMemory memory, IntPtr sharedHandle, ulong allocationSize) CreateSharedImage(uint width, uint height, Format format, ImageUsageFlags usage)
        {
            // --- 1. Create Image with external memory flag ---
            var externalInfo = new ExternalMemoryImageCreateInfo
            {
                SType = StructureType.ExternalMemoryImageCreateInfo,
                HandleTypes = ExternalMemoryHandleTypeFlags.OpaqueWin32Bit
            };

            var imageInfo = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                PNext = &externalInfo,
                ImageType = ImageType.Type2D,
                Format = format,
                Extent = new Extent3D(width, height, 1),
                MipLevels = 1,
                ArrayLayers = 1,
                Samples = SampleCountFlags.Count1Bit,
                Tiling = ImageTiling.Optimal,
                Usage = usage,
                SharingMode = SharingMode.Exclusive,
                InitialLayout = ImageLayout.Undefined  // MUST be Undefined for external memory
            };

            var result = _ctx.Vk.CreateImage(_ctx.Device, &imageInfo, null, out var image);
            if (result != Result.Success)
            {
                throw new Exception($"Failed to create shared Vulkan image: {result}");
            }

            // --- 2. Get memory requirements ---
            MemoryRequirements memReqs;
            _ctx.Vk.GetImageMemoryRequirements(_ctx.Device, image, out memReqs);

            // --- 3. Allocate memory with export + dedicated ---
            var dedicatedInfo = new MemoryDedicatedAllocateInfo
            {
                SType = StructureType.MemoryDedicatedAllocateInfo,
                Image = image
            };

            var exportInfo = new ExportMemoryAllocateInfo
            {
                SType = StructureType.ExportMemoryAllocateInfo,
                PNext = &dedicatedInfo,
                HandleTypes = ExternalMemoryHandleTypeFlags.OpaqueWin32Bit
            };

            var allocInfo = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                PNext = &exportInfo,
                AllocationSize = memReqs.Size,
                MemoryTypeIndex = FindMemoryType(memReqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
            };

            result = _ctx.Vk.AllocateMemory(_ctx.Device, &allocInfo, null, out var memory);
            if (result != Result.Success)
            {
                throw new Exception($"Failed to allocate shared Vulkan image memory: {result}");
            }

            result = _ctx.Vk.BindImageMemory(_ctx.Device, image, memory, 0);
            if (result != Result.Success)
            {
                throw new Exception($"Failed to bind image memory: {result}");
            }

            // --- 4. Get the NT handle ---
            if (!_ctx.Vk.TryGetDeviceExtension<KhrExternalMemoryWin32>(_ctx.Vk.CurrentInstance.Value, _ctx.Device, out var ext))
            {
                throw new Exception("Vulkan External Memory Win32 extension not found.");
            }

            var getHandleInfo = new MemoryGetWin32HandleInfoKHR
            {
                SType = StructureType.MemoryGetWin32HandleInfoKhr,
                Memory = memory,
                HandleType = ExternalMemoryHandleTypeFlags.OpaqueWin32Bit
            };

            IntPtr handle = IntPtr.Zero;
            result = ext.GetMemoryWin32Handle(_ctx.Device, &getHandleInfo, (nint*)&handle);
            if (result != Result.Success)
            {
                throw new Exception($"Failed to get Win32 handle: {result}");
            }

            return (image, memory, handle, memReqs.Size);
        }

        public (Semaphore semaphore, IntPtr handle) CreateSharedSemaphore()
        {
            var exportInfo = new ExportSemaphoreCreateInfo
            {
                SType = StructureType.ExportSemaphoreCreateInfo,
                HandleTypes = ExternalSemaphoreHandleTypeFlags.OpaqueWin32Bit
            };

            var semaphoreInfo = new SemaphoreCreateInfo
            {
                SType = StructureType.SemaphoreCreateInfo,
                PNext = &exportInfo
            };

            var result = _ctx.Vk.CreateSemaphore(_ctx.Device, &semaphoreInfo, null, out var semaphore);
            if (result != Result.Success) throw new Exception($"Failed to create shared semaphore: {result}");

            if (!_ctx.Vk.TryGetDeviceExtension<KhrExternalSemaphoreWin32>(_ctx.Vk.CurrentInstance.Value, _ctx.Device, out var ext))
            {
                throw new Exception("Vulkan External Semaphore Win32 extension not found.");
            }

            var getHandleInfo = new SemaphoreGetWin32HandleInfoKHR
            {
                SType = StructureType.SemaphoreGetWin32HandleInfoKhr,
                Semaphore = semaphore,
                HandleType = ExternalSemaphoreHandleTypeFlags.OpaqueWin32Bit
            };

            IntPtr handle = IntPtr.Zero;
            result = ext.GetSemaphoreWin32Handle(_ctx.Device, &getHandleInfo, (nint*)&handle);
            if (result != Result.Success) throw new Exception($"Failed to get semaphore Win32 handle: {result}");

            return (semaphore, handle);
        }

        private uint FindMemoryType(uint typeFilter, MemoryPropertyFlags properties)
        {
            PhysicalDeviceMemoryProperties memProperties;
            _ctx.Vk.GetPhysicalDeviceMemoryProperties(_ctx.PhysicalDevice, out memProperties);
            for (uint i = 0; i < memProperties.MemoryTypeCount; i++)
            {
                if ((typeFilter & (1 << (int)i)) != 0 && (memProperties.MemoryTypes[(int)i].PropertyFlags & properties) == properties) return i;
            }
            throw new Exception("Suitable memory type not found.");
        }

        public void Dispose() { }
    }
}
