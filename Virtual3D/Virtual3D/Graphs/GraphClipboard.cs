using System;
using System.Linq;
using OpenTK.Mathematics;
using Virtual3D.Graphs;
using Virtual3D.Input;
using Virtual3D.UI;

namespace VirtualEditor.Graphs
{
    public static class GraphClipboard
    {
        public const string Prefix = "V3DGRAPH\n";

        public static void Copy(IGraphEditor? editor)
        {
            if (editor?.Graph == null)
                return;
            var nodes = editor.SelectedNodes.Select(c => c.Node).ToList();
            if (nodes.Count == 0)
                return;
            GameInput.ClipboardString = Prefix + GraphSerializer.SerializeSelection(nodes, editor.Graph.Links);
        }

        public static void Cut(IGraphEditor? editor)
        {
            Copy(editor);
            editor?.DeleteSelectedNodes();
        }

        public static void Paste(IGraphEditor? editor)
        {
            if (editor?.Graph == null)
                return;
            string clip = GameInput.ClipboardString ?? "";
            if (!clip.StartsWith(Prefix, StringComparison.Ordinal))
                return;

            EditorGraph parsed;
            try
            {
                parsed = GraphSerializer.Deserialize(clip.Substring(Prefix.Length));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GraphClipboard] Paste failed: {ex.Message}");
                return;
            }

            foreach (var node in parsed.Nodes)
            {
                node.Id = Guid.NewGuid();
                node.Position += new Vector2(40, 40);
                editor.AddNodeToView(node);
            }

            foreach (var link in parsed.Links)
                editor.Graph.Connect(link.Start, link.End);
        }
    }
}
