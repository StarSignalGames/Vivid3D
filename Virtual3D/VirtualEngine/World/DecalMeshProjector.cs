using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Draw;

namespace Virtual3D.World
{
    /// <summary>
    /// Builds mesh-conforming decals by clipping source triangles against an oriented
    /// projection box (Lengyel / Doom3-style generated mesh decals) and assigning planar
    /// UVs from the projector frame. Side faces are kept so stamps wrap over hard edges
    /// without the smear of screen-space ray grids.
    /// </summary>
    public static class DecalMeshProjector
    {
        private const float Epsilon = 1e-5f;
        /// <summary>Reject only clear backfaces; keep grazing / side faces for edge wrap.</summary>
        private const float MinFacingDot = -0.12f;
        /// <summary>Projection volume depth relative to brush size (half-extents along normal).</summary>
        private const float DepthScale = 1.35f;

        /// <summary>
        /// Pick under the cursor, then OBB-clip nearby static meshes into a conforming stamp.
        /// Output verts are in the local frame of (tangent, normal, bitangent) at the centre hit.
        /// </summary>
        public static bool TryProjectFromScreen(
            GameGraph graph,
            CameraComponent camera,
            Vector2 viewportSize,
            Vector2 centerScreen,
            float worldSize,
            float normalBias,
            IEnumerable<GraphNode>? ignoreNodes,
            out Vertex[] vertices,
            out uint[] indices,
            out Vector3 center,
            out Vector3 normal,
            out Vector3 tangent,
            out Vector3 bitangent,
            int gridResolution = 0) // unused; kept for call-site compatibility
        {
            _ = gridResolution;
            vertices = Array.Empty<Vertex>();
            indices = Array.Empty<uint>();
            center = Vector3.Zero;
            normal = Vector3.UnitY;
            tangent = Vector3.UnitX;
            bitangent = Vector3.UnitZ;

            if (graph == null || camera?.Owner == null || worldSize < 1e-4f)
                return false;
            if (viewportSize.X < 1f || viewportSize.Y < 1f)
                return false;

            var centerHit = graph.MousePick(
                centerScreen.X, centerScreen.Y, camera, viewportSize,
                onlyGizmos: false, ignoreNodes, ignoreSubtrees: true);
            if (!centerHit.Hit || centerHit.HitComponent == null)
                return false;

            center = centerHit.Position;
            normal = centerHit.Normal.LengthSquared > 1e-10f
                ? centerHit.Normal.Normalized()
                : Vector3.UnitY;

            // Camera-aligned projector frame (not camera-forward × normal — that goes singular
            // on walls you're looking at and tumbles the stamp).
            Vector3 camRight = camera.Owner.Right;
            Vector3 camUp = camera.Owner.WorldMatrix.Row1.Xyz;
            Vector3 camFwd = camera.Owner.Forward;
            BuildBasisFromCamera(normal, camRight, camUp, camFwd, out tangent, out bitangent);

            float depth = MathF.Max(worldSize * DepthScale, worldSize * 0.5f + 0.05f);
            var ignore = BuildIgnoreSet(ignoreNodes);

            var outVerts = new List<Vertex>(512);
            var outInds = new List<uint>(1024);

            // Prefer the picked mesh first, then other overlapping static meshes.
            if (centerHit.HitComponent is StaticMeshComponent hitSm
                && hitSm.Mesh?.Vertices != null
                && hitSm.Owner != null)
            {
                ProjectMeshInto(
                    hitSm.Mesh, hitSm.Owner.WorldMatrix,
                    center, normal, tangent, bitangent, worldSize, depth, normalBias,
                    outVerts, outInds);
            }

            CollectAndProjectNearby(
                graph, center, normal, tangent, bitangent, worldSize, depth, normalBias,
                ignore, centerHit.HitComponent, outVerts, outInds);

            if (outVerts.Count < 3 || outInds.Count < 3)
            {
                BuildFallbackQuad(worldSize * 0.5f, outVerts, outInds);
            }

            vertices = outVerts.ToArray();
            indices = outInds.ToArray();
            return vertices.Length >= 3 && indices.Length >= 3;
        }

        /// <summary>
        /// Projects a decal onto <paramref name="sourceMesh"/> (world via <paramref name="worldMatrix"/>).
        /// Output vertices are in the local frame of (tangent, normal, bitangent) at <paramref name="center"/>.
        /// </summary>
        public static bool TryProject(
            Mesh sourceMesh,
            Matrix4 worldMatrix,
            Vector3 center,
            Vector3 normal,
            Vector3 tangent,
            float size,
            float depth,
            float normalBias,
            out Vertex[] vertices,
            out uint[] indices)
        {
            vertices = Array.Empty<Vertex>();
            indices = Array.Empty<uint>();

            Vector3 n = normal.LengthSquared > 1e-10f ? normal.Normalized() : Vector3.UnitY;
            BuildBasis(n, tangent, out Vector3 t, out Vector3 b);

            var outVerts = new List<Vertex>(256);
            var outInds = new List<uint>(512);
            ProjectMeshInto(sourceMesh, worldMatrix, center, n, t, b, size, depth, normalBias, outVerts, outInds);

            if (outVerts.Count < 3 || outInds.Count < 3)
                BuildFallbackQuad(size * 0.5f, outVerts, outInds);

            vertices = outVerts.ToArray();
            indices = outInds.ToArray();
            return vertices.Length >= 3 && indices.Length >= 3;
        }

        private static void CollectAndProjectNearby(
            GameGraph graph,
            Vector3 center,
            Vector3 normal,
            Vector3 tangent,
            Vector3 bitangent,
            float size,
            float depth,
            float normalBias,
            HashSet<GraphNode> ignore,
            NodeComponent? skipComponent,
            List<Vertex> outVerts,
            List<uint> outInds)
        {
            float half = size * 0.5f;
            float halfDepth = MathF.Max(depth * 0.5f, size * 0.25f);
            float searchR = MathF.Max(half, halfDepth) * 1.15f;
            float searchRSq = searchR * searchR;

            void Visit(GraphNode node)
            {
                if (ignore.Contains(node) || node.IsEditorTransient)
                    return;
                if (node.GetComponent<DecalComponent>() != null)
                    return;

                var sm = node.GetComponent<StaticMeshComponent>();
                if (sm != null
                    && !ReferenceEquals(sm, skipComponent)
                    && sm.Mesh?.Vertices != null
                    && sm.Mesh.Indices != null
                    && sm.Mesh.Indices.Length >= 3)
                {
                    // Cheap reject: world AABB vs expanded sphere around projector.
                    try
                    {
                        var aabb = MeshPickUtility.ComputeStaticWorldBounds(sm);
                        Vector3 closest = Vector3.Clamp(center, aabb.Min, aabb.Max);
                        if ((closest - center).LengthSquared <= searchRSq)
                        {
                            ProjectMeshInto(
                                sm.Mesh, node.WorldMatrix,
                                center, normal, tangent, bitangent, size, depth, normalBias,
                                outVerts, outInds);
                        }
                    }
                    catch
                    {
                        // Bounds helper can throw on empty meshes — skip.
                    }
                }

                for (int i = 0; i < node.Children.Count; i++)
                {
                    if (node.Children[i] is GraphNode child)
                        Visit(child);
                }
            }

            foreach (var root in graph.Roots)
            {
                if (root is GraphNode gn)
                    Visit(gn);
            }
        }

        private static void ProjectMeshInto(
            Mesh sourceMesh,
            Matrix4 worldMatrix,
            Vector3 center,
            Vector3 n,
            Vector3 t,
            Vector3 b,
            float size,
            float depth,
            float normalBias,
            List<Vertex> outVerts,
            List<uint> outInds)
        {
            if (sourceMesh?.Vertices == null || sourceMesh.Indices == null || sourceMesh.Indices.Length < 3)
                return;
            if (size < 1e-4f)
                return;

            float half = size * 0.5f;
            float halfDepth = MathF.Max(depth * 0.5f, size * 0.25f);

            var clipAxes = new (Vector3 axis, float limit)[]
            {
                (t, half),
                (b, half),
                (n, halfDepth)
            };

            var poly = new List<Vector3>(12);
            var clipped = new List<Vector3>(12);
            var scratch = new List<Vector3>(12);
            Matrix4 basisInv = Matrix4.Invert(BuildBasisMatrix(t, n, b));

            int triCount = sourceMesh.Indices.Length / 3;
            for (int tri = 0; tri < triCount; tri++)
            {
                int i0 = (int)sourceMesh.Indices[tri * 3];
                int i1 = (int)sourceMesh.Indices[tri * 3 + 1];
                int i2 = (int)sourceMesh.Indices[tri * 3 + 2];
                if ((uint)i0 >= (uint)sourceMesh.Vertices.Length
                    || (uint)i1 >= (uint)sourceMesh.Vertices.Length
                    || (uint)i2 >= (uint)sourceMesh.Vertices.Length)
                    continue;

                Vector3 w0 = Vector3.TransformPosition(sourceMesh.Vertices[i0].Position, worldMatrix);
                Vector3 w1 = Vector3.TransformPosition(sourceMesh.Vertices[i1].Position, worldMatrix);
                Vector3 w2 = Vector3.TransformPosition(sourceMesh.Vertices[i2].Position, worldMatrix);

                Vector3 tMin = Vector3.ComponentMin(w0, Vector3.ComponentMin(w1, w2));
                Vector3 tMax = Vector3.ComponentMax(w0, Vector3.ComponentMax(w1, w2));
                if (!ObbAabbOverlap(center, t, b, n, half, half, halfDepth, tMin, tMax))
                    continue;

                Vector3 faceN = Vector3.Cross(w1 - w0, w2 - w0);
                if (faceN.LengthSquared < 1e-12f)
                    continue;
                faceN.Normalize();
                // Keep sides / grazing faces so the stamp wraps ledges; skip clear backs.
                if (Vector3.Dot(faceN, n) < MinFacingDot)
                    continue;

                poly.Clear();
                poly.Add(w0);
                poly.Add(w1);
                poly.Add(w2);

                bool alive = true;
                for (int a = 0; a < clipAxes.Length && alive; a++)
                {
                    Vector3 axis = clipAxes[a].axis;
                    float limit = clipAxes[a].limit;
                    if (!ClipPolygonHalfSpace(poly, center, axis, limit, clipped, scratch))
                    {
                        alive = false;
                        break;
                    }
                    poly.Clear();
                    poly.AddRange(clipped);
                    if (!ClipPolygonHalfSpace(poly, center, -axis, limit, clipped, scratch))
                    {
                        alive = false;
                        break;
                    }
                    poly.Clear();
                    poly.AddRange(clipped);
                }

                if (!alive || poly.Count < 3)
                    continue;

                uint baseIdx = (uint)outVerts.Count;
                for (int v = 0; v < poly.Count; v++)
                {
                    Vector3 wp = poly[v] + faceN * normalBias;
                    Vector3 local = WorldToLocal(wp, center, t, n, b);
                    // V is flipped so albedo reads upright when viewing along -normal (typical top-down stamp).
                    Vector2 uv = new Vector2(
                        Vector3.Dot(wp - center, t) / size + 0.5f,
                        0.5f - Vector3.Dot(wp - center, b) / size);
                    Vector3 localN = Vector3.TransformNormal(faceN, basisInv);
                    if (localN.LengthSquared < 1e-10f)
                        localN = Vector3.UnitY;
                    else
                        localN.Normalize();
                    outVerts.Add(new Vertex(local, localN, uv, Vector3.UnitX, Vector4.One));
                }

                for (int v = 1; v < poly.Count - 1; v++)
                {
                    // Preserve source triangle winding through the clip fan.
                    outInds.Add(baseIdx);
                    outInds.Add(baseIdx + (uint)v);
                    outInds.Add(baseIdx + (uint)(v + 1));
                }
            }
        }

        private static HashSet<GraphNode> BuildIgnoreSet(IEnumerable<GraphNode>? ignoreNodes)
        {
            var set = new HashSet<GraphNode>();
            if (ignoreNodes == null)
                return set;
            foreach (var n in ignoreNodes)
            {
                if (n != null)
                    set.Add(n);
            }
            return set;
        }

        /// <summary>
        /// Camera-aligned orthonormal frame on the hit plane so albedo stays upright from
        /// the viewer's POV on floors, walls, and ceilings (projector basis with screen-up /
        /// screen-right projected onto the surface).
        /// </summary>
        public static void BuildBasisFromCamera(
            Vector3 normal,
            Vector3 camRight,
            Vector3 camUp,
            Vector3 camForward,
            out Vector3 tangent,
            out Vector3 bitangent)
        {
            Vector3 n = normal.LengthSquared > 1e-10f ? normal.Normalized() : Vector3.UnitY;

            // Texture "up" = camera up on the surface; when looking along cam-up (floors/
            // ceilings), screen-up is -forward on that plane instead.
            Vector3 preferredUp = ProjectOnPlane(camUp, n);
            if (preferredUp.LengthSquared < 1e-8f)
                preferredUp = ProjectOnPlane(-camForward, n);
            if (preferredUp.LengthSquared < 1e-8f)
                preferredUp = ProjectOnPlane(MathF.Abs(n.Y) < 0.99f ? Vector3.UnitY : Vector3.UnitX, n);
            preferredUp.Normalize();

            // Right-handed local frame: X=tangent (U / screen-right), Y=normal, Z=bitangent (V / texture up).
            // Cross(up, n) ≈ camera-right on walls you're facing; Cross(n, t) rebuilds up.
            tangent = Vector3.Cross(preferredUp, n);
            if (tangent.LengthSquared < 1e-10f)
            {
                Vector3 fallbackRight = ProjectOnPlane(camRight, n);
                if (fallbackRight.LengthSquared < 1e-10f)
                    fallbackRight = MathF.Abs(n.Y) < 0.99f ? Vector3.UnitX : Vector3.UnitZ;
                tangent = fallbackRight;
            }
            tangent.Normalize();
            bitangent = Vector3.Cross(n, tangent);
            if (bitangent.LengthSquared < 1e-10f)
            {
                bitangent = preferredUp;
                tangent = Vector3.Cross(bitangent, n).Normalized();
                bitangent = Vector3.Cross(n, tangent);
            }
            bitangent.Normalize();
            tangent = Vector3.Cross(bitangent, n).Normalized();
            bitangent = Vector3.Cross(n, tangent).Normalized();

            // Single 180° resolve: keep +V on the preferred-up side (also keeps +U screen-right).
            if (Vector3.Dot(bitangent, preferredUp) < 0f)
            {
                bitangent = -bitangent;
                tangent = -tangent;
            }
        }

        /// <summary>Legacy hint-based basis (world axis fallback). Prefer <see cref="BuildBasisFromCamera"/> for painting.</summary>
        public static void BuildBasis(Vector3 normal, Vector3 hint, out Vector3 tangent, out Vector3 bitangent)
        {
            Vector3 n = normal.LengthSquared > 1e-10f ? normal.Normalized() : Vector3.UnitY;
            Vector3 h = hint.LengthSquared > 1e-10f ? hint.Normalized() : Vector3.UnitY;
            Vector3 preferredUp = ProjectOnPlane(h, n);
            if (preferredUp.LengthSquared < 1e-8f)
                preferredUp = ProjectOnPlane(MathF.Abs(n.Y) < 0.99f ? Vector3.UnitY : Vector3.UnitX, n);
            preferredUp.Normalize();
            BuildBasisFromCamera(n, Vector3.Cross(preferredUp, n), preferredUp, -n, out tangent, out bitangent);
        }

        private static Vector3 ProjectOnPlane(Vector3 v, Vector3 planeNormal)
        {
            return v - planeNormal * Vector3.Dot(v, planeNormal);
        }

        public static Matrix4 BuildBasisMatrix(Vector3 tangent, Vector3 normal, Vector3 bitangent)
        {
            return new Matrix4(
                new Vector4(tangent.X, tangent.Y, tangent.Z, 0f),
                new Vector4(normal.X, normal.Y, normal.Z, 0f),
                new Vector4(bitangent.X, bitangent.Y, bitangent.Z, 0f),
                new Vector4(0f, 0f, 0f, 1f));
        }

        private static Vector3 WorldToLocal(Vector3 world, Vector3 center, Vector3 t, Vector3 n, Vector3 b)
        {
            Vector3 d = world - center;
            return new Vector3(Vector3.Dot(d, t), Vector3.Dot(d, n), Vector3.Dot(d, b));
        }

        private static void BuildFallbackQuad(float half, List<Vertex> verts, List<uint> inds)
        {
            verts.Clear();
            inds.Clear();
            float bias = 0.002f;
            // Match ProjectMeshInto V flip: -bitangent → V=1, +bitangent → V=0.
            verts.Add(new Vertex(new Vector3(-half, bias, -half), Vector3.UnitY, new Vector2(0, 1), Vector3.UnitX, Vector4.One));
            verts.Add(new Vertex(new Vector3( half, bias, -half), Vector3.UnitY, new Vector2(1, 1), Vector3.UnitX, Vector4.One));
            verts.Add(new Vertex(new Vector3( half, bias,  half), Vector3.UnitY, new Vector2(1, 0), Vector3.UnitX, Vector4.One));
            verts.Add(new Vertex(new Vector3(-half, bias,  half), Vector3.UnitY, new Vector2(0, 0), Vector3.UnitX, Vector4.One));
            inds.Add(0); inds.Add(2); inds.Add(1);
            inds.Add(0); inds.Add(3); inds.Add(2);
        }

        /// <summary>Keeps points where dot(p - center, axis) &lt;= limit.</summary>
        private static bool ClipPolygonHalfSpace(
            List<Vector3> input,
            Vector3 center,
            Vector3 axis,
            float limit,
            List<Vector3> output,
            List<Vector3> scratch)
        {
            output.Clear();
            if (input.Count == 0)
                return false;

            scratch.Clear();
            for (int i = 0; i < input.Count; i++)
            {
                Vector3 cur = input[i];
                Vector3 prev = input[(i + input.Count - 1) % input.Count];
                float curD = Vector3.Dot(cur - center, axis) - limit;
                float prevD = Vector3.Dot(prev - center, axis) - limit;
                bool curIn = curD <= Epsilon;
                bool prevIn = prevD <= Epsilon;

                if (curIn)
                {
                    if (!prevIn)
                        scratch.Add(Intersect(prev, prevD, cur, curD));
                    scratch.Add(cur);
                }
                else if (prevIn)
                {
                    scratch.Add(Intersect(prev, prevD, cur, curD));
                }
            }

            output.AddRange(scratch);
            return output.Count >= 3;
        }

        private static Vector3 Intersect(Vector3 a, float da, Vector3 b, float db)
        {
            float t = da / (da - db);
            t = Math.Clamp(t, 0f, 1f);
            return a + (b - a) * t;
        }

        private static bool ObbAabbOverlap(
            Vector3 center, Vector3 t, Vector3 b, Vector3 n,
            float ht, float hb, float hn,
            Vector3 aabbMin, Vector3 aabbMax)
        {
            Vector3 ext =
                new Vector3(MathF.Abs(t.X), MathF.Abs(t.Y), MathF.Abs(t.Z)) * ht +
                new Vector3(MathF.Abs(b.X), MathF.Abs(b.Y), MathF.Abs(b.Z)) * hb +
                new Vector3(MathF.Abs(n.X), MathF.Abs(n.Y), MathF.Abs(n.Z)) * hn;
            Vector3 oMin = center - ext;
            Vector3 oMax = center + ext;
            return aabbMin.X <= oMax.X && aabbMax.X >= oMin.X
                && aabbMin.Y <= oMax.Y && aabbMax.Y >= oMin.Y
                && aabbMin.Z <= oMax.Z && aabbMax.Z >= oMin.Z;
        }
    }
}
