using System;
using OpenTK.Windowing.Desktop;
using OpenTK.Windowing.GraphicsLibraryFramework;

namespace Virtual3D.Core
{
    /// <summary>
    /// Wayland omits several desktop features (window position, icons, …). OpenTK's default
    /// GLFW error callback throws and aborts — install a tolerant callback before any window opens.
    /// </summary>
    public static class GlfwPlatformBootstrap
    {
        private static int _done;

        public static bool IsWayland =>
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"))
            || string.Equals(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase);

        public static void EnsureInitialized()
        {
            if (System.Threading.Interlocked.Exchange(ref _done, 1) != 0)
                return;

            GLFWProvider.SetErrorCallback(OnGlfwError);
            if (IsWayland)
                Console.WriteLine("[GLFW] Wayland session detected — unsupported desktop features (position/icon/…) are ignored.");
        }

        /// <summary>True when the GLFW message is a known Wayland/desktop limitation, not a fatal error.</summary>
        public static bool IsIgnorablePlatformLimitation(ErrorCode error, string? description)
        {
            if (string.IsNullOrEmpty(description))
                return false;

            // Prefer FeatureUnavailable, but also match by text in case codes differ across GLFW builds.
            if (error == ErrorCode.FeatureUnavailable || error == ErrorCode.PlatformError)
            {
                if (description.Contains("Wayland", StringComparison.OrdinalIgnoreCase)
                    || description.Contains("window position", StringComparison.OrdinalIgnoreCase)
                    || description.Contains("window icon", StringComparison.OrdinalIgnoreCase)
                    || description.Contains("does not support", StringComparison.OrdinalIgnoreCase)
                    || description.Contains("does not provide", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            if (description.Contains("window position", StringComparison.OrdinalIgnoreCase)
                || description.Contains("window icon", StringComparison.OrdinalIgnoreCase))
                return true;

            return false;
        }

        static void OnGlfwError(ErrorCode error, string description)
        {
            if (IsIgnorablePlatformLimitation(error, description))
                return;

            Console.WriteLine($"[GLFW] {error}: {description}");
            if (error != ErrorCode.NoError)
                throw new GLFWException(description);
        }
    }
}
