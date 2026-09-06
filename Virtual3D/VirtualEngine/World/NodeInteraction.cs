using System.ComponentModel;
using Virtual3D.UI;

namespace Virtual3D.World
{
    /// <summary>
    /// Script attached to a <see cref="GraphNode"/> for interact / click callbacks.
    /// Unlike <see cref="NodeComponent"/>, interactions live on <see cref="GraphNode.Interactions"/>
    /// and are not scene-graph children. Works on imported mesh nodes and <see cref="GameNode"/>s.
    /// </summary>
    public abstract class NodeInteraction : GameObject
    {
        [Browsable(false)]
        public GraphNode? Node { get; internal set; }

        /// <summary>
        /// When true, <see cref="Entered"/> / <see cref="Left"/> only fire for colliders whose
        /// <see cref="GameNode.IsPlayer"/> is true (e.g. FPS Controller).
        /// </summary>
        [ShowInEditor]
        [Category("Interaction")]
        [Description("Only fire Entered/Left when the overlapping collider is a GameNode with IsPlayer.")]
        public bool ColliderForPlayer { get; set; }

        private bool _useSideConsumed;
        private bool _leftConsumed;
        private bool _hasEntered;

        public NodeInteraction()
        {
            Name = "Interaction";
            Category = "Interaction";
        }

        /// <summary>The <see cref="GraphNode"/> (or <see cref="GameNode"/>) this interaction is attached to.</summary>
        public GraphNode? GetOwnerNode() => Node;

        public virtual void OnAttach() { }

        public virtual void OnDetach() { }

        /// <summary>Called once per frame while this interaction is active.</summary>
        public virtual void UpdateInteraction(float dt) { }

        /// <summary>Primary click / select on this node.</summary>
        public virtual void Clicked() { }

        /// <summary>Double-click on this node.</summary>
        public virtual void DoubleClicked() { }

        /// <summary>Use / interact action (e.g. Use key) on this node.</summary>
        public virtual void Used() { }

        /// <summary>Player entered this interaction volume (collider overlap).</summary>
        public virtual void Entered() { }

        /// <summary>Player left this interaction volume (collider overlap).</summary>
        public virtual void Left() { }

        internal void DispatchEntered()
        {
            if (!IsActive) return;
            if (NodeUseOnce && _useSideConsumed) return;
            if (NodeUseOnce) _useSideConsumed = true;
            _hasEntered = true;
            SafeCall(Entered, nameof(Entered));
        }

        internal void DispatchLeft()
        {
            if (!IsActive) return;
            if (!_hasEntered) return;
            if (NodeUseOnce && _leftConsumed) return;
            if (NodeUseOnce) _leftConsumed = true;
            _hasEntered = false;
            SafeCall(Left, nameof(Left));
        }

        internal void DispatchClicked()
        {
            if (!TryConsumeUseSide()) return;
            SafeCall(Clicked, nameof(Clicked));
        }

        internal void DispatchDoubleClicked()
        {
            if (!TryConsumeUseSide()) return;
            SafeCall(DoubleClicked, nameof(DoubleClicked));
        }

        internal void DispatchUsed()
        {
            if (!TryConsumeUseSide()) return;
            SafeCall(Used, nameof(Used));
        }

        private bool NodeUseOnce => Node != null && Node.UseOnce;

        private bool TryConsumeUseSide()
        {
            if (!IsActive) return false;
            if (NodeUseOnce && _useSideConsumed) return false;
            if (NodeUseOnce) _useSideConsumed = true;
            return true;
        }

        private void SafeCall(System.Action action, string label)
        {
            try
            {
                action();
            }
            catch (System.Exception ex)
            {
                System.Console.WriteLine($"[NodeInteraction] {label}() threw on {GetType().Name}: {ex.Message}");
            }
        }
    }
}
