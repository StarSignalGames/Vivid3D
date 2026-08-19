using OpenTK.Mathematics;
using Virtual3D.World;

namespace Virtual3D.Core
{
    public sealed class NodeTransformCommand : ICommand
    {
        private readonly GraphNode _node;
        private readonly Vector3 _oldPos, _newPos;
        private readonly Matrix4 _oldRot, _newRot;
        private readonly Vector3 _oldScale, _newScale;
        private readonly string _member;

        public string Description => $"{_member} {_node.Name}";

        public NodeTransformCommand(
            GraphNode node,
            Vector3 oldPos, Matrix4 oldRot, Vector3 oldScale,
            Vector3 newPos, Matrix4 newRot, Vector3 newScale,
            string member = "Transform")
        {
            _node = node;
            _oldPos = oldPos;
            _oldRot = oldRot;
            _oldScale = oldScale;
            _newPos = newPos;
            _newRot = newRot;
            _newScale = newScale;
            _member = member;
        }

        public static bool Changed(
            Vector3 oldPos, Matrix4 oldRot, Vector3 oldScale,
            Vector3 newPos, Matrix4 newRot, Vector3 newScale)
        {
            const float eps = 1e-6f;
            if ((oldPos - newPos).LengthSquared > eps) return true;
            if ((oldScale - newScale).LengthSquared > eps) return true;
            return !RotationsEqual(oldRot, newRot, eps);
        }

        public void Execute() => Apply(_newPos, _newRot, _newScale);

        public void Undo() => Apply(_oldPos, _oldRot, _oldScale);

        private void Apply(Vector3 pos, Matrix4 rot, Vector3 scale)
        {
            _node.LocalPosition = pos;
            _node.LocalRotation = rot;
            _node.LocalScale = scale;
            _node.UpdateWorldTransform(Matrix4.Identity);
            _node.Graph?.InvalidateTransformCache();
            if (_node.Graph != null)
                _node.Graph.IsDirty = true;
        }

        private static bool RotationsEqual(Matrix4 a, Matrix4 b, float eps)
        {
            if ((a.Row0 - b.Row0).LengthSquared > eps) return false;
            if ((a.Row1 - b.Row1).LengthSquared > eps) return false;
            if ((a.Row2 - b.Row2).LengthSquared > eps) return false;
            if ((a.Row3 - b.Row3).LengthSquared > eps) return false;
            return true;
        }
    }
}
