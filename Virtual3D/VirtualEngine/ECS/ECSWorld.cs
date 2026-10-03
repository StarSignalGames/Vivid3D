using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.World;
using System.Threading.Tasks;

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
            // 1. Culling System
            _visibleEntities.Clear();
            _activeLights.Clear();
            
            _frustum.Extract(camera.GetViewMatrix() * camera.GetProjectionMatrix());
            
            for (int i = 0; i < Registry.EntityCount; i++)
            {
                if (!Registry.EntityActive[i]) continue;

                int mask = Registry.ComponentMask[i];
                
                if ((mask & ECSRegistry.MaskRenderable) != 0)
                {
                    var mesh = Registry.Renderables[i].Mesh;
                    if (mesh != null)
                    {
                        // Static meshes: recompute AABB from LocalAABB when the transform moves.
                        // Skeletal: NEVER use LocalAABB here — bind-pose AABB is often empty/pivot-sized
                        // for Mixamo feet-pivoted meshes, which culls the character as soon as the
                        // origin leaves the frustum. Posed bounds are owned by BakeToECS.
                        ref var renderable = ref Registry.Renderables[i];
                        if (Registry.Transforms[i].IsDirty
                            && !(renderable.IsSkeletal && renderable.SkeletalComp != null))
                        {
                            renderable.WorldAABB = mesh.LocalAABB.Transform(Registry.Transforms[i].WorldMatrix);
                        }

                        bool isVisible = _frustum.Intersects(Registry.Renderables[i].WorldAABB);
                        Registry.Renderables[i].IsVisible = isVisible;
                        if (isVisible)
                        {
                            _visibleEntities.Add(i);
                        }
                    }
                    else
                    {
                        Registry.Renderables[i].IsVisible = false;
                    }
                }

                if ((mask & ECSRegistry.MaskLight) != 0)
                {
                    _activeLights.Add(i);
                }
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
