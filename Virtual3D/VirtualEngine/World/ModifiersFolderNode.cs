using System.Collections.Generic;

namespace Virtual3D.World
{
    /// <summary>
    /// Editor-only Scene Graph row grouping a node's modifier stack.
    /// Never parented into the live scene; not serialized.
    /// </summary>
    public sealed class ModifiersFolderNode : GraphNode
    {
        public GraphNode OwnerNode { get; }

        public ModifiersFolderNode(GraphNode owner)
        {
            OwnerNode = owner ?? throw new System.ArgumentNullException(nameof(owner));
            Name = "Modifiers";
            IsEditorTransient = true;
        }
    }

    /// <summary>
    /// Editor-only Scene Graph row for one <see cref="Modifiers.NodeModifier"/> on a node.
    /// </summary>
    public sealed class ModifierProxyNode : GraphNode
    {
        public GraphNode OwnerNode { get; }
        public Virtual3D.World.Modifiers.NodeModifier Modifier { get; }

        public ModifierProxyNode(GraphNode owner, Virtual3D.World.Modifiers.NodeModifier modifier)
        {
            OwnerNode = owner ?? throw new System.ArgumentNullException(nameof(owner));
            Modifier = modifier ?? throw new System.ArgumentNullException(nameof(modifier));
            Name = modifier.DisplayName;
            IsEditorTransient = true;
        }

        public void RefreshLabel()
        {
            Name = Modifier?.DisplayName ?? "Modifier";
        }
    }
}
