using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.World;

namespace VirtualEditor.Gizmos
{
    /// <summary>Captures local transforms at gizmo mouse-down and records undo on mouse-up.</summary>
    public static class GizmoTransformHistory
    {
        private struct Entry
        {
            public GraphNode Node;
            public Vector3 OldPos;
            public Matrix4 OldRot;
            public Vector3 OldScale;
        }

        private static List<Entry>? _entries;
        private static string _member = "Transform";

        public static void Capture(GraphNode? node, string member)
        {
            if (node == null)
            {
                _entries = null;
                return;
            }

            Capture(new[] { node }, member);
        }

        public static void Capture(IEnumerable<GraphNode> nodes, string member)
        {
            _entries = new List<Entry>();
            _member = member;
            foreach (var node in nodes)
            {
                if (node == null) continue;
                if (_entries.Exists(e => ReferenceEquals(e.Node, node))) continue;
                _entries.Add(new Entry
                {
                    Node = node,
                    OldPos = node.LocalPosition,
                    OldRot = node.LocalRotation,
                    OldScale = node.LocalScale
                });
            }

            if (_entries.Count == 0)
                _entries = null;
        }

        public static void CaptureSelection(string member)
        {
            if (MeshEditTransform.IsArmed)
            {
                MeshEditTransform.Capture(member);
                _entries = null;
                return;
            }

            Capture(EditorGlobals.GetGizmoTransformTargets(), member);
        }

        public static void Commit()
        {
            if (MeshEditTransform.Commit())
            {
                _entries = null;
                return;
            }

            var entries = _entries;
            _entries = null;
            if (entries == null || entries.Count == 0)
                return;

            var commands = new List<NodeTransformCommand>();
            foreach (var e in entries)
            {
                Vector3 newPos = e.Node.LocalPosition;
                Matrix4 newRot = e.Node.LocalRotation;
                Vector3 newScale = e.Node.LocalScale;
                if (!NodeTransformCommand.Changed(e.OldPos, e.OldRot, e.OldScale, newPos, newRot, newScale))
                    continue;

                commands.Add(new NodeTransformCommand(
                    e.Node, e.OldPos, e.OldRot, e.OldScale, newPos, newRot, newScale, _member));
            }

            if (commands.Count == 0)
                return;

            if (commands.Count == 1)
                HistoryManager.PushExecuted(commands[0]);
            else
                HistoryManager.PushExecuted(new MultiNodeTransformCommand(commands, _member));

            entries[0].Node.Graph?.InvalidateTransformCache();
        }
    }
}
