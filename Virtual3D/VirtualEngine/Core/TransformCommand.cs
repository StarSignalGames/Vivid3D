using OpenTK.Mathematics;

namespace Virtual3D.Core
{
    public class TransformCommand : ICommand
    {
        private readonly Virtual3D.World.GameObject _target;
        private readonly Vector2 _oldPos, _newPos;
        private readonly float _oldRot, _newRot;
        private readonly float _oldScale, _newScale;
        private readonly Vector2 _oldSize, _newSize;
        private readonly string _member;

        public string Description => $"Transform {_target.Name} ({_member})";

        public TransformCommand(Virtual3D.World.GameObject target, Vector2 oldPos, Vector2 newPos, float oldRot, float newRot, float oldScale, float newScale, string member = "Move")
        {
            _target = target;
            _oldPos = oldPos;
            _newPos = newPos;
            _oldRot = oldRot;
            _newRot = newRot;
            _oldScale = oldScale;
            _newScale = newScale;
            _member = member;
            _oldSize = (target is Virtual3D.UI.UIControl uiOld) ? uiOld.Size : Vector2.Zero;
            _newSize = _oldSize;
        }

        public TransformCommand(Virtual3D.World.GameObject target, Vector2 oldPos, Vector2 newPos, float oldRot, float newRot, float oldScale, float newScale, Vector2 oldSize, Vector2 newSize, string member = "Transform")
        {
            _target = target;
            _oldPos = oldPos;
            _newPos = newPos;
            _oldRot = oldRot;
            _newRot = newRot;
            _oldScale = oldScale;
            _newScale = newScale;
            _oldSize = oldSize;
            _newSize = newSize;
            _member = member;
        }

        public void Execute()
        {
            _target.WorldPosition = _newPos;
            if (_target is Virtual3D.World.GameLight l && l.Type == Virtual3D.World.LightType.Spot)
                l.Direction = _newRot - l.WorldRotation;
            else
                _target.Rotation = _newRot - (_target.Parent?.WorldRotation ?? 0);
            
            _target.Scale = _newScale;
            if (_target is Virtual3D.UI.UIControl ui) ui.Size = _newSize;
        }

        public void Undo()
        {
            _target.WorldPosition = _oldPos;
             if (_target is Virtual3D.World.GameLight l && l.Type == Virtual3D.World.LightType.Spot)
                l.Direction = _oldRot - l.WorldRotation;
            else
                _target.Rotation = _oldRot - (_target.Parent?.WorldRotation ?? 0);
            
            _target.Scale = _oldScale;
            if (_target is Virtual3D.UI.UIControl ui) ui.Size = _oldSize;
        }
    }
}
