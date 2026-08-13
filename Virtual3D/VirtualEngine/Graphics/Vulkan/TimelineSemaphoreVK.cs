using System;
using Silk.NET.Vulkan;

namespace Virtual3D.Graphics.Vulkan
{
    public unsafe sealed class TimelineSemaphoreVK : TimelineSemaphore
    {
        private readonly Virtual3D.Draw.VulkanRTContext _context;
        private readonly bool _ownsHandle;
        internal Silk.NET.Vulkan.Semaphore Handle;

        public override nint NativeHandle => (nint)(long)Handle.Handle;

        internal TimelineSemaphoreVK(Virtual3D.Draw.VulkanRTContext context)
        {
            _context = context;
            _ownsHandle = true;
            var type = new SemaphoreTypeCreateInfo
            {
                SType = StructureType.SemaphoreTypeCreateInfo,
                SemaphoreType = SemaphoreType.Timeline,
                InitialValue = 0
            };
            var info = new SemaphoreCreateInfo { SType = StructureType.SemaphoreCreateInfo, PNext = &type };
            if (_context.Vk.CreateSemaphore(_context.Device, &info, null, out Handle) != Result.Success)
                throw new InvalidOperationException("Failed to create timeline semaphore.");
        }

        internal TimelineSemaphoreVK(Virtual3D.Draw.VulkanRTContext context, Silk.NET.Vulkan.Semaphore existing, bool ownsHandle = false)
        {
            _context = context;
            Handle = existing;
            _ownsHandle = ownsHandle;
        }

        public override void Dispose()
        {
            if (_ownsHandle && Handle.Handle != 0)
                _context.Vk.DestroySemaphore(_context.Device, Handle, null);
            Handle = default;
        }
    }
}
