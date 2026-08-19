using Virtual3D.World;

namespace Virtual3D.Core
{
    public sealed class NodeCreateCommand : ICommand
    {
        private readonly GameGraph _graph;
        private readonly GraphNode _node;
        private readonly GraphNode? _parent;

        public string Description => $"Create {_node.Name}";

        public NodeCreateCommand(GameGraph graph, GraphNode node, GraphNode? parent = null)
        {
            _graph = graph;
            _node = node;
            _parent = parent;
        }

        public void Execute()
        {
            if (_parent != null)
            {
                if (_node.Parent != _parent)
                    _parent.AddChild(_node);
            }
            else
            {
                _graph.AddRoot(_node);
            }

            _graph.IsDirty = true;
            _graph.StructureDirty = true;
            _graph.InvalidateBVH();
        }

        public void Undo()
        {
            if (_parent != null)
                _parent.RemoveChild(_node);
            else
                _graph.RemoveRoot(_node);

            _graph.IsDirty = true;
            _graph.StructureDirty = true;
            _graph.InvalidateBVH();
        }
    }
}
