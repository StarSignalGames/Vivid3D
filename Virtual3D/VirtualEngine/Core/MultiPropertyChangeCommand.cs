using System.Collections.Generic;
using System.Reflection;
using Virtual3D.Draw;
using Virtual3D.World;

namespace Virtual3D.Core
{
    /// <summary>
    /// One undo step that changes the same logical property on multiple targets
    /// (multi-select Properties editing).
    /// </summary>
    public sealed class MultiPropertyChangeCommand : ICommand
    {
        public readonly struct Entry
        {
            public object Target { get; }
            public PropertyInfo Prop { get; }
            public object? OldValue { get; }
            public object? NewValue { get; }

            public Entry(object target, PropertyInfo prop, object? oldValue, object? newValue)
            {
                Target = target;
                Prop = prop;
                OldValue = oldValue;
                NewValue = newValue;
            }
        }

        private readonly List<Entry> _entries;
        private readonly string _description;

        public string Description => _description;

        public MultiPropertyChangeCommand(List<Entry> entries, string? propertyName = null)
        {
            _entries = entries ?? new List<Entry>();
            string name = propertyName ?? (_entries.Count > 0 ? _entries[0].Prop.Name : "Property");
            _description = $"Change {name} on {_entries.Count} objects";
        }

        private static void Invalidate(object target)
        {
            if (target is NodeComponent comp && comp.Owner?.Graph != null)
            {
                comp.Owner.Graph.IsDirty = true;
                GameRenderer.InvalidateAllCaches();
            }
            else if (target is GraphNode gn && gn.Graph != null)
            {
                gn.Graph.IsDirty = true;
                GameRenderer.InvalidateAllCaches();
            }
            else if (target is NodeInteraction nix && nix.Node?.Graph != null)
            {
                nix.Node.Graph.IsDirty = true;
            }
            else if (target is Material editedMat)
            {
                MaterialEditNotify.Notify(editedMat);
            }

            if (target is GameObject go)
                go.SaveConfig();
        }

        public void Execute()
        {
            foreach (var e in _entries)
            {
                e.Prop.SetValue(e.Target, e.NewValue);
                Invalidate(e.Target);
            }
        }

        public void Undo()
        {
            foreach (var e in _entries)
            {
                e.Prop.SetValue(e.Target, e.OldValue);
                Invalidate(e.Target);
            }
        }
    }
}
