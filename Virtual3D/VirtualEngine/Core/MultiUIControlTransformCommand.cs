using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.UI;

namespace Virtual3D.Core
{
    /// <summary>Undo/redo for moving/resizing several GUI designer controls in one history entry.</summary>
    public sealed class MultiUIControlTransformCommand : ICommand
    {
        private readonly List<UIControlTransformCommand> _commands;
        private readonly string _member;

        public string Description =>
            _commands.Count <= 1
                ? (_commands.Count == 1 ? _commands[0].Description : _member)
                : $"{_member} {_commands.Count} controls";

        public MultiUIControlTransformCommand(List<UIControlTransformCommand> commands, string member = "Move")
        {
            _commands = commands ?? new List<UIControlTransformCommand>();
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
