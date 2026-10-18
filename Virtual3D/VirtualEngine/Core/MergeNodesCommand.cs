using System.Collections.Generic;
using Virtual3D.World;

namespace Virtual3D.Core
{
    /// <summary>
    /// Adds a merged node and removes the source roots. Undo restores the sources and drops the merge.
    /// </summary>
    public sealed class MergeNodesCommand : ICommand
    {
        private readonly GameGraph _graph;
        private readonly GraphNode _merged;
        private readonly GraphNode? _mergedParent;
        private readonly List<SourceEntry> _sources;

        private readonly struct SourceEntry
        {
            public readonly GraphNode Node;
            public readonly GraphNode? Parent;
            public readonly int Index;

            public SourceEntry(GraphNode node, GraphNode? parent, int index)
            {
                Node = node;
                Parent = parent;
                Index = index;
            }
        }

        public string Description => $"Merge → {_merged.Name}";

        public MergeNodesCommand(
            GameGraph graph,
            GraphNode merged,
            GraphNode? mergedParent,
            IReadOnlyList<GraphNode> sources)
        {
            _graph = graph;
            _merged = merged;
            _mergedParent = mergedParent;
            _sources = new List<SourceEntry>(sources.Count);
            foreach (var node in sources)
            {
                var parent = node.Parent as GraphNode;
                int index = parent != null
                    ? parent.Children.IndexOf(node)
                    : graph.Roots.IndexOf(node);
                _sources.Add(new SourceEntry(node, parent, index));
            }
        }

        public void Execute()
        {
            // Highest index first so sibling indices stay valid while removing.
            var ordered = new List<SourceEntry>(_sources);
            ordered.Sort((a, b) =>
            {
                bool sameParent = ReferenceEquals(a.Parent, b.Parent);
                if (!sameParent)
                    return 0;
                return b.Index.CompareTo(a.Index);
            });

            foreach (var src in ordered)
            {
                if (src.Node is ParticleFXNode pfx)
                {
                    pfx.Stop();
                    pfx.BindParticleSystem(null);
                }

                if (src.Parent != null)
                    src.Parent.RemoveChild(src.Node);
                if (_graph.Roots.Contains(src.Node))
                    _graph.RemoveRoot(src.Node);
            }

            if (_mergedParent != null)
            {
                if (_merged.Parent != _mergedParent)
                    _mergedParent.AddChild(_merged);
            }
            else if (!_graph.Roots.Contains(_merged))
            {
                _graph.AddRoot(_merged);
            }

            _graph.IsDirty = true;
            _graph.StructureDirty = true;
            _graph.InvalidateBVH();
        }

        public void Undo()
        {
            if (_mergedParent != null)
                _mergedParent.RemoveChild(_merged);
            else
                _graph.RemoveRoot(_merged);

            // Restore lowest index first within each parent.
            var ordered = new List<SourceEntry>(_sources);
            ordered.Sort((a, b) =>
            {
                bool sameParent = ReferenceEquals(a.Parent, b.Parent);
                if (!sameParent)
                    return 0;
                return a.Index.CompareTo(b.Index);
            });

            foreach (var src in ordered)
            {
                if (src.Parent != null)
                {
                    if (src.Node.Parent != src.Parent)
                        src.Parent.AddChild(src.Node);
                    src.Parent.Children.Remove(src.Node);
                    src.Parent.Children.Insert(
                        System.Math.Clamp(src.Index, 0, src.Parent.Children.Count),
                        src.Node);
                }
                else if (!_graph.Roots.Contains(src.Node))
                {
                    int insertAt = System.Math.Clamp(src.Index, 0, _graph.Roots.Count);
                    _graph.Roots.Insert(insertAt, src.Node);
                    src.Node.SetGraphInternal(_graph);
                }
            }

            _graph.IsDirty = true;
            _graph.StructureDirty = true;
            _graph.InvalidateBVH();
        }
    }
}
