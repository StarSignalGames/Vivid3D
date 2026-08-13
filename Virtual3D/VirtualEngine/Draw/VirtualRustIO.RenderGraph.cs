using System;
using System.Runtime.InteropServices;

namespace Virtual3D.Draw
{
    public static partial class VirtualRustIO
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct FfiGraphPass
        {
            public uint PassId;
            public IntPtr Name;
            public IntPtr Reads;
            public uint ReadCount;
            public IntPtr Writes;
            public uint WriteCount;
            [MarshalAs(UnmanagedType.I1)]
            public bool IsCompute;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct CompiledPassNode
        {
            public uint PassId;
            public uint QueueFamily;
            public uint BarriersOffset;
            public uint BarriersCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct CompiledBarrier
        {
            public uint ResourceId;
            public uint SrcAccess;
            public uint DstAccess;
            public uint SrcStage;
            public uint DstStage;
            public uint OldLayout;
            public uint NewLayout;
        }

        public static IntPtr RenderGraph_Create()
        {
            IntPtr handle = VR_RenderGraph_Create();
            RustDebug.LogVirtualRustIO($"RenderGraph_Create() => 0x{handle:X}");
            return handle;
        }

        public static void RenderGraph_Destroy(IntPtr compiler)
        {
            if (compiler != IntPtr.Zero)
            {
                RustDebug.LogVirtualRustIO($"RenderGraph_Destroy(0x{compiler:X})");
                VR_RenderGraph_Destroy(compiler);
            }
        }

        public static void RenderGraph_Clear(IntPtr compiler) => VR_RenderGraph_Clear(compiler);

        public static void RenderGraph_AddPass(IntPtr compiler, FfiGraphPass pass) =>
            VR_RenderGraph_AddPass(compiler, ref pass);

        public static void RenderGraph_Compile(IntPtr compiler) => VR_RenderGraph_Compile(compiler);

        public static void RenderGraph_GetCompiledNodes(IntPtr compiler, out IntPtr nodes, out uint count) =>
            VR_RenderGraph_GetCompiledNodes(compiler, out nodes, out count);

        public static void RenderGraph_GetCompiledBarriers(IntPtr compiler, out IntPtr barriers, out uint count) =>
            VR_RenderGraph_GetCompiledBarriers(compiler, out barriers, out count);

        // ── DLLImports ───────────────────────────────────────────────────────────

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_render_graph_create")]
        private static extern IntPtr VR_RenderGraph_Create();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_render_graph_destroy")]
        private static extern void VR_RenderGraph_Destroy(IntPtr compiler);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_render_graph_clear")]
        private static extern void VR_RenderGraph_Clear(IntPtr compiler);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_render_graph_add_pass")]
        private static extern void VR_RenderGraph_AddPass(IntPtr compiler, ref FfiGraphPass pass);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_render_graph_compile")]
        private static extern void VR_RenderGraph_Compile(IntPtr compiler);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_render_graph_get_compiled_nodes")]
        private static extern void VR_RenderGraph_GetCompiledNodes(IntPtr compiler, out IntPtr nodes, out uint count);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_render_graph_get_compiled_barriers")]
        private static extern void VR_RenderGraph_GetCompiledBarriers(IntPtr compiler, out IntPtr barriers, out uint count);
    }
}
