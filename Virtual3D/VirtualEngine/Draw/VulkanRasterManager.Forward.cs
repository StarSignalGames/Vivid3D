using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Virtual3D.ECS;
using Virtual3D.Core;
using Virtual3D.Graphics.Vulkan;

namespace Virtual3D.Draw
{
    public unsafe partial class VulkanRasterManager
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct ForwardGpuData
        {
            public Matrix4 Model;
            public Matrix4 View;
            public Matrix4 Projection;
            public Vector4 CameraNear;
            public Vector4 FarTimeReceive;
            public Vector4 Parameter0;
            public Vector4 Parameter1;
            public Vector4 Parameter2;
            public Vector4 Parameter3;
            public Matrix4 PrevView;
        }

        private readonly record struct ForwardPipelineKey(
            string ShaderStem,
            ForwardDepthMode DepthMode,
            ForwardBlendMode BlendMode,
            bool DoubleSided,
            int SampleCount);

        private readonly Dictionary<ForwardPipelineKey, Virtual3D.Graphics.PipelineState> _forwardPipelines = new();
        private readonly List<int> _forwardEntities = new(64);
        private readonly List<ForwardGpuData> _forwardGpuData = new(64);
        private DescriptorSetLayout _forwardDescriptorSetLayout;
        private readonly DescriptorSet[] _forwardDescriptorSets = new DescriptorSet[2];
        private readonly Virtual3D.Graphics.GPUBuffer?[] _forwardDataBuffers = new Virtual3D.Graphics.GPUBuffer?[2];
        private bool _forwardResourcesInitialized;
        private static readonly long ForwardStartTimestamp = Stopwatch.GetTimestamp();

        private static bool IsForwardRenderable(in ERenderable renderable) =>
            !renderable.IsSkeletal
            && renderable.Mesh != null
            && renderable.Material is MaterialForward;

        private static bool IsTransparentUserMaterial(in ERenderable renderable) =>
            !renderable.IsSkeletal
            && renderable.Mesh != null
            && renderable.Material is UserMaterial um
            && um.UsesAlphaBlend
            && !um.UsesRefraction
            && !string.IsNullOrEmpty(um.VulkanForwardAlphaSpvPath);

        private static bool IsRefractionUserMaterial(in ERenderable renderable) =>
            !renderable.IsSkeletal
            && renderable.Mesh != null
            && renderable.Material is UserMaterial um
            && um.UsesRefraction
            && !string.IsNullOrEmpty(um.VulkanRefractionSpvPath);

        private static bool IsTransparentPbrMaterial(in ERenderable renderable) =>
            !renderable.IsSkeletal
            && renderable.Mesh != null
            && renderable.Material is MaterialPBR pbr
            && pbr.Transparent;

        /// <summary>
        /// Static PBR with a baked lightmap — drawn forward (baked irradiance × realtime shadows).
        /// Non-static / skeletal keep deferred realtime lighting even if a LM texture is left on the material.
        /// </summary>
        private static bool IsLightmappedPbrMaterial(in ERenderable renderable) =>
            renderable.IsStatic
            && !renderable.IsSkeletal
            && renderable.Mesh != null
            && renderable.Material is MaterialPBR pbr
            && !pbr.Transparent
            && (pbr.LightmapMap != null || (pbr.LightmapMaps != null && pbr.LightmapMaps.Length > 0));

        /// <summary>Excluded from opaque vis / G-buffer — drawn after deferred lighting.</summary>
        private static bool IsDeferredVisExcluded(in ERenderable renderable) =>
            IsForwardRenderable(renderable)
            || IsTransparentUserMaterial(renderable)
            || IsRefractionUserMaterial(renderable)
            || IsTransparentPbrMaterial(renderable)
            || IsLightmappedPbrMaterial(renderable);

        private void GatherForwardEntities(
            ECSRegistry registry,
            IReadOnlyList<int>? visibleEntities)
        {
            _forwardEntities.Clear();
            _lightmappedPbrEntities.Clear();

            // MaterialForward stays visibility-list gated (transparent sorting / cost).
            if (visibleEntities != null)
            {
                for (int i = 0; i < visibleEntities.Count; i++)
                {
                    int entity = visibleEntities[i];
                    if ((uint)entity >= (uint)registry.EntityCount
                        || !registry.EntityActive[entity]
                        || (registry.ComponentMask[entity] & ECSRegistry.MaskRenderable) == 0)
                        continue;

                    ref var renderable = ref registry.Renderables[entity];
                    if (!IsRasterVisibleKind(renderable.RenderKind))
                        continue;

                    if (IsForwardRenderable(renderable))
                        _forwardEntities.Add(entity);
                }
            }

            // Lightmapped statics are excluded from deferred vis/resolve pools; always scan
            // the full registry so hybrid LM×RT shadow receive cannot drop when the cull list
            // only contains deferred dynamics.
            for (int entity = 0; entity < registry.EntityCount; entity++)
            {
                if (!registry.EntityActive[entity]
                    || (registry.ComponentMask[entity] & ECSRegistry.MaskRenderable) == 0)
                    continue;

                ref var renderable = ref registry.Renderables[entity];
                if (!IsRasterVisibleKind(renderable.RenderKind))
                    continue;
                if (IsLightmappedPbrMaterial(renderable))
                    _lightmappedPbrEntities.Add(entity);
            }
        }

        private void EnsureForwardResources()
        {
            if (_forwardResourcesInitialized)
                return;

            var binding = new DescriptorSetLayoutBinding
            {
                Binding = 0,
                DescriptorType = DescriptorType.StorageBuffer,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit
            };
            var layoutInfo = new DescriptorSetLayoutCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount = 1,
                PBindings = &binding
            };
            if (_vk.CreateDescriptorSetLayout(_device, &layoutInfo, null, out _forwardDescriptorSetLayout) != Result.Success)
                throw new InvalidOperationException("Failed to create MaterialForward descriptor layout.");

            var layouts = stackalloc DescriptorSetLayout[2]
            {
                _forwardDescriptorSetLayout,
                _forwardDescriptorSetLayout
            };
            var allocInfo = new DescriptorSetAllocateInfo
            {
                SType = StructureType.DescriptorSetAllocateInfo,
                DescriptorPool = _descriptorPool,
                DescriptorSetCount = 2,
                PSetLayouts = layouts
            };
            fixed (DescriptorSet* sets = _forwardDescriptorSets)
            {
                if (_vk.AllocateDescriptorSets(_device, &allocInfo, sets) != Result.Success)
                    throw new InvalidOperationException("Failed to allocate MaterialForward descriptor sets.");
            }

            _forwardResourcesInitialized = true;
        }

        private Virtual3D.Graphics.PipelineState GetForwardPipeline(MaterialForward material, int sampleCount = 1)
        {
            var key = new ForwardPipelineKey(
                material.ShaderStem,
                material.DepthMode,
                material.BlendMode,
                material.DoubleSided,
                Math.Max(1, sampleCount));
            if (_forwardPipelines.TryGetValue(key, out var cached))
                return cached;

            byte[] vertCode = VulkanShaderCompiler.LoadOrCompileProjectShader(material.ShaderStem + ".vert");
            byte[] fragCode = VulkanShaderCompiler.LoadOrCompileProjectShader(material.ShaderStem + ".frag");
            bool depthTest = material.DepthMode != ForwardDepthMode.Disabled;
            bool depthWrite = material.DepthMode == ForwardDepthMode.TestAndWrite;
            var blend = material.BlendMode switch
            {
                ForwardBlendMode.Alpha => Virtual3D.Graphics.BlendState.Alpha,
                ForwardBlendMode.Additive => Virtual3D.Graphics.BlendState.Additive,
                _ => Virtual3D.Graphics.BlendState.Opaque
            };
            var vertexLayout = new Virtual3D.Graphics.VertexLayout
            {
                Bindings =
                [
                    new Virtual3D.Graphics.VertexBindingDesc
                    {
                        Binding = 0,
                        Stride = (uint)sizeof(RTVertex),
                        PerInstance = false
                    }
                ],
                Attributes =
                [
                    new Virtual3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 0, Format = Virtual3D.Graphics.GPUFormat.R32G32B32Sfloat, Offset = 0 },
                    new Virtual3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 1, Format = Virtual3D.Graphics.GPUFormat.A2B10G10R10UnormPack32, Offset = 12 },
                    new Virtual3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 2, Format = Virtual3D.Graphics.GPUFormat.R32G32Sfloat, Offset = 16 },
                    new Virtual3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 3, Format = Virtual3D.Graphics.GPUFormat.A2B10G10R10UnormPack32, Offset = 24 },
                    new Virtual3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 4, Format = Virtual3D.Graphics.GPUFormat.R8G8B8A8Unorm, Offset = 28 },
                    new Virtual3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 5, Format = Virtual3D.Graphics.GPUFormat.R32G32B32A32Sint, Offset = 32 },
                    new Virtual3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 6, Format = Virtual3D.Graphics.GPUFormat.R32G32B32A32Sfloat, Offset = 48 }
                ]
            };

            cached = CreateGraphicsPipeline(
                vertCode,
                fragCode,
                [_forwardDescriptorSetLayout, _globalDescriptorSetLayout, _shadowDescriptorSetLayout],
                1,
                depthTest,
                depthWrite,
                [new Virtual3D.Graphics.PushConstantRangeDesc
                {
                    Stages = Virtual3D.Graphics.ShaderStage.Vertex | Virtual3D.Graphics.ShaderStage.Fragment,
                    Offset = 0,
                    Size = sizeof(uint)
                }],
                writeAlpha: true,
                additiveBlend: false,
                vertexLayout: vertexLayout,
                cull: material.DoubleSided ? Virtual3D.Graphics.CullMode.None : Virtual3D.Graphics.CullMode.Back,
                colorBlends: [blend],
                depthCompare: Virtual3D.Graphics.CompareOp.LessOrEqual,
                hasDepthAttachment: true,
                sampleCount: Math.Max(1, sampleCount));
            _forwardPipelines.Add(key, cached);
            return cached;
        }

        private void UploadForwardData(ECSRegistry registry, Matrix4 view, Matrix4 vulkanProj)
        {
            _forwardGpuData.Clear();
            float time = (float)((Stopwatch.GetTimestamp() - ForwardStartTimestamp) / (double)Stopwatch.Frequency);
            Vector3 camera = view.Inverted().ExtractTranslation();
            for (int i = 0; i < _forwardEntities.Count; i++)
            {
                int entity = _forwardEntities[i];
                var material = (MaterialForward)registry.Renderables[entity].Material!;
                _forwardGpuData.Add(new ForwardGpuData
                {
                    Model = registry.Transforms[entity].WorldMatrix,
                    View = view,
                    Projection = vulkanProj,
                    CameraNear = new Vector4(camera, _currentNear),
                    FarTimeReceive = new Vector4(_currentFar, time, material.ReceiveShadows ? 1f : 0f, _currentLightCount),
                    Parameter0 = material.Parameter0,
                    Parameter1 = material.Parameter1,
                    Parameter2 = material.Parameter2,
                    Parameter3 = material.Parameter3,
                    PrevView = _rt.PrevView
                });
            }

            UpdateBuffer(ref _forwardDataBuffers[_frameIndex], _forwardGpuData, BufferUsageFlags.StorageBufferBit);
            var vkBuffer = (GPUBufferVK)_forwardDataBuffers[_frameIndex]!;
            var bufferInfo = new DescriptorBufferInfo
            {
                Buffer = vkBuffer.Inner.Buffer,
                Offset = 0,
                Range = Vk.WholeSize
            };
            var write = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _forwardDescriptorSets[_frameIndex],
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageBuffer,
                PBufferInfo = &bufferInfo
            };
            UpdateDeferredDescriptorSet(
                _forwardDescriptorSets[_frameIndex],
                new ReadOnlySpan<WriteDescriptorSet>(&write, 1));
        }

        private void RenderForwardPass(
            CommandBuffer cmd,
            ECSRegistry registry,
            Matrix4 view,
            Matrix4 vulkanProj)
        {
            if (_forwardEntities.Count == 0 && _lightmappedPbrEntities.Count == 0)
                return;

            if (_forwardEntities.Count > 0)
            {
                EnsureForwardResources();
                UploadForwardData(registry, view, vulkanProj);
            }

            if (ForwardMsaaReady)
            {
                RenderForwardPassMsaa(cmd, registry, view, vulkanProj);
                return;
            }

            TransitionTrackedLayout(
                cmd,
                _rt.MainDepthImage,
                Format.D32Sfloat,
                ref _mainDepthLayout,
                ImageLayout.DepthStencilAttachmentOptimal,
                ImageAspectFlags.DepthBit);

            // MaterialForward uses full caster maps (LM statics included). Lightmap receive
            // needs a separate dynamic-only rebuild — cannot switch mid-render-pass.
            if (_forwardEntities.Count > 0)
            {
                BeginForwardColorDepthPass(cmd);
                DrawMaterialForwardEntities(cmd, registry, sampleCount: 1);
                Hal(cmd).EndRendering();
            }

            if (_lightmappedPbrEntities.Count > 0)
            {
                RefreshShadowsForLightmapReceive(cmd);
                BeginForwardColorDepthPass(cmd);
                DrawLightmappedPbrMaterials(cmd, registry, view, vulkanProj, sampleCount: 1);
                Hal(cmd).EndRendering();
                RestoreShadowsAfterLightmapReceive(cmd);
            }

            TransitionTrackedLayout(
                cmd,
                _rt.MainDepthImage,
                Format.D32Sfloat,
                ref _mainDepthLayout,
                ImageLayout.ShaderReadOnlyOptimal,
                ImageAspectFlags.DepthBit);
        }

        private unsafe void BeginForwardColorDepthPass(CommandBuffer cmd)
        {
            var colorAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = _rt.RenderColorView,
                ImageLayout = ImageLayout.General,
                LoadOp = AttachmentLoadOp.Load,
                StoreOp = AttachmentStoreOp.Store
            };
            var depthAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = HalImageView(GBuffer.DepthView),
                ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
                LoadOp = AttachmentLoadOp.Load,
                StoreOp = AttachmentStoreOp.Store
            };
            var renderingInfo = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight)),
                LayerCount = 1,
                ColorAttachmentCount = 1,
                PColorAttachments = &colorAttachment,
                PDepthAttachment = &depthAttachment
            };

            BeginHalRendering(cmd, &renderingInfo);
            var viewport = new Viewport(0, _rt.RenderHeight, _rt.RenderWidth, -_rt.RenderHeight, 0, 1);
            SetViewport(cmd, in viewport);
            var scissor = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight));
            SetScissor(cmd, in scissor);
        }

        private unsafe void DrawMaterialForwardEntities(CommandBuffer cmd, ECSRegistry registry, int sampleCount)
        {
            var globalSet = GetGlobalDescriptorSet();
            var shadowSet = _shadowDescriptorSet;
            for (uint drawIndex = 0; drawIndex < (uint)_forwardEntities.Count; drawIndex++)
            {
                int entity = _forwardEntities[(int)drawIndex];
                ref var renderable = ref registry.Renderables[entity];
                var material = (MaterialForward)renderable.Material!;
                var pipeline = sampleCount > 1
                    ? GetForwardPipeline(material, sampleCount)
                    : GetForwardPipeline(material);
                Hal(cmd).BindPipeline(pipeline);

                var forwardSet = _forwardDescriptorSets[_frameIndex];
                BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, pipeline, 0, 1, &forwardSet);
                if (globalSet.Handle != 0)
                    BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, pipeline, 1, 1, &globalSet);
                if (shadowSet.Handle != 0)
                    BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, pipeline, 2, 1, &shadowSet);
                Hal(cmd).PushConstants(
                    Virtual3D.Graphics.ShaderStage.Vertex | Virtual3D.Graphics.ShaderStage.Fragment,
                    0,
                    sizeof(uint),
                    &drawIndex);

                var mesh = renderable.Mesh!;
                var meshResource = _rt.GetOrImportMesh(mesh);
                Hal(cmd).BindVertexBuffer(0, HalBuffer(meshResource.VertexBuffer, Virtual3D.Graphics.GPUBufferUsage.Vertex), 0);
                Hal(cmd).BindIndexBuffer(HalBuffer(meshResource.IndexBuffer, Virtual3D.Graphics.GPUBufferUsage.Index), 0, Virtual3D.Graphics.IndexType.UInt32);
                Hal(cmd).DrawIndexed(meshResource.IndexCount, 1, 0, 0, 0);
            }
        }

        private void RenderForwardPassMsaa(CommandBuffer cmd, ECSRegistry registry, Matrix4 view, Matrix4 vulkanProj)
        {
            int samples = ForwardMsaaSampleCount;
            if (_forwardEntities.Count > 0)
            {
                BeginForwardMsaaColorDepth(cmd, depthWrite: true, clearColor: true);
                DrawMaterialForwardEntities(cmd, registry, samples);
                Hal(cmd).EndRendering();
            }

            if (_lightmappedPbrEntities.Count > 0)
            {
                RefreshShadowsForLightmapReceive(cmd);
                BeginForwardMsaaColorDepth(cmd, depthWrite: true, clearColor: _forwardEntities.Count == 0);
                DrawLightmappedPbrMaterials(cmd, registry, view, vulkanProj, samples);
                EndForwardMsaaAndComposite(cmd, endRendering: true);
                RestoreShadowsAfterLightmapReceive(cmd);
            }
            else if (_forwardEntities.Count > 0)
            {
                // MaterialForward already ended its pass — resolve/blend without clearing.
                EndForwardMsaaAndComposite(cmd, endRendering: false);
            }

            ResolveMsaaDepthMinToMain(cmd, _rt.RenderWidth, _rt.RenderHeight);
        }

        private readonly List<int> _transparentPbrEntities = new(32);
        private readonly List<int> _lightmappedPbrEntities = new(64);
        private readonly Dictionary<int, Virtual3D.Graphics.PipelineState> _pbrForwardAlphaPipelines = new();
        private readonly Dictionary<int, Virtual3D.Graphics.PipelineState> _lightmapForwardPipelines = new();
        private bool _pbrForwardAlphaFailed;
        private bool _lightmapForwardFailed;

        [StructLayout(LayoutKind.Sequential)]
        private struct PbrForwardAlphaPush
        {
            public Matrix4 Model;
            public Matrix4 View;
            public Matrix4 Proj;
            public Vector4 CamPosPad;
            public Vector4 AlbedoColor;
            public Vector4 EmissiveAndMap;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LightmapForwardPush
        {
            public Matrix4 Model;
            public Matrix4 View;
            public Matrix4 Proj;
            public Vector4 AlbedoColor;
            public Vector4 MapIndices;  // x = albedo, y/z/w = lightmap 0..2
            public Vector4 MapIndices2; // lightmap 3..6
            /// <summary>x = lightmap 7, y = atlasCountInBatch, z = atlasIndexBias, w = RT shadow light count.</summary>
            public Vector4 MapIndices3;
        }

        private void GatherTransparentPbrEntities(
            ECSRegistry registry,
            IReadOnlyList<int>? visibleEntities)
        {
            _transparentPbrEntities.Clear();
            if (visibleEntities == null)
                return;

            for (int i = 0; i < visibleEntities.Count; i++)
            {
                int entity = visibleEntities[i];
                if ((uint)entity >= (uint)registry.EntityCount
                    || !registry.EntityActive[entity]
                    || (registry.ComponentMask[entity] & ECSRegistry.MaskRenderable) == 0)
                    continue;

                ref var renderable = ref registry.Renderables[entity];
                if (IsRasterVisibleKind(renderable.RenderKind)
                    && IsTransparentPbrMaterial(renderable))
                    _transparentPbrEntities.Add(entity);
            }
        }

        private unsafe void DrawTransparentPbrMaterials(
            CommandBuffer cmd,
            ECSRegistry registry,
            Matrix4 view,
            Matrix4 vulkanProj,
            int sampleCount)
        {
            if (_transparentPbrEntities.Count == 0 || _pbrForwardAlphaFailed)
                return;

            int samples = Math.Max(1, sampleCount);
            var pipeline = GetPbrForwardAlphaPipeline(samples, additive: false);
            if (pipeline == null)
                return;
            Virtual3D.Graphics.PipelineState? additivePipeline = null;

            Vector3 camPos = view.Inverted().ExtractTranslation();
            _transparentPbrEntities.Sort((a, b) =>
            {
                float da = (registry.Transforms[a].WorldMatrix.ExtractTranslation() - camPos).LengthSquared;
                float db = (registry.Transforms[b].WorldMatrix.ExtractTranslation() - camPos).LengthSquared;
                return db.CompareTo(da);
            });

            DescriptorSet texSet = _rt.TextureDescriptorSet;
            for (int i = 0; i < _transparentPbrEntities.Count; i++)
            {
                int entity = _transparentPbrEntities[i];
                ref var renderable = ref registry.Renderables[entity];
                if (renderable.Material is not MaterialPBR pbr || renderable.Mesh == null)
                    continue;

                Tex2D? albedoTex = pbr.AlbedoMap ?? GameManager.BlankWhite;
                int albedoIdx = albedoTex != null ? _rt.GetOrImportTexture(albedoTex) : -1;

                var drawPipeline = pipeline;
                if (pbr.AdditiveBlend)
                {
                    additivePipeline ??= GetPbrForwardAlphaPipeline(samples, additive: true);
                    if (additivePipeline == null)
                        continue;
                    drawPipeline = additivePipeline;
                }

                Hal(cmd).BindPipeline(drawPipeline);
                DescriptorSet* dsArr = stackalloc DescriptorSet[1] { texSet };
                BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, drawPipeline, 0, 1, dsArr);
                SetGraphicsDepthCullState(
                    cmd,
                    true,
                    false,
                    pbr.DisableCulling ? CullModeFlags.None : CullModeFlags.BackBit);

                var push = new PbrForwardAlphaPush
                {
                    Model = registry.Transforms[entity].WorldMatrix,
                    View = view,
                    Proj = vulkanProj,
                    CamPosPad = new Vector4(camPos, Math.Clamp(pbr.Opacity, 0f, 1f)),
                    AlbedoColor = pbr.AlbedoColor,
                    EmissiveAndMap = new Vector4(pbr.EmissiveColor, albedoIdx)
                };
                Hal(cmd).PushConstants(
                    drawPipeline,
                    Virtual3D.Graphics.ShaderStage.Vertex | Virtual3D.Graphics.ShaderStage.Fragment,
                    0,
                    (uint)sizeof(PbrForwardAlphaPush),
                    &push);

                var meshResource = _rt.GetOrImportMesh(renderable.Mesh);
                Hal(cmd).BindVertexBuffer(0, HalBuffer(meshResource.VertexBuffer, Virtual3D.Graphics.GPUBufferUsage.Vertex), 0);
                Hal(cmd).BindIndexBuffer(HalBuffer(meshResource.IndexBuffer, Virtual3D.Graphics.GPUBufferUsage.Index), 0, Virtual3D.Graphics.IndexType.UInt32);
                Hal(cmd).DrawIndexed(meshResource.IndexCount, 1, 0, 0, 0);
            }
        }

        /// <summary>
        /// Straight-alpha blend (normal) or additive (<see cref="MaterialPBR.AdditiveBlend"/>):
        /// colour x alpha is added onto the target and the target's alpha is left as it was.
        /// </summary>
        private static Virtual3D.Graphics.BlendState PbrForwardAdditiveBlend => new Virtual3D.Graphics.BlendState
        {
            Enable = true,
            WriteR = true, WriteG = true, WriteB = true, WriteA = true,
            SrcColor = Virtual3D.Graphics.BlendFactor.SrcAlpha,
            DstColor = Virtual3D.Graphics.BlendFactor.One,
            ColorOp = Virtual3D.Graphics.BlendOp.Add,
            SrcAlpha = Virtual3D.Graphics.BlendFactor.Zero,
            DstAlpha = Virtual3D.Graphics.BlendFactor.One,
            AlphaOp = Virtual3D.Graphics.BlendOp.Add
        };

        /// <summary>Returns the cached pipeline, creating it on first use; null when the shaders are unavailable.</summary>
        private Virtual3D.Graphics.PipelineState? GetPbrForwardAlphaPipeline(int samples, bool additive)
        {
            if (_pbrForwardAlphaFailed)
                return null;
            int key = additive ? samples + 1000 : samples;
            if (_pbrForwardAlphaPipelines.TryGetValue(key, out var pipeline))
                return pipeline;
            try
            {
                pipeline = CreatePbrForwardAlphaPipeline(samples, additive);
                _pbrForwardAlphaPipelines[key] = pipeline;
                return pipeline;
            }
            catch (Exception ex)
            {
                _pbrForwardAlphaFailed = true;
                Console.WriteLine($"[VulkanRasterManager] PBR transparent pipeline failed: {ex.Message}");
                return null;
            }
        }

        private unsafe Virtual3D.Graphics.PipelineState CreatePbrForwardAlphaPipeline(int sampleCount, bool additive)
        {
            string fragSpv = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "pbr_forward_alpha.frag.spv");
            string vertSpv = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "pbr_forward_alpha.vert.spv");
            if (!File.Exists(fragSpv) || !File.Exists(vertSpv))
                throw new FileNotFoundException("PBR forward alpha shaders are not compiled yet.");

            var vertexLayout = CreateStandardMeshVertexLayout();

            return CreateGraphicsPipeline(
                File.ReadAllBytes(vertSpv),
                File.ReadAllBytes(fragSpv),
                new[] { _rt.TextureDescriptorSetLayout },
                1,
                depthTest: true,
                depthWrite: false,
                new[]
                {
                    new Virtual3D.Graphics.PushConstantRangeDesc
                    {
                        Stages = Virtual3D.Graphics.ShaderStage.Vertex | Virtual3D.Graphics.ShaderStage.Fragment,
                        Offset = 0,
                        Size = (uint)sizeof(PbrForwardAlphaPush)
                    }
                },
                writeAlpha: true,
                additiveBlend: false,
                vertexLayout: vertexLayout,
                cull: Virtual3D.Graphics.CullMode.None,
                colorBlends: [additive ? PbrForwardAdditiveBlend : Virtual3D.Graphics.BlendState.Alpha],
                colorFormats: [Virtual3D.Graphics.GPUFormat.R16G16B16A16Sfloat],
                depthCompare: Virtual3D.Graphics.CompareOp.LessOrEqual,
                hasDepthAttachment: true,
                dynamicDepthCull: true,
                sampleCount: sampleCount);
        }

        private unsafe void DrawLightmappedPbrMaterials(
            CommandBuffer cmd,
            ECSRegistry registry,
            Matrix4 view,
            Matrix4 vulkanProj,
            int sampleCount)
        {
            if (_lightmappedPbrEntities.Count == 0 || _lightmapForwardFailed)
                return;

            int samples = Math.Max(1, sampleCount);
            // Drop cached PSO if lightmap_forward source is newer than SPIR-V (atlas-bias multi-draw).
            if (IsLightmapForwardShaderDirty())
                _lightmapForwardPipelines.Clear();
            if (!_lightmapForwardPipelines.TryGetValue(samples, out var pipeline))
            {
                try
                {
                    pipeline = CreateLightmapForwardPipeline(samples);
                    _lightmapForwardPipelines[samples] = pipeline;
                }
                catch (Exception ex)
                {
                    _lightmapForwardFailed = true;
                    Console.WriteLine($"[VulkanRasterManager] Lightmap forward pipeline failed: {ex.Message}");
                    return;
                }
            }

            DescriptorSet texSet = _rt.TextureDescriptorSet;
            var globalSet = GetGlobalDescriptorSet();
            var shadowSet = _shadowDescriptorSet;
            float shadowLightCount = shadowSet.Handle != 0 && globalSet.Handle != 0
                ? Math.Max(0, _currentLightCount)
                : 0f;
            for (int i = 0; i < _lightmappedPbrEntities.Count; i++)
            {
                int entity = _lightmappedPbrEntities[i];
                ref var renderable = ref registry.Renderables[entity];
                if (renderable.Material is not MaterialPBR pbr || renderable.Mesh == null)
                    continue;
                Tex2D[]? maps = pbr.LightmapMaps;
                if ((maps == null || maps.Length == 0) && pbr.LightmapMap != null)
                    maps = new[] { pbr.LightmapMap };
                if (maps == null || maps.Length == 0)
                    continue;

                // Force upload — IfReady can leave -1 and smear bindless samples.
                Tex2D? albedoTex = pbr.AlbedoMap ?? GameManager.BlankWhite;
                int albedoIdx = albedoTex != null ? _rt.GetOrImportTexture(albedoTex) : -1;
                int totalAtlases = maps.Length;
                // Import all pages once; draw in batches of 8 (push-constant slot limit).
                // Matches Unity: keep texel density, emit many lightmap pages, never crush UVs.
                const int batchSize = 8;
                int[] allLmIdx = new int[totalAtlases];
                bool anyLm = false;
                for (int li = 0; li < totalAtlases; li++)
                {
                    allLmIdx[li] = maps[li] != null ? _rt.GetOrImportTexture(maps[li]!) : -1;
                    if (allLmIdx[li] >= 0) anyLm = true;
                }
                if (!anyLm)
                    continue;

                Hal(cmd).BindPipeline(pipeline);
                DescriptorSet* texArr = stackalloc DescriptorSet[1] { texSet };
                BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, pipeline, 0, 1, texArr);
                if (globalSet.Handle != 0)
                    BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, pipeline, 1, 1, &globalSet);
                if (shadowSet.Handle != 0)
                    BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, pipeline, 2, 1, &shadowSet);
                SetGraphicsDepthCullState(
                    cmd,
                    true,
                    true,
                    pbr.DisableCulling ? CullModeFlags.None : CullModeFlags.BackBit);

                var meshResource = _rt.GetOrImportMesh(renderable.Mesh);
                Hal(cmd).BindVertexBuffer(0, HalBuffer(meshResource.VertexBuffer, Virtual3D.Graphics.GPUBufferUsage.Vertex), 0);
                Hal(cmd).BindIndexBuffer(HalBuffer(meshResource.IndexBuffer, Virtual3D.Graphics.GPUBufferUsage.Index), 0, Virtual3D.Graphics.IndexType.UInt32);

                Matrix4 model = registry.Transforms[entity].WorldMatrix;
                Span<int> lmIdx = stackalloc int[8];
                for (int batch = 0; batch < totalAtlases; batch += batchSize)
                {
                    int count = Math.Min(batchSize, totalAtlases - batch);
                    for (int li = 0; li < 8; li++) lmIdx[li] = -1;
                    bool batchHas = false;
                    for (int li = 0; li < count; li++)
                    {
                        lmIdx[li] = allLmIdx[batch + li];
                        if (lmIdx[li] >= 0) batchHas = true;
                    }
                    if (!batchHas)
                        continue;

                    var push = new LightmapForwardPush
                    {
                        Model = model,
                        View = view,
                        Proj = vulkanProj,
                        AlbedoColor = pbr.AlbedoColor,
                        MapIndices = new Vector4(albedoIdx, lmIdx[0], lmIdx[1], lmIdx[2]),
                        MapIndices2 = new Vector4(lmIdx[3], lmIdx[4], lmIdx[5], lmIdx[6]),
                        MapIndices3 = new Vector4(lmIdx[7], count, batch, shadowLightCount)
                    };
                    Hal(cmd).PushConstants(
                        pipeline,
                        Virtual3D.Graphics.ShaderStage.Vertex | Virtual3D.Graphics.ShaderStage.Fragment,
                        0,
                        (uint)sizeof(LightmapForwardPush),
                        &push);
                    Hal(cmd).DrawIndexed(meshResource.IndexCount, 1, 0, 0, 0);
                }
            }
        }

        private static bool IsLightmapForwardShaderDirty()
        {
            string fragSpv = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "lightmap_forward.frag.spv");
            string vertSpv = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "lightmap_forward.vert.spv");
            string fragSrc = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "lightmap_forward.frag");
            string vertSrc = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "lightmap_forward.vert");
            string shadowInc = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "lightmap_rt_shadow.glsl");
            string pcssInc = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "soft_shadow_pcss.glsl");
            string pointInc = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "point_shadow_sample.glsl");
            if (!File.Exists(fragSpv) || !File.Exists(vertSpv))
                return true;
            DateTime spvTime = File.GetLastWriteTimeUtc(fragSpv);
            if (File.GetLastWriteTimeUtc(vertSpv) < spvTime)
                spvTime = File.GetLastWriteTimeUtc(vertSpv);
            if (File.Exists(fragSrc) && File.GetLastWriteTimeUtc(fragSrc) > spvTime)
                return true;
            if (File.Exists(vertSrc) && File.GetLastWriteTimeUtc(vertSrc) > spvTime)
                return true;
            if (File.Exists(shadowInc) && File.GetLastWriteTimeUtc(shadowInc) > spvTime)
                return true;
            if (File.Exists(pcssInc) && File.GetLastWriteTimeUtc(pcssInc) > spvTime)
                return true;
            if (File.Exists(pointInc) && File.GetLastWriteTimeUtc(pointInc) > spvTime)
                return true;
            return false;
        }

        private unsafe Virtual3D.Graphics.PipelineState CreateLightmapForwardPipeline(int sampleCount)
        {
            string fragSpv = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "lightmap_forward.frag.spv");
            string vertSpv = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "lightmap_forward.vert.spv");
            string fragSrc = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "lightmap_forward.frag");
            string vertSrc = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "lightmap_forward.vert");
            bool needCompile = IsLightmapForwardShaderDirty();
            if (needCompile)
            {
                if (!VulkanShaderCompiler.CompileShader(vertSrc, vertSpv, out string vertErr))
                    throw new FileNotFoundException($"lightmap_forward.vert: {vertErr}");
                if (!VulkanShaderCompiler.CompileShader(fragSrc, fragSpv, out string fragErr))
                    throw new FileNotFoundException($"lightmap_forward.frag: {fragErr}");
            }

            return CreateGraphicsPipeline(
                File.ReadAllBytes(vertSpv),
                File.ReadAllBytes(fragSpv),
                // set0 bindless textures, set1 lights (global), set2 shadows — same as MaterialForward.
                new[] { _rt.TextureDescriptorSetLayout, _globalDescriptorSetLayout, _shadowDescriptorSetLayout },
                1,
                depthTest: true,
                depthWrite: true,
                new[]
                {
                    new Virtual3D.Graphics.PushConstantRangeDesc
                    {
                        Stages = Virtual3D.Graphics.ShaderStage.Vertex | Virtual3D.Graphics.ShaderStage.Fragment,
                        Offset = 0,
                        Size = (uint)sizeof(LightmapForwardPush)
                    }
                },
                writeAlpha: true,
                additiveBlend: false,
                vertexLayout: CreateStandardMeshVertexLayout(),
                cull: Virtual3D.Graphics.CullMode.Back,
                colorBlends: [Virtual3D.Graphics.BlendState.Opaque],
                colorFormats: [Virtual3D.Graphics.GPUFormat.R16G16B16A16Sfloat],
                depthCompare: Virtual3D.Graphics.CompareOp.LessOrEqual,
                hasDepthAttachment: true,
                dynamicDepthCull: true,
                sampleCount: sampleCount);
        }

        private static Virtual3D.Graphics.VertexLayout CreateStandardMeshVertexLayout() =>
            new()
            {
                Bindings =
                [
                    new Virtual3D.Graphics.VertexBindingDesc
                    {
                        Binding = 0,
                        Stride = (uint)sizeof(RTVertex),
                        PerInstance = false
                    }
                ],
                Attributes =
                [
                    new Virtual3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 0, Format = Virtual3D.Graphics.GPUFormat.R32G32B32Sfloat, Offset = 0 },
                    new Virtual3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 1, Format = Virtual3D.Graphics.GPUFormat.A2B10G10R10UnormPack32, Offset = 12 },
                    new Virtual3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 2, Format = Virtual3D.Graphics.GPUFormat.R32G32Sfloat, Offset = 16 },
                    new Virtual3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 3, Format = Virtual3D.Graphics.GPUFormat.A2B10G10R10UnormPack32, Offset = 24 },
                    new Virtual3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 4, Format = Virtual3D.Graphics.GPUFormat.R8G8B8A8Unorm, Offset = 28 },
                    new Virtual3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 5, Format = Virtual3D.Graphics.GPUFormat.R32G32B32A32Sint, Offset = 32 },
                    new Virtual3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 6, Format = Virtual3D.Graphics.GPUFormat.R32G32B32A32Sfloat, Offset = 48 }
                ]
            };

        private void DisposeForwardResources()
        {
            foreach (var pipeline in _forwardPipelines.Values)
                pipeline.Dispose();
            _forwardPipelines.Clear();
            foreach (var pipeline in _pbrForwardAlphaPipelines.Values)
                pipeline.Dispose();
            _pbrForwardAlphaPipelines.Clear();
            foreach (var pipeline in _lightmapForwardPipelines.Values)
                pipeline.Dispose();
            _lightmapForwardPipelines.Clear();
            _pbrForwardAlphaFailed = false;
            _lightmapForwardFailed = false;
            for (int i = 0; i < _forwardDataBuffers.Length; i++)
            {
                _forwardDataBuffers[i]?.Dispose();
                _forwardDataBuffers[i] = null;
            }
            if (_forwardDescriptorSetLayout.Handle != 0)
                _vk.DestroyDescriptorSetLayout(_device, _forwardDescriptorSetLayout, null);
            _forwardDescriptorSetLayout = default;
            _forwardResourcesInitialized = false;
        }
    }
}
