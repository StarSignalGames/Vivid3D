using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Platform native library file names for LFCAccelerator / VirtualRender / FFX.
    /// DllImport uses the logical names; <see cref="NativeLibraryBootstrap"/> loads the files beside the exe.
    /// </summary>
    internal static class NativeLibNames
    {
        public const string LFCAccelerator = "LFCAccelerator";
        public const string VirtualRender = "VirtualRender";

        public static string LFCAcceleratorFile =>
            OperatingSystem.IsWindows() ? "LFCAccelerator.dll" : "libLFCAccelerator.so";

        public static string VirtualRenderFile =>
            OperatingSystem.IsWindows() ? "VirtualRender.dll" : "libVirtualRender.so";

        public static string FidelityFxVkFile =>
            OperatingSystem.IsWindows() ? "amd_fidelityfx_vk.dll" : "libamd_fidelityfx_vk.so";

        public static string BesideBase(string fileName) =>
            Path.Combine(AppContext.BaseDirectory, fileName);
    }
}
