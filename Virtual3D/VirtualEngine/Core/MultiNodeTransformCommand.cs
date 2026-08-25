using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.World;

namespace Virtual3D.Core
{
    /// <summary>
    /// Undo step that transforms several scene nodes in one history entry
    /// (multi-select gizmo drag).
    /// </summary>
    public sealed class MultiNodeTransformCommand : ICommand
    {
        private readonly List<NodeTransformCommand> _commands;
        private readonly string _member;

        public string Description =>
            _commands.Count <= 1
                ? (_commands.Count == 1 ? _commands[0].Description : _member)
                : $"{_member} {_commands.Count} nodes";

        public MultiNodeTransformCommand(List<NodeTransformCommand> commands, string member = "Transform")
        {
            _commands = commands ?? new List<NodeTransformCommand>();
            _member = member;
        }

        public void Execute()
        {
            foreach (var c in _commands)
                c.Execute();
        }

        public void Undo()
        {
            for (int i = _commands.Count - 1; i >= 0; i--)
                _commands[i].Undo();
        }
    }
}
