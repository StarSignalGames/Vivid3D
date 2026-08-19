using Virtual3D.World;

namespace Virtual3D.Core
{
    public class ReparentCommand : ICommand
    {
        private readonly GameObject _obj;
        private readonly GameObject? _oldParent;
        private readonly GameObject? _newParent;
        private readonly GameMap? _map;
        private readonly Virtual3D.UI.GameUI? _ui;

        public string Description => $"Reparent {_obj.Name} to {(_newParent?.Name ?? "Root")}";

        public ReparentCommand(GameMap map, GameObject obj, GameObject? oldParent, GameObject? newParent)
        {
            _map = map;
            _obj = obj;
            _oldParent = oldParent;
            _newParent = newParent;
        }

        public ReparentCommand(Virtual3D.UI.GameUI ui, GameObject obj, GameObject? oldParent, GameObject? newParent)
        {
            _ui = ui;
            _obj = obj;
            _oldParent = oldParent;
            _newParent = newParent;
        }

        public void Execute()
        {
            ApplyReparent(_oldParent, _newParent);
        }

        public void Undo()
        {
            ApplyReparent(_newParent, _oldParent);
        }

        private void ApplyReparent(GameObject? from, GameObject? to)
        {
            if (from != null)
            {
                from.RemoveChild(_obj);
            }
            else if (_map != null)
            {
                if (_obj is ParticleEmitter emitter) _map.ParticleEmitters.Remove(emitter);
                else _map.Objects.Remove(_obj);
            }
            else if (_ui != null && _obj is Virtual3D.UI.UIControl ctrl)
            {
                _ui.DetachControl(ctrl);
            }

            if (to != null)
            {
                to.AddChild(_obj);
            }
            else if (_map != null)
            {
                if (_obj is ParticleEmitter emitter) _map.ParticleEmitters.Add(emitter);
                else _map.Objects.Add(_obj);
            }
            else if (_ui != null && _obj is Virtual3D.UI.UIControl ctrl)
            {
                _ui.AddControl(ctrl);
            }
        }
    }
}
