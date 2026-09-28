using System.Reflection;
using Virtual3D.World;
using Virtual3D.Draw;

namespace Virtual3D.Core
{
    public class PropertyChangeCommand : ICommand
    {
        private readonly object _target;
        private readonly PropertyInfo _prop;
        private readonly object? _oldValue;
        private readonly object? _newValue;

        private readonly string? _description;

        public string Description => _description ?? $"Change {_prop.Name} on {_target.GetType().Name}";

        public PropertyChangeCommand(object target, PropertyInfo prop, object? oldValue, object? newValue, string? description = null)
        {
            _target = target;
            _prop = prop;
            _oldValue = oldValue;
            _newValue = newValue;
            _description = description;
        }

        private void InvalidateCacheAndSetDirty()
        {
            if (_target is NodeComponent comp && comp.Owner?.Graph != null)
            {
                comp.Owner.Graph.IsDirty = true;
                GameRenderer.InvalidateAllCaches();
            }
            else if (_target is GraphNode gnTarget && gnTarget.Graph != null)
            {
                gnTarget.Graph.IsDirty = true;
                GameRenderer.InvalidateAllCaches();
            }
            else if (_target is Material editedMat)
            {
                MaterialEditNotify.Notify(editedMat);
            }
        }

        public void Execute()
        {
            _prop.SetValue(_target, _newValue);
            if (_target is GameObject go) go.SaveConfig();
            InvalidateCacheAndSetDirty();
        }

        public void Undo()
        {
            _prop.SetValue(_target, _oldValue);
            if (_target is GameObject go) go.SaveConfig();
            InvalidateCacheAndSetDirty();
        }
    }
}
