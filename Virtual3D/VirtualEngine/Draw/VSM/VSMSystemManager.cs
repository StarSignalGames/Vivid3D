using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;

namespace Virtual3D.Draw.VSM
{
    /// <summary>
    /// Multi-light virtual shadow clipmaps. Pages are allocated and culled on the GPU.
    /// Cached static pages receive no geometry. Dynamic meshes draw only into pages they invalidate.
    /// </summary>
    public unsafe sealed class VSMSystemManager
    {
        public CommandBuffer ActiveCommand;
        public Silk.NET.Vulkan.Buffer IndexBuffer;
        public int FrameSlot;
        /// <summary>Camera Flux cut changed. Static pages must redraw or they keep the old silhouette.</summary>
        public bool ForceFluxPageRebuild;
        /// <summary>
        /// After the instance upload, build the camera Flux cut and return the index buffer
        /// that holds the mesh indices plus that cut. Null keeps the mesh buffer.
        /// </summary>
        public Func<CommandBuffer, VulkanBuffer, int, VulkanBuffer, int, Silk.NET.Vulkan.Buffer?>? BindFluxShadowIndices;
        /// <summary>View Flux state (fluxWins). The cull skips the full mesh when the view kept the cut.</summary>
        public VulkanBuffer? FluxRangeBuffer;
        public bool FluxRangesActive;
        /// <summary>Caster boxes whose Flux cut changed. Allocate redraws only the pages they cover.</summary>
        public VulkanBuffer? FluxLodDirty;
        /// <summary>The camera moved or a caster left the view. Do not full-wipe; allocate reads <see cref="FluxLodDirty"/>.</summary>
        public bool FluxLodRefresh;
        /// <summary>Writes mesh-task args before the atlas render pass.</summary>
        public Action<CommandBuffer, List<VSMDirectionalLight>>? PrepareFluxPageDraws;
        /// <summary>Draws the view's clusters into this light's static and dynamic pages.</summary>
        public Action<CommandBuffer, VSMDirectionalLight>? DrawFluxPageClusters;
        private VulkanBuffer? _emptyFluxRanges;
        private VulkanBuffer? _emptyFluxDirty;

        private readonly Vk _vk;
        private readonly Device _device;
        private readonly PhysicalDevice _physical;
        private readonly VulkanRTContext _ctx;
        private readonly VSMPagePool _pool = new();
        private readonly VSMComputeCuller _culler;
        private readonly Dictionary<int, VSMContext> _lights = new();
        private readonly VulkanBuffer?[] _staticInstances = new VulkanBuffer[VSMLimits.Frames];
        private readonly VulkanBuffer?[] _dynamicInstances = new VulkanBuffer[VSMLimits.Frames];
        private readonly VulkanBuffer?[] _dirtyVolumes = new VulkanBuffer[VSMLimits.Frames];
        private readonly List<VSMInstanceGpu> _prevStatic = new();
        private readonly List<VSMInstanceGpu> _prevDynamic = new();
        private readonly List<VSMInstanceGpu> _dirtyList = new();
        private bool _gpuReady;
        private bool _depthReady;
        private Pipeline _depthPipeline;
        private Pipeline _clearPipeline;
        private PipelineLayout _depthLayout;
        private DescriptorSetLayout _depthSetLayout;
        private DescriptorPool _depthPool;
        private readonly DescriptorSet[] _staticDepthSets = new DescriptorSet[VSMLimits.Frames * 16];
        private readonly DescriptorSet[] _dynamicDepthSets = new DescriptorSet[VSMLimits.Frames * 16];
        private ulong _staticHash;
        private ulong _dynamicHash;
        private DescriptorSet _lightingSet;

        public VSMSystemManager(Vk vk, Device device, PhysicalDevice physical, VulkanRTContext ctx)
        {
            _vk = vk;
            _device = device;
            _physical = physical;
            _ctx = ctx;
            _culler = new VSMComputeCuller(vk, device);
        }

        public void UpdateAndRender(IReadOnlyList<DirectionalLightData> lights, IReadOnlyList<VSMSceneObject> sceneObjects, Vector3 camera)
        {
            if (ActiveCommand.Handle == 0 || IndexBuffer.Handle == 0 || lights == null || sceneObjects == null)
                return;

            ulong staticHash = 14695981039346656037ul;
            ulong dynamicHash = 14695981039346656037ul;
            int staticCount = 0;
            int dynamicCount = 0;
            for (int i = 0; i < sceneObjects.Count; i++)
            {
                var obj = sceneObjects[i];
                if (obj.IsDynamic)
                {
                    dynamicCount++;
                    dynamicHash = Mix(dynamicHash, obj);
                }
                else
                {
                    staticCount++;
                    staticHash = Mix(staticHash, obj);
                }
            }

            bool staticChanged = staticHash != _staticHash;
            bool dynamicMoved = dynamicHash != _dynamicHash;
            EnsureGpu();
            var active = new List<VSMDirectionalLight>(lights.Count);
            for (int i = 0; i < lights.Count; i++)
            {
                var data = lights[i];
                if (data.LightId < 0 || data.LightId >= 16)
                    continue;
                if (!_lights.TryGetValue(data.LightId, out var context))
                {
                    context = new VSMContext(data.LightId);
                    _lights.Add(data.LightId, context);
                }
                context.Light.Frame = FrameSlot;
                context.Light.SetQuality(data.Quality);
                context.Light.Smooth = data.Smooth;
                context.Light.SoftQuality = data.SoftQuality;
                context.Light.ShadowBias = data.ShadowBias > 1e-6f ? data.ShadowBias : 0.005f;
                context.Light.FluxErrorPerMeter = data.FluxErrorPerMeter;
                bool needPages = context.Light.Prepare(data.Orientation, camera, staticChanged, dynamicMoved);
                // Lighting samples the atlas with the baked basis so a newer gizmo pose cannot
                // fight stale page depths mid-drag (that was the rotate flicker).
                WriteAt(_pool.LightingLights, data.LightId * Marshal.SizeOf<VSMLightGpu>(), context.Light.ToGpuBaked());
                // A camera move that does not scroll the window leaves cached pages alone.
                if (needPages || ForceFluxPageRebuild || FluxLodRefresh)
                    active.Add(context.Light);
            }

            if (active.Count == 0)
                return;

            foreach (var light in active)
            {
                if (light.PageTable == null)
                    light.CreateBuffers(_vk, _device, _physical);
            }
            var staticCpu = new VSMInstanceGpu[Math.Max(staticCount, 1)];
            var dynamicCpu = new VSMInstanceGpu[Math.Max(dynamicCount, 1)];
            int s = 0, d = 0;
            for (int i = 0; i < sceneObjects.Count; i++)
            {
                var obj = sceneObjects[i];
                var gpu = Pack(obj);
                if (obj.IsDynamic)
                    dynamicCpu[d++] = gpu;
                else if (s < staticCpu.Length)
                    staticCpu[s++] = gpu;
            }
            VSMDirectionalLight.Write(_staticInstances[FrameSlot]!, staticCpu);
            VSMDirectionalLight.Write(_dynamicInstances[FrameSlot]!, dynamicCpu);
            bool dirtyOverflow = BuildDirtyVolumes(staticCpu, staticCount, dynamicCpu, dynamicCount, staticChanged);
            bool redraw = false;
            for (int i = 0; i < active.Count; i++)
            {
                if (active[i].RedrawPages || active[i].DepthShifted || !active[i].Allocated)
                    redraw = true;
            }
            if (ForceFluxPageRebuild || FluxLodRefresh)
                redraw = true;
            if (!redraw && (_dirtyList.Count == 0 || dirtyOverflow))
            {
                _staticHash = staticHash;
                _dynamicHash = dynamicHash;
                return;
            }
            if (_dirtyList.Count > 0)
                VSMDirectionalLight.Write(_dirtyVolumes[FrameSlot]!, _dirtyList.ToArray());

            var cmd = ActiveCommand;
            foreach (var light in active)
            {
                VSMDirectionalLight.Write(light.Requests!, light.RequestsCpu);
                // Scroll: re-home physical pages onto the new toroidal slots before allocate
                // so forceStatic stays 0 and only edge misses clear+redraw.
                if (light.NeedsScrollRemap)
                    light.RemapPageTableToRequests(_pool);
                Zero(light.Counters!);
            }
            Barrier(cmd, PipelineStageFlags.HostBit | PipelineStageFlags.ComputeShaderBit, PipelineStageFlags.ComputeShaderBit,
                AccessFlags.HostWriteBit | AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);
            if (BindFluxShadowIndices != null)
            {
                try
                {
                    var fluxIndices = BindFluxShadowIndices(cmd, _staticInstances[FrameSlot]!, staticCount, _dynamicInstances[FrameSlot]!, dynamicCount);
                    if (fluxIndices.HasValue && fluxIndices.Value.Handle != 0)
                        IndexBuffer = fluxIndices.Value;
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[VSM] Flux shadow indices skipped: " + ex.Message);
                }
                Barrier(cmd, PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.TransferBit, PipelineStageFlags.ComputeShaderBit,
                    AccessFlags.ShaderWriteBit | AccessFlags.TransferWriteBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);
            }

            foreach (var light in active)
            {
                // dirtyOverflow clears the volume list — must force a full rebuild or
                // static moves that dirty too many pages leave the atlas unchanged.
                uint force = (light.ForcePageRebuild || dirtyOverflow || ForceFluxPageRebuild) ? 1u : 0u;
                uint dirtyCount = force != 0 ? 0u : (uint)_dirtyList.Count;
                _culler.Allocate(cmd, light, _pool, _dynamicInstances[FrameSlot]!, _dirtyVolumes[FrameSlot]!, FluxLodDirty ?? EmptyFluxDirty(), (uint)dynamicCount, dynamicMoved ? 1u : 0u, force, dirtyCount);
                Barrier(cmd, PipelineStageFlags.ComputeShaderBit, PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);
                var ranges = FluxRangesActive && FluxRangeBuffer != null ? FluxRangeBuffer : EmptyFluxRanges();
                uint useRanges = FluxRangesActive && FluxRangeBuffer != null ? 1u : 0u;
                if (staticCount > 0)
                {
                    _culler.Cull(cmd, light, _pool, _staticInstances[FrameSlot]!, (uint)staticCount, false, 3u, 3u, ranges, 0, useRanges);
                    Barrier(cmd, PipelineStageFlags.ComputeShaderBit, PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);
                    _culler.Cull(cmd, light, _pool, _staticInstances[FrameSlot]!, (uint)staticCount, false, 0u, 2u, ranges, 0, useRanges);
                }
                if (dynamicCount > 0)
                    _culler.Cull(cmd, light, _pool, _dynamicInstances[FrameSlot]!, (uint)dynamicCount, true, 0u, 3u, ranges, (uint)staticCount, useRanges);
                light.Allocated = true;
                Barrier(cmd, PipelineStageFlags.ComputeShaderBit, PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);
            }

            PrepareFluxPageDraws?.Invoke(cmd, active);
            Barrier(cmd, PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.TransferBit, PipelineStageFlags.DrawIndirectBit | PipelineStageFlags.VertexShaderBit | PipelineStageFlags.VertexInputBit,
                AccessFlags.ShaderWriteBit | AccessFlags.TransferWriteBit, AccessFlags.IndirectCommandReadBit | AccessFlags.ShaderReadBit | AccessFlags.IndexReadBit);
            DrawPages(cmd, active);
            // Late fragment tests only support depth/stencil attachment access — not SHADER_READ.
            Barrier(cmd, PipelineStageFlags.LateFragmentTestsBit, PipelineStageFlags.ComputeShaderBit,
                AccessFlags.DepthStencilAttachmentWriteBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);
            foreach (var light in active)
                _culler.FinalizePages(cmd, light, _pool);
            Barrier(cmd, PipelineStageFlags.ComputeShaderBit, PipelineStageFlags.TransferBit, AccessFlags.ShaderWriteBit, AccessFlags.TransferReadBit);
            foreach (var light in active)
            {
                var region = new BufferCopy
                {
                    Size = (ulong)(VSMLimits.PagesPerLight * 16),
                    DstOffset = (ulong)(light.LightId * VSMLimits.PagesPerLight * 16)
                };
                var src = light.PageTable!.Buffer;
                var dst = _pool.LightingPages.Buffer;
                _vk.CmdCopyBuffer(cmd, src, dst, 1, &region);
                // Publish sample basis only after this frame's page draws. Never CommitBake
                // from Prepare alone — that left lighting on a new origin with empty fine pages.
                light.CommitBake();
                WriteAt(_pool.LightingLights, light.LightId * Marshal.SizeOf<VSMLightGpu>(), light.ToGpuBaked());
            }
            Barrier(cmd, PipelineStageFlags.TransferBit | PipelineStageFlags.HostBit, PipelineStageFlags.FragmentShaderBit,
                AccessFlags.TransferWriteBit | AccessFlags.HostWriteBit, AccessFlags.ShaderReadBit);
            if (_pool.Layout != ImageLayout.ShaderReadOnlyOptimal)
            {
                Transition(cmd, _pool.Layout, ImageLayout.ShaderReadOnlyOptimal);
                _pool.Layout = ImageLayout.ShaderReadOnlyOptimal;
            }
            _staticHash = staticHash;
            _dynamicHash = dynamicHash;
            _prevStatic.Clear();
            for (int i = 0; i < staticCount; i++)
                _prevStatic.Add(staticCpu[i]);
            _prevDynamic.Clear();
            for (int i = 0; i < dynamicCount; i++)
                _prevDynamic.Add(dynamicCpu[i]);
        }

        public void WriteLightingDescriptors(DescriptorSet set)
        {
            if (!_gpuReady || set.Handle == 0 || set.Handle == _lightingSet.Handle)
                return;
            var image = new DescriptorImageInfo
            {
                Sampler = _pool.Sampler,
                ImageView = _pool.AtlasView,
                ImageLayout = ImageLayout.ShaderReadOnlyOptimal
            };
            var pages = Info(_pool.LightingPages);
            var lights = Info(_pool.LightingLights);
            var writes = stackalloc WriteDescriptorSet[5];
            writes[0] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = set,
                DstBinding = 12,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &image
            };
            writes[1] = BufferWrite(set, 13, &pages);
            writes[2] = BufferWrite(set, 14, &lights);
            writes[3] = BufferWrite(set, 15, &pages);
            writes[4] = BufferWrite(set, 16, &lights);
            _vk.UpdateDescriptorSets(_device, 5, writes, 0, null);
            _lightingSet = set;
        }

        private void DrawPages(CommandBuffer cmd, List<VSMDirectionalLight> active)
        {
            EnsureDepth();
            if (!_pool.Cleared)
            {
                Transition(cmd, ImageLayout.Undefined, ImageLayout.DepthStencilAttachmentOptimal);
                _pool.Layout = ImageLayout.DepthStencilAttachmentOptimal;
                RenderAtlas(cmd, AttachmentLoadOp.Clear, active, clearOnly: true);
                _pool.Cleared = true;
            }
            if (_pool.Layout != ImageLayout.DepthStencilAttachmentOptimal)
            {
                Transition(cmd, _pool.Layout, ImageLayout.DepthStencilAttachmentOptimal);
                _pool.Layout = ImageLayout.DepthStencilAttachmentOptimal;
            }
            foreach (var light in active)
            {
                int depthSlot = FrameSlot * 16 + light.LightId;
                WriteDepthSet(_staticDepthSets[depthSlot], light, _staticInstances[FrameSlot]!, light.StaticRefs!);
                WriteDepthSet(_dynamicDepthSets[depthSlot], light, _dynamicInstances[FrameSlot]!, light.DynamicRefs!);
            }
            RenderAtlas(cmd, AttachmentLoadOp.Load, active, clearOnly: false);
        }

        private void RenderAtlas(CommandBuffer cmd, AttachmentLoadOp load, List<VSMDirectionalLight> active, bool clearOnly)
        {
            var attachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = _pool.AtlasView,
                ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
                LoadOp = load,
                StoreOp = AttachmentStoreOp.Store,
                ClearValue = new ClearValue { DepthStencil = new ClearDepthStencilValue(1f, 0) }
            };
            uint w = (uint)(VSMLimits.AtlasPagesX * VSMLimits.PageResolution);
            uint h = (uint)(VSMLimits.AtlasPagesY * VSMLimits.PageResolution);
            var rendering = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D(w, h)),
                LayerCount = 1,
                PDepthAttachment = &attachment
            };
            _vk.CmdBeginRendering(cmd, &rendering);
            if (!clearOnly)
            {
                var viewport = new Viewport(0, 0, w, h, 0f, 1f);
                var scissor = new Rect2D(new Offset2D(0, 0), new Extent2D(w, h));
                _vk.CmdSetViewport(cmd, 0, 1, &viewport);
                _vk.CmdSetScissor(cmd, 0, 1, &scissor);
                _vk.CmdBindIndexBuffer(cmd, IndexBuffer, 0, IndexType.Uint32);
                foreach (var light in active)
                {
                    var staticSet = _staticDepthSets[FrameSlot * 16 + light.LightId];
                    _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _depthLayout, 0, 1, &staticSet, 0, null);
                    var clearPush = DepthPush(light, 0);
                    _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _clearPipeline);
                    _vk.CmdPushConstants(cmd, _depthLayout, ShaderStageFlags.VertexBit, 0, (uint)sizeof(VSMDepthPush), &clearPush);
                    _vk.CmdSetDepthBias(cmd, 0f, 0f, 0f);
                    _vk.CmdDrawIndirectCount(cmd, light.ClearCommands!.Buffer, 0, light.Counters!.Buffer, 0, 256, 16);
                    _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _depthPipeline);
                    var drawPush = DepthPush(light, 1);
                    _vk.CmdPushConstants(cmd, _depthLayout, ShaderStageFlags.VertexBit, 0, (uint)sizeof(VSMDepthPush), &drawPush);
                    _vk.CmdSetDepthBias(cmd, 1.5f, 0f, 2.5f);
                    _vk.CmdDrawIndexedIndirectCount(cmd, light.StaticCommands!.Buffer, 0, light.Counters!.Buffer, 8, VSMLimits.MaxCommands, 20);
                    var dynamicSet = _dynamicDepthSets[FrameSlot * 16 + light.LightId];
                    _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _depthLayout, 0, 1, &dynamicSet, 0, null);
                    _vk.CmdDrawIndexedIndirectCount(cmd, light.DynamicCommands!.Buffer, 0, light.Counters!.Buffer, 12, VSMLimits.MaxCommands, 20);
                    DrawFluxPageClusters?.Invoke(cmd, light);
                }
            }
            _vk.CmdEndRendering(cmd);
        }

        private void WriteDepthSet(DescriptorSet set, VSMDirectionalLight light, VulkanBuffer packed, VulkanBuffer refs)
        {
            var infos = stackalloc DescriptorBufferInfo[4];
            infos[0] = Info(packed);
            infos[1] = Info(refs);
            infos[2] = Info(light.PageTable!);
            infos[3] = Info(light.Requests!);
            var writes = stackalloc WriteDescriptorSet[4];
            for (uint i = 0; i < 4; i++)
                writes[i] = BufferWrite(set, i, &infos[i]);
            _vk.UpdateDescriptorSets(_device, 4, writes, 0, null);
        }

        private static VSMDepthPush DepthPush(VSMDirectionalLight light, uint pass)
        {
            return new VSMDepthPush
            {
                Orientation = new Vector4(light.Orientation, 0f),
                Right = new Vector4(light.Right, 0f),
                Up = new Vector4(light.Up, 0f),
                Depth = new Vector4(light.OriginD, light.DepthRange, light.CenterR, light.CenterU),
                Pass = pass
            };
        }

        private bool BuildDirtyVolumes(VSMInstanceGpu[] staticCpu, int staticCount, VSMInstanceGpu[] dynamicCpu, int dynamicCount, bool staticChanged)
        {
            _dirtyList.Clear();
            for (int i = 0; i < dynamicCount; i++)
                _dirtyList.Add(dynamicCpu[i]);
            for (int i = 0; i < _prevDynamic.Count; i++)
                _dirtyList.Add(_prevDynamic[i]);
            if (staticChanged)
            {
                for (int i = 0; i < _prevStatic.Count; i++)
                {
                    if (!MatchesAny(staticCpu, staticCount, _prevStatic[i]))
                        _dirtyList.Add(_prevStatic[i]);
                }
                for (int i = 0; i < staticCount; i++)
                {
                    if (!MatchesList(_prevStatic, staticCpu[i]))
                        _dirtyList.Add(staticCpu[i]);
                }
            }
            if (_dirtyList.Count <= 1024)
                return false;
            _dirtyList.Clear();
            return true;
        }

        private static bool MatchesAny(VSMInstanceGpu[] items, int count, in VSMInstanceGpu needle)
        {
            for (int i = 0; i < count; i++)
            {
                if (SameCaster(items[i], needle))
                    return true;
            }
            return false;
        }

        private static bool MatchesList(List<VSMInstanceGpu> items, in VSMInstanceGpu needle)
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (SameCaster(items[i], needle))
                    return true;
            }
            return false;
        }

        private static bool SameCaster(in VSMInstanceGpu a, in VSMInstanceGpu b)
        {
            if (a.VertexAddress != b.VertexAddress || a.FirstIndex != b.FirstIndex || a.IndexCount != b.IndexCount)
                return false;
            return Near(a.BoundsMin, b.BoundsMin) && Near(a.BoundsMax, b.BoundsMax);
        }

        private static bool Near(Vector4 a, Vector4 b)
        {
            return MathF.Abs(a.X - b.X) < 0.02f
                && MathF.Abs(a.Y - b.Y) < 0.02f
                && MathF.Abs(a.Z - b.Z) < 0.02f;
        }

        private void EnsureGpu()
        {
            if (_gpuReady)
                return;
            _pool.Create(_vk, _device, _physical, _ctx);
            ulong instances = (ulong)VSMLimits.MaxInstances * (ulong)Marshal.SizeOf<VSMInstanceGpu>();
            for (int frame = 0; frame < VSMLimits.Frames; frame++)
            {
                _staticInstances[frame] = Host(instances);
                _dynamicInstances[frame] = Host(instances);
                _dirtyVolumes[frame] = Host((ulong)1024 * (ulong)Marshal.SizeOf<VSMInstanceGpu>());
            }
            _emptyFluxRanges = Host(32);
            _gpuReady = true;
        }

        private VulkanBuffer EmptyFluxRanges()
        {
            if (_emptyFluxRanges == null)
                _emptyFluxRanges = Host(32);
            return _emptyFluxRanges;
        }

        private VulkanBuffer EmptyFluxDirty()
        {
            if (_emptyFluxDirty == null)
            {
                _emptyFluxDirty = Host(16);
                Zero(_emptyFluxDirty);
            }
            return _emptyFluxDirty;
        }

        private void EnsureDepth()
        {
            if (_depthReady)
                return;
            VSMShaders.CompileAll();
            var bindings = stackalloc DescriptorSetLayoutBinding[4];
            for (uint i = 0; i < 4; i++)
            {
                bindings[i] = new DescriptorSetLayoutBinding
                {
                    Binding = i,
                    DescriptorType = DescriptorType.StorageBuffer,
                    DescriptorCount = 1,
                    StageFlags = ShaderStageFlags.VertexBit
                };
            }
            var layoutInfo = new DescriptorSetLayoutCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount = 4,
                PBindings = bindings
            };
            _vk.CreateDescriptorSetLayout(_device, &layoutInfo, null, out _depthSetLayout);
            const int depthSets = VSMLimits.Frames * 16 * 2;
            var poolSize = new DescriptorPoolSize { Type = DescriptorType.StorageBuffer, DescriptorCount = (uint)(depthSets * 4) };
            var poolInfo = new DescriptorPoolCreateInfo
            {
                SType = StructureType.DescriptorPoolCreateInfo,
                MaxSets = (uint)depthSets,
                PoolSizeCount = 1,
                PPoolSizes = &poolSize
            };
            _vk.CreateDescriptorPool(_device, &poolInfo, null, out _depthPool);
            var layouts = stackalloc DescriptorSetLayout[depthSets];
            for (int i = 0; i < depthSets; i++)
                layouts[i] = _depthSetLayout;
            var alloc = new DescriptorSetAllocateInfo
            {
                SType = StructureType.DescriptorSetAllocateInfo,
                DescriptorPool = _depthPool,
                DescriptorSetCount = (uint)depthSets,
                PSetLayouts = layouts
            };
            var sets = stackalloc DescriptorSet[depthSets];
            _vk.AllocateDescriptorSets(_device, &alloc, sets);
            for (int i = 0; i < VSMLimits.Frames * 16; i++)
            {
                _staticDepthSets[i] = sets[i];
                _dynamicDepthSets[i] = sets[i + VSMLimits.Frames * 16];
            }
            var push = new PushConstantRange { StageFlags = ShaderStageFlags.VertexBit, Offset = 0, Size = (uint)sizeof(VSMDepthPush) };
            var pipeLayout = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 1,
                PSetLayouts = layouts,
                PushConstantRangeCount = 1,
                PPushConstantRanges = &push
            };
            _vk.CreatePipelineLayout(_device, &pipeLayout, null, out _depthLayout);
            var vert = Module(VulkanShaderCompiler.LoadShaderBytes("vsm_page_depth.vert.spv"));
            var frag = Module(VulkanShaderCompiler.LoadShaderBytes("vsm_page_depth.frag.spv"));
            var entry = Silk.NET.Core.Native.SilkMarshal.StringToPtr("main");
            var stages = stackalloc PipelineShaderStageCreateInfo[2];
            stages[0] = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = ShaderStageFlags.VertexBit,
                Module = vert,
                PName = (byte*)entry
            };
            stages[1] = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = ShaderStageFlags.FragmentBit,
                Module = frag,
                PName = (byte*)entry
            };
            var vertexInput = new PipelineVertexInputStateCreateInfo { SType = StructureType.PipelineVertexInputStateCreateInfo };
            var inputAssembly = new PipelineInputAssemblyStateCreateInfo
            {
                SType = StructureType.PipelineInputAssemblyStateCreateInfo,
                Topology = PrimitiveTopology.TriangleList
            };
            var viewport = new PipelineViewportStateCreateInfo
            {
                SType = StructureType.PipelineViewportStateCreateInfo,
                ViewportCount = 1,
                ScissorCount = 1
            };
            var raster = new PipelineRasterizationStateCreateInfo
            {
                SType = StructureType.PipelineRasterizationStateCreateInfo,
                DepthClampEnable = _ctx.SupportsDepthClamp,
                PolygonMode = PolygonMode.Fill,
                CullMode = CullModeFlags.None,
                FrontFace = FrontFace.CounterClockwise,
                DepthBiasEnable = true,
                LineWidth = 1f
            };
            var multisample = new PipelineMultisampleStateCreateInfo
            {
                SType = StructureType.PipelineMultisampleStateCreateInfo,
                RasterizationSamples = SampleCountFlags.Count1Bit
            };
            var depth = new PipelineDepthStencilStateCreateInfo
            {
                SType = StructureType.PipelineDepthStencilStateCreateInfo,
                DepthTestEnable = true,
                DepthWriteEnable = true,
                DepthCompareOp = CompareOp.LessOrEqual
            };
            var dynamicStates = stackalloc DynamicState[3] { DynamicState.Viewport, DynamicState.Scissor, DynamicState.DepthBias };
            var dynamic = new PipelineDynamicStateCreateInfo
            {
                SType = StructureType.PipelineDynamicStateCreateInfo,
                DynamicStateCount = 3,
                PDynamicStates = dynamicStates
            };
            var renderingInfo = new PipelineRenderingCreateInfo
            {
                SType = StructureType.PipelineRenderingCreateInfo,
                DepthAttachmentFormat = Format.D32Sfloat
            };
            var create = new GraphicsPipelineCreateInfo
            {
                SType = StructureType.GraphicsPipelineCreateInfo,
                PNext = &renderingInfo,
                StageCount = 2,
                PStages = stages,
                PVertexInputState = &vertexInput,
                PInputAssemblyState = &inputAssembly,
                PViewportState = &viewport,
                PRasterizationState = &raster,
                PMultisampleState = &multisample,
                PDepthStencilState = &depth,
                PDynamicState = &dynamic,
                Layout = _depthLayout
            };
            if (_vk.CreateGraphicsPipelines(_device, default, 1, &create, null, out _depthPipeline) != Result.Success)
                throw new InvalidOperationException("VSM page depth pipeline failed.");
            depth.DepthCompareOp = CompareOp.Always;
            raster.DepthBiasEnable = false;
            if (_vk.CreateGraphicsPipelines(_device, default, 1, &create, null, out _clearPipeline) != Result.Success)
                throw new InvalidOperationException("VSM page clear pipeline failed.");
            _vk.DestroyShaderModule(_device, vert, null);
            _vk.DestroyShaderModule(_device, frag, null);
            Silk.NET.Core.Native.SilkMarshal.Free(entry);
            _depthReady = true;
        }

        private VulkanBuffer Host(ulong size)
        {
            return new VulkanBuffer(_vk, _device, _physical, size,
                BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferSrcBit | BufferUsageFlags.TransferDstBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, "vsm");
        }

        private ShaderModule Module(byte[] code)
        {
            fixed (byte* p = code)
            {
                var info = new ShaderModuleCreateInfo
                {
                    SType = StructureType.ShaderModuleCreateInfo,
                    CodeSize = (nuint)code.Length,
                    PCode = (uint*)p
                };
                if (_vk.CreateShaderModule(_device, &info, null, out var module) != Result.Success)
                    throw new InvalidOperationException("VSM shader module failed.");
                return module;
            }
        }

        private void Transition(CommandBuffer cmd, ImageLayout from, ImageLayout to)
        {
            var barrier = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = from,
                NewLayout = to,
                Image = _pool.Atlas,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, 1),
                SrcAccessMask = from == ImageLayout.Undefined ? 0 : AccessFlags.DepthStencilAttachmentWriteBit | AccessFlags.ShaderReadBit,
                DstAccessMask = to == ImageLayout.ShaderReadOnlyOptimal
                    ? AccessFlags.ShaderReadBit
                    : AccessFlags.DepthStencilAttachmentReadBit | AccessFlags.DepthStencilAttachmentWriteBit
            };
            var src = from == ImageLayout.Undefined ? PipelineStageFlags.TopOfPipeBit : PipelineStageFlags.LateFragmentTestsBit | PipelineStageFlags.FragmentShaderBit;
            var dst = to == ImageLayout.ShaderReadOnlyOptimal ? PipelineStageFlags.FragmentShaderBit : PipelineStageFlags.EarlyFragmentTestsBit;
            _vk.CmdPipelineBarrier(cmd, src, dst, 0, 0, null, 0, null, 1, &barrier);
        }

        private void Barrier(CommandBuffer cmd, PipelineStageFlags src, PipelineStageFlags dst, AccessFlags srcAccess, AccessFlags dstAccess)
        {
            var barrier = new MemoryBarrier { SType = StructureType.MemoryBarrier, SrcAccessMask = srcAccess, DstAccessMask = dstAccess };
            _vk.CmdPipelineBarrier(cmd, src, dst, 0, 1, &barrier, 0, null, 0, null);
        }

        private static void Zero(VulkanBuffer buffer)
        {
            if (buffer.MappedData == null)
                return;
            new Span<byte>(buffer.MappedData, (int)Math.Min(buffer.Size, int.MaxValue)).Clear();
        }

        private static void WriteAt<T>(VulkanBuffer buffer, int offset, T value) where T : unmanaged
        {
            if (buffer.MappedData == null)
                return;
            System.Runtime.CompilerServices.Unsafe.Write((byte*)buffer.MappedData + offset, value);
        }

        private static DescriptorBufferInfo Info(VulkanBuffer buffer)
        {
            return new DescriptorBufferInfo { Buffer = buffer.Buffer, Offset = 0, Range = Vk.WholeSize };
        }

        private static WriteDescriptorSet BufferWrite(DescriptorSet set, uint binding, DescriptorBufferInfo* info)
        {
            return new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = set,
                DstBinding = binding,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageBuffer,
                PBufferInfo = info
            };
        }

        private static VSMInstanceGpu Pack(in VSMSceneObject obj)
        {
            return new VSMInstanceGpu
            {
                BoundsMin = new Vector4(obj.BoundsMin, 1f),
                BoundsMax = new Vector4(obj.BoundsMax, 1f),
                Model = obj.Model,
                VertexAddress = obj.VertexAddress,
                IndexCount = obj.IndexCount,
                FirstIndex = obj.FirstIndex,
                Pad0 = obj.FluxCaster
            };
        }

        private static ulong Mix(ulong hash, in VSMSceneObject obj)
        {
            hash = Mix(hash, obj.VertexAddress);
            hash = Mix(hash, obj.IndexCount);
            hash = Mix(hash, obj.FirstIndex);
            // Quantize so float noise from AABB rebuilds does not thrash staticChanged
            // every frame (that cleared+redrew pages forever → shimmer).
            hash = Mix(hash, Quantize(obj.BoundsMin.X, 0.001f));
            hash = Mix(hash, Quantize(obj.BoundsMin.Y, 0.001f));
            hash = Mix(hash, Quantize(obj.BoundsMin.Z, 0.001f));
            hash = Mix(hash, Quantize(obj.BoundsMax.X, 0.001f));
            hash = Mix(hash, Quantize(obj.BoundsMax.Y, 0.001f));
            hash = Mix(hash, Quantize(obj.BoundsMax.Z, 0.001f));
            hash = Mix(hash, Quantize(obj.Model.M11, 1e-4f));
            hash = Mix(hash, Quantize(obj.Model.M12, 1e-4f));
            hash = Mix(hash, Quantize(obj.Model.M13, 1e-4f));
            hash = Mix(hash, Quantize(obj.Model.M21, 1e-4f));
            hash = Mix(hash, Quantize(obj.Model.M22, 1e-4f));
            hash = Mix(hash, Quantize(obj.Model.M23, 1e-4f));
            hash = Mix(hash, Quantize(obj.Model.M31, 1e-4f));
            hash = Mix(hash, Quantize(obj.Model.M32, 1e-4f));
            hash = Mix(hash, Quantize(obj.Model.M33, 1e-4f));
            hash = Mix(hash, Quantize(obj.Model.M41, 0.001f));
            hash = Mix(hash, Quantize(obj.Model.M42, 0.001f));
            hash = Mix(hash, Quantize(obj.Model.M43, 0.001f));
            return hash;
        }

        private static float Quantize(float value, float step)
            => MathF.Round(value / step) * step;

        private static ulong Mix(ulong hash, ulong value)
        {
            hash ^= value;
            return hash * 1099511628211ul;
        }

        private static ulong Mix(ulong hash, float value) => Mix(hash, (ulong)BitConverter.SingleToInt32Bits(value));
        private static ulong Mix(ulong hash, uint value) => Mix(hash, (ulong)value);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct VSMDepthPush
    {
        public Vector4 Orientation;
        public Vector4 Right;
        public Vector4 Up;
        public Vector4 Depth;
        public uint Pass;
        public uint Pad0;
        public uint Pad1;
        public uint Pad2;
    }
}
