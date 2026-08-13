using System.ComponentModel;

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
    }
}
