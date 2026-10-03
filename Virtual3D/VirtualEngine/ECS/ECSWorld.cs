using System;
using System.Collections.Generic;
using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.World;

namespace Virtual3D.ECS
{
    public class ECSWorld
    {
        public ECSRegistry Registry { get; } = new ECSRegistry();
        
        // Cached lists for the renderer to avoid allocations
        private List<int> _visibleEntities = new List<int>(1024);
        public System.Collections.Generic.IReadOnlyList<int> VisibleEntities => _visibleEntities;
        private List<int> _activeLights = new List<int>(16);
        private readonly Frustum _frustum = new Frustum();
        private Comparison<int>? _sortByMeshId;
        private bool[] _cullVisibleScratch = Array.Empty<bool>();
        private bool[] _cullLightScratch = Array.Empty<bool>();

        public ECSWorld() {}

        public ECSWorld(ECSRegistry registry, List<int> visibleEntities)
        {
            Registry = registry;
            _visibleEntities = visibleEntities;
        }

        public void Update(float dt)
        {
            // Update logic here if needed (e.g. scripts/animations)
            // Detect movement and update previous matrices
            for (int i = 0; i < Registry.EntityCount; i++)
            {
                if (Registry.EntityActive[i] && (Registry.ComponentMask[i] & ECSRegistry.MaskTransform) != 0)
                {
                    // Check if moved (simplified matrix comparison)
                    bool moved = Registry.Transforms[i].WorldMatrix != Registry.Transforms[i].PrevMatrix;
                    Registry.Transforms[i].IsDirty = moved;
                    
                    Registry.Transforms[i].PrevMatrix = Registry.Transforms[i].WorldMatrix;
                }
            }
        }

        public void Render(CameraComponent camera)
        {
            // 1. Culling — mark per-entity in parallel, then compact lists serially.
            _visibleEntities.Clear();
            _activeLights.Clear();

            _frustum.Extract(camera.GetViewMatrix() * camera.GetProjectionMatrix());

            int entityCount = Registry.EntityCount;
            if (_cullVisibleScratch.Length < entityCount)
            {
                _cullVisibleScratch = new bool[Math.Max(entityCount, 256)];
                _cullLightScratch = new bool[_cullVisibleScratch.Length];
            }
            else
            {
                Array.Clear(_cullVisibleScratch, 0, entityCount);
                Array.Clear(_cullLightScratch, 0, entityCount);
            }

            Frustum frustum = _frustum;
            ECSRegistry registry = Registry;
            CpuParallel.For(entityCount, i =>
            {
                if (!registry.EntityActive[i])
                    return;

                int mask = registry.ComponentMask[i];

                if ((mask & ECSRegistry.MaskRenderable) != 0)
                {
                    var mesh = registry.Renderables[i].Mesh;
                    if (mesh != null)
                    {
                        // Static meshes: recompute AABB from LocalAABB when the transform moves.
                        // Skeletal: NEVER use LocalAABB here — bind-pose AABB is often empty/pivot-sized
                        // for Mixamo feet-pivoted meshes, which culls the character as soon as the
                        // origin leaves the frustum. Posed bounds are owned by BakeToECS.
                        ref var renderable = ref registry.Renderables[i];
                        if (registry.Transforms[i].IsDirty
                            && !(renderable.IsSkeletal && renderable.SkeletalComp != null))
                        {
                            renderable.WorldAABB = mesh.LocalAABB.Transform(registry.Transforms[i].WorldMatrix);
                        }

                        bool isVisible = frustum.Intersects(registry.Renderables[i].WorldAABB);
                        registry.Renderables[i].IsVisible = isVisible;
                        _cullVisibleScratch[i] = isVisible;
                    }
                    else
                    {
                        registry.Renderables[i].IsVisible = false;
                    }
                }

                if ((mask & ECSRegistry.MaskLight) != 0)
                    _cullLightScratch[i] = true;
            });

            for (int i = 0; i < entityCount; i++)
            {
                if (_cullVisibleScratch[i])
                    _visibleEntities.Add(i);
                if (_cullLightScratch[i])
                    _activeLights.Add(i);
            }

            // 2. Sorting (Minimize State Changes)
            // Sort by Mesh to allow for efficient batching in VulkanRasterManager
            _sortByMeshId ??= (a, b) =>
            {
                var meshA = Registry.Renderables[a].Mesh;
                var meshB = Registry.Renderables[b].Mesh;
                if (meshA == meshB) return 0;
                if (meshA == null) return -1;
                if (meshB == null) return 1;
                return meshA.MeshId.CompareTo(meshB.MeshId);
            };
            _visibleEntities.Sort(_sortByMeshId);
        }
    }
}
