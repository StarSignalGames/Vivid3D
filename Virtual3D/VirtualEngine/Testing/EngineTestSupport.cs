using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.Vulkan;

namespace Virtual3D.Testing;

/// <summary>
/// Thrown by a test when it cannot run on this machine (for example no Vulkan device).
/// Test runners report this as SKIP, not FAIL.
/// </summary>
public sealed class TestSkippedException : Exception
{
    public TestSkippedException(string reason) : base(reason) { }
}

/// <summary>
/// One headless Vulkan device shared by a test run. No window is needed. Created on first use and released
/// with <see cref="Shutdown"/>. If the machine has no usable Vulkan device, use throws <see cref="TestSkippedException"/>.
/// </summary>
public static class HeadlessVulkan
{
    private static VulkanRTContext? _context;
    private static VulkanTransfer? _transfer;
    private static string? _creationError;

    /// <summary>The headless device. Throws <see cref="TestSkippedException"/> when none is available.</summary>
    public static VulkanRTContext Context
    {
        get
        {
            Require();
            return _context!;
        }
    }

    /// <summary>A transfer helper bound to <see cref="Context"/>.</summary>
    public static VulkanTransfer Transfer
    {
        get
        {
            Require();
            return _transfer!;
        }
    }

    /// <summary>Creates the device if needed. Throws <see cref="TestSkippedException"/> when it cannot.</summary>
    public static void Require()
    {
        if (_context != null)
            return;
        if (_creationError != null)
            throw new TestSkippedException(_creationError);

        try
        {
            _context = new VulkanRTContext();
            _transfer = new VulkanTransfer(_context);
        }
        catch (Exception ex)
        {
            _creationError = $"no headless Vulkan device: {ex.Message}";
            throw new TestSkippedException(_creationError);
        }
    }

    /// <summary>Releases the transfer helper and device. Safe to call more than once.</summary>
    public static void Shutdown()
    {
        _transfer?.Dispose();
        _transfer = null;
        if (_context != null)
        {
            _context.SafeDeviceWaitIdle();
            VulkanStagingPool.Clear(_context);
            VulkanImageMemoryPool.Clear(_context);
        }
        _context?.Dispose();
        _context = null;
    }
}

/// <summary>
/// Saves PNG screenshots from visual tests so a person can look at the result.
/// Files go to <see cref="Directory"/> (default: <c>screenshots</c> beside the executable).
/// </summary>
public static class ScreenshotSink
{
    public static string Directory { get; set; } = Path.Combine(AppContext.BaseDirectory, "screenshots");

    /// <summary>Saves RGBA8 pixels (4 bytes per pixel, row-major) and returns the full path written.</summary>
    public static string SaveRgba(string name, byte[] rgba, int width, int height)
    {
        string file = Path.Combine(Directory, SafeName(name) + ".png");
        PngWriter.WriteRgba(file, rgba, width, height);
        return file;
    }

    /// <summary>Saves BGRA8 pixels (the engine's readback order) and returns the full path written.</summary>
    public static string SaveBgra(string name, byte[] bgra, int width, int height)
    {
        string file = Path.Combine(Directory, SafeName(name) + ".png");
        PngWriter.WriteBgra(file, bgra, width, height);
        return file;
    }

    private static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Select(c => invalid.Contains(c) || c == ' ' ? '_' : c).ToArray());
    }
}
