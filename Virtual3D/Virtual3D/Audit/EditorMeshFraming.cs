using System;
using System.Linq;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.World;

namespace VirtualEditor.Audit
{
    /// <summary>
    /// Shared mesh framing math used by Scene View (Frame On Node) and project-audit mesh previews.
    /// </summary>
    public static class EditorMeshFraming
    {
        /// <summary>
        /// FOV-fit distance so the node's mesh bounds fill the view (same formula as SceneView framing).
        /// </summary>
        public static bool TryGetFocus(
            GraphNode node,
            float fieldOfViewDegrees,
            float aspectRatio,
            float nearPlane,
            out Vector3 center,
            out float idealDistance)
        {
            center = default;
            idealDistance = 1f;
            if (node == null)
                return false;

            EnsureWorldTransforms(node);

            if (!TryCollectMeshWorldBounds(node, out BoundingBox bounds))
            {
                Vector3 pos = node.WorldPosition;
                float pad = 0.5f;
                bounds = new BoundingBox(pos - new Vector3(pad), pos + new Vector3(pad));
            }

            center = (bounds.Min + bounds.Max) * 0.5f;
            Vector3 half = (bounds.Max - bounds.Min) * 0.5f;
            float radius = half.Length;
            if (radius < 1e-3f)
                radius = 0.5f;

            float fovY = MathHelper.DegreesToRadians(Math.Clamp(fieldOfViewDegrees, 10f, 120f));
            float aspect = Math.Max(aspectRatio, 0.1f);
            float halfFovY = fovY * 0.5f;
            float halfFovX = MathF.Atan(MathF.Tan(halfFovY) * aspect);
            float fitFov = MathF.Min(halfFovX, halfFovY);
            idealDistance = radius / MathF.Max(MathF.Sin(fitFov), 1e-4f);
            idealDistance *= 1.2f;
            idealDistance = Math.Max(idealDistance, nearPlane * 8f);
            return true;
        }

        /// <summary>
        /// Places the camera on a fixed 3/4 view of the focus point at the FOV-fit distance
        /// (audit / isolated previews — no Scene View occlusion pull-in).
        /// </summary>
        public static bool TryComputeIsolatedFramePose(
            GraphNode node,
            float fieldOfViewDegrees,
            float aspectRatio,
            float nearPlane,
            float orbitYawDegrees,
            float orbitPitchDegrees,
            out Vector3 cameraPosition,
            out Vector3 lookTarget)
        {
            cameraPosition = default;
            lookTarget = default;
            if (!TryGetFocus(node, fieldOfViewDegrees, aspectRatio, nearPlane, out lookTarget, out float distance))
                return false;

            float yaw = MathHelper.DegreesToRadians(orbitYawDegrees);
            float pitch = MathHelper.DegreesToRadians(orbitPitchDegrees);
            Vector3 dir = new Vector3(
                MathF.Cos(pitch) * MathF.Cos(yaw),
                MathF.Sin(pitch),
                MathF.Cos(pitch) * MathF.Sin(yaw));
            if (dir.LengthSquared < 1e-8f)
                dir = new Vector3(0.55f, 0.35f, 0.75f);
            dir.Normalize();

            cameraPosition = lookTarget + dir * distance;
            return true;
        }

        public static bool TryCollectMeshWorldBounds(GraphNode node, out BoundingBox bounds)
        {
            bounds = default;
            bool any = false;
            CollectMeshWorldBoundsRecursive(node, ref bounds, ref any);
            return any;
        }

        public static void EnsureWorldTransforms(GraphNode node)
        {
            GraphNode root = node;
            while (root.Parent is GraphNode parent)
                root = parent;
            root.UpdateWorldTransform(Matrix4.Identity);
        }

        private static void CollectMeshWorldBoundsRecursive(GraphNode node, ref BoundingBox bounds, ref bool any)
        {
            foreach (var comp in node.Components)
            {
                Mesh? mesh = comp switch
                {
                    StaticMeshComponent sm => sm.Mesh,
                    SkeletalMeshComponent sk => sk.Mesh,
                    _ => null
                };
                if (mesh == null)
                    continue;

                Matrix4 world = comp.Owner?.WorldMatrix ?? node.WorldMatrix;
                BoundingBox worldBox = mesh.LocalAABB.Transform(world);
                if (!any)
                {
                    bounds = worldBox;
                    any = true;
                }
                else
                {
                    bounds.Merge(worldBox);
                }
            }

            foreach (var child in node.Children.OfType<GraphNode>())
                CollectMeshWorldBoundsRecursive(child, ref bounds, ref any);
        }
    }
}
