using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.World;

namespace VirtualEditor
{
    /// <summary>
    /// Mesh Edit gizmo target: pivot/orientation from the component selection,
    /// TRS applied to unique mesh vertices (not the scene node).
    /// </summary>
    public static class MeshEditTransform
    {
        private struct VertWork
        {
            public NodeComponent Comp;
            public int Index;
            public Vector3 BaselineWorld;
            public Vector3 BaselineBind;
            public Vector3 BaselineNormalBind;
            public Vector3 BaselineTangentBind;
            public Matrix4 InvRoot;
            public Matrix4 InvSkin;
            public bool HasSkin;
        }

        private struct MeshWork
        {
            public NodeComponent Comp;
            public Mesh Working;
            public Mesh? Previous;
            public Vertex[] BaselineVerts;
            public bool Uniqued;
        }

        private static readonly List<NodeComponent> CompScratch = new();
        private static readonly List<VertWork> Verts = new();
        private static readonly Dictionary<NodeComponent, MeshWork> Meshes = new();
        private static readonly HashSet<(int, int)> VertSeen = new();

        private static bool _captured;
        private static string _member = "Move";
        private static Vector3 _capturedPivot;
        private static bool _applied;

        public static bool IsArmed =>
            MeshEditSession.IsActive && MeshEditSession.SelectionCount > 0;

        public static bool TryGetPivotWorld(out Vector3 pivot, out Matrix4 localRotation)
        {
            pivot = Vector3.Zero;
            localRotation = Matrix4.Identity;
            if (!IsArmed)
                return false;

            if (!TryComputeFrame(out pivot, out Vector3 z, out Vector3 x))
                return false;

            localRotation = RotationFromZX(z, x);
            return true;
        }

        public static Vector3 GetPivotWorld()
        {
            TryGetPivotWorld(out Vector3 p, out _);
            return p;
        }

        public static Matrix4 GetLocalRotation()
        {
            TryGetPivotWorld(out _, out Matrix4 r);
            return r;
        }

        public static void Capture(string member)
        {
            ClearCapture();
            _member = member;
            if (!IsArmed)
                return;

            MeshEditSession.CollectTargetMeshes(CompScratch);
            CollectAffectedVerts();
            if (Verts.Count == 0)
                return;

            TryGetPivotWorld(out _capturedPivot, out _);
            _captured = true;
        }

        public static bool TryApplyTranslation(Vector3 worldDelta)
        {
            if (!_captured)
                return false;
            EnsureWorkingMeshes();
            for (int i = 0; i < Verts.Count; i++)
            {
                var w = Verts[i];
                Vector3 world = w.BaselineWorld + worldDelta;
                WriteWorld(in w, world, rotateFrame: false, Matrix4.Identity);
            }

            FlushMeshes();
            _applied = true;
            return true;
        }

        public static bool TryApplyRotation(Vector3 pivot, Vector3 worldAxis, float angleRadians)
        {
            if (!_captured)
                return false;
            EnsureWorkingMeshes();
            worldAxis = SafeNormalize(worldAxis, Vector3.UnitY);
            Matrix4 delta = Matrix4.CreateFromAxisAngle(worldAxis, angleRadians);
            for (int i = 0; i < Verts.Count; i++)
            {
                var w = Verts[i];
                Vector3 world = pivot + Vector3.TransformVector(w.BaselineWorld - pivot, delta);
                WriteWorld(in w, world, rotateFrame: true, delta);
            }

            FlushMeshes();
            _applied = true;
            return true;
        }

        public static bool TryApplyScale(Vector3 pivot, Vector3 axisScale, Matrix4 gizmoRotation)
        {
            if (!_captured)
                return false;
            EnsureWorkingMeshes();
            Quaternion q = gizmoRotation.ExtractRotation();
            Matrix4 basis = Matrix4.CreateFromQuaternion(q);
            Matrix4 invBasis = Matrix4.CreateFromQuaternion(q.Inverted());
            Matrix4 scaleM = new Matrix4(
                new Vector4(axisScale.X, 0, 0, 0),
                new Vector4(0, axisScale.Y, 0, 0),
                new Vector4(0, 0, axisScale.Z, 0),
                new Vector4(0, 0, 0, 1));
            Matrix4 worldLinear = invBasis * scaleM * basis;

            for (int i = 0; i < Verts.Count; i++)
            {
                var w = Verts[i];
                Vector3 local = Vector3.TransformVector(w.BaselineWorld - pivot, invBasis);
                local = new Vector3(local.X * axisScale.X, local.Y * axisScale.Y, local.Z * axisScale.Z);
                Vector3 world = pivot + Vector3.TransformVector(local, basis);
                WriteWorld(in w, world, rotateFrame: true, worldLinear);
            }

            FlushMeshes();
            _applied = true;
            return true;
        }

        public static bool Commit()
        {
            if (!_captured)
                return false;

            bool handled = _applied;
            if (handled)
            {
                var commands = new List<ICommand>();
                foreach (var kv in Meshes)
                {
                    var mw = kv.Value;
                    Vertex[] now = (Vertex[])mw.Working.Vertices.Clone();
                    if (mw.Previous == null && VertsUnchanged(mw.BaselineVerts, now))
                        continue;
                    commands.Add(new MeshEditGeomCommand(
                        mw.Comp, mw.Previous, mw.Working, mw.BaselineVerts, now, _member));
                }

                if (commands.Count == 1)
                    HistoryManager.PushExecuted(commands[0]);
                else if (commands.Count > 1)
                    HistoryManager.PushExecuted(new MultiCommand(commands, _member));
            }

            ClearCapture();
            return handled;
        }

        public static void NotifyMeshGpu(Mesh mesh)
        {
            mesh.LodGroup = null;
            mesh.OdoAsset = null;
            mesh.OdoBuildStatus = "mesh-edit";
            VulkanRTManager.Current?.InvalidateMesh(mesh);
            VulkanRTManager.Current?.UpsertImportedMesh(mesh);
            EditorGlobals.CurrentGraph?.InvalidateBVH();
            EditorGlobals.CurrentGraph?.InvalidateTransformCache();
            if (EditorGlobals.CurrentGraph != null)
                EditorGlobals.CurrentGraph.IsDirty = true;
            MeshEditSession.NotifyGeometryChanged();
        }

        private static void ClearCapture()
        {
            Verts.Clear();
            Meshes.Clear();
            _captured = false;
            _applied = false;
        }

        private static void CollectAffectedVerts()
        {
            Verts.Clear();
            VertSeen.Clear();
            var mode = MeshEditSession.ComponentMode;
            for (int c = 0; c < CompScratch.Count; c++)
            {
                var comp = CompScratch[c];
                Mesh? mesh = MeshOf(comp);
                if (mesh?.Vertices == null || mesh.Indices == null)
                    continue;

                Vector3[] world = MeshEditSession.GetWorldPositions(comp, mesh);
                Matrix4 root = MeshPickUtility.GetPickWorldMatrix(comp);
                if (!TryInvert(root, out Matrix4 invRoot))
                    continue;

                if (mode == MeshEditComponentMode.Vertex)
                {
                    for (int i = 0; i < mesh.Vertices.Length; i++)
                    {
                        if (MeshEditSession.IsVertexSelected(comp, i))
                            AddVert(comp, mesh, i, world, invRoot);
                    }
                }
                else if (mode == MeshEditComponentMode.Lines)
                {
                    uint[] idx = mesh.Indices;
                    for (int t = 0; t + 2 < idx.Length; t += 3)
                    {
                        int i0 = (int)idx[t], i1 = (int)idx[t + 1], i2 = (int)idx[t + 2];
                        ConsiderEdge(comp, mesh, i0, i1, world, invRoot);
                        ConsiderEdge(comp, mesh, i1, i2, world, invRoot);
                        ConsiderEdge(comp, mesh, i2, i0, world, invRoot);
                    }
                }
                else
                {
                    uint[] idx = mesh.Indices;
                    for (int t = 0; t + 2 < idx.Length; t += 3)
                    {
                        int tri = t / 3;
                        if (!MeshEditSession.IsFaceSelected(comp, tri))
                            continue;
                        AddVert(comp, mesh, (int)idx[t], world, invRoot);
                        AddVert(comp, mesh, (int)idx[t + 1], world, invRoot);
                        AddVert(comp, mesh, (int)idx[t + 2], world, invRoot);
                    }
                }
            }

            ExpandCoincidentAffectedVerts();
        }

        /// <summary>
        /// Split-vertex meshes (cube primitives) share a position across several indices.
        /// Transform every copy at the selected positions so connected faces stay welded.
        /// </summary>
        private static void ExpandCoincidentAffectedVerts()
        {
            if (!MeshEditSession.SelectCoincident || Verts.Count == 0)
                return;

            var seeds = new List<Vector3>(Verts.Count);
            for (int i = 0; i < Verts.Count; i++)
                seeds.Add(Verts[i].BaselineWorld);

            for (int c = 0; c < CompScratch.Count; c++)
            {
                var comp = CompScratch[c];
                Mesh? mesh = MeshOf(comp);
                if (mesh?.Vertices == null)
                    continue;

                Vector3[] world = MeshEditSession.GetWorldPositions(comp, mesh);
                Matrix4 root = MeshPickUtility.GetPickWorldMatrix(comp);
                if (!TryInvert(root, out Matrix4 invRoot))
                    continue;

                for (int i = 0; i < world.Length; i++)
                {
                    if (!MatchesAnySeed(world[i], seeds))
                        continue;
                    AddVert(comp, mesh, i, world, invRoot);
                }
            }
        }

        private static bool MatchesAnySeed(Vector3 p, List<Vector3> seeds)
        {
            float eps = MeshEditSession.CoincidentDistSq;
            for (int i = 0; i < seeds.Count; i++)
            {
                if ((p - seeds[i]).LengthSquared <= eps)
                    return true;
            }

            return false;
        }

        private static void ConsiderEdge(
            NodeComponent comp, Mesh mesh, int a, int b,
            Vector3[] world, Matrix4 invRoot)
        {
            if (!MeshEditSession.IsEdgeSelected(comp, a, b))
                return;
            AddVert(comp, mesh, a, world, invRoot);
            AddVert(comp, mesh, b, world, invRoot);
        }

        private static void AddVert(
            NodeComponent comp, Mesh mesh, int index,
            Vector3[] world, Matrix4 invRoot)
        {
            if ((uint)index >= mesh.Vertices.Length)
                return;
            int cid = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(comp);
            if (!VertSeen.Add((cid, index)))
                return;

            var v = mesh.Vertices[index];
            var work = new VertWork
            {
                Comp = comp,
                Index = index,
                BaselineWorld = (uint)index < world.Length ? world[index] : v.Position,
                BaselineBind = v.Position,
                BaselineNormalBind = Vertex.UnpackNormal(v.PackedNormal),
                BaselineTangentBind = Vertex.UnpackNormal(v.PackedTangent),
                InvRoot = invRoot,
                InvSkin = Matrix4.Identity,
                HasSkin = false
            };

            if (comp is SkeletalMeshComponent sk
                && MeshPickUtility.TryGetSkinMatrix(v, sk, out Matrix4 skin)
                && TryInvert(skin, out Matrix4 invSkin))
            {
                work.InvSkin = invSkin;
                work.HasSkin = true;
            }

            Verts.Add(work);
        }

        private static void EnsureWorkingMeshes()
        {
            if (Meshes.Count > 0)
                return;

            var graph = EditorGlobals.CurrentGraph;
            for (int i = 0; i < Verts.Count; i++)
            {
                var comp = Verts[i].Comp;
                if (Meshes.ContainsKey(comp))
                    continue;

                Mesh? mesh = MeshOf(comp);
                if (mesh == null)
                    continue;

                Mesh working = mesh;
                Mesh? previous = null;
                bool uniqued = false;
                if (graph != null && CountMeshUsers(graph, mesh) > 1)
                {
                    previous = mesh;
                    working = CloneMesh(mesh);
                    AssignMesh(comp, working);
                    uniqued = true;
                }

                Meshes[comp] = new MeshWork
                {
                    Comp = comp,
                    Working = working,
                    Previous = previous,
                    BaselineVerts = (Vertex[])working.Vertices.Clone(),
                    Uniqued = uniqued
                };
            }
        }

        private static void WriteWorld(in VertWork w, Vector3 worldPos, bool rotateFrame, Matrix4 worldLinear)
        {
            if (!Meshes.TryGetValue(w.Comp, out var mw))
                return;
            if ((uint)w.Index >= mw.Working.Vertices.Length)
                return;

            Vector3 posedRoot = Vector3.TransformPosition(worldPos, w.InvRoot);
            Vector3 bind = w.HasSkin
                ? Vector3.TransformPosition(posedRoot, w.InvSkin)
                : posedRoot;

            var v = mw.Working.Vertices[w.Index];
            v.Position = bind;
            if (rotateFrame)
            {
                Matrix4 bindLinear = WorldLinearToBind(w, worldLinear);
                Vector3 n = Vector3.TransformNormal(w.BaselineNormalBind, bindLinear);
                Vector3 t = Vector3.TransformNormal(w.BaselineTangentBind, bindLinear);
                if (n.LengthSquared > 1e-12f)
                    v.PackedNormal = Vertex.PackNormal(n);
                if (t.LengthSquared > 1e-12f)
                    v.PackedTangent = Vertex.PackNormal(t);
            }

            mw.Working.Vertices[w.Index] = v;
        }

        private static Matrix4 WorldLinearToBind(in VertWork w, Matrix4 worldLinear)
        {
            Matrix4 root = Matrix4.Invert(w.InvRoot);
            Matrix4 bindToWorld = w.HasSkin ? w.InvSkin.Inverted() * root : root;
            Matrix4 worldToBind = Matrix4.Invert(bindToWorld);
            return bindToWorld * worldLinear * worldToBind;
        }

        private static void FlushMeshes()
        {
            foreach (var kv in Meshes)
            {
                var mw = kv.Value;
                mw.Working.ReplaceGeometry(mw.Working.Vertices, mw.Working.Indices ?? Array.Empty<uint>());
                NotifyMeshGpu(mw.Working);
                if (mw.Comp.Owner != null)
                    mw.Comp.Owner.HasMoved = true;
            }
        }

        private static bool TryComputeFrame(out Vector3 pivot, out Vector3 zAxis, out Vector3 xAxis)
        {
            pivot = Vector3.Zero;
            zAxis = Vector3.UnitY;
            xAxis = Vector3.UnitX;
            MeshEditSession.CollectTargetMeshes(CompScratch);
            if (CompScratch.Count == 0)
                return false;

            Vector3 posSum = Vector3.Zero;
            Vector3 nSum = Vector3.Zero;
            Vector3 tSum = Vector3.Zero;
            int posCount = 0;
            var mode = MeshEditSession.ComponentMode;

            for (int c = 0; c < CompScratch.Count; c++)
            {
                var comp = CompScratch[c];
                Mesh? mesh = MeshOf(comp);
                if (mesh?.Vertices == null || mesh.Indices == null)
                    continue;
                Vector3[] world = MeshEditSession.GetWorldPositions(comp, mesh);
                Matrix4 root = MeshPickUtility.GetPickWorldMatrix(comp);

                if (mode == MeshEditComponentMode.Vertex)
                {
                    for (int i = 0; i < mesh.Vertices.Length; i++)
                    {
                        if (!MeshEditSession.IsVertexSelected(comp, i) || (uint)i >= world.Length)
                            continue;
                        posSum += world[i];
                        posCount++;
                        Vector3 n = VertexNormalWorld(comp, mesh, i, world, root);
                        nSum += n;
                        tSum += VertexTangentWorld(comp, mesh, i, n, root);
                    }
                }
                else if (mode == MeshEditComponentMode.Lines)
                {
                    var seen = new HashSet<ulong>();
                    uint[] idx = mesh.Indices;
                    for (int t = 0; t + 2 < idx.Length; t += 3)
                    {
                        AccumulateEdge(comp, mesh, world, (int)idx[t], (int)idx[t + 1], seen, ref posSum, ref nSum, ref tSum, ref posCount);
                        AccumulateEdge(comp, mesh, world, (int)idx[t + 1], (int)idx[t + 2], seen, ref posSum, ref nSum, ref tSum, ref posCount);
                        AccumulateEdge(comp, mesh, world, (int)idx[t + 2], (int)idx[t], seen, ref posSum, ref nSum, ref tSum, ref posCount);
                    }
                }
                else
                {
                    uint[] idx = mesh.Indices;
                    for (int t = 0; t + 2 < idx.Length; t += 3)
                    {
                        int tri = t / 3;
                        if (!MeshEditSession.IsFaceSelected(comp, tri))
                            continue;
                        int i0 = (int)idx[t], i1 = (int)idx[t + 1], i2 = (int)idx[t + 2];
                        if ((uint)i0 >= world.Length || (uint)i1 >= world.Length || (uint)i2 >= world.Length)
                            continue;
                        Vector3 a = world[i0], b = world[i1], w2 = world[i2];
                        posSum += (a + b + w2) / 3f;
                        posCount++;
                        Vector3 n = Vector3.Cross(b - a, w2 - a);
                        if (n.LengthSquared > 1e-12f)
                            nSum += n.Normalized();
                        tSum += SafeNormalize(b - a, Vector3.UnitX);
                    }
                }
            }

            if (posCount == 0)
                return false;

            pivot = posSum / posCount;
            zAxis = SafeNormalize(nSum, Vector3.UnitY);
            xAxis = ProjectOnPlane(SafeNormalize(tSum, Vector3.UnitX), zAxis);
            if (xAxis.LengthSquared < 1e-8f)
                xAxis = Perpendicular(zAxis);
            xAxis.Normalize();
            return true;
        }

        private static void AccumulateEdge(
            NodeComponent comp, Mesh mesh, Vector3[] world,
            int a, int b, HashSet<ulong> seen,
            ref Vector3 posSum, ref Vector3 nSum, ref Vector3 tSum, ref int posCount)
        {
            if (!MeshEditSession.IsEdgeSelected(comp, a, b))
                return;
            ulong key = MeshEditSession.MeshEdgeKey(a, b);
            if (!seen.Add(key))
                return;
            if ((uint)a >= world.Length || (uint)b >= world.Length)
                return;

            posSum += (world[a] + world[b]) * 0.5f;
            posCount++;
            tSum += SafeNormalize(world[b] - world[a], Vector3.UnitX);
            nSum += AverageAdjacentFaceNormals(mesh, world, a, b);
        }

        private static Vector3 AverageAdjacentFaceNormals(Mesh mesh, Vector3[] world, int a, int b)
        {
            uint[] idx = mesh.Indices;
            Vector3 sum = Vector3.Zero;
            int n = 0;
            for (int t = 0; t + 2 < idx.Length; t += 3)
            {
                int i0 = (int)idx[t], i1 = (int)idx[t + 1], i2 = (int)idx[t + 2];
                if (!TriHasEdge(i0, i1, i2, a, b))
                    continue;
                if ((uint)i0 >= world.Length || (uint)i1 >= world.Length || (uint)i2 >= world.Length)
                    continue;
                Vector3 fn = Vector3.Cross(world[i1] - world[i0], world[i2] - world[i0]);
                if (fn.LengthSquared < 1e-12f)
                    continue;
                sum += fn.Normalized();
                n++;
            }

            return n > 0 ? sum / n : Vector3.UnitY;
        }

        private static bool TriHasEdge(int i0, int i1, int i2, int a, int b)
        {
            return EdgeMatch(i0, i1, a, b) || EdgeMatch(i1, i2, a, b) || EdgeMatch(i2, i0, a, b);
        }

        private static bool EdgeMatch(int x, int y, int a, int b) =>
            (x == a && y == b) || (x == b && y == a);

        private static Vector3 VertexNormalWorld(
            NodeComponent comp, Mesh mesh, int index, Vector3[] world, Matrix4 root)
        {
            Vector3 n = Vertex.UnpackNormal(mesh.Vertices[index].PackedNormal);
            if (comp is SkeletalMeshComponent sk
                && MeshPickUtility.TryGetSkinMatrix(mesh.Vertices[index], sk, out Matrix4 skin))
                n = Vector3.TransformNormal(n, skin);
            n = Vector3.TransformNormal(n, root);
            if (n.LengthSquared < 1e-12f)
                n = AverageVertexFaceNormal(mesh, world, index);
            return SafeNormalize(n, Vector3.UnitY);
        }

        private static Vector3 VertexTangentWorld(
            NodeComponent comp, Mesh mesh, int index, Vector3 worldN, Matrix4 root)
        {
            Vector3 t = Vertex.UnpackNormal(mesh.Vertices[index].PackedTangent);
            if (comp is SkeletalMeshComponent sk
                && MeshPickUtility.TryGetSkinMatrix(mesh.Vertices[index], sk, out Matrix4 skin))
                t = Vector3.TransformNormal(t, skin);
            t = Vector3.TransformNormal(t, root);
            t = ProjectOnPlane(t, worldN);
            return t.LengthSquared > 1e-8f ? t.Normalized() : Perpendicular(worldN);
        }

        private static Vector3 AverageVertexFaceNormal(Mesh mesh, Vector3[] world, int index)
        {
            uint[] idx = mesh.Indices;
            Vector3 sum = Vector3.Zero;
            int n = 0;
            for (int t = 0; t + 2 < idx.Length; t += 3)
            {
                int i0 = (int)idx[t], i1 = (int)idx[t + 1], i2 = (int)idx[t + 2];
                if (i0 != index && i1 != index && i2 != index)
                    continue;
                if ((uint)i0 >= world.Length || (uint)i1 >= world.Length || (uint)i2 >= world.Length)
                    continue;
                Vector3 fn = Vector3.Cross(world[i1] - world[i0], world[i2] - world[i0]);
                if (fn.LengthSquared < 1e-12f)
                    continue;
                sum += fn.Normalized();
                n++;
            }

            return n > 0 ? sum / n : Vector3.UnitY;
        }

        private static Matrix4 RotationFromZX(Vector3 z, Vector3 x)
        {
            z = SafeNormalize(z, Vector3.UnitY);
            x = ProjectOnPlane(x, z);
            if (x.LengthSquared < 1e-8f)
                x = Perpendicular(z);
            x.Normalize();
            Vector3 y = Vector3.Cross(z, x);
            if (y.LengthSquared < 1e-8f)
                y = Vector3.UnitY;
            y.Normalize();
            x = Vector3.Cross(y, z).Normalized();
            return new Matrix4(
                new Vector4(x, 0f),
                new Vector4(y, 0f),
                new Vector4(z, 0f),
                new Vector4(0f, 0f, 0f, 1f));
        }

        private static Vector3 ProjectOnPlane(Vector3 v, Vector3 n)
        {
            n = SafeNormalize(n, Vector3.UnitY);
            return v - n * Vector3.Dot(v, n);
        }

        private static Vector3 Perpendicular(Vector3 n)
        {
            Vector3 a = MathF.Abs(Vector3.Dot(n, Vector3.UnitY)) > 0.92f ? Vector3.UnitX : Vector3.UnitY;
            Vector3 p = Vector3.Cross(n, a);
            return p.LengthSquared > 1e-8f ? p.Normalized() : Vector3.UnitX;
        }

        private static Vector3 SafeNormalize(Vector3 v, Vector3 fallback)
        {
            float len = v.Length;
            return len > 1e-8f ? v / len : fallback;
        }

        private static bool TryInvert(Matrix4 m, out Matrix4 inv)
        {
            try
            {
                inv = Matrix4.Invert(m);
                return float.IsFinite(inv.M11) && float.IsFinite(inv.M41);
            }
            catch
            {
                inv = Matrix4.Identity;
                return false;
            }
        }

        private static Mesh? MeshOf(NodeComponent comp) =>
            comp is StaticMeshComponent sm ? sm.Mesh
            : comp is SkeletalMeshComponent sk ? sk.Mesh
            : null;

        private static void AssignMesh(NodeComponent comp, Mesh mesh)
        {
            if (comp is StaticMeshComponent sm)
            {
                sm.Mesh = mesh;
                sm.EntityID = -1;
            }
            else if (comp is SkeletalMeshComponent sk)
            {
                sk.Mesh = mesh;
                sk.EntityID = -1;
            }
        }

        private static Mesh CloneMesh(Mesh src)
        {
            var verts = src.Vertices != null ? (Vertex[])src.Vertices.Clone() : Array.Empty<Vertex>();
            var idx = src.Indices != null ? (uint[])src.Indices.Clone() : Array.Empty<uint>();
            return new Mesh(verts, idx);
        }

        private static int CountMeshUsers(GameGraph graph, Mesh mesh)
        {
            int n = 0;
            foreach (var root in graph.Roots)
                CountMeshUsers(root, mesh, ref n);
            return n;
        }

        private static void CountMeshUsers(GraphNode node, Mesh mesh, ref int n)
        {
            foreach (var c in node.Components)
            {
                if (c is StaticMeshComponent sm && ReferenceEquals(sm.Mesh, mesh))
                    n++;
                else if (c is SkeletalMeshComponent sk && ReferenceEquals(sk.Mesh, mesh))
                    n++;
            }

            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                    CountMeshUsers(gn, mesh, ref n);
            }
        }

        private static bool VertsUnchanged(Vertex[] a, Vertex[] b)
        {
            if (a.Length != b.Length)
                return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i].Position != b[i].Position
                    || a[i].PackedNormal != b[i].PackedNormal
                    || a[i].PackedTangent != b[i].PackedTangent)
                    return false;
            }

            return true;
        }
    }

    /// <summary>Groups several already-executed mesh-edit commands as one undo step.</summary>
    public sealed class MultiCommand : ICommand
    {
        private readonly List<ICommand> _commands;
        private readonly string _member;

        public MultiCommand(List<ICommand> commands, string member)
        {
            _commands = commands;
            _member = member;
        }

        public string Description => _member;

        public void Execute()
        {
            for (int i = 0; i < _commands.Count; i++)
                _commands[i].Execute();
        }

        public void Undo()
        {
            for (int i = _commands.Count - 1; i >= 0; i--)
                _commands[i].Undo();
        }
    }
}
