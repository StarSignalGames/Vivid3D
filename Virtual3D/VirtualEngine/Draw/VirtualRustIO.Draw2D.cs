using System;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    public static partial class VirtualRustIO
    {
        public static IntPtr Draw2D_Create(int width, int height)
        {
            IntPtr handle = VR_Draw2D_Create(width, height);
            RustDebug.LogVirtualRustIO($"Draw2D_Create({width},{height}) => 0x{handle:X}");
            return handle;
        }

        public static void Draw2D_Destroy(IntPtr state)
        {
            if (state != IntPtr.Zero)
            {
                RustDebug.LogVirtualRustIO($"Draw2D_Destroy(0x{state:X})");
                VR_Draw2D_Destroy(state);
            }
        }

        public static void Draw2D_Resize(IntPtr state, int width, int height) =>
            VR_Draw2D_Resize(state, width, height);

        public static void Draw2D_Begin(IntPtr state, int blendMode, IntPtr mappedVertices, int maxVertices, ulong vboCapacityBytes, ulong whiteTextureId) =>
            VR_Draw2D_Begin(state, blendMode, mappedVertices, maxVertices, vboCapacityBytes, whiteTextureId);

        public static void Draw2D_ResetVbo(IntPtr state, IntPtr mappedVertices) =>
            VR_Draw2D_ResetVbo(state, mappedVertices);

        public static void Draw2D_AfterFlush(IntPtr state, ulong bytesWritten) =>
            VR_Draw2D_AfterFlush(state, bytesWritten);

        public static int Draw2D_GetVertexCount(IntPtr state) => VR_Draw2D_GetVertexCount(state);

        public static ulong Draw2D_GetVboOffset(IntPtr state) => VR_Draw2D_GetVboOffset(state);

        public static void Draw2D_GetProjection(IntPtr state, Span<float> projection16)
        {
            unsafe
            {
                fixed (float* p = projection16)
                    VR_Draw2D_GetProjection(state, (IntPtr)p);
            }
        }

        public static void Draw2D_GetBlurPushConstants(IntPtr state, Span<float> values4)
        {
            unsafe
            {
                fixed (float* p = values4)
                    VR_Draw2D_GetBlurPushConstants(state, (IntPtr)p);
            }
        }

        public static void Draw2D_GetRoundedPushConstants(IntPtr state, Span<float> values10)
        {
            unsafe
            {
                fixed (float* p = values10)
                    VR_Draw2D_GetRoundedPushConstants(state, (IntPtr)p);
            }
        }

        public static void Draw2D_GetScissor(IntPtr state, Span<float> scissor4)
        {
            unsafe
            {
                fixed (float* p = scissor4)
                    VR_Draw2D_GetScissor(state, (IntPtr)p);
            }
        }

        public static bool Draw2D_HasScissor(IntPtr state) => VR_Draw2D_HasScissor(state) != 0;

        public static void Draw2D_GetRenderSize(IntPtr state, out int width, out int height) =>
            VR_Draw2D_GetRenderSize(state, out width, out height);

        public static void Draw2D_PushRenderTarget(IntPtr state, int width, int height) =>
            VR_Draw2D_PushRenderTarget(state, width, height);

        public static void Draw2D_PopRenderTarget(IntPtr state) => VR_Draw2D_PopRenderTarget(state);

        public static int Draw2D_GetPipelineId(IntPtr state) => VR_Draw2D_GetPipelineId(state);

        public static ulong Draw2D_GetCurrentTextureId(IntPtr state) => VR_Draw2D_GetCurrentTextureId(state);

        public static void Draw2D_ResetCommands(IntPtr state) => VR_Draw2D_ResetCommands(state);

        public static void Draw2D_GetCommandBuffer(IntPtr state, out IntPtr buffer, out IntPtr countPtr)
        {
            VR_Draw2D_GetCommandBuffer(state, out buffer, out countPtr);
        }

        public static int Draw2D_ExecuteCommands(IntPtr state) => VR_Draw2D_ExecuteCommands(state);

        public static int Draw2D_AppendGlyphScratch(IntPtr state, IntPtr glyphs, int count) =>
            VR_Draw2D_AppendGlyphScratch(state, glyphs, count);

        public static int Draw2D_InitVulkan(ulong device, IntPtr getDeviceProcAddr) =>
            VR_Draw2D_InitVulkan(device, getDeviceProcAddr);

        public static int Draw2D_RecordFlush(ref Draw2DFlushParams parameters, ref Draw2DFlushStateOut stateOut) =>
            VR_Draw2D_RecordFlush(ref parameters, ref stateOut);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_draw2d_create")]
        private static extern IntPtr VR_Draw2D_Create(int width, int height);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_draw2d_destroy")]
        private static extern void VR_Draw2D_Destroy(IntPtr state);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_draw2d_resize")]
        private static extern void VR_Draw2D_Resize(IntPtr state, int width, int height);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_draw2d_begin")]
        private static extern void VR_Draw2D_Begin(IntPtr state, int blendMode, IntPtr mappedVertices, int maxVertices, ulong vboCapacityBytes, ulong whiteTextureId);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_draw2d_reset_vbo")]
        private static extern void VR_Draw2D_ResetVbo(IntPtr state, IntPtr mappedVertices);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_draw2d_after_flush")]
        private static extern void VR_Draw2D_AfterFlush(IntPtr state, ulong bytesWritten);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_draw2d_get_vertex_count")]
        private static extern int VR_Draw2D_GetVertexCount(IntPtr state);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_draw2d_get_vbo_offset")]
        private static extern ulong VR_Draw2D_GetVboOffset(IntPtr state);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_draw2d_get_projection")]
        private static extern void VR_Draw2D_GetProjection(IntPtr state, IntPtr projection16);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_draw2d_get_blur_push_constants")]
        private static extern void VR_Draw2D_GetBlurPushConstants(IntPtr state, IntPtr values4);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_draw2d_get_rounded_push_constants")]
        private static extern void VR_Draw2D_GetRoundedPushConstants(IntPtr state, IntPtr values10);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_draw2d_get_scissor")]
        private static extern void VR_Draw2D_GetScissor(IntPtr state, IntPtr scissor4);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_draw2d_has_scissor")]
        private static extern int VR_Draw2D_HasScissor(IntPtr state);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_draw2d_get_render_size")]
        private static extern void VR_Draw2D_GetRenderSize(IntPtr state, out int width, out int height);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_draw2d_push_render_target")]
        private static extern void VR_Draw2D_PushRenderTarget(IntPtr state, int width, int height);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_draw2d_pop_render_target")]
        private static extern void VR_Draw2D_PopRenderTarget(IntPtr state);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_draw2d_get_pipeline_id")]
        private static extern int VR_Draw2D_GetPipelineId(IntPtr state);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_draw2d_get_current_texture_id")]
        private static extern ulong VR_Draw2D_GetCurrentTextureId(IntPtr state);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_draw2d_reset_commands")]
        private static extern void VR_Draw2D_ResetCommands(IntPtr state);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_draw2d_get_command_buffer")]
        private static extern void VR_Draw2D_GetCommandBuffer(IntPtr state, out IntPtr buffer, out IntPtr countPtr);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_draw2d_execute_commands")]
        private static extern int VR_Draw2D_ExecuteCommands(IntPtr state);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_draw2d_append_glyph_scratch")]
        private static extern int VR_Draw2D_AppendGlyphScratch(IntPtr state, IntPtr glyphs, int count);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_draw2d_init_vulkan")]
        private static extern int VR_Draw2D_InitVulkan(ulong device, IntPtr getDeviceProcAddr);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_draw2d_record_flush")]
        private static extern int VR_Draw2D_RecordFlush(ref Draw2DFlushParams parameters, ref Draw2DFlushStateOut stateOut);
    }
}
