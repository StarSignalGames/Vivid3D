using System.Collections.Generic;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Virtual3D.Core;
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
        private readonly List<int> _vsmStaticSlots = new();
        private readonly List<int> _vsmStaticEntities = new();
        private readonly List<int> _vsmStaticGrids = new();
        private uint _vsmCachedEpoch = uint.MaxValue;
        private bool _vsmMarkReady;
        private Matrix4 _vsmMarkView = Matrix4.Identity;
        private Matrix4 _vsmMarkProj = Matrix4.Identity;
        private uint _vsmCachedDynamicPoseSerial = uint.MaxValue;
        private uint _vsmCachedStaticPoseSerial = uint.MaxValue;
        // Stable-frame skip state for the directional clipmap (see RenderDirectionalClipmaps).
        private int _clipStamp;
        private bool _clipStampValid;
        private int _clipStableFrames;
        private Vector3 _clipLastCamPos;
        private Vector3 _clipLastForward;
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
            // Static pose (a door slide, a gizmo) → same dirty-page refresh. The closed door
            // used to stay in the clipmap and keep the sun out of the room.
            uint dynSerial = GameGraph.ShadowDynamicPoseSerial;
            uint staticSerial = GameGraph.ShadowStaticPoseSerial;
            if (_vsmCachedEpoch != _shadowGeometryEpoch)
            {
                RebuildVsmObjects(registry);
                _vsmCachedDynamicPoseSerial = dynSerial;
                _vsmCachedStaticPoseSerial = staticSerial;
            }
            else
            {
                // Dynamic MovementType casters: pull Model/AABB from ECS every frame.
                // Serial-only refresh missed movers when HasMoved was cleared by an earlier
                // bake in the same tick — umbra froze until the agent stopped.
                if (_vsmDynamicEntities.Count > 0)
                    RefreshVsmDynamics(registry);
                _vsmCachedDynamicPoseSerial = dynSerial;

                if (_vsmCachedStaticPoseSerial != staticSerial)
                {
                    RefreshVsmStatics(registry);
                    _vsmCachedStaticPoseSerial = staticSerial;
                }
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
            // Receiver marking needs this frame's depth, which exists only on the Flux path
            // that runs after the visibility pass. Flux off records shadows earlier, so it
            // keeps the whole clipmap window. Sharing the mark left far spheres unfilled.
            bool fluxDirectional = GameRenderer.MeshletsEnabled && GameRenderer.MeshletFlux;
            clip.MarkFromReceivers = false;
            if (fluxDirectional && _vsmMarkReady && _rt.MainDepthView.Handle != 0 && ActiveRasterWidth > 0 && ActiveRasterHeight > 0
                && _mainDepthLayout == ImageLayout.ShaderReadOnlyOptimal)
            {
                clip.MarkFromReceivers = true;
                clip.ReceiverDepth = _rt.MainDepthView;
                clip.ReceiverSampler = _rt.NearestSampler;
                clip.ReceiverInvView = _vsmMarkView.Inverted();
                clip.ReceiverInvProj = _vsmMarkProj.Inverted();
                clip.ReceiverWidth = (uint)ActiveRasterWidth;
                clip.ReceiverHeight = (uint)ActiveRasterHeight;
            }
            // Skip the clipmap when nothing it depends on has changed. The stamp covers casters,
            // lights, flux/receiver state and the camera pose. A skip needs the same stamp for more
            // than VSMLimits.Frames frames, so every frame slot has already been rendered with it.
            Vector3 camPos = _rt.CurrentCamPos;
            Vector3 camFwd = new(-_currentView.M13, -_currentView.M23, -_currentView.M33);
            var stampHash = new HashCode();
            stampHash.Add(_shadowGeometryEpoch);
            stampHash.Add(dynSerial);
            stampHash.Add(staticSerial);
            stampHash.Add(clip.ForceFluxPageRebuild);
            stampHash.Add(clip.MarkFromReceivers);
            stampHash.Add(_vsmObjects.Count);
            stampHash.Add(_rt.RenderWidth);
            stampHash.Add(_rt.RenderHeight);
            for (int i = 0; i < lights.Count; i++)
            {
                var l = lights[i];
                stampHash.Add(l.LightId);
                stampHash.Add(l.Orientation);
                stampHash.Add(l.Quality);
                stampHash.Add(l.Smooth);
                stampHash.Add(l.SoftQuality);
                stampHash.Add(l.ShadowBias);
                stampHash.Add(l.FluxErrorPerMeter);
            }
            int stamp = stampHash.ToHashCode();
            bool camStill = _clipStampValid
                && (camPos - _clipLastCamPos).LengthSquared <= 0.0025f * 0.0025f
                && (camFwd.LengthSquared < 1e-8f || _clipLastForward.LengthSquared < 1e-8f
                    || Vector3.Dot(camFwd.Normalized(), _clipLastForward.Normalized()) > 0.99999f);
            bool stable = camStill && stamp == _clipStamp;
            _clipStableFrames = stable ? _clipStableFrames + 1 : 0;
            _clipStamp = stamp;
            _clipStampValid = true;
            _clipLastCamPos = camPos;
            _clipLastForward = camFwd;
            if (stable && _clipStableFrames > VSMLimits.Frames)
            {
                if (_shadowDescriptorSets[_frameIndex].Handle != 0)
                    clip.WriteLightingDescriptors(_shadowDescriptorSets[_frameIndex]);
                return;
            }

            clip.ActiveCommand = cmd;
            clip.IndexBuffer = ((GPUBufferVK)_globalIndexBuffer).VkBuffer;
            clip.FrameSlot = _frameIndex % VSMLimits.Frames;
            try
            {
                Vector3 camForward = -_currentView.Row2.Xyz;
                clip.UpdateAndRender(lights, _vsmObjects, _rt.CurrentCamPos, camForward);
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
            _vsmStaticSlots.Clear();
            _vsmStaticEntities.Clear();
            _vsmStaticGrids.Clear();
            EnsureShadowCasterEntityList(registry);
            for (int i = 0; i < _shadowCasterEntitiesScratch.Count && _vsmObjects.Count < VSMLimits.MaxInstances; i++)
            {
                int entity = _shadowCasterEntitiesScratch[i];
                if (IsStaticallyMergedShadow(entity))
                    continue;
                AppendVsmObjects(registry, entity);
            }
            AppendStaticMergeShadowObjects();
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

        private void RefreshVsmStatics(ECSRegistry registry)
        {
            for (int i = 0; i < _vsmStaticEntities.Count; i++)
            {
                if (!TryMakeVsmObject(registry, _vsmStaticEntities[i], _vsmStaticGrids[i], out var obj))
                    continue;
                _vsmObjects[_vsmStaticSlots[i]] = obj;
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
                else
                {
                    _vsmStaticSlots.Add(_vsmObjects.Count);
                    _vsmStaticEntities.Add(entity);
                    _vsmStaticGrids.Add(gi);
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
            // Skeletal bind LocalAABB is tiny (~cm at origin). Use posed bone WorldAABB so
            // dirty volumes cover the character and static pages are not wrongly force-rebuilt.
            BoundingBox aabb;
            if (renderable.IsSkeletal)
                aabb = ResolveShadowCasterWorldAabb(renderable, transform);
            else if (renderable.Mesh != null)
                aabb = renderable.Mesh.LocalAABB.Transform(model);
            else
                aabb = ResolveShadowCasterWorldAabb(renderable, transform);
            // Coarse snap for dynamic skeletal: idle bone jitter must not flip Mix every frame.
            // Root translation still moves Model.M4x → dynamicMoved → dirty overlapping pages only.
            if (renderable.IsSkeletal && renderable.MovementType == MovementType.Dynamic)
            {
                aabb.Min = SnapVsmSkeletalAabb(aabb.Min);
                aabb.Max = SnapVsmSkeletalAabb(aabb.Max);
            }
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

        private static Vector3 SnapVsmSkeletalAabb(Vector3 v)
        {
            const float step = 0.05f;
            return new Vector3(
                MathF.Round(v.X / step) * step,
                MathF.Round(v.Y / step) * step,
                MathF.Round(v.Z / step) * step);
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
