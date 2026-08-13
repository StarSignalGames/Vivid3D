using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.ECS;
using Virtual3D.World;
using Light3DType = Virtual3D.World.Light3DType;

namespace Virtual3D.Graphics.DX12
{
    /// <summary>
    /// DX12 Virtual Shadow Map pipeline — mirrors <c>VulkanRasterManager.Vsm.cs</c>.
    /// Point and spot lights always use VSM when enabled (full VSM; not point-only mixed mode).
    /// Directional lights keep CSM when <see cref="GameRenderer.EnableDirectionalCSM"/> is on.
    /// </summary>
    public unsafe sealed partial class RasterManagerDX12
    {
        private VsmManagerDX12? _vsm;
        private PipelineState? _vsmMarkPipeline;
        private DescriptorSetLayout? _vsmMarkDepthLayout;
        private DescriptorSetLayout? _vsmMarkDataLayout;
        private DescriptorSet? _vsmMarkDepthSet;
        private DescriptorSet? _vsmMarkDataSet;
        private bool _vsmPipelinesInitialized;
        private int _vsmShadowLightCount;
        private uint _shadowGeometryEpoch;
        private uint _lastVsmDemandGeometryEpoch = uint.MaxValue;
        private int _vsmFrameIndex;

        private readonly List<int> _shadowCasterEntitiesScratch = new();
        private readonly List<int> _vsmLightEntityIndices = new();
        private int _shadowCasterListFrame = -1;
        private Vector3[] _castersMinScratch = Array.Empty<Vector3>();
        private Vector3[] _castersMaxScratch = Array.Empty<Vector3>();
        private VsmDirtyTile[] _vsmDirtyTilesScratch = Array.Empty<VsmDirtyTile>();
        private int[] _visibleCasterIndicesScratch = Array.Empty<int>();
        private int[] _visibleCasterCountsScratch = Array.Empty<int>();
        private int[] _visibleCasterOffsetsScratch = Array.Empty<int>();

        /// <summary>
        /// DX12 VSM policy matches Vulkan: when VSM is on, point lights always use VSM
        /// (cubes only if VSM is disabled). With <see cref="GameRenderer.VsmPointLightsOnly"/>,
        /// spot/dir stay on traditional maps; otherwise spot/dir also use VSM (CSM still wins for dir).
        /// </summary>
        private static bool Dx12VsmEnabled => GameRenderer.EnableVirtualShadowMaps;

        private static bool UsesDx12Vsm(Light3DType type)
        {
            if (!Dx12VsmEnabled) return false;
            if (type == Light3DType.Directional && GameRenderer.EnableDirectionalCSM)
                return false;
            // Vulkan PreUpdateShadowsECS: vsmEnabled && (!mixedMode || type == Point)
            if (GameRenderer.VsmPointLightsOnly)
                return type == Light3DType.Point;
            return true;
        }

        private void EnsureVsmManager()
        {
            if (_vsm != null)
            {
                _vsm.EnsureResources((int)_ctx.Deferred.Width, (int)_ctx.Deferred.Height, Math.Max(1, _vsmShadowLightCount), VsmSettings.PagesPerPointLight());
                return;
            }

            _vsm = new VsmManagerDX12(_api);
            _vsm.EnsureResources((int)_ctx.Deferred.Width, (int)_ctx.Deferred.Height, Math.Max(1, _vsmShadowLightCount), VsmSettings.PagesPerPointLight());
            _vsmAtlasNeedsClear = true;
        }

        private bool _vsmAtlasNeedsClear;

        private void InitVsmPipelines()
        {
            if (_vsmPipelinesInitialized) return;
            EnsureVsmManager();

            _vsmMarkDepthLayout = _api.CreateDescriptorSetLayout(new[]
            {
                // Match vsm_mark.comp.hlsl: uGDepth at t3/s3 space0 (same binding as lighting GBuffer depth).
                new DescriptorBinding { Binding = 3, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Compute },
            });
            _vsmMarkDataLayout = _api.CreateDescriptorSetLayout(new[]
            {
                new DescriptorBinding { Binding = 0, Type = DescriptorType.StorageBuffer, Count = 1, Stages = ShaderStage.Compute, Writable = true },
                new DescriptorBinding { Binding = 1, Type = DescriptorType.StorageBuffer, Count = 1, Stages = ShaderStage.Compute, Writable = false },
                new DescriptorBinding { Binding = 2, Type = DescriptorType.StorageBuffer, Count = 1, Stages = ShaderStage.Compute, Writable = false },
                new DescriptorBinding { Binding = 3, Type = DescriptorType.StorageBuffer, Count = 1, Stages = ShaderStage.Compute, Writable = false },
                new DescriptorBinding { Binding = 4, Type = DescriptorType.StorageBuffer, Count = 1, Stages = ShaderStage.Compute, Writable = true },
            });

            // space1 lights: reuse lighting cluster layout (t0 lights).
            byte[] markCs = DX12ShaderCompiler.LoadOrCompile("vsm_mark.comp.hlsl", DX12ShaderCompiler.ShaderKind.Compute);
            _vsmMarkPipeline = _api.CreateComputePipeline(new ComputePipelineDesc
            {
                CS = _api.CreateShaderModule(markCs),
                SetLayouts = new[] { _vsmMarkDepthLayout, _lightingClusterLayout!, _vsmMarkDataLayout },
                PushConstants = new[]
                {
                    new PushConstantRangeDesc { Stages = ShaderStage.Compute, Offset = 0, Size = (uint)sizeof(VsmMarkPushConstants) }
                }
            });

            _vsmMarkDepthSet = _pool!.Allocate(_vsmMarkDepthLayout);
            _vsmMarkDataSet = _pool.Allocate(_vsmMarkDataLayout);
            UpdateVsmMarkDescriptors();
            _vsmPipelinesInitialized = true;
        }

        private void UpdateVsmMarkDescriptors()
        {
            if (_vsm == null || _vsmMarkDepthSet == null || _vsmMarkDataSet == null) return;

            var gb = _ctx.Deferred;
            _api.UpdateDescriptorSet(_vsmMarkDepthSet, new[]
            {
                new DescriptorWrite
                {
                    Binding = 3,
                    Type = DescriptorType.CombinedImageSampler,
                    ImageView = gb.Depth.SampledView,
                    Sampler = _ctx.NearestSampler,
                    ImageState = ResourceState.ShaderRead
                }
            });

            const uint pageStride = 16;
            const uint globalsStride = 32;
            const uint lightStride = 224;
            const uint faceStride = 128;
            _api.UpdateDescriptorSet(_vsmMarkDataSet, new[]
            {
                new DescriptorWrite { Binding = 0, Type = DescriptorType.StorageBuffer, Buffer = _vsm.PageTableBuffer, BufferRange = _vsm.PageTableBuffer.SizeBytes, StructureStride = pageStride, Writable = true },
                new DescriptorWrite { Binding = 1, Type = DescriptorType.StorageBuffer, Buffer = _vsm.LightDescBuffer, BufferRange = _vsm.LightDescBuffer.SizeBytes, StructureStride = lightStride, Writable = false },
                new DescriptorWrite { Binding = 2, Type = DescriptorType.StorageBuffer, Buffer = _vsm.GlobalsBuffer, BufferRange = _vsm.GlobalsBuffer.SizeBytes, StructureStride = globalsStride, Writable = false },
                new DescriptorWrite { Binding = 3, Type = DescriptorType.StorageBuffer, Buffer = _vsm.PointFaceBuffer, BufferRange = _vsm.PointFaceBuffer.SizeBytes, StructureStride = faceStride, Writable = false },
                new DescriptorWrite { Binding = 4, Type = DescriptorType.StorageBuffer, Buffer = _vsm.DemandBuffer, BufferRange = _vsm.DemandBuffer.SizeBytes, StructureStride = 4, Writable = true },
            });
        }

        private void UpdateVsmLightingDescriptors()
        {
            if (_vsm == null || _lightingShadowSet == null) return;
            EnsureBuffer(ref _csmBuffer, (ulong)(MaxShadowMaps * sizeof(DirectionalCsmEntryDx)), GPUBufferUsage.Vertex);

            const uint pageStride = 16;
            const uint globalsStride = 32;
            const uint lightStride = 224;
            const uint faceStride = 128;
            _api.UpdateDescriptorSet(_lightingShadowSet, new[]
            {
                new DescriptorWrite { Binding = 2, Type = DescriptorType.StorageBuffer, Buffer = _vsm.PageTableBuffer, BufferRange = _vsm.PageTableBuffer.SizeBytes, StructureStride = pageStride, Writable = false },
                new DescriptorWrite { Binding = 3, Type = DescriptorType.StorageBuffer, Buffer = _vsm.LightDescBuffer, BufferRange = _vsm.LightDescBuffer.SizeBytes, StructureStride = lightStride, Writable = false },
                new DescriptorWrite
                {
                    Binding = 4,
                    Type = DescriptorType.CombinedImageSampler,
                    ImageView = _vsm.DepthAtlasSrv,
                    Sampler = _vsm.DepthSampler,
                    ImageState = ResourceState.ShaderRead
                },
                new DescriptorWrite { Binding = 5, Type = DescriptorType.StorageBuffer, Buffer = _vsm.GlobalsBuffer, BufferRange = _vsm.GlobalsBuffer.SizeBytes, StructureStride = globalsStride, Writable = false },
                new DescriptorWrite { Binding = 6, Type = DescriptorType.StorageBuffer, Buffer = _vsm.PointFaceBuffer, BufferRange = _vsm.PointFaceBuffer.SizeBytes, StructureStride = faceStride, Writable = false },
                new DescriptorWrite { Binding = 7, Type = DescriptorType.StorageBuffer, Buffer = _csmBuffer!, BufferRange = _csmBuffer!.SizeBytes, StructureStride = (uint)sizeof(DirectionalCsmEntryDx), Writable = false },
            });
        }

        private void PrepareVsmLightsECS(List<int> lightIndices, ECSRegistry registry)
        {
            if (!Dx12VsmEnabled || _vsm == null) return;

            _vsm.BeginLightLayout();
            var zRemap = new Matrix4(
                1, 0, 0, 0,
                0, 1, 0, 0,
                0, 0, 0.5f, 0,
                0, 0, 0.5f, 1
            );
            var faceViews = new Matrix4[6];

            for (int i = 0; i < lightIndices.Count; i++)
            {
                int entityIdx = lightIndices[i];
                ref var light = ref registry.Lights[entityIdx];
                if (!light.CastShadows || light.ShadowMapIdx < 0) continue;

                // Directional uses CSM when enabled — skip VSM configure for those.
                if (light.Type == Light3DType.Directional && GameRenderer.EnableDirectionalCSM)
                    continue;

                int slot = light.ShadowMapIdx;
                var transform = registry.Transforms[entityIdx];
                var lightPos = transform.WorldMatrix.ExtractTranslation();
                float far = light.Type == Light3DType.Directional
                    ? Math.Max(light.Range, 100f)
                    : Math.Max(light.Range, 0.11f);

                if (light.Type == Light3DType.Point)
                {
                    VsmManagerDX12.BuildPointFaceMatrices(lightPos, far, zRemap, out var proj, faceViews);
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

            bool geometryOrProjectionChanged = _shadowGeometryEpoch != _lastVsmDemandGeometryEpoch
                || _vsm.AnySlotProjectionDirty;
            bool needsGeometryDemand = !_vsm.AllSlotsPrimed || geometryOrProjectionChanged;

            if (needsGeometryDemand)
                _vsm.DemandPagesFromSceneGeometry(registry);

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
            if (!Dx12VsmEnabled || _vsm == null || _vsmMarkPipeline == null) return;

            uint ds = 1;
            var gb = _ctx.Deferred;
            var push = new VsmMarkPushConstants
            {
                InverseProjection = invProj,
                InverseView = invView,
                Near = _frameNear,
                Far = _frameFar,
                GridSizeX = _gridSize.X,
                GridSizeY = _gridSize.Y,
                GridSizeZ = _gridSize.Z,
                FroxelGridZ = 0,
                Resolution = new Vector2(gb.Width, gb.Height),
                Jitter = jitter,
                Downsample = ds,
                FrameIndex = (uint)_vsmFrameIndex,
                ShadowLightCount = (uint)Math.Max(_vsmShadowLightCount, 0)
            };

            // Cluster lights set (space1) — reuse lighting cluster descriptors.
            if (_lightingClusterSet != null && _lightBuffer != null)
            {
                _api.UpdateDescriptorSet(_lightingClusterSet, new[]
                {
                    new DescriptorWrite { Binding = 0, Type = DescriptorType.StorageBuffer, Buffer = _lightBuffer, BufferRange = _lightBuffer.SizeBytes, StructureStride = (uint)sizeof(RTLight), Writable = false },
                    new DescriptorWrite { Binding = 2, Type = DescriptorType.StorageBuffer, Buffer = _lightIndexList!, BufferRange = _lightIndexList!.SizeBytes, StructureStride = 4, Writable = false },
                    new DescriptorWrite { Binding = 3, Type = DescriptorType.StorageBuffer, Buffer = _clusterLightList!, BufferRange = _clusterLightList!.SizeBytes, StructureStride = 8, Writable = false },
                });
            }

            cmd.MemoryBarrier(PipelineStageMask.ComputeShader, PipelineStageMask.ComputeShader, ResourceState.ShaderWrite, ResourceState.ShaderWrite);
            cmd.BindComputePipeline(_vsmMarkPipeline);
            cmd.BindDescriptorSet(PipelineBindPoint.Compute, _vsmMarkPipeline, 0, _vsmMarkDepthSet!);
            if (_lightingClusterSet != null)
                cmd.BindDescriptorSet(PipelineBindPoint.Compute, _vsmMarkPipeline, 1, _lightingClusterSet);
            cmd.BindDescriptorSet(PipelineBindPoint.Compute, _vsmMarkPipeline, 2, _vsmMarkDataSet!);
            cmd.PushConstants(_vsmMarkPipeline, ShaderStage.Compute, 0, (uint)sizeof(VsmMarkPushConstants), &push);

            uint gx = (uint)((gb.Width + (int)(8 * ds) - 1) / (int)(8 * ds));
            uint gy = (uint)((gb.Height + (int)(8 * ds) - 1) / (int)(8 * ds));
            cmd.Dispatch(Math.Max(gx, 1), Math.Max(gy, 1), 1);
            cmd.MemoryBarrier(PipelineStageMask.ComputeShader, PipelineStageMask.ComputeShader, ResourceState.ShaderWrite, ResourceState.ShaderRead);
        }

        private void RenderVsmTilesECS(CommandBuffer cmd, ECSRegistry registry)
        {
            if (!Dx12VsmEnabled || _vsm == null || _vsm.DirtyTiles.Count == 0)
                return;
            // Prefer VSM tile pipeline (in-shader bias like Vulkan shadow_bf). Fall back to baked MVP.
            PipelineState? tilePipeline = _vsmTileShadowPipeline ?? _shadowPipeline;
            if (tilePipeline == null)
                return;

            EnsureShadowCasterEntityList(registry);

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

            int maxVisibleSize = Math.Max(casterCount * tileCount, 1);
            if (_visibleCasterIndicesScratch.Length < maxVisibleSize)
                Array.Resize(ref _visibleCasterIndicesScratch, Math.Max(maxVisibleSize, 2048));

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

            cmd.TransitionTexture(_vsm.DepthAtlas, ResourceState.ShaderRead, ResourceState.DepthAttachment);

            uint tileSize = VsmSettings.TileSize;
            cmd.BeginRendering(new RenderPassDesc
            {
                Colors = Array.Empty<RenderAttachment>(),
                Depth = new RenderAttachment
                {
                    View = _vsm.DepthAtlasDsv,
                    State = ResourceState.DepthAttachment,
                    Load = LoadOp.Load,
                    Store = StoreOp.Store,
                    Clear = ClearValue.DepthStencil(1f)
                },
                Width = _vsm.AtlasRes,
                Height = _vsm.AtlasRes
            });

            cmd.BindPipeline(tilePipeline);
            bool useVsmTilePush = ReferenceEquals(tilePipeline, _vsmTileShadowPipeline);

            for (int i = 0; i < tileCount; i++)
            {
                var tile = _vsm.DirtyTiles[i];
                float ox = tile.PhysTileX * tileSize;
                float oy = tile.PhysTileY * tileSize;

                if (tile.ClearDepth)
                    cmd.ClearDepthAttachment(1f, (int)ox, (int)oy, (int)tileSize, (int)tileSize);

                // D3D12 clip +Y maps opposite to Vulkan with a positive-height viewport.
                // VSM sampling uses clip.xy*0.5+0.5 (same math as Vulkan); flip Y at record
                // time so atlas texels line up with those UVs (same fix as spot/cube shadows).
                cmd.SetViewport(new Viewport
                {
                    X = ox,
                    Y = oy + tileSize,
                    Width = tileSize,
                    Height = -(float)tileSize,
                    MinDepth = 0,
                    MaxDepth = 1
                });
                cmd.SetScissor(new ScissorRect { X = (int)ox, Y = (int)oy, Width = (int)tileSize, Height = (int)tileSize });

                int startOffset = _visibleCasterOffsetsScratch[i];
                int visibleCount = _visibleCasterCountsScratch[i];
                if (visibleCount > casterCount) visibleCount = casterCount;

                for (int c = 0; c < visibleCount; c++)
                {
                    int casterIdx = _visibleCasterIndicesScratch[startOffset + c];
                    if ((uint)casterIdx >= (uint)_shadowCasterEntitiesScratch.Count) continue;
                    int e = _shadowCasterEntitiesScratch[casterIdx];
                    ref var rend = ref registry.Renderables[e];
                    if (rend.Mesh == null || rend.Mesh.IndexCount == 0) continue;
                    var gpu = GetOrCreateMeshGpu(rend.Mesh);
                    var model = registry.Transforms[e].WorldMatrix;

                    if (useVsmTilePush)
                    {
                        var push = new VsmTileShadowPush
                        {
                            Model = model,
                            View = tile.ShadowView,
                            Proj = tile.TileProj,
                            LightPos = tile.LightPos,
                            FarPlane = tile.FarPlane,
                            AlbedoMapIdx = -1,
                            LightType = tile.LightType,
                            AlbedoColor = Vector4.One,
                            VsmTilePass = tile.VirtualTilesXY > 1 ? 1 : 0,
                            VsmVirtTileXY = PackVsmVirtTileXY(tile.VirtTileX, tile.VirtTileY),
                            VsmVirtualParams = PackVsmVirtualParams(tile.VirtualRes, tile.VirtualTilesXY)
                        };
                        cmd.PushConstants(tilePipeline, ShaderStage.Vertex | ShaderStage.Fragment, 0, (uint)sizeof(VsmTileShadowPush), &push);
                    }
                    else
                    {
                        Matrix4 tileProj = tile.VirtualTilesXY > 1
                            ? VsmManagerDX12.BuildTileRasterProj(tile.TileProj, tile.VirtTileX, tile.VirtTileY, tile.VirtualRes)
                            : tile.TileProj;
                        Matrix4 lightVP = tile.ShadowView * tileProj;
                        var push = new ShadowPush
                        {
                            MVP = model * lightVP,
                            Model = model,
                            LightPos = tile.LightPos,
                            FarPlane = tile.FarPlane,
                            LightType = tile.LightType
                        };
                        cmd.PushConstants(tilePipeline, ShaderStage.Vertex | ShaderStage.Fragment, 0, (uint)sizeof(ShadowPush), &push);
                    }

                    cmd.BindVertexBuffer(gpu.Vbo);
                    cmd.BindIndexBuffer(gpu.Ibo, 0, IndexType.UInt32);
                    cmd.DrawIndexed((uint)gpu.IndexCount);
                }
            }

            cmd.EndRendering();
            cmd.TransitionTexture(_vsm.DepthAtlas, ResourceState.DepthAttachment, ResourceState.ShaderRead);
            _vsm.ClearDirtyFlags();
        }

        private static uint PackVsmVirtTileXY(uint x, uint y) => x | (y << 16);
        private static uint PackVsmVirtualParams(uint virtualRes, uint tilesXY) => virtualRes | (tilesXY << 16);

        private void RenderVsmPipelineECS(CommandBuffer cmd, ECSRegistry registry, List<int> lightIndices,
            Matrix4 invProj, Matrix4 invView, Vector2 jitter)
        {
            if (!Dx12VsmEnabled || _vsmShadowLightCount <= 0) return;

            InitVsmPipelines();
            uint pagesPerLight = VsmSettings.PagesPerPointLight();
            _vsm!.EnsureResources((int)_ctx.Deferred.Width, (int)_ctx.Deferred.Height, _vsmShadowLightCount, pagesPerLight);
            UpdateVsmMarkDescriptors();

            if (_vsm.AtlasNeedsClear || _vsmAtlasNeedsClear)
            {
                // Clear on the frame cmd — never ExecuteImmediate mid-frame (push-CBV ring).
                cmd.TransitionTexture(_vsm.DepthAtlas, ResourceState.Undefined, ResourceState.DepthAttachment);
                cmd.ClearDepthTexture(_vsm.DepthAtlasDsv, 1f);
                cmd.TransitionTexture(_vsm.DepthAtlas, ResourceState.DepthAttachment, ResourceState.ShaderRead);
                _vsm.AtlasNeedsClear = false;
                _vsmAtlasNeedsClear = false;
            }

            _vsm.BeginFrame((uint)_vsmFrameIndex);

            PrepareVsmLightsECS(lightIndices, registry);
            ValidateVsmPrepareOrThrow(registry, lightIndices);
            _vsm.UploadCpuTablesForMark(cmd);

            // Mark pass needs UAV access on page+demand (upload left page in ShaderRead).
            cmd.PipelineBarrier(new[]
            {
                new Barrier { Buffer = _vsm.PageTableBuffer, After = ResourceState.ShaderWrite },
                new Barrier { Buffer = _vsm.DemandBuffer, After = ResourceState.ShaderWrite },
            });
            DispatchVsmMarkPass(cmd, invProj, invView, jitter);
            _vsm.RecordMarkResultsToReadback(cmd);

            // ProcessPageRequests uses CPU mirrors (prev-frame GPU mark via BeginFrame Pull + this-frame CPU demand).
            _vsm.ProcessPageRequests();
            _vsm.FlushPageTableIfDirty(cmd);

            // Fail hard on silent "fully lit" failure modes (empty pages / failed resolve / missed flush).
            _vsm.ValidateFrameOrThrow(_vsmShadowLightCount);

            if (!_loggedVsmTilesOnce || _vsm.DirtyTiles.Count == 0)
            {
                if (!_loggedVsmTilesOnce || !_loggedVsmEmptyOnce)
                {
                    if (_vsm.DirtyTiles.Count == 0)
                        _loggedVsmEmptyOnce = true;
                    _loggedVsmTilesOnce = true;
                    Console.WriteLine(
                        $"[RasterManagerDX12] VSM frame: dirtyTiles={_vsm.DirtyTiles.Count}, " +
                        $"validPages={_vsm.CountValidPages()}, demandBits={_vsm.CountDemandBits()}, " +
                        $"shadowLights={_vsmShadowLightCount}, atlas={_vsm.AtlasRes}");
                }
            }

            if (_vsm.DirtyTiles.Count > 0 && _vsmTileShadowPipeline == null && _shadowPipeline == null)
            {
                throw new InvalidOperationException(
                    "[VSM-DX12] Dirty tiles exist but neither VSM tile nor shadow mesh pipeline is available.");
            }

            RenderVsmTilesECS(cmd, registry);
            _vsm.MarkPagesRasterized(_vsm.DirtyTiles);
            _vsm.FlushPageTableIfDirty(cmd);
            _vsm.CommitSlotRasterCache();
            _vsm.ClearDemand();

            // Ensure lighting sees page table as SRV (Flush already promotes; mark path may leave CopySource).
            cmd.PipelineBarrier(new[]
            {
                new Barrier { Buffer = _vsm.PageTableBuffer, After = ResourceState.ShaderRead },
                new Barrier { Buffer = _vsm.DemandBuffer, After = ResourceState.ShaderRead },
            });

            UpdateVsmLightingDescriptors();
            _vsmFrameIndex++;
        }

        private void ValidateVsmPrepareOrThrow(ECSRegistry registry, List<int> lightIndices)
        {
            if (_vsm == null)
                throw new InvalidOperationException("[VSM-DX12] Prepare: VsmManager is null.");

            if (Marshal.SizeOf<VsmLightDesc>() != VsmGpuLayout.LightDescStride)
            {
                throw new InvalidOperationException(
                    $"[VSM-DX12] VsmLightDesc CPU size is {Marshal.SizeOf<VsmLightDesc>()}, expected {VsmGpuLayout.LightDescStride}.");
            }

            for (int i = 0; i < lightIndices.Count; i++)
            {
                int entityIdx = lightIndices[i];
                ref var light = ref registry.Lights[entityIdx];
                if (!light.CastShadows || light.ShadowMapIdx < 0)
                {
                    throw new InvalidOperationException(
                        $"[VSM-DX12] Prepare: VSM light entity {entityIdx} has CastShadows={light.CastShadows}, ShadowMapIdx={light.ShadowMapIdx}.");
                }

                int slot = light.ShadowMapIdx;
                if (!_vsm.IsSlotActive(slot) || _vsm.GetSlotPageCount(slot) == 0)
                {
                    throw new InvalidOperationException(
                        $"[VSM-DX12] Prepare: entity {entityIdx} slot {slot} was not configured (active={_vsm.IsSlotActive(slot)}, pageCount={_vsm.GetSlotPageCount(slot)}). " +
                        "Pad2=1 would sample an empty VSM light desc.");
                }
            }
        }

        private bool _loggedVsmTilesOnce;
        private bool _loggedVsmEmptyOnce;

        private void EnsureShadowCasterEntityList(ECSRegistry registry)
        {
            if (_shadowCasterListFrame == _vsmFrameIndex)
                return;

            _shadowCasterEntitiesScratch.Clear();
            const int maskRenderable = ECSRegistry.MaskRenderable;
            for (int e = 0; e < registry.EntityCount; e++)
            {
                if (!registry.EntityActive[e] || (registry.ComponentMask[e] & maskRenderable) == 0)
                    continue;
                ref var renderable = ref registry.Renderables[e];
                if (!renderable.CastShadows || renderable.Mesh == null || renderable.Mesh.IndexCount == 0)
                    continue;
                _shadowCasterEntitiesScratch.Add(e);
            }
            _shadowCasterListFrame = _vsmFrameIndex;
        }

        private static float GetDirectionalShadowOrthoSize(in ELight light)
        {
            float far = Math.Max(light.Range, 100f);
            return Math.Max(far * 0.5f, 50f);
        }

        private Vector3 ComputeDirectionalShadowFocusWithCasters(ECSRegistry registry, Vector3 lightDir, Vector3 up,
            float orthoSize, uint shadowRes)
        {
            Vector3 right = Vector3.Normalize(Vector3.Cross(up, lightDir));
            Vector3 shadowUp = Vector3.Normalize(Vector3.Cross(lightDir, right));

            float minR = float.MaxValue, maxR = float.MinValue;
            float minU = float.MaxValue, maxU = float.MinValue;

            void IncludePoint(Vector3 worldPos)
            {
                float r = Vector3.Dot(worldPos, right);
                float u = Vector3.Dot(worldPos, shadowUp);
                minR = Math.Min(minR, r);
                maxR = Math.Max(maxR, r);
                minU = Math.Min(minU, u);
                maxU = Math.Max(maxU, u);
            }

            IncludePoint(_ctx.CurrentCamPos);
            EnsureShadowCasterEntityList(registry);
            for (int i = 0; i < _shadowCasterEntitiesScratch.Count; i++)
            {
                int e = _shadowCasterEntitiesScratch[i];
                ref var renderable = ref registry.Renderables[e];
                if (renderable.Mesh == null) continue;
                var worldAabb = ResolveShadowCasterWorldAabb(renderable, registry.Transforms[e]);
                IncludePoint(worldAabb.Min);
                IncludePoint(worldAabb.Max);
                IncludePoint(new Vector3(worldAabb.Min.X, worldAabb.Min.Y, worldAabb.Max.Z));
                IncludePoint(new Vector3(worldAabb.Min.X, worldAabb.Max.Y, worldAabb.Min.Z));
                IncludePoint(new Vector3(worldAabb.Max.X, worldAabb.Min.Y, worldAabb.Min.Z));
                IncludePoint(new Vector3(worldAabb.Max.X, worldAabb.Max.Y, worldAabb.Min.Z));
                IncludePoint(new Vector3(worldAabb.Max.X, worldAabb.Min.Y, worldAabb.Max.Z));
                IncludePoint(new Vector3(worldAabb.Min.X, worldAabb.Max.Y, worldAabb.Max.Z));
            }

            if (minR > maxR)
                return _ctx.CurrentCamPos;

            Vector3 focus = right * ((minR + maxR) * 0.5f) + shadowUp * ((minU + maxU) * 0.5f)
                + lightDir * Vector3.Dot(_ctx.CurrentCamPos, lightDir);
            return SnapDirectionalShadowFocus(focus, lightDir, up, orthoSize, shadowRes);
        }

        private void DestroyVsmResources()
        {
            _vsmMarkPipeline?.Dispose();
            _vsmMarkPipeline = null;
            if (_vsmMarkDepthSet != null) { DescriptorPoolDX12.ReleaseSet(_vsmMarkDepthSet); _vsmMarkDepthSet = null; }
            if (_vsmMarkDataSet != null) { DescriptorPoolDX12.ReleaseSet(_vsmMarkDataSet); _vsmMarkDataSet = null; }
            _vsmMarkDepthLayout?.Dispose();
            _vsmMarkDepthLayout = null;
            _vsmMarkDataLayout?.Dispose();
            _vsmMarkDataLayout = null;
            _vsm?.Dispose();
            _vsm = null;
            _vsmPipelinesInitialized = false;
        }
    }
}
