using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.World;

namespace VirtualEditor.Gizmos
{
    /// <summary>Captures a node's local transform at gizmo mouse-down and records undo on mouse-up.</summary>
    public static class GizmoTransformHistory
    {
        private static GraphNode? _node;
        private static Vector3 _oldPos;
        private static Matrix4 _oldRot;
        private static Vector3 _oldScale;
        private static string _member = "Transform";

        public static void Capture(GraphNode? node, string member)
        {
            if (node == null)
            {
                _node = null;
                return;
            }

            _node = node;
            _oldPos = node.LocalPosition;
            _oldRot = node.LocalRotation;
            _oldScale = node.LocalScale;
            _member = member;
        }

        public static void Commit()
        {
            var node = _node;
            _node = null;
            if (node == null)
                return;

            Vector3 newPos = node.LocalPosition;
            Matrix4 newRot = node.LocalRotation;
            Vector3 newScale = node.LocalScale;
            if (!NodeTransformCommand.Changed(_oldPos, _oldRot, _oldScale, newPos, newRot, newScale))
                return;

            HistoryManager.PushExecuted(new NodeTransformCommand(
                node, _oldPos, _oldRot, _oldScale, newPos, newRot, newScale, _member));
            node.Graph?.InvalidateTransformCache();
        }
    }
}
