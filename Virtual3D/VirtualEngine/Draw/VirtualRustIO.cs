using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Virtual3D.Draw
{
    public static partial class VirtualRustIO
    {
        private const string DllName = "VirtualRust.dll";

        /// <summary>
        /// Master switch for VirtualRust.dll. When false, the DLL is never loaded and all
        /// Vulkan/DX12 command recording uses the C# backends (GameRenderer + VulkanRasterManager).
        /// </summary>
        public const bool EnableNativeRust = false;

        private static readonly string[] RequiredExports =
        {
            "vr_draw2d_create",
            "vr_draw2d_execute_commands",
            "vr_draw2d_get_command_buffer",
            "vr_draw2d_reset_commands",
            "vr_draw2d_init_vulkan",
            "vr_draw2d_record_flush",
            "vr_game_renderer_create",
            "vr_raster_init_vulkan",
            "vr_raster_record_skybox",
            "vr_raster_record_shadow_pass",
            "vr_raster_record_vis_buffer",
            "vr_raster_record_resolve",
            "vr_raster_record_bloom_prefilter",
            "vr_raster_record_bloom_blur",
            "vr_raster_record_bloom_composite",
            "vr_raster_record_volumetric_fog",
            "vr_raster_record_cinematic_motion_blur",
            "vr_raster_record_camera_dof",
            "vr_raster_record_cinematic_ssr",
            "vr_raster_record_tsr_upscale",
            "vr_raster_record_clustered_lighting",
            "vr_raster_record_gbuffer_upsample",
            "vr_raster_record_lighting_upsample",
            "vr_render_graph_create",
            "vr_render_graph_destroy",
            "vr_render_graph_clear",
            "vr_render_graph_add_pass",
            "vr_render_graph_compile",
            "vr_render_graph_get_compiled_nodes",
            "vr_render_graph_get_compiled_barriers",
        };

        private static bool? _available;
        private static string? _availabilityFailure;

        public static string ExpectedDllPath => Path.Combine(AppContext.BaseDirectory, DllName);

        public static string? AvailabilityFailure => _availabilityFailure;

        public static bool IsAvailable
        {
            get
            {
                if (!EnableNativeRust)
                {
                    _availabilityFailure ??=
                        "Native Rust disabled (VirtualRustIO.EnableNativeRust=false); C# Vulkan/DX12 backends are used.";
                    return false;
                }

                if (_available.HasValue)
                    return _available.Value;

                _available = TryProbeVirtualRust(out _availabilityFailure);
                return _available.Value;
            }
        }

        private static bool TryProbeVirtualRust(out string? failureReason)
        {
            failureReason = null;
            string expectedPath = ExpectedDllPath;

            try
            {
                if (TryProbeLoadedLibrary(expectedPath, out failureReason))
                    return true;

                if (TryProbeLoadedLibrary(DllName, out string? nameProbeFailure))
                {
                    if (string.IsNullOrEmpty(failureReason))
                        failureReason = nameProbeFailure;
                    return true;
                }

                if (string.IsNullOrEmpty(failureReason))
                {
                    if (File.Exists(expectedPath))
                    {
                        failureReason =
                            $"{expectedPath} exists but could not be loaded. Rebuild rust/VirtualRust (cargo build --release), then rebuild VirtualEditor.";
                    }
                    else
                    {
                        failureReason =
                            $"{DllName} was not found. Expected at: {expectedPath}. Run `cargo build --release` in rust/VirtualRust, then rebuild VirtualEditor.";
                    }
                }

                return false;
            }
            catch (Exception ex)
            {
                failureReason = $"Failed to load {DllName}: {ex.Message}";
                return false;
            }
        }

        internal static bool HasExport(string exportName)
        {
            if (TryLoadLibrary(ExpectedDllPath, out IntPtr pathHandle))
            {
                try
                {
                    return NativeLibrary.TryGetExport(pathHandle, exportName, out _);
                }
                finally
                {
                    NativeLibrary.Free(pathHandle);
                }
            }

            if (TryLoadLibrary(DllName, out IntPtr handle))
            {
                try
                {
                    return NativeLibrary.TryGetExport(handle, exportName, out _);
                }
                finally
                {
                    NativeLibrary.Free(handle);
                }
            }

            return false;
        }

        private static bool TryProbeLoadedLibrary(string libraryPath, out string? failureReason)
        {
            failureReason = null;
            if (!TryLoadLibrary(libraryPath, out IntPtr handle))
                return false;

            try
            {
                foreach (string export in RequiredExports)
                {
                    if (NativeLibrary.TryGetExport(handle, export, out _))
                        continue;

                    failureReason =
                        $"{libraryPath} is missing export '{export}'. Run `cargo build --release` in rust/VirtualRust, then rebuild VirtualEditor.";
                    return false;
                }

                return true;
            }
            finally
            {
                NativeLibrary.Free(handle);
            }
        }

        private static bool TryLoadLibrary(string libraryPath, out IntPtr handle)
        {
            handle = IntPtr.Zero;
            if (Path.IsPathRooted(libraryPath))
            {
                if (!File.Exists(libraryPath))
                    return false;
                return NativeLibrary.TryLoad(libraryPath, out handle);
            }

            return NativeLibrary.TryLoad(libraryPath, typeof(VirtualRustIO).Assembly, null, out handle);
        }

        internal static IntPtr ResolveDeviceProcAddr(ulong device, IntPtr namePtr)
        {
            string? name = Marshal.PtrToStringAnsi(namePtr);
            if (string.IsNullOrEmpty(name))
                return IntPtr.Zero;
            var vk = Virtual3D.Vulkan.VulkanEngine.Context.Vk;
            return (IntPtr)vk.GetDeviceProcAddr(new Silk.NET.Vulkan.Device((nint)(long)device), name);
        }
    }
}
