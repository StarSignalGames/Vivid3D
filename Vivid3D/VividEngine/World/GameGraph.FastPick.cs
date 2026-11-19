using System;
using System.Collections.Generic;
using OpenTK.Mathematics;

namespace Vivid3D.World
{
    /// <summary>
    /// Cheap per-frame ray casts for gameplay (ground probes under a marker, the cursor on the terrain).
    ///
    /// <see cref="RayCast(Vector3, Vector3, bool)"/> and the batch version run the full editor pipeline: refresh every
    /// root's world transform and the instance list whenever anything moved, refresh bone matrices, and test the render
    /// triangles with the GPU compute pick (or its CPU fallback). That is right for an editor click and ruinous when it is
    /// called every frame for a hundred rays. These go straight to <see cref="ScenePickSystem"/> and ask it NOT to force
    /// the Vulkan mesh pick, so while Playing with the Jolt pick backend (the default) each ray is one Jolt narrow-phase
    /// cast against the physics bodies: microseconds, with the surface normal, and no scene refresh. The terrain needs a
    /// physics body (Physics Type TriMesh) to be hit; with no Jolt backend (the editor, VulkanCompute) they fall back to the
    /// mesh pick.
    /// </summary>
    public partial class GameGraph
    {
        /// <summary>Closest hit along start -> end against the physics bodies. Cheap enough to call many times per frame.</summary>
        public RayCastHit RayCastFast(Vector3 start, Vector3 end, IEnumerable<GraphNode>? ignoreNodes = null)
        {
            HashSet<GraphNode>? ignoreSet = ToIgnoreSet(ignoreNodes);
            RayCastHit hit = EnsureScenePick().RayCast(
                start, end, ignoreSet, ignoreSubtrees: true,
                includeSkeletalMeshes: false, includeStaticMeshes: true, forceVulkanMeshPick: false);
            return FinalizeHit(hit, start, end);
        }

        /// <summary>One <see cref="RayCastFast"/> per start/end pair.</summary>
        public RayCastHit[] RayCastBatchFast(Vector3[] starts, Vector3[] ends, IEnumerable<GraphNode>? ignoreNodes = null)
        {
            if (starts == null || ends == null || starts.Length != ends.Length)
                return Array.Empty<RayCastHit>();
            HashSet<GraphNode>? ignoreSet = ToIgnoreSet(ignoreNodes);
            RayCastHit[] hits = EnsureScenePick().RayCastBatch(
                starts, ends, ignoreSet, ignoreSubtrees: true,
                includeSkeletalMeshes: false, includeStaticMeshes: true, forceVulkanMeshPick: false);
            for (int i = 0; i < hits.Length; i++)
                hits[i] = FinalizeHit(hits[i], starts[i], ends[i]);
            return hits;
        }
    }

    public static partial class CurrentScene
    {
        /// <summary>
        /// Drop a ray straight down from each of <paramref name="origins"/> (down to <paramref name="maxDistance"/> below it)
        /// and return the ground hit under each (position + normal). Uses the cheap physics cast, see
        /// <see cref="GameGraph.RayCastFast"/>. <paramref name="ignoreNodes"/> (and their subtrees) are skipped.
        /// </summary>
        public static RayCastHit[] GroundCastBatch(Vector3[] origins, float maxDistance, IEnumerable<GraphNode>? ignoreNodes = null)
        {
            if (Graph == null || origins == null || origins.Length == 0)
                return Array.Empty<RayCastHit>();
            var ends = new Vector3[origins.Length];
            for (int i = 0; i < origins.Length; i++)
                ends[i] = origins[i] - Vector3.UnitY * maxDistance;
            return Graph.RayCastBatchFast(origins, ends, ignoreNodes);
        }

        /// <summary>The ground point under the mouse cursor (a cheap physics cast through the active camera), per frame safe.</summary>
        public static RayCastHit MouseGroundPick(IEnumerable<GraphNode>? ignoreNodes = null)
        {
            if (Graph == null || ActiveCamera == null)
                return RayCastHit.Miss;
            if (!TryScreenToWorldRay(ResolveMousePosition(), out Vector3 origin, out Vector3 end))
                return RayCastHit.Miss;
            return Graph.RayCastFast(origin, end, ignoreNodes);
        }
    }
}
