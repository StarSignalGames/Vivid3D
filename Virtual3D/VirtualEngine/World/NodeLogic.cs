using System;
using System.Collections.Generic;
using System.ComponentModel;
using OpenTK.Mathematics;
using Virtual3D.UI;

namespace Virtual3D.World
{
    /// <summary>
    /// End-user gameplay script attached to a <see cref="GraphNode"/>.
    /// Unlike <see cref="NodeComponent"/>, logics live on <see cref="GraphNode.Logics"/>
    /// and are not scene-graph children. Drop a <c>MyClass : NodeLogic</c> script onto a
    /// node in the Scene Graph to attach it.
    /// </summary>
    /// <remarks>
    /// Lifecycle: <see cref="OnInit"/> once when attached, <see cref="OnPlay"/> /
    /// <see cref="OnStop"/> with the scene play session, <see cref="OnUpdate"/> each
    /// frame while playing. Prefer these hooks over replacing owner behaviour —
    /// use <see cref="Owner"/> / <see cref="Node"/> to call into the host node.
    /// </remarks>
    public abstract class NodeLogic : GameObject
    {
        private GraphNode? _node;

        /// <summary>The <see cref="GraphNode"/> this logic is attached to.</summary>
        [Browsable(false)]
        public GraphNode? Node
        {
            get => _node;
            internal set => _node = value;
        }

        /// <summary>Same as <see cref="Node"/> — the host this logic is part of.</summary>
        [Browsable(false)]
        public GraphNode? Owner => _node;

        /// <summary>Scene graph that owns <see cref="Node"/>, if any.</summary>
        [Browsable(false)]
        public GameGraph? Graph => _node?.Graph;

        /// <summary>True while the host node is in a play session.</summary>
        [Browsable(false)]
        public bool IsPlaying => _node != null && _node.IsPlaying;

        /// <summary>Delta time for the current <see cref="OnUpdate"/> call (0 outside update).</summary>
        [Browsable(false)]
        public float DeltaTime { get; private set; }

        public NodeLogic()
        {
            Name = "Logic";
            Category = "Logic";
        }

        // ── Lifecycle (override in MyClass : NodeLogic) ──────────────────────

        /// <summary>Called once when this logic is attached to a node (drop or scene load).</summary>
        public virtual void OnInit() { }

        /// <summary>Called when the scene enters Play on the host node.</summary>
        public virtual void OnPlay() { }

        /// <summary>Called when Play stops on the host node.</summary>
        public virtual void OnStop() { }

        /// <summary>Called every frame while the scene is playing and this logic is active.</summary>
        public virtual void OnUpdate(float dt) { }

        /// <summary>Called immediately after <see cref="Node"/> is assigned.</summary>
        public virtual void OnAttach() { }

        /// <summary>Called just before this logic is removed from its host.</summary>
        public virtual void OnDetach() { }

        // ── Host shortcuts (do not replace owner APIs — thin wrappers) ───────

        public Vector3 LocalPosition
        {
            get => _node?.LocalPosition ?? Vector3.Zero;
            set { if (_node != null) _node.LocalPosition = value; }
        }

        public Vector3 WorldPosition => _node?.WorldPosition ?? Vector3.Zero;

        public Vector3 EulerRotation
        {
            get => _node?.EulerRotation ?? Vector3.Zero;
            set { if (_node != null) _node.EulerRotation = value; }
        }

        public Vector3 LocalScale
        {
            get => _node?.LocalScale ?? Vector3.One;
            set { if (_node != null) _node.LocalScale = value; }
        }

        public Vector3 Forward => _node?.Forward ?? -Vector3.UnitZ;

        public bool Visible
        {
            get => _node == null || _node.IsVisible;
            set { if (_node != null) _node.IsVisible = value; }
        }

        public T? GetComponent<T>() where T : NodeComponent =>
            _node?.GetComponent<T>();

        public T? GetInteraction<T>() where T : NodeInteraction =>
            _node?.GetInteraction<T>();

        public T? GetLogic<T>() where T : NodeLogic =>
            _node?.GetLogic<T>();

        public List<T> GetLogicList<T>() where T : NodeLogic =>
            _node != null ? _node.GetLogicList<T>() : new List<T>();

        /// <summary>Find a child <see cref="GraphNode"/> by name under the owner (non-recursive).</summary>
        public GraphNode? FindChild(string name)
        {
            if (_node == null || string.IsNullOrEmpty(name)) return null;
            var children = _node.Children;
            for (int i = 0; i < children.Count; i++)
            {
                if (children[i] is GraphNode gn
                    && string.Equals(gn.Name, name, StringComparison.OrdinalIgnoreCase))
                    return gn;
            }
            return null;
        }

        /// <summary>Scene-wide lookup by name (via <see cref="CurrentScene"/>).</summary>
        public GraphNode? FindNodeByName(string name) =>
            CurrentScene.FindNodeByName(name);

        /// <summary>Scene-wide lookup of the first node of type <typeparamref name="T"/>.</summary>
        public T? FindNode<T>() where T : GraphNode =>
            CurrentScene.FindNode<T>();

        public List<GraphNode> FindNodesWithTag(string tag) =>
            CurrentScene.FindNodesWithTag(tag);

        public bool HasTag(string tag) =>
            _node != null && _node.HasTag(tag);

        public void AddTag(string tag) => _node?.AddTag(tag);

        public void RemoveTag(string tag) => _node?.RemoveTag(tag);

        /// <summary>Play an animation on the owner's <see cref="AnimatorComponent"/> if present.</summary>
        public void PlayAnimation(string name) => _node?.PlayAnimation(name);

        /// <summary>Console log prefixed with this logic type and owner name.</summary>
        public void Log(string message)
        {
            string owner = _node?.Name ?? "(no owner)";
            Console.WriteLine($"[{GetType().Name} @ {owner}] {message}");
        }

        // ── Internal dispatch ────────────────────────────────────────────────

        internal void DispatchInit() => SafeCall(OnInit, nameof(OnInit));

        internal void DispatchPlay() => SafeCall(OnPlay, nameof(OnPlay));

        internal void DispatchStop() => SafeCall(OnStop, nameof(OnStop));

        internal void DispatchUpdate(float dt)
        {
            if (!IsActive) return;
            DeltaTime = dt;
            try
            {
                OnUpdate(dt);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[NodeLogic] OnUpdate() threw on {GetType().Name}: {ex.Message}");
            }
            finally
            {
                DeltaTime = 0f;
            }
        }

        internal void DispatchAttach() => SafeCall(OnAttach, nameof(OnAttach));

        internal void DispatchDetach() => SafeCall(OnDetach, nameof(OnDetach));

        private void SafeCall(Action action, string label)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[NodeLogic] {label}() threw on {GetType().Name}: {ex.Message}");
            }
        }
    }
}
