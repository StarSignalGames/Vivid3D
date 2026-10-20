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
        private uint _vsmCachedPoseSerial = uint.MaxValue;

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
                    ShadowBias = light.ShadowBias > 1e-6f ? light.ShadowBias : 0.005f
                });
            }

            // Geometry epoch = add/remove/mesh change. Pose serial = any caster transform
            // (including MovementType.Static gizmo moves). Dynamics alone is not enough —
            // static meshes kept stale Model matrices and their shadows never moved.
            uint poseSerial = GameGraph.ShadowPoseSerial;
            if (_vsmCachedEpoch != _shadowGeometryEpoch)
            {
                RebuildVsmObjects(registry);
                _vsmCachedPoseSerial = poseSerial;
            }
            else if (_vsmCachedPoseSerial != poseSerial)
            {
                RebuildVsmObjects(registry);
                _vsmCachedPoseSerial = poseSerial;
            }
            else
                RefreshVsmDynamics(registry);

            if (_vsmClipmapFailed)
                return;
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
                if (!TryMakeVsmObject(registry, entity, out var obj))
                    continue;
                if (obj.IsDynamic)
                {
                    _vsmDynamicSlots.Add(_vsmObjects.Count);
                    _vsmDynamicEntities.Add(entity);
                }
                _vsmObjects.Add(obj);
            }
            _vsmCachedEpoch = _shadowGeometryEpoch;
        }

        private void RefreshVsmDynamics(ECSRegistry registry)
        {
            for (int i = 0; i < _vsmDynamicEntities.Count; i++)
            {
                if (!TryMakeVsmObject(registry, _vsmDynamicEntities[i], out var obj))
                    continue;
                _vsmObjects[_vsmDynamicSlots[i]] = obj;
            }
        }

        private bool TryMakeVsmObject(ECSRegistry registry, int entity, out VSMSceneObject obj)
        {
            obj = default;
            ref var renderable = ref registry.Renderables[entity];
            if (!IsRasterShadowCaster(renderable))
                return false;
            var transform = registry.Transforms[entity];
            var aabb = ResolveShadowCasterWorldAabb(renderable, transform);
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
                Model = transform.WorldMatrix,
                BoundsMin = aabb.Min,
                BoundsMax = aabb.Max,
                IsStatic = !dynamic,
                IsDynamic = dynamic,
                VertexAddress = vertexAddress,
                IndexCount = indexCount,
                FirstIndex = firstIndex
            };
            return true;
        }
    }
}
