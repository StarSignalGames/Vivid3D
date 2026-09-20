using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Draw;
using Virtual3D.World;

namespace VirtualEditor
{
    /// <summary>LMB / Shift+LMB component picking for Mesh Edit Mode.</summary>
    public static class MeshEditPicker
    {
        private static readonly List<NodeComponent> Comps = new();
        private static readonly List<CompAccel> Accel = new();
        private static int _accelStamp = int.MinValue;
        private static Matrix4 _viewProj;

        public static bool TryPick(
            float mouseX,
            float mouseY,
            CameraComponent camera,
            Vector2 viewportSize,
            bool additive)
        {
            if (!MeshEditSession.IsActive || MeshEditSession.TargetNode == null)
                return false;
            if (!GameGraph.TryScreenToWorldRay(camera, new Vector2(mouseX, mouseY), viewportSize, out Vector3 rayStart, out Vector3 rayEnd))
                return false;

            Vector3 dir = rayEnd - rayStart;
            float maxDist = dir.Length;
            if (maxDist <= 1e-6f)
                return false;
            dir /= maxDist;

            MeshEditSession.CollectTargetMeshes(Comps);
            _viewProj = camera.GetViewMatrix() * camera.GetProjectionMatrix();
            EnsureAccel();
            ProjectScreens(viewportSize);

            RayCastHit best = RayCastHit.Miss;
            foreach (var comp in Comps)
            {
                var hit = MeshPickUtility.IntersectComponent(comp, rayStart, dir, maxDist);
                if (hit.Hit && hit.Distance < best.Distance)
                    best = hit;
            }

            return MeshEditSession.ComponentMode switch
            {
                MeshEditComponentMode.Triangles => PickFace(best, additive),
                MeshEditComponentMode.Lines => PickEdge(best, mouseX, mouseY, additive),
                _ => PickVertex(best, mouseX, mouseY, additive)
            };
        }

        private static bool PickFace(RayCastHit hit, bool additive)
        {
            if (!hit.Hit || hit.HitComponent == null || hit.TriangleIndex < 0)
            {
                if (!additive)
                    MeshEditSession.ClearSelection();
                return hit.Hit;
            }

            MeshEditSession.SelectFaces(ExpandCoincidentFaces(hit.HitComponent, hit.TriangleIndex), additive);
            return true;
        }

        private static bool PickVertex(
            RayCastHit hit,
            float mouseX,
            float mouseY,
            bool additive)
        {
            if (TryNearestVertex(mouseX, mouseY, out NodeComponent? comp, out int index))
            {
                MeshEditSession.SelectVertices(ExpandCoincidentVertices(comp!, index), additive);
                return true;
            }

            if (hit.Hit && hit.HitComponent != null && hit.TriangleIndex >= 0)
            {
                CompAccel? acc = FindAccel(hit.HitComponent);
                if (acc != null)
                {
                    uint[] indices = acc.Mesh.Indices;
                    int baseIdx = hit.TriangleIndex * 3;
                    if (baseIdx + 2 < indices.Length)
                    {
                        int bestI = ClosestOfThree(
                            mouseX, mouseY, acc,
                            (int)indices[baseIdx],
                            (int)indices[baseIdx + 1],
                            (int)indices[baseIdx + 2]);
                        if (bestI >= 0)
                        {
                            MeshEditSession.SelectVertices(ExpandCoincidentVertices(hit.HitComponent, bestI), additive);
                            return true;
                        }
                    }
                }
            }

            if (!additive)
                MeshEditSession.ClearSelection();
            return false;
        }

        private static bool PickEdge(
            RayCastHit hit,
            float mouseX,
            float mouseY,
            bool additive)
        {
            if (TryNearestEdge(mouseX, mouseY, out NodeComponent? comp, out int a, out int b))
            {
                MeshEditSession.SelectEdges(ExpandCoincidentEdges(comp!, a, b), additive);
                return true;
            }

            if (hit.Hit && hit.HitComponent != null && hit.TriangleIndex >= 0)
            {
                CompAccel? acc = FindAccel(hit.HitComponent);
                if (acc != null)
                {
                    uint[] indices = acc.Mesh.Indices;
                    int baseIdx = hit.TriangleIndex * 3;
                    if (baseIdx + 2 < indices.Length)
                    {
                        ClosestEdgeOfTriangle(
                            mouseX, mouseY, acc,
                            (int)indices[baseIdx],
                            (int)indices[baseIdx + 1],
                            (int)indices[baseIdx + 2],
                            out int ea, out int eb);
                        MeshEditSession.SelectEdges(ExpandCoincidentEdges(hit.HitComponent, ea, eb), additive);
                        return true;
                    }
                }
            }

            if (!additive)
                MeshEditSession.ClearSelection();
            return false;
        }

        private static bool TryNearestVertex(float mouseX, float mouseY, out NodeComponent? comp, out int index)
        {
            comp = null;
            index = -1;
            float best = MeshEditSession.ScreenPickPixels * MeshEditSession.ScreenPickPixels;
            Vector2 mouse = new(mouseX, mouseY);

            for (int c = 0; c < Accel.Count; c++)
            {
                CompAccel acc = Accel[c];
                for (int i = 0; i < acc.Screen.Length; i++)
                {
                    if (acc.ScreenOk[i] == 0)
                        continue;
                    float d = (acc.Screen[i] - mouse).LengthSquared;
                    if (d < best)
                    {
                        best = d;
                        comp = acc.Comp;
                        index = i;
                    }
                }
            }

            return index >= 0;
        }

        private static bool TryNearestEdge(float mouseX, float mouseY, out NodeComponent? comp, out int a, out int b)
        {
            comp = null;
            a = b = -1;
            float best = MeshEditSession.ScreenPickPixels * MeshEditSession.ScreenPickPixels;
            Vector2 mouse = new(mouseX, mouseY);

            for (int c = 0; c < Accel.Count; c++)
            {
                CompAccel acc = Accel[c];
                (int A, int B)[] edges = acc.Edges;
                for (int e = 0; e < edges.Length; e++)
                {
                    int i0 = edges[e].A;
                    int i1 = edges[e].B;
                    if (acc.ScreenOk[i0] == 0 || acc.ScreenOk[i1] == 0)
                        continue;
                    float d = DistToSegmentSq(mouse, acc.Screen[i0], acc.Screen[i1]);
                    if (d < best)
                    {
                        best = d;
                        comp = acc.Comp;
                        a = i0;
                        b = i1;
                    }
                }
            }

            return a >= 0;
        }

        private static int ClosestOfThree(float mouseX, float mouseY, CompAccel acc, int i0, int i1, int i2)
        {
            float best = float.MaxValue;
            int bestI = -1;
            Consider(i0);
            Consider(i1);
            Consider(i2);
            return bestI;

            void Consider(int i)
            {
                if ((uint)i >= (uint)acc.Screen.Length || acc.ScreenOk[i] == 0)
                    return;
                float d = (acc.Screen[i] - new Vector2(mouseX, mouseY)).LengthSquared;
                if (d < best)
                {
                    best = d;
                    bestI = i;
                }
            }
        }

        private static void ClosestEdgeOfTriangle(
            float mouseX, float mouseY, CompAccel acc, int i0, int i1, int i2, out int a, out int b)
        {
            int bestA = i0;
            int bestB = i1;
            float best = float.MaxValue;
            Vector2 mouse = new(mouseX, mouseY);
            Consider(i0, i1);
            Consider(i1, i2);
            Consider(i2, i0);
            a = bestA;
            b = bestB;

            void Consider(int x, int y)
            {
                if ((uint)x >= (uint)acc.Screen.Length || (uint)y >= (uint)acc.Screen.Length)
                    return;
                if (acc.ScreenOk[x] == 0 || acc.ScreenOk[y] == 0)
                    return;
                float d = DistToSegmentSq(mouse, acc.Screen[x], acc.Screen[y]);
                if (d >= best)
                    return;
                best = d;
                bestA = x;
                bestB = y;
            }
        }

        private static bool TryProject(Vector3 worldPos, Vector2 viewportSize, out Vector2 screen)
        {
            screen = default;
            Vector4 clip = new Vector4(worldPos, 1.0f) * _viewProj;
            if (clip.W <= 1e-5f)
                return false;
            Vector3 ndc = clip.Xyz / clip.W;
            if (ndc.Z < -1.1f || ndc.Z > 1.1f)
                return false;
            screen = new Vector2(
                (ndc.X + 1.0f) * 0.5f * viewportSize.X,
                (1.0f - ndc.Y) * 0.5f * viewportSize.Y);
            return true;
        }

        private static float DistToSegmentSq(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float denom = ab.LengthSquared;
            float t = denom > 1e-8f ? Math.Clamp(Vector2.Dot(p - a, ab) / denom, 0f, 1f) : 0f;
            return (p - (a + ab * t)).LengthSquared;
        }

        private static List<(NodeComponent Comp, int Index)> ExpandCoincidentVertices(NodeComponent comp, int index)
        {
            var list = new List<(NodeComponent, int)> { (comp, index) };
            if (!MeshEditSession.SelectCoincident)
                return list;

            CompAccel? src = FindAccel(comp);
            if (src == null || (uint)index >= (uint)src.World.Length)
                return list;
            Vector3 p = src.World[index];
            list.Clear();
            CollectVertsAt(p, list);
            if (list.Count == 0)
                list.Add((comp, index));
            return list;
        }

        private static List<(NodeComponent Comp, int A, int B)> ExpandCoincidentEdges(NodeComponent comp, int a, int b)
        {
            var list = new List<(NodeComponent, int, int)> { (comp, a, b) };
            if (!MeshEditSession.SelectCoincident)
                return list;

            CompAccel? src = FindAccel(comp);
            if (src == null || (uint)a >= (uint)src.World.Length || (uint)b >= (uint)src.World.Length)
                return list;

            Vector3 pa = src.World[a];
            Vector3 pb = src.World[b];
            list.Clear();
            var seen = new HashSet<ulong>();
            var vertsA = new List<(NodeComponent, int)>(8);
            var vertsB = new List<(NodeComponent, int)>(8);
            CollectVertsAt(pa, vertsA);
            CollectVertsAt(pb, vertsB);

            var bLookup = new HashSet<(NodeComponent, int)>();
            for (int i = 0; i < vertsB.Count; i++)
                bLookup.Add(vertsB[i]);

            for (int i = 0; i < vertsA.Count; i++)
            {
                var (ca, ia) = vertsA[i];
                CompAccel? acc = FindAccel(ca);
                if (acc == null || (uint)ia >= (uint)acc.Adj.Length)
                    continue;
                List<int> nbrs = acc.Adj[ia];
                for (int n = 0; n < nbrs.Count; n++)
                {
                    int ib = nbrs[n];
                    if (!bLookup.Contains((ca, ib)))
                        continue;
                    ulong key = MeshEditSession.EdgeKey(ca, ia, ib);
                    if (!seen.Add(key))
                        continue;
                    list.Add((ca, ia, ib));
                }
            }

            if (list.Count == 0)
                list.Add((comp, a, b));
            return list;
        }

        private static List<(NodeComponent Comp, int Tri)> ExpandCoincidentFaces(NodeComponent comp, int tri)
        {
            var list = new List<(NodeComponent, int)> { (comp, tri) };
            if (!MeshEditSession.SelectCoincident)
                return list;

            CompAccel? src = FindAccel(comp);
            if (src?.Mesh.Indices == null)
                return list;
            int baseIdx = tri * 3;
            uint[] srcIdx = src.Mesh.Indices;
            if (baseIdx + 2 >= srcIdx.Length)
                return list;
            int s0 = (int)srcIdx[baseIdx];
            int s1 = (int)srcIdx[baseIdx + 1];
            int s2 = (int)srcIdx[baseIdx + 2];
            if ((uint)s0 >= (uint)src.World.Length || (uint)s1 >= (uint)src.World.Length || (uint)s2 >= (uint)src.World.Length)
                return list;

            var key = FaceQuantKey(src.World[s0], src.World[s1], src.World[s2]);
            Vector3 pa = src.World[s0], pb = src.World[s1], pc = src.World[s2];
            list.Clear();

            for (int c = 0; c < Accel.Count; c++)
            {
                CompAccel acc = Accel[c];
                if (!acc.FaceHash.TryGetValue(key, out List<int>? tris))
                    continue;
                uint[] idx = acc.Mesh.Indices;
                for (int t = 0; t < tris.Count; t++)
                {
                    int triIndex = tris[t];
                    int off = triIndex * 3;
                    if (off + 2 >= idx.Length)
                        continue;
                    int i0 = (int)idx[off], i1 = (int)idx[off + 1], i2 = (int)idx[off + 2];
                    if ((uint)i0 >= (uint)acc.World.Length || (uint)i1 >= (uint)acc.World.Length || (uint)i2 >= (uint)acc.World.Length)
                        continue;
                    if (!FacesMatch(acc.World[i0], acc.World[i1], acc.World[i2], pa, pb, pc))
                        continue;
                    list.Add((acc.Comp, triIndex));
                }
            }

            if (list.Count == 0)
                list.Add((comp, tri));
            return list;
        }

        private static void CollectVertsAt(Vector3 p, List<(NodeComponent Comp, int Index)> dst)
        {
            var cell = Quantize(p);
            for (int dz = -1; dz <= 1; dz++)
            for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                var q = (cell.X + dx, cell.Y + dy, cell.Z + dz);
                for (int c = 0; c < Accel.Count; c++)
                {
                    CompAccel acc = Accel[c];
                    if (!acc.PosHash.TryGetValue(q, out List<int>? verts))
                        continue;
                    for (int i = 0; i < verts.Count; i++)
                    {
                        int vi = verts[i];
                        if ((acc.World[vi] - p).LengthSquared > MeshEditSession.CoincidentDistSq)
                            continue;
                        dst.Add((acc.Comp, vi));
                    }
                }
            }
        }

        private static bool FacesMatch(Vector3 a0, Vector3 a1, Vector3 a2, Vector3 b0, Vector3 b1, Vector3 b2)
        {
            Span<Vector3> a = stackalloc Vector3[3];
            a[0] = a0; a[1] = a1; a[2] = a2;
            Span<Vector3> b = stackalloc Vector3[3];
            b[0] = b0; b[1] = b1; b[2] = b2;
            Span<bool> used = stackalloc bool[3];
            for (int i = 0; i < 3; i++)
            {
                bool found = false;
                for (int j = 0; j < 3; j++)
                {
                    if (used[j] || (a[i] - b[j]).LengthSquared > MeshEditSession.CoincidentDistSq)
                        continue;
                    used[j] = true;
                    found = true;
                    break;
                }
                if (!found)
                    return false;
            }
            return true;
        }

        private static void EnsureAccel()
        {
            int stamp = HashAccel();
            if (stamp == _accelStamp && Accel.Count == Comps.Count)
                return;

            Accel.Clear();
            _accelStamp = stamp;
            for (int c = 0; c < Comps.Count; c++)
            {
                var acc = BuildAccel(Comps[c]);
                if (acc != null)
                    Accel.Add(acc);
            }
        }

        private static int HashAccel()
        {
            int h = 17;
            h = unchecked(h * 31 + MeshEditSession.GeometryRevision);
            h = unchecked(h * 31 + (MeshEditSession.TargetNode?.GetHashCode() ?? 0));
            for (int c = 0; c < Comps.Count; c++)
            {
                var comp = Comps[c];
                Mesh? mesh = MeshOf(comp);
                if (mesh == null)
                    continue;
                h = unchecked(h * 31 + mesh.MeshId);
                h = unchecked(h * 31 + mesh.VertexCount);
                h = unchecked(h * 31 + mesh.IndexCount);
                Matrix4 world = MeshPickUtility.GetPickWorldMatrix(comp);
                Vector3 t = world.ExtractTranslation();
                h = unchecked(h * 31 + (int)MathF.Round(t.X * 1000f));
                h = unchecked(h * 31 + (int)MathF.Round(t.Y * 1000f));
                h = unchecked(h * 31 + (int)MathF.Round(t.Z * 1000f));
            }

            return h;
        }

        private static CompAccel? BuildAccel(NodeComponent comp)
        {
            Mesh? mesh = MeshOf(comp);
            if (mesh?.Vertices == null || mesh.Indices == null || mesh.Indices.Length < 3)
                return null;

            Vector3[] world = MeshEditSession.GetWorldPositions(comp, mesh);
            int vCount = world.Length;
            var acc = new CompAccel
            {
                Comp = comp,
                Mesh = mesh,
                World = world,
                Screen = new Vector2[vCount],
                ScreenOk = new byte[vCount],
                Adj = new List<int>[vCount]
            };
            for (int i = 0; i < vCount; i++)
                acc.Adj[i] = new List<int>(6);

            uint[] indices = mesh.Indices;
            var seen = new HashSet<ulong>(indices.Length);
            var edges = new List<(int, int)>(indices.Length);
            for (int t = 0; t + 2 < indices.Length; t += 3)
            {
                int i0 = (int)indices[t];
                int i1 = (int)indices[t + 1];
                int i2 = (int)indices[t + 2];
                AddUniqueEdge(i0, i1, seen, edges, acc.Adj);
                AddUniqueEdge(i1, i2, seen, edges, acc.Adj);
                AddUniqueEdge(i2, i0, seen, edges, acc.Adj);

                if ((uint)i0 < (uint)vCount && (uint)i1 < (uint)vCount && (uint)i2 < (uint)vCount)
                {
                    var fk = FaceQuantKey(world[i0], world[i1], world[i2]);
                    if (!acc.FaceHash.TryGetValue(fk, out List<int>? tris))
                    {
                        tris = new List<int>(1);
                        acc.FaceHash[fk] = tris;
                    }
                    tris.Add(t / 3);
                }
            }

            acc.Edges = edges.ToArray();

            for (int i = 0; i < vCount; i++)
            {
                var q = Quantize(world[i]);
                if (!acc.PosHash.TryGetValue(q, out List<int>? verts))
                {
                    verts = new List<int>(2);
                    acc.PosHash[q] = verts;
                }
                verts.Add(i);
            }

            return acc;
        }

        private static void AddUniqueEdge(int a, int b, HashSet<ulong> seen, List<(int, int)> edges, List<int>[] adj)
        {
            if ((uint)a >= (uint)adj.Length || (uint)b >= (uint)adj.Length)
                return;
            ulong key = MeshEditSession.MeshEdgeKey(a, b);
            if (!seen.Add(key))
                return;
            edges.Add((a, b));
            adj[a].Add(b);
            adj[b].Add(a);
        }

        private static void ProjectScreens(Vector2 viewportSize)
        {
            for (int c = 0; c < Accel.Count; c++)
            {
                CompAccel acc = Accel[c];
                for (int i = 0; i < acc.World.Length; i++)
                    acc.ScreenOk[i] = (byte)(TryProject(acc.World[i], viewportSize, out acc.Screen[i]) ? 1 : 0);
            }
        }

        private static CompAccel? FindAccel(NodeComponent comp)
        {
            for (int i = 0; i < Accel.Count; i++)
            {
                if (ReferenceEquals(Accel[i].Comp, comp))
                    return Accel[i];
            }

            return null;
        }

        private static (int X, int Y, int Z) Quantize(Vector3 p)
        {
            const float s = 1e4f;
            return (
                (int)MathF.Round(p.X * s),
                (int)MathF.Round(p.Y * s),
                (int)MathF.Round(p.Z * s));
        }

        private static (int, int, int, int, int, int, int, int, int) FaceQuantKey(Vector3 a, Vector3 b, Vector3 c)
        {
            var qa = Quantize(a);
            var qb = Quantize(b);
            var qc = Quantize(c);
            Span<(int X, int Y, int Z)> q = stackalloc (int, int, int)[3];
            q[0] = qa; q[1] = qb; q[2] = qc;
            // Sort so winding does not matter.
            for (int i = 0; i < 2; i++)
            {
                int min = i;
                for (int j = i + 1; j < 3; j++)
                {
                    if (CompareQ(q[j], q[min]) < 0)
                        min = j;
                }
                if (min != i)
                    (q[i], q[min]) = (q[min], q[i]);
            }

            return (q[0].X, q[0].Y, q[0].Z, q[1].X, q[1].Y, q[1].Z, q[2].X, q[2].Y, q[2].Z);
        }

        private static int CompareQ((int X, int Y, int Z) a, (int X, int Y, int Z) b)
        {
            int d = a.X.CompareTo(b.X);
            if (d != 0) return d;
            d = a.Y.CompareTo(b.Y);
            return d != 0 ? d : a.Z.CompareTo(b.Z);
        }

        private static Mesh? MeshOf(NodeComponent comp) =>
            comp is StaticMeshComponent sm ? sm.Mesh
            : comp is SkeletalMeshComponent sk ? sk.Mesh
            : null;

        private sealed class CompAccel
        {
            public NodeComponent Comp = null!;
            public Mesh Mesh = null!;
            public Vector3[] World = Array.Empty<Vector3>();
            public Vector2[] Screen = Array.Empty<Vector2>();
            public byte[] ScreenOk = Array.Empty<byte>();
            public (int A, int B)[] Edges = Array.Empty<(int, int)>();
            public List<int>[] Adj = Array.Empty<List<int>>();
            public readonly Dictionary<(int, int, int), List<int>> PosHash = new();
            public readonly Dictionary<(int, int, int, int, int, int, int, int, int), List<int>> FaceHash = new();
        }
    }
}
