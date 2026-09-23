using System;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    public static partial class VirtualRustIO
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate void GameRendererHostFn(IntPtr userData);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate void GameRendererHostRenderFn(IntPtr userData, ref GameRendererRenderParams parameters);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate void GameRendererHostEnsureResourcesFn(IntPtr userData, int width, int height);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate void GameRendererHostSyncFrameFn(IntPtr userData, int frameIndex, int frameCount);

        [StructLayout(LayoutKind.Sequential)]
        public struct GameRendererHostVtable
        {
            public IntPtr UserData;
            public IntPtr Bake;
            public IntPtr SyncFromGraph;
            public IntPtr SyncFrameToHost;
            public IntPtr Render;
            public IntPtr Wait;
            public IntPtr Dispose;
            public IntPtr EnsureResources;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct GameRendererRenderParams
        {
            public ulong RtHandle;
            public ulong CameraHandle;
            public ulong GraphHandle;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct GameRendererConfig
        {
            public uint DisableCommandCache;
            public uint EnableEditorGpuCull;
            public uint EnableShadowMapCache;
            public uint HalfResShading;
            public uint HalfResResolve;
            public uint ResolveTileSkip;
            public uint GpuDrivenInstances;
            public uint MeshLodEnabled;
            public uint EnableEmissiveBloom;
            public float EmissiveBloomIntensity;
            public float EmissiveBloomBlurRadius;
            public int EmissiveBloomBlurPasses;
            public float EmissiveBloomBoost;
            public float EmissiveBloomThreshold;
        }

        public static IntPtr GameRenderer_Create(ref GameRendererHostVtable host) =>
            VR_GameRenderer_Create(ref host);

        public static void GameRenderer_Destroy(IntPtr state) => VR_GameRenderer_Destroy(state);

        public static void GameRenderer_SetCurrent(IntPtr state) => VR_GameRenderer_SetCurrent(state);

        public static void GameRenderer_Update(IntPtr state, float dt) => VR_GameRenderer_Update(state, dt);

        public static void GameRenderer_Bake(IntPtr state) => VR_GameRenderer_Bake(state);

        public static void GameRenderer_SyncFromGraph(IntPtr state) => VR_GameRenderer_SyncFromGraph(state);

        public static void GameRenderer_Render(IntPtr state, ref GameRendererRenderParams parameters) =>
            VR_GameRenderer_Render(state, ref parameters);

        public static void GameRenderer_Wait(IntPtr state) => VR_GameRenderer_Wait(state);

        public static void GameRenderer_InvalidateCache(IntPtr state) => VR_GameRenderer_InvalidateCache(state);

        public static void GameRenderer_SetRenderScale(IntPtr state, float scale, int width, int height) =>
            VR_GameRenderer_SetRenderScale(state, scale, width, height);

        public static void GameRenderer_ToggleUpscaling(IntPtr state) => VR_GameRenderer_ToggleUpscaling(state);

        public static void GameRenderer_DisposeHost(IntPtr state) => VR_GameRenderer_Dispose(state);

        public static void GameRenderer_EnsureResources(IntPtr state, int width, int height) =>
            VR_GameRenderer_EnsureResources(state, width, height);

        public static int GameRenderer_GetFrameIndex(IntPtr state) => VR_GameRenderer_GetFrameIndex(state);

        public static int GameRenderer_GetFrameCount(IntPtr state) => VR_GameRenderer_GetFrameCount(state);

        public static void GameRenderer_SetCameraPlanes(IntPtr state, float nearPlane, float farPlane, float fov) =>
            VR_GameRenderer_SetCameraPlanes(state, nearPlane, farPlane, fov);

        public static void GameRenderer_SetJitter(IntPtr state, float x, float y) =>
            VR_GameRenderer_SetJitter(state, x, y);

        public static void GameRenderer_GetJitter(IntPtr state, out float x, out float y) =>
            VR_GameRenderer_GetJitter(state, out x, out y);

        public static void GameRenderer_SetUpscaling(IntPtr state, int upscaling) =>
            VR_GameRenderer_SetUpscaling(state, upscaling);

        public static int GameRenderer_GetUpscaling(IntPtr state) => VR_GameRenderer_GetUpscaling(state);

        public static float GameRenderer_GetRenderScale(IntPtr state) => VR_GameRenderer_GetRenderScale(state);

        public static void GameRenderer_SetEnableVolumetricFog(IntPtr state, bool enabled) =>
            VR_GameRenderer_SetEnableVolumetricFog(state, enabled ? 1u : 0u);

        public static uint GameRenderer_GetEnableVolumetricFog(IntPtr state) =>
            VR_GameRenderer_GetEnableVolumetricFog(state);

        public static void GameRenderer_SetConfig(ref GameRendererConfig config) =>
            VR_GameRenderer_SetConfig(ref config);

        public static void GameRenderer_GetConfig(IntPtr state, out GameRendererConfig config) =>
            VR_GameRenderer_GetConfig(state, out config);

        public static void GameRenderer_SetHasAnyRtNodes(IntPtr state, bool value) =>
            VR_GameRenderer_SetHasAnyRtNodes(state, value ? 1u : 0u);

        public static void GameRenderer_SyncFrameFromEngine(IntPtr state, int frameIndex, int frameCount) =>
            VR_GameRenderer_SyncFrameFromEngine(state, frameIndex, frameCount);

        public static void GameRenderer_MarkDirtyBake(IntPtr state, int frames) =>
            VR_GameRenderer_MarkDirtyBake(state, frames);

        public static int GameRenderer_ConsumeDirtyBake(IntPtr state) => VR_GameRenderer_ConsumeDirtyBake(state);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_game_renderer_create")]
        private static extern IntPtr VR_GameRenderer_Create(ref GameRendererHostVtable host);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_game_renderer_destroy")]
        private static extern void VR_GameRenderer_Destroy(IntPtr state);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_game_renderer_set_current")]
        private static extern void VR_GameRenderer_SetCurrent(IntPtr state);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_game_renderer_update")]
        private static extern void VR_GameRenderer_Update(IntPtr state, float dt);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_game_renderer_bake")]
        private static extern void VR_GameRenderer_Bake(IntPtr state);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_game_renderer_sync_from_graph")]
        private static extern void VR_GameRenderer_SyncFromGraph(IntPtr state);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_game_renderer_render")]
        private static extern void VR_GameRenderer_Render(IntPtr state, ref GameRendererRenderParams parameters);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_game_renderer_wait")]
        private static extern void VR_GameRenderer_Wait(IntPtr state);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_game_renderer_invalidate_cache")]
        private static extern void VR_GameRenderer_InvalidateCache(IntPtr state);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_game_renderer_set_render_scale")]
        private static extern void VR_GameRenderer_SetRenderScale(IntPtr state, float scale, int width, int height);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_game_renderer_toggle_upscaling")]
        private static extern void VR_GameRenderer_ToggleUpscaling(IntPtr state);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_game_renderer_dispose")]
        private static extern void VR_GameRenderer_Dispose(IntPtr state);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_game_renderer_ensure_resources")]
        private static extern void VR_GameRenderer_EnsureResources(IntPtr state, int width, int height);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_game_renderer_get_frame_index")]
        private static extern int VR_GameRenderer_GetFrameIndex(IntPtr state);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_game_renderer_get_frame_count")]
        private static extern int VR_GameRenderer_GetFrameCount(IntPtr state);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_game_renderer_set_camera_planes")]
        private static extern void VR_GameRenderer_SetCameraPlanes(IntPtr state, float nearPlane, float farPlane, float fov);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_game_renderer_set_jitter")]
        private static extern void VR_GameRenderer_SetJitter(IntPtr state, float x, float y);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_game_renderer_get_jitter")]
        private static extern void VR_GameRenderer_GetJitter(IntPtr state, out float x, out float y);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_game_renderer_set_upscaling")]
        private static extern void VR_GameRenderer_SetUpscaling(IntPtr state, int upscaling);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_game_renderer_get_upscaling")]
        private static extern int VR_GameRenderer_GetUpscaling(IntPtr state);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_game_renderer_get_render_scale")]
        private static extern float VR_GameRenderer_GetRenderScale(IntPtr state);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_game_renderer_set_enable_volumetric_fog")]
        private static extern void VR_GameRenderer_SetEnableVolumetricFog(IntPtr state, uint enabled);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_game_renderer_get_enable_volumetric_fog")]
        private static extern uint VR_GameRenderer_GetEnableVolumetricFog(IntPtr state);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_game_renderer_set_config")]
        private static extern void VR_GameRenderer_SetConfig(ref GameRendererConfig config);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_game_renderer_get_config")]
        private static extern void VR_GameRenderer_GetConfig(IntPtr state, out GameRendererConfig config);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_game_renderer_set_has_any_rt_nodes")]
        private static extern void VR_GameRenderer_SetHasAnyRtNodes(IntPtr state, uint value);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_game_renderer_sync_frame_from_engine")]
        private static extern void VR_GameRenderer_SyncFrameFromEngine(IntPtr state, int frameIndex, int frameCount);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_game_renderer_mark_dirty_bake")]
        private static extern void VR_GameRenderer_MarkDirtyBake(IntPtr state, int frames);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_game_renderer_consume_dirty_bake")]
        private static extern int VR_GameRenderer_ConsumeDirtyBake(IntPtr state);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_raster_record_shadow_pass")]
        internal static extern unsafe int Raster_RecordShadowPass(ShadowPassParams* pParams);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_raster_record_vis_buffer")]
        internal static extern unsafe int Raster_RecordVisBuffer(VisBufferPassParams* pParams);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_raster_record_resolve")]
        internal static extern unsafe int Raster_RecordResolve(ResolvePassParams* pParams);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_raster_record_gbuffer_upsample")]
        internal static extern unsafe int Raster_RecordGBufferUpsample(GBufferUpsamplePassParams* pParams);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_raster_record_lighting_upsample")]
        internal static extern unsafe int Raster_RecordLightingUpsample(LightingUpsamplePassParams* pParams);

        // ── Shadow pass structs (mirror rust/vulkan/raster/shadow.rs) ──────────

        /// Mirrors Rust `ShadowPushConstants`.
        /// Model(64) + View(64) + Proj(64) + LightPos+Far(16) + VertexAddr+AlbedoIdx+LightType(16) + AlbedoColor(16) = 240 bytes.
        [StructLayout(LayoutKind.Sequential)]
        public unsafe struct ShadowPushConstantsRust
        {
            public fixed float Model[16];
            public fixed float View[16];
            public fixed float Proj[16];
            public fixed float LightPos[3];
            public float FarPlane;
            public ulong VertexAddress;
            public int AlbedoMapIdx;
            public int LightType;
            public fixed float AlbedoColor[4];
        }

        /// Mirrors Rust `ShadowDrawCall`.
        [StructLayout(LayoutKind.Sequential)]
        public struct ShadowDrawCall
        {
            public ShadowPushConstantsRust Push;
            public ulong IndexBuffer;
            public ulong IndexBufferOffset;
            public uint IndexCount;
            public uint FirstIndex;
            public ulong Pad; // alignment
        }

        /// Mirrors Rust `ShadowSubPass`.
        [StructLayout(LayoutKind.Sequential)]
        public struct ShadowSubPass
        {
            public ulong DepthView;
            public uint ShadowRes;
            public uint DrawCount;
            public uint DrawOffset;
            public ulong Pipeline;
            public uint Pad;
        }

        // ── Bloom pass structs (mirror rust/vulkan/raster/bloom.rs) ──────────────────

        [StructLayout(LayoutKind.Sequential)]
        public struct BloomPrefilterPushRust
        {
            public float SrcResX, SrcResY, Boost, Threshold;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BloomPrefilterPassParams
        {
            public ulong CmdBuffer;
            public ulong Pipeline;
            public ulong PipelineLayout;
            public ulong DescriptorSet;
            public ulong OutputView;
            public uint BloomWidth;
            public uint BloomHeight;
            public BloomPrefilterPushRust Push;
            public ulong Pad;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BloomBlurPassParams
        {
            public ulong CmdBuffer;
            public ulong Pipeline;
            public ulong PipelineLayout;
            public ulong HorizDs;
            public ulong VertDs;
            public ulong BloomMip0Image;
            public ulong BloomTempImage;
            public uint BloomWidth;
            public uint BloomHeight;
            public uint Iterations;
            public float BlurRadius;
        }

        /// <summary>Single blur dispatch — barriers are recorded by C# VulkanSync.</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct BloomBlurDispatchParams
        {
            public ulong CmdBuffer;
            public ulong Pipeline;
            public ulong PipelineLayout;
            public ulong DescriptorSet;
            public uint BloomWidth;
            public uint BloomHeight;
            public float BlurRadius;
            public uint Horizontal; // 1 = horizontal, 0 = vertical
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BloomCompositePushRust
        {
            public float ResX, ResY, Intensity, Pad;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BloomCompositePassParams
        {
            public ulong CmdBuffer;
            public ulong Pipeline;
            public ulong PipelineLayout;
            public ulong DescriptorSet;
            public ulong OutputView;
            public uint RenderWidth;
            public uint RenderHeight;
            public uint LoadOpIsLoad;
            public BloomCompositePushRust Push;
            public ulong Pad;
        }

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_raster_record_bloom_prefilter")]
        internal static extern unsafe int Raster_RecordBloomPrefilter(BloomPrefilterPassParams* p);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_raster_record_bloom_blur")]
        internal static extern unsafe int Raster_RecordBloomBlur(BloomBlurPassParams* p);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_raster_record_bloom_blur_dispatch")]
        internal static extern unsafe int Raster_RecordBloomBlurDispatch(BloomBlurDispatchParams* p);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_raster_record_bloom_composite")]
        internal static extern unsafe int Raster_RecordBloomComposite(BloomCompositePassParams* p);

        // ── Clustered lighting pass structs (mirror rust/vulkan/raster/clustered_lighting.rs) ──

        /// Mirrors Rust `ClusterPushConstants` (256 bytes, explicit layout).
        [StructLayout(LayoutKind.Explicit, Size = 256)]
        public struct ClusterPushConstantsRust
        {
            [FieldOffset(0)]   public Matrix4 InverseProjection;
            [FieldOffset(64)]  public Matrix4 View;
            [FieldOffset(128)] public Matrix4 InverseView;
            [FieldOffset(192)] public Vector3 CamPos;
            [FieldOffset(204)] public float Near;
            [FieldOffset(208)] public float Far;
            /// <summary>Cluster cull / volumetric. Lighting pass overlays EnvironmentIntensity.</summary>
            [FieldOffset(212)] public int LightCount;
            /// <summary>Lighting pass — overlaps LightCount (deferred frag reads float @212).</summary>
            [FieldOffset(212)] public float EnvironmentIntensity;
            [FieldOffset(216)] public Vector2 Resolution;
            [FieldOffset(224)] public Vector2 Jitter;
            [FieldOffset(232)] public float VolNear;
            [FieldOffset(236)] public float VolFar;
            [FieldOffset(240)] public Vector3i GridSize;
            [FieldOffset(252)] public int FroxelGridZ;
        }

        /// Mirrors Rust `ClusteredLightingPassParams`.
        [StructLayout(LayoutKind.Sequential)]
        public struct ClusteredLightingPassParams
        {
            public ulong CmdBuffer;
            public ulong Pipeline;
            public ulong PipelineLayout;
            public ulong DsGBuffer;
            public ulong DsCluster;
            public ulong DsShadow;
            public ulong OutputView;
            public uint PassWidth;
            public uint PassHeight;
            public uint LoadOpIsLoad;
            public uint Pad;
            public ClusterPushConstantsRust Push;
        }

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_raster_record_clustered_lighting")]
        internal static extern unsafe int Raster_RecordClusteredLighting(ClusteredLightingPassParams* pParams);

        // ── Half-res upsample structs (mirror rust/vulkan/raster/half_res_upsample.rs) ──

        /// Mirrors Rust `GBufferUpsampleSubPass` (64 bytes).
        [StructLayout(LayoutKind.Sequential)]
        public struct GBufferUpsampleSubPassRust
        {
            public ulong Pipeline;
            public ulong PipelineLayout;
            public ulong DescriptorSet;
            public ulong OutputView;
            public uint FullWidth;
            public uint FullHeight;
            public uint HalfWidth;
            public uint HalfHeight;
            public int SampleComponents;
            public int DepthGuideScale;
            public int NormalGuideScale;
            public int Pad;
        }

        /// Mirrors Rust `GBufferUpsamplePassParams`.
        [StructLayout(LayoutKind.Sequential)]
        public struct GBufferUpsamplePassParams
        {
            public ulong CmdBuffer;
            public uint SubPassCount;
            public uint Pad;
            public GBufferUpsampleSubPassRust SubPass0;
            public GBufferUpsampleSubPassRust SubPass1;
            public GBufferUpsampleSubPassRust SubPass2;
            public GBufferUpsampleSubPassRust SubPass3;
        }

        /// Mirrors Rust `LightingUpsamplePassParams`.
        [StructLayout(LayoutKind.Sequential)]
        public struct LightingUpsamplePassParams
        {
            public ulong CmdBuffer;
            public ulong Pipeline;
            public ulong PipelineLayout;
            public ulong DescriptorSet;
            public ulong OutputView;
            public uint FullWidth;
            public uint FullHeight;
            public uint HalfWidth;
            public uint HalfHeight;
            public uint Pad0, Pad1, Pad2;
        }

        // ── Resolve pass structs (mirror rust/vulkan/raster/resolve.rs) ─────────────

        /// Mirrors Rust `ResolvePushConstants` (32 bytes, SPIR-V padded).
        [StructLayout(LayoutKind.Sequential)]
        public struct ResolvePushConstantsRust
        {
            public float ScreenSizeX, ScreenSizeY;
            public float JitterX, JitterY;
            public uint TargetMaterialIndex;
            public uint VisSampleScale;
            public uint EnableTileSkip;
            public uint Padding;
        }

        /// Mirrors Rust `ResolvePassParams`.
        [StructLayout(LayoutKind.Sequential)]
        public unsafe struct ResolvePassParams
        {
            public ulong CmdBuffer;
            public ulong Pipeline;
            public ulong PipelineLayout;
            public ulong ResolveDS;
            public ulong TextureDS;
            public ulong VisBufferDS;
            public fixed ulong ColorViews[5]; // [color, albedo, normal, velocity, linearDepth]
            public uint PassWidth;
            public uint PassHeight;
            public ResolvePushConstantsRust Push;
            public ulong Pad;
        }

        // ── Vis buffer pass structs (mirror rust/vulkan/raster/vis_buffer.rs) ───────

        /// Mirrors Rust `VisPushConstants` (3 × mat4 + clip vec4 = 208 bytes).
        [StructLayout(LayoutKind.Sequential)]
        public unsafe struct VisPushConstantsRust
        {
            public fixed float ViewProj[16];
            public fixed float View[16];
            public fixed float PrevViewProj[16];
            public float ClipPlaneX, ClipPlaneY, ClipPlaneZ, ClipPlaneW;
        }

        /// Mirrors Rust `VisSubPass`.
        [StructLayout(LayoutKind.Sequential)]
        public struct VisSubPass
        {
            public ulong Pipeline;
            public ulong InstanceBuffer;
            public ulong IndirectBuffer;
            public uint DrawCount;
            public uint Pad;
        }

        /// Mirrors Rust `VisBufferPassParams`.
        [StructLayout(LayoutKind.Sequential)]
        public unsafe struct VisBufferPassParams
        {
            public ulong CmdBuffer;
            public ulong PipelineLayout;
            public ulong ResolveDescriptorSet;
            public ulong TextureDescriptorSet;
            public ulong GlobalIndexBuffer;
            public VisPushConstantsRust Push;
            public uint RenderWidth;
            public uint RenderHeight;
            public fixed ulong ColorViews[7];
            public uint ColorAttachmentCount;
            public ulong DepthView;
            public VisSubPass Culled;
            public VisSubPass NoCull;
            public uint DrawCommandStride;
            public uint Pad;
        }

        /// Mirrors Rust `ShadowPassParams`.
        [StructLayout(LayoutKind.Sequential)]
        public unsafe struct ShadowPassParams
        {
            public ulong CmdBuffer;
            public ulong PipelineLayout;
            public ulong TextureDescriptorSet;
            public ShadowSubPass* SubPasses;
            public uint SubPassCount;
            public ShadowDrawCall* DrawCalls;
            public uint DrawCallCount;
        }

        // ── Volumetric fog pass (mirrors rust/vulkan/raster/volumetric.rs) ─────

        /// Mirrors Rust `VolumetricFogPassParams`.
        [StructLayout(LayoutKind.Sequential)]
        public struct VolumetricFogPassParams
        {
            public ulong Cmd;               // offset 0

            public uint FroxelW;            // offset 8
            public uint FroxelH;            // offset 12
            public uint FroxelD;            // offset 16
            public uint Pad;                // offset 20

            // Pass 1: Inject
            public ulong InjectPipeline;        // offset 24
            public ulong InjectPipelineLayout;  // offset 32
            public ulong InjectDs0;             // offset 40
            public ulong InjectDs1;             // offset 48

            // Passes 2-4: Blur
            public ulong BlurPipeline;          // offset 56
            public ulong BlurPipelineLayout;    // offset 64
            public ulong BlurHorizDs;           // offset 72
            public ulong BlurVertDs;            // offset 80

            // Pass 5: Integrate
            public ulong IntegratePipeline;        // offset 88
            public ulong IntegratePipelineLayout;  // offset 96
            public ulong IntegrateDs0;             // offset 104
            public ulong IntegrateDs1;             // offset 112
            public ulong IntegrateDs2;             // offset 120

            // Images for barriers
            public ulong FroxelImage;          // offset 128
            public ulong FroxelBlurredImage;   // offset 136

            // Push constants for inject + integrate (256 bytes, offset 144)
            public ClusterPushConstantsRust Push;
        }

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_raster_record_volumetric_fog")]
        internal static extern unsafe int Raster_RecordVolumetricFog(VolumetricFogPassParams* pParams);

        // ── Cinematic Motion Blur (mirrors rust/vulkan/raster/motion_blur.rs) ─

        /// Mirrors Rust `CMBlurDilatePush` (16 bytes).
        [StructLayout(LayoutKind.Sequential)]
        public struct CMBlurDilatePushRust
        {
            public float TexelSizeX, TexelSizeY;
            public float Near, Far;
        }

        /// Mirrors Rust `CMBlurReconstructPush` (36 bytes).
        [StructLayout(LayoutKind.Sequential)]
        public struct CMBlurReconstructPushRust
        {
            public float ShutterAngle, Strength;
            public int   SampleCount;
            public float Near, Far, FpsScale;
            public float TexelSizeX, TexelSizeY;
            public int   DebugMode;
        }

        /// Mirrors Rust `CinematicMotionBlurPassParams`.
        [StructLayout(LayoutKind.Sequential)]
        public struct CinematicMotionBlurPassParams
        {
            public ulong Cmd;                        // offset 0

            public ulong DilatePipeline;             // offset 8
            public ulong DilatePipelineLayout;       // offset 16
            public ulong DilateDs;                   // offset 24

            public ulong ReconstructPipeline;        // offset 32
            public ulong ReconstructPipelineLayout;  // offset 40
            public ulong ReconstructDs;              // offset 48

            public ulong VelocityImage;              // offset 56
            public ulong LinearDepthImage;           // offset 64
            public ulong DilateImage;                // offset 72
            public ulong SourceImage;                // offset 80
            public ulong DstImage;                   // offset 88

            public uint DilateDispatchX, DilateDispatchY;           // offset 96, 100
            public uint ReconstructDispatchX, ReconstructDispatchY; // offset 104, 108

            public CMBlurDilatePushRust      DilatePush;      // offset 112 (16 bytes)
            public CMBlurReconstructPushRust ReconstructPush; // offset 128 (36 bytes)
        }

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_raster_record_cinematic_motion_blur")]
        internal static extern unsafe int Raster_RecordCinematicMotionBlur(CinematicMotionBlurPassParams* pParams);

        // ── Cinematic SSR (mirrors rust/vulkan/raster/ssr.rs) ─────────────────

        /// Mirrors Rust `CinematicSSRPush` (256 bytes).
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct CinematicSSRPushRust
        {
            public Matrix4 Projection;
            public Matrix4 InvProjection;
            public Matrix4 View;
            public float   Intensity;
            public int     MaxSteps;
            public float   Thickness;
            public float   ResolutionScale;
            public int     DebugMode;
            public int     EnvironmentMode;
            public float   NightFactor;
            public float   SunDiscIntensity;
            public Vector4 SunDir;
            public Vector4 EnvironmentColor;
        }

        /// Mirrors Rust `CinematicSSRPassParams`.
        [StructLayout(LayoutKind.Sequential)]
        public struct CinematicSSRPassParams
        {
            public ulong Cmd;             // offset 0
            public ulong Pipeline;        // offset 8
            public ulong PipelineLayout;  // offset 16
            public ulong DescriptorSet;   // offset 24
            public uint  DispatchX;       // offset 32
            public uint  DispatchY;       // offset 36
            public ulong Pad;             // offset 40 (explicit 8-byte pad before push)
            public CinematicSSRPushRust Push; // offset 48 (256 bytes)
        }

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_raster_record_cinematic_ssr")]
        internal static extern unsafe int Raster_RecordCinematicSSR(CinematicSSRPassParams* pParams);

        // ── TSR Upscaler ────────────────────────────────────────────────────────

        /// Mirrors Rust `TSRPush` (32 bytes).
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct TSRPushRust
        {
            public Vector2 RenderSize;    // offset 0
            public Vector2 DisplaySize;   // offset 8
            public Vector2 JitterOffset;  // offset 16
            public float   TemporalWeight; // offset 24
            public float   Padding;        // offset 28
        }

        /// Mirrors Rust `TSRPassParams`.
        /// C# handles: CB begin/end/submit, fence management, descriptor updates.
        /// Rust handles: barriers + bind + push + dispatch + copy-to-history + final barrier.
        [StructLayout(LayoutKind.Sequential)]
        public struct TSRPassParams
        {
            public ulong Cmd;                  // offset 0
            public ulong Pipeline;             // offset 8
            public ulong PipelineLayout;       // offset 16
            public ulong DescriptorSet;        // offset 24
            public ulong ColorImage;           // offset 32
            public ulong VelocityImage;        // offset 40
            public ulong LinearDepthImage;     // offset 48
            public ulong HistoryImage;         // offset 56
            public ulong UpscaleOutputImage;   // offset 64
            public uint  DispatchX;            // offset 72
            public uint  DispatchY;            // offset 76
            public uint  CopyWidth;            // offset 80
            public uint  CopyHeight;           // offset 84
            public TSRPushRust Push;           // offset 88 (32 bytes)
        }

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_raster_record_tsr_upscale")]
        internal static extern unsafe int Raster_RecordTSRUpscale(TSRPassParams* pParams);

        // ── RT Pass ─────────────────────────────────────────────────────────────

        /// Mirrors Rust `VkStridedDeviceAddressRegionKHR` (3 × ulong = 24 bytes).
        [StructLayout(LayoutKind.Sequential)]
        public struct StridedDeviceAddressRegionRust
        {
            public ulong DeviceAddress;
            public ulong Stride;
            public ulong Size;
        }

        /// Mirrors Rust `RtPushConstants` — 184 bytes (tight layout for FFI).
        /// Do NOT use `RTConstants` here: that struct has Size=256 for the Vulkan push range
        /// and would misalign every field after it in `RtPassParamsRust`.
        [StructLayout(LayoutKind.Sequential)]
        public struct RtPushConstantsRust
        {
            public Matrix4 InvView;
            public Matrix4 InvProj;
            public Vector4 CamPos;
            public int LightCount;
            public int _pad;
            public ulong LightBufferAddress;
            public ulong MaterialBufferAddress;
            public ulong GeometryBufferAddress;
            public ulong BoneBufferAddress;
        }

        /// Mirrors Rust `TemporalPushConstants` — 224 bytes.
        [StructLayout(LayoutKind.Sequential)]
        public struct TemporalPushConstantsRust
        {
            public Matrix4 PrevViewProj;    // offset   0
            public Matrix4 InvView;         // offset  64
            public Matrix4 InvProj;         // offset 128
            public Vector3 PrevCamPos;      // offset 192
            public float   Padding;         // offset 204
            public Vector3 PrevCamForward;  // offset 208
            public int     FrameCount;      // offset 220
        }

        /// Mirrors Rust `RtPassParams` — all handles for the full RT sequence.
        /// C# fills this struct, Rust records: barriers → TraceRays →
        /// TemporalAccumulate → CopyHistory → Denoise(×4) → ComposeHybrid.
        [StructLayout(LayoutKind.Sequential)]
        public struct RtPassParamsRust
        {
            // Command buffer
            public ulong Cmd;                         // offset   0

            // Image handles
            public ulong RayResultImage;              // offset   8
            public ulong RenderColorImage;            // offset  16
            public ulong RenderNormalImage;           // offset  24
            public ulong RenderAlbedoImage;           // offset  32
            public ulong RenderVelocityImage;         // offset  40
            public ulong RenderLinearDepthImage;      // offset  48
            public ulong RenderDepthImage;            // offset  56
            public ulong HistoryImage;                // offset  64
            public ulong HistoryNormalImage;          // offset  72
            public ulong HistoryVarianceImage;        // offset  80
            public ulong RenderVarianceImage;         // offset  88
            public ulong DenoiseImage;                // offset  96
            public ulong HybridHdrImage;              // offset 104

            // RT pipeline
            public ulong RtPipeline;                  // offset 112
            public ulong RtPipelineLayout;            // offset 120
            public ulong RtDescriptorSet;             // offset 128
            public ulong RtTextureDescriptorSet;      // offset 136

            // SBT regions (24 bytes each)
            public StridedDeviceAddressRegionRust RaygenRegion;    // offset 144
            public StridedDeviceAddressRegionRust MissRegion;      // offset 168
            public StridedDeviceAddressRegionRust HitRegion;       // offset 192
            public StridedDeviceAddressRegionRust CallableRegion;  // offset 216

            // RT push constants (184 bytes — must match Rust RtPushConstants, NOT RTConstants)
            public RtPushConstantsRust RtConstants;   // offset 240

            // Temporal pipeline
            public ulong TemporalPipeline;            // offset 424
            public ulong TemporalPipelineLayout;      // offset 432
            public ulong TemporalDescriptorSet;       // offset 440

            // Temporal push constants (224 bytes)
            public TemporalPushConstantsRust TemporalConstants;  // offset 448

            // Denoise pipeline
            public ulong DenoisePipeline;             // offset 672
            public ulong DenoisePipelineLayout;       // offset 680
            public ulong DenoiseDescriptorSet;        // offset 688

            // Compose pipeline
            public ulong ComposePipeline;             // offset 696
            public ulong ComposePipelineLayout;       // offset 704
            public ulong ComposeDescriptorSet;        // offset 712
            public Matrix4 ComposeInvProj;            // offset 720 (64 bytes)

            // Dimensions and flags
            public uint  RenderWidth;                 // offset 784
            public uint  RenderHeight;                // offset 788
            public uint  HasRtGeometry;               // offset 792
            public int   DenoiserDebugMode;           // offset 796
        }

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_raster_record_rt_pass")]
        internal static extern unsafe int Raster_RecordRTPass(RtPassParamsRust* pParams);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_raster_record_rt_trace")]
        internal static extern unsafe int Raster_RecordRTTrace(RtPassParamsRust* pParams);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_raster_record_rt_temporal")]
        internal static extern unsafe int Raster_RecordRTTemporal(RtPassParamsRust* pParams);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_raster_record_rt_copy_history")]
        internal static extern unsafe int Raster_RecordRTCopyHistory(RtPassParamsRust* pParams);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_raster_record_rt_denoise_dispatch")]
        internal static extern unsafe int Raster_RecordRTDenoiseDispatch(RtPassParamsRust* pParams, int step);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_raster_record_rt_denoise_copy_back")]
        internal static extern unsafe int Raster_RecordRTDenoiseCopyBack(RtPassParamsRust* pParams);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_raster_record_rt_compose")]
        internal static extern unsafe int Raster_RecordRTCompose(RtPassParamsRust* pParams);

        // ── Camera Depth Of Field (mirrors rust/vulkan/raster/dof.rs) ─────────

        [StructLayout(LayoutKind.Sequential)]
        public struct CameraDofPushRust
        {
            public float InvFullResX, InvFullResY;
            public float InvHalfResX, InvHalfResY;
            public float FocusDistance, FocusRange;
            public float MaxBlurSize, Intensity;
            public float Near, Far;
            public int SampleCount, Pad;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct CameraDofPassParams
        {
            public ulong Cmd;
            public ulong PrefilterPipeline, PrefilterPipelineLayout, PrefilterDs;
            public ulong BlurPipeline, BlurPipelineLayout, BlurDs;
            public ulong CompositePipeline, CompositePipelineLayout, CompositeDs;
            public ulong SourceImage, LinearDepthImage, HalfColorImage, BlurColorImage, DstImage;
            public uint PrefilterDx, PrefilterDy, BlurDx, BlurDy, CompositeDx, CompositeDy;
            public CameraDofPushRust Push;
        }

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_raster_record_camera_dof")]
        internal static extern unsafe int Raster_RecordCameraDof(CameraDofPassParams* pParams);
    }
}
