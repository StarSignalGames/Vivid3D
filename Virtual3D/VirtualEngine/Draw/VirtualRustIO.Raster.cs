using System;
using System.Runtime.InteropServices;

namespace Virtual3D.Draw
{
    public static partial class VirtualRustIO
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct SkyboxRecordParams
        {
            public ulong CmdBuffer;
            public ulong Pipeline;
            public ulong PipelineLayout;
            public ulong DescriptorSet;
            public ulong ColorView;
            public ulong DepthView;
            public uint RenderWidth;
            public uint RenderHeight;

            public unsafe fixed float Projection[16];
            public unsafe fixed float View[16];
            public int FroxelGridZ;
            public float EnvironmentIntensity;
        }

        public static int Raster_InitVulkan(ulong device, IntPtr getDeviceProcAddr) =>
            VR_Raster_InitVulkan(device, getDeviceProcAddr);

        public static bool Raster_TryRecordSkybox(ref SkyboxRecordParams parameters) =>
            IsAvailable && VR_Raster_RecordSkybox(ref parameters) != 0;

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_raster_init_vulkan")]
        private static extern int VR_Raster_InitVulkan(ulong device, IntPtr getDeviceProcAddr);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_raster_record_skybox")]
        private static extern int VR_Raster_RecordSkybox(ref SkyboxRecordParams parameters);
    }
}
