using System.Collections.Generic;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Virtual3D.Draw.VSM;
using Virtual3D.ECS;
using Virtual3D.Graphics.Vulkan;
using Virtual3D.World;

namespace Virtual3D.Draw
{
    public unsafe partial class VulkanRasterManager
    {
        private VSMSystemManager? _directionalClipmap;
        private bool _vsmClipmapFailed;
        private readonly List<VSMSceneObject> _vsmObjects = new();
        private readonly List<int> _vsmDynamicSlots = new();
        private readonly List<int> _vsmDynamicEntities = new();
        private uint _vsmCachedEpoch = uint.MaxValue;
        private uint _vsmCachedDynamicPoseSerial = uint.MaxValue;
        private uint _vsmCachedStaticPoseSerial = uint.MaxValue;
        private bool _fluxShadowActive;
        private int _fluxShadowKey;

        private VSMSystemManager? EnsureDirectionalClipmap()
        {
            if (_directionalClipmap != null)
                return _directionalClipmap;
            if (_rt?.Context == null || _device.Handle == 0)
                return null;
            _directionalClipmap = new VSMSystemManager(_vk, _device, _rt.Context.PhysicalDevice, _rt.Context);
            return _directionalClipmap;
        }

        private void RenderDirectionalClipmaps(CommandBuffer cmd, ECSRegistry registry, List<int> lightIndices)
        {
            var clip = EnsureDirectionalClipmap();
            if (clip == null || _globalIndexBuffer == null)
                return;

            var lights = new List<DirectionalLightData>(lightIndices.Count);
            for (int i = 0; i < lightIndices.Count; i++)
            {
                int entity = lightIndices[i];
                var light = registry.Lights[entity];
                if (light.Type != Light3DType.Directional || !light.CastShadows || light.ShadowMapIdx < 0)
                    continue;
                Vector3 dir = light.Direction.LengthSquared > 1e-8f ? Vector3.Normalize(light.Direction) : -Vector3.UnitZ;
                lights.Add(new DirectionalLightData
                {
                    LightId = light.ShadowMapIdx,
                    Orientation = dir,
                    Quality = LightShadowQualityUtil.FromPixels(light.ShadowResolution),
                    Smooth = light.SoftShadows,
                    SoftQuality = light.SoftShadowsQuality,
                    ShadowBias = light.ShadowBias > 1e-6f ? light.ShadowBias : 0.005f,
                    FluxErrorPerMeter = GameRenderer.MeshletsEnabled && GameRenderer.MeshletFlux && _fluxShadowFocal > 10f
                        ? GameRenderer.MeshletErrorPixels / _fluxShadowFocal
                        : 0f
                });
            }

            // Geometry epoch = add/remove/mesh change → rebuild static + dynamic lists.
            // Dynamic pose → refresh dynamic Model/AABB only (dirty pages, no full static wipe).
            // Static pose → intentionally ignored: MovementType.Static shadows never follow moves.
            uint dynSerial = GameGraph.ShadowDynamicPoseSerial;
            uint staticSerial = GameGraph.ShadowStaticPoseSerial;
            if (_vsmCachedEpoch != _shadowGeometryEpoch)
            {
                RebuildVsmObjects(registry);
                _vsmCachedDynamicPoseSerial = dynSerial;
                _vsmCachedStaticPoseSerial = staticSerial;
            }
            else if (_vsmCachedDynamicPoseSerial != dynSerial)
            {
                RefreshVsmDynamics(registry);
                _vsmCachedDynamicPoseSerial = dynSerial;
            }
            else if (_vsmCachedStaticPoseSerial != staticSerial)
            {
                // Absorb the serial so we do not spin; leave _vsmObjects static Models alone.
                _vsmCachedStaticPoseSerial = staticSerial;
            }

            if (_vsmClipmapFailed)
                return;
            for (int i = 0; i < _vsmObjects.Count; i++)
            {
                var obj = _vsmObjects[i];
                obj.FluxCaster = GameRenderer.MeshletsEnabled && GameRenderer.MeshletFlux
                    && MeshDrawsAsClusterLod(obj.SourceMesh, false) ? 1u : 0u;
                _vsmObjects[i] = obj;
            }
            clip.BindFluxShadowIndices = null;
            // Cached pages stay on the indexed mesh. Unreal does not invalidate virtual
            // shadow pages when the view LOD changes (r.Nanite.VSMInvalidateOnLODDelta
            // defaults off). Chasing the cut cleared some spheres and left others.
            clip.FluxRangesActive = false;
            clip.FluxRangeBuffer = null;
            clip.FluxLodRefresh = false;
            clip.FluxLodDirty = null;
            clip.PrepareFluxPageDraws = null;
            clip.DrawFluxPageClusters = null;
            clip.ForceFluxPageRebuild = FluxShadowPagesNeedRebuild();
            clip.ActiveCommand = cmd;
            clip.IndexBuffer = ((GPUBufferVK)_globalIndexBuffer).VkBuffer;
            clip.FrameSlot = _frameIndex % VSMLimits.Frames;
            try
            {
                clip.UpdateAndRender(lights, _vsmObjects, _rt.CurrentCamPos);
            }
            catch (Exception ex)
            {
                _vsmClipmapFailed = true;
                Console.WriteLine("[VSM] Directional clipmap stopped: " + ex.Message);
                return;
            }
            if (_shadowDescriptorSets[_frameIndex].Handle != 0)
                clip.WriteLightingDescriptors(_shadowDescriptorSets[_frameIndex]);
        }

        private void RebuildVsmObjects(ECSRegistry registry)
        {
            _vsmObjects.Clear();
            _vsmDynamicSlots.Clear();
            _vsmDynamicEntities.Clear();
            EnsureShadowCasterEntityList(registry);
            for (int i = 0; i < _shadowCasterEntitiesScratch.Count && _vsmObjects.Count < VSMLimits.MaxInstances; i++)
            {
                int entity = _shadowCasterEntitiesScratch[i];
                AppendVsmObjects(registry, entity);
            }
            _vsmCachedEpoch = _shadowGeometryEpoch;
        }

        private void RefreshVsmDynamics(ECSRegistry registry)
        {
            for (int i = 0; i < _vsmDynamicEntities.Count; i++)
            {
                if (!TryMakeVsmObject(registry, _vsmDynamicEntities[i], 0, out var obj))
                    continue;
                _vsmObjects[_vsmDynamicSlots[i]] = obj;
            }
        }

        private void AppendVsmObjects(ECSRegistry registry, int entity)
        {
            ref var renderable = ref registry.Renderables[entity];
            int gpuCount = Math.Max(1, renderable.GpuInstanceGridCount);
            for (int gi = 0; gi < gpuCount && _vsmObjects.Count < VSMLimits.MaxInstances; gi++)
            {
                if (!TryMakeVsmObject(registry, entity, gi, out var obj))
                    return;
                if (obj.IsDynamic)
                {
                    _vsmDynamicSlots.Add(_vsmObjects.Count);
                    _vsmDynamicEntities.Add(entity);
                }
                _vsmObjects.Add(obj);
            }
        }

        private bool TryMakeVsmObject(ECSRegistry registry, int entity, int gridIndex, out VSMSceneObject obj)
        {
            obj = default;
            ref var renderable = ref registry.Renderables[entity];
            if (!IsRasterShadowCaster(renderable))
                return false;
            var transform = registry.Transforms[entity];
            int gpuCount = Math.Max(1, renderable.GpuInstanceGridCount);
            float spacing = renderable.GpuInstanceSpacing > 1e-4f ? renderable.GpuInstanceSpacing : 2.5f;
            Matrix4 model = gpuCount == 1
                ? transform.WorldMatrix
                : GpuInstanceGrid.WorldMatrix(transform.WorldMatrix, gridIndex, gpuCount, spacing);
            // Per-instance AABB (full-grid AABB is only on the renderable for main-view cull).
            var aabb = renderable.Mesh != null
                ? renderable.Mesh.LocalAABB.Transform(model)
                : ResolveShadowCasterWorldAabb(renderable, transform);
            float dx = aabb.Max.X - aabb.Min.X;
            float dy = aabb.Max.Y - aabb.Min.Y;
            float dz = aabb.Max.Z - aabb.Min.Z;
            if (dx > 2000f && dy > 2000f && dz > 2000f)
                return false;
            if (!TryResolveShadowDrawBuffers(renderable, renderable.Mesh!, out ulong vertexAddress, out uint indexCount, out uint firstIndex, out var indexBuffer, out _))
                return false;
            if (!ReferenceEquals(indexBuffer, _globalIndexBuffer))
                return false;
            bool dynamic = renderable.MovementType == MovementType.Dynamic;
            obj = new VSMSceneObject
            {
                Model = model,
                BoundsMin = aabb.Min,
                BoundsMax = aabb.Max,
                IsStatic = !dynamic,
                IsDynamic = dynamic,
                VertexAddress = vertexAddress,
                IndexCount = indexCount,
                FirstIndex = firstIndex,
                SourceMesh = renderable.Mesh
            };
            return true;
        }

        /// <summary>
        /// Quality, cook, and resolution changes redraw every page. A camera move does not.
        /// </summary>
        bool FluxShadowPagesNeedRebuild()
        {
            bool flux = false;
            if (_clusterLodReady && GameRenderer.MeshletsEnabled && GameRenderer.MeshletFlux)
            {
                for (int i = 0; i < _vsmObjects.Count; i++)
                {
                    if (MeshDrawsAsClusterLod(_vsmObjects[i].SourceMesh, false))
                    {
                        flux = true;
                        break;
                    }
                }
            }
            int key = (int)GameRenderer.LodQuality;
            key = key * 397 ^ GameRenderer.MeshletCookStamp;
            key = key * 397 ^ (int)MathF.Round(GameRenderer.MeshletErrorPixels * 100f);
            key = key * 397 ^ _rt.RenderHeight;
            // Bump so pages drawn on the quarter-unit cell are replaced once.
            key = key * 397 ^ 6;
            bool changed = flux != _fluxShadowActive || (flux && key != _fluxShadowKey);
            _fluxShadowActive = flux;
            _fluxShadowKey = key;
            return changed;
        }
    }
}
