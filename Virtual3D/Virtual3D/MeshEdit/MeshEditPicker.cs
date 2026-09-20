using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using OpenTK.Mathematics;
using Virtual3D.Draw;
using Virtual3D.World;

namespace VirtualEditor
{
    /// <summary>
    /// Mesh Edit picking: ray → hit triangle, then the 3 corners / 3 edges / that face.
    /// Coincident copies are a linear world-position scan (no enter-time LUTs).
    /// </summary>
    public static class MeshEditPicker
    {
        private const int ParallelMin = 8192;

        private static readonly List<NodeComponent> Comps = new();
        private static Matrix4 _viewProj;

        /// <summary>Ensure a pick BVH exists. No-ops when the mesh already has one.</summary>
        public static void Warmup()
        {
            if (!MeshEditSession.IsActive || MeshEditSession.TargetNode == null)
                return;
            MeshEditSession.CollectTargetMeshes(Comps);
            for (int c = 0; c < Comps.Count; c++)
                MeshOf(Comps[c])?.EnsureBVH();
        }

        public static void Reset()
        {
            Comps.Clear();
        }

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

            RayCastHit best = RayCastHit.Miss;
            foreach (var comp in Comps)
            {
                var hit = MeshPickUtility.IntersectComponent(comp, rayStart, dir, maxDist);
                if (hit.Hit && hit.Distance < best.Distance)
                    best = hit;
            }

            if (!TryHitTri(best, out NodeComponent hitComp, out Mesh mesh, out Vector3[] world, out int i0, out int i1, out int i2, out int tri))
            {
                if (!additive)
                    MeshEditSession.ClearSelection();
                return best.Hit;
            }

            return MeshEditSession.ComponentMode switch
            {
                MeshEditComponentMode.Triangles => PickFace(hitComp, tri, world, additive),
                MeshEditComponentMode.Lines => PickEdge(hitComp, best.Position, i0, i1, i2, world, additive),
                _ => PickVertex(hitComp, mouseX, mouseY, viewportSize, i0, i1, i2, world, additive)
            };
        }

        private static bool TryHitTri(
            RayCastHit hit,
            out NodeComponent hitComp,
            out Mesh mesh,
            out Vector3[] world,
            out int i0, out int i1, out int i2, out int tri)
        {
            hitComp = null!;
            mesh = null!;
            world = Array.Empty<Vector3>();
            i0 = i1 = i2 = tri = -1;
            if (!hit.Hit || hit.HitComponent == null || hit.TriangleIndex < 0)
                return false;

            Mesh? m = MeshOf(hit.HitComponent);
            if (m?.Indices == null || m.Vertices == null)
                return false;
            int baseIdx = hit.TriangleIndex * 3;
            if (baseIdx + 2 >= m.Indices.Length)
                return false;

            i0 = (int)m.Indices[baseIdx];
            i1 = (int)m.Indices[baseIdx + 1];
            i2 = (int)m.Indices[baseIdx + 2];
            world = MeshEditSession.GetWorldPositions(hit.HitComponent, m);
            if ((uint)i0 >= (uint)world.Length || (uint)i1 >= (uint)world.Length || (uint)i2 >= (uint)world.Length)
                return false;

            hitComp = hit.HitComponent;
            mesh = m;
            tri = hit.TriangleIndex;
            return true;
        }

        private static bool PickFace(NodeComponent comp, int tri, Vector3[] world, bool additive)
        {
            MeshEditSession.SelectFaces(ExpandCoincidentFaces(comp, tri, world), additive);
            return true;
        }

        private static bool PickEdge(
            NodeComponent comp, Vector3 hitPos, int i0, int i1, int i2, Vector3[] world, bool additive)
        {
            ClosestEdge(hitPos, world, i0, i1, i2, out int a, out int b);
            MeshEditSession.SelectEdges(ExpandCoincidentEdges(comp, a, b, world), additive);
            return true;
        }

        private static bool PickVertex(
            NodeComponent comp,
            float mouseX, float mouseY, Vector2 viewportSize,
            int i0, int i1, int i2, Vector3[] world, bool additive)
        {
            int best = ClosestCorner(mouseX, mouseY, viewportSize, world, i0, i1, i2);
            if (best < 0)
                return false;
            MeshEditSession.SelectVertices(ExpandCoincidentVertices(comp, best, world), additive);
            return true;
        }

        private static int ClosestCorner(float mouseX, float mouseY, Vector2 viewportSize, Vector3[] world, int i0, int i1, int i2)
        {
            float best = float.MaxValue;
            int bestI = -1;
            Vector2 mouse = new(mouseX, mouseY);
            Consider(i0);
            Consider(i1);
            Consider(i2);
            return bestI;

            void Consider(int i)
            {
                if (!TryProject(world[i], viewportSize, out Vector2 sp))
                    return;
                float d = (sp - mouse).LengthSquared;
                if (d < best)
                {
                    best = d;
                    bestI = i;
                }
            }
        }

        private static void ClosestEdge(Vector3 hitPos, Vector3[] world, int i0, int i1, int i2, out int a, out int b)
        {
            int bestA = i0, bestB = i1;
            float best = float.MaxValue;
            Consider(i0, i1);
            Consider(i1, i2);
            Consider(i2, i0);
            a = bestA;
            b = bestB;

            void Consider(int x, int y)
            {
                float d = PointSegSq(hitPos, world[x], world[y]);
                if (d >= best)
                    return;
                best = d;
                bestA = x;
                bestB = y;
            }
        }

        private static List<(NodeComponent Comp, int Index)> ExpandCoincidentVertices(
            NodeComponent seedComp, int seedIndex, Vector3[] seedWorld)
        {
            var list = new List<(NodeComponent, int)>(8) { (seedComp, seedIndex) };
            if (!MeshEditSession.SelectCoincident)
                return list;

            Vector3 p = seedWorld[seedIndex];
            list.Clear();
            var found = new List<int>(8);
            foreach (var c in Comps)
            {
                Mesh? mesh = MeshOf(c);
                if (mesh == null)
                    continue;
                Vector3[] world = ReferenceEquals(c, seedComp) ? seedWorld : MeshEditSession.GetWorldPositions(c, mesh);
                found.Clear();
                CollectIndicesAt(world, p, found);
                for (int i = 0; i < found.Count; i++)
                    list.Add((c, found[i]));
            }

            if (list.Count == 0)
                list.Add((seedComp, seedIndex));
            return list;
        }

        private static List<(NodeComponent Comp, int A, int B)> ExpandCoincidentEdges(
            NodeComponent seedComp, int seedA, int seedB, Vector3[] seedWorld)
        {
            var list = new List<(NodeComponent, int, int)>(8) { (seedComp, seedA, seedB) };
            if (!MeshEditSession.SelectCoincident)
                return list;

            Vector3 pa = seedWorld[seedA];
            Vector3 pb = seedWorld[seedB];
            list.Clear();
            var seen = new HashSet<ulong>();
            var atA = new List<int>(8);
            var atB = new List<int>(8);
            foreach (var c in Comps)
            {
                Mesh? mesh = MeshOf(c);
                if (mesh?.Indices == null)
                    continue;
                Vector3[] world = ReferenceEquals(c, seedComp) ? seedWorld : MeshEditSession.GetWorldPositions(c, mesh);
                atA.Clear();
                atB.Clear();
                CollectIndicesAt(world, pa, atA);
                CollectIndicesAt(world, pb, atB);
                if (atA.Count == 0 || atB.Count == 0)
                    continue;
                var setA = new HashSet<int>(atA);
                var setB = new HashSet<int>(atB);
                CollectEdgesBetween(c, mesh.Indices, setA, setB, seen, list);
            }

            if (list.Count == 0)
                list.Add((seedComp, seedA, seedB));
            return list;
        }

        private static List<(NodeComponent Comp, int Tri)> ExpandCoincidentFaces(
            NodeComponent seedComp, int seedTri, Vector3[] seedWorld)
        {
            var list = new List<(NodeComponent, int)>(4) { (seedComp, seedTri) };
            if (!MeshEditSession.SelectCoincident)
                return list;

            Mesh? seedMesh = MeshOf(seedComp);
            if (seedMesh?.Indices == null)
                return list;
            int baseIdx = seedTri * 3;
            if (baseIdx + 2 >= seedMesh.Indices.Length)
                return list;
            int s0 = (int)seedMesh.Indices[baseIdx];
            int s1 = (int)seedMesh.Indices[baseIdx + 1];
            int s2 = (int)seedMesh.Indices[baseIdx + 2];
            if ((uint)s0 >= (uint)seedWorld.Length || (uint)s1 >= (uint)seedWorld.Length || (uint)s2 >= (uint)seedWorld.Length)
                return list;
            Vector3 pa = seedWorld[s0], pb = seedWorld[s1], pc = seedWorld[s2];
            list.Clear();

            foreach (var c in Comps)
            {
                Mesh? mesh = MeshOf(c);
                if (mesh?.Indices == null)
                    continue;
                Vector3[] world = ReferenceEquals(c, seedComp) ? seedWorld : MeshEditSession.GetWorldPositions(c, mesh);
                CollectMatchingFaces(c, mesh.Indices, world, pa, pb, pc, list);
            }

            if (list.Count == 0)
                list.Add((seedComp, seedTri));
            return list;
        }

        private static void CollectIndicesAt(Vector3[] world, Vector3 p, List<int> dst)
        {
            float eps = MeshEditSession.CoincidentDistSq;
            int n = world.Length;
            if (n < ParallelMin)
            {
                for (int i = 0; i < n; i++)
                {
                    if ((world[i] - p).LengthSquared <= eps)
                        dst.Add(i);
                }
                return;
            }

            var gate = new object();
            Parallel.For(0, n, () => new List<int>(8),
                (i, _, local) =>
                {
                    if ((world[i] - p).LengthSquared <= eps)
                        local.Add(i);
                    return local;
                },
                local =>
                {
                    if (local.Count == 0)
                        return;
                    lock (gate)
                        dst.AddRange(local);
                });
        }

        private static void CollectEdgesBetween(
            NodeComponent c, uint[] idx, HashSet<int> setA, HashSet<int> setB,
            HashSet<ulong> seen, List<(NodeComponent, int, int)> list)
        {
            int triCount = idx.Length / 3;
            if (triCount < ParallelMin)
            {
                for (int t = 0; t < triCount; t++)
                {
                    int o = t * 3;
                    ConsiderEdgeSets(c, (int)idx[o], (int)idx[o + 1], setA, setB, seen, list);
                    ConsiderEdgeSets(c, (int)idx[o + 1], (int)idx[o + 2], setA, setB, seen, list);
                    ConsiderEdgeSets(c, (int)idx[o + 2], (int)idx[o], setA, setB, seen, list);
                }
                return;
            }

            var gate = new object();
            Parallel.For(0, triCount, () => new List<(int, int)>(4),
                (t, _, local) =>
                {
                    int o = t * 3;
                    ConsiderEdgeSetsLocal((int)idx[o], (int)idx[o + 1], setA, setB, local);
                    ConsiderEdgeSetsLocal((int)idx[o + 1], (int)idx[o + 2], setA, setB, local);
                    ConsiderEdgeSetsLocal((int)idx[o + 2], (int)idx[o], setA, setB, local);
                    return local;
                },
                local =>
                {
                    if (local.Count == 0)
                        return;
                    lock (gate)
                    {
                        for (int i = 0; i < local.Count; i++)
                        {
                            int a = local[i].Item1, b = local[i].Item2;
                            ulong key = MeshEditSession.EdgeKey(c, a, b);
                            if (!seen.Add(key))
                                continue;
                            list.Add((c, a, b));
                        }
                    }
                });
        }

        private static void ConsiderEdgeSets(
            NodeComponent c, int a, int b, HashSet<int> setA, HashSet<int> setB,
            HashSet<ulong> seen, List<(NodeComponent, int, int)> list)
        {
            if (!EdgeSetsMatch(a, b, setA, setB))
                return;
            ulong key = MeshEditSession.EdgeKey(c, a, b);
            if (!seen.Add(key))
                return;
            list.Add((c, a, b));
        }

        private static void ConsiderEdgeSetsLocal(int a, int b, HashSet<int> setA, HashSet<int> setB, List<(int, int)> local)
        {
            if (!EdgeSetsMatch(a, b, setA, setB))
                return;
            local.Add((a, b));
        }

        private static bool EdgeSetsMatch(int a, int b, HashSet<int> setA, HashSet<int> setB) =>
            (setA.Contains(a) && setB.Contains(b)) || (setA.Contains(b) && setB.Contains(a));

        private static void CollectMatchingFaces(
            NodeComponent c, uint[] idx, Vector3[] world, Vector3 pa, Vector3 pb, Vector3 pc,
            List<(NodeComponent, int)> list)
        {
            int triCount = idx.Length / 3;
            int vCount = world.Length;
            if (triCount < ParallelMin)
            {
                for (int t = 0; t < triCount; t++)
                {
                    int o = t * 3;
                    int a = (int)idx[o], b = (int)idx[o + 1], d = (int)idx[o + 2];
                    if ((uint)a >= (uint)vCount || (uint)b >= (uint)vCount || (uint)d >= (uint)vCount)
                        continue;
                    if (!FacesMatch(world[a], world[b], world[d], pa, pb, pc))
                        continue;
                    list.Add((c, t));
                }
                return;
            }

            var gate = new object();
            Parallel.For(0, triCount, () => new List<int>(4),
                (t, _, local) =>
                {
                    int o = t * 3;
                    int a = (int)idx[o], b = (int)idx[o + 1], d = (int)idx[o + 2];
                    if ((uint)a < (uint)vCount && (uint)b < (uint)vCount && (uint)d < (uint)vCount
                        && FacesMatch(world[a], world[b], world[d], pa, pb, pc))
                        local.Add(t);
                    return local;
                },
                local =>
                {
                    if (local.Count == 0)
                        return;
                    lock (gate)
                    {
                        for (int i = 0; i < local.Count; i++)
                            list.Add((c, local[i]));
                    }
                });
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

        private static float PointSegSq(Vector3 p, Vector3 a, Vector3 b)
        {
            Vector3 ab = b - a;
            float denom = ab.LengthSquared;
            float t = denom > 1e-12f ? Math.Clamp(Vector3.Dot(p - a, ab) / denom, 0f, 1f) : 0f;
            return (p - (a + ab * t)).LengthSquared;
        }

        private static bool SamePos(Vector3 a, Vector3 b) =>
            (a - b).LengthSquared <= MeshEditSession.CoincidentDistSq;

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
                    if (used[j] || !SamePos(a[i], b[j]))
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

        private static Mesh? MeshOf(NodeComponent comp) =>
            comp is StaticMeshComponent sm ? sm.Mesh
            : comp is SkeletalMeshComponent sk ? sk.Mesh
            : null;
    }
}
