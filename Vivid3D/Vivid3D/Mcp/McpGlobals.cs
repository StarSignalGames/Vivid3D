using Vivid3D.Scripting;
using Vivid3D.World;

namespace VirtualEditor.Mcp
{
    /// <summary>
    /// Globals handed to <c>exec_csharp</c> snippets as <c>g</c>. The wrapper also exposes the most useful members as locals
    /// (<c>Graph</c>, <c>Selected</c>, <c>Selection</c>, <c>Find</c>, <c>Log</c>) so snippets stay short.
    /// </summary>
    public sealed class McpGlobals
    {
        private readonly List<string> _log = new();

        /// <summary>The scene graph being edited (null if no scene is loaded).</summary>
        public GameGraph? Graph => EditorGlobals.CurrentGraph;

        /// <summary>The primary selected node, if any.</summary>
        public GraphNode? Selected => EditorGlobals.SelectedNode;

        /// <summary>All selected nodes.</summary>
        public IReadOnlyList<GraphNode> Selection => EditorGlobals.SelectedNodes;

        public ScriptManager Scripts => ScriptManager.Instance;

        /// <summary>Find a node by id (StableId), path (scene/...) or name.</summary>
        public GraphNode? Find(string spec)
        {
            GameGraph? graph = EditorGlobals.CurrentGraph;
            return graph == null ? null : McpTools.ResolveNode(graph, spec);
        }

        /// <summary>Append a line to the 'log' array returned with the result.</summary>
        public void Log(object? value)
        {
            if (_log.Count < 500) _log.Add(Convert.ToString(value) ?? "null");
        }

        internal IReadOnlyList<string> Lines => _log;
    }
}
