using Silk.NET.Vulkan;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.ECS;
using Virtual3D.Graphics.Vulkan;
using Virtual3D.World;

namespace Virtual3D.Draw
{
    public unsafe partial class VulkanRasterManager
    {
        private static bool _loggedNativeVis;

        /// <summary>
        /// Records the vis-buffer clear and indirect draws in VirtualRender.dll.
        /// GPU cull before this, and the visibility barrier after it, stay in C#.
        /// </summary>
        private bool TryRecordVisBufferNative(CommandBuffer cmd, Matrix4 view, Matrix4 vulkanProj)
        {
            if (!VirtualRenderNative.UsesNative(VirtualRenderNative.PassVisBuffer))
                return false;
            if (_globalIndexBuffer == null || _visPipelineLayout.Handle == 0)
                return false;

            uint pushSize = (uint)sizeof(VisPushConstants);
            if (pushSize == 0 || pushSize > 208)
                return false;

            var pass = new VirtualRenderNative.VisBufferPass
            {
                Cmd = (ulong)cmd.Handle,
                PipelineLayout = (ulong)_visPipelineLayout.Handle,
                ResolveSet = (ulong)_resolveDescriptorSets[_frameIndex].Handle,
                TextureSet = (ulong)_rt.TextureDescriptorSet.Handle,
                IndexBuffer = (ulong)(long)_globalIndexBuffer.NativeHandle,
                ColorView = (ulong)(long)GBuffer.VisView.NativeHandle,
                DepthView = (ulong)(long)GBuffer.DepthView.NativeHandle,
                Width = (uint)ActiveRasterWidth,
                Height = (uint)ActiveRasterHeight,
                PushSize = pushSize,
                DynamicDepthCull = _rt.Context.SupportsExtendedDynamicState ? 1u : 0u,
                DrawStride = (uint)sizeof(DrawIndexedIndirectCommand),
            };

            var push = new VisPushConstants
            {
                ViewProj = view * vulkanProj,
                View = view,
                PrevViewProj = _rt.PrevViewProj,
                ClipPlane = _waterPlanarPassActive ? _waterPlanarClipPlane : default
            };
            CopyMatrix4(push.ViewProj, pass.Push);
            CopyMatrix4(push.View, pass.Push + 16);
            CopyMatrix4(push.PrevViewProj, pass.Push + 32);
            pass.Push[48] = push.ClipPlane.X;
            pass.Push[49] = push.ClipPlane.Y;
            pass.Push[50] = push.ClipPlane.Z;
            pass.Push[51] = push.ClipPlane.W;

            uint backCull = (uint)CullModeFlags.BackBit;
            if (_lastIndirectDrawCount > 0 &&
                _instanceVertexList.Count > 0 &&
                _culledInstanceBuffers[_frameIndex] != null &&
                _indirectDrawBuffers[_frameIndex] != null)
            {
                pass.Culled = new VirtualRenderNative.VisSubPass
                {
                    Pipeline = (ulong)_visPipeline.Handle,
                    InstanceBuffer = (ulong)(long)_culledInstanceBuffers[_frameIndex]!.NativeHandle,
                    IndirectBuffer = (ulong)(long)_indirectDrawBuffers[_frameIndex]!.NativeHandle,
                    DrawCount = (uint)_lastIndirectDrawCount,
                    CullMode = _waterPlanarPassActive ? (uint)CullModeFlags.None : backCull,
                };
            }

            if (_lastNoCullDrawCount > 0 &&
                _noCullInstanceVertexList.Count > 0 &&
                _noCullInstanceVertexBuffers[_frameIndex] != null &&
                _noCullIndirectDrawBuffers[_frameIndex] != null &&
                _visPipelineNoCull.Handle != 0)
            {
                pass.NoCull = new VirtualRenderNative.VisSubPass
                {
                    Pipeline = (ulong)_visPipelineNoCull.Handle,
                    InstanceBuffer = (ulong)(long)_noCullInstanceVertexBuffers[_frameIndex]!.NativeHandle,
                    IndirectBuffer = (ulong)(long)_noCullIndirectDrawBuffers[_frameIndex]!.NativeHandle,
                    DrawCount = (uint)_lastNoCullDrawCount,
                    CullMode = (uint)CullModeFlags.None,
                };
            }

            if (!VirtualRenderNative.RecordVisBuffer(ref pass))
            {
                VirtualRenderNative.DisablePass(VirtualRenderNative.PassVisBuffer);
                if (!_loggedNativeVis)
                {
                    Console.WriteLine("[VirtualRender] vis-buffer record failed; that pass stays in C#.");
                    _loggedNativeVis = true;
                }
                return false;
            }

            if (!_loggedNativeVis)
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[VirtualRender] vis-buffer pass is recording in C++.");
                _loggedNativeVis = true;
            }
            return true;
        }

        private static bool _loggedNativeResolve;

        private unsafe bool TryRecordResolveNative(
            CommandBuffer cmd,
            bool halfResResolve,
            int passW,
            int passH,
            uint visScale,
            uint tileSkip,
            bool odoWireframeTint,
            bool viewportWireframe)
        {
            if (_resolvePipeline.Handle == 0 || _resolvePipelineLayout.Handle == 0)
                return false;

            uint pushSize = (uint)sizeof(ResolvePushConstants);
            if (pushSize == 0 || pushSize > 32)
                return false;

            var pass = new VirtualRenderNative.ResolvePass
            {
                Cmd = (ulong)cmd.Handle,
                Pipeline = (ulong)_resolvePipeline.Handle,
                PipelineLayout = (ulong)_resolvePipelineLayout.Handle,
                ResolveSet = (ulong)_resolveDescriptorSets[_frameIndex].Handle,
                TextureSet = (ulong)_rt.TextureDescriptorSet.Handle,
                VisSet = (ulong)_visBufferDescriptorSets[_frameIndex].Handle,
                Width = (uint)passW,
                Height = (uint)passH,
                DynamicDepthCull = _rt.Context.SupportsExtendedDynamicState ? 1u : 0u,
                PushSize = pushSize,
                LinearDepthClear = 10000f,
            };

            pass.ColorViews[0] = (ulong)(long)(halfResResolve ? GBuffer.HalfResolveColorView : GBuffer.ColorView).NativeHandle;
            pass.ColorViews[1] = (ulong)(long)(halfResResolve ? GBuffer.HalfAlbedoView : GBuffer.AlbedoView).NativeHandle;
            pass.ColorViews[2] = (ulong)(long)(halfResResolve ? GBuffer.HalfNormalView : GBuffer.NormalView).NativeHandle;
            pass.ColorViews[3] = (ulong)(long)(halfResResolve ? GBuffer.HalfVelocityView : GBuffer.VelocityView).NativeHandle;
            pass.ColorViews[4] = (ulong)(long)(halfResResolve ? GBuffer.HalfLinearDepthView : GBuffer.LinearDepthView).NativeHandle;

            var push = new ResolvePushConstants
            {
                uScreenSize = new Vector2(passW, passH),
                // Planar visibility uses its unjittered projection; native resolve
                // must use the same ray origin as the C# fallback.
                uJitter = _waterPlanarPassActive ? Vector2.Zero : Renderer.CurrentJitter,
                uTargetMaterialIndex = uint.MaxValue,
                uVisSampleScale = visScale,
                uEnableTileSkip = tileSkip | (odoWireframeTint ? 2u : 0u) | (viewportWireframe ? GameRenderer.ViewportWireframeResolveBit : 0u),
                uMsaaSamples = (uint)Math.Max(1, _rt.SceneMsaaSamples)
            };
            pass.Push[0] = push.uScreenSize.X;
            pass.Push[1] = push.uScreenSize.Y;
            pass.Push[2] = push.uJitter.X;
            pass.Push[3] = push.uJitter.Y;
            unsafe
            {
                uint* ints = (uint*)(pass.Push + 4);
                ints[0] = push.uTargetMaterialIndex;
                ints[1] = push.uVisSampleScale;
                ints[2] = push.uEnableTileSkip;
                ints[3] = push.uMsaaSamples;
            }

            if (!VirtualRenderNative.RecordResolve(ref pass))
            {
                VirtualRenderNative.DisablePass(VirtualRenderNative.PassResolve);
                if (!_loggedNativeResolve)
                {
                    Console.WriteLine("[VirtualRender] resolve record failed; that pass stays in C#.");
                    _loggedNativeResolve = true;
                }
                return false;
            }

            if (!_loggedNativeResolve)
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[VirtualRender] resolve pass is recording in C++.");
                _loggedNativeResolve = true;
            }
            return true;
        }

        private unsafe void InitShadowIndirectPipeline()
        {
            var binding = new DescriptorSetLayoutBinding
            {
                Binding = 0,
                DescriptorType = DescriptorType.StorageBuffer,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.VertexBit
            };
            var layoutInfo = new DescriptorSetLayoutCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount = 1,
                PBindings = &binding
            };
            _vk.CreateDescriptorSetLayout(_device, &layoutInfo, null, out _shadowIndirectSetLayout);

            var setLayouts = stackalloc DescriptorSetLayout[2] { _shadowIndirectSetLayout, _shadowIndirectSetLayout };
            var allocInfo = new DescriptorSetAllocateInfo
            {
                SType = StructureType.DescriptorSetAllocateInfo,
                DescriptorPool = _descriptorPool,
                DescriptorSetCount = 2,
                PSetLayouts = setLayouts
            };
            fixed (DescriptorSet* sets = _shadowIndirectSets)
                _vk.AllocateDescriptorSets(_device, &allocInfo, sets);

            var vert = VulkanShaderCompiler.LoadShaderBytes("shadow_indirect.vert.spv");
            var frag = VulkanShaderCompiler.LoadShaderBytes("shadow_indirect.frag.spv");
            uint pushSize = (uint)sizeof(ShadowIndirectPush);
            _halShadowIndirectPipeline = CreateGraphicsPipeline(
                vert, frag,
                new[] { _shadowIndirectSetLayout },
                0, true, true,
                new[]
                {
                    new Virtual3D.Graphics.PushConstantRangeDesc
                    {
                        Stages = Virtual3D.Graphics.ShaderStage.Vertex | Virtual3D.Graphics.ShaderStage.Fragment,
                        Offset = 0,
                        Size = pushSize
                    }
                },
                cull: Virtual3D.Graphics.CullMode.None,
                depthCompare: Virtual3D.Graphics.CompareOp.Less,
                disableDepthClip: false);
            _shadowIndirectPipeline = ((PipelineStateVK)_halShadowIndirectPipeline).VkPipeline;
        }

        private void PrepareShadowIndirect(ECSRegistry registry)
        {
            _shadowIndirectReady = false;
            _shadowIndirectDrawCount = 0;
            _shadowTranslucentCasterCount = 0;
            if (!VirtualRenderNative.UsesNative(VirtualRenderNative.PassShadow))
                return;
            if (_halShadowIndirectPipeline == null || _globalIndexBuffer == null)
                return;

            EnsureShadowCasterEntityList(registry);
            int frame = _frameIndex;
            ulong sig = ShadowIndirectSignature(registry);
            if (_shadowIndirectSlotValid[frame] && _shadowIndirectSig[frame] == sig)
            {
                int cachedTranslucent = _shadowIndirectCachedTranslucent[frame];
                // Translucent AABBs live in a shared list (not per-frame). If count says we
                // have glass casters but the list is empty, rebuild so face skips stay correct.
                if (cachedTranslucent == 0 || _shadowTranslucentAabbs.Count == cachedTranslucent)
                {
                    _shadowIndirectDrawCount = _shadowIndirectCachedDraws[frame];
                    _shadowTranslucentCasterCount = cachedTranslucent;
                    _shadowIndirectReady = true;
                    return;
                }
            }

            _shadowIndirectInstances.Clear();
            _shadowIndirectCmds.Clear();
            _shadowIndirectAabbs.Clear();
            _shadowIndirectEntities.Clear();
            _shadowTranslucentAabbs.Clear();
            int unresolved = 0;

            for (int i = 0; i < _shadowCasterEntitiesScratch.Count; i++)
            {
                int e = _shadowCasterEntitiesScratch[i];
                ref var renderable = ref registry.Renderables[e];
                if (renderable.Mesh == null || !IsRasterShadowCaster(renderable))
                    continue;

                bool isTranslucent = (renderable.Material is UserMaterial um && um.UsesAlphaBlend)
                    || (renderable.Material is MaterialPBR pbr && pbr.Transparent);
                if (isTranslucent)
                {
                    _shadowTranslucentCasterCount++;
                    _shadowTranslucentAabbs.Add(ResolveShadowCasterWorldAabb(renderable, registry.Transforms[e]));
                    continue;
                }

                var world = registry.Transforms[e].WorldMatrix;
                Mesh drawMesh = ResolveShadowLodMesh(renderable.Mesh, world, _currentView, out _);
                _rt.GetOrImportMesh(drawMesh);
                if (!TryResolveShadowDrawBuffers(renderable, drawMesh, out ulong vertexAddress, out uint indexCount, out uint firstIndex, out var indexBuffer, out _))
                {
                    unresolved++;
                    continue;
                }
                if (!ReferenceEquals(indexBuffer, _globalIndexBuffer))
                {
                    _shadowIndirectInstances.Clear();
                    _shadowIndirectCmds.Clear();
                    _shadowIndirectAabbs.Clear();
                    _shadowIndirectEntities.Clear();
                    _shadowTranslucentAabbs.Clear();
                    _shadowIndirectSlotValid[0] = false;
                    _shadowIndirectSlotValid[1] = false;
                    return;
                }

                uint instanceIndex = (uint)_shadowIndirectInstances.Count;
                _shadowIndirectInstances.Add(new ShadowIndirectInstance
                {
                    Model = world,
                    VertexAddress = vertexAddress,
                    AlbedoMapIdx = -1
                });
                _shadowIndirectAabbs.Add(ResolveShadowCasterWorldAabb(renderable, registry.Transforms[e]));
                _shadowIndirectEntities.Add(e);
                _shadowIndirectCmds.Add(new DrawIndexedIndirectCommand
                {
                    IndexCount = indexCount,
                    InstanceCount = 1,
                    FirstIndex = firstIndex,
                    VertexOffset = 0,
                    FirstInstance = instanceIndex
                });
            }

            _shadowIndirectDrawCount = _shadowIndirectCmds.Count;
            _shadowIndirectReady = true;
            // Only write the current frame slot. The other slot keeps its own signature
            // and rebuilds on its next turn if the pack changed. Clearing it here forced
            // a full caster upload every frame.
            UpdateBuffer(ref _shadowIndirectInstanceBuffers[frame], _shadowIndirectInstances, BufferUsageFlags.StorageBufferBit);
            UpdateBuffer(ref _shadowIndirectCmdBuffers[frame], _shadowIndirectCmds, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.IndirectBufferBit);
            if (_shadowIndirectInstances.Count > 0)
                UpdateShadowIndirectDescriptor(frame);
            if (unresolved == 0)
            {
                _shadowIndirectCachedDraws[frame] = _shadowIndirectDrawCount;
                _shadowIndirectCachedTranslucent[frame] = _shadowTranslucentCasterCount;
                _shadowIndirectSig[frame] = sig;
                _shadowIndirectSlotValid[frame] = true;
            }
            else
            {
                _shadowIndirectSlotValid[frame] = false;
                _shadowIndirectSlotValid[frame ^ 1] = false;
            }
        }

        private ulong ShadowIndirectSignature(ECSRegistry registry)
        {
            ulong h = 14695981039346656037UL;
            h = MixShadow(h, (ulong)_shadowCasterEntitiesScratch.Count);
            h = MixShadow(h, (ulong)_globalMeshData.Count);
            if (_globalIndexBuffer != null)
                h = MixShadow(h, (ulong)(long)_globalIndexBuffer.NativeHandle);
            if (_globalVertexBuffer != null)
                h = MixShadow(h, _globalVertexBuffer.DeviceAddress);
            for (int i = 0; i < _globalMeshData.Count; i++)
            {
                h = MixShadow(h, _globalMeshData[i].VertexOffset);
                h = MixShadow(h, _globalMeshData[i].IndexOffset);
            }

            for (int i = 0; i < _shadowCasterEntitiesScratch.Count; i++)
            {
                int e = _shadowCasterEntitiesScratch[i];
                ref var renderable = ref registry.Renderables[e];
                h = MixShadow(h, (ulong)(uint)e);
                if (renderable.Mesh == null || !IsRasterShadowCaster(renderable))
                {
                    h = MixShadow(h, 1);
                    continue;
                }

                ulong kind = 8;
                if (renderable.Material is UserMaterial um && um.UsesAlphaBlend)
                    kind |= 2;
                if (renderable.Material is MaterialPBR pbr && pbr.Transparent)
                    kind |= 4;
                h = MixShadow(h, kind);
                h = MixShadow(h, (ulong)renderable.Mesh.MeshId);
                Matrix4 world = registry.Transforms[e].WorldMatrix;
                ulong* words = (ulong*)&world;
                for (int w = 0; w < sizeof(Matrix4) / sizeof(ulong); w++)
                    h = MixShadow(h, words[w]);

                if (renderable.IsSkeletal && renderable.SkeletalComp != null
                    && _rt.TryGetCachedSkeletalInstance(renderable.SkeletalComp, out var skinned) && skinned != null)
                    h = MixShadow(h, skinned.CurrentBuffer.GetDeviceAddress());
            }

            return h;
        }

        private static ulong MixShadow(ulong hash, ulong value) => (hash ^ value) * 1099511628211UL;

        private unsafe bool TryRecordDeferredNative(CommandBuffer cmd, in ClusterPushConstants push, ImageView litView, int passW, int passH, bool clearLit)
        {
            if (!VirtualRenderNative.UsesNative(VirtualRenderNative.PassDeferred))
                return false;
            if (_halClusterLightPipeline == null || ActiveClusterLightPipeline.Handle == 0 || litView.Handle == 0 || passW <= 0 || passH <= 0)
                return false;

            uint pushSize = (uint)sizeof(ClusterPushConstants);
            if (pushSize == 0 || pushSize > 256)
                return false;

            var pass = new VirtualRenderNative.DeferredPass
            {
                Cmd = (ulong)cmd.Handle,
                Pipeline = (ulong)ActiveClusterLightPipeline.Handle,
                PipelineLayout = (ulong)(long)ActiveClusterLightHalPipeline.NativeLayoutHandle,
                ColorView = litView.Handle,
                Width = (uint)passW,
                Height = (uint)passH,
                Clear = clearLit ? 1u : 0u,
                PushSize = pushSize
            };
            pass.Sets[0] = _clusteredGDescriptorSets[_frameIndex].Handle;
            pass.Sets[1] = _clusterDescriptorSets[_frameIndex].Handle;
            pass.Sets[2] = _shadowDescriptorSet.Handle;
            if (pass.Sets[0] == 0 || pass.Sets[1] == 0 || pass.Sets[2] == 0)
                return false;

            ClusterPushConstants constants = push;
            byte* src = (byte*)&constants;
            byte* dst = (byte*)pass.Push;
            for (uint i = 0; i < pushSize; i++)
                dst[i] = src[i];

            if (!VirtualRenderNative.RecordDeferred(ref pass))
            {
                VirtualRenderNative.DisablePass(VirtualRenderNative.PassDeferred);
                return false;
            }
            Hal(cmd).InvalidateGraphicsBindings();
            return true;
        }

        private unsafe void UpdateShadowIndirectDescriptor(int frame)
        {
            var buffer = ((GPUBufferVK)_shadowIndirectInstanceBuffers[frame]!).Inner.Buffer;
            var info = new DescriptorBufferInfo { Buffer = buffer, Offset = 0, Range = Vk.WholeSize };
            var write = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _shadowIndirectSets[frame],
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageBuffer,
                PBufferInfo = &info
            };
            _vk.UpdateDescriptorSets(_device, 1, &write, 0, null);
        }

        private void EnsurePointFaceIndirectCapacity()
        {
            _shadowFaceCmdCursor = 0;
            int draws = Math.Max(_shadowIndirectDrawCount, 1);
            int capacity = draws * 48;
            ulong bytes = Math.Max((ulong)capacity * (ulong)sizeof(DrawIndexedIndirectCommand), 256);
            EnsureBufferMinSize(ref _shadowFaceCmdBuffer, bytes, BufferUsageFlags.IndirectBufferBit);
            _shadowFaceCmdCapacity = _shadowFaceCmdBuffer != null
                ? (int)(_shadowFaceCmdBuffer.SizeBytes / (ulong)sizeof(DrawIndexedIndirectCommand))
                : 0;
        }

        private void EnsurePointFaceFrustum(in ShadowPushConstants push)
        {
            var viewProj = push.View * push.Proj;
            if (viewProj == _shadowFrustumKey)
                return;
            _shadowFrustum.Extract(viewProj);
            _shadowFrustumKey = viewProj;
        }

        /// <summary>
        /// True when at least one opaque caster hits this cube face's frustum + light range.
        /// When the indirect pack is unavailable, returns true so the CPU walker still runs.
        /// </summary>
        private bool PointCubeFaceHasOpaqueCasters(in ShadowPushConstants push)
        {
            if (_shadowIndirectReady && _shadowIndirectDrawCount == 0)
                return false;
            if (!_shadowIndirectReady || _shadowIndirectAabbs.Count != _shadowIndirectCmds.Count)
                return true;

            EnsurePointFaceFrustum(push);
            for (int i = 0; i < _shadowIndirectAabbs.Count; i++)
            {
                var aabb = _shadowIndirectAabbs[i];
                if (ShadowCasterIntersectsLightRange(push.LightPos, aabb, push.FarPlane, 0)
                    && _shadowFrustum.Intersects(aabb))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// True when a translucent (colored-cube) caster hits this face. Empty faces skip the
        /// color pass entirely; global count 0 is handled by the caller with a one-shot white clear.
        /// </summary>
        private bool PointCubeFaceHasTranslucentCasters(in ShadowPushConstants push)
        {
            if (_shadowTranslucentCasterCount <= 0 || _shadowTranslucentAabbs.Count == 0)
                return false;

            EnsurePointFaceFrustum(push);
            for (int i = 0; i < _shadowTranslucentAabbs.Count; i++)
            {
                var aabb = _shadowTranslucentAabbs[i];
                if (ShadowCasterIntersectsLightRange(push.LightPos, aabb, push.FarPlane, 0)
                    && _shadowFrustum.Intersects(aabb))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Point-light cube face. Drops casters the old per-face frustum test dropped,
        /// and drops a road-sized mesh the light is sitting on. Commands stay in their
        /// original slots (instance count 0) so gl_DrawID still matches the caster.
        /// </summary>
        private unsafe bool DrawPointFaceIndirect(CommandBuffer cmd, in ShadowPushConstants push, Vector3 faceDir)
        {
            if (!_shadowIndirectReady || _shadowIndirectDrawCount == 0 || _shadowIndirectAabbs.Count != _shadowIndirectCmds.Count)
                return DrawShadowMapIndirect(cmd, push, faceDir);

            EnsurePointFaceFrustum(push);

            int n = _shadowIndirectCmds.Count;
            if (_shadowFaceCmdCursor + n > _shadowFaceCmdCapacity || _shadowFaceCmdBuffer == null)
                return false;

            _shadowFaceCmds.Clear();
            int visible = 0;
            for (int i = 0; i < n; i++)
            {
                var command = _shadowIndirectCmds[i];
                var aabb = _shadowIndirectAabbs[i];
                // Same range + frustum test as the old per-mesh walker. Floor stays in when it
                // hits the face; close verts are pancaked in the shadow vertex shader.
                if (!ShadowCasterIntersectsLightRange(push.LightPos, aabb, push.FarPlane, 0)
                    || !_shadowFrustum.Intersects(aabb))
                    command.InstanceCount = 0;
                else
                    visible++;
                _shadowFaceCmds.Add(command);
            }

            if (visible == 0)
            {
                _shadowIndirectUsed = true;
                return true;
            }

            int cursor = _shadowFaceCmdCursor;
            _shadowFaceCmdCursor += n;
            ulong byteOffset = (ulong)cursor * (ulong)sizeof(DrawIndexedIndirectCommand);
            ulong bytes = (ulong)n * (ulong)sizeof(DrawIndexedIndirectCommand);
            var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_shadowFaceCmds);
            fixed (DrawIndexedIndirectCommand* p = span)
                _shadowFaceCmdBuffer.Write(byteOffset, p, bytes);

            if (!TryRecordShadowIndirectNative(cmd, push.View, push.Proj, push.LightPos, push.FarPlane, push.LightType, faceDir, _shadowFaceCmdBuffer, (uint)byteOffset))
                return false;
            _shadowIndirectUsed = true;
            return true;
        }

        /// <summary>
        /// Directional CSM / spot 2D shadow. Uses the caster BVH to zero InstanceCount for
        /// draws outside the cascade frustum (same slot layout as point-face indirect).
        /// Intentionally does <b>not</b> consume GPU BVH cascade cull buffers — those run
        /// after shadows in the frame and would add cost without replacing this path.
        /// </summary>
        private unsafe bool DrawDirectionalCascadeIndirect(CommandBuffer cmd, in ShadowPushConstants push, ECSRegistry registry)
        {
            if (!_shadowIndirectReady || _rainHeightCaptureAllOpaque)
                return false;
            if (_pointShadowCasterFilter == PointShadowCasterFilter.TranslucentOnly)
                return false;
            if (_shadowIndirectDrawCount == 0)
            {
                _shadowIndirectUsed = true;
                return true;
            }
            if (_shadowIndirectAabbs.Count != _shadowIndirectCmds.Count
                || _shadowIndirectEntities.Count != _shadowIndirectCmds.Count)
                return DrawShadowMapIndirect(cmd, push);

            EnsurePointFaceFrustum(push);
            EnsureShadowCasterBvh(registry);

            int n = _shadowIndirectCmds.Count;
            if (_shadowFaceCmdCursor + n > _shadowFaceCmdCapacity || _shadowFaceCmdBuffer == null)
                return false;

            bool useBvh = !_shadowCasterBvh.IsEmpty;
            if (useBvh)
            {
                _shadowCasterBvhCandidates.Clear();
                _shadowCasterBvh.GatherInFrustum(_shadowFrustum, _shadowCasterBvhCandidates);
                _shadowBvhVisibleSet.Clear();
                for (int i = 0; i < _shadowCasterBvhCandidates.Count; i++)
                    _shadowBvhVisibleSet.Add(_shadowCasterBvhCandidates[i]);
            }

            _shadowFaceCmds.Clear();
            int visible = 0;
            Vector3 cam = _rt.CurrentCamPos;
            bool filterStatic = _pointShadowCasterFilter == PointShadowCasterFilter.StaticOpaque;
            bool filterDynamic = _pointShadowCasterFilter == PointShadowCasterFilter.DynamicOpaque;
            for (int i = 0; i < n; i++)
            {
                var command = _shadowIndirectCmds[i];
                var aabb = _shadowIndirectAabbs[i];
                int entity = _shadowIndirectEntities[i];

                if (filterStatic || filterDynamic)
                {
                    bool isStatic = registry.Renderables[entity].MovementType != MovementType.Dynamic;
                    if (filterStatic && !isStatic)
                    {
                        command.InstanceCount = 0;
                        _shadowFaceCmds.Add(command);
                        continue;
                    }
                    if (filterDynamic && isStatic)
                    {
                        command.InstanceCount = 0;
                        _shadowFaceCmds.Add(command);
                        continue;
                    }
                }

                bool inView = useBvh
                    ? _shadowBvhVisibleSet.Contains(entity)
                    : _shadowFrustum.Intersects(aabb);

                if (inView && _sunShadowMaskBake && SunShadowMaskSkipVolume(aabb))
                    inView = false;

                // The baked sun map must include static casters the camera is not near yet.
                if (inView && push.LightType == 1 && !_sunShadowMaskBake)
                {
                    float dx = aabb.Max.X - aabb.Min.X;
                    float dy = aabb.Max.Y - aabb.Min.Y;
                    float dz = aabb.Max.Z - aabb.Min.Z;
                    float extent = Math.Max(dx, Math.Max(dy, dz));
                    Vector3 center = (aabb.Min + aabb.Max) * 0.5f;
                    float distSq = (center - cam).LengthSquared;
                    if (extent < 0.4f && distSq > 80f * 80f)
                        inView = false;
                }

                if (!inView)
                    command.InstanceCount = 0;
                else
                    visible++;
                _shadowFaceCmds.Add(command);
            }

            if (visible == 0)
            {
                _shadowIndirectUsed = true;
                return true;
            }

            int cursor = _shadowFaceCmdCursor;
            _shadowFaceCmdCursor += n;
            ulong byteOffset = (ulong)cursor * (ulong)sizeof(DrawIndexedIndirectCommand);
            ulong bytes = (ulong)n * (ulong)sizeof(DrawIndexedIndirectCommand);
            var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_shadowFaceCmds);
            fixed (DrawIndexedIndirectCommand* p = span)
                _shadowFaceCmdBuffer.Write(byteOffset, p, bytes);

            if (!TryRecordShadowIndirectNative(cmd, push.View, push.Proj, push.LightPos, push.FarPlane, push.LightType, default, _shadowFaceCmdBuffer, (uint)byteOffset))
                return false;
            _shadowIndirectUsed = true;
            return true;
        }

        private bool DrawShadowMapIndirect(CommandBuffer cmd, in ShadowPushConstants push, Vector3 faceDir = default)
        {
            if (!_shadowIndirectReady || _rainHeightCaptureAllOpaque)
                return false;
            if (_pointShadowCasterFilter == PointShadowCasterFilter.TranslucentOnly)
                return false;
            if (_shadowIndirectDrawCount == 0)
            {
                _shadowIndirectUsed = true;
                return true;
            }
            if (!TryRecordShadowIndirectNative(cmd, push.View, push.Proj, push.LightPos, push.FarPlane, push.LightType, faceDir, null, 0))
                return false;
            _shadowIndirectUsed = true;
            return true;
        }

        private unsafe bool TryRecordShadowIndirectNative(CommandBuffer cmd, Matrix4 view, Matrix4 proj, Vector3 lightPos, float farPlane, int lightType, Vector3 faceDir, Virtual3D.Graphics.GPUBuffer? indirectOverride, uint indirectOffset)
        {
            int frame = _frameIndex;
            var instanceBuffer = _shadowIndirectInstanceBuffers[frame];
            var indirectBuffer = indirectOverride ?? _shadowIndirectCmdBuffers[frame];
            if (instanceBuffer == null || indirectBuffer == null || _globalIndexBuffer == null)
                return false;

            uint pushSize = (uint)sizeof(ShadowIndirectPush);
            if (pushSize == 0 || pushSize > 160)
                return false;

            var pass = new VirtualRenderNative.ShadowIndirectPass
            {
                Cmd = (ulong)cmd.Handle,
                Pipeline = (ulong)_shadowIndirectPipeline.Handle,
                PipelineLayout = (ulong)(long)_halShadowIndirectPipeline.NativeLayoutHandle,
                DescriptorSet = (ulong)_shadowIndirectSets[frame].Handle,
                IndexBuffer = (ulong)(long)_globalIndexBuffer.NativeHandle,
                IndirectBuffer = (ulong)(long)indirectBuffer.NativeHandle,
                DrawCount = (uint)_shadowIndirectDrawCount,
                DrawStride = (uint)sizeof(DrawIndexedIndirectCommand),
                PushSize = pushSize,
                IndirectOffset = indirectOffset
            };

            var constants = new ShadowIndirectPush
            {
                View = view,
                Proj = proj,
                LightPos = lightPos,
                FarPlane = farPlane,
                LightType = lightType
            };
            CopyMatrix4(constants.View, pass.Push);
            CopyMatrix4(constants.Proj, pass.Push + 16);
            pass.Push[32] = constants.LightPos.X;
            pass.Push[33] = constants.LightPos.Y;
            pass.Push[34] = constants.LightPos.Z;
            pass.Push[35] = constants.FarPlane;
            uint* ints = (uint*)(pass.Push + 36);
            ints[0] = (uint)constants.LightType;
            pass.Push[37] = faceDir.X;
            pass.Push[38] = faceDir.Y;
            pass.Push[39] = faceDir.Z;

            if (!VirtualRenderNative.RecordShadowIndirect(ref pass))
            {
                VirtualRenderNative.DisablePass(VirtualRenderNative.PassShadow);
                _shadowIndirectReady = false;
                return false;
            }
            Hal(cmd).InvalidateGraphicsBindings();
            return true;
        }

        private unsafe bool TryRecordClusterNative(CommandBuffer cmd, int frameIdx, in ClusterPushConstants push)
        {
            if (!VirtualRenderNative.UsesNative(VirtualRenderNative.PassCluster))
                return false;
            if (_halClusterGenPipeline == null || _halClusterCullPipeline == null)
                return false;
            if (_clusterGenPipeline.Handle == 0 || _clusterCullPipeline.Handle == 0)
                return false;
            var grid = push.GridSize.X > 0 && push.GridSize.Y > 0 && push.GridSize.Z > 0
                ? push.GridSize
                : _gridSize;
            if (_globalCounterBuffers[frameIdx] == null || grid.X <= 0 || grid.Y <= 0 || grid.Z <= 0)
                return false;

            uint pushSize = (uint)sizeof(ClusterPushConstants);
            if (pushSize == 0 || pushSize > 256)
                return false;

            var pass = new VirtualRenderNative.ClusterComputePass
            {
                Cmd = (ulong)cmd.Handle,
                GenPipeline = (ulong)_clusterGenPipeline.Handle,
                CullPipeline = (ulong)_clusterCullPipeline.Handle,
                GenLayout = (ulong)(long)_halClusterGenPipeline.NativeLayoutHandle,
                CullLayout = (ulong)(long)_halClusterCullPipeline.NativeLayoutHandle,
                DescriptorSet = _clusterDescriptorSets[frameIdx].Handle,
                CounterBuffer = (ulong)(long)_globalCounterBuffers[frameIdx]!.NativeHandle,
                GridX = (uint)grid.X,
                GridY = (uint)grid.Y,
                GridZ = (uint)grid.Z,
                PushSize = pushSize
            };
            if (pass.DescriptorSet == 0 || pass.CounterBuffer == 0)
                return false;

            ClusterPushConstants constants = push;
            byte* src = (byte*)&constants;
            byte* dst = (byte*)pass.Push;
            for (uint i = 0; i < pushSize; i++)
                dst[i] = src[i];

            if (!VirtualRenderNative.RecordClusterCompute(ref pass))
            {
                VirtualRenderNative.DisablePass(VirtualRenderNative.PassCluster);
                return false;
            }
            return true;
        }

        private unsafe bool TryRecordWaterNative(CommandBuffer cmd, Matrix4 view, Matrix4 vulkanProj)
        {
            if (!VirtualRenderNative.UsesNative(VirtualRenderNative.PassWater))
                return false;
            if (_waterPipeline.Handle == 0 || _waterLayout.Handle == 0 || _waterScratch.Count == 0)
                return false;

            Vector3 camPos = view.Inverted().ExtractTranslation();
            float time = (float)(DateTime.UtcNow.TimeOfDay.TotalSeconds % 1000.0);
            bool hasEnv = Renderer.PrefilterMap?.VulkanTexture != null
                || Renderer.EnvironmentMap?.VulkanTexture != null;
            Matrix4 viewProj = view * vulkanProj;
            Matrix4 reflectViewProj = _waterReflectView * vulkanProj;

            int count = 0;
            for (int i = 0; i < _waterScratch.Count; i++)
            {
                if (_waterScratch[i].Mesh != null && _waterScratch[i].Owner != null)
                    count++;
            }
            if (count == 0)
                return true;

            var draws = stackalloc VirtualRenderNative.WaterDraw[count];
            int di = 0;
            for (int i = 0; i < _waterScratch.Count; i++)
            {
                var water = _waterScratch[i];
                if (water.Mesh == null || water.Owner == null)
                    continue;
                var mat = water.Material;
                if (mat?.NormalMap != null)
                    _rt.GetOrImportTexture(mat.NormalMap);

                Vector4 albedo = mat?.AlbedoColor ?? new Vector4(0.05f, 0.15f, 0.25f, 1f);
                float uvScale = mat != null
                    ? Math.Max(mat.WorldUvScale1.X, 0.02f)
                    : 0.12f;
                albedo.W = uvScale;

                var push = new WaterPushConstants
                {
                    Model = water.Owner.WorldMatrix,
                    ViewProj = viewProj,
                    ReflectViewProj = reflectViewProj,
                    CamPosTime = new Vector4(camPos, mat?.Time ?? time),
                    Albedo = albedo,
                    Params = new Vector4(
                        mat?.Metallic ?? 0.05f,
                        mat?.Roughness ?? 0.12f,
                        Math.Max(mat?.RefractionStrength ?? 0.12f, 0.04f),
                        Math.Max(mat?.DepthFade ?? 0.55f, 0.2f)),
                    AbsorptionEnv = new Vector4(
                        mat?.AbsorptionColor.X ?? 0.03f,
                        mat?.AbsorptionColor.Y ?? 0.12f,
                        mat?.AbsorptionColor.Z ?? 0.20f,
                        hasEnv ? 1f : 0f)
                };

                var meshResource = _rt.GetOrImportMesh(water.Mesh);
                if (meshResource.IndexCount == 0)
                    continue;

                draws[di].VertexBuffer = (ulong)(long)HalBuffer(meshResource.VertexBuffer, Virtual3D.Graphics.GPUBufferUsage.Vertex).NativeHandle;
                draws[di].IndexBuffer = (ulong)(long)HalBuffer(meshResource.IndexBuffer, Virtual3D.Graphics.GPUBufferUsage.Index).NativeHandle;
                draws[di].IndexCount = meshResource.IndexCount;
                draws[di].FirstIndex = 0;
                byte* src = (byte*)&push;
                byte* dst = (byte*)draws[di].Push;
                uint pushBytes = (uint)sizeof(WaterPushConstants);
                for (uint b = 0; b < pushBytes && b < 256; b++)
                    dst[b] = src[b];
                di++;
            }
            // No drawable water this frame (e.g. mesh still importing). Fall through to
            // the C# path — returning true here used to skip water entirely (black water).
            if (di == 0)
                return false;

            var pass = new VirtualRenderNative.WaterPass
            {
                Cmd = (ulong)cmd.Handle,
                Pipeline = (ulong)_waterPipeline.Handle,
                PipelineLayout = (ulong)_waterLayout.Handle,
                DescriptorSet = _waterSets[_frameIndex].Handle,
                ColorView = _rt.RenderColorView.Handle,
                LinearDepthView = HalImageView(GBuffer.LinearDepthView).Handle,
                DepthView = HalImageView(GBuffer.DepthView).Handle,
                Width = (uint)_rt.RenderWidth,
                Height = (uint)_rt.RenderHeight,
                DynamicDepthCull = _rt.Context.SupportsExtendedDynamicState ? 1u : 0u,
                DrawCount = (uint)di,
                Draws = (nint)draws
            };
            if (pass.DescriptorSet == 0 || pass.ColorView == 0 || pass.LinearDepthView == 0 || pass.DepthView == 0)
                return false;

            if (!VirtualRenderNative.RecordWater(ref pass))
            {
                VirtualRenderNative.DisablePass(VirtualRenderNative.PassWater);
                return false;
            }
            Hal(cmd).InvalidateGraphicsBindings();
            return true;
        }

        private unsafe bool TryRecordHiZNative(CommandBuffer cmd)
        {
            if (!VirtualRenderNative.UsesNative(VirtualRenderNative.PassHiZ))
                return false;
            if (_halHiZPipeline == null || _hiZPipeline.Handle == 0)
                return false;

            uint mipLevels = _rt.MainLinearDepthMipLevels;
            if (mipLevels < 2 || mipLevels > 17)
                return false;
            if (_rt.MainLinearDepthImage.Handle == 0 || _rt.RenderWidth <= 0 || _rt.RenderHeight <= 0)
                return false;

            uint steps = mipLevels - 1;
            var pass = new VirtualRenderNative.HiZPass
            {
                Cmd = (ulong)cmd.Handle,
                Pipeline = (ulong)_hiZPipeline.Handle,
                PipelineLayout = (ulong)(long)_halHiZPipeline.NativeLayoutHandle,
                DepthImage = _rt.MainLinearDepthImage.Handle,
                Width = (uint)_rt.RenderWidth,
                Height = (uint)_rt.RenderHeight,
                MipLevels = mipLevels
            };
            if (pass.PipelineLayout == 0)
                return false;

            for (uint i = 0; i < steps; i++)
            {
                ulong set = _hiZDescriptorSets[i].Handle;
                if (set == 0)
                    return false;
                pass.DescriptorSets[i] = set;
            }

            if (!VirtualRenderNative.RecordHiZ(ref pass))
            {
                VirtualRenderNative.DisablePass(VirtualRenderNative.PassHiZ);
                return false;
            }
            return true;
        }
    }
}
