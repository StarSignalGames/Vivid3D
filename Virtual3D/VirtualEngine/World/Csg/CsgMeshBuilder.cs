using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Draw;

namespace Virtual3D.World.Csg
{
    internal static class CsgMeshBuilder
    {
        public static CsgLibrary.CsgSolid FromGraphNode(GraphNode node, Matrix4 targetSpace)
        {
            var polygons = new List<CsgLibrary.CsgPolygon>();
            CollectNodePolygons(node, node.WorldMatrix, targetSpace, polygons);
            if (polygons.Count == 0)
                throw new InvalidOperationException($"Node '{node.Name}' has no mesh geometry.");
            return CsgLibrary.CsgSolid.FromPolygons(polygons);
        }

        public static Mesh ToMesh(IEnumerable<CsgLibrary.CsgPolygon> polygons)
        {
            var vertices = new List<Vertex>();
            var indices = new List<uint>();
            var dedupe = new Dictionary<(Vector3 Pos, Vector3 Normal), uint>();

            foreach (var poly in polygons)
            {
                if (poly.Vertices.Length < 3) continue;
                for (int i = 1; i < poly.Vertices.Length - 1; i++)
                    AddTriangle(
                        poly.Vertices[0],
                        poly.Vertices[i],
                        poly.Vertices[i + 1],
                        vertices,
                        indices,
                        dedupe);
            }

            if (indices.Count == 0)
                throw new InvalidOperationException("CSG produced an empty mesh.");

            return new Mesh(vertices.ToArray(), indices.ToArray());
        }

        private static void CollectNodePolygons(
            GraphNode node,
            Matrix4 nodeWorld,
            Matrix4 editLocalFromWorld,
            List<CsgLibrary.CsgPolygon> output)
        {
            if (!node.IsActive) return;

            // Row-vector convention (OpenTK): local -> edit space = nodeWorld * editLocalFromWorld
            Matrix4 toEditLocal = nodeWorld * editLocalFromWorld;

            foreach (var comp in node.Components)
            {
                if (!comp.IsEnabled) continue;
                Mesh? mesh = comp is StaticMeshComponent sm ? sm.Mesh : comp is SkeletalMeshComponent sk ? sk.Mesh : null;
                if (mesh?.Vertices == null || mesh.Indices == null) continue;

                for (int i = 0; i < mesh.Indices.Length; i += 3)
                {
                    var v0 = TransformVertex(mesh.Vertices[mesh.Indices[i]], toEditLocal);
                    var v1 = TransformVertex(mesh.Vertices[mesh.Indices[i + 1]], toEditLocal);
                    var v2 = TransformVertex(mesh.Vertices[mesh.Indices[i + 2]], toEditLocal);
                    output.Add(new CsgLibrary.CsgPolygon(new[] { v0, v1, v2 }));
                }
            }

            foreach (var child in node.Children)
            {
                if (child is GraphNode childNode)
                    CollectNodePolygons(childNode, childNode.WorldMatrix, editLocalFromWorld, output);
            }
        }

        private static CsgLibrary.CsgVertex TransformVertex(Vertex v, Matrix4 matrix)
        {
            Vector3 pos = Vector3.TransformPosition(v.Position, matrix);
            Vector3 normal = TransformNormalScaled(UnpackNormal(v.PackedNormal), matrix);
            return new CsgLibrary.CsgVertex(pos, normal);
        }

        private static Vector3 TransformNormalScaled(Vector3 normal, Matrix4 matrix)
        {
            if (Math.Abs(matrix.Determinant) < 1e-8f)
                return normal.Normalized();

            Matrix4 inv = matrix.Inverted();

            // Inverse-transpose of the linear 3x3 (row-vector normal transform).
            Vector3 n = new Vector3(
                normal.X * inv.M11 + normal.Y * inv.M12 + normal.Z * inv.M13,
                normal.X * inv.M21 + normal.Y * inv.M22 + normal.Z * inv.M23,
                normal.X * inv.M31 + normal.Y * inv.M32 + normal.Z * inv.M33);

            return n.LengthSquared > 1e-8f ? n.Normalized() : Vector3.UnitY;
        }

        private static void AddTriangle(
            CsgLibrary.CsgVertex a,
            CsgLibrary.CsgVertex b,
            CsgLibrary.CsgVertex c,
            List<Vertex> vertices,
            List<uint> indices,
            Dictionary<(Vector3 Pos, Vector3 Normal), uint> dedupe)
        {
            uint ia = AddVertex(a, vertices, dedupe);
            uint ib = AddVertex(b, vertices, dedupe);
            uint ic = AddVertex(c, vertices, dedupe);
            if (ia == ib || ib == ic || ic == ia) return;
            indices.Add(ia);
            indices.Add(ib);
            indices.Add(ic);
        }

        private static uint AddVertex(
            CsgLibrary.CsgVertex v,
            List<Vertex> vertices,
            Dictionary<(Vector3 Pos, Vector3 Normal), uint> dedupe)
        {
            var key = (Quantize(v.Pos), Quantize(v.Normal));
            if (dedupe.TryGetValue(key, out uint index)) return index;

            index = (uint)vertices.Count;
            dedupe[key] = index;
            Vector2 uv = new Vector2(v.Pos.X * 0.25f - v.Pos.Z * 0.25f, v.Pos.Y * 0.25f);
            vertices.Add(new Vertex(v.Pos, v.Normal, uv, Vector3.UnitX, Vector4.One));
            return index;
        }

        private static Vector3 Quantize(Vector3 v) =>
            new Vector3(
                MathF.Round(v.X, 5),
                MathF.Round(v.Y, 5),
                MathF.Round(v.Z, 5));

        private static Vector3 UnpackNormal(uint packed)
        {
            float x = ((packed & 1023) / 1023.0f) * 2f - 1f;
            float y = (((packed >> 10) & 1023) / 1023.0f) * 2f - 1f;
            float z = (((packed >> 20) & 1023) / 1023.0f) * 2f - 1f;
            return new Vector3(x, y, z).Normalized();
        }
    }
}
