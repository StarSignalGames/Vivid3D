using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.World;

namespace VirtualEditor
{
    /// <summary>
    /// Depth-tested green wire overlays for <see cref="CollisionBoxNode"/>.
    /// Drawn with the editor grid pass (hardware depth or overlay-MSAA shader depth).
    /// Geometry is captured on the main thread so the record thread never rebuilds mid-drag.
    /// </summary>
    public static class CollisionBoxOverlay
    {
        /// <summary>World-space edge half-thickness (~2.25× prior DebugDraw weight at typical view distance).</summary>
        public const float EdgeHalfThickness = 0.016875f;

        private static readonly Vector4 WireColor = new(0.25f, 0.95f, 0.45f, 1f);
        private static Mesh? _mesh;
        private static Mesh? _capturedMesh;
        private static int _contentHash = int.MinValue;

        /// <summary>
        /// Rebuild (if needed) on the present/main thread. Safe to call every frame before GPU upload.
        /// </summary>
        public static void CaptureForFrame()
        {
            if (ProjectInfo.CurrentRunMode == RunMode.Playing)
            {
                _capturedMesh = null;
                return;
            }

            var graph = EditorGlobals.CurrentGraph;
            if (graph == null)
            {
                DisposeMesh();
                _capturedMesh = null;
                return;
            }

            int hash = ComputeContentHash(graph);
            if (_mesh == null || hash != _contentHash)
            {
                Rebuild(graph);
                _contentHash = hash;
            }

            _capturedMesh = _mesh != null && _mesh.IndexCount > 0 ? _mesh : null;
        }

        /// <summary>Last main-thread capture — record thread must only read this.</summary>
        public static Mesh? GetCapturedMesh()
            => _capturedMesh != null && _capturedMesh.IndexCount > 0 ? _capturedMesh : null;

        /// <summary>Alias for raster hooks; never rebuilds (use <see cref="CaptureForFrame"/> first).</summary>
        public static Mesh? GetViewportMesh() => GetCapturedMesh();

        public static void Reset()
        {
            DisposeMesh();
            _capturedMesh = null;
            _contentHash = int.MinValue;
        }

        private static int ComputeContentHash(GameGraph graph)
        {
            int h = 17;
            void Walk(GraphNode node)
            {
                if (node is CollisionBoxNode box && box.IsActive && box.IsVisible)
                {
                    h = unchecked(h * 31 + (box.StableId?.GetHashCode() ?? 0));
                    Vector3 p = box.WorldPosition;
                    Vector3 he = box.HalfExtents;
                    Quaternion q = box.WorldMatrix.ExtractRotation();
                    h = HashVec(h, p);
                    h = HashVec(h, he);
                    h = unchecked(h * 31 + q.X.GetHashCode());
                    h = unchecked(h * 31 + q.Y.GetHashCode());
                    h = unchecked(h * 31 + q.Z.GetHashCode());
                    h = unchecked(h * 31 + q.W.GetHashCode());
                    Vector3 scale = box.LocalScale;
                    h = HashVec(h, scale);
                }

                foreach (var child in node.Children)
                {
                    if (child is GraphNode gn)
                        Walk(gn);
                }
            }

            foreach (var root in graph.Roots)
                Walk(root);
            return h;
        }

        private static int HashVec(int h, Vector3 v)
        {
            // Quantize so tiny float noise does not thrash GPU mesh uploads.
            h = unchecked(h * 31 + (int)MathF.Round(v.X * 1000f));
            h = unchecked(h * 31 + (int)MathF.Round(v.Y * 1000f));
            h = unchecked(h * 31 + (int)MathF.Round(v.Z * 1000f));
            return h;
        }

        private static void Rebuild(GameGraph graph)
        {
            var vertices = new List<Vertex>(256);
            var indices = new List<uint>(512);

            float camDistScale = 1f;
            var cam = EditorGlobals.EditorCamera?.Owner;
            if (cam != null)
            {
                // Slight distance boost so wires stay readable when zoomed out.
                float d = cam.WorldPosition.Length;
                camDistScale = Math.Clamp(d * 0.02f + 0.75f, 0.75f, 2.5f);
            }

            float halfThick = EdgeHalfThickness * camDistScale;

            void Walk(GraphNode node)
            {
                if (node is CollisionBoxNode box && box.IsActive && box.IsVisible)
                    AppendBox(box, halfThick, vertices, indices);

                foreach (var child in node.Children)
                {
                    if (child is GraphNode gn)
                        Walk(gn);
                }
            }

            foreach (var root in graph.Roots)
                Walk(root);

            if (indices.Count == 0)
            {
                DisposeMesh();
                return;
            }

            var vertArr = vertices.ToArray();
            var idxArr = indices.ToArray();

            // Keep MeshId stable during translate/rotate so GPU cache stays valid.
            if (_mesh != null
                && _mesh.VertexCount == vertArr.Length
                && _mesh.IndexCount == idxArr.Length)
            {
                _mesh.ReplaceGeometry(vertArr, idxArr);
            }
            else
            {
                if (_mesh != null)
                {
                    VulkanRTManager.Current?.InvalidateMesh(_mesh);
                    _mesh.Dispose();
                    _mesh = null;
                }

                _mesh = new Mesh(vertArr, idxArr)
                {
                    ExcludeFromShadows = true
                };
            }
        }

        private static void AppendBox(
            CollisionBoxNode box,
            float halfThick,
            List<Vertex> vertices,
            List<uint> indices)
        {
            Span<Vector3> corners = stackalloc Vector3[8];
            box.GetWorldCorners(corners);

            // Edge endpoint indices into corners[] (matches oriented-box edge order).
            (int a, int b)[] edges =
            {
                (0, 1), (1, 3), (3, 2), (2, 0),
                (4, 5), (5, 7), (7, 6), (6, 4),
                (0, 4), (1, 5), (2, 6), (3, 7)
            };

            for (int i = 0; i < edges.Length; i++)
            {
                Vector3 a = corners[edges[i].a];
                Vector3 b = corners[edges[i].b];
                AddThickEdge(vertices, indices, a, b, halfThick, WireColor);
            }
        }

        private static void AddThickEdge(
            List<Vertex> vertices,
            List<uint> indices,
            Vector3 a,
            Vector3 b,
            float halfThick,
            Vector4 color)
        {
            Vector3 dir = b - a;
            float len = dir.Length;
            if (len < 1e-6f)
                return;
            dir /= len;

            Vector3 up = MathF.Abs(Vector3.Dot(dir, Vector3.UnitY)) > 0.92f ? Vector3.UnitX : Vector3.UnitY;
            Vector3 side = Vector3.Normalize(Vector3.Cross(dir, up));
            Vector3 nrm = Vector3.Normalize(Vector3.Cross(side, dir));

            Vector3 sx = side * halfThick;
            Vector3 sy = nrm * halfThick;

            // 8 corners of a thin box along the edge.
            Vector3[] c = new Vector3[8];
            c[0] = a - sx - sy;
            c[1] = a + sx - sy;
            c[2] = a + sx + sy;
            c[3] = a - sx + sy;
            c[4] = b - sx - sy;
            c[5] = b + sx - sy;
            c[6] = b + sx + sy;
            c[7] = b - sx + sy;

            uint baseIndex = (uint)vertices.Count;
            for (int i = 0; i < 8; i++)
                vertices.Add(new Vertex(c[i], nrm, Vector2.Zero, side, color));

            uint[] boxIdx =
            {
                0, 1, 2, 2, 3, 0,
                4, 6, 5, 6, 4, 7,
                0, 4, 5, 5, 1, 0,
                2, 6, 7, 7, 3, 2,
                1, 5, 6, 6, 2, 1,
                0, 3, 7, 7, 4, 0
            };
            for (int i = 0; i < boxIdx.Length; i++)
                indices.Add(baseIndex + boxIdx[i]);
        }

        private static void DisposeMesh()
        {
            if (_mesh == null)
                return;
            VulkanRTManager.Current?.InvalidateMesh(_mesh);
            _mesh.Dispose();
            _mesh = null;
        }
    }
}
