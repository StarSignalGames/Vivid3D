using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Virtual3D.Vulkan;
using Virtual3D.Core;
using Virtual3D.ECS;
using Virtual3D.World;

namespace Virtual3D.Draw
{
    public unsafe partial class VulkanRasterManager
    {
        private VulkanVsmManager? _vsm;
        private Pipeline _vsmMarkPipeline;
        private PipelineLayout _vsmMarkPipelineLayout;
        private Virtual3D.Graphics.PipelineState _halVsmMarkPipeline = null!;
        private DescriptorSetLayout _vsmMarkDescriptorSetLayout;
        private DescriptorSet[] _vsmMarkDescriptorSets = new DescriptorSet[2];
        private bool _vsmPipelinesInitialized;
        private Vector3[] _castersMinScratch = Array.Empty<Vector3>();
        private Vector3[] _castersMaxScratch = Array.Empty<Vector3>();
        private VsmDirtyTile[] _vsmDirtyTilesScratch = Array.Empty<VsmDirtyTile>();
        private int[] _visibleCasterIndicesScratch = Array.Empty<int>();
        private int[] _visibleCasterCountsScratch = Array.Empty<int>();
        private int[] _visibleCasterOffsetsScratch = Array.Empty<int>();

        private void EnsureVsmManager()
        {
            if (_vsm != null)
            {
                _vsm.EnsureResources(_rt.RenderWidth, _rt.RenderHeight, 1, VsmSettings.PagesPerPointLight());
                return;
            }

            _vsm = new VulkanVsmManager(_vk, _device, _rt.Context.PhysicalDevice, _rt.Context);
            _vsm.EnsureResources(_rt.RenderWidth, _rt.RenderHeight, 1, VsmSettings.PagesPerPointLight());

            _rt.ExecuteOneTimeCommands(cmd =>
            {
                TransitionImageLayout(cmd, _vsm.DepthAtlasImage, Format.D32Sfloat, ImageLayout.Undefined,
                    ImageLayout.TransferDstOptimal, ImageAspectFlags.DepthBit);
                Hal(cmd).ClearDepthImage((nint)(long)_vsm.DepthAtlasImage.Handle, Virtual3D.Graphics.ResourceState.TransferDst, 1.0f);
                TransitionImageLayout(cmd, _vsm.DepthAtlasImage, Format.D32Sfloat, ImageLayout.TransferDstOptimal,
                    ImageLayout.ShaderReadOnlyOptimal, ImageAspectFlags.DepthBit);
                _vsm.DepthAtlasLayout = ImageLayout.ShaderReadOnlyOptimal;
            });
        }

        private void InitVsmPipelines()
        {
            if (_vsmPipelinesInitialized) return;
            EnsureVsmManager();

            var vsmBindings = stackalloc DescriptorSetLayoutBinding[5];
            for (uint i = 0; i < 5; i++)
            {
                vsmBindings[i] = new DescriptorSetLayoutBinding
                {
                    Binding = i,
                    DescriptorType = DescriptorType.StorageBuffer,
                    DescriptorCount = 1,
                    StageFlags = ShaderStageFlags.ComputeBit
                };
            }

            var vsmLayoutInfo = new DescriptorSetLayoutCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount = 5,
                PBindings = vsmBindings
            };
            _vk.CreateDescriptorSetLayout(_device, &vsmLayoutInfo, null, out _vsmMarkDescriptorSetLayout);

            var markLayouts = stackalloc DescriptorSetLayout[3];
            markLayouts[0] = _clusteredGLayout;
            markLayouts[1] = _clusterDataLayout;
            markLayouts[2] = _vsmMarkDescriptorSetLayout;

            var pushRange = new PushConstantRange
            {
                StageFlags = ShaderStageFlags.ComputeBit,
                Offset = 0,
                Size = (uint)sizeof(VsmMarkPushConstants)
            };

            var markPlInfo = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 3,
                PSetLayouts = markLayouts,
                PushConstantRangeCount = 1,
                PPushConstantRanges = &pushRange
            };
            _vk.CreatePipelineLayout(_device, &markPlInfo, null, out _vsmMarkPipelineLayout);

            CompileHalfResShaderIfNeeded("vsm_mark.comp");
            var markCode = VulkanShaderCompiler.LoadShaderBytes("vsm_mark.comp.spv");
            _halVsmMarkPipeline = CreateComputePipeline(markCode,
                new[] { _clusteredGLayout, _clusterDataLayout, _vsmMarkDescriptorSetLayout },
                new[] { new Virtual3D.Graphics.PushConstantRangeDesc { Stages = Virtual3D.Graphics.ShaderStage.Compute, Offset = 0, Size = (uint)sizeof(VsmMarkPushConstants) } });
            _vsmMarkPipeline = ((Virtual3D.Graphics.Vulkan.PipelineStateVK)_halVsmMarkPipeline).VkPipeline;

            var dsLayouts = stackalloc DescriptorSetLayout[2] { _vsmMarkDescriptorSetLayout, _vsmMarkDescriptorSetLayout };
            var allocInfo = new DescriptorSetAllocateInfo
            {
                SType = StructureType.DescriptorSetAllocateInfo,
                DescriptorPool = _descriptorPool,
                DescriptorSetCount = 2,
                PSetLayouts = dsLayouts
            };
            fixed (DescriptorSet* pSets = _vsmMarkDescriptorSets)
                _vk.AllocateDescriptorSets(_device, &allocInfo, pSets);

            UpdateVsmMarkDescriptors(0);
            UpdateVsmMarkDescriptors(1);
            _vsmPipelinesInitialized = true;
        }

        private void UpdateVsmMarkDescriptors(int frameIdx)
        {
            if (_vsm == null) return;

            var b0 = new DescriptorBufferInfo { Buffer = _vsm.PageTableBuffer.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b1 = new DescriptorBufferInfo { Buffer = _vsm.LightDescBuffer.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b2 = new DescriptorBufferInfo { Buffer = _vsm.GlobalsBuffer.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b3 = new DescriptorBufferInfo { Buffer = _vsm.PointFaceBuffer.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b4 = new DescriptorBufferInfo { Buffer = _vsm.DemandBuffer.Buffer, Offset = 0, Range = Vk.WholeSize };

            var writes = stackalloc WriteDescriptorSet[5];
            writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _vsmMarkDescriptorSets[frameIdx], DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b0 };
            writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _vsmMarkDescriptorSets[frameIdx], DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b1 };
            writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _vsmMarkDescriptorSets[frameIdx], DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b2 };
            writes[3] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _vsmMarkDescriptorSets[frameIdx], DstBinding = 3, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b3 };
            writes[4] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _vsmMarkDescriptorSets[frameIdx], DstBinding = 4, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b4 };
            UpdateDeferredDescriptorSet(_vsmMarkDescriptorSets[frameIdx], new ReadOnlySpan<WriteDescriptorSet>(writes, 5));
        }

        private void UpdateVsmShadowDescriptors(int frameIdx)
        {
            if (_vsm == null) return;

            var bPage = new DescriptorBufferInfo { Buffer = _vsm.PageTableBuffer.Buffer, Offset = 0, Range = Vk.WholeSize };
            var bLight = new DescriptorBufferInfo { Buffer = _vsm.LightDescBuffer.Buffer, Offset = 0, Range = Vk.WholeSize };
            var bGlobal = new DescriptorBufferInfo { Buffer = _vsm.GlobalsBuffer.Buffer, Offset = 0, Range = Vk.WholeSize };
            var bFaces = new DescriptorBufferInfo { Buffer = _vsm.PointFaceBuffer.Buffer, Offset = 0, Range = Vk.WholeSize };
            var img = new DescriptorImageInfo
            {
                Sampler = _vsm.DepthSampler,
                ImageView = _vsm.DepthAtlasView,
                ImageLayout = ImageLayout.ShaderReadOnlyOptimal
            };

            var targetSet = _shadowDescriptorSets[frameIdx];
            var writes = stackalloc WriteDescriptorSet[5];
            writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = targetSet, DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &bPage };
            writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = targetSet, DstBinding = 3, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &bLight };
            writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = targetSet, DstBinding = 4, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &img };
            writes[3] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = targetSet, DstBinding = 5, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &bGlobal };
            writes[4] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = targetSet, DstBinding = 6, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &bFaces };
            UpdateDeferredDescriptorSet(targetSet, new ReadOnlySpan<WriteDescriptorSet>(writes, 5));
        }

        private void PrepareVsmLightsECS(List<int> lightIndices, ECSRegistry registry)
        {
            if (!GameRenderer.EnableVirtualShadowMaps || _vsm == null) return;

            _vsm.BeginLightLayout();
            var zRemap = new Matrix4(
                1, 0, 0, 0,
                0, 1, 0, 0,
                0, 0, 0.5f, 0,
                0, 0, 0.5f, 1
            );
            var faceViews = new Matrix4[6];

            bool mixedMode = GameRenderer.VsmPointLightsOnly;

            for (int i = 0; i < lightIndices.Count; i++)
            {
                int entityIdx = lightIndices[i];
                ref var light = ref registry.Lights[entityIdx];
                if (!light.CastShadows || light.ShadowMapIdx < 0) continue;

                // In mixed mode, VSM handles only point lights; directional/spot use traditional maps.
                if (mixedMode && light.Type != Light3DType.Point) continue;
                // Colored translucent shadows use traditional cubemaps for points.
                if (GameRenderer.ForceTraditionalPointShadowCubes && light.Type == Light3DType.Point) continue;

                int slot = light.ShadowMapIdx;
                var transform = registry.Transforms[entityIdx];
                var lightPos = transform.WorldMatrix.ExtractTranslation();
                float far = light.Type == Light3DType.Directional
                    ? Math.Max(light.Range, 100f)
                    : Math.Max(light.Range, 0.11f);

                if (light.Type == Light3DType.Point)
                {
                    VulkanVsmManager.BuildPointFaceMatrices(lightPos, far, zRemap, out var proj, faceViews);
                    _vsm.ConfigureLightPoint(slot, lightPos, far, light.SourceRadius, proj, faceViews);
                }
                else
                {
                    Vector3 lightDir = light.Direction.LengthSquared > 1e-6f ? Vector3.Normalize(light.Direction) : -Vector3.UnitZ;
                    Vector3 up = Math.Abs(Vector3.Dot(lightDir, Vector3.UnitY)) > 0.99f ? Vector3.UnitZ : Vector3.UnitY;
                    Matrix4 view;
                    Matrix4 proj;

                    if (light.Type == Light3DType.Spot)
                    {
                        view = Matrix4.LookAt(lightPos, lightPos + lightDir, up);
                        float fov = MathHelper.DegreesToRadians(Math.Max(light.OuterAngle, 5f) * 2f);
                        proj = Matrix4.CreatePerspectiveFieldOfView(fov, 1.0f, 0.1f, far * 1.5f) * zRemap;
                    }
                    else
                    {
                        uint shadowRes = VsmSettings.PhysicalAtlasRes;
                        float orthoSize = GetDirectionalShadowOrthoSize(light);
                        var focus = ComputeDirectionalShadowFocusWithCasters(registry, lightDir, up, orthoSize, shadowRes);
                        var shadowOrigin = focus - lightDir * orthoSize;
                        view = Matrix4.LookAt(shadowOrigin, focus, up);
                        proj = Matrix4.CreateOrthographicOffCenter(-orthoSize, orthoSize, -orthoSize, orthoSize, 0.1f, orthoSize * 4f) * zRemap;
                        lightPos = focus;
                    }

                    _vsm.ConfigureLight2D(slot, light.Type, view, proj, light, lightPos, far);
                }
            }

            _vsm.FinalizeLightLayout();
            _vsm.EnsurePageDemandForActiveLights();
            _vsm.SetShadowGeometryEpoch(_shadowGeometryEpoch);

            // CPU per-entity AABB demand: seeds the page table on cold/transitional frames so
            // the GPU mark pass has correct physical tiles available from frame 1. In steady
            // state the GPU mark pass handles all demand accurately, so we skip the expensive
            // 36-entity × N-light AABB projection loop entirely.
            bool geometryOrProjectionChanged = _meshDataDirty
                || _shadowGeometryEpoch != _lastVsmDemandGeometryEpoch
                || _vsm.AnySlotProjectionDirty;
            bool needsGeometryDemand = !_vsm.AllSlotsPrimed || geometryOrProjectionChanged;

            if (needsGeometryDemand)
                _vsm.DemandPagesFromSceneGeometry(registry);

            // DemandAllPointFacePages is internally gated — skips primed+static point lights.
            _vsm.DemandAllPointFacePages();

            if (geometryOrProjectionChanged)
                _vsm.ClearDynamicCasterCache();
            _lastVsmDemandGeometryEpoch = _shadowGeometryEpoch;

            _vsm.DemandPagesForDynamicShadowCasters(registry);
            _vsm.UploadLightTablesOnly();
            _vsm.CommitResolveLayoutSnapshot();
        }

        private void DispatchVsmMarkPass(CommandBuffer cmd, Matrix4 invProj, Matrix4 invView, Vector2 jitter)
        {
            if (!GameRenderer.EnableVirtualShadowMaps || _vsm == null) return;

            Profiler.BeginSample("VK: VSM Mark");

            uint ds = 1;
            var push = new VsmMarkPushConstants
            {
                InverseProjection = invProj,
                InverseView = invView,
                Near = _currentNear,
                Far = _currentFar,
                GridSizeX = _gridSize.X,
                GridSizeY = _gridSize.Y,
                GridSizeZ = _gridSize.Z,
                FroxelGridZ = Renderer.EnableVolumetricFog ? VulkanRTManager.FroxelDepth : 0,
                Resolution = new Vector2(_rt.RenderWidth, _rt.RenderHeight),
                Jitter = jitter,
                Downsample = ds,
                FrameIndex = (uint)_frameIndex,
                ShadowLightCount = (uint)Math.Max(_vsmShadowLightCount, 0)
            };

            var sets = stackalloc DescriptorSet[3];
            sets[0] = _clusteredGDescriptorSets[_frameIndex];
            sets[1] = _clusterDescriptorSets[_frameIndex];
            sets[2] = _vsmMarkDescriptorSets[_frameIndex];

            Hal(cmd).BindComputePipeline(_halVsmMarkPipeline);
            BindHalDescriptorSets(cmd, PipelineBindPoint.Compute, _halVsmMarkPipeline, 0, 3, sets);
            Hal(cmd).PushConstants(_halVsmMarkPipeline, Virtual3D.Graphics.ShaderStage.Compute, 0, (uint)sizeof(VsmMarkPushConstants), &push);

            uint gx = (uint)((_rt.RenderWidth + (int)(8 * ds) - 1) / (int)(8 * ds));
            uint gy = (uint)((_rt.RenderHeight + (int)(8 * ds) - 1) / (int)(8 * ds));
            Hal(cmd).Dispatch(Math.Max(gx, 1), Math.Max(gy, 1), 1);

            Profiler.EndSample("VK: VSM Mark");
        }

        private void RenderVsmTilesECS(CommandBuffer cmd, ECSRegistry registry)
        {
            if (!GameRenderer.EnableVirtualShadowMaps || _vsm == null || _vsm.DirtyTiles.Count == 0)
                return;

            Profiler.BeginSample("VK: VSM Raster");

            EnsureShadowCasterEntityList(registry);
            _shadowFrustumKey = Matrix4.Zero;

            Profiler.BeginSample("VK: VSM Prep Culling Data");
            int casterCount = _shadowCasterEntitiesScratch.Count;
            if (_castersMinScratch.Length < casterCount)
            {
                Array.Resize(ref _castersMinScratch, Math.Max(casterCount, 512));
                Array.Resize(ref _castersMaxScratch, Math.Max(casterCount, 512));
            }

            int tileCount = _vsm.DirtyTiles.Count;
            if (_vsmDirtyTilesScratch.Length < tileCount)
            {
                Array.Resize(ref _vsmDirtyTilesScratch, Math.Max(tileCount, 1024));
                Array.Resize(ref _visibleCasterCountsScratch, Math.Max(tileCount, 1024));
                Array.Resize(ref _visibleCasterOffsetsScratch, Math.Max(tileCount, 1024));
            }

            int maxVisibleSize = casterCount * tileCount;
            if (_visibleCasterIndicesScratch.Length < maxVisibleSize)
            {
                Array.Resize(ref _visibleCasterIndicesScratch, Math.Max(maxVisibleSize, 2048));
            }

            // Populate caster bounds
            for (int i = 0; i < casterCount; i++)
            {
                int e = _shadowCasterEntitiesScratch[i];
                ref var renderable = ref registry.Renderables[e];
                var entityTransform = registry.Transforms[e];
                var worldAABB = ResolveShadowCasterWorldAabb(renderable, entityTransform);
                _castersMinScratch[i] = worldAABB.Min;
                _castersMaxScratch[i] = worldAABB.Max;
            }

            for (int i = 0; i < tileCount; i++)
                _vsmDirtyTilesScratch[i] = _vsm.DirtyTiles[i];

            Profiler.EndSample("VK: VSM Prep Culling Data");

            Profiler.BeginSample("VK: VSM Culling");
            VsmCasterCulling.CullCasters(
                _castersMinScratch,
                _castersMaxScratch,
                casterCount,
                _vsmDirtyTilesScratch,
                tileCount,
                _visibleCasterIndicesScratch,
                _visibleCasterCountsScratch,
                _visibleCasterOffsetsScratch,
                _visibleCasterIndicesScratch.Length);
            Profiler.EndSample("VK: VSM Culling");

            TransitionTrackedLayout(cmd, _vsm.DepthAtlasImage, Format.D32Sfloat, ref _vsm.DepthAtlasLayout,
                ImageLayout.DepthStencilAttachmentOptimal, ImageAspectFlags.DepthBit);

            uint tileSize = VsmSettings.TileSize;
            var texDS = _rt.TextureDescriptorSet;
            bool pipelineBound = false;

            Profiler.BeginSample("VK: VSM Submit Draw Calls");

            if (tileCount > 0)
            {
                // 1. Begin a single render pass spanning the entire atlas with LoadOp = Load
                // to preserve cached pages. We will selectively clear dirty tiles.
                var depthAttachment = new RenderingAttachmentInfo
                {
                    SType = StructureType.RenderingAttachmentInfo,
                    ImageView = _vsm.DepthAtlasView,
                    ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
                    LoadOp = AttachmentLoadOp.Load,
                    StoreOp = AttachmentStoreOp.Store
                };

                var renderingInfo = new RenderingInfo
                {
                    SType = StructureType.RenderingInfo,
                    RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D(_vsm.AtlasRes, _vsm.AtlasRes)),
                    LayerCount = 1,
                    PDepthAttachment = &depthAttachment
                };

                BeginHalRendering(cmd, &renderingInfo);

                for (int i = 0; i < tileCount; i++)
                {
                    var tile = _vsm.DirtyTiles[i];
                    float ox = tile.PhysTileX * tileSize;
                    float oy = tile.PhysTileY * tileSize;
                    var scissor = new Rect2D(new Offset2D((int)ox, (int)oy), new Extent2D(tileSize, tileSize));

                    // 2. Selectively clear only the active tile if ClearDepth is requested
                    if (tile.ClearDepth)
                    {
                        Hal(cmd).ClearDepthAttachment(1f, (int)ox, (int)oy, (int)tileSize, (int)tileSize);
                    }

                    // All VSM tiles (point + directional/spot) must use shadow_bf.vert so multi-tile
                    // raster applies vsmTileBiasMat. shadow_bf_2d.vert omits tile bias and breaks
                    // directional self-shadows (misplaced / camera-swimming on terrain).
                    if (!pipelineBound)
                    {
                        Hal(cmd).BindPipeline(_halShadowPipeline);
                        BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, _halShadowPipeline, 0, 1, &texDS);
                        pipelineBound = true;
                    }

                    var viewport = new Viewport(ox, oy, tileSize, tileSize, 0, 1);
                    SetViewport(cmd, in viewport);
                    SetScissor(cmd, in scissor);

                    var push = new ShadowPushConstants
                    {
                        Model = Matrix4.Identity,
                        View = tile.ShadowView,
                        Proj = tile.TileProj,
                        LightPos = tile.LightPos,
                        FarPlane = tile.FarPlane,
                        LightType = tile.LightType == 0 ? 0 : tile.LightType,
                        AlbedoColor = Vector4.One,
                        VsmTilePass = tile.VirtualTilesXY > 1 ? 1 : 0,
                        VsmVirtTileXY = PackVsmVirtTileXY(tile.VirtTileX, tile.VirtTileY),
                        VsmVirtualParams = PackVsmVirtualParams(tile.VirtualRes, tile.VirtualTilesXY)
                    };

                    int startOffset = _visibleCasterOffsetsScratch[i];
                    int visibleCount = _visibleCasterCountsScratch[i];
                    if (visibleCount > casterCount) visibleCount = casterCount;

                    DrawShadowCastersPreCulledECS(cmd, push, registry, _visibleCasterIndicesScratch, startOffset, visibleCount);
                }

                // 3. End the single render pass
                Hal(cmd).EndRendering();
            }

            Profiler.EndSample("VK: VSM Submit Draw Calls");


            TransitionTrackedLayout(cmd, _vsm.DepthAtlasImage, Format.D32Sfloat, ref _vsm.DepthAtlasLayout,
                ImageLayout.ShaderReadOnlyOptimal, ImageAspectFlags.DepthBit);

            _vsm.ClearDirtyFlags();
            Profiler.AddCount("VSM Tiles Rasterized", _vsm.DirtyTiles.Count);
            Profiler.EndSample("VK: VSM Raster");
        }

        private void RenderVsmPipelineECS(CommandBuffer cmd, ECSRegistry registry, List<int> lightIndices,
            Matrix4 invProj, Matrix4 invView, Vector2 jitter)
        {
            if (!GameRenderer.EnableVirtualShadowMaps || _vsmShadowLightCount <= 0) return;

            Profiler.BeginSample("VK: VSM Pipeline");
            InitVsmPipelines();
            uint pagesPerLight = VsmSettings.PagesPerPointLight();
            _vsm!.EnsureResources(_rt.RenderWidth, _rt.RenderHeight, _vsmShadowLightCount, pagesPerLight);
            // Quality/atlas changes can destroy and recreate VSM buffers inside
            // EnsureResources. Refresh every dependent descriptor set before the mark
            // dispatch so no set retains a handle to the old GlobalsBuffer.
            UpdateVsmMarkDescriptors(_frameIndex);
            UpdateVsmShadowDescriptors(_frameIndex);
            _vsm.BeginFrame((uint)_frameIndex);

            Profiler.BeginSample("VK: VSM Prepare");
            PrepareVsmLightsECS(lightIndices, registry);
            Profiler.EndSample("VK: VSM Prepare");

            BarrierClusterListsForVsmMark(cmd);
            DispatchVsmMarkPass(cmd, invProj, invView, jitter);

            Profiler.BeginSample("VK: VSM ProcessPages");
            if (EngineDiagnostics.EnableRuntimeStats)
            {
                Profiler.SetContext("VsmDemandBitsIn", _vsm.CountDemandBits());
                Profiler.SetContext("VsmPageRequests", _vsm.CountPageRequestFlags());
            }

            _vsm.ProcessPageRequests();

            if (EngineDiagnostics.EnableRuntimeStats)
                Profiler.SetContext("VsmDemandBits", _vsm.CountDemandBits());
            _vsm.FlushPageTableIfDirty();
            Profiler.EndSample("VK: VSM ProcessPages");

            RenderVsmTilesECS(cmd, registry);
            _vsm.MarkPagesRasterized(_vsm.DirtyTiles);
            _vsm.FlushPageTableIfDirty();
            _vsm.CommitSlotRasterCache();
            _vsm.ClearDemand();

            Profiler.SetContext("VsmDirtyTiles", _vsm.DirtyTiles.Count);
            Profiler.SetContext("VsmSlotsPrimed", _vsm.AllSlotsPrimed ? 1 : 0);
            if (EngineDiagnostics.EnableRuntimeStats)
            {
                Profiler.SetContext("VsmValidPages", _vsm.CountValidPages());
                Profiler.SetContext("VsmAtlasRes", (int)_vsm.AtlasRes);
                Profiler.SetContext("VsmPhysTiles", (int)(VsmSettings.PhysicalTilesXY * VsmSettings.PhysicalTilesXY));
            }

            Profiler.EndSample("VK: VSM Pipeline");
        }

        private void BarrierClusterListsForVsmMark(CommandBuffer cmd)
        {
            var barrier = new MemoryBarrier
            {
                SType = StructureType.MemoryBarrier,
                SrcAccessMask = AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit
            };
            Hal(cmd).MemoryBarrier(Virtual3D.Graphics.PipelineStageMask.ComputeShader, Virtual3D.Graphics.PipelineStageMask.ComputeShader, Virtual3D.Graphics.ResourceState.ShaderWrite, Virtual3D.Graphics.ResourceState.ShaderRead);
        }

        private void DestroyVsmResources()
        {
            if (_vsmMarkPipeline.Handle != 0)
                _vk.DestroyPipeline(_device, _vsmMarkPipeline, null);
            if (_vsmMarkPipelineLayout.Handle != 0)
                _vk.DestroyPipelineLayout(_device, _vsmMarkPipelineLayout, null);
            if (_vsmMarkDescriptorSetLayout.Handle != 0)
                _vk.DestroyDescriptorSetLayout(_device, _vsmMarkDescriptorSetLayout, null);
            _vsm?.Dispose();
            _vsm = null;
            _vsmPipelinesInitialized = false;
        }
    }
}
