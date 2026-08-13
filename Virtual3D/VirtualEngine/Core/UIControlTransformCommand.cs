using OpenTK.Mathematics;
using Virtual3D.UI;

namespace Virtual3D.Core
{
    /// <summary>Undo/redo for GUI designer moves, resizes, and rotation (including TDRotation).</summary>
    public class UIControlTransformCommand : ICommand
    {
        private readonly UIControl _target;
        private readonly Vector2 _oldPos;
        private readonly Vector2 _newPos;
        private readonly Vector2 _oldSize;
        private readonly Vector2 _newSize;
        private readonly float _oldRotation;
        private readonly float _newRotation;
        private readonly Vector3 _oldTdRotation;
        private readonly Vector3 _newTdRotation;
        private readonly string _member;

        public string Description => $"Transform {_target.Name} ({_member})";

        public UIControlTransformCommand(
            UIControl target,
            Vector2 oldPos, Vector2 newPos,
            Vector2 oldSize, Vector2 newSize,
            float oldRotation, float newRotation,
            Vector3 oldTdRotation, Vector3 newTdRotation,
            string member)
        {
            _target = target;
            _oldPos = oldPos;
            _newPos = newPos;
            _oldSize = oldSize;
            _newSize = newSize;
            _oldRotation = oldRotation;
            _newRotation = newRotation;
            _oldTdRotation = oldTdRotation;
            _newTdRotation = newTdRotation;
            _member = member;
        }

        public void Execute() => Apply(_newPos, _newSize, _newRotation, _newTdRotation);

        public void Undo() => Apply(_oldPos, _oldSize, _oldRotation, _oldTdRotation);

        private void Apply(Vector2 pos, Vector2 size, float rotation, Vector3 tdRotation)
        {
            _target.Position = pos;
            _target.Size = size;
            _target.Rotation = rotation;
            _target.TDRotation = tdRotation;
        }
    }
}
