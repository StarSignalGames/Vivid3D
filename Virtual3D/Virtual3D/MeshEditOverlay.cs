using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.World;
using Virtual3D.World.Modifiers;

namespace VirtualEditor
{
    /// <summary>
    /// GPU line / point / triangle buffers for Mesh Edit Mode.
    /// Wires and vertex points rebuild only when geometry or the node transform changes —
    /// never on camera move. Selection is a small second upload.
    /// </summary>
    public static class MeshEditOverlay
    {
        private static readonly Vector4 WireColor = new(0.15f, 0.85f, 1f, 1f);
        private static readonly Vector4 SelectedColor = new(1f, 0.55f, 0.12f, 1f);
        private static readonly Vector4 VertColor = new(0.95f, 0.95f, 1f, 1f);

        private static readonly List<NodeComponent> Comps = new();
        private static readonly Dictionary<NodeComponent, Vector3[]> WorldCache = new();
        private static int _worldCacheStamp = int.MinValue;
        private static bool _hasSelectLines;
        private static bool _hasSelectPoints;
        private static bool _hasSelectSolid;

        private static Mesh? _wireMesh;
        private static Mesh? _pointMesh;
        private static Mesh? _selectLineMesh;
        private static Mesh? _selectPointMesh;
        private static Mesh? _selectSolidMesh;

        private static Mesh? _capturedWire;
        private static Mesh? _capturedPoints;
        private static Mesh? _capturedSelectLines;
        private static Mesh? _capturedSelectPoints;
        private static Mesh? _capturedSelectSolid;

        private static int _wireHash = int.MinValue;
        private static int _pointHash = int.MinValue;
        private static int _selectHash = int.MinValue;

        public static void CaptureForFrame()
        {
            if (ProjectInfo.CurrentRunMode == RunMode.Playing
                || !MeshEditSession.IsActive
                || !MeshEditSession.IsTargetValid())
            {
                if (_wireMesh != null || _pointMesh != null
                    || _selectLineMesh != null || _selectPointMesh != null || _selectSolidMesh != null
                    || _capturedWire != null)
                    Reset();
                else
                    ClearCaptured();
                return;
            }

            if (EditorGlobals.CurrentGraph == null || MeshEditSession.TargetNode == null)
            {
                Reset();
                return;
            }

            MeshEditSession.CollectTargetMeshes(Comps);
            int wireHash = HashWires();
            EnsureWorldCache(wireHash);

            if (_wireMesh == null || wireHash != _wireHash)
            {
                RebuildWires();
                _wireHash = wireHash;
            }

            int pointHash = HashPoints();
            if (pointHash != _pointHash)
            {
                RebuildPoints();
                _pointHash = pointHash;
            }

            int selectHash = HashSelect();
            if (selectHash != _selectHash)
            {
                RebuildSelect();
                _selectHash = selectHash;
            }

            _capturedWire = Live(_wireMesh);
            _capturedPoints = MeshEditSession.ComponentMode == MeshEditComponentMode.Vertex
                ? Live(_pointMesh)
                : null;
            _capturedSelectLines = _hasSelectLines ? Live(_selectLineMesh) : null;
            _capturedSelectPoints = _hasSelectPoints ? Live(_selectPointMesh) : null;
            _capturedSelectSolid = _hasSelectSolid ? Live(_selectSolidMesh) : null;
        }

        public static Mesh? GetCapturedWireMesh() => _capturedWire;
        public static Mesh? GetCapturedPointMesh() => _capturedPoints;
        public static Mesh? GetCapturedSelectLineMesh() => _capturedSelectLines;
        public static Mesh? GetCapturedSelectPointMesh() => _capturedSelectPoints;
        public static Mesh? GetCapturedSelectSolidMesh() => _capturedSelectSolid;

        public static void ForEachCaptured(Action<Mesh> fn)
        {
            if (_capturedWire != null) fn(_capturedWire);
            if (_capturedPoints != null) fn(_capturedPoints);
            if (_capturedSelectLines != null) fn(_capturedSelectLines);
            if (_capturedSelectPoints != null) fn(_capturedSelectPoints);
            if (_capturedSelectSolid != null) fn(_capturedSelectSolid);
        }

        public static void Reset()
        {
            DisposeMesh(ref _wireMesh);
            DisposeMesh(ref _pointMesh);
            DisposeMesh(ref _selectLineMesh);
            DisposeMesh(ref _selectPointMesh);
            DisposeMesh(ref _selectSolidMesh);
            WorldCache.Clear();
            _worldCacheStamp = int.MinValue;
            _hasSelectLines = false;
            _hasSelectPoints = false;
            _hasSelectSolid = false;
            ClearCaptured();
            _wireHash = int.MinValue;
            _pointHash = int.MinValue;
            _selectHash = int.MinValue;
        }

        private static void ClearCaptured()
        {
            _capturedWire = null;
            _capturedPoints = null;
            _capturedSelectLines = null;
            _capturedSelectPoints = null;
            _capturedSelectSolid = null;
        }

        private static Mesh? Live(Mesh? mesh)
            => mesh != null && mesh.IndexCount > 0 ? mesh : null;

        private static int HashWires()
        {
            int h = 17;
            h = unchecked(h * 31 + MeshEditSession.GeometryRevision);
            h = unchecked(h * 31 + (MeshEditSession.TargetNode?.GetHashCode() ?? 0));
            return HashComps(h);
        }

        private static int HashPoints()
        {
            if (MeshEditSession.ComponentMode != MeshEditComponentMode.Vertex)
                return 0;
            return HashWires();
        }

        private static int HashSelect()
        {
            int h = HashWires();
            h = unchecked(h * 31 + MeshEditSession.Revision);
            h = unchecked(h * 31 + (int)MeshEditSession.ComponentMode);
            return h;
        }

        private static int HashComps(int h)
        {
            for (int c = 0; c < Comps.Count; c++)
            {
                var comp = Comps[c];
                Mesh? mesh = MeshOf(comp);
                if (mesh == null) continue;
                h = unchecked(h * 31 + mesh.MeshId);
                h = unchecked(h * 31 + mesh.VertexCount);
                h = unchecked(h * 31 + mesh.IndexCount);
                Matrix4 world = MeshPickUtility.GetPickWorldMatrix(comp);
                h = HashVec(h, world.ExtractTranslation());
                var q = world.ExtractRotation();
                h = unchecked(h * 31 + q.X.GetHashCode());
                h = unchecked(h * 31 + q.Y.GetHashCode());
                h = unchecked(h * 31 + q.Z.GetHashCode());
                h = unchecked(h * 31 + q.W.GetHashCode());
            }

            return h;
        }

        private static int HashVec(int h, Vector3 v)
        {
            h = unchecked(h * 31 + (int)MathF.Round(v.X * 1000f));
            h = unchecked(h * 31 + (int)MathF.Round(v.Y * 1000f));
            h = unchecked(h * 31 + (int)MathF.Round(v.Z * 1000f));
            return h;
        }

        private static void RebuildWires()
        {
            int vCount = 0;
            int iCount = 0;
            CountSource(ref vCount, ref iCount);
            if (vCount == 0 || iCount == 0)
            {
                DisposeMesh(ref _wireMesh);
                return;
            }

            var verts = new Vertex[vCount];
            var idx = new uint[iCount];
            int vDst = 0;
            int iDst = 0;
            for (int c = 0; c < Comps.Count; c++)
            {
                if (!TrySource(Comps[c], out Mesh mesh, out Vector3[] world))
                    continue;
                uint @base = (uint)vDst;
                for (int i = 0; i < world.Length; i++)
                    verts[vDst++] = MakeVert(world[i], WireColor);
                uint[] srcIdx = mesh.Indices;
                for (int i = 0; i < srcIdx.Length; i++)
                    idx[iDst++] = @base + srcIdx[i];
            }

            AssignMesh(ref _wireMesh, verts, idx);
        }

        private static void RebuildPoints()
        {
            if (MeshEditSession.ComponentMode != MeshEditComponentMode.Vertex)
                return;

            int vCount = 0;
            int iCount = 0;
            CountSource(ref vCount, ref iCount);
            if (vCount == 0)
            {
                DisposeMesh(ref _pointMesh);
                return;
            }

            var verts = new Vertex[vCount];
            var idx = new uint[vCount];
            int dst = 0;
            for (int c = 0; c < Comps.Count; c++)
            {
                if (!TrySource(Comps[c], out _, out Vector3[] world))
                    continue;
                for (int i = 0; i < world.Length; i++)
                {
                    verts[dst] = MakeVert(world[i], VertColor);
                    idx[dst] = (uint)dst;
                    dst++;
                }
            }

            AssignMesh(ref _pointMesh, verts, idx);
        }

        private static void RebuildSelect()
        {
            var lineVerts = new List<Vertex>(64);
            var lineIdx = new List<uint>(64);
            var pointVerts = new List<Vertex>(32);
            var pointIdx = new List<uint>(32);
            var solidVerts = new List<Vertex>(64);
            var solidIdx = new List<uint>(64);
            var edgeSeen = new HashSet<ulong>();

            var mode = MeshEditSession.ComponentMode;
            if (mode == MeshEditComponentMode.Triangles)
            {
                foreach (ulong key in MeshEditSession.Faces)
                {
                    if (!TryResolve(key, out Mesh mesh, out Vector3[] world))
                        continue;
                    int tri = MeshEditSession.UnpackIndex(key);
                    int t = tri * 3;
                    uint[] indices = mesh.Indices;
                    if ((uint)(t + 2) >= (uint)indices.Length)
                        continue;
                    int i0 = (int)indices[t];
                    int i1 = (int)indices[t + 1];
                    int i2 = (int)indices[t + 2];
                    if ((uint)i0 >= world.Length || (uint)i1 >= world.Length || (uint)i2 >= world.Length)
                        continue;

                    uint b = (uint)solidVerts.Count;
                    solidVerts.Add(MakeVert(world[i0], SelectedColor));
                    solidVerts.Add(MakeVert(world[i1], SelectedColor));
                    solidVerts.Add(MakeVert(world[i2], SelectedColor));
                    solidIdx.Add(b);
                    solidIdx.Add(b + 1);
                    solidIdx.Add(b + 2);

                    AppendHighlightEdge(i0, i1, world, edgeSeen, lineVerts, lineIdx);
                    AppendHighlightEdge(i1, i2, world, edgeSeen, lineVerts, lineIdx);
                    AppendHighlightEdge(i2, i0, world, edgeSeen, lineVerts, lineIdx);
                }
            }
            else if (mode == MeshEditComponentMode.Lines)
            {
                foreach (ulong key in MeshEditSession.Edges)
                {
                    if (!TryResolve(key, out _, out Vector3[] world))
                        continue;
                    MeshEditSession.UnpackEdge(key, out int a, out int b);
                    AppendHighlightEdge(a, b, world, edgeSeen, lineVerts, lineIdx);
                }
            }
            else
            {
                foreach (ulong key in MeshEditSession.Vertices)
                {
                    if (!TryResolve(key, out _, out Vector3[] world))
                        continue;
                    int v = MeshEditSession.UnpackIndex(key);
                    if ((uint)v >= world.Length)
                        continue;
                    uint b = (uint)pointVerts.Count;
                    pointVerts.Add(MakeVert(world[v], SelectedColor));
                    pointIdx.Add(b);
                }
            }

            AssignHighlight(ref _selectLineMesh, lineVerts, lineIdx, ref _hasSelectLines);
            AssignHighlight(ref _selectPointMesh, pointVerts, pointIdx, ref _hasSelectPoints);
            AssignHighlight(ref _selectSolidMesh, solidVerts, solidIdx, ref _hasSelectSolid);
        }

        private static void AppendHighlightEdge(
            int a,
            int b,
            Vector3[] world,
            HashSet<ulong> seen,
            List<Vertex> verts,
            List<uint> idx)
        {
            if ((uint)a >= world.Length || (uint)b >= world.Length)
                return;
            ulong key = MeshBevel.EdgeKey(a, b);
            if (!seen.Add(key))
                return;

            uint i = (uint)verts.Count;
            verts.Add(MakeVert(world[a], SelectedColor));
            verts.Add(MakeVert(world[b], SelectedColor));
            idx.Add(i);
            idx.Add(i + 1);
        }

        private static bool TryResolve(ulong key, out Mesh mesh, out Vector3[] world)
        {
            mesh = null!;
            world = Array.Empty<Vector3>();
            for (int c = 0; c < Comps.Count; c++)
            {
                if (!MeshEditSession.TryMatchComponent(key, Comps[c]))
                    continue;
                return TrySource(Comps[c], out mesh, out world);
            }

            return false;
        }

        private static void EnsureWorldCache(int stamp)
        {
            if (stamp == _worldCacheStamp)
                return;

            WorldCache.Clear();
            _worldCacheStamp = stamp;
            for (int c = 0; c < Comps.Count; c++)
            {
                var comp = Comps[c];
                Mesh? mesh = MeshOf(comp);
                if (mesh?.Vertices == null || mesh.Indices == null || mesh.Indices.Length < 3)
                    continue;
                WorldCache[comp] = MeshEditSession.GetWorldPositions(comp, mesh);
            }
        }

        private static void CountSource(ref int vCount, ref int iCount)
        {
            for (int c = 0; c < Comps.Count; c++)
            {
                Mesh? mesh = MeshOf(Comps[c]);
                if (mesh?.Vertices == null || mesh.Indices == null)
                    continue;
                vCount += mesh.Vertices.Length;
                iCount += mesh.Indices.Length;
            }
        }

        private static bool TrySource(NodeComponent comp, out Mesh mesh, out Vector3[] world)
        {
            mesh = MeshOf(comp)!;
            world = Array.Empty<Vector3>();
            if (mesh?.Vertices == null || mesh.Indices == null || mesh.Indices.Length < 3)
                return false;
            if (!WorldCache.TryGetValue(comp, out var cached) || cached == null || cached.Length == 0)
                return false;
            world = cached;
            return true;
        }

        private static Vertex MakeVert(Vector3 pos, Vector4 color)
            => new(pos, Vector3.UnitY, Vector2.Zero, Vector3.UnitX, color);

        private static void AssignMesh(ref Mesh? mesh, Vertex[] verts, uint[] idx)
        {
            if (idx.Length == 0)
            {
                DisposeMesh(ref mesh);
                return;
            }

            if (mesh != null)
            {
                mesh.ReplaceGeometry(verts, idx);
                return;
            }

            mesh = new Mesh(verts, idx) { ExcludeFromShadows = true };
        }

        /// <summary>
        /// Selection overlays keep a stable Mesh object so Vulkan/DX12 can rewrite GPU
        /// buffers instead of InvalidateMesh + SafeWaitIdle on every pick.
        /// </summary>
        private static void AssignHighlight(ref Mesh? mesh, List<Vertex> verts, List<uint> idx, ref bool has)
        {
            has = idx.Count > 0;
            if (!has)
                return;

            var vArr = verts.ToArray();
            var iArr = idx.ToArray();
            if (mesh != null)
            {
                mesh.ReplaceGeometry(vArr, iArr);
                return;
            }

            mesh = new Mesh(vArr, iArr) { ExcludeFromShadows = true };
        }

        private static Mesh? MeshOf(NodeComponent comp) =>
            comp is StaticMeshComponent sm ? sm.Mesh
            : comp is SkeletalMeshComponent sk ? sk.Mesh
            : null;

        private static void DisposeMesh(ref Mesh? mesh)
        {
            if (mesh == null)
                return;
            VulkanRTManager.Current?.InvalidateMesh(mesh);
            mesh.Dispose();
            mesh = null;
        }
    }
}
