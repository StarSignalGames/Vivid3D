using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Virtual3D.Graphics
{
    /// <summary>
    /// API-agnostic 2D vertex matching the engine's Draw2D layout (48 bytes).
    /// Kept blittable for NativeAOT / FFI / direct GPU uploads.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Vertex2D
    {
        public float PosX, PosY, PosZ, PosW;
        public float U, V;
        public float R, G, B, A;

        public const int Stride = 40; // 10 floats: pos4 + uv2 + color4

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vertex2D Create(float x, float y, float u, float v, float r, float g, float b, float a)
        {
            return new Vertex2D
            {
                PosX = x, PosY = y, PosZ = 0f, PosW = 1f,
                U = u, V = v,
                R = r, G = g, B = b, A = a
            };
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Viewport
    {
        public float X;
        public float Y;
        public float Width;
        public float Height;
        public float MinDepth;
        public float MaxDepth;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Viewport FromSize(float width, float height)
            => new Viewport { X = 0, Y = 0, Width = width, Height = height, MinDepth = 0f, MaxDepth = 1f };

        /// <summary>
        /// Vulkan deferred convention: origin at bottom-left of the RT via negative height
        /// (see VulkanRasterManager clustered lighting / resolve viewports).
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Viewport FromSizeYFlipped(float width, float height)
            => new Viewport { X = 0, Y = height, Width = width, Height = -height, MinDepth = 0f, MaxDepth = 1f };
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ScissorRect
    {
        public int X;
        public int Y;
        public int Width;
        public int Height;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ScissorRect FromSize(int width, int height)
            => new ScissorRect { X = 0, Y = 0, Width = width, Height = height };
    }

    public enum GPUBufferUsage : byte
    {
        Vertex = 0,
        Index = 1,
        Uniform = 2,
        Staging = 3,
        Storage = 4,
    }

    public enum GPUMemoryUsage : byte
    {
        /// <summary>Device-local, GPU-only.</summary>
        DeviceLocal = 0,
        /// <summary>Host-visible + coherent (CPU write / GPU read).</summary>
        HostVisible = 1,
    }

    public enum PipelineKind2D : byte
    {
        Default = 0,
        Blur = 1,
        RoundedRect = 2,
        Glitch = 3,
    }

    /// <summary>
    /// Opaque native surface / window handle passed at init (HWND on Windows).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public readonly struct NativeWindowHandle
    {
        public readonly nint Handle;

        public NativeWindowHandle(nint handle) => Handle = handle;
    }

    /// <summary>
    /// Swapchain / present surface description.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SwapchainDesc
    {
        public uint Width;
        public uint Height;
        public uint MaxFramesInFlight;
    }

    /// <summary>
    /// Current color render target for a 2D pass (swapchain image view or offscreen RT).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ColorTargetInfo
    {
        public nint ViewHandle;
        public uint Width;
        public uint Height;
    }
}
