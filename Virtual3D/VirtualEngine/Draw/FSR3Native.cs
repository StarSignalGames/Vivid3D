using System;
using System.Runtime.InteropServices;

namespace Virtual3D.Draw
{
    public static class FSR3Native
    {
        private const string DLL_NAME = NativeLibNames.LFCAccelerator;

        static FSR3Native()
        {
            NativeLibraryBootstrap.EnsureRegistered();
        }

        [DllImport(DLL_NAME, CallingConvention = CallingConvention.Cdecl)]
        public static extern int FSR_Init(
            IntPtr vkInstance,
            IntPtr vkDevice,
            IntPtr vkPhysicalDevice,
            IntPtr vkGetDeviceProcAddr,
            int renderWidth,
            int renderHeight,
            int displayWidth,
            int displayHeight);

        [DllImport(DLL_NAME, CallingConvention = CallingConvention.Cdecl)]
        public static extern void FSR_Destroy();

        [DllImport(DLL_NAME, CallingConvention = CallingConvention.Cdecl)]
        public static extern void FSR_ConfigureThinFeatureStability();

        [DllImport(DLL_NAME, CallingConvention = CallingConvention.Cdecl)]
        public static extern int FSR_Upscale(
            IntPtr cmd,
            IntPtr @in,
            IntPtr vel,
            IntPtr depth,
            IntPtr @out,
            IntPtr reactive,
            int w, int h,
            float jX, float jY,
            float reset,
            float exp,
            float dt,
            float camNear,
            float camFar,
            float camFov);
    }
}
