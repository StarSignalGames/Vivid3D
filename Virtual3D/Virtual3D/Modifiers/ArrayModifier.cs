using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.UI;
using Virtual3D.World;
using Virtual3D.World.Modifiers;
using VirtualEditor;

namespace VirtualEditor.Modifiers
{
    public enum ArrayMode
    {
        Linear = 0,
        Radial = 1
    }

    public enum ArrayAxis
    {
        X = 0,
        Y = 1,
        Z = 2
    }

    public enum ArrayOrientation
    {
        Keep = 0,
        FaceCenter = 1
    }

    /// <summary>
    /// How linear array spacing is derived: custom XYZ, or from the source mesh AABB.
    /// </summary>
    public enum ArrayBoundsSnap
    {
        Custom = 0,
        FullX,
        HalfX,
        FullY,
        HalfY,
        FullZ,
        HalfZ,
        FullXYZ,
        HalfXYZ
    }

    /// <summary>
    /// Array modifier: duplicates the source as <see cref="NodeInstance"/> siblings.
    /// Operates on the original source node only (not prior modifier instance outputs).
    /// </summary>
    public sealed class ArrayModifier : NodeModifier, IDynamicProperties
    {
        private readonly List<NodeInstance> _ownedInstances = new();
        private bool _rebuilding;
        private ArrayMode _mode = ArrayMode.Linear;
        private int _instances = 3;
        private Vector3 _offset = new Vector3(1f, 0f, 0f);
        private ArrayBoundsSnap _boundsSnap = ArrayBoundsSnap.Custom;
        private float _radius = 2f;
        private ArrayAxis _axis = ArrayAxis.Y;
        private float _startAngle;
        private float _arcDegrees = 360f;
        private ArrayOrientation _orientation = ArrayOrientation.Keep;

        public ArrayModifier() { }

        public ArrayModifier(GraphNode source) : base(source) { }

        public override string DisplayName => "Array";

        /// <summary>StableIds of instances owned by this modifier (serialized).</summary>
        [Browsable(false)]
        public List<string> OwnedInstanceIds { get; set; } = new();

        public bool IsPropertyVisible(string propertyName)
        {
            if (propertyName == nameof(Offset))
                return _mode == ArrayMode.Linear && _boundsSnap == ArrayBoundsSnap.Custom;

            if (propertyName == nameof(SnapOffsetFromBounds))
                return _mode == ArrayMode.Linear;

            if (propertyName is nameof(Radius) or nameof(Axis) or nameof(StartAngle)
                or nameof(ArcDegrees) or nameof(Orientation))
                return _mode == ArrayMode.Radial;

            return true;
        }

        [ShowInEditor]
        [Category("Array")]
        [DisplayName("Mode")]
        public ArrayMode Mode
        {
            get => _mode;
            set
            {
                if (_mode == value) return;
                _mode = value;
                RebuildPreview();
            }
        }

        [ShowInEditor]
        [Category("Array")]
        [DisplayName("Instances")]
        [Range(1, 256)]
        public int Instances
        {
            get => _instances;
            set
            {
                int v = Math.Clamp(value, 1, 256);
                if (_instances == v) return;
                _instances = v;
                RebuildPreview();
            }
        }

        [ShowInEditor]
        [Category("Array")]
        [DisplayName("Offset")]
        public ArrayBoundsSnap SnapOffsetFromBounds
        {
            get => _boundsSnap;
            set
            {
                if (_boundsSnap == value) return;

                // Entering Custom: seed the editable amount from the previous bounds mode.
                if (value == ArrayBoundsSnap.Custom && _boundsSnap != ArrayBoundsSnap.Custom)
                    _offset = ComputeBoundsOffset(_boundsSnap);

                _boundsSnap = value;
                RebuildPreview();
            }
        }

        [ShowInEditor]
        [Category("Array")]
        [DisplayName("Offset Amount")]
        public Vector3 Offset
        {
            get => _offset;
            set
            {
                if (_offset == value) return;
                _offset = value;
                if (_mode == ArrayMode.Linear && _boundsSnap == ArrayBoundsSnap.Custom)
                    RebuildPreview();
            }
        }

        [ShowInEditor]
        [Category("Radial")]
        [DisplayName("Radius")]
        [Range(0.01f, 1000f)]
        public float Radius
        {
            get => _radius;
            set
            {
                float v = Math.Max(0.01f, value);
                if (Math.Abs(_radius - v) < 1e-6f) return;
                _radius = v;
                if (_mode == ArrayMode.Radial)
                    RebuildPreview();
            }
        }

        [ShowInEditor]
        [Category("Radial")]
        [DisplayName("Axis")]
        public ArrayAxis Axis
        {
            get => _axis;
            set
            {
                if (_axis == value) return;
                _axis = value;
                if (_mode == ArrayMode.Radial)
                    RebuildPreview();
            }
        }

        [ShowInEditor]
        [Category("Radial")]
        [DisplayName("Start Angle")]
        public float StartAngle
        {
            get => _startAngle;
            set
            {
                if (Math.Abs(_startAngle - value) < 1e-4f) return;
                _startAngle = value;
                if (_mode == ArrayMode.Radial)
                    RebuildPreview();
            }
        }

        [ShowInEditor]
        [Category("Radial")]
        [DisplayName("Arc Degrees")]
        [Range(0.1f, 360f)]
        public float ArcDegrees
        {
            get => _arcDegrees;
            set
            {
                float v = Math.Clamp(value, 0.1f, 360f);
                if (Math.Abs(_arcDegrees - v) < 1e-4f) return;
                _arcDegrees = v;
                if (_mode == ArrayMode.Radial)
                    RebuildPreview();
            }
        }

        [ShowInEditor]
        [Category("Radial")]
        [DisplayName("Orientation")]
        public ArrayOrientation Orientation
        {
            get => _orientation;
            set
            {
                if (_orientation == value) return;
                _orientation = value;
                if (_mode == ArrayMode.Radial)
                    RebuildPreview();
            }
        }

        public override void RebuildPreview()
        {
            if (_rebuilding || SuspendRebuild || Source == null || IsApplied)
                return;

            _rebuilding = true;
            try
            {
                ClearOwnedInstances(refresh: false);

                var graph = Source.Graph ?? EditorGlobals.CurrentGraph;
                if (graph == null || _instances <= 1)
                {
                    SyncOwnedIds();
                    EditorNodeCommands.RefreshScene(graph);
                    return;
                }

                GraphNode? parent = Source.Parent as GraphNode;

                for (int i = 1; i < _instances; i++)
                {
                    var inst = NodeInstance.CreateFrom(Source, $"{Source.Name}_Instance_{i}");
                    ApplyTransform(inst, i);
                    inst.EnsureStableId();

                    if (parent != null)
                        parent.AddChild(inst);
                    else
                        graph.AddRoot(inst);

                    _ownedInstances.Add(inst);
                }

                SyncOwnedIds();
                EditorNodeCommands.RefreshScene(graph);
            }
            finally
            {
                _rebuilding = false;
            }
        }

        public override void Apply()
        {
            if (Source == null)
            {
                Console.WriteLine("[Array] Apply ignored — no Source node.");
                return;
            }

            // Bake current preview instances into the scene as normal nodes.
            // Allow rebuild even if a legacy IsApplied flag was stuck on.
            bool wasApplied = IsApplied;
            IsApplied = false;
            if (_ownedInstances.Count == 0)
            {
                if (OwnedInstanceIds.Count > 0)
                    RebindOwnedFromIds();
                if (_ownedInstances.Count == 0 && !wasApplied)
                    RebuildPreview();
            }
            else
            {
                UpdateOwnedTransforms();
            }

            // Drop ownership — instances remain as ordinary siblings/roots.
            _ownedInstances.Clear();
            OwnedInstanceIds.Clear();
            IsApplied = true;

            var graph = Source.Graph ?? EditorGlobals.CurrentGraph;
            if (graph != null)
            {
                graph.IsDirty = true;
                graph.StructureDirty = true;
            }

            CommitAndDetachFromSource();
            EditorNodeCommands.RefreshScene(graph);
            Console.WriteLine($"[Array] Applied and removed modifier from source.");
        }

        public override void DiscardOutputs()
        {
            ClearOwnedInstances(refresh: true);
            OwnedInstanceIds.Clear();
        }

        public override void OnAfterSceneLoad()
        {
            SuspendRebuild = false;

            // If instance nodes already exist in the saved scene, the array is done —
            // keep those nodes and strip the modifier so it cannot regenerate on the next load.
            RebindOwnedFromIds();
            if (IsApplied || _ownedInstances.Count > 0)
            {
                Console.WriteLine(
                    $"[Array] Scene load: finalizing '{Source?.Name}' " +
                    $"(IsApplied={IsApplied}, liveInstances={_ownedInstances.Count}).");
                _ownedInstances.Clear();
                OwnedInstanceIds.Clear();
                IsApplied = true;
                CommitAndDetachFromSource();
                return;
            }

            // Truly unapplied with no saved instances: build a live preview.
            OwnedInstanceIds.Clear();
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

        /// <summary>After scene load: resolve OwnedInstanceIds into live node refs.</summary>
        public void RebindOwnedFromIds()
        {
            _ownedInstances.Clear();
            if (Source?.Graph == null || OwnedInstanceIds == null || OwnedInstanceIds.Count == 0)
                return;

            foreach (string id in OwnedInstanceIds)
            {
                if (string.IsNullOrEmpty(id)) continue;
                var node = FindByStableId(Source.Graph, id) as NodeInstance;
                if (node != null)
                    _ownedInstances.Add(node);
            }
        }

        private void UpdateOwnedTransforms()
        {
            for (int i = 0; i < _ownedInstances.Count; i++)
                ApplyTransform(_ownedInstances[i], i + 1);
        }

        private void SyncOwnedIds()
        {
            OwnedInstanceIds = _ownedInstances
                .Where(n => n != null)
                .Select(n =>
                {
                    n.EnsureStableId();
                    return n.StableId;
                })
                .ToList();
        }

        private void ClearOwnedInstances(bool refresh)
        {
            var graph = Source?.Graph ?? EditorGlobals.CurrentGraph;
            foreach (var inst in _ownedInstances)
            {
                if (inst == null) continue;
                if (inst.Parent is GraphNode p)
                    p.RemoveChild(inst);
                else
                    graph?.RemoveRoot(inst);
            }
            _ownedInstances.Clear();

            if (refresh)
                EditorNodeCommands.RefreshScene(graph);
        }

        private static GraphNode? FindByStableId(GameGraph graph, string stableId)
        {
            GraphNode? found = null;
            void Walk(GraphNode n)
            {
                if (found != null) return;
                if (string.Equals(n.StableId, stableId, StringComparison.Ordinal))
                {
                    found = n;
                    return;
                }
                foreach (var c in n.Children.OfType<GraphNode>())
                    Walk(c);
            }
            foreach (var r in graph.Roots)
                Walk(r);
            return found;
        }

        private Vector3 GetEffectiveOffset()
        {
            if (_boundsSnap == ArrayBoundsSnap.Custom)
                return _offset;
            return ComputeBoundsOffset(_boundsSnap);
        }

        private Vector3 ComputeBoundsOffset(ArrayBoundsSnap snap)
        {
            if (Source == null || !NodeInstance.TryGetLocalMeshSize(Source, out Vector3 size))
                size = new Vector3(1f, 1f, 1f);

            Vector3 half = size * 0.5f;
            return snap switch
            {
                ArrayBoundsSnap.FullX => new Vector3(size.X, 0f, 0f),
                ArrayBoundsSnap.HalfX => new Vector3(half.X, 0f, 0f),
                ArrayBoundsSnap.FullY => new Vector3(0f, size.Y, 0f),
                ArrayBoundsSnap.HalfY => new Vector3(0f, half.Y, 0f),
                ArrayBoundsSnap.FullZ => new Vector3(0f, 0f, size.Z),
                ArrayBoundsSnap.HalfZ => new Vector3(0f, 0f, half.Z),
                ArrayBoundsSnap.FullXYZ => size,
                ArrayBoundsSnap.HalfXYZ => half,
                _ => _offset
            };
        }

        private void ApplyTransform(NodeInstance inst, int index)
        {
            inst.LocalScale = Source.LocalScale;

            if (_mode == ArrayMode.Linear)
            {
                inst.LocalPosition = Source.LocalPosition + GetEffectiveOffset() * index;
                inst.LocalRotation = Source.LocalRotation;
                return;
            }

            float angleDeg = _startAngle + _arcDegrees * index / Math.Max(1, _instances);
            float rad = MathHelper.DegreesToRadians(angleDeg);
            float c = MathF.Cos(rad) * _radius;
            float s = MathF.Sin(rad) * _radius;
            Vector3 radial = _axis switch
            {
                ArrayAxis.X => new Vector3(0f, c, s),
                ArrayAxis.Y => new Vector3(c, 0f, s),
                _ => new Vector3(c, s, 0f)
            };

            inst.LocalPosition = Source.LocalPosition + radial;

            if (_orientation == ArrayOrientation.Keep)
            {
                inst.LocalRotation = Source.LocalRotation;
                return;
            }

            Vector3 up = _axis switch
            {
                ArrayAxis.X => Vector3.UnitX,
                ArrayAxis.Y => Vector3.UnitY,
                _ => Vector3.UnitZ
            };
            Vector3 eye = inst.LocalPosition;
            Vector3 target = Source.LocalPosition;
            Vector3 forward = target - eye;
            if (forward.LengthSquared < 1e-8f)
            {
                inst.LocalRotation = Source.LocalRotation;
                return;
            }

            forward.Normalize();
            if (Math.Abs(Vector3.Dot(forward, up)) > 0.98f)
                up = Math.Abs(up.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;

            Matrix4 view = Matrix4.LookAt(eye, target, up);
            Matrix4 world = Matrix4.Invert(view);
            inst.LocalRotation = Matrix4.CreateFromQuaternion(world.ExtractRotation());
        }
    }
}
