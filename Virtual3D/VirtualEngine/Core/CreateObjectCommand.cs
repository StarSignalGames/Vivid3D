using Virtual3D.World;

namespace Virtual3D.Core
{
    public class CreateObjectCommand : ICommand
    {
        private readonly GameMap? _map;
        private readonly Virtual3D.UI.GameUI? _ui;
        private readonly GameObject _obj;
        private readonly GameObject? _uiParent;

        public string Description => $"Create {_obj.Name}";

        public CreateObjectCommand(GameMap map, GameObject obj)
        {
            _map = map;
            _obj = obj;
        }

        public CreateObjectCommand(Virtual3D.UI.GameUI ui, GameObject obj)
        {
            _ui = ui;
            _obj = obj;
            _uiParent = obj.Parent;
        }

        public void Execute()
        {
            if (_map != null)
            {
                if (_obj is ParticleEmitter emitter)
                {
                    if (!_map.ParticleEmitters.Contains(emitter)) _map.ParticleEmitters.Add(emitter);
                }
                else
                {
                    if (!_map.Objects.Contains(_obj)) _map.Objects.Add(_obj);
                }
            }
            else if (_ui != null && _obj is Virtual3D.UI.UIControl ctrl)
            {
                RestoreUiControl(ctrl);
            }
        }

        public void Undo()
        {
            if (_map != null)
            {
                if (_obj is ParticleEmitter emitter)
                {
                    _map.ParticleEmitters.Remove(emitter);
                }
                else
                {
                    _map.Objects.Remove(_obj);
                }
            }
            else if (_ui != null && _obj is Virtual3D.UI.UIControl ctrl)
            {
                _ui.DetachControl(ctrl);
            }
        }

        private void RestoreUiControl(Virtual3D.UI.UIControl ctrl)
        {
            if (_uiParent is Virtual3D.UI.UIControl parent)
            {
                if (ctrl.Parent != parent)
                    parent.AddChild(ctrl);
                return;
            }

            if (!_ui!.Roots.Contains(ctrl))
                _ui.AddControl(ctrl);
        }
    }
}
