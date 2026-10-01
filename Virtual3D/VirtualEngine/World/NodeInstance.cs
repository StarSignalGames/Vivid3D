using System;
using System.ComponentModel;
using System.Linq;
using OpenTK.Mathematics;
using Virtual3D.UI;

namespace Virtual3D.World
{
    /// <summary>
    /// Scene node that shares mesh/material data with a source node but has its own transform.
    /// Used by Array modifier previews and committed instance copies.
    /// </summary>
    public class NodeInstance : GraphNode
    {
        private string _sourceStableId = "";

        /// <summary>StableId of the source node this instance shares meshes with.</summary>
        [ShowInEditor]
        [Category("Instance")]
        [DisplayName("Source Id")]
        public string SourceStableId
        {
            get => _sourceStableId;
            set => _sourceStableId = value ?? "";
        }

        /// <summary>Resolved source node (editor / runtime); not serialized.</summary>
        [Browsable(false)]
        public GraphNode? Source { get; set; }

        /// <summary>
        /// Create an instance that shares <see cref="StaticMeshComponent.Mesh"/> /
        /// <see cref="SkeletalMeshComponent.Mesh"/> references with <paramref name="source"/>.
        /// Does not insert into the scene graph.
        /// </summary>
        public static NodeInstance CreateFrom(GraphNode source, string? name = null)
        {
            if (source == null)
                throw new ArgumentNullException(nameof(source));

            var inst = new NodeInstance
            {
                Name = string.IsNullOrWhiteSpace(name) ? source.Name + "_Instance" : name,
                SourceStableId = source.StableId ?? "",
                Source = source,
                LocalPosition = source.LocalPosition,
                LocalRotation = source.LocalRotation,
                LocalScale = source.LocalScale,
                RenderKind = source.RenderKind,
                UseODO = source.UseODO,
                EnvironmentMapping = source.EnvironmentMapping,
                CastShadows = source.CastShadows,
                Interaction = source.Interaction,
                InteractionRange = source.InteractionRange,
                InteractionCollision = source.InteractionCollision,
                UseOnce = source.UseOnce,
                DisplayInteraction = source.DisplayInteraction,
                Carryable = source.Carryable,
                Pickupable = source.Pickupable,
                PhysicsType = source.PhysicsType,
                IsStatic = source.IsStatic,
                Friction = source.Friction,
                Restitution = source.Restitution
            };

            CopySharedMeshComponents(source, inst);
            foreach (var child in source.Children.OfType<GraphNode>())
            {
                if (child is NodeComponent)
                    continue;
                inst.AddChild(CloneSharedHierarchy(child));
            }

            FixSkeletalModelRoots(inst, inst);
            return inst;
        }

        private static GraphNode CloneSharedHierarchy(GraphNode source)
        {
            var node = new GraphNode
            {
                Name = source.Name,
                LocalPosition = source.LocalPosition,
                LocalRotation = source.LocalRotation,
                LocalScale = source.LocalScale,
                RenderKind = source.RenderKind,
                UseODO = source.UseODO,
                EnvironmentMapping = source.EnvironmentMapping,
                CastShadows = source.CastShadows,
                Interaction = source.Interaction,
                InteractionRange = source.InteractionRange,
                InteractionCollision = source.InteractionCollision,
                Carryable = source.Carryable,
                Pickupable = source.Pickupable,
                PhysicsType = source.PhysicsType,
                IsStatic = source.IsStatic,
                Friction = source.Friction,
                Restitution = source.Restitution
            };

            CopySharedMeshComponents(source, node);
            foreach (var child in source.Children.OfType<GraphNode>())
            {
                if (child is NodeComponent)
                    continue;
                node.AddChild(CloneSharedHierarchy(child));
            }

            return node;
        }

        private static void CopySharedMeshComponents(GraphNode source, GraphNode dest)
        {
            foreach (var comp in source.Components)
            {
                switch (comp)
                {
                    case StaticMeshComponent sm:
                    {
                        var clone = dest.AddComponent<StaticMeshComponent>();
                        clone.Mesh = sm.Mesh;
                        clone.Material = sm.Material;
                        clone.RaytracedMaterial = sm.RaytracedMaterial;
                        clone.ModelPath = sm.ModelPath;
                        clone.MeshIndex = sm.MeshIndex;
                        clone.IsVisible = sm.IsVisible;
                        clone.Queue = sm.Queue;
                        clone.CastShadows = sm.CastShadows;
                        break;
                    }
                    case SkeletalMeshComponent sk:
                    {
                        var clone = dest.AddComponent<SkeletalMeshComponent>();
                        clone.Mesh = sk.Mesh;
                        clone.Material = sk.Material;
                        clone.RaytracedMaterial = sk.RaytracedMaterial;
                        clone.ModelPath = sk.ModelPath;
                        clone.MeshIndex = sk.MeshIndex;
                        clone.Skeleton = sk.Skeleton;
                        clone.BoneNodes = sk.BoneNodes;
                        clone.ModelRoot = sk.ModelRoot;
                        clone.IsVisible = sk.IsVisible;
                        clone.Queue = sk.Queue;
                        break;
                    }
                }
            }
        }

        private static void FixSkeletalModelRoots(GraphNode node, GraphNode modelRoot)
        {
            foreach (var comp in node.Components)
            {
                if (comp is SkeletalMeshComponent sk)
                    sk.ModelRoot = modelRoot;
            }

            foreach (var child in node.Children.OfType<GraphNode>())
                FixSkeletalModelRoots(child, modelRoot);
        }

        /// <summary>Local-space AABB size of mesh components on this node (and children).</summary>
        public static bool TryGetLocalMeshSize(GraphNode node, out Vector3 size)
        {
            size = Vector3.Zero;
            if (node == null)
                return false;

            bool any = false;
            Vector3 min = default, max = default;
            void Accumul(GraphNode n)
            {
                foreach (var comp in n.Components)
                {
                    var mesh = comp is StaticMeshComponent sm ? sm.Mesh
                        : comp is SkeletalMeshComponent sk ? sk.Mesh : null;
                    if (mesh == null)
                        continue;
                    var box = mesh.LocalAABB;
                    if (!any)
                    {
                        min = box.Min;
                        max = box.Max;
                        any = true;
                    }
                    else
                    {
                        min = Vector3.ComponentMin(min, box.Min);
                        max = Vector3.ComponentMax(max, box.Max);
                    }
                }

                foreach (var child in n.Children.OfType<GraphNode>())
                {
                    if (child is NodeComponent)
                        continue;
                    Accumul(child);
                }
            }

            Accumul(node);
            if (!any)
                return false;
            size = max - min;
            return size.LengthSquared > 1e-12f;
        }
    }
}
