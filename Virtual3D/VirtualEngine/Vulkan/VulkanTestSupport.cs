using System;
using Silk.NET.Vulkan;
using Virtual3D.Draw;

namespace Virtual3D.Vulkan
{
    /// <summary>
    /// Narrow helpers for tests: they hide raw Vulkan formats and handles so test code only
    /// talks to engine types. Production code should not depend on this class.
    /// </summary>
    public static class VulkanTestSupport
    {
        /// <summary>Uploads tightly packed RGBA8 pixels as a sampled texture (no mipmaps).</summary>
        public static VulkanTexture UploadRgba(VulkanRTContext ctx, VulkanTransfer transfer, uint width, uint height, byte[] rgba)
        {
            if (rgba == null) throw new ArgumentNullException(nameof(rgba));
            if (rgba.Length != (long)width * height * 4)
                throw new ArgumentException("RGBA data must be exactly width*height*4 bytes.");
            return new VulkanTexture(ctx, transfer, width, height, rgba, generateMipmaps: false, format: Format.R8G8B8A8Unorm, clampToEdge: true);
        }

        /// <summary>Creates an empty RGBA8 colour target that can be rendered into and read back.</summary>
        public static VulkanTexture CreateColorTarget(VulkanRTContext ctx, uint width, uint height)
            => VulkanTexture.CreateEmptyColorTarget(ctx, width, height, Format.R8G8B8A8Unorm);

        /// <summary>True when the device and its graphics queue were created and are non-null.</summary>
        public static bool IsDeviceAlive(VulkanRTContext ctx)
            => ctx != null && ctx.Device.Handle != 0 && ctx.Queue.Handle != 0;
    }
}
