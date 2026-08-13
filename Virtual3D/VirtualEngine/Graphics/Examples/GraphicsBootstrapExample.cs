using System;
using Virtual3D.Graphics;

namespace Virtual3D.Graphics.Examples
{
    /// <summary>
    /// Minimal bootstrap showing backend detection, GraphicsAPI init, Draw2D setup,
    /// and a single-frame 2D render loop. Prefer <see cref="Graphics.Attach"/> after
    /// <c>VulkanEngine.Initialize</c> inside LightWindow for the normal engine path.
    /// </summary>
    public static unsafe class GraphicsBootstrapExample
    {
        /// <summary>
        /// Standalone entry: creates Vulkan via HAL, draws one frame, shuts down.
        /// Pass the Win32 HWND as <paramref name="hwnd"/>.
        /// </summary>
        public static void RunOnce(nint hwnd, uint width, uint height)
        {
            GraphicsBackend backend = Graphics.DetectPreferredBackend();
            Console.WriteLine($"[Graphics] Selected backend: {backend}");

            GraphicsAPI api = Graphics.Initialize(
                backend,
                new NativeWindowHandle(hwnd),
                width,
                height,
                maxFramesInFlight: 3);

            var draw2d = new Draw2D(api, (int)width, (int)height);
            try
            {
                if (!api.BeginFrame())
                {
                    api.ResizeSwapchain(width, height);
                    if (!api.BeginFrame())
                        throw new InvalidOperationException("Failed to begin graphics frame.");
                }

                draw2d.Begin(BlendMode2D.Alpha);
                draw2d.DrawRect(32f, 32f, 128f, 128f, 1f, 1f, 1f, 1f);
                draw2d.DrawRect(200f, 32f, 256f, 128f, 0.2f, 0.6f, 1f, 1f, 0f, 0f, 1f, 1f, draw2d.WhiteTexture);
                draw2d.DrawScreenQuad(draw2d.WhiteTexture, 0f, height - 4f, width, 4f);
                draw2d.End();

                api.EndFrame();
            }
            finally
            {
                draw2d.Dispose();
                Graphics.Shutdown();
            }
        }

        /// <summary>
        /// Frame body when the engine already owns acquire/present (LightWindow path).
        /// Uses <see cref="Graphics.Attach"/> resources; pass the current swapchain color target.
        /// </summary>
        public static void FrameLoopBody(Draw2D draw2d, CommandBuffer cmd, in ColorTargetInfo colorTarget)
        {
            draw2d.Begin(cmd, in colorTarget, BlendMode2D.Alpha);
            draw2d.DrawRect(16f, 16f, 64f, 64f, 1f, 0.4f, 0.2f, 1f);
            draw2d.End();
        }
    }
}
