using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Virtual3D.Core;
using Virtual3D.ECS;
using Virtual3D.World;

namespace Virtual3D.Draw
{
    public unsafe partial class VulkanRasterManager
    {
        private static VkGetDeviceProcAddrDelegate? _rustProcAddrDelegate;
        private static bool _rustRasterDispatchReady;

        internal static bool RustRasterDispatchReady => _rustRasterDispatchReady;

        /// <summary>Rust command recording is off; every pass uses the C# Vulkan path.</summary>
        private static bool RustRasterRecordingEnabled =>
            VirtualRustIO.EnableNativeRust && _rustRasterDispatchReady && GameRendererRust.Current != null;

        private delegate IntPtr VkGetDeviceProcAddrDelegate(ulong device, IntPtr name);

        internal static void EnsureRustRasterVulkanReady()
        {
            Instance.TryInitRustRasterVulkan();
        }

        private void TryInitRustRasterVulkan()
        {
            // C# VulkanRasterManager records all passes. Native Rust dispatch stays off.
            if (!VirtualRustIO.EnableNativeRust)
                return;

            if (_rustRasterDispatchReady || !VirtualRustIO.IsAvailable)
                return;

            _rustProcAddrDelegate ??= GetRustDeviceProcAddr;
            IntPtr procPtr = Marshal.GetFunctionPointerForDelegate(_rustProcAddrDelegate);
            if (VirtualRustIO.Raster_InitVulkan((ulong)_device.Handle, procPtr) != 0)
            {
                _rustRasterDispatchReady = true;
                Console.WriteLine("[VulkanRaster] Rust raster Vulkan dispatch initialized.");
            }
            else
                Console.WriteLine("[VulkanRaster] Rust raster Vulkan dispatch init failed.");
        }

        private static IntPtr GetRustDeviceProcAddr(ulong device, IntPtr namePtr)
        {
            return VirtualRustIO.ResolveDeviceProcAddr(device, namePtr);
        }

        private bool TryRecordSkyboxRust(CommandBuffer cmd, Matrix4 proj, Matrix4 view)
        {
            // Legacy Rust raster path — unused by the HAL backends (DX12 / Vulkan C#).
            return false;
        }

        private static void CopyMatrix4(Matrix4 m, float* dest)
        {
            dest[0] = m.M11; dest[1] = m.M12; dest[2] = m.M13; dest[3] = m.M14;
            dest[4] = m.M21; dest[5] = m.M22; dest[6] = m.M23; dest[7] = m.M24;
            dest[8] = m.M31; dest[9] = m.M32; dest[10] = m.M33; dest[11] = m.M34;
            dest[12] = m.M41; dest[13] = m.M42; dest[14] = m.M43; dest[15] = m.M44;
        }

        // ── Shadow pass Rust recording ────────────────────────────────────────

        /// Records the 6 faces of a point-light shadow cubemap via Rust.
        /// Image is already in DepthStencilAttachmentOptimal; Rust records
        /// CmdBeginRendering/draws/CmdEndRendering for each of the 6 faces.
        internal bool TryRecordPointShadowRust(
            CommandBuffer cmd,
            VulkanShadowCubemap cubemap,
            uint shadowRes,
            Matrix4 proj,
            Vector3[] targets,
            Vector3[] ups,
            Vector3 lightPos,
            float far,
            ECSRegistry registry)
        {
            if (!RustRasterRecordingEnabled)
                return false;

            var subPasses = new VirtualRustIO.ShadowSubPass[6];
            var drawCalls = new List<VirtualRustIO.ShadowDrawCall>();

            for (int f = 0; f < 6; f++)
                {
                    var view = Matrix4.LookAt(lightPos, targets[f], ups[f]);
                    var basePush = MakeShadowPush(Matrix4.Identity, view, proj, lightPos, far, 0);
                    uint drawOffset = (uint)drawCalls.Count;
                    CollectShadowDrawCallsECS(drawCalls, basePush, registry, lightPos, far, view);
                subPasses[f] = new VirtualRustIO.ShadowSubPass
                {
                    DepthView = (ulong)cubemap.FaceViews[f].Handle,
                    ShadowRes = shadowRes,
                    DrawCount = (uint)drawCalls.Count - drawOffset,
                    DrawOffset = drawOffset,
                    Pipeline = (ulong)_shadowPipeline.Handle,
                    Pad = 0,
                };
            }

            return DispatchShadowPassToRust(cmd, subPasses, drawCalls);
        }

        /// Records a 2D shadow map (spot or directional) via Rust.
        /// Image is already in DepthStencilAttachmentOptimal.
        internal bool TryRecordDirectional2DShadowRust(
            CommandBuffer cmd,
            VulkanShadow2DMap map2D,
            uint shadowRes,
            Matrix4 view,
            Matrix4 proj,
            Vector3 lightPos,
            float far,
            int lightType,
            ECSRegistry registry)
        {
            if (!RustRasterRecordingEnabled)
                return false;

            var drawCalls = new List<VirtualRustIO.ShadowDrawCall>();
            var basePush = MakeShadowPush(Matrix4.Identity, view, proj, lightPos, far, lightType);
            CollectShadowDrawCallsECS(drawCalls, basePush, registry, lightPos, far, view);

            var subPasses = new VirtualRustIO.ShadowSubPass[]
            {
                new VirtualRustIO.ShadowSubPass
                {
                    DepthView = (ulong)map2D.DepthView.Handle,
                    ShadowRes = shadowRes,
                    DrawCount = (uint)drawCalls.Count,
                    DrawOffset = 0,
                    Pipeline = (ulong)_shadow2DPipeline.Handle,
                    Pad = 0,
                }
            };

            return DispatchShadowPassToRust(cmd, subPasses, drawCalls);
        }

        // ── Bloom Rust recording ───────────────────────────────────────────────

        internal unsafe bool TryRecordBloomPrefilterRust(CommandBuffer cmd, int bloomW, int bloomH)
        {
            if (!RustRasterRecordingEnabled)
                return false;

            int frameIdx = _frameIndex;
            var p = new VirtualRustIO.BloomPrefilterPassParams
            {
                CmdBuffer      = (ulong)cmd.Handle,
                Pipeline       = (ulong)_bloomPrefilterPipeline.Handle,
                PipelineLayout = (ulong)_bloomPrefilterLayout.Handle,
                DescriptorSet  = (ulong)_bloomPrefilterDescriptorSets[frameIdx].Handle,
                OutputView     = (ulong)_rt.GetBloomMipView(0).Handle,
                BloomWidth     = (uint)bloomW,
                BloomHeight    = (uint)bloomH,
                Push = new VirtualRustIO.BloomPrefilterPushRust
                {
                    SrcResX    = _rt.RenderWidth,
                    SrcResY    = _rt.RenderHeight,
                    Boost      = Renderer.EmissiveBloomBoost,
                    Threshold  = Renderer.EmissiveBloomThreshold,
                },
                Pad = 0,
            };
            return VirtualRustIO.Raster_RecordBloomPrefilter(&p) != 0;
        }

        internal unsafe bool TryRecordBloomBlurRust(CommandBuffer cmd, int bloomW, int bloomH)
        {
            if (!RustRasterRecordingEnabled)
                return false;

            int frameIdx = _frameIndex;
            float blurRadius = Renderer.EmissiveBloomBlurRadius;
            int blurIterations = Math.Max(1, Renderer.EmissiveBloomBlurPasses);
            var horizDs = _bloomBlurHorizDescriptorSets[frameIdx];
            var vertDs = _bloomBlurVertDescriptorSets[frameIdx];

            // Rust records compute dispatches; C# VulkanSync handles barriers (sync2 stage/access inference).
            for (int iter = 0; iter < blurIterations; iter++)
            {
                var horiz = new VirtualRustIO.BloomBlurDispatchParams
                {
                    CmdBuffer      = (ulong)cmd.Handle,
                    Pipeline       = (ulong)_bloomBlurPipeline.Handle,
                    PipelineLayout = (ulong)_bloomBlurLayout.Handle,
                    DescriptorSet  = (ulong)horizDs.Handle,
                    BloomWidth     = (uint)bloomW,
                    BloomHeight    = (uint)bloomH,
                    BlurRadius     = blurRadius,
                    Horizontal     = 1,
                };
                if (VirtualRustIO.Raster_RecordBloomBlurDispatch(&horiz) == 0)
                    return false;
                InsertBloomBarrier(cmd, _rt.BloomTempImage, AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);

                var vert = new VirtualRustIO.BloomBlurDispatchParams
                {
                    CmdBuffer      = (ulong)cmd.Handle,
                    Pipeline       = (ulong)_bloomBlurPipeline.Handle,
                    PipelineLayout = (ulong)_bloomBlurLayout.Handle,
                    DescriptorSet  = (ulong)vertDs.Handle,
                    BloomWidth     = (uint)bloomW,
                    BloomHeight    = (uint)bloomH,
                    BlurRadius     = blurRadius,
                    Horizontal     = 0,
                };
                if (VirtualRustIO.Raster_RecordBloomBlurDispatch(&vert) == 0)
                    return false;

                var dstAccess = iter + 1 < blurIterations
                    ? AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit
                    : AccessFlags.ShaderReadBit;
                InsertBloomBarrier(cmd, _rt.GetBloomMipImage(0), AccessFlags.ShaderWriteBit, dstAccess);
            }

            return true;
        }

        internal unsafe bool TryRecordBloomCompositeRust(CommandBuffer cmd)
        {
            if (!RustRasterRecordingEnabled)
                return false;

            int frameIdx = _frameIndex;
            var (colorImage, colorView) = GetBloomColorTarget();
            bool bloomOnly = Renderer.EmissiveBloomDebugShowBloomOnly;
            var p = new VirtualRustIO.BloomCompositePassParams
            {
                CmdBuffer      = (ulong)cmd.Handle,
                Pipeline       = (ulong)(bloomOnly ? _bloomCompositeReplacePipeline : _bloomCompositePipeline).Handle,
                PipelineLayout = (ulong)_bloomCompositeLayout.Handle,
                DescriptorSet  = (ulong)_bloomCompositeDescriptorSets[frameIdx].Handle,
                OutputView     = (ulong)colorView.Handle,
                RenderWidth    = (uint)_rt.RenderWidth,
                RenderHeight   = (uint)_rt.RenderHeight,
                LoadOpIsLoad   = bloomOnly ? 0u : 1u,
                Push = new VirtualRustIO.BloomCompositePushRust
                {
                    ResX = _rt.RenderWidth, ResY = _rt.RenderHeight,
                    Intensity = Renderer.EmissiveBloomIntensity,
                    Pad = 0,
                },
                Pad = 0,
            };
            return VirtualRustIO.Raster_RecordBloomComposite(&p) != 0;
        }

        // ── Clustered lighting Rust recording ─────────────────────────────────

        internal unsafe bool TryRecordClusteredLightingRust(
            CommandBuffer cmd,
            Matrix4 view, Matrix4 invProj, Matrix4 invView,
            Vector3 cameraPos)
        {
            if (!RustRasterRecordingEnabled)
                return false;

            bool halfRes = GameRenderer.HalfResShading && _halfResPipelinesReady;
            int passW = halfRes ? _rt.HalfRenderWidth  : _rt.RenderWidth;
            int passH = halfRes ? _rt.HalfRenderHeight : _rt.RenderHeight;

            // G-buffer descriptors are refreshed in RenderECS after the resolve barriers.
            var p = new VirtualRustIO.ClusteredLightingPassParams
            {
                CmdBuffer      = (ulong)cmd.Handle,
                Pipeline       = (ulong)_clusterLightPipeline.Handle,
                PipelineLayout = (ulong)_clusterLightLayout.Handle,
                DsGBuffer      = (ulong)_clusteredGDescriptorSets[_frameIndex].Handle,
                DsCluster      = (ulong)_clusterDescriptorSets[_frameIndex].Handle,
                DsShadow       = (ulong)_shadowDescriptorSet.Handle,
                OutputView     = (ulong)(halfRes ? _rt.HalfLitView : _rt.RenderColorView).Handle,
                PassWidth      = (uint)passW,
                PassHeight     = (uint)passH,
                LoadOpIsLoad   = halfRes ? 0u : 1u, // half-res uses Clear; full-res composites on Load
                Pad            = 0,
                Push = new VirtualRustIO.ClusterPushConstantsRust
                {
                    InverseProjection = invProj,
                    View              = view,
                    InverseView       = invView,
                    CamPos            = cameraPos,
                    Near              = _currentNear,
                    Far               = _currentFar,
                    EnvironmentIntensity = Renderer.EffectiveEnvironmentIntensity,
                    Resolution        = new Vector2(passW, passH),
                    Jitter            = Renderer.CurrentJitter,
                    VolNear           = VulkanRTManager.VolNear,
                    VolFar            = EffectiveVolFar(),
                    GridSize          = _gridSize,
                    FroxelGridZ       = Renderer.EnableVolumetricFog ? VulkanRTManager.FroxelDepth : 0,
                },
            };
            return VirtualRustIO.Raster_RecordClusteredLighting(&p) != 0;
        }

        // ── Half-res upsample Rust recording ──────────────────────────────────

        /// Records 4 G-buffer bilateral upsample sub-passes via Rust.
        /// C# has already called UpdateDescriptorSets for each sub-pass and done all barriers.
        internal unsafe bool TryRecordGBufferUpsampleRust(
            CommandBuffer cmd,
            DescriptorSet ds0, Pipeline pipe0, ImageView outView0, int sc0, int dg0, int ng0,
            DescriptorSet ds1, Pipeline pipe1, ImageView outView1, int sc1, int dg1, int ng1,
            DescriptorSet ds2, Pipeline pipe2, ImageView outView2, int sc2, int dg2, int ng2,
            DescriptorSet ds3, Pipeline pipe3, ImageView outView3, int sc3, int dg3, int ng3)
        {
            if (!RustRasterRecordingEnabled)
                return false;

            uint fw = (uint)_rt.RenderWidth,  fh = (uint)_rt.RenderHeight;
            uint hw = (uint)_rt.HalfRenderWidth, hh = (uint)_rt.HalfRenderHeight;
            ulong pl = (ulong)_gbufferUpsampleLayout.Handle;

            var p = new VirtualRustIO.GBufferUpsamplePassParams
            {
                CmdBuffer    = (ulong)cmd.Handle,
                SubPassCount = 4,
                Pad          = 0,
                SubPass0     = MakeUpsampleSubPass(ds0, pipe0, outView0, fw, fh, hw, hh, sc0, dg0, ng0, pl),
                SubPass1     = MakeUpsampleSubPass(ds1, pipe1, outView1, fw, fh, hw, hh, sc1, dg1, ng1, pl),
                SubPass2     = MakeUpsampleSubPass(ds2, pipe2, outView2, fw, fh, hw, hh, sc2, dg2, ng2, pl),
                SubPass3     = MakeUpsampleSubPass(ds3, pipe3, outView3, fw, fh, hw, hh, sc3, dg3, ng3, pl),
            };
            return VirtualRustIO.Raster_RecordGBufferUpsample(&p) != 0;
        }

        private static VirtualRustIO.GBufferUpsampleSubPassRust MakeUpsampleSubPass(
            DescriptorSet ds, Pipeline pipeline, ImageView outputView,
            uint fw, uint fh, uint hw, uint hh,
            int sampleComponents, int depthGuideScale, int normalGuideScale,
            ulong pipelineLayout)
        {
            return new VirtualRustIO.GBufferUpsampleSubPassRust
            {
                Pipeline         = (ulong)pipeline.Handle,
                PipelineLayout   = pipelineLayout,
                DescriptorSet    = (ulong)ds.Handle,
                OutputView       = (ulong)outputView.Handle,
                FullWidth        = fw, FullHeight = fh,
                HalfWidth        = hw, HalfHeight = hh,
                SampleComponents = sampleComponents,
                DepthGuideScale  = depthGuideScale,
                NormalGuideScale = normalGuideScale,
                Pad              = 0,
            };
        }

        /// Records the lighting upsample pass via Rust.
        /// C# has already called UpdateDescriptorSets and done the barrier.
        internal unsafe bool TryRecordLightingUpsampleRust(CommandBuffer cmd, DescriptorSet ds)
        {
            if (!RustRasterRecordingEnabled)
                return false;

            var p = new VirtualRustIO.LightingUpsamplePassParams
            {
                CmdBuffer      = (ulong)cmd.Handle,
                Pipeline       = (ulong)_lightingUpsamplePipeline.Handle,
                PipelineLayout = (ulong)_lightingUpsampleLayout.Handle,
                DescriptorSet  = (ulong)ds.Handle,
                OutputView     = (ulong)_rt.RenderColorView.Handle,
                FullWidth      = (uint)_rt.RenderWidth,
                FullHeight     = (uint)_rt.RenderHeight,
                HalfWidth      = (uint)_rt.HalfRenderWidth,
                HalfHeight     = (uint)_rt.HalfRenderHeight,
            };
            return VirtualRustIO.Raster_RecordLightingUpsample(&p) != 0;
        }

        // ── Resolve pass Rust recording ───────────────────────────────────────

        /// Records the standard deferred resolve pass via Rust.
        /// C# handles: custom-material resolve passes, half-res upsample, G-buffer barriers.
        internal unsafe bool TryRecordResolveRust(
            CommandBuffer cmd,
            bool halfResResolve,
            int passW, int passH,
            uint visScale,
            uint tileSkip)
        {
            if (!RustRasterRecordingEnabled)
                return false;

            var p = new VirtualRustIO.ResolvePassParams
            {
                CmdBuffer = (ulong)cmd.Handle,
                Pipeline = (ulong)_resolvePipeline.Handle,
                PipelineLayout = (ulong)_resolvePipelineLayout.Handle,
                ResolveDS = (ulong)_resolveDescriptorSets[_frameIndex].Handle,
                TextureDS = (ulong)_rt.TextureDescriptorSet.Handle,
                VisBufferDS = (ulong)_visBufferDescriptorSets[_frameIndex].Handle,
                PassWidth = (uint)passW,
                PassHeight = (uint)passH,
                Push = new VirtualRustIO.ResolvePushConstantsRust
                {
                    ScreenSizeX = passW, ScreenSizeY = passH,
                    JitterX = Renderer.CurrentJitter.X, JitterY = Renderer.CurrentJitter.Y,
                    TargetMaterialIndex = uint.MaxValue,
                    VisSampleScale = visScale,
                    EnableTileSkip = tileSkip | (GameRenderer.OdoDebugWireframe ? 2u : 0u),
                    Padding = 0u,
                },
                Pad = 0,
            };

            p.ColorViews[0] = (ulong)(halfResResolve ? _rt.HalfResolveColorView : _rt.RenderColorView).Handle;
            p.ColorViews[1] = (ulong)(halfResResolve ? _rt.HalfAlbedoView       : _rt.MainAlbedoView).Handle;
            p.ColorViews[2] = (ulong)(halfResResolve ? _rt.HalfNormalView        : _rt.MainNormalView).Handle;
            p.ColorViews[3] = (ulong)(halfResResolve ? _rt.HalfVelocityView      : _rt.MainVelocityView).Handle;
            p.ColorViews[4] = (ulong)(halfResResolve ? _rt.HalfLinearDepthView   : _rt.MainLinearDepthView).Handle;

            return VirtualRustIO.Raster_RecordResolve(&p) != 0;
        }

        // ── Vis buffer Rust recording ─────────────────────────────────────────

        /// Records the vis buffer rendering pass (CmdBeginRendering → indirect draws → CmdEndRendering) via Rust.
        /// C# handles: GPU-cull compute dispatch (before) and all post-render barriers (after).
        // ── Volumetric fog Rust recording ─────────────────────────────────────

        /// Records all five volumetric-fog compute passes via Rust.
        /// C# keeps: the depth barrier before calling, tracked layout update after.
        internal unsafe bool TryRecordVolumetricFogRust(
            CommandBuffer cmd,
            Matrix4 view, Matrix4 invProj, Matrix4 invView,
            Vector3 cameraPos, int frameIdx)
        {
            if (!RustRasterRecordingEnabled)
                return false;

            var p = new VirtualRustIO.VolumetricFogPassParams
            {
                Cmd     = (ulong)cmd.Handle,
                FroxelW = (uint)_rt.FroxelWidth,
                FroxelH = (uint)_rt.FroxelHeight,
                FroxelD = (uint)VulkanRTManager.FroxelDepth,
                Pad     = 0,

                InjectPipeline        = (ulong)_volumetricInjectPipeline.Handle,
                InjectPipelineLayout  = (ulong)_volumetricPipelineLayout.Handle,
                InjectDs0             = (ulong)_volumetricLightDescriptorSets[frameIdx].Handle,
                InjectDs1             = (ulong)_volumetricDescriptorSets[frameIdx].Handle,

                BlurPipeline          = (ulong)_volumetricBlurPipeline.Handle,
                BlurPipelineLayout    = (ulong)_volumetricBlurPipelineLayout.Handle,
                BlurHorizDs           = (ulong)_volumetricBlurHorizDescriptorSets[frameIdx].Handle,
                BlurVertDs            = (ulong)_volumetricBlurVertDescriptorSets[frameIdx].Handle,

                IntegratePipeline        = (ulong)_volumetricIntegratePipeline.Handle,
                IntegratePipelineLayout  = (ulong)_volumetricIntegratePipelineLayout.Handle,
                IntegrateDs0             = (ulong)_shadowDescriptorSets[frameIdx].Handle,
                IntegrateDs1             = (ulong)_volumetricLightDescriptorSets[frameIdx].Handle,
                IntegrateDs2             = (ulong)_volumetricIntegrateDescriptorSets[frameIdx].Handle,

                FroxelImage        = (ulong)_rt.FroxelImage.Handle,
                FroxelBlurredImage = (ulong)_rt.FroxelBlurredImage.Handle,

                Push = new VirtualRustIO.ClusterPushConstantsRust
                {
                    InverseProjection = invProj,
                    View              = view,
                    InverseView       = invView,
                    CamPos            = cameraPos,
                    Near              = _currentNear,
                    Far               = _currentFar,
                    LightCount        = _currentLightCount,
                    Resolution        = new Vector2(_rt.RenderWidth, _rt.RenderHeight),
                    Jitter            = Renderer.CurrentJitter,
                    VolNear           = VulkanRTManager.VolNear,
                    VolFar            = EffectiveVolFar(),
                    GridSize          = _gridSize,
                    FroxelGridZ       = VulkanRTManager.FroxelDepth,
                },
            };
            return VirtualRustIO.Raster_RecordVolumetricFog(&p) != 0;
        }

        internal unsafe bool TryRecordVisBufferRust(
            CommandBuffer cmd,
            Matrix4 view, Matrix4 vulkanProj)
        {
            if (!RustRasterRecordingEnabled)
                return false;

            // The Rust vis path currently records only pipeline binds + indirect draws.
            // It does not issue dynamic cull/depth state changes between sub-passes, so
            // keep it on the simple culled-only path. Any no-cull work falls back to the
            // C# path, which already sets the required dynamic state around each draw.
            if (_lastNoCullDrawCount > 0)
                return false;

            // Dynamic state must be established on the command buffer before Rust records
            // draws that bind the vis pipeline with VK_DYNAMIC_STATE_CULL_MODE enabled.
            SetGraphicsDepthCullState(cmd, true, true, CullModeFlags.BackBit);

            var passParams = new VirtualRustIO.VisBufferPassParams
            {
                CmdBuffer = (ulong)cmd.Handle,
                PipelineLayout = (ulong)_visPipelineLayout.Handle,
                ResolveDescriptorSet = (ulong)_resolveDescriptorSets[_frameIndex].Handle,
                TextureDescriptorSet = (ulong)_rt.TextureDescriptorSet.Handle,
                GlobalIndexBuffer = (ulong)_globalIndexBuffer!.NativeHandle,
                RenderWidth = (uint)_rt.RenderWidth,
                RenderHeight = (uint)_rt.RenderHeight,
                DepthView = (ulong)_rt.MainDepthView.Handle,
                DrawCommandStride = (uint)sizeof(Silk.NET.Vulkan.DrawIndexedIndirectCommand),
                Pad = 0,
            };

            // Push constants
            CopyMatrix4(view * vulkanProj, passParams.Push.ViewProj);
            CopyMatrix4(view, passParams.Push.View);
            CopyMatrix4(_rt.PrevViewProj, passParams.Push.PrevViewProj);

            passParams.ColorViews[0] = (ulong)_rt.MainVisView.Handle;
            passParams.ColorAttachmentCount = 1;

            // Culled sub-pass
            if (_lastIndirectDrawCount > 0 &&
                _instanceVertexList.Count > 0 &&
                _culledInstanceBuffers[_frameIndex] != null &&
                _indirectDrawBuffers[_frameIndex] != null)
            {
                passParams.Culled = new VirtualRustIO.VisSubPass
                {
                    Pipeline = (ulong)_visPipeline.Handle,
                    InstanceBuffer = (ulong)_culledInstanceBuffers[_frameIndex]!.NativeHandle,
                    IndirectBuffer = (ulong)_indirectDrawBuffers[_frameIndex]!.NativeHandle,
                    DrawCount = (uint)_lastIndirectDrawCount,
                    Pad = 0,
                };
            }

            // No-cull sub-pass
            if (_lastNoCullDrawCount > 0 &&
                _noCullInstanceVertexList.Count > 0 &&
                _noCullInstanceVertexBuffers[_frameIndex] != null &&
                _noCullIndirectDrawBuffers[_frameIndex] != null)
            {
                passParams.NoCull = new VirtualRustIO.VisSubPass
                {
                    Pipeline = (ulong)_visPipelineNoCull.Handle,
                    InstanceBuffer = (ulong)_noCullInstanceVertexBuffers[_frameIndex]!.NativeHandle,
                    IndirectBuffer = (ulong)_noCullIndirectDrawBuffers[_frameIndex]!.NativeHandle,
                    DrawCount = (uint)_lastNoCullDrawCount,
                    Pad = 0,
                };
            }

            return VirtualRustIO.Raster_RecordVisBuffer(&passParams) != 0;
        }

        private bool DispatchShadowPassToRust(
            CommandBuffer cmd,
            VirtualRustIO.ShadowSubPass[] subPasses,
            List<VirtualRustIO.ShadowDrawCall> drawCalls)
        {
            var drawCallArr = drawCalls.ToArray();

            // Zero-draw sub-passes are valid (light exists but no casters in range).
            fixed (VirtualRustIO.ShadowSubPass* pSubPasses = subPasses)
            fixed (VirtualRustIO.ShadowDrawCall* pDrawCalls = drawCallArr.Length > 0 ? drawCallArr : new VirtualRustIO.ShadowDrawCall[1])
            {
                var passParams = new VirtualRustIO.ShadowPassParams
                {
                    CmdBuffer = (ulong)cmd.Handle,
                    PipelineLayout = (ulong)_shadowPipelineLayout.Handle,
                    TextureDescriptorSet = (ulong)_rt.TextureDescriptorSet.Handle,
                    SubPasses = pSubPasses,
                    SubPassCount = (uint)subPasses.Length,
                    DrawCalls = pDrawCalls,
                    DrawCallCount = (uint)drawCallArr.Length,
                };
                return VirtualRustIO.Raster_RecordShadowPass(&passParams) != 0;
            }
        }

        private unsafe VirtualRustIO.ShadowDrawCall MakeDrawCall(
            in VirtualRustIO.ShadowPushConstantsRust push,
            ulong indexBuffer,
            ulong indexBufferOffset,
            uint indexCount,
            uint firstIndex)
        {
            return new VirtualRustIO.ShadowDrawCall
            {
                Push = push,
                IndexBuffer = indexBuffer,
                IndexBufferOffset = indexBufferOffset,
                IndexCount = indexCount,
                FirstIndex = firstIndex,
                Pad = 0,
            };
        }

        private unsafe VirtualRustIO.ShadowPushConstantsRust MakeShadowPush(
            Matrix4 model, Matrix4 view, Matrix4 proj,
            Vector3 lightPos, float farPlane, int lightType)
        {
            var p = new VirtualRustIO.ShadowPushConstantsRust();
            CopyMatrix4(model, p.Model);
            CopyMatrix4(view, p.View);
            CopyMatrix4(proj, p.Proj);
            p.LightPos[0] = lightPos.X;
            p.LightPos[1] = lightPos.Y;
            p.LightPos[2] = lightPos.Z;
            p.FarPlane = farPlane;
            p.VertexAddress = 0;
            p.AlbedoMapIdx = -1;
            p.LightType = lightType;
            p.AlbedoColor[0] = 1; p.AlbedoColor[1] = 1; p.AlbedoColor[2] = 1; p.AlbedoColor[3] = 1;
            return p;
        }

        private unsafe void CollectShadowDrawCallsECS(
            List<VirtualRustIO.ShadowDrawCall> drawCalls,
            VirtualRustIO.ShadowPushConstantsRust basePush,
            ECSRegistry registry,
            Vector3 lightPos,
            float shadowRange,
            Matrix4? viewForLod = null)
        {
            Matrix4 viewMatrix = viewForLod ?? Matrix4.Identity;

            Matrix4 viewMat = *(Matrix4*)basePush.View;
            Matrix4 projMat = *(Matrix4*)basePush.Proj;

            var frustum = new Frustum();
            frustum.Extract(viewMat * projMat);

            for (int e = 0; e < registry.EntityCount; e++)
            {
                if (!registry.EntityActive[e] || (registry.ComponentMask[e] & ECSRegistry.MaskRenderable) == 0)
                    continue;

                var renderable = registry.Renderables[e];
                if (!IsRasterShadowCaster(renderable))
                    continue;

                var entityTransform = registry.Transforms[e];
                var worldAABB = ResolveShadowCasterWorldAabb(renderable, entityTransform);
                if (!ShadowCasterIntersectsLightRange(lightPos, worldAABB, shadowRange, basePush.LightType))
                    continue;

                if (!frustum.Intersects(worldAABB))
                    continue;

                Mesh drawMesh = ResolveShadowLodMesh(renderable.Mesh, entityTransform.WorldMatrix, viewMatrix, out _);

                var dc = basePush;
                CopyMatrix4(entityTransform.WorldMatrix, dc.Model);

                uint indexCount;
                uint firstIndex;
                ulong indexBufferHandle;
                ulong indexBufferOffset;

                if (!TryResolveShadowDrawBuffers(renderable, drawMesh, out ulong vertexAddress, out indexCount, out firstIndex, out var indexBuffer, out indexBufferOffset))
                    continue;

                dc.VertexAddress = vertexAddress;
                indexBufferHandle = (ulong)(long)indexBuffer.NativeHandle;

                // material albedo
                Material? mat = renderable.Material;
                if (mat is MaterialPBR pbr)
                {
                    dc.AlbedoColor[0] = pbr.AlbedoColor.X; dc.AlbedoColor[1] = pbr.AlbedoColor.Y;
                    dc.AlbedoColor[2] = pbr.AlbedoColor.Z; dc.AlbedoColor[3] = pbr.AlbedoColor.W;
                    dc.AlbedoMapIdx = pbr.AlbedoMap != null ? _rt.GetOrImportTexture(pbr.AlbedoMap) : -1;
                }
                else if (mat is MaterialSimple simple)
                {
                    dc.AlbedoColor[0] = simple.Color.X; dc.AlbedoColor[1] = simple.Color.Y;
                    dc.AlbedoColor[2] = simple.Color.Z; dc.AlbedoColor[3] = simple.Color.W;
                    dc.AlbedoMapIdx = simple.DiffuseTexture != null ? _rt.GetOrImportTexture(simple.DiffuseTexture) : -1;
                }

                drawCalls.Add(MakeDrawCall(dc, indexBufferHandle, indexBufferOffset, indexCount, firstIndex));
                Profiler.AddCount("VK: Shadow Draws");
            }
        }
    }
}
