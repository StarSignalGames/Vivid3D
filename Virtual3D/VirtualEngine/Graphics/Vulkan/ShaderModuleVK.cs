using System;
using Silk.NET.Vulkan;

namespace Virtual3D.Graphics.Vulkan
{
    public unsafe sealed class ShaderModuleVK : ShaderModule
    {
        private readonly Virtual3D.Draw.VulkanRTContext _context;
        internal Silk.NET.Vulkan.ShaderModule Handle;
        public override nint NativeHandle => (nint)(long)Handle.Handle;

        internal ShaderModuleVK(Virtual3D.Draw.VulkanRTContext context, ReadOnlySpan<byte> bytecode)
        {
            if (bytecode.Length == 0 || (bytecode.Length & 3) != 0) throw new ArgumentException("SPIR-V bytecode must be non-empty and 4-byte aligned.", nameof(bytecode));
            _context = context;
            fixed (byte* code = bytecode)
            {
                var info = new ShaderModuleCreateInfo { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)bytecode.Length, PCode = (uint*)code };
                if (_context.Vk.CreateShaderModule(_context.Device, &info, null, out Handle) != Result.Success)
                    throw new InvalidOperationException("Failed to create Vulkan shader module.");
            }
        }
        public override void Dispose() { if (Handle.Handle != 0) _context.Vk.DestroyShaderModule(_context.Device, Handle, null); Handle = default; }
    }
}
