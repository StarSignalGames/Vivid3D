using System;
using Silk.NET.Vulkan;

namespace Virtual3D.Graphics.Vulkan
{
    public unsafe sealed class FenceVK : Fence
    {
        private readonly Virtual3D.Draw.VulkanRTContext _context;
        private readonly bool _ownsHandle;
        internal Silk.NET.Vulkan.Fence Handle;
        public override nint NativeHandle => (nint)(long)Handle.Handle;
        internal FenceVK(Virtual3D.Draw.VulkanRTContext context, in FenceDesc desc)
        {
            _context = context;
            _ownsHandle = true;
            var info = new FenceCreateInfo { SType = StructureType.FenceCreateInfo, Flags = desc.Signaled ? FenceCreateFlags.SignaledBit : 0 };
            if (_context.Vk.CreateFence(_context.Device, &info, null, out Handle) != Result.Success) throw new InvalidOperationException("Failed to create Vulkan fence.");
        }
        internal FenceVK(Virtual3D.Draw.VulkanRTContext context, Silk.NET.Vulkan.Fence existing, bool ownsHandle = false)
        {
            _context = context;
            Handle = existing;
            _ownsHandle = ownsHandle;
        }
        public override void Dispose() { if (_ownsHandle && Handle.Handle != 0) _context.Vk.DestroyFence(_context.Device, Handle, null); Handle = default; }
    }
}
