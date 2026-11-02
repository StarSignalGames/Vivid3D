using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Virtual3D.Draw
{
    /// <summary>
    /// One assembly-wide DllImport resolver for VirtualEngine natives.
    /// Loads platform files from <see cref="AppContext.BaseDirectory"/>.
    /// </summary>
    public static class NativeLibraryBootstrap
    {
        private static int _registered;

        public static string LFCAcceleratorLoadError { get; set; } = "";
        public static string VirtualRenderLoadError { get; set; } = "";

        public static void EnsureRegistered()
        {
            if (System.Threading.Interlocked.Exchange(ref _registered, 1) != 0)
                return;
            NativeLibrary.SetDllImportResolver(typeof(NativeLibraryBootstrap).Assembly, Resolve);
            TryRegisterAssimpLibdlResolver();
        }

        /// <summary>
        /// AssimpNet DllImports "libdl.so", but modern glibc only ships libdl.so.2 (or folds dl into libc).
        /// Register on Assimp's assembly so FBX animation imports work on Linux.
        /// </summary>
        static void TryRegisterAssimpLibdlResolver()
        {
            if (OperatingSystem.IsWindows())
                return;
            try
            {
                Assembly? assimp = null;
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (a.GetName().Name is "AssimpNet" or "Assimp")
                    {
                        assimp = a;
                        break;
                    }
                }
                assimp ??= Assembly.Load("AssimpNet");
                NativeLibrary.SetDllImportResolver(assimp, ResolveLibdl);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[NativeLibrary] Assimp libdl resolver not registered: {ex.Message}");
            }
        }

        static IntPtr ResolveLibdl(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
        {
            string bare = libraryName;
            if (bare.EndsWith(".so", StringComparison.OrdinalIgnoreCase))
                bare = bare[..^3];
            if (!bare.Equals("libdl", StringComparison.OrdinalIgnoreCase)
                && !bare.Equals("dl", StringComparison.OrdinalIgnoreCase))
                return IntPtr.Zero;

            foreach (string candidate in new[] { "libdl.so.2", "libdl.so", "libc.so.6" })
            {
                if (NativeLibrary.TryLoad(candidate, out IntPtr handle))
                    return handle;
            }
            return IntPtr.Zero;
        }

        static IntPtr Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
        {
            if (libraryName.Contains("LFCAccelerator", StringComparison.OrdinalIgnoreCase))
                return LoadLfc();
            if (libraryName.Contains("VirtualRender", StringComparison.OrdinalIgnoreCase))
                return LoadVirtualRender();
            return IntPtr.Zero;
        }

        static IntPtr LoadLfc()
        {
            string dir = AppContext.BaseDirectory;
            string ffx = Path.Combine(dir, NativeLibNames.FidelityFxVkFile);
            if (File.Exists(ffx))
                NativeLibrary.TryLoad(ffx, out _);

            string path = Path.Combine(dir, NativeLibNames.LFCAcceleratorFile);
            if (!File.Exists(path))
            {
                LFCAcceleratorLoadError = "missing " + path;
                return IntPtr.Zero;
            }
            if (NativeLibrary.TryLoad(path, out IntPtr handle))
            {
                LFCAcceleratorLoadError = "";
                return handle;
            }
            LFCAcceleratorLoadError = "could not load " + path;
            return IntPtr.Zero;
        }

        static IntPtr LoadVirtualRender()
        {
            string path = Path.Combine(AppContext.BaseDirectory, NativeLibNames.VirtualRenderFile);
            if (!File.Exists(path))
            {
                VirtualRenderLoadError = "missing " + path;
                return IntPtr.Zero;
            }
            if (NativeLibrary.TryLoad(path, out IntPtr handle))
            {
                VirtualRenderLoadError = "";
                return handle;
            }
            VirtualRenderLoadError = "could not load " + path;
            return IntPtr.Zero;
        }
    }
}
