using System;
using Silk.NET.Vulkan;
using Virtual3D.Draw;
using Virtual3D.Vulkan;
using OpenTK.Mathematics;

namespace Virtual3D.Testing;

/// <summary>
/// Renders Draw2D content into an offscreen image and reads it back, so tests can check pixels and save
/// screenshots without a visible window. Needs a running engine (see <see cref="HiddenWindowHost"/>).
/// The image uses the swapchain's format, which the 2D pipelines are built for.
/// </summary>
public static class OffscreenCanvas
{
    /// <summary>
    /// Clears to <paramref name="clear"/>, runs <paramref name="draw"/>, and returns the pixels as BGRA8,
    /// row-major, top row first (the engine's readback order).
    /// </summary>
    /// <exception cref="TestSkippedException">When no engine is running on this machine.</exception>
    public static byte[] Render(int width, int height, Action<Draw2D> draw, Vector4? clear = null)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentException("Canvas size must be positive.");
        if (draw == null)
            throw new ArgumentNullException(nameof(draw));
        if (VulkanEngine.Context == null || VulkanEngine.Swapchain == null || VulkanEngine.Transfer == null)
            throw new TestSkippedException("no running engine: create a HiddenWindowHost first");

        var ctx = VulkanEngine.Context;
        var transfer = VulkanEngine.Transfer;
        var background = clear ?? new Vector4(0f, 0f, 0f, 1f);

        using var target = VulkanTexture.CreateEmptyColorTarget(ctx, (uint)width, (uint)height, VulkanEngine.Swapchain.ImageFormat);
        using var canvas = new Draw2D(width, height);

        bool ok = transfer.ExecuteOneTimeCommand(cmd =>
        {
            VulkanEngine.TransitionImage(cmd, target.Image, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal);
            canvas.Begin(cmd, BlendMode.Alpha);
            canvas.BeginOffscreen(target.ImageView, (uint)width, (uint)height);
            canvas.DrawRect(Vector2.Zero, new Vector2(width, height), background, null, BlendMode.Solid);
            draw(canvas);
            canvas.EndOffscreen();
        });

        if (!ok)
            throw new InvalidOperationException("Offscreen Draw2D command failed.");

        target.CachedLayout = ImageLayout.ColorAttachmentOptimal;
        return VulkanReadback.ReadTexels(ctx, transfer, target);
    }

    /// <summary>Timing of one <see cref="Target.Draw"/> call, in milliseconds.</summary>
    /// <param name="RecordMs">CPU time from the start of recording to the end of EndOffscreen.</param>
    /// <param name="TotalMs">Whole submission, including the GPU work and the wait for it.</param>
    /// <param name="FlushMs">Time inside EndOffscreen (Draw2D flush, command recording, vertex upload).</param>
    /// <param name="GcMs">Garbage-collector pause time that happened during the call.</param>
    public readonly record struct DrawTiming(double RecordMs, double TotalMs, double FlushMs, double GcMs);

    /// <summary>
    /// Reusable offscreen target for timing Draw2D without readback. The target and canvas are created once;
    /// each <see cref="Draw"/> records one frame and waits for the GPU, but copies nothing back to the CPU.
    /// </summary>
    public sealed class Target : IDisposable
    {
        private readonly int _width;
        private readonly int _height;
        private readonly VulkanTexture _texture;
        private readonly Draw2D _canvas;

        public Target(int width, int height)
        {
            if (width <= 0 || height <= 0)
                throw new ArgumentException("Target size must be positive.");
            if (VulkanEngine.Context == null || VulkanEngine.Swapchain == null || VulkanEngine.Transfer == null)
                throw new TestSkippedException("no running engine: create a HiddenWindowHost first");
            _width = width;
            _height = height;
            _texture = VulkanTexture.CreateEmptyColorTarget(VulkanEngine.Context, (uint)width, (uint)height, VulkanEngine.Swapchain.ImageFormat);
            _canvas = new Draw2D(width, height);
        }

        /// <summary>
        /// Clears to <paramref name="clear"/>, runs <paramref name="draw"/>, and waits for the GPU.
        /// Returns two times: <see cref="DrawTiming.RecordMs"/> is the CPU time spent recording Draw2D
        /// commands (the draw calls and the flush inside EndOffscreen); <see cref="DrawTiming.TotalMs"/> is the
        /// whole submission including the GPU work and the wait for it.
        /// </summary>
        public DrawTiming Draw(Action<Draw2D> draw, Vector4 clear)
        {
            var texture = _texture;
            var canvas = _canvas;
            var w = (uint)_width;
            var h = (uint)_height;
            double recordMs = 0, flushMs = 0;
            long gcBefore = GC.GetTotalPauseDuration().Ticks;
            var total = System.Diagnostics.Stopwatch.StartNew();
            bool ok = VulkanEngine.Transfer!.ExecuteOneTimeCommand(cmd =>
            {
                var record = System.Diagnostics.Stopwatch.StartNew();
                VulkanEngine.TransitionImage(cmd, texture.Image, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal);
                canvas.Begin(cmd, BlendMode.Alpha);
                canvas.BeginOffscreen(texture.ImageView, w, h);
                canvas.DrawRect(Vector2.Zero, new Vector2(_width, _height), clear, null, BlendMode.Solid);
                draw(canvas);
                var flush = System.Diagnostics.Stopwatch.StartNew();
                canvas.EndOffscreen();
                flush.Stop();
                flushMs = flush.Elapsed.TotalMilliseconds;
                record.Stop();
                recordMs = record.Elapsed.TotalMilliseconds;
            });
            total.Stop();
            double gcMs = (GC.GetTotalPauseDuration().Ticks - gcBefore) / (double)TimeSpan.TicksPerMillisecond;
            if (!ok)
                throw new InvalidOperationException("Offscreen Draw2D command failed.");
            texture.CachedLayout = ImageLayout.ColorAttachmentOptimal;
            return new DrawTiming(recordMs, total.Elapsed.TotalMilliseconds, flushMs, gcMs);
        }

        public void Dispose()
        {
            _canvas.Dispose();
            _texture.Dispose();
        }
    }

    /// <summary>Reads one pixel from BGRA8 pixels (top row first).</summary>
    public static (byte B, byte G, byte R, byte A) Pixel(byte[] bgra, int width, int x, int y)
    {
        int i = (y * width + x) * 4;
        return (bgra[i], bgra[i + 1], bgra[i + 2], bgra[i + 3]);
    }
}
