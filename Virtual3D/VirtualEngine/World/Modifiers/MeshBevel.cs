using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Draw;

namespace Virtual3D.World.Modifiers
{
    /// <summary>
    /// Edge bevel (Blender offset-meet + poly-pattern).
    /// 1. Weld triangle soup and merge coplanar tris into n-gons.
    /// 2. Inset each face by intersecting offset edge lines (offset_meet).
    /// 3. Replace each beveled edge with a strip between the two inset edges.
    /// 4. Replace each original vertex with the n-gon of incident inset corners
    ///    (original vertex is discarded — no hub spike).
    /// </summary>
    public static class MeshBevel
    {
        private const float WeldEps = 1e-5f;
        private const float CoplanarDot = 0.999f;

        public readonly struct BevelResult
        {
            public Vertex[] Vertices { get; init; }
            public uint[] Indices { get; init; }
            public int SkippedEdges { get; init; }
            public int BeveledEdges { get; init; }
        }

        public static BevelResult Apply(
            Vertex[] sourceVertices,
            uint[] sourceIndices,
            float width,
            int segments,
            float angleLimitDegrees,
            ISet<ulong>? edgeMask)
        {
            if (sourceVertices == null || sourceVertices.Length == 0
                || sourceIndices == null || sourceIndices.Length < 3
                || width <= 1e-8f)
            {
                return CloneResult(sourceVertices, sourceIndices);
            }

            segments = Math.Clamp(segments, 1, 6);

            Weld(sourceVertices, out Vector3[] weldPos, out int[] srcToWeld);

            var tris = new List<TriFace>();
            for (int i = 0; i + 2 < sourceIndices.Length; i += 3)
            {
                int s0 = (int)sourceIndices[i];
                int s1 = (int)sourceIndices[i + 1];
                int s2 = (int)sourceIndices[i + 2];
                if ((uint)s0 >= sourceVertices.Length
                    || (uint)s1 >= sourceVertices.Length
                    || (uint)s2 >= sourceVertices.Length)
                    continue;

                int w0 = srcToWeld[s0], w1 = srcToWeld[s1], w2 = srcToWeld[s2];
                if (w0 == w1 || w1 == w2 || w2 == w0)
                    continue;

                Vector3 n = Vector3.Cross(weldPos[w1] - weldPos[w0], weldPos[w2] - weldPos[w0]);
                if (n.LengthSquared < 1e-16f)
                    continue;
                n.Normalize();

                tris.Add(new TriFace
                {
                    W0 = w0, W1 = w1, W2 = w2,
                    S0 = s0, S1 = s1, S2 = s2,
                    Normal = n
                });
            }

            if (tris.Count == 0)
                return CloneResult(sourceVertices, sourceIndices);

            var faces = MergeCoplanarFaces(tris, weldPos);
            if (faces.Count == 0)
                return CloneResult(sourceVertices, sourceIndices);

            var edgeMap = new Dictionary<ulong, FaceEdge>();
            for (int fi = 0; fi < faces.Count; fi++)
            {
                var loop = faces[fi].Loop;
                int n = loop.Count;
                for (int e = 0; e < n; e++)
                {
                    int a = loop[e];
                    int b = loop[(e + 1) % n];
                    ulong key = EdgeKey(a, b);
                    if (!edgeMap.TryGetValue(key, out var rec))
                    {
                        rec = new FaceEdge { A = Math.Min(a, b), B = Math.Max(a, b) };
                        edgeMap[key] = rec;
                    }
                    if (rec.Face0 < 0)
                    {
                        rec.Face0 = fi;
                        rec.Edge0 = e;
                    }
                    else if (rec.Face1 < 0)
                    {
                        rec.Face1 = fi;
                        rec.Edge1 = e;
                    }
                    else
                    {
                        rec.NonManifold = true;
                    }
                }
            }

            var selected = new HashSet<ulong>();
            int skipped = 0;
            foreach (var kv in edgeMap)
            {
                var rec = kv.Value;
                if (rec.NonManifold || rec.Face0 < 0 || rec.Face1 < 0)
                {
                    skipped++;
                    continue;
                }

                if (edgeMask != null && !edgeMask.Contains(kv.Key))
                    continue;

                if (angleLimitDegrees >= 0f)
                {
                    float dihedral = DihedralDegrees(faces[rec.Face0].Normal, faces[rec.Face1].Normal);
                    if (dihedral + 1e-3f < angleLimitDegrees)
                        continue;
                }

                selected.Add(kv.Key);
            }

            if (selected.Count == 0)
                return CloneResult(sourceVertices, sourceIndices);

            // Overlap clamp: two insets share an edge, so width < half edge length.
            float maxW = width;
            foreach (ulong key in selected)
            {
                var rec = edgeMap[key];
                float len = (weldPos[rec.B] - weldPos[rec.A]).Length;
                maxW = Math.Min(maxW, len * 0.45f);
            }
            if (maxW < 1e-6f)
                return CloneResult(sourceVertices, sourceIndices);

            var cornerOut = new Dictionary<long, int>();
            var outVerts = new List<Vertex>(sourceVertices.Length * 4);
            var outIdx = new List<uint>(sourceIndices.Length * 4);

            for (int fi = 0; fi < faces.Count; fi++)
            {
                var face = faces[fi];
                var loop = face.Loop;
                int n = loop.Count;
                var insetIdx = new int[n];

                for (int i = 0; i < n; i++)
                {
                    int vPrev = loop[(i + n - 1) % n];
                    int v = loop[i];
                    int vNext = loop[(i + 1) % n];

                    ulong keyIn = EdgeKey(vPrev, v);
                    ulong keyOut = EdgeKey(v, vNext);
                    float wIn = selected.Contains(keyIn) ? maxW : 0f;
                    float wOut = selected.Contains(keyOut) ? maxW : 0f;

                    Vector3 pos = OffsetMeet(
                        weldPos[v], weldPos[vPrev], weldPos[vNext],
                        face.Normal, face.Centroid, wIn, wOut);

                    Vector2 uv = SampleUv(sourceVertices, face, v);
                    uint col = SampleColor(sourceVertices, face, v);
                    insetIdx[i] = AddVert(outVerts, pos, face.Normal, uv, col);
                    cornerOut[PackCorner(fi, v)] = insetIdx[i];
                }

                EmitPolygon(outIdx, insetIdx, face.Normal, outVerts);
            }

            foreach (ulong key in selected)
            {
                var rec = edgeMap[key];
                if (!cornerOut.TryGetValue(PackCorner(rec.Face0, rec.A), out int a0)
                    || !cornerOut.TryGetValue(PackCorner(rec.Face0, rec.B), out int b0)
                    || !cornerOut.TryGetValue(PackCorner(rec.Face1, rec.A), out int a1)
                    || !cornerOut.TryGetValue(PackCorner(rec.Face1, rec.B), out int b1))
                {
                    skipped++;
                    continue;
                }

                Vector3 outward = faces[rec.Face0].Normal + faces[rec.Face1].Normal;
                EmitBevelStrip(
                    outVerts, outIdx,
                    a0, b0, a1, b1,
                    weldPos[rec.A], weldPos[rec.B],
                    outward, maxW, segments,
                    out rec.ProfileA, out rec.ProfileB);
            }

            // Vertex meshes: fill between the edge-profile arcs (Blender Adj / spherical octant).
            // 1-segment is a flat n-gon; extra segments must continue those arcs or corners notch.
            var incident = new Dictionary<int, List<FaceEdge>>();
            foreach (ulong key in selected)
            {
                var rec = edgeMap[key];
                AddIncident(incident, rec.A, rec);
                AddIncident(incident, rec.B, rec);
            }

            foreach (var kv in incident)
            {
                if (kv.Value.Count < 3)
                    continue;

                Vector3 outward = Vector3.Zero;
                foreach (var rec in kv.Value)
                {
                    outward += faces[rec.Face0].Normal;
                    outward += faces[rec.Face1].Normal;
                }
                if (outward.LengthSquared < 1e-12f)
                    continue;
                outward.Normalize();

                var profiles = ChainProfiles(kv.Key, kv.Value);
                if (profiles == null || profiles.Count < 3)
                    continue;

                if (profiles.Count == 3)
                    EmitCornerGrid(outVerts, outIdx, weldPos[kv.Key], profiles, outward, segments);
                else
                    EmitCornerFan(outVerts, outIdx, weldPos[kv.Key], profiles, outward);
            }

            var vertArr = outVerts.ToArray();
            var idxArr = outIdx.ToArray();
            if (idxArr.Length >= 3)
                MeshTangentSpace.Recalculate(vertArr, idxArr, rebuildNormals: true);

            return new BevelResult
            {
                Vertices = vertArr,
                Indices = idxArr,
                SkippedEdges = skipped,
                BeveledEdges = selected.Count
            };
        }

        public static ulong EdgeKey(int a, int b)
        {
            uint lo = (uint)Math.Min(a, b);
            uint hi = (uint)Math.Max(a, b);
            return ((ulong)lo << 32) | hi;
        }

        private static BevelResult CloneResult(Vertex[]? verts, uint[]? indices)
        {
            var v = verts ?? Array.Empty<Vertex>();
            var i = indices ?? Array.Empty<uint>();
            var vc = new Vertex[v.Length];
            Array.Copy(v, vc, v.Length);
            var ic = new uint[i.Length];
            Array.Copy(i, ic, i.Length);
            return new BevelResult { Vertices = vc, Indices = ic };
        }

        private static void Weld(Vertex[] src, out Vector3[] weldPos, out int[] srcToWeld)
        {
            float inv = 1f / WeldEps;
            var map = new Dictionary<(int, int, int), int>();
            var positions = new List<Vector3>();
            srcToWeld = new int[src.Length];
            for (int i = 0; i < src.Length; i++)
            {
                Vector3 p = src[i].Position;
                var key = (
                    (int)MathF.Round(p.X * inv),
                    (int)MathF.Round(p.Y * inv),
                    (int)MathF.Round(p.Z * inv));
                if (!map.TryGetValue(key, out int wi))
                {
                    wi = positions.Count;
                    map[key] = wi;
                    positions.Add(p);
                }
                srcToWeld[i] = wi;
            }
            weldPos = positions.ToArray();
        }

        private static List<PolyFace> MergeCoplanarFaces(List<TriFace> tris, Vector3[] weldPos)
        {
            int n = tris.Count;
            var edgeTris = new Dictionary<ulong, List<int>>();
            for (int ti = 0; ti < n; ti++)
            {
                var t = tris[ti];
                AddEdgeTri(edgeTris, t.W0, t.W1, ti);
                AddEdgeTri(edgeTris, t.W1, t.W2, ti);
                AddEdgeTri(edgeTris, t.W2, t.W0, ti);
            }

            var neighbors = new List<int>[n];
            for (int i = 0; i < n; i++)
                neighbors[i] = new List<int>(3);

            foreach (var list in edgeTris.Values)
            {
                if (list.Count != 2)
                    continue;
                int t0 = list[0], t1 = list[1];
                if (Vector3.Dot(tris[t0].Normal, tris[t1].Normal) < CoplanarDot)
                    continue;
                neighbors[t0].Add(t1);
                neighbors[t1].Add(t0);
            }

            var visited = new bool[n];
            var faces = new List<PolyFace>();

            for (int seed = 0; seed < n; seed++)
            {
                if (visited[seed])
                    continue;

                var group = new List<int>();
                var q = new Queue<int>();
                q.Enqueue(seed);
                visited[seed] = true;
                while (q.Count > 0)
                {
                    int t = q.Dequeue();
                    group.Add(t);
                    foreach (int nb in neighbors[t])
                    {
                        if (visited[nb]) continue;
                        visited[nb] = true;
                        q.Enqueue(nb);
                    }
                }

                Vector3 avgN = Vector3.Zero;
                foreach (int t in group)
                    avgN += tris[t].Normal;
                if (avgN.LengthSquared < 1e-12f)
                    continue;
                avgN.Normalize();

                var loop = ExtractBoundary(group, tris);
                if (loop == null || loop.Count < 3)
                    continue;

                if (SignedArea(loop, weldPos, avgN) < 0f)
                    loop.Reverse();

                Vector3 centroid = Vector3.Zero;
                foreach (int v in loop)
                    centroid += weldPos[v];
                centroid /= loop.Count;

                var srcByWeld = new Dictionary<int, int>();
                foreach (int t in group)
                {
                    var tf = tris[t];
                    srcByWeld[tf.W0] = tf.S0;
                    srcByWeld[tf.W1] = tf.S1;
                    srcByWeld[tf.W2] = tf.S2;
                }

                faces.Add(new PolyFace
                {
                    Loop = loop,
                    Normal = avgN,
                    Centroid = centroid,
                    SrcByWeld = srcByWeld
                });
            }

            return faces;
        }

        private static void AddEdgeTri(Dictionary<ulong, List<int>> map, int a, int b, int tri)
        {
            ulong key = EdgeKey(a, b);
            if (!map.TryGetValue(key, out var list))
            {
                list = new List<int>(2);
                map[key] = list;
            }
            list.Add(tri);
        }

        /// <summary>
        /// Boundary of a triangle group: directed edges that are not cancelled by an opposite twin.
        /// </summary>
        private static List<int>? ExtractBoundary(List<int> group, List<TriFace> tris)
        {
            var net = new Dictionary<(int a, int b), int>();
            void AddDir(int a, int b)
            {
                var fwd = (a, b);
                var rev = (b, a);
                if (net.TryGetValue(rev, out int rc) && rc > 0)
                {
                    net[rev] = rc - 1;
                    if (net[rev] == 0)
                        net.Remove(rev);
                    return;
                }
                net.TryGetValue(fwd, out int fc);
                net[fwd] = fc + 1;
            }

            foreach (int ti in group)
            {
                var t = tris[ti];
                AddDir(t.W0, t.W1);
                AddDir(t.W1, t.W2);
                AddDir(t.W2, t.W0);
            }

            var next = new Dictionary<int, int>();
            foreach (var kv in net)
            {
                if (kv.Value <= 0)
                    continue;
                // Simple faces: one outgoing per vertex.
                if (next.ContainsKey(kv.Key.a))
                    return null;
                next[kv.Key.a] = kv.Key.b;
            }

            if (next.Count < 3)
                return null;

            int start = -1;
            foreach (var k in next.Keys)
            {
                start = k;
                break;
            }

            var loop = new List<int>(next.Count);
            int cur = start;
            for (int guard = 0; guard <= next.Count; guard++)
            {
                loop.Add(cur);
                if (!next.TryGetValue(cur, out int nxt))
                    return null;
                cur = nxt;
                if (cur == start)
                    return loop.Count >= 3 ? loop : null;
            }
            return null;
        }

        private static float SignedArea(List<int> loop, Vector3[] pos, Vector3 normal)
        {
            Vector3 accum = Vector3.Zero;
            for (int i = 0; i < loop.Count; i++)
            {
                Vector3 p0 = pos[loop[i]];
                Vector3 p1 = pos[loop[(i + 1) % loop.Count]];
                accum += Vector3.Cross(p0, p1);
            }
            return Vector3.Dot(normal, accum);
        }

        /// <summary>
        /// Blender <c>offset_meet</c>: intersect the two edge-offset lines in the face plane.
        /// Width 0 on a side slides along that original edge.
        /// </summary>
        private static Vector3 OffsetMeet(
            Vector3 v, Vector3 vPrev, Vector3 vNext,
            Vector3 faceNormal, Vector3 centroid,
            float widthIn, float widthOut)
        {
            if (widthIn <= 1e-8f && widthOut <= 1e-8f)
                return v;

            Vector3 dirIn = v - vPrev;
            Vector3 dirOut = vNext - v;
            float lenIn = dirIn.Length;
            float lenOut = dirOut.Length;
            if (lenIn < 1e-8f || lenOut < 1e-8f)
                return v;
            dirIn /= lenIn;
            dirOut /= lenOut;

            Vector3 nIn = InwardPerp(faceNormal, dirIn, centroid, v);
            Vector3 nOut = InwardPerp(faceNormal, dirOut, centroid, v);

            // Offset lines through (v + n*w), parallel to the original edges.
            Vector3 off1a = v + nIn * widthIn;
            Vector3 off1b = off1a + dirIn;
            Vector3 off2a = v + nOut * widthOut;
            Vector3 off2b = off2a + dirOut;

            if (!IntersectLines(off1a, off1b, off2a, off2b, out Vector3 meet))
            {
                // Parallel: bisector fallback.
                Vector3 bis = nIn + nOut;
                if (bis.LengthSquared < 1e-12f)
                    return v + nIn * Math.Max(widthIn, widthOut);
                bis.Normalize();
                meet = v + bis * Math.Max(widthIn, widthOut);
            }

            // Keep the result in the face plane.
            meet -= faceNormal * Vector3.Dot(meet - v, faceNormal);

            // Do not slide past the adjacent vertices.
            meet = ClampAlongEdges(v, vPrev, vNext, meet, 0.45f);
            return meet;
        }

        private static Vector3 InwardPerp(Vector3 faceNormal, Vector3 edgeDir, Vector3 centroid, Vector3 v)
        {
            Vector3 n = Vector3.Cross(faceNormal, edgeDir);
            if (n.LengthSquared < 1e-12f)
                return Vector3.Zero;
            n.Normalize();
            if (Vector3.Dot(n, centroid - v) < 0f)
                n = -n;
            return n;
        }

        private static Vector3 ClampAlongEdges(Vector3 v, Vector3 vPrev, Vector3 vNext, Vector3 meet, float maxFrac)
        {
            Vector3 d = meet - v;
            float maxIn = (v - vPrev).Length * maxFrac;
            float maxOut = (vNext - v).Length * maxFrac;
            float cap = Math.Min(maxIn, maxOut);
            float len = d.Length;
            if (len > cap && len > 1e-8f)
                meet = v + d * (cap / len);
            return meet;
        }

        /// <summary>
        /// Closest-point line/line intersection (Blender isect_line_line_v3).
        /// Returns false if lines are parallel.
        /// </summary>
        private static bool IntersectLines(
            Vector3 a0, Vector3 a1, Vector3 b0, Vector3 b1, out Vector3 meet)
        {
            Vector3 da = a1 - a0;
            Vector3 db = b1 - b0;
            Vector3 r = a0 - b0;
            float a = Vector3.Dot(da, da);
            float b = Vector3.Dot(da, db);
            float c = Vector3.Dot(db, db);
            float d = Vector3.Dot(da, r);
            float e = Vector3.Dot(db, r);
            float denom = a * c - b * b;
            if (MathF.Abs(denom) < 1e-12f)
            {
                meet = a0;
                return false;
            }
            float t = (b * e - c * d) / denom;
            float s = (a * e - b * d) / denom;
            Vector3 pa = a0 + da * t;
            Vector3 pb = b0 + db * s;
            meet = (pa + pb) * 0.5f;
            return true;
        }

        private static void EmitPolygon(
            List<uint> indices,
            int[] ring,
            Vector3 outward,
            List<Vertex> verts)
        {
            if (ring.Length < 3)
                return;

            // Convex fan from first vertex (inset faces and vertex n-gons are convex).
            for (int i = 1; i + 1 < ring.Length; i++)
                EmitTri(indices, ring[0], ring[i], ring[i + 1], outward, verts);
        }

        private static void EmitTri(
            List<uint> indices, int i0, int i1, int i2, Vector3 outward, List<Vertex> verts)
        {
            Vector3 e1 = verts[i1].Position - verts[i0].Position;
            Vector3 e2 = verts[i2].Position - verts[i0].Position;
            Vector3 n = Vector3.Cross(e1, e2);
            if (Vector3.Dot(n, outward) < 0f)
                (i1, i2) = (i2, i1);
            indices.Add((uint)i0);
            indices.Add((uint)i1);
            indices.Add((uint)i2);
        }

        private static void EmitBevelStrip(
            List<Vertex> verts,
            List<uint> indices,
            int f0A, int f0B, int f1A, int f1B,
            Vector3 edgeA, Vector3 edgeB,
            Vector3 outward,
            float radius,
            int segments,
            out int[] rowA,
            out int[] rowB)
        {
            rowA = new int[segments + 1];
            rowB = new int[segments + 1];
            rowA[0] = f0A;
            rowB[0] = f0B;
            rowA[segments] = f1A;
            rowB[segments] = f1B;

            Vector3 pA0 = verts[f0A].Position;
            Vector3 pB0 = verts[f0B].Position;
            Vector3 pA1 = verts[f1A].Position;
            Vector3 pB1 = verts[f1B].Position;
            Vector2 uvA0 = verts[f0A].UV;
            Vector2 uvB0 = verts[f0B].UV;
            Vector2 uvA1 = verts[f1A].UV;
            Vector2 uvB1 = verts[f1B].UV;
            uint col = verts[f0A].PackedColor;

            Vector3 edgeDir = edgeB - edgeA;
            Vector3 centerA = RollingBallCenter(pA0, pA1, edgeDir, outward, radius);
            Vector3 centerB = RollingBallCenter(pB0, pB1, edgeDir, outward, radius);

            for (int s = 1; s < segments; s++)
            {
                float t = s / (float)segments;
                Vector3 pa = ArcAround(pA0, pA1, centerA, t);
                Vector3 pb = ArcAround(pB0, pB1, centerB, t);
                Vector3 n = pa - centerA;
                if (n.LengthSquared > 1e-12f) n.Normalize();
                else n = outward;
                rowA[s] = AddVert(verts, pa, n, uvA0 * (1 - t) + uvA1 * t, col);
                rowB[s] = AddVert(verts, pb, n, uvB0 * (1 - t) + uvB1 * t, col);
            }

            for (int s = 0; s < segments; s++)
            {
                EmitTri(indices, rowA[s], rowB[s], rowA[s + 1], outward, verts);
                EmitTri(indices, rowB[s], rowB[s + 1], rowA[s + 1], outward, verts);
            }
        }

        /// <summary>
        /// Center of the rolling-ball fillet for an edge: inward of the chord so a circle
        /// of <paramref name="radius"/> passes through both inset points (tangent to both faces).
        /// </summary>
        private static Vector3 RollingBallCenter(
            Vector3 p0, Vector3 p1, Vector3 edgeDir, Vector3 outward, float radius)
        {
            Vector3 chord = p1 - p0;
            Vector3 mid = (p0 + p1) * 0.5f;
            if (edgeDir.LengthSquared < 1e-16f)
                return mid;
            edgeDir.Normalize();

            Vector3 inward = Vector3.Cross(edgeDir, chord);
            if (inward.LengthSquared < 1e-16f)
                return mid;
            inward.Normalize();
            if (Vector3.Dot(inward, outward) > 0f)
                inward = -inward;

            float half = chord.Length * 0.5f;
            float d2 = radius * radius - half * half;
            float dist = d2 > 1e-12f ? MathF.Sqrt(d2) : 0f;
            return mid + inward * dist;
        }

        private static Vector3 ArcAround(Vector3 p0, Vector3 p1, Vector3 center, float t)
        {
            Vector3 d0 = p0 - center;
            Vector3 d1 = p1 - center;
            float r0 = d0.Length;
            float r1 = d1.Length;
            if (r0 < 1e-8f || r1 < 1e-8f)
                return Vector3.Lerp(p0, p1, t);

            d0 /= r0;
            d1 /= r1;
            float dot = MathHelper.Clamp(Vector3.Dot(d0, d1), -1f, 1f);
            float omega = MathF.Acos(dot);
            Vector3 dir;
            if (omega < 1e-4f)
            {
                dir = Vector3.Lerp(d0, d1, t);
                if (dir.LengthSquared > 1e-12f) dir.Normalize();
                else dir = d0;
            }
            else
            {
                float so = MathF.Sin(omega);
                dir = (MathF.Sin((1 - t) * omega) * d0 + MathF.Sin(t * omega) * d1) / so;
            }
            float r = r0 * (1 - t) + r1 * t;
            return center + dir * r;
        }

        /// <summary>
        /// Rolling-ball center at a 3-edge vertex: v + ½ Σ(insetCorner − v).
        /// For a cube this is the sphere center (original corner inset by Width on X, Y and Z).
        /// </summary>
        private static Vector3 CornerBallCenter(Vector3 originalVertex, Vector3 c0, Vector3 c1, Vector3 c2)
        {
            return originalVertex + 0.5f * ((c0 - originalVertex) + (c1 - originalVertex) + (c2 - originalVertex));
        }

        private static void AddIncident(Dictionary<int, List<FaceEdge>> map, int v, FaceEdge rec)
        {
            if (!map.TryGetValue(v, out var list))
            {
                list = new List<FaceEdge>();
                map[v] = list;
            }
            list.Add(rec);
        }

        private static List<int[]>? ChainProfiles(int weldVert, List<FaceEdge> edges)
        {
            var raw = new List<int[]>(edges.Count);
            foreach (var rec in edges)
            {
                int[]? p = rec.A == weldVert ? rec.ProfileA : rec.B == weldVert ? rec.ProfileB : null;
                if (p == null || p.Length < 2)
                    return null;
                raw.Add(p);
            }

            var used = new bool[raw.Count];
            var chain = new List<int[]> { (int[])raw[0].Clone() };
            used[0] = true;
            int end = chain[0][^1];

            for (int step = 1; step < raw.Count; step++)
            {
                bool found = false;
                for (int i = 0; i < raw.Count; i++)
                {
                    if (used[i])
                        continue;
                    int[] p = raw[i];
                    if (p[0] == end)
                    {
                        chain.Add((int[])p.Clone());
                        used[i] = true;
                        end = p[^1];
                        found = true;
                        break;
                    }
                    if (p[^1] == end)
                    {
                        var rev = (int[])p.Clone();
                        Array.Reverse(rev);
                        chain.Add(rev);
                        used[i] = true;
                        end = rev[^1];
                        found = true;
                        break;
                    }
                }
                if (!found)
                    return null;
            }

            return chain[^1][^1] == chain[0][0] ? chain : null;
        }

        /// <summary>
        /// Subdivide the spherical triangle bounded by 3 edge-profile arcs (cube-corner octant).
        /// Boundary vertices are reused from the strips so there are no T-junctions.
        /// </summary>
        private static void EmitCornerGrid(
            List<Vertex> verts,
            List<uint> indices,
            Vector3 originalVertex,
            List<int[]> profiles,
            Vector3 outward,
            int n)
        {
            int[] p0 = profiles[0];
            int[] p1 = profiles[1];
            int[] p2 = profiles[2];
            if (p0.Length != n + 1 || p1.Length != n + 1 || p2.Length != n + 1)
                return;

            var map = new Dictionary<(int a, int b, int c), int>();
            for (int b = 0; b <= n; b++)
                map[(n - b, b, 0)] = p0[b];
            for (int c = 0; c <= n; c++)
                map[(0, n - c, c)] = p1[c];
            for (int a = 0; a <= n; a++)
                map[(a, 0, n - a)] = p2[a];

            int c0 = p0[0], c1 = p0[n], c2 = p1[n];
            Vector3 ball = CornerBallCenter(originalVertex, verts[c0].Position, verts[c1].Position, verts[c2].Position);
            Vector3 d0 = verts[c0].Position - ball;
            Vector3 d1 = verts[c1].Position - ball;
            Vector3 d2 = verts[c2].Position - ball;
            float r0 = d0.Length, r1 = d1.Length, r2 = d2.Length;
            if (r0 > 1e-8f) d0 /= r0;
            if (r1 > 1e-8f) d1 /= r1;
            if (r2 > 1e-8f) d2 /= r2;

            for (int a = 0; a <= n; a++)
            {
                for (int b = 0; b <= n - a; b++)
                {
                    int c = n - a - b;
                    if (a == 0 || b == 0 || c == 0)
                        continue;

                    Vector3 dir = a * d0 + b * d1 + c * d2;
                    if (dir.LengthSquared < 1e-12f)
                        continue;
                    dir.Normalize();
                    float r = (a * r0 + b * r1 + c * r2) / n;
                    Vector3 pos = ball + dir * r;
                    Vector2 uv = (verts[c0].UV * a + verts[c1].UV * b + verts[c2].UV * c) / n;
                    map[(a, b, c)] = AddVert(verts, pos, dir, uv, verts[c0].PackedColor);
                }
            }

            for (int a = 0; a < n; a++)
            {
                for (int b = 0; b < n - a; b++)
                {
                    int c = n - a - b;
                    if (!map.TryGetValue((a, b, c), out int i00)
                        || !map.TryGetValue((a + 1, b, c - 1), out int i10)
                        || !map.TryGetValue((a, b + 1, c - 1), out int i01))
                        continue;

                    EmitTri(indices, i00, i10, i01, outward, verts);
                    if (c >= 2
                        && map.TryGetValue((a + 1, b + 1, c - 2), out int i11))
                    {
                        EmitTri(indices, i10, i11, i01, outward, verts);
                    }
                }
            }
        }

        private static void EmitCornerFan(
            List<Vertex> verts,
            List<uint> indices,
            Vector3 originalVertex,
            List<int[]> profiles,
            Vector3 outward)
        {
            if (profiles.Count == 0)
                return;

            int c0 = profiles[0][0];
            int c1 = profiles[0][^1];
            int c2 = profiles.Count > 1 ? profiles[1][^1] : c1;
            Vector3 center = profiles.Count >= 3
                ? CornerBallCenter(originalVertex, verts[c0].Position, verts[c1].Position, verts[c2].Position)
                : originalVertex;

            Vector3 dir = Vector3.Zero;
            float radius = 0f;
            int samples = 0;
            foreach (int[] p in profiles)
            {
                Vector3 d = verts[p[0]].Position - center;
                float r = d.Length;
                if (r > 1e-8f)
                {
                    dir += d / r;
                    radius += r;
                    samples++;
                }
            }
            if (samples == 0 || dir.LengthSquared < 1e-12f)
                return;
            dir.Normalize();
            radius /= samples;
            int hub = AddVert(verts, center + dir * radius, dir, verts[profiles[0][0]].UV, verts[profiles[0][0]].PackedColor);

            foreach (int[] p in profiles)
            {
                for (int k = 0; k + 1 < p.Length; k++)
                    EmitTri(indices, hub, p[k], p[k + 1], outward, verts);
            }
        }

        private static float DihedralDegrees(Vector3 n0, Vector3 n1)
        {
            float dot = MathHelper.Clamp(Vector3.Dot(n0, n1), -1f, 1f);
            return MathHelper.RadiansToDegrees(MathF.Acos(dot));
        }

        private static long PackCorner(int face, int weldVert) => ((long)face << 32) | (uint)weldVert;

        private static Vector2 SampleUv(Vertex[] src, PolyFace face, int weldVert)
        {
            if (face.SrcByWeld != null && face.SrcByWeld.TryGetValue(weldVert, out int s)
                && (uint)s < src.Length)
                return src[s].UV;
            return Vector2.Zero;
        }

        private static uint SampleColor(Vertex[] src, PolyFace face, int weldVert)
        {
            if (face.SrcByWeld != null && face.SrcByWeld.TryGetValue(weldVert, out int s)
                && (uint)s < src.Length)
                return src[s].PackedColor;
            return 0xFFFFFFFFu;
        }

        private static int AddVert(List<Vertex> list, Vector3 pos, Vector3 normal, Vector2 uv, uint packedColor)
        {
            var v = new Vertex(pos, normal, uv, OrthogonalTangent(normal), Vector4.One);
            if (packedColor != 0)
                v.PackedColor = packedColor;
            list.Add(v);
            return list.Count - 1;
        }

        private static Vector3 OrthogonalTangent(Vector3 normal)
        {
            Vector3 n = normal.Normalized();
            Vector3 t = Vector3.Cross(n, Vector3.UnitY);
            if (t.LengthSquared < 1e-8f)
                t = Vector3.Cross(n, Vector3.UnitX);
            return t.Normalized();
        }

        private struct TriFace
        {
            public int W0, W1, W2;
            public int S0, S1, S2;
            public Vector3 Normal;
        }

        private sealed class PolyFace
        {
            public List<int> Loop = new();
            public Vector3 Normal;
            public Vector3 Centroid;
            public Dictionary<int, int>? SrcByWeld;
        }

        private sealed class FaceEdge
        {
            public int A, B;
            public int Face0 = -1, Face1 = -1;
            public int Edge0, Edge1;
            public bool NonManifold;
            public int[]? ProfileA;
            public int[]? ProfileB;
        }
    }
}
