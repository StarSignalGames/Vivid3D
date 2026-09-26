using System;
using System.Collections.Generic;
using System.ComponentModel;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.UI;
using Virtual3D.World;
using Virtual3D.World.Modifiers;
using VirtualEditor;

namespace VirtualEditor.Modifiers
{
    public enum BevelLimitMethod
    {
        None = 0,
        Angle = 1
    }

    /// <summary>
    /// Bevel modifier: rewrites the source <see cref="StaticMeshComponent"/> mesh from a captured base.
    /// v1 bevels the whole mesh (optional angle limit). <see cref="EdgeMaskKeys"/> is reserved for
    /// future edge/line selection.
    /// </summary>
    public sealed class BevelModifier : NodeModifier, IDynamicProperties
    {
        private bool _rebuilding;
        private float _width = 0.05f;
        private int _segments = 1;
        private BevelLimitMethod _limitMethod = BevelLimitMethod.Angle;
        private float _angle = 30f;
        private bool _hasBase;
        private Vertex[] _baseVertices = Array.Empty<Vertex>();
        private uint[] _baseIndices = Array.Empty<uint>();

        public BevelModifier() { }

        public BevelModifier(GraphNode source) : base(source)
        {
            CaptureBaseFromSource();
        }

        public override string DisplayName => "Bevel";

        /// <summary>
        /// Future: undirected welded-edge keys from editor line selection.
        /// Null/empty = use limit method only (whole mesh).
        /// </summary>
        [Browsable(false)]
        public List<ulong>? EdgeMaskKeys { get; set; }

        [Browsable(false)]
        public List<float> BasePositions { get; set; } = new();

        [Browsable(false)]
        public List<float> BaseUVs { get; set; } = new();

        [Browsable(false)]
        public List<uint> BaseColors { get; set; } = new();

        [Browsable(false)]
        public List<uint> BaseIndices { get; set; } = new();

        public bool IsPropertyVisible(string propertyName)
        {
            if (propertyName == nameof(Angle))
                return _limitMethod == BevelLimitMethod.Angle;
            return true;
        }

        [ShowInEditor]
        [Category("Bevel")]
        [DisplayName("Width")]
        [Description("Bevel amount along adjacent faces.")]
        [Range(0.001f, 0.35f)]
        public float Width
        {
            get => _width;
            set
            {
                float v = Math.Clamp(value, 0.001f, 0.35f);
                if (Math.Abs(_width - v) < 1e-6f) return;
                _width = v;
                RebuildPreview();
            }
        }

        [ShowInEditor]
        [Category("Bevel")]
        [DisplayName("Segments")]
        [Description("1 = chamfer; higher values round the bevel.")]
        [Range(1, 5)]
        public int Segments
        {
            get => _segments;
            set
            {
                int v = Math.Clamp(value, 1, 5);
                if (_segments == v) return;
                _segments = v;
                RebuildPreview();
            }
        }

        [ShowInEditor]
        [Category("Bevel")]
        [DisplayName("Limit Method")]
        public BevelLimitMethod LimitMethod
        {
            get => _limitMethod;
            set
            {
                if (_limitMethod == value) return;
                _limitMethod = value;
                RebuildPreview();
                GlobalWindows.Properties?.ForceRefresh();
            }
        }

        [ShowInEditor]
        [Category("Bevel")]
        [DisplayName("Angle")]
        [Description("Only bevel edges whose dihedral angle is at least this many degrees.")]
        [Range(1f, 180f)]
        public float Angle
        {
            get => _angle;
            set
            {
                float v = Math.Clamp(value, 1f, 180f);
                if (Math.Abs(_angle - v) < 1e-4f) return;
                _angle = v;
                if (_limitMethod == BevelLimitMethod.Angle)
                    RebuildPreview();
            }
        }

        public bool CaptureBaseFromSource()
        {
            var sm = Source?.GetComponent<StaticMeshComponent>();
            var mesh = sm?.Mesh;
            if (mesh == null || mesh.VertexCount == 0 || mesh.IndexCount < 3)
            {
                _hasBase = false;
                _baseVertices = Array.Empty<Vertex>();
                _baseIndices = Array.Empty<uint>();
                SyncBaseListsFromArrays();
                return false;
            }

            _baseVertices = new Vertex[mesh.Vertices.Length];
            Array.Copy(mesh.Vertices, _baseVertices, mesh.Vertices.Length);
            _baseIndices = new uint[mesh.Indices.Length];
            Array.Copy(mesh.Indices, _baseIndices, mesh.Indices.Length);
            _hasBase = true;
            SyncBaseListsFromArrays();
            return true;
        }

        public override void RebuildPreview()
        {
            if (_rebuilding || SuspendRebuild || Source == null)
                return;

            EnsureBaseLoaded();
            if (!_hasBase)
                return;

            _rebuilding = true;
            try
            {
                float angleLimit = _limitMethod == BevelLimitMethod.Angle ? _angle : -1f;
                HashSet<ulong>? mask = null;
                if (EdgeMaskKeys != null && EdgeMaskKeys.Count > 0)
                    mask = new HashSet<ulong>(EdgeMaskKeys);

                var result = MeshBevel.Apply(
                    _baseVertices,
                    _baseIndices,
                    _width,
                    _segments,
                    angleLimit,
                    mask);

                ApplyGeometryToSource(result.Vertices, result.Indices);

                if (result.SkippedEdges > 0 && result.BeveledEdges == 0)
                    Console.WriteLine($"[Bevel] No edges beveled ({result.SkippedEdges} skipped).");
            }
            finally
            {
                _rebuilding = false;
            }
        }

        public override void Apply()
        {
            // Ensure final geometry is written, then detach — bevel is baked into the mesh.
            if (!IsApplied)
                RebuildPreview();

            IsApplied = true;
            if (Source != null)
                Source.ProceduralPrimitive = ProceduralPrimitiveType.None;

            // Base capture is only needed while editing; free it when finalizing.
            BasePositions = new List<float>();
            BaseUVs = new List<float>();
            BaseColors = new List<uint>();
            BaseIndices = new List<uint>();
            EdgeMaskKeys = null;
            _baseVertices = Array.Empty<Vertex>();
            _baseIndices = Array.Empty<uint>();
            _hasBase = false;

            CommitAndDetachFromSource();
        }

        public override void DiscardOutputs()
        {
            RestoreBaseGeometry();
        }

        public override void OnAfterSceneLoad()
        {
            SuspendRebuild = false;

            if (IsApplied)
            {
                // Legacy: applied bevels stayed on the node. Mesh is already baked — strip.
                CommitAndDetachFromSource();
                return;
            }

            EnsureBaseLoaded();
            RebuildPreview();
        }

        protected override void OnApplied()
        {
            ModifierSession.ClearIfEditing(this, restoreSource: true);
        }

        protected override void OnCancelled()
        {
            ModifierSession.ClearIfEditing(this, restoreSource: true);
        }

        private void EnsureBaseLoaded()
        {
            if (_hasBase && _baseVertices.Length > 0)
                return;

            if (BasePositions != null && BasePositions.Count >= 3 && BaseIndices != null && BaseIndices.Count >= 3)
            {
                LoadArraysFromBaseLists();
                _hasBase = _baseVertices.Length > 0;
                return;
            }

            CaptureBaseFromSource();
        }

        private void RestoreBaseGeometry()
        {
            EnsureBaseLoaded();
            if (!_hasBase)
                return;

            var verts = new Vertex[_baseVertices.Length];
            Array.Copy(_baseVertices, verts, _baseVertices.Length);
            var inds = new uint[_baseIndices.Length];
            Array.Copy(_baseIndices, inds, _baseIndices.Length);
            ApplyGeometryToSource(verts, inds);
        }

        private void ApplyGeometryToSource(Vertex[] vertices, uint[] indices)
        {
            var sm = Source?.GetComponent<StaticMeshComponent>();
            if (sm == null)
                return;

            Material? material = sm.Material;
            var oldMesh = sm.Mesh;
            if (oldMesh != null)
            {
                VulkanRTManager.Current?.InvalidateMesh(oldMesh);
                oldMesh.Dispose();
            }

            var mesh = new Mesh(vertices, indices);
            sm.Mesh = mesh;
            if (sm.Material == null && material != null)
                sm.Material = material;
            sm.EntityID = -1;

            // Live preview: refresh render caches only — never ForceRefresh Properties
            // (RefreshScene does, which destroys in-progress slider drags).
            var graph = Source?.Graph ?? EditorGlobals.CurrentGraph;
            if (Source != null)
                Source.HasMoved = true;
            if (graph != null)
            {
                graph.IsDirty = true;
                graph.StructureDirty = true;
                graph.InvalidateBVH();
                graph.InvalidateTransformCache();
            }

            var sceneView = GlobalWindows.SceneView;
            var renderer = sceneView?.GameRenderer;
            renderer?.InvalidateCache();
            if (graph != null && renderer != null)
            {
                if (renderer is GameRenderer csharp && csharp.IsRenderTaskInFlight)
                    sceneView!.RequestDeferredBake(graph);
                else
                    renderer.Bake(graph);
            }
        }

        private void SyncBaseListsFromArrays()
        {
            BasePositions = new List<float>(_baseVertices.Length * 3);
            BaseUVs = new List<float>(_baseVertices.Length * 2);
            BaseColors = new List<uint>(_baseVertices.Length);
            for (int i = 0; i < _baseVertices.Length; i++)
            {
                var v = _baseVertices[i];
                BasePositions.Add(v.Position.X);
                BasePositions.Add(v.Position.Y);
                BasePositions.Add(v.Position.Z);
                BaseUVs.Add(v.UV.X);
                BaseUVs.Add(v.UV.Y);
                BaseColors.Add(v.PackedColor);
            }

            BaseIndices = new List<uint>(_baseIndices);
        }

        private void LoadArraysFromBaseLists()
        {
            int vertCount = BasePositions.Count / 3;
            _baseVertices = new Vertex[vertCount];
            for (int i = 0; i < vertCount; i++)
            {
                Vector3 pos = new(
                    BasePositions[i * 3],
                    BasePositions[i * 3 + 1],
                    BasePositions[i * 3 + 2]);
                Vector2 uv = Vector2.Zero;
                if (BaseUVs != null && BaseUVs.Count >= (i + 1) * 2)
                    uv = new Vector2(BaseUVs[i * 2], BaseUVs[i * 2 + 1]);
                uint color = 0xFFFFFFFFu;
                if (BaseColors != null && i < BaseColors.Count)
                    color = BaseColors[i];
                var vert = new Vertex(pos, Vector3.UnitY, uv, Vector3.UnitX, Vector4.One);
                vert.PackedColor = color;
                _baseVertices[i] = vert;
            }

            _baseIndices = BaseIndices?.ToArray() ?? Array.Empty<uint>();
        }
    }
}
