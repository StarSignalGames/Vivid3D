using OpenTK.Mathematics;
using System.ComponentModel;
using Virtual3D.UI;
using System.Reflection;
using System.Collections.Generic;
using System.Linq;
using Virtual3D.Core;
using OpenTK.Windowing.Common;

namespace Virtual3D.World
{
    public abstract class GameObject : IDynamicProperties
    {
        [ShowInEditor]
        [Category("General")]
        public string Name { get; set; } = "Object";
        public string Category { get; set; } = "General";

        /// <summary>
        /// Persistent identity for scene references (interaction slots, etc.).
        /// Survives rename and names that contain '.' (path delimiters).
        /// </summary>
        [Browsable(false)]
        public string StableId { get; set; } = CreateStableId();

        /// <summary>Allocate a new stable id (e.g. after duplicating a node).</summary>
        public static string CreateStableId() => Guid.NewGuid().ToString("N");

        /// <summary>Ensure <see cref="StableId"/> is non-empty (legacy loads / clones).</summary>
        public void EnsureStableId()
        {
            if (string.IsNullOrWhiteSpace(StableId))
                StableId = CreateStableId();
        }
        [ShowInEditor]
        [Category("General")]
        [Description("Whether this object is currently active and processing updates/rendering.")]
        public bool IsActive { get; set; } = true;
        
        public object? Tag { get; set; }
        public Vector2 Position { get; set; }
        
        [Category("Transform")]
        [Description("Local rotation in degrees.")]
        [Range(0.0f, 360.0f)]
        public float Rotation { get; set; } = 0.0f; // Local rotation in degrees
        
        [Category("Transform")]
        [Description("Local direction offset in degrees.")]
        [Range(0.0f, 360.0f)]
        public float Direction { get; set; } = 0.0f; // Local direction in degrees
        public float Scale { get; set; } = 1.0f; // Local scale
        
        [Browsable(false)]
        private Dictionary<string, object?> _savedState = new Dictionary<string, object?>();
        
        [Browsable(false)]
        public float Z { get; set; } // Representing layer depth or height
        
        [Browsable(false)]
        private GameObject? _parent;
        public GameObject? Parent 
        { 
            get => _parent; 
            set 
            {
                if (_parent == value) return;
                
                // Defensive check to prevent cycles
                if (value != null)
                {
                    GameObject? ancestor = value;
                    while (ancestor != null)
                    {
                        if (ancestor == this)
                        {
                            throw new System.InvalidOperationException($"[GameObject] CRITICAL: Attempted to create a hierarchy cycle! Cannot set '{value.Name}' as a parent of '{Name}' because '{Name}' is already an ancestor of '{value.Name}'.");
                        }
                        ancestor = ancestor.Parent;
                    }
                }
                
                _parent = value;
            }
        }
        public System.Collections.Generic.List<GameObject> Children { get; } = new System.Collections.Generic.List<GameObject>();

        /// <summary>
        /// Alloc-free GraphNode child walk (struct enumerator — no LINQ OfType).
        /// Prefer this on Play / per-frame hierarchy paths.
        /// </summary>
        [Browsable(false)]
        public GraphChildEnumerable GraphChildren => new GraphChildEnumerable(Children);

        [Browsable(false)]
        public nkast.Aether.Physics2D.Dynamics.Body? PhysicsBody { get; set; }
        
        [Browsable(false)]
        public bool IsExpanded { get; set; } = true;

        public virtual void AddChild(GameObject child, bool preserveWorldTransform = true)
        {
            if (preserveWorldTransform)
            {
                Vector2 worldPos = child.WorldPosition;
                float worldRot = child.WorldRotation;
                float worldScale = child.WorldScale;

                if (child.Parent != null)
                {
                    child.Parent.Children.Remove(child);
                }

                child.Parent = this;
                Children.Add(child);

                // Preserve world transform
                child.WorldPosition = worldPos;
                child.WorldRotation = worldRot;
                child.WorldScale = worldScale;
            }
            else
            {
                if (child.Parent != null)
                {
                    child.Parent.Children.Remove(child);
                }

                child.Parent = this;
                Children.Add(child);
            }
        }

        public virtual void RemoveChild(GameObject child)
        {
            if (child.Parent == this)
            {
                Vector2 worldPos = child.WorldPosition;
                float worldRot = child.WorldRotation;
                float worldScale = child.WorldScale;

                child.Parent = null;
                Children.Remove(child);

                child.WorldPosition = worldPos;
                child.WorldRotation = worldRot;
                child.WorldScale = worldScale;
            }
        }
        public virtual void ClearChildren()
        {
            foreach (var child in Children.ToList())
            {
                RemoveChild(child);
            }
        }

        public virtual void OnUpdate(FrameEventArgs args) { }
        private float _childUpdateDt;
        private Action<GameObject>? _updateChild;

        public virtual void Update(float dt)
        {
            // Sibling subtrees are independent; fan out when there are enough children.
            // Nested Parallel is suppressed inside SceneGraphParallel so a deep tree does not
            // oversubscribe the pool. Snapshot inside ForChildren allows add/remove during Update.
            int n = Children.Count;
            if (n == 0)
                return;

            if (!EngineSettings.GraphJobsEnabled
                || n < SceneGraphParallel.MinCount
                || SceneGraphParallel.IsNested)
            {
                for (int i = n - 1; i >= 0; i--)
                {
                    if (i < Children.Count)
                        Children[i].Update(dt);
                }
                return;
            }

            _childUpdateDt = dt;
            _updateChild ??= UpdateChild;
            SceneGraphParallel.ForChildren(Children, _updateChild);
        }

        private void UpdateChild(GameObject child) => child.Update(_childUpdateDt);

        public virtual void OnStop() { }
        public virtual void OnDestroy() { }

        private static bool IsMathType(Type type)
        {
            if (type.IsPrimitive || type.IsEnum) return true;
            if (type == typeof(string)) return true; // Keep strings as they are used for PFX paths etc.
            if (type == typeof(Vector2) || type == typeof(Vector3) || type == typeof(Vector4)) return true;
            if (type == typeof(Quaternion) || type == typeof(Matrix4)) return true;
            
            // Nullables of math types
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Nullable<>))
            {
                return IsMathType(Nullable.GetUnderlyingType(type)!);
            }
            
            return false;
        }

        // Reflection over every property of every node was the cost of stopping a scene with
        // tens of thousands of nodes (8+ s). The eligible property lists depend only on the type, so
        // they are computed once per type.
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, PropertyInfo[]> _saveProps = new();
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, PropertyInfo[]> _restoreProps = new();

        private static PropertyInfo[] GetSaveProps(Type type) => _saveProps.GetOrAdd(type, t =>
            t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0
                            && p.GetCustomAttribute<BrowsableAttribute>()?.Browsable != false
                            && IsMathType(p.PropertyType)
                            // Runtime play flag — must not be snapshotted or Stop() can restore a stale value.
                            && p.Name != "IsPlaying"
                            && p.GetCustomAttribute<AuthoringPropertyAttribute>() == null)
                .ToArray());

        private static PropertyInfo[] GetRestoreProps(Type type) => _restoreProps.GetOrAdd(type, t =>
            t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0
                            && IsMathType(p.PropertyType)
                            && p.Name != "IsPlaying"
                            && p.GetCustomAttribute<AuthoringPropertyAttribute>() == null)
                .ToArray());

        public virtual void SaveState()
        {
            _savedState.Clear();

            foreach (var prop in GetSaveProps(this.GetType()))
            {
                try
                {
                    _savedState[prop.Name] = prop.GetValue(this);
                }
                catch { }
            }

            foreach (var child in Children)
            {
                child.SaveState();
            }
        }

        public virtual void RestoreState()
        {
            if (_savedState.Count > 0)
            {
                foreach (var prop in GetRestoreProps(this.GetType()))
                {
                    if (_savedState.TryGetValue(prop.Name, out object? val))
                    {
                        try
                        {
                            // Setters such as Position / Scale mark transforms and BVHs dirty even when the
                            // value is unchanged, which is very expensive across tens of thousands of nodes.
                            // Only write back values that actually differ from the snapshot.
                            if (Equals(prop.GetValue(this), val))
                                continue;
                            prop.SetValue(this, val);
                        }
                        catch { }
                    }
                }
            }

            foreach (var child in Children)
            {
                child.RestoreState();
            }
        }

        public virtual bool IsPropertyVisible(string propertyName)
        {
            return true;
        }

        /// <summary>
        /// Saves the object's configuration to a persistent store (e.g., .info file).
        /// </summary>
        public virtual void SaveConfig() { }

        [Browsable(false)]
        public float WorldRotation 
        { 
            get => (Parent?.WorldRotation ?? 0) + Rotation;
            set 
            {
                Rotation = value - (Parent?.WorldRotation ?? 0);
                if (PhysicsBody != null)
                {
                    PhysicsBody.Rotation = MathHelper.DegreesToRadians(value);
                }
            }
        }

        [Browsable(false)]
        public float WorldDirection => WorldRotation + Direction;

        [Browsable(false)]
        public float WorldScale 
        { 
            get => (Parent?.WorldScale ?? 1.0f) * Scale;
            set => Scale = value / (Parent?.WorldScale ?? 1.0f);
        }

        [Browsable(false)]
        public virtual Vector2 WorldPosition
        {
            get
            {
                if (Parent == null) return Position;
                // Recursive world position: Parent.WorldPos + Rotate(LocalPos * Parent.WorldScale, Parent.WorldRot)
                float rad = MathHelper.DegreesToRadians(Parent.WorldRotation);
                return Parent.WorldPosition + Virtual3D.Core.GameMaths.RotateVec2(Position * Parent.WorldScale, rad);
            }
            set
            {
                if (Parent == null)
                {
                    Position = value;
                }
                else
                {
                    // Convert world to local: Rotate( (WorldPos - Parent.WorldPos), -Parent.WorldRot) / Parent.WorldScale
                    Vector2 delta = value - Parent.WorldPosition;
                    float invRad = MathHelper.DegreesToRadians(-Parent.WorldRotation);
                    Position = Virtual3D.Core.GameMaths.RotateVec2(delta, invRad) / Parent.WorldScale;
                }

                if (PhysicsBody != null)
                {
                    PhysicsBody.Position = value.ToAether();
                }
            }
        }

        [Browsable(false)]
        public bool IsEditorTransient { get; set; } = false;

        public virtual void RenderEditor(Virtual3D.Draw.Draw2D renderer, Virtual3D.World.GameCamera camera, Vector2 viewCenter, float iconSize, bool isSelected)
        {
            if (IsEditorTransient) return;
            // Default implementation does nothing. Objects like GameLight can override to draw icons.
        }

        public static string GetUniqueName(string baseName, IEnumerable<string> existingNames)
        {
            var namesSet = new HashSet<string>(existingNames, StringComparer.OrdinalIgnoreCase);
            if (!namesSet.Contains(baseName)) return baseName;

            int index = 1;
            while (true)
            {
                string newName = $"{baseName}_{index}";
                if (!namesSet.Contains(newName)) 
                {
                    return newName;
                }
                index++;
            }
        }
    }

    /// <summary>Struct enumerator over <see cref="GraphNode"/> children — avoids LINQ OfType allocs.</summary>
    public readonly struct GraphChildEnumerable : IEnumerable<GraphNode>
    {
        private readonly List<GameObject> _children;

        public GraphChildEnumerable(List<GameObject> children) => _children = children;

        public Enumerator GetEnumerator() => new Enumerator(_children);

        IEnumerator<GraphNode> IEnumerable<GraphNode>.GetEnumerator() => GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

        public struct Enumerator : IEnumerator<GraphNode>
        {
            private readonly List<GameObject> _children;
            private int _index;
            private GraphNode? _current;

            public Enumerator(List<GameObject> children)
            {
                _children = children;
                _index = -1;
                _current = null;
            }

            public GraphNode Current => _current!;
            object System.Collections.IEnumerator.Current => Current!;

            public bool MoveNext()
            {
                var children = _children;
                while (++_index < children.Count)
                {
                    if (children[_index] is GraphNode gn)
                    {
                        _current = gn;
                        return true;
                    }
                }
                return false;
            }

            public void Reset() => _index = -1;
            public void Dispose() { }
        }
    }
}
