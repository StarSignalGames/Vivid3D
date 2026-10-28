using System.Collections.Generic;

namespace Virtual3D.UI
{
    public enum GraphVarType
    {
        Float,
        Int,
        Vec2,
        Vec3,
        Vec4,
        Matrix,
        String,
        GraphNode,
        GameGraph,
        Tex2D
    }

    public class GraphVariable
    {
        public string Name { get; set; } = "NewVar";
        public GraphVarType Type { get; set; } = GraphVarType.Float;
        public object DefaultValue { get; set; } = 0.0f;
    }

    public class EditorGraph
    {
        public List<EditorNode> Nodes { get; } = new List<EditorNode>();
        public List<EditorLink> Links { get; } = new List<EditorLink>();
        public List<GraphVariable> Variables { get; } = new List<GraphVariable>();

        /// <summary>
        /// When true, Flow input pins accept multiple wires (state-machine graphs).
        /// Data pins still replace the previous link.
        /// </summary>
        public bool AllowMultipleFlowInputs { get; set; }

        public event System.Action? OnGraphChanged;
        public event System.Action<GraphVariable>? OnVariableModified;

        public void NotifyVariableModified(GraphVariable v) => OnVariableModified?.Invoke(v);

        public void AddNode(EditorNode node)
        {
            node.OwnerGraph = this;
            Nodes.Add(node);
            OnGraphChanged?.Invoke();
        }
    

        public void RemoveNode(EditorNode node)
        {
            Nodes.Remove(node);
            // Remove all links connected to this node
            Links.RemoveAll(l => l.Start.Owner == node || l.End.Owner == node);
            OnGraphChanged?.Invoke();
        }

        public EditorLink? Connect(EditorPin start, EditorPin end)
        {
            // Must be opposite directions
            if (start.Direction == end.Direction) return null;
            // Must not be on the same node
            if (start.Owner == end.Owner) return null;
            // Must be the same type, or one must be Wildcard
            if (start.Type != end.Type && start.Type != PinType.Wildcard && end.Type != PinType.Wildcard) return null;

            // Normalise so 'start' is always the Output and 'end' is the Input
            EditorPin output = start.IsOutput ? start : end;
            EditorPin input  = start.IsInput  ? start : end;

            // An input can only accept one wire — disconnect existing first
            // (state machines allow many Flow ins so several transitions can target one state).
            bool replaceExisting = input.Links.Count > 0
                && !(AllowMultipleFlowInputs && input.Type == PinType.Flow);
            if (replaceExisting)
            {
                Disconnect(input.Links[0]);
            }

            // Prevent duplicate links
            if (Links.Exists(l => l.Start == output && l.End == input)) return null;

            var link = new EditorLink(output, input);
            Links.Add(link);
            output.Links.Add(link);
            input.Links.Add(link);

            // Callbacks
            output.Owner.OnPinConnected(output, input);
            input.Owner.OnPinConnected(input, output);
            OnGraphChanged?.Invoke();

            return link;
        }

        public void Disconnect(EditorLink link)
        {
            Links.Remove(link);
            link.Start.Links.Remove(link);
            link.End.Links.Remove(link);

            // Callbacks
            link.Start.Owner.OnPinDisconnected(link.Start);
            link.End.Owner.OnPinDisconnected(link.End);
            OnGraphChanged?.Invoke();
        }

        public GraphVariable? FindVariable(string name)
        {
            return Variables.Find(v => v.Name == name);
        }
    }
}
