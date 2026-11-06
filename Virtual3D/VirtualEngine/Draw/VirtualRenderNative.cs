using System;
using System.Runtime.InteropServices;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Loads VirtualRender.dll beside the C# Vulkan frame.
    /// The DLL borrows the device and records the vis-buffer draw.
    /// The swapchain and every other pass stay in C#. MSAA, wireframe, and ODO
    /// vis draws stay on the C# path.
    /// </summary>
    internal static class VirtualRenderNative
    {
        private const string DllName = NativeLibNames.VirtualRender;
        private const uint AbiVersion = 1;

        private static int _loadState;
        private static ulong _boundDevice;
        private static bool _logged;

        static VirtualRenderNative()
        {
            NativeLibraryBootstrap.EnsureRegistered();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DeviceDesc
        {
            public ulong Instance;
            public ulong PhysicalDevice;
            public ulong Device;
            public ulong GraphicsQueue;
            public ulong ComputeQueue;
            public uint GraphicsQueueFamily;
            public uint ComputeQueueFamily;
        }

        public const uint PassVisBuffer = 1u;
        public const uint PassResolve = 2u;
        public const uint PassShadow = 4u;
        public const uint PassDeferred = 8u;
        public const uint PassCluster = 16u;
        public const uint PassWater = 32u;
        public const uint PassHiZ = 64u;

        public static bool IsResident => _loadState > 0 && _boundDevice != 0;

        /// <summary>0 until a ported pass is enabled. C# records every pass while this is 0.</summary>
        public static uint PassMask => IsResident ? vr_get_pass_mask() : 0;

        public static bool UsesNative(uint passBit) => passBit != 0 && (PassMask & passBit) != 0;

        public static void NotifyFrame(VulkanRTContext ctx)
        {
            if (ctx == null || !EnsureLoaded())
                return;

            ulong device = (ulong)(long)ctx.Device.Handle;
            if (device == 0)
                return;

            if (_boundDevice != device)
            {
                var desc = new DeviceDesc
                {
                    Instance = (ulong)(long)ctx.Instance.Handle,
                    PhysicalDevice = (ulong)(long)ctx.PhysicalDevice.Handle,
                    Device = device,
                    GraphicsQueue = (ulong)(long)ctx.Queue.Handle,
                    ComputeQueue = (ulong)(long)ctx.ComputeQueue.Handle,
                    GraphicsQueueFamily = ctx.QueueFamilyIndex,
                    ComputeQueueFamily = ctx.ComputeQueueFamilyIndex,
                };
                if (vr_bind_device(ref desc) == 0)
                    return;
                _boundDevice = device;
                vr_set_pass_mask(PassVisBuffer | PassResolve | PassShadow | PassDeferred | PassCluster | PassWater | PassHiZ);
                if (!_logged)
                {
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[VirtualRender] DLL resident. Vis-buffer, resolve, shadow maps, deferred shading, cluster compute, water surfaces, and Hi-Z record in C++; descriptor writes go through the DLL. Swapchain stays in C#.");
                    _logged = true;
                }
            }

            vr_frame_tick();
        }

        private static bool EnsureLoaded()
        {
            if (_loadState != 0)
                return _loadState > 0;

            try
            {
                _loadState = vr_abi_version() == AbiVersion ? 1 : -1;
                if (_loadState < 0 && !_logged)
                {
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[VirtualRender] DLL ABI mismatch; raster stays in C#.");
                    _logged = true;
                }
            }
            catch (DllNotFoundException)
            {
                _loadState = -1;
                if (!_logged)
                {
                    string detail = NativeLibraryBootstrap.VirtualRenderLoadError;
                    Console.WriteLine(string.IsNullOrEmpty(detail)
                        ? $"[VirtualRender] {NativeLibNames.VirtualRenderFile} not found; raster stays in C#."
                        : $"[VirtualRender] {detail}; raster stays in C#.");
                    _logged = true;
                }
            }
            catch (EntryPointNotFoundException)
            {
                _loadState = -1;
                if (!_logged)
                {
                    Console.WriteLine($"[VirtualRender] {NativeLibNames.VirtualRenderFile} is missing the shell exports; raster stays in C#.");
                    _logged = true;
                }
            }

            return _loadState > 0;
        }

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern uint vr_abi_version();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int vr_bind_device(ref DeviceDesc desc);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern uint vr_get_pass_mask();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern uint vr_frame_tick();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern void vr_set_pass_mask(uint mask);

        [StructLayout(LayoutKind.Sequential)]
        internal struct VisSubPass
        {
            public ulong Pipeline;
            public ulong InstanceBuffer;
            public ulong IndirectBuffer;
            public uint DrawCount;
            public uint CullMode;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal unsafe struct VisBufferPass
        {
            public ulong Cmd;
            public ulong PipelineLayout;
            public ulong ResolveSet;
            public ulong TextureSet;
            public ulong IndexBuffer;
            public ulong ColorView;
            public ulong DepthView;
            public uint Width;
            public uint Height;
            public uint PushSize;
            public uint DynamicDepthCull;
            public fixed float Push[52];
            public VisSubPass Culled;
            public VisSubPass NoCull;
            public uint DrawStride;
            public uint Pad;
        }

        public static unsafe bool RecordVisBuffer(ref VisBufferPass pass)
        {
            if (!EnsureLoaded())
                return false;
            try
            {
                return vr_record_vis_buffer(ref pass) != 0;
            }
            catch (EntryPointNotFoundException)
            {
                if (!_logged)
                {
                    Console.WriteLine("[VirtualRender] vis-buffer export missing; that pass stays in C#.");
                    _logged = true;
                }
                _loadState = -1;
                return false;
            }
        }

        public static void DisablePass(uint passBit)
        {
            if (!EnsureLoaded() || passBit == 0)
                return;
            try
            {
                uint mask = vr_get_pass_mask();
                vr_set_pass_mask(mask & ~passBit);
            }
            catch (EntryPointNotFoundException)
            {
                _loadState = -1;
            }
        }

        /// <summary>
        /// Stop native recording before SceneView / raster dispose (avoids C++ touching
        /// command buffers while C# destroys pipelines — exit was 0xc0000409).
        /// </summary>
        public static void SuspendForTeardown()
        {
            if (_loadState <= 0 || _boundDevice == 0)
                return;
            try
            {
                vr_set_pass_mask(0);
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[VirtualRender] Suspended for teardown (pass mask 0).");
            }
            catch (Exception ex)
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[VirtualRender] SuspendForTeardown: {ex.Message}");
            }
        }

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int vr_record_vis_buffer(ref VisBufferPass pass);

        [StructLayout(LayoutKind.Sequential)]
        internal unsafe struct ResolvePass
        {
            public ulong Cmd;
            public ulong Pipeline;
            public ulong PipelineLayout;
            public ulong ResolveSet;
            public ulong TextureSet;
            public ulong VisSet;
            public fixed ulong ColorViews[5];
            public uint Width;
            public uint Height;
            public uint DynamicDepthCull;
            public uint PushSize;
            public fixed float Push[8];
            public float LinearDepthClear;
            public uint Pad;
        }

        public static unsafe bool RecordResolve(ref ResolvePass pass)
        {
            if (!EnsureLoaded())
                return false;
            try
            {
                return vr_record_resolve(ref pass) != 0;
            }
            catch (EntryPointNotFoundException)
            {
                DisablePass(PassResolve);
                return false;
            }
        }

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int vr_record_resolve(ref ResolvePass pass);

        [StructLayout(LayoutKind.Sequential)]
        internal unsafe struct ShadowIndirectPass
        {
            public ulong Cmd;
            public ulong Pipeline;
            public ulong PipelineLayout;
            public ulong DescriptorSet;
            public ulong IndexBuffer;
            public ulong IndirectBuffer;
            public uint DrawCount;
            public uint DrawStride;
            public uint PushSize;
            /// <summary>Byte offset into <see cref="IndirectBuffer"/>. Point-light faces pack a culled command list here.</summary>
            public uint IndirectOffset;
            public fixed float Push[40];
        }

        public static unsafe bool RecordShadowIndirect(ref ShadowIndirectPass pass)
        {
            if (!EnsureLoaded())
                return false;
            try
            {
                return vr_record_shadow_indirect(ref pass) != 0;
            }
            catch (EntryPointNotFoundException)
            {
                DisablePass(PassShadow);
                return false;
            }
        }

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int vr_record_shadow_indirect(ref ShadowIndirectPass pass);

        [StructLayout(LayoutKind.Sequential)]
        internal unsafe struct DeferredPass
        {
            public ulong Cmd;
            public ulong Pipeline;
            public ulong PipelineLayout;
            public fixed ulong Sets[3];
            public ulong ColorView;
            public uint Width;
            public uint Height;
            public uint Clear;
            public uint PushSize;
            public fixed float Push[64];
        }

        public static unsafe bool RecordDeferred(ref DeferredPass pass)
        {
            if (!EnsureLoaded())
                return false;
            try
            {
                return vr_record_deferred(ref pass) != 0;
            }
            catch (EntryPointNotFoundException)
            {
                DisablePass(PassDeferred);
                return false;
            }
        }

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int vr_record_deferred(ref DeferredPass pass);

        [StructLayout(LayoutKind.Sequential)]
        internal unsafe struct ClusterComputePass
        {
            public ulong Cmd;
            public ulong GenPipeline;
            public ulong CullPipeline;
            public ulong GenLayout;
            public ulong CullLayout;
            public ulong DescriptorSet;
            public ulong CounterBuffer;
            public uint GridX;
            public uint GridY;
            public uint GridZ;
            public uint PushSize;
            public fixed float Push[64];
        }

        public static unsafe bool RecordClusterCompute(ref ClusterComputePass pass)
        {
            if (!EnsureLoaded())
                return false;
            try
            {
                return vr_record_cluster_compute(ref pass) != 0;
            }
            catch (EntryPointNotFoundException)
            {
                DisablePass(PassCluster);
                return false;
            }
        }

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int vr_record_cluster_compute(ref ClusterComputePass pass);

        [StructLayout(LayoutKind.Sequential)]
        internal unsafe struct WaterDraw
        {
            public ulong VertexBuffer;
            public ulong IndexBuffer;
            public uint IndexCount;
            public uint FirstIndex;
            public uint Pad0;
            public uint Pad1;
            public fixed float Push[64];
        }

        [StructLayout(LayoutKind.Sequential)]
        internal unsafe struct WaterPass
        {
            public ulong Cmd;
            public ulong Pipeline;
            public ulong PipelineLayout;
            public ulong DescriptorSet;
            public ulong ColorView;
            public ulong LinearDepthView;
            public ulong DepthView;
            public uint Width;
            public uint Height;
            public uint DynamicDepthCull;
            public uint DrawCount;
            public nint Draws;
        }

        public static unsafe bool RecordWater(ref WaterPass pass)
        {
            if (!EnsureLoaded())
                return false;
            try
            {
                return vr_record_water(ref pass) != 0;
            }
            catch (EntryPointNotFoundException)
            {
                DisablePass(PassWater);
                return false;
            }
        }

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int vr_record_water(ref WaterPass pass);

        [StructLayout(LayoutKind.Sequential)]
        internal unsafe struct HiZPass
        {
            public ulong Cmd;
            public ulong Pipeline;
            public ulong PipelineLayout;
            public ulong DepthImage;
            public uint Width;
            public uint Height;
            public uint MipLevels;
            public uint Pad;
            public fixed ulong DescriptorSets[16];
        }

        public static unsafe bool RecordHiZ(ref HiZPass pass)
        {
            if (!EnsureLoaded())
                return false;
            try
            {
                return vr_record_hiz(ref pass) != 0;
            }
            catch (EntryPointNotFoundException)
            {
                DisablePass(PassHiZ);
                return false;
            }
        }

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int vr_record_hiz(ref HiZPass pass);

        [StructLayout(LayoutKind.Sequential)]
        internal struct DescImage
        {
            public ulong View;
            public ulong Sampler;
            public uint Layout;
            public uint Pad;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct DescBuffer
        {
            public ulong Buffer;
            public ulong Offset;
            public ulong Range;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct DescWrite
        {
            public ulong Set;
            public uint Binding;
            public uint ArrayElement;
            public uint Type;
            public uint Count;
            public uint ResourceIndex;
            public uint Pad;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal unsafe struct DescBatch
        {
            public uint WriteCount;
            public uint ImageCount;
            public uint BufferCount;
            public uint Pad;
            public DescWrite* Writes;
            public DescImage* Images;
            public DescBuffer* Buffers;
        }

        private static int _descExport;

        public static unsafe bool WriteDescriptors(ref DescBatch batch)
        {
            if (_descExport < 0 || !EnsureLoaded())
                return false;
            try
            {
                bool ok = vr_write_descriptors(ref batch) != 0;
                _descExport = 1;
                return ok;
            }
            catch (EntryPointNotFoundException)
            {
                _descExport = -1;
                if (!_logged)
                {
                    Console.WriteLine("[VirtualRender] descriptor export missing; descriptor writes stay in C#.");
                    _logged = true;
                }
                return false;
            }
        }

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int vr_write_descriptors(ref DescBatch batch);
    }
}
