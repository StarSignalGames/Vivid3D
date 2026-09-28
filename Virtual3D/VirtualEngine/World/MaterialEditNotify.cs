using Virtual3D.Draw;

namespace Virtual3D.World
{
    /// <summary>
    /// Material-select edits the live <see cref="Material"/> on the mesh.
    /// The viewport keeps a GPU copy of that material until the resolve cache is rebuilt.
    /// Marks owning mesh components so scene save persists the edit.
    /// </summary>
    public static class MaterialEditNotify
    {
        /// <summary>
        /// Node that was material-picked (or last known owner). Used when the graph
        /// walk cannot match by reference alone.
        /// </summary>
        public static GraphNode? HintOwnerNode { get; set; }

        public static void Notify(Material mat)
        {
            var graph = CurrentScene.Graph;
            bool touched = false;

            if (HintOwnerNode != null)
                touched |= MarkNode(HintOwnerNode, mat);

            if (graph != null)
            {
                var roots = graph.Roots;
                for (int i = 0; i < roots.Count; i++)
                {
                    if (roots[i] is GraphNode gn)
                        touched |= MarkNodeRecursive(gn, mat);
                }

                if (touched)
                    graph.IsDirty = true;
            }

            GameRenderer.InvalidateAllCaches();
        }

        private static bool MarkNodeRecursive(GraphNode node, Material mat)
        {
            bool touched = MarkNode(node, mat);
            var children = node.Children;
            for (int i = 0; i < children.Count; i++)
            {
                if (children[i] is GraphNode child)
                    touched |= MarkNodeRecursive(child, mat);
            }
            return touched;
        }

        private static bool MarkNode(GraphNode node, Material mat)
        {
            bool touched = false;
            foreach (var smc in node.GetComponents<StaticMeshComponent>())
            {
                if (ReferenceEquals(smc.Material, mat))
                {
                    smc.HasCustomMaterial = true;
                    touched = true;
                }
            }

            foreach (var sk in node.GetComponents<SkeletalMeshComponent>())
            {
                if (ReferenceEquals(sk.Material, mat))
                {
                    sk.HasCustomMaterial = true;
                    touched = true;
                }
            }

            return touched;
        }
    }
}
