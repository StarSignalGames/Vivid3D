using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Vivid3D.Core;
using Vivid3D.Draw;

namespace Vivid3D.World
{
    /// <summary>Click-selection helpers for play-mode scripts (GameNode picking and node bounds).</summary>
    public static partial class CurrentScene
    {
        /// <summary>
        /// World-space bounding sphere of <paramref name="node"/> and every descendant mesh.
        /// False when nothing under the node has a mesh.
        /// </summary>
        public static bool TryGetNodeWorldSphere(GraphNode node, out Vector3 center, out float radius)
        {
            center = node.WorldPosition;
            radius = 0f;
            bool any = false;
            BoundingBox box = default;
            AccumulateBounds(node, ref box, ref any);
            if (!any)
                return false;

            center = (box.Min + box.Max) * 0.5f;
            radius = (box.Max - box.Min).Length * 0.5f;
            return true;
        }

        /// <summary>
        /// Top-down radius of every mesh under <paramref name="node"/> in the node's OWN units: the node's own scale is
        /// not included (a mesh authored at radius 1 gives 1 whatever the node's scale), and it is built from the
        /// nodes' local matrices only, so it is right even before the scene's world matrices have been updated (right
        /// after a load or a drop). 0 when there is no mesh. Use it to size things that hang off a node relative to its
        /// mesh, e.g. a glow around a planet.
        /// </summary>
        public static float NodeLocalRadiusXZ(GraphNode node) => NodeLocalRadiusXZ(node, "");

        /// <summary>Same, ignoring every descendant named <paramref name="skipChildName"/> (and what is under it):
        /// e.g. "Corona", so a glow built around a planet does not count as part of the planet.</summary>
        public static float NodeLocalRadiusXZ(GraphNode node, string skipChildName)
        {
            bool any = false;
            BoundingBox box = default;
            AccumulateLocalBounds(node, Matrix4.Identity, skipChildName ?? "", ref box, ref any);
            if (!any)
                return 0f;
            Vector3 size = box.Max - box.Min;
            return MathF.Max(size.X, size.Z) * 0.5f;
        }

        /// <summary>True when <paramref name="name"/> is one of the comma separated names in <paramref name="skipList"/> ("Corona,Clouds").</summary>
        private static bool SkipListHas(string skipList, string? name)
        {
            if (string.IsNullOrEmpty(name))
                return false;
            if (skipList.IndexOf(',') < 0)
                return skipList == name;
            foreach (string part in skipList.Split(','))
                if (part.Trim() == name)
                    return true;
            return false;
        }

        // `rel` is `n`'s transform relative to the node the walk started at (row-vector convention:
        // child = child.LocalMatrix * parent).
        private static void AccumulateLocalBounds(GraphNode n, Matrix4 rel, string skip, ref BoundingBox box, ref bool any)
        {
            foreach (NodeComponent comp in n.Components)
            {
                Mesh? m = comp is StaticMeshComponent sm ? sm.Mesh
                    : comp is SkeletalMeshComponent sk ? sk.Mesh : null;
                if (m == null)
                    continue;
                BoundingBox b = m.LocalAABB.Transform(rel);
                box = any ? BoundingBox.Union(box, b) : b;
                any = true;
            }

            foreach (var child in n.GraphChildren)
            {
                if (skip.Length > 0 && SkipListHas(skip, child.Name))
                    continue;
                AccumulateLocalBounds(child, child.LocalMatrix * rel, skip, ref box, ref any);
            }
        }

        /// <summary>
        /// Top-down radius of the node's physical body, for path planning. A node with a Sphere physics body (a
        /// planet) uses only its OWN mesh, exactly what the Jolt sphere is built from, so child meshes such as the
        /// glow corona do not inflate it (a ship in the glow is outside the planet's body). Every other node uses
        /// <see cref="NodeWorldRadiusXZ"/>.
        /// </summary>
        public static float NodeBodyRadiusXZ(GraphNode node)
        {
            if (node.PhysicsType == PhysicsType.Sphere && TryGetWorldBounds(node, out BoundingBox own))
            {
                Vector3 size = own.Max - own.Min;
                float r = MathF.Max(size.X, size.Z) * 0.5f;
                if (r > 0f)
                    return r;
            }
            return NodeWorldRadiusXZ(node);
        }

        /// <summary>
        /// Top-down radius of the node's mesh bounds: the larger of the X and Z half-extents. Tighter than
        /// <see cref="NodeWorldRadius"/> (the 3D half-diagonal, 1.7x too big for a sphere seen from above).
        /// 0 when the node has no mesh.
        /// </summary>
        public static float NodeWorldRadiusXZ(GraphNode node)
        {
            bool any = false;
            BoundingBox box = default;
            AccumulateBounds(node, ref box, ref any);
            if (!any)
                return 0f;
            Vector3 size = box.Max - box.Min;
            return MathF.Max(size.X, size.Z) * 0.5f;
        }

        /// <summary>Center of the node's mesh bounds (its position when it has no mesh). Resonance-friendly.</summary>
        public static Vector3 NodeWorldCenter(GraphNode node) =>
            TryGetNodeWorldSphere(node, out var c, out _) ? c : node.WorldPosition;

        /// <summary>Radius of the node's mesh bounds sphere, 0 when it has no mesh. Resonance-friendly.</summary>
        public static float NodeWorldRadius(GraphNode node) =>
            TryGetNodeWorldSphere(node, out _, out float r) ? r : 0f;

        /// <summary>Every GameNode in the scene (Resonance-friendly: no generic call needed).</summary>
        public static List<GameNode> AllGameNodes() => FindNodes<GameNode>();

        /// <summary>
        /// GameNodes under the cursor, best first: the node the mouse ray hit, then every other GameNode
        /// whose projected bounds circle contains the cursor (closest to its centre first). Scripts walk the
        /// list and take the first one they are willing to select.
        /// </summary>
        public static List<GameNode> GameNodesAtCursor()
        {
            var result = new List<GameNode>();
            if (Graph == null || ActiveCamera == null)
                return result;

            Vector2 mouse = ResolveMousePosition();
            Vector2 viewport = ResolveViewportSize();

            RayCastHit hit = MousePick(mouse);
            if (hit.Hit && hit.HitGameNode is GameNode hitNode)
                result.Add(hitNode);

            var candidates = new List<(GameNode node, float score)>();
            foreach (GameNode gn in FindNodes<GameNode>())
            {
                if (result.Contains(gn))
                    continue;
                if (!TryGetNodeWorldSphere(gn, out Vector3 c, out float r) || r <= 0f)
                    continue;
                if (!NodeInteractionSystem.TryProjectToScreen(c, ActiveCamera, viewport, out Vector2 sc))
                    continue;
                if (!NodeInteractionSystem.TryProjectToScreen(c + Vector3.UnitX * r, ActiveCamera, viewport, out Vector2 sc2))
                    continue;

                float pixelRadius = (sc2 - sc).Length;
                if (pixelRadius < 1f)
                    continue;
                float d = (mouse - sc).Length;
                if (d <= pixelRadius)
                    candidates.Add((gn, d / pixelRadius));
            }

            candidates.Sort((a, b) => a.score.CompareTo(b.score));
            foreach (var cand in candidates)
                result.Add(cand.node);
            return result;
        }

        /// <summary>
        /// World point under the cursor on the horizontal plane y = <paramref name="planeY"/> (top-down games).
        /// Null when the cursor ray does not reach the plane. Resonance-friendly.
        /// </summary>
        public static Vector3? MouseWorldOnPlane(float planeY)
        {
            if (!TryScreenToWorldRay(ResolveMousePosition(), out Vector3 origin, out Vector3 end))
                return null;
            Vector3 d = end - origin;
            if (MathF.Abs(d.Y) < 1e-6f)
                return null;
            float t = (planeY - origin.Y) / d.Y;
            if (t < 0f)
                return null;
            return origin + d * t;
        }

        private static void AccumulateBounds(GraphNode node, ref BoundingBox box, ref bool any)
        {
            if (TryGetWorldBounds(node, out BoundingBox own))
            {
                box = any ? BoundingBox.Union(box, own) : own;
                any = true;
            }

            foreach (var child in node.GraphChildren)
                AccumulateBounds(child, ref box, ref any);
        }
    }
}
