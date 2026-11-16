using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Vivid3D.Core;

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
