using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;

namespace Virtual3D.World
{
    /// <summary>
    /// Optional CPU ray tests against Cube interaction volumes.
    /// Center-screen aim uses OpenCL only (<see cref="NodeInteractionSystem"/>);
    /// this remains for tools that still need an AABB probe.
    /// </summary>
    public static class InteractionCollisionPick
    {
        private const int MaxHullSourceVerts = 48;
        private const float HullPlaneEpsilon = 1e-4f;

        public static bool TryHit(
            GraphNode node,
            Vector3 worldOrigin,
            Vector3 worldDir,
            float maxDist,
            out float distance,
            out Vector3 hitPosition)
        {
            distance = float.MaxValue;
            hitPosition = Vector3.Zero;
            if (node == null || maxDist <= 0f)
                return false;

            Vector3 dir = worldDir;
            float lenSq = dir.LengthSquared;
            if (lenSq < 1e-12f)
                return false;
            dir *= 1f / MathF.Sqrt(lenSq);

            return node.InteractionCollision switch
            {
                InteractionCollisionType.Cube => TryHitCube(node, worldOrigin, dir, maxDist, out distance, out hitPosition),
                InteractionCollisionType.Convex => TryHitConvex(node, worldOrigin, dir, maxDist, out distance, out hitPosition),
                _ => TryHitTris(node, worldOrigin, dir, maxDist, out distance, out hitPosition)
            };
        }

        /// <summary>AABB / collision-box ray only (no mesh triangles).</summary>
        public static bool TryHitCubeOnly(
            GraphNode node,
            Vector3 worldOrigin,
            Vector3 worldDir,
            float maxDist,
            out float distance,
            out Vector3 hitPosition)
        {
            distance = float.MaxValue;
            hitPosition = Vector3.Zero;
            if (node == null || maxDist <= 0f)
                return false;

            Vector3 dir = worldDir;
            float lenSq = dir.LengthSquared;
            if (lenSq < 1e-12f)
                return false;
            dir *= 1f / MathF.Sqrt(lenSq);
            return TryHitCube(node, worldOrigin, dir, maxDist, out distance, out hitPosition);
        }

        private static bool TryHitCube(
            GraphNode node,
            Vector3 origin,
            Vector3 dir,
            float maxDist,
            out float distance,
            out Vector3 hitPosition)
        {
            distance = float.MaxValue;
            hitPosition = Vector3.Zero;

            if (node is CollisionBoxNode box)
                return box.TryRaycast(origin, dir, maxDist, out distance, out hitPosition);

            if (!TryGetWorldBounds(node, out BoundingBox bounds))
                return false;

            if (!GameMaths.RayAABBIntersect(origin, dir, bounds, out float t) || t < 0f || t > maxDist)
                return false;

            distance = t;
            hitPosition = origin + dir * t;
            return true;
        }

        private static bool TryHitTris(
            GraphNode node,
            Vector3 origin,
            Vector3 dir,
            float maxDist,
            out float distance,
            out Vector3 hitPosition)
        {
            distance = float.MaxValue;
            hitPosition = Vector3.Zero;
            bool any = false;

            // Interactable meshes only — temporarily allow CPU BVH for this scoped test.
            bool prev = MeshPickUtility.AllowCpuMeshPick;
            MeshPickUtility.AllowCpuMeshPick = true;
            try
            {
                foreach (var comp in EnumerateMeshComponents(node))
                {
                    RayCastHit hit = MeshPickUtility.IntersectComponent(comp, origin, dir, maxDist);
                    if (!hit.Hit || hit.Distance >= distance)
                        continue;
                    distance = hit.Distance;
                    hitPosition = hit.Position;
                    any = true;
                }
            }
            finally
            {
                MeshPickUtility.AllowCpuMeshPick = prev;
            }

            return any;
        }

        private static bool TryHitConvex(
            GraphNode node,
            Vector3 origin,
            Vector3 dir,
            float maxDist,
            out float distance,
            out Vector3 hitPosition)
        {
            distance = float.MaxValue;
            hitPosition = Vector3.Zero;

            EnsureLocalHull(node);
            Vector3[]? faces = node.InteractionHullLocalFaces;
            if (faces == null || faces.Length < 3)
                return TryHitCube(node, origin, dir, maxDist, out distance, out hitPosition);

            Matrix4 invWorld = node.WorldMatrix.Inverted();
            Vector3 localOrigin = Vector3.TransformPosition(origin, invWorld);
            Vector3 localDir = Vector3.TransformVector(dir, invWorld);
            float localScale = localDir.Length;
            if (localScale <= 1e-6f)
                return false;
            localDir /= localScale;
            float localMax = maxDist * localScale;

            float bestLocalT = float.MaxValue;
            for (int i = 0; i + 2 < faces.Length; i += 3)
            {
                if (!GameMaths.RayTriangleIntersectDoubleSided(
                        localOrigin, localDir, faces[i], faces[i + 1], faces[i + 2], out float t))
                    continue;
                if (t <= 0f || t > localMax || t >= bestLocalT)
                    continue;
                bestLocalT = t;
            }

            if (bestLocalT == float.MaxValue)
                return false;

            distance = bestLocalT / localScale;
            if (distance <= 0f || distance > maxDist)
                return false;

            hitPosition = origin + dir * distance;
            return true;
        }

        private static void EnsureLocalHull(GraphNode node)
        {
            // Signature is mesh id + vertex count only. Avoid copying every vertex each frame.
            int signature = ComputeHullSignature(node, out int vertexTotal);
            if (signature == node.InteractionHullMeshVertexCount && node.InteractionHullLocalFaces != null)
                return;

            node.InteractionHullMeshVertexCount = signature;
            if (vertexTotal < 4)
            {
                node.InteractionHullLocalFaces = null;
                return;
            }

            int stride = Math.Max(1, vertexTotal / MaxHullSourceVerts);
            var points = new List<Vector3>(Math.Min(vertexTotal, MaxHullSourceVerts + 8));
            CollectLocalMeshPoints(node, node.WorldMatrix.Inverted(), points, stride);
            if (points.Count > MaxHullSourceVerts)
                Subsample(points, MaxHullSourceVerts);
            if (points.Count < 4)
            {
                node.InteractionHullLocalFaces = null;
                return;
            }

            node.InteractionHullLocalFaces = BuildHullFaces(points);
        }

        private static int ComputeHullSignature(GraphNode node, out int vertexTotal)
        {
            vertexTotal = 0;
            int signature = 17;
            AccumulateHullSignature(node, ref signature, ref vertexTotal);
            return signature;
        }

        private static void AccumulateHullSignature(GraphNode node, ref int signature, ref int vertexTotal)
        {
            if (!GraphNode.IsEffectivelyVisible(node))
                return;

            foreach (var comp in node.Components)
            {
                if (!comp.IsEnabled)
                    continue;
                Mesh? mesh = comp is StaticMeshComponent sm ? sm.Mesh
                    : comp is SkeletalMeshComponent sk ? sk.Mesh : null;
                if (mesh?.Vertices == null || mesh.Vertices.Length == 0)
                    continue;

                signature = unchecked(signature * 31 + mesh.MeshId);
                signature = unchecked(signature * 31 + mesh.Vertices.Length);
                vertexTotal += mesh.Vertices.Length;
            }

            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                    AccumulateHullSignature(gn, ref signature, ref vertexTotal);
            }
        }

        private static void CollectLocalMeshPoints(GraphNode node, Matrix4 invRootWorld, List<Vector3> points, int stride)
        {
            if (!GraphNode.IsEffectivelyVisible(node))
                return;

            foreach (var comp in node.Components)
            {
                if (!comp.IsEnabled)
                    continue;
                Mesh? mesh = comp is StaticMeshComponent sm ? sm.Mesh
                    : comp is SkeletalMeshComponent sk ? sk.Mesh : null;
                if (mesh?.Vertices == null || mesh.Vertices.Length == 0)
                    continue;

                Matrix4 ownerWorld = comp.Owner?.WorldMatrix ?? node.WorldMatrix;
                Matrix4 ownerToRootLocal = ownerWorld * invRootWorld;
                int step = Math.Max(1, stride);
                for (int i = 0; i < mesh.Vertices.Length; i += step)
                {
                    Vector3 p = Vector3.TransformPosition(mesh.Vertices[i].Position, ownerToRootLocal);
                    points.Add(p);
                }
            }

            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                    CollectLocalMeshPoints(gn, invRootWorld, points, stride);
            }
        }

        private static void Subsample(List<Vector3> points, int maxCount)
        {
            if (points.Count <= maxCount)
                return;
            BoundingBox box = BoundingBox.FromPoints(points.ToArray());
            var kept = new List<Vector3>(maxCount);
            kept.Add(box.Min);
            kept.Add(box.Max);
            kept.Add(new Vector3(box.Min.X, box.Min.Y, box.Max.Z));
            kept.Add(new Vector3(box.Min.X, box.Max.Y, box.Min.Z));
            kept.Add(new Vector3(box.Max.X, box.Min.Y, box.Min.Z));
            kept.Add(new Vector3(box.Max.X, box.Max.Y, box.Min.Z));
            kept.Add(new Vector3(box.Max.X, box.Min.Y, box.Max.Z));
            kept.Add(new Vector3(box.Min.X, box.Max.Y, box.Max.Z));

            int stride = Math.Max(1, points.Count / Math.Max(1, maxCount - kept.Count));
            for (int i = 0; i < points.Count && kept.Count < maxCount; i += stride)
                kept.Add(points[i]);

            points.Clear();
            points.AddRange(kept);
        }

        /// <summary>
        /// Brute-force convex hull faces for small point sets (interaction meshes).
        /// Each face is three points in local space, oriented so remaining points lie behind it.
        /// </summary>
        private static Vector3[]? BuildHullFaces(List<Vector3> points)
        {
            int n = points.Count;
            var faces = new List<Vector3>(n * 3);
            for (int i = 0; i < n; i++)
            for (int j = i + 1; j < n; j++)
            for (int k = j + 1; k < n; k++)
            {
                Vector3 a = points[i];
                Vector3 b = points[j];
                Vector3 c = points[k];
                Vector3 normal = Vector3.Cross(b - a, c - a);
                float nLenSq = normal.LengthSquared;
                if (nLenSq < 1e-12f)
                    continue;
                normal *= 1f / MathF.Sqrt(nLenSq);

                int side = 0;
                bool valid = true;
                for (int p = 0; p < n; p++)
                {
                    if (p == i || p == j || p == k)
                        continue;
                    float d = Vector3.Dot(points[p] - a, normal);
                    if (MathF.Abs(d) <= HullPlaneEpsilon)
                        continue;
                    int s = d > 0f ? 1 : -1;
                    if (side == 0)
                        side = s;
                    else if (side != s)
                    {
                        valid = false;
                        break;
                    }
                }

                if (!valid)
                    continue;

                if (side > 0)
                {
                    faces.Add(a);
                    faces.Add(c);
                    faces.Add(b);
                }
                else
                {
                    faces.Add(a);
                    faces.Add(b);
                    faces.Add(c);
                }
            }

            return faces.Count >= 3 ? faces.ToArray() : null;
        }

        private static bool TryGetWorldBounds(GraphNode node, out BoundingBox bounds)
        {
            bounds = default;
            bool any = false;
            foreach (var comp in EnumerateMeshComponents(node))
            {
                if (comp is StaticMeshComponent sm && sm.Mesh != null && comp.Owner != null)
                    comp.WorldAABB = sm.Mesh.LocalAABB.Transform(comp.Owner.WorldMatrix);
                else if (comp is SkeletalMeshComponent sk && sk.Mesh != null)
                    // Bone/approx cull AABB — never per-call full posed-vertex skin (high-poly chars).
                    comp.WorldAABB = MeshPickUtility.ComputeApproxWorldBoundsFromBones(sk, sk.Mesh);

                if (!any)
                {
                    bounds = comp.WorldAABB;
                    any = true;
                }
                else
                {
                    bounds.Merge(comp.WorldAABB);
                }
            }

            return any;
        }

        private static IEnumerable<NodeComponent> EnumerateMeshComponents(GraphNode node)
        {
            if (!GraphNode.IsEffectivelyVisible(node))
                yield break;

            foreach (var comp in node.Components)
            {
                if (!comp.IsEnabled)
                    continue;
                if (comp is StaticMeshComponent or SkeletalMeshComponent)
                    yield return comp;
            }

            foreach (var child in node.Children)
            {
                if (child is not GraphNode gn)
                    continue;
                foreach (var comp in EnumerateMeshComponents(gn))
                    yield return comp;
            }
        }
    }
}
