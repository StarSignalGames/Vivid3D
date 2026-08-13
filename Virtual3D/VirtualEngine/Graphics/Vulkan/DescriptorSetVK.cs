namespace Virtual3D.Graphics.Vulkan
{
    public sealed class DescriptorSetVK : DescriptorSet
    {
        internal Silk.NET.Vulkan.DescriptorSet Handle;
        public override nint NativeHandle => (nint)(long)Handle.Handle;
        internal DescriptorSetVK(Silk.NET.Vulkan.DescriptorSet handle) => Handle = handle;

        /// <summary>Creates a non-owning HAL view over an existing Vulkan descriptor set.</summary>
        internal static DescriptorSetVK WrapExisting(Silk.NET.Vulkan.DescriptorSet handle)
            => new DescriptorSetVK(handle);
    }
}
