using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Virtual3D.Draw;
using Virtual3D.ECS;
using Virtual3D.Graphics;
using Virtual3D.World;

namespace Virtual3D.Graphics.DX12
{
    /// <summary>Bindless vis-buffer + resolve for <see cref="RasterManagerDX12"/>.</summary>
    public unsafe sealed partial class RasterManagerDX12
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct VisPush
        {
            public Matrix4 ViewProj;
            public Matrix4 View;
            public Matrix4 PrevViewProj;
        }

        /// <summary>Per-draw push for traditional-VB vis mesh path (matches gbuffer MVP convention).</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct VisMeshPush
        {
            public Matrix4 MVP;
            public uint InstanceId;
            public uint Pad0, Pad1, Pad2;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ResolvePush
        {
            public Vector2 ScreenSize;
            public Vector2 Jitter;
            public Matrix4 View;
            public Matrix4 InverseProjection;
            public Matrix4 PrevViewProj;
            public uint EnableTileSkip;
            public uint Pad0, Pad1, Pad2;
        }

        private PipelineState? _visPipeline;
        private PipelineState? _visWireframePipeline;
        private PipelineState? _resolvePipeline;
        private DescriptorSetLayout? _visLayout;
        private DescriptorSetLayout? _resolveSet0Layout;
        private DescriptorSetLayout? _resolveVisLayout;
        private DescriptorSet? _visSet;
        private DescriptorSet? _resolveSet0;
        private DescriptorSet? _resolveVisSet;

        private GPUBuffer? _instanceDataBuffer;
        private GPUBuffer? _materialDataBuffer;
        private GPUBuffer? _meshDataBuffer;
        private GPUBuffer? _globalIndexBuffer;
        private GPUBuffer? _culledInstanceBuffer;

        private readonly List<InstanceData> _instanceScratch = new();
        private readonly List<RTMaterialData> _materialScratch = new();
        private readonly List<MeshData> _meshScratch = new();
        private readonly List<CulledInstanceData> _culledScratch = new();
        private readonly List<uint> _indexScratch = new();
        private readonly Dictionary<int, uint> _meshIdToIndex = new();
        private readonly Dictionary<int, uint> _meshVertexHeapIndex = new();
        private readonly List<GPUBuffer> _ownedVertexBuffers = new();
        private readonly List<GPUBuffer> _ownedIndexBuffers = new();
        private bool _bindlessReady;

        private void InitBindlessVisPipelines()
        {
            if (_bindlessReady)
                return;
            if (_pool == null)
                throw new InvalidOperationException("Bindless vis init requires a live descriptor pool.");
            try
            {
                byte[] visVs = DX12ShaderCompiler.LoadOrCompile("vis_mesh.vert.hlsl", DX12ShaderCompiler.ShaderKind.Vertex);
                byte[] visPs = DX12ShaderCompiler.LoadOrCompile("vis_mesh.frag.hlsl", DX12ShaderCompiler.ShaderKind.Fragment);
                byte[] resolvePs = DX12ShaderCompiler.LoadOrCompile("vis_resolve_simple.frag.hlsl", DX12ShaderCompiler.ShaderKind.Fragment, bindless: true);
                byte[] fullscreenVs = DX12ShaderCompiler.LoadOrCompile("fullscreen.vert.hlsl", DX12ShaderCompiler.ShaderKind.Vertex);

                _visLayout = _api.CreateDescriptorSetLayout(new[]
                {
                    // Kept for resolve parity / future bindless vis; mesh vis path does not bind this set.
                    new DescriptorBinding { Binding = 3, Type = DescriptorType.StorageBuffer, Count = 1, Stages = ShaderStage.Vertex | ShaderStage.Fragment, Writable = false },
                    new DescriptorBinding { Binding = 4, Type = DescriptorType.StorageBuffer, Count = 1, Stages = ShaderStage.Fragment, Writable = false },
                });
                _resolveSet0Layout = _api.CreateDescriptorSetLayout(new[]
                {
                    new DescriptorBinding { Binding = 1, Type = DescriptorType.StorageBuffer, Count = 1, Stages = ShaderStage.Fragment, Writable = false },
                    new DescriptorBinding { Binding = 2, Type = DescriptorType.StorageBuffer, Count = 1, Stages = ShaderStage.Fragment, Writable = false },
                    new DescriptorBinding { Binding = 3, Type = DescriptorType.StorageBuffer, Count = 1, Stages = ShaderStage.Fragment, Writable = false },
                    new DescriptorBinding { Binding = 4, Type = DescriptorType.StorageBuffer, Count = 1, Stages = ShaderStage.Fragment, Writable = false },
                });
                _resolveVisLayout = _api.CreateDescriptorSetLayout(new[]
                {
                    new DescriptorBinding { Binding = 0, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Fragment },
                });

                // Always allocate from the current pool (hot-reload disposes the old pool).
                _visSet = _pool.Allocate(_visLayout);
                _resolveSet0 = _pool.Allocate(_resolveSet0Layout);
                _resolveVisSet = _pool.Allocate(_resolveVisLayout);

                // Same vertex layout as classic GBuffer (known-good transforms on DX12).
                var meshLayout = new VertexLayout
                {
                    Bindings = new[] { new VertexBindingDesc { Binding = 0, Stride = (uint)Vertex.SizeInBytes } },
                    Attributes = new[]
                    {
                        new VertexAttributeDesc { Location = 0, Binding = 0, Format = GPUFormat.R32G32B32Sfloat, Offset = 0, SemanticName = "POSITION", SemanticIndex = 0 },
                        new VertexAttributeDesc { Location = 1, Binding = 0, Format = GPUFormat.R32Uint, Offset = 12, SemanticName = "NORMAL", SemanticIndex = 0 },
                        new VertexAttributeDesc { Location = 2, Binding = 0, Format = GPUFormat.R32G32Sfloat, Offset = 16, SemanticName = "TEXCOORD", SemanticIndex = 0 },
                        new VertexAttributeDesc { Location = 3, Binding = 0, Format = GPUFormat.R32Uint, Offset = 24, SemanticName = "TANGENT", SemanticIndex = 0 },
                        new VertexAttributeDesc { Location = 4, Binding = 0, Format = GPUFormat.R32Uint, Offset = 28, SemanticName = "COLOR", SemanticIndex = 0 },
                        new VertexAttributeDesc { Location = 5, Binding = 0, Format = GPUFormat.R32G32B32A32Sint, Offset = 32, SemanticName = "BLENDINDICES", SemanticIndex = 0 },
                        new VertexAttributeDesc { Location = 6, Binding = 0, Format = GPUFormat.R32G32B32A32Sfloat, Offset = 48, SemanticName = "BLENDWEIGHT", SemanticIndex = 0 },
                    }
                };

                _visPipeline = _api.CreateGraphicsPipeline(new GraphicsPipelineDesc
                {
                    VS = _api.CreateShaderModule(visVs),
                    FS = _api.CreateShaderModule(visPs),
                    SetLayouts = Array.Empty<DescriptorSetLayout>(),
                    BindlessHeapIndexing = false,
                    ColorFormats = new[] { GPUFormat.R32G32Uint },
                    DepthFormat = GPUFormat.D32Sfloat,
                    HasDepth = true,
                    DepthTest = true,
                    DepthWrite = true,
                    DepthCompare = CompareOp.Less,
                    Cull = CullMode.Back,
                    Topology = PrimitiveTopology.TriangleList,
                    Blend = BlendState.Opaque,
                    VertexLayout = meshLayout,
                    PushConstants = new[]
                    {
                        new PushConstantRangeDesc { Stages = ShaderStage.Vertex | ShaderStage.Fragment, Offset = 0, Size = (uint)sizeof(VisMeshPush) }
                    }
                });

                _visWireframePipeline = _api.CreateGraphicsPipeline(new GraphicsPipelineDesc
                {
                    VS = _api.CreateShaderModule(visVs),
                    FS = _api.CreateShaderModule(visPs),
                    SetLayouts = Array.Empty<DescriptorSetLayout>(),
                    BindlessHeapIndexing = false,
                    ColorFormats = new[] { GPUFormat.R32G32Uint },
                    DepthFormat = GPUFormat.D32Sfloat,
                    HasDepth = true,
                    DepthTest = true,
                    DepthWrite = true,
                    DepthCompare = CompareOp.Less,
                    Cull = CullMode.None,
                    Topology = PrimitiveTopology.TriangleList,
                    PolygonMode = PolygonMode.Line,
                    Blend = BlendState.Opaque,
                    VertexLayout = meshLayout,
                    PushConstants = new[]
                    {
                        new PushConstantRangeDesc { Stages = ShaderStage.Vertex | ShaderStage.Fragment, Offset = 0, Size = (uint)sizeof(VisMeshPush) }
                    }
                });

                _resolvePipeline = _api.CreateGraphicsPipeline(new GraphicsPipelineDesc
                {
                    VS = _api.CreateShaderModule(fullscreenVs),
                    FS = _api.CreateShaderModule(resolvePs),
                    SetLayouts = new[] { _resolveSet0Layout, _resolveVisLayout },
                    BindlessHeapIndexing = true,
                    BindlessWrapAnisoSamplers = true,
                    ColorFormats = new[]
                    {
                        GPUFormat.R16G16B16A16Sfloat,
                        GPUFormat.R16G16B16A16Sfloat,
                        GPUFormat.R16G16B16A16Sfloat,
                        GPUFormat.R32Sfloat
                    },
                    DepthTest = false,
                    DepthWrite = false,
                    Cull = CullMode.None,
                    Topology = PrimitiveTopology.TriangleList,
                    Blend = BlendState.Opaque,
                    PushConstants = new[]
                    {
                        new PushConstantRangeDesc { Stages = ShaderStage.Fragment, Offset = 0, Size = (uint)sizeof(ResolvePush) }
                    }
                });

                _bindlessReady = _visPipeline != null && _resolvePipeline != null;
                if (!_bindlessReady)
                    throw new InvalidOperationException("Vis or resolve pipeline failed to create.");
                Console.WriteLine($"[RasterManagerDX12] Vis mesh+resolve ready={_bindlessReady} (traditional VB vis, bindless resolve)");
            }
            catch (Exception ex)
            {
                _bindlessReady = false;
                throw new InvalidOperationException(
                    $"[RasterManagerDX12] Bindless vis+resolve init failed: {ex.Message}", ex);
            }
        }

        private uint RegisterMeshBindless(Mesh mesh)
        {
            if (_meshIdToIndex.TryGetValue(mesh.MeshId, out uint existing))
                return existing;

            ulong vbytes = (ulong)(mesh.VertexCount * Vertex.SizeInBytes);
            ulong ibytes = (ulong)(mesh.IndexCount * sizeof(uint));
            var vbo = (GPUBufferDX12)_api.CreateBuffer(vbytes, GPUBufferUsage.Vertex, GPUMemoryUsage.HostVisible);
            var ibo = _api.CreateBuffer(ibytes, GPUBufferUsage.Index, GPUMemoryUsage.HostVisible);
            fixed (Vertex* vp = mesh.Vertices)
                vbo.Write(0, vp, vbytes);
            fixed (uint* ip = mesh.Indices)
                ibo.Write(0, ip, ibytes);

            uint heapIndex = vbo.EnsureStructuredSrv((uint)Vertex.SizeInBytes);
            uint meshIdx = (uint)_meshScratch.Count;
            uint indexOffset = (uint)_indexScratch.Count;
            for (int i = 0; i < mesh.IndexCount; i++)
                _indexScratch.Add(mesh.Indices[i]);

            _meshScratch.Add(new MeshData { VertexOffset = 0, IndexOffset = indexOffset });
            _meshIdToIndex[mesh.MeshId] = meshIdx;
            _meshVertexHeapIndex[mesh.MeshId] = heapIndex;
            _ownedVertexBuffers.Add(vbo);
            _ownedIndexBuffers.Add(ibo);
            return meshIdx;
        }

        private RTMaterialData PackMaterial(Material? material)
        {
            var data = new RTMaterialData
            {
                AlbedoColor = new Vector4(0.7f, 0.7f, 0.72f, 1f),
                EmissiveColor = Vector3.Zero,
                Metallic = 0.05f,
                Roughness = 0.45f,
                AO = 1f,
                HeightScale = 0f,
                AlbedoMapIdx = -1,
                NormalMapIdx = -1,
                MetallicMapIdx = -1,
                RoughnessMapIdx = -1,
                AOMapIdx = -1,
                Flags = 0,
                EmissiveMapIdx = -1,
                HeightMapIdx = -1,
                LightmapMapIdx = -1
            };
            if (material is MaterialPBR pbr)
            {
                // Do NOT call ApplyMissingPBRMaps here. Vulkan deferred packing only uses
                // maps already on the MaterialPBR. DX-only discovery bound ModernMetal*_roughness
                // (~mean 0.33) while VK graph materials often keep scalar Roughness=0.5 → softer IBL.
                data.AlbedoColor = pbr.AlbedoColor;
                data.Metallic = pbr.Metallic;
                data.Roughness = pbr.Roughness;
                data.AO = pbr.AO;
                data.EmissiveColor = pbr.EmissiveColor;
                data.AlbedoMapIdx = GetOrImportTexture(pbr.AlbedoMap);
                data.NormalMapIdx = GetOrImportTexture(pbr.NormalMap);
                data.MetallicMapIdx = GetOrImportTexture(pbr.MetallicMap);
                data.RoughnessMapIdx = GetOrImportTexture(pbr.RoughnessMap);
                data.AOMapIdx = GetOrImportTexture(pbr.AOMap);
                data.EmissiveMapIdx = GetOrImportTexture(pbr.EmissiveMap);

                int matFlags = 0;
                if (pbr.RoughnessMap?.Path?.IndexOf("gloss", StringComparison.OrdinalIgnoreCase) >= 0)
                    matFlags |= MaterialFlags.InvertRoughness;
                // Match VulkanRasterManager deferred packing: only invent a gloss map when the
                // material has no RoughnessMap at all. Falling back after a failed import used
                // to invert a white gloss map → roughness≈0 → mirror-sharp hex metals.
                else if (pbr.RoughnessMap == null && pbr.AlbedoMap?.Path != null)
                {
                    int glossIdx = -1;
                    TryBindGlossMap(pbr.AlbedoMap.Path, ref glossIdx, ref matFlags);
                    if (glossIdx >= 0)
                        data.RoughnessMapIdx = glossIdx;
                }
                data.Flags = matFlags;

                string roughPath = pbr.RoughnessMap?.Path ?? "";
                bool isFloor = roughPath.IndexOf("Hexagon", StringComparison.OrdinalIgnoreCase) >= 0
                    || roughPath.IndexOf("ModernMetal", StringComparison.OrdinalIgnoreCase) >= 0
                    || (pbr.AlbedoMap?.Path?.IndexOf("Hexagon", StringComparison.OrdinalIgnoreCase) >= 0);
                if (isFloor && !_loggedFloorMaps)
                {
                    _loggedFloorMaps = true;
                    Console.WriteLine(
                        $"[RasterManagerDX12] FLOOR PBR (bindless): metalIdx={data.MetallicMapIdx} roughIdx={data.RoughnessMapIdx} " +
                        $"metalF={data.Metallic:F2} roughF={data.Roughness:F2} invert={(matFlags & MaterialFlags.InvertRoughness) != 0} " +
                        $"(note: roughIdx>=0 means MAP replaces roughF; roughF is scalar fallback only) " +
                        $"metal='{System.IO.Path.GetFileName(pbr.MetallicMap?.Path)}' " +
                        $"rough='{System.IO.Path.GetFileName(pbr.RoughnessMap?.Path)}'");
                }
            }
            else if (material is UserMaterial userMat)
            {
                // Match VulkanRasterManager.BuildUserMaterialProps: albedo map + scalar metal/rough only
                // for UserMaterial/graph (RoughnessMapIdx stays -1). MaterialPBR uses authored maps.
                data.AlbedoColor = Vector4.One;
                data.Metallic = 0f;
                data.Roughness = 0.5f;
                data.AO = 1f;
                try
                {
                    var type = userMat.GetType();
                    var albedoProp = type.GetProperty("AlbedoColor") ?? type.GetProperty("uAlbedoColor");
                    if (albedoProp?.GetValue(userMat) is Vector4 ac)
                        data.AlbedoColor = ac;
                    var metallicProp = type.GetProperty("Metallic") ?? type.GetProperty("uMetallic");
                    if (metallicProp?.GetValue(userMat) != null)
                        data.Metallic = Convert.ToSingle(metallicProp.GetValue(userMat));
                    var roughnessProp = type.GetProperty("Roughness") ?? type.GetProperty("uRoughness");
                    if (roughnessProp?.GetValue(userMat) != null)
                        data.Roughness = Convert.ToSingle(roughnessProp.GetValue(userMat));
                    var aoProp = type.GetProperty("AO") ?? type.GetProperty("uAO");
                    if (aoProp?.GetValue(userMat) != null)
                        data.AO = Convert.ToSingle(aoProp.GetValue(userMat));
                }
                catch { /* reflection best-effort */ }

                Tex2D? albedoTex = null;
                if (userMat.Textures.TryGetValue("AlbedoMap", out var t) || userMat.Textures.TryGetValue("uAlbedoMap", out t))
                    albedoTex = t;
                else
                {
                    foreach (var kvp in userMat.Textures)
                    {
                        if (kvp.Value != null && (kvp.Key.Contains("Albedo", StringComparison.OrdinalIgnoreCase)
                            || kvp.Key.Contains("Diffuse", StringComparison.OrdinalIgnoreCase)))
                        {
                            albedoTex = kvp.Value;
                            break;
                        }
                    }
                }
                data.AlbedoMapIdx = GetOrImportTexture(albedoTex);
                data.NormalMapIdx = -1;
                data.MetallicMapIdx = -1;
                data.RoughnessMapIdx = -1;
                data.Flags = 0;
            }
            else if (material is MaterialSimple simple)
            {
                data.AlbedoColor = new Vector4(simple.Color.Xyz, 1f);
                data.AlbedoMapIdx = GetOrImportTexture(simple.DiffuseTexture);
                data.NormalMapIdx = GetOrImportTexture(simple.NormalMap);
            }
            GameRenderer.ApplyViewportShading(ref data);
            return data;
        }

        private bool TryRecordBindlessVisAndResolve(CommandBuffer cmd, ECSRegistry registry, in Matrix4 view, in Matrix4 vulkanProj)
        {
            if (!_bindlessReady || _visPipeline == null || _resolvePipeline == null)
                return false;

            _instanceScratch.Clear();
            _materialScratch.Clear();
            _culledScratch.Clear();
            // Keep mesh/index tables persistent across frames; only grow.

            // Group by mesh kept for resolve mesh tables; draws are traditional per-entity.
            for (int i = 0; i < registry.EntityCount; i++)
            {
                if (!registry.EntityActive[i] || (registry.ComponentMask[i] & ECSRegistry.MaskRenderable) == 0) continue;
                ref var rend = ref registry.Renderables[i];
                if (IsForwardRenderable(in rend)) continue;
                if (rend.Mesh == null || rend.Mesh.IndexCount == 0) continue;
                if ((registry.ComponentMask[i] & ECSRegistry.MaskTransform) == 0) continue;

                uint meshIdx = RegisterMeshBindless(rend.Mesh);
                uint matIdx = (uint)_materialScratch.Count;
                _materialScratch.Add(PackMaterial(rend.Material));

                var model = registry.Transforms[i].WorldMatrix;
                var prev = registry.Transforms[i].PrevMatrix;
                if (prev == Matrix4.Zero) prev = model;
                var normalMat = Matrix4.Transpose(Matrix4.Invert(model));
                uint heapIndex = _meshVertexHeapIndex[rend.Mesh.MeshId];

                uint instIdx = (uint)_instanceScratch.Count;
                _instanceScratch.Add(new InstanceData
                {
                    Model = model,
                    NormalMatrix = normalMat,
                    PrevModel = prev,
                    MeshIndex = meshIdx,
                    MaterialIndex = matIdx,
                    VertexAddress = heapIndex,
                    PrevVertexAddress = heapIndex,
                    Flags = VulkanRasterManager.PackInstanceFlags(in rend)
                });
                _culledScratch.Add(new CulledInstanceData
                {
                    ModelView = model,
                    InstanceID = instIdx,
                    Pad0 = heapIndex
                });
            }

            if (_instanceScratch.Count == 0)
            {
                // Empty hub / no meshes yet — not a failure; clear GBuffer so lighting/sky still run.
                if (!_loggedEmptyVis)
                {
                    _loggedEmptyVis = true;
                    int active = 0, renderable = 0, withMesh = 0, withXform = 0;
                    for (int i = 0; i < registry.EntityCount; i++)
                    {
                        if (!registry.EntityActive[i]) continue;
                        active++;
                        if ((registry.ComponentMask[i] & ECSRegistry.MaskRenderable) == 0) continue;
                        renderable++;
                        ref var r = ref registry.Renderables[i];
                        if (r.Mesh == null || r.Mesh.IndexCount == 0) continue;
                        withMesh++;
                        if ((registry.ComponentMask[i] & ECSRegistry.MaskTransform) != 0)
                            withXform++;
                    }
                    Console.WriteLine(
                        $"[RasterManagerDX12] Vis+resolve: 0 instances (entities={registry.EntityCount}, active={active}, renderable={renderable}, mesh={withMesh}, xform={withXform}). Clearing GBuffer.");
                }
                ClearDeferredTargets(cmd);
                return true;
            }
            _loggedEmptyVis = false;

            UploadScratchBuffers();

            var gb = _ctx.Deferred;
            cmd.TransitionTexture(gb.Vis, ResourceState.Undefined, ResourceState.ColorAttachment);
            cmd.TransitionTexture(gb.Depth, ResourceState.Undefined, ResourceState.DepthAttachment);

            cmd.BeginRendering(new RenderPassDesc
            {
                Colors = new[]
                {
                    new RenderAttachment { View = gb.VisView, State = ResourceState.ColorAttachment, Load = LoadOp.Clear, Store = StoreOp.Store, Clear = ClearValue.Color(0, 0, 0, 0) }
                },
                Depth = new RenderAttachment { View = gb.DepthView, State = ResourceState.DepthAttachment, Load = LoadOp.Clear, Store = StoreOp.Store, Clear = ClearValue.DepthStencil(1f) },
                Width = gb.Width,
                Height = gb.Height,
                LayerCount = 1
            });
            cmd.SetViewport(Viewport.FromSize(gb.Width, gb.Height));
            cmd.SetScissor(ScissorRect.FromSize((int)gb.Width, (int)gb.Height));
            var visPipe = GameRenderer.ViewportRenderMode == ViewportRenderMode.Wireframe && _visWireframePipeline != null
                ? _visWireframePipeline
                : _visPipeline;
            cmd.BindPipeline(visPipe);

            // Traditional VB + MVP (same as RecordGBuffer) — bindless vertex-pull was collapsing the scene.
            Matrix4 viewProj = view * vulkanProj;
            int scratch = 0;
            for (int i = 0; i < registry.EntityCount; i++)
            {
                if (!registry.EntityActive[i] || (registry.ComponentMask[i] & ECSRegistry.MaskRenderable) == 0) continue;
                ref var rend = ref registry.Renderables[i];
                if (IsForwardRenderable(in rend)) continue;
                if (rend.Mesh == null || rend.Mesh.IndexCount == 0) continue;
                if ((registry.ComponentMask[i] & ECSRegistry.MaskTransform) == 0) continue;

                uint instIdx = (uint)scratch++;
                var gpu = GetOrCreateMeshGpu(rend.Mesh);
                var model = registry.Transforms[i].WorldMatrix;
                var mvp = model * view * vulkanProj;
                var push = new VisMeshPush { MVP = mvp, InstanceId = instIdx };
                cmd.PushConstants(visPipe, ShaderStage.Vertex | ShaderStage.Fragment, 0, (uint)sizeof(VisMeshPush), &push);
                cmd.BindVertexBuffer(gpu.Vbo);
                cmd.BindIndexBuffer(gpu.Ibo, 0, IndexType.UInt32);
                cmd.DrawIndexed((uint)gpu.IndexCount);
                LastActiveTriangleCount += gpu.IndexCount / 3;
            }
            cmd.EndRendering();

            var visPush = new VisPush
            {
                ViewProj = viewProj,
                View = view,
                PrevViewProj = _ctx.PrevViewProj == Matrix4.Zero ? viewProj : _ctx.PrevViewProj
            };

            cmd.TransitionTexture(gb.Vis, ResourceState.ColorAttachment, ResourceState.ShaderRead);
            cmd.TransitionTexture(gb.Depth, ResourceState.DepthAttachment, ResourceState.ShaderRead);
            cmd.TransitionTexture(gb.Albedo, ResourceState.Undefined, ResourceState.ColorAttachment);
            cmd.TransitionTexture(gb.Normal, ResourceState.Undefined, ResourceState.ColorAttachment);
            cmd.TransitionTexture(gb.Velocity, ResourceState.Undefined, ResourceState.ColorAttachment);
            cmd.TransitionTexture(gb.LinearDepth, ResourceState.Undefined, ResourceState.ColorAttachment);

            // Vis as typed uint SRV — use SampledView/DefaultView; R32G32Uint Sampled
            _api.UpdateDescriptorSet(_resolveSet0!, new[]
            {
                new DescriptorWrite { Binding = 1, Type = DescriptorType.StorageBuffer, Buffer = _globalIndexBuffer, BufferRange = _globalIndexBuffer!.SizeBytes, StructureStride = 4, Writable = false },
                new DescriptorWrite { Binding = 2, Type = DescriptorType.StorageBuffer, Buffer = _meshDataBuffer, BufferRange = _meshDataBuffer!.SizeBytes, StructureStride = (uint)sizeof(MeshData), Writable = false },
                new DescriptorWrite { Binding = 3, Type = DescriptorType.StorageBuffer, Buffer = _instanceDataBuffer, BufferRange = _instanceDataBuffer!.SizeBytes, StructureStride = (uint)sizeof(InstanceData), Writable = false },
                new DescriptorWrite { Binding = 4, Type = DescriptorType.StorageBuffer, Buffer = _materialDataBuffer, BufferRange = _materialDataBuffer!.SizeBytes, StructureStride = (uint)sizeof(RTMaterialData), Writable = false },
            });
            _api.UpdateDescriptorSet(_resolveVisSet!, new[]
            {
                new DescriptorWrite { Binding = 0, Type = DescriptorType.CombinedImageSampler, ImageView = gb.Vis.SampledView, Sampler = _ctx.NearestSampler, ImageState = ResourceState.ShaderRead },
            });

            cmd.BeginRendering(new RenderPassDesc
            {
                Colors = new[]
                {
                    new RenderAttachment { View = gb.AlbedoView, State = ResourceState.ColorAttachment, Load = LoadOp.Clear, Store = StoreOp.Store, Clear = ClearValue.Color(0, 0, 0, 1) },
                    new RenderAttachment { View = gb.NormalView, State = ResourceState.ColorAttachment, Load = LoadOp.Clear, Store = StoreOp.Store, Clear = ClearValue.Color(0.5f, 0.5f, 1f, 0) },
                    new RenderAttachment { View = gb.VelocityView, State = ResourceState.ColorAttachment, Load = LoadOp.Clear, Store = StoreOp.Store, Clear = ClearValue.Color(0, 0, 0, 1) },
                    // Match Vulkan resolve: sky clear = 10000 so volumetrics are not clipped by garbage depth.
                    new RenderAttachment { View = gb.LinearDepthView, State = ResourceState.ColorAttachment, Load = LoadOp.Clear, Store = StoreOp.Store, Clear = ClearValue.Color(10000f, 0, 0, 0) },
                },
                Width = gb.Width,
                Height = gb.Height,
                LayerCount = 1
            });
            cmd.SetViewport(Viewport.FromSize(gb.Width, gb.Height));
            cmd.SetScissor(ScissorRect.FromSize((int)gb.Width, (int)gb.Height));
            cmd.BindPipeline(_resolvePipeline);
            cmd.BindDescriptorSet(PipelineBindPoint.Graphics, _resolvePipeline, 0, _resolveSet0!);
            cmd.BindDescriptorSet(PipelineBindPoint.Graphics, _resolvePipeline, 1, _resolveVisSet!);
            var resolvePush = new ResolvePush
            {
                ScreenSize = new Vector2(gb.Width, gb.Height),
                Jitter = Vector2.Zero,
                View = view,
                InverseProjection = Matrix4.Invert(vulkanProj),
                PrevViewProj = visPush.PrevViewProj,
                EnableTileSkip = GameRenderer.ViewportRenderMode == ViewportRenderMode.Wireframe
                    ? GameRenderer.ViewportWireframeResolveBit
                    : 0u
            };
            cmd.PushConstants(_resolvePipeline, ShaderStage.Fragment, 0, (uint)sizeof(ResolvePush), &resolvePush);
            cmd.Draw(3);
            cmd.EndRendering();

            cmd.TransitionTexture(gb.Albedo, ResourceState.ColorAttachment, ResourceState.ShaderRead);
            cmd.TransitionTexture(gb.Normal, ResourceState.ColorAttachment, ResourceState.ShaderRead);
            cmd.TransitionTexture(gb.Velocity, ResourceState.ColorAttachment, ResourceState.ShaderRead);
            cmd.TransitionTexture(gb.LinearDepth, ResourceState.ColorAttachment, ResourceState.ShaderRead);
            _ctx.PrevViewProj = visPush.ViewProj;
            if (!_loggedBindlessFrame)
            {
                _loggedBindlessFrame = true;
                Console.WriteLine($"[RasterManagerDX12] Vis+resolve active (instances={_instanceScratch.Count}, materials={_materialScratch.Count}).");
            }
            return true;
        }

        private bool _loggedBindlessFrame;
        private bool _loggedEmptyVis;

        /// <summary>Clear Vis + GBuffer + depth with no draws (empty scene / no instances).</summary>
        private void ClearDeferredTargets(CommandBuffer cmd)
        {
            var gb = _ctx.Deferred;
            cmd.TransitionTexture(gb.Vis, ResourceState.Undefined, ResourceState.ColorAttachment);
            cmd.TransitionTexture(gb.Albedo, ResourceState.Undefined, ResourceState.ColorAttachment);
            cmd.TransitionTexture(gb.Normal, ResourceState.Undefined, ResourceState.ColorAttachment);
            cmd.TransitionTexture(gb.Velocity, ResourceState.Undefined, ResourceState.ColorAttachment);
            cmd.TransitionTexture(gb.LinearDepth, ResourceState.Undefined, ResourceState.ColorAttachment);
            cmd.TransitionTexture(gb.Depth, ResourceState.Undefined, ResourceState.DepthAttachment);
            cmd.BeginRendering(new RenderPassDesc
            {
                Colors = new[]
                {
                    new RenderAttachment { View = gb.VisView, State = ResourceState.ColorAttachment, Load = LoadOp.Clear, Store = StoreOp.Store, Clear = ClearValue.Color(0, 0, 0, 0) },
                    new RenderAttachment { View = gb.AlbedoView, State = ResourceState.ColorAttachment, Load = LoadOp.Clear, Store = StoreOp.Store, Clear = ClearValue.Color(0, 0, 0, 1) },
                    new RenderAttachment { View = gb.NormalView, State = ResourceState.ColorAttachment, Load = LoadOp.Clear, Store = StoreOp.Store, Clear = ClearValue.Color(0.5f, 0.5f, 1f, 0) },
                    new RenderAttachment { View = gb.VelocityView, State = ResourceState.ColorAttachment, Load = LoadOp.Clear, Store = StoreOp.Store, Clear = ClearValue.Color(0, 0, 0, 1) },
                    new RenderAttachment { View = gb.LinearDepthView, State = ResourceState.ColorAttachment, Load = LoadOp.Clear, Store = StoreOp.Store, Clear = ClearValue.Color(10000f, 0, 0, 0) },
                },
                Depth = new RenderAttachment { View = gb.DepthView, State = ResourceState.DepthAttachment, Load = LoadOp.Clear, Store = StoreOp.Store, Clear = ClearValue.DepthStencil(1f) },
                Width = gb.Width,
                Height = gb.Height,
                LayerCount = 1
            });
            cmd.EndRendering();
            cmd.TransitionTexture(gb.Vis, ResourceState.ColorAttachment, ResourceState.ShaderRead);
            cmd.TransitionTexture(gb.Albedo, ResourceState.ColorAttachment, ResourceState.ShaderRead);
            cmd.TransitionTexture(gb.Normal, ResourceState.ColorAttachment, ResourceState.ShaderRead);
            cmd.TransitionTexture(gb.Velocity, ResourceState.ColorAttachment, ResourceState.ShaderRead);
            cmd.TransitionTexture(gb.LinearDepth, ResourceState.ColorAttachment, ResourceState.ShaderRead);
            cmd.TransitionTexture(gb.Depth, ResourceState.DepthAttachment, ResourceState.ShaderRead);
        }

        private static int FindEntityWithMesh(ECSRegistry registry, int meshId)
        {
            for (int i = 0; i < registry.EntityCount; i++)
            {
                if ((registry.ComponentMask[i] & ECSRegistry.MaskRenderable) != 0
                    && registry.Renderables[i].Mesh != null
                    && registry.Renderables[i].Mesh!.MeshId == meshId)
                    return i;
            }
            return 0;
        }

        private void UploadScratchBuffers()
        {
            EnsureBuffer(ref _instanceDataBuffer, (ulong)(Math.Max(1, _instanceScratch.Count) * sizeof(InstanceData)), GPUBufferUsage.Vertex);
            EnsureBuffer(ref _materialDataBuffer, (ulong)(Math.Max(1, _materialScratch.Count) * sizeof(RTMaterialData)), GPUBufferUsage.Vertex);
            EnsureBuffer(ref _meshDataBuffer, (ulong)(Math.Max(1, _meshScratch.Count) * sizeof(MeshData)), GPUBufferUsage.Vertex);
            EnsureBuffer(ref _globalIndexBuffer, (ulong)(Math.Max(1, _indexScratch.Count) * sizeof(uint)), GPUBufferUsage.Index);

            var instances = _instanceScratch.ToArray();
            var materials = _materialScratch.ToArray();
            var meshes = _meshScratch.ToArray();
            var indices = _indexScratch.ToArray();
            fixed (InstanceData* p = instances)
                _instanceDataBuffer!.Write(0, p, (ulong)(instances.Length * sizeof(InstanceData)));
            fixed (RTMaterialData* p = materials)
                _materialDataBuffer!.Write(0, p, (ulong)(materials.Length * sizeof(RTMaterialData)));
            fixed (MeshData* p = meshes)
                _meshDataBuffer!.Write(0, p, (ulong)(meshes.Length * sizeof(MeshData)));
            fixed (uint* p = indices)
                _globalIndexBuffer!.Write(0, p, (ulong)(indices.Length * sizeof(uint)));
        }

        private void EnsureBuffer(ref GPUBuffer? buffer, ulong bytes, GPUBufferUsage usage)
        {
            if (buffer != null && buffer.SizeBytes >= bytes)
                return;
            buffer?.Dispose();
            buffer = _api.CreateBuffer(bytes, usage, GPUMemoryUsage.HostVisible);
        }

        /// <param name="disposeMeshCaches">
        /// True on full RasterManager dispose. False on pipeline hot-reload so mesh GPU tables stay warm.
        /// </param>
        private void DisposeBindlessVis(bool disposeMeshCaches = true)
        {
            _visPipeline?.Dispose(); _visPipeline = null;
            _visWireframePipeline?.Dispose(); _visWireframePipeline = null;
            _resolvePipeline?.Dispose(); _resolvePipeline = null;
            _visLayout?.Dispose(); _visLayout = null;
            _resolveSet0Layout?.Dispose(); _resolveSet0Layout = null;
            _resolveVisLayout?.Dispose(); _resolveVisLayout = null;
            // Sets are owned by the descriptor pool; drop refs so Init reallocates after pool rebuild.
            _visSet = null;
            _resolveSet0 = null;
            _resolveVisSet = null;
            _bindlessReady = false;
            _loggedBindlessFrame = false;

            if (!disposeMeshCaches)
                return;

            _instanceDataBuffer?.Dispose(); _instanceDataBuffer = null;
            _materialDataBuffer?.Dispose(); _materialDataBuffer = null;
            _meshDataBuffer?.Dispose(); _meshDataBuffer = null;
            _globalIndexBuffer?.Dispose(); _globalIndexBuffer = null;
            _culledInstanceBuffer?.Dispose(); _culledInstanceBuffer = null;
            foreach (var b in _ownedVertexBuffers) b.Dispose();
            foreach (var b in _ownedIndexBuffers) b.Dispose();
            _ownedVertexBuffers.Clear();
            _ownedIndexBuffers.Clear();
            _meshScratch.Clear();
            _indexScratch.Clear();
            _meshIdToIndex.Clear();
            _meshVertexHeapIndex.Clear();
        }
    }
}
