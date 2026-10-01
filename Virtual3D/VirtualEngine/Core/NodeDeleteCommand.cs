using Virtual3D.World;

namespace Virtual3D.Core
{
    public sealed class NodeDeleteCommand : ICommand
    {
        private readonly GameGraph _graph;
        private readonly GraphNode _node;
        private readonly GraphNode? _parent;
        private readonly int _index;

        public string Description => $"Delete {_node.Name}";

        public NodeDeleteCommand(GameGraph graph, GraphNode node)
        {
            _graph = graph;
            _node = node;
            _parent = node.Parent as GraphNode;
            if (_parent != null)
                _index = _parent.Children.IndexOf(node);
            else
                _index = graph.Roots.IndexOf(node);
        }

        public void Execute()
        {
            if (_node is ParticleFXNode pfx)
            {
                pfx.Stop();
                pfx.BindParticleSystem(null);
            }

            if (_parent != null)
                _parent.RemoveChild(_node);
            // Attach can leave a former root still listed in Roots after parenting.
            if (_graph.Roots.Contains(_node))
                _graph.RemoveRoot(_node);

            _graph.IsDirty = true;
            _graph.StructureDirty = true;
            _graph.InvalidateBVH();
        }

        public void Undo()
        {
            if (_parent != null)
            {
                if (_node.Parent != _parent)
                    _parent.AddChild(_node);
                _parent.Children.Remove(_node);
                _parent.Children.Insert(System.Math.Clamp(_index, 0, _parent.Children.Count), _node);
            }
            else if (!_graph.Roots.Contains(_node))
            {
                int insertAt = System.Math.Clamp(_index, 0, _graph.Roots.Count);
                _graph.Roots.Insert(insertAt, _node);
                _node.SetGraphInternal(_graph);
            }

            _graph.IsDirty = true;
            _graph.StructureDirty = true;
            _graph.InvalidateBVH();
        }
    }
}
