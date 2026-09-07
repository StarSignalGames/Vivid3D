using System;
using System.Runtime.CompilerServices;
using Virtual3D.Graphics.DX12;
using Virtual3D.Graphics.Vulkan;

namespace Virtual3D.Graphics
{
    /// <summary>
    /// Global graphics driver manager. Owns the singleton <see cref="GraphicsAPI"/> instance
    /// used by Draw2D and (later) the 3D renderer.
    /// </summary>
    public static class Graphics
    {
        private static GraphicsAPI? _api;

        public static GraphicsAPI API
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _api ?? throw new InvalidOperationException("Graphics API is not initialized. Call Graphics.Initialize first.");
        }

        public static bool IsInitialized => _api != null;

        public static GraphicsBackend Backend => API.Backend;

        /// <summary>
        /// Create and initialize the selected backend.
        /// Prefer <see cref="DetectPreferredBackend"/> on Windows when no override is set.
        /// </summary>
        public static GraphicsAPI Initialize(GraphicsBackend backend, NativeWindowHandle window, uint width, uint height, uint maxFramesInFlight = 3)
        {
            if (_api != null)
                throw new InvalidOperationException("Graphics API is already initialized.");

            GraphicsAPI api = CreateBackend(backend);

            var desc = new SwapchainDesc
            {
                Width = width,
                Height = height,
                MaxFramesInFlight = maxFramesInFlight
            };

            api.Initialize(window, in desc);
            _api = api;
            return api;
        }

        /// <summary>
        /// Bind HAL to an already-running backend (VulkanEngine after LightWindow init).
        /// </summary>
        public static GraphicsAPI Attach(GraphicsBackend backend = GraphicsBackend.Vulkan)
        {
            if (_api != null)
                throw new InvalidOperationException("Graphics API is already initialized.");

            GraphicsAPI api = CreateBackend(backend);
            api.AttachExisting();
            _api = api;
            return api;
        }

        private static GraphicsAPI CreateBackend(GraphicsBackend backend) => backend switch
        {
            GraphicsBackend.Vulkan => new GraphicsAPIVK(),
            GraphicsBackend.DX12 => new GraphicsAPIDX12(),
            _ => throw new ArgumentOutOfRangeException(nameof(backend), backend, "Unsupported graphics backend.")
        };

        /// <summary>
        /// Heuristic backend selection for the editor. DX12 is the default on Windows when no
        /// preference file exists; override with VIRTUAL3D_GRAPHICS_BACKEND=vulkan|dx12.
        /// Standalone <see cref="EngineMode.Game"/> builds always force Vulkan in LightWindow.
        /// </summary>
        public static GraphicsBackend DetectPreferredBackend()
        {
            string? overrideBackend = Environment.GetEnvironmentVariable("VIRTUAL3D_GRAPHICS_BACKEND");
            if (!string.IsNullOrEmpty(overrideBackend))
            {
                if (overrideBackend.Equals("dx12", StringComparison.OrdinalIgnoreCase) ||
                    overrideBackend.Equals("d3d12", StringComparison.OrdinalIgnoreCase))
                    return GraphicsBackend.DX12;
                if (overrideBackend.Equals("vulkan", StringComparison.OrdinalIgnoreCase) ||
                    overrideBackend.Equals("vk", StringComparison.OrdinalIgnoreCase))
                    return GraphicsBackend.Vulkan;
            }

            return GraphicsBackendPreferences.Load();
        }

        public static void Resize(uint width, uint height)
        {
            API.ResizeSwapchain(width, height);
        }

        public static void Shutdown()
        {
            if (_api == null)
                return;

            _api.WaitIdle();
            _api.Dispose();
            _api = null;
        }
    }
}
