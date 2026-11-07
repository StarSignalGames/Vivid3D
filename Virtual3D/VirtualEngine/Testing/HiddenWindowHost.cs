using System;
using Virtual3D.Core;
using Virtual3D.Graphics;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;

namespace Virtual3D.Testing;

/// <summary>
/// A window that is created but never shown, with a live graphics API on it. Lets tests that need a
/// swapchain or a presentable frame run without the editor on screen. Dispose when the test is done.
/// </summary>
public sealed class HiddenWindowHost : IDisposable
{
    private bool _disposed;
    private bool _engineStarted;

    public NativeWindow Window { get; }
    public GraphicsAPI Api { get; }
    public int Width { get; }
    public int Height { get; }

    /// <param name="width">Client width in pixels.</param>
    /// <param name="height">Client height in pixels.</param>
    /// <param name="backend">Graphics backend; null picks the engine's preferred backend.</param>
    /// <exception cref="TestSkippedException">When the window or the graphics device cannot be created.</exception>
    public unsafe HiddenWindowHost(int width, int height, GraphicsBackend? backend = null)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentException("Window size must be positive.");
        Width = width;
        Height = height;
        GlfwPlatformBootstrap.EnsureInitialized();
        try
        {
            Window = new NativeWindow(new NativeWindowSettings
            {
                ClientSize = new Vector2i(width, height),
                Title = "Virtual3D test window",
                WindowBorder = WindowBorder.Hidden,
                StartVisible = false,
                StartFocused = false,
                API = OpenTK.Windowing.Common.ContextAPI.NoAPI,
            });
        }
        catch (Exception ex)
        {
            throw new TestSkippedException($"could not create a hidden window: {ex.Message}");
        }

        try
        {
            GraphicsBackend chosen = backend ?? Virtual3D.Graphics.Graphics.DetectPreferredBackend();
            // The Vulkan backend attaches to a running engine: start it on this window first.
            if (chosen == GraphicsBackend.Vulkan)
                StartVulkanEngine(width, height);
            Api = Virtual3D.Graphics.Graphics.Initialize(chosen, new NativeWindowHandle(Win32Handle()), (uint)width, (uint)height);
        }
        catch (Exception ex)
        {
            Window.Dispose();
            throw new TestSkippedException($"no graphics device for a hidden window: {ex.Message}");
        }
    }

    private unsafe void StartVulkanEngine(int width, int height)
    {
        Virtual3D.Vulkan.VulkanEngine.Initialize(Window.WindowPtr, (uint)width, (uint)height);
        _engineStarted = true;
    }

    /// <summary>The Win32 window handle (HWND) of the hidden window, which the graphics backend needs.</summary>
    private unsafe nint Win32Handle()
    {
        return OpenTK.Windowing.GraphicsLibraryFramework.GLFW.GetWin32Window(Window.WindowPtr);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try { Virtual3D.Graphics.Graphics.Shutdown(); }
        finally { Window.Dispose(); }
    }
}
