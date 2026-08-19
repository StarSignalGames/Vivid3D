using Virtual3D.World;
using System.Linq;

namespace Virtual3D.Core
{
    public class DeleteObjectCommand : ICommand
    {
        private readonly GameMap? _map;
        private readonly Virtual3D.UI.GameUI? _ui;
        private readonly GameObject _obj;
        private readonly GameObject? _parent;
        private readonly int _index;

        public string Description => $"Delete {_obj.Name}";

        public DeleteObjectCommand(GameMap map, GameObject obj)
        {
            _map = map;
            _obj = obj;
            _parent = obj.Parent;
            
            if (_parent != null)
            {
                _index = _parent.Children.IndexOf(obj);
            }
            else
            {
                if (obj is ParticleEmitter emitter) _index = map.ParticleEmitters.IndexOf(emitter);
                else _index = map.Objects.IndexOf(obj);
            }
        }

        public DeleteObjectCommand(Virtual3D.UI.GameUI ui, GameObject obj)
        {
            _ui = ui;
            _obj = obj;
            _parent = obj.Parent;

            if (_parent != null)
            {
                _index = _parent.Children.IndexOf(obj);
            }
            else
            {
                _index = ui.Roots.IndexOf(obj as Virtual3D.UI.UIControl);
            }
        }

        public void Execute()
        {
            if (_ui != null && _obj is Virtual3D.UI.UIControl ctrl)
            {
                _ui.DetachControl(ctrl);
                return;
            }

            if (_parent != null)
            {
                _parent.RemoveChild(_obj);
            }
            else if (_map != null)
            {
                if (_obj is ParticleEmitter emitter) _map.ParticleEmitters.Remove(emitter);
                else _map.Objects.Remove(_obj);
            }
        }

        public void Undo()
        {
            if (_parent != null)
            {
                _parent.AddChild(_obj);
                // Move to original index if possible
                _parent.Children.Remove(_obj);
                _parent.Children.Insert(System.Math.Clamp(_index, 0, _parent.Children.Count), _obj);
            }
            else if (_map != null)
            {
                if (_obj is ParticleEmitter emitter)
                {
                    if (!_map.ParticleEmitters.Contains(emitter))
                        _map.ParticleEmitters.Insert(System.Math.Clamp(_index, 0, _map.ParticleEmitters.Count), emitter);
                }
                else
                {
                    if (!_map.Objects.Contains(_obj))
                    {
                        int count = _map.Objects.Count;
                        _map.Objects.Insert(System.Math.Clamp(_index, 0, count), _obj);
                    }
                }
            }
            else if (_ui != null && _obj is Virtual3D.UI.UIControl ctrl)
            {
                if (!_ui.Roots.Contains(ctrl))
                    _ui.AddControl(ctrl);
            }
        }
    }
}
