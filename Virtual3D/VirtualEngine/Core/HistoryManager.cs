using System;
using System.Collections.Generic;

namespace Virtual3D.Core
{
    public static class HistoryManager
    {
        private static readonly Stack<ICommand> _undoStack = new Stack<ICommand>();
        private static readonly Stack<ICommand> _redoStack = new Stack<ICommand>();

        public static event Action? OnHistoryChanged;

        public static void Push(ICommand command)
        {
            if (command == null) return;
            
            command.Execute();
            _undoStack.Push(command);
            _redoStack.Clear();
            
            Console.WriteLine($"[History] Pushed: {command.Description} (Undo: {_undoStack.Count}, Redo: {_redoStack.Count})");
            OnHistoryChanged?.Invoke();
        }

        /// <summary>
        /// Records a command whose <see cref="ICommand.Execute"/> already ran
        /// (live gizmo drags). Undo/redo still call Undo/Execute.
        /// </summary>
        public static void PushExecuted(ICommand command)
        {
            if (command == null) return;

            _undoStack.Push(command);
            _redoStack.Clear();

            Console.WriteLine($"[History] Recorded: {command.Description} (Undo: {_undoStack.Count}, Redo: {_redoStack.Count})");
            OnHistoryChanged?.Invoke();
        }

        public static void Undo()
        {
            if (_undoStack.Count > 0)
            {
                var cmd = _undoStack.Pop();
                Console.WriteLine($"[History] Undo: {cmd.Description}");
                cmd.Undo();
                _redoStack.Push(cmd);
                OnHistoryChanged?.Invoke();
            }
        }

        public static void Redo()
        {
            if (_redoStack.Count > 0)
            {
                var cmd = _redoStack.Pop();
                Console.WriteLine($"[History] Redo: {cmd.Description}");
                cmd.Execute();
                _undoStack.Push(cmd);
                OnHistoryChanged?.Invoke();
            }
        }

        public static void Clear()
        {
            _undoStack.Clear();
            _redoStack.Clear();
            _savedUndoCount = 0;
            OnHistoryChanged?.Invoke();
        }

        public static int UndoCount => _undoStack.Count;
        public static int RedoCount => _redoStack.Count;

        public static IEnumerable<string> GetUndoDescriptions()
        {
            var list = new List<string>();
            foreach (var cmd in _undoStack)
            {
                list.Add(cmd.Description);
            }
            // Reverse so that oldest is first
            list.Reverse();
            return list;
        }

        public static IEnumerable<string> GetRedoDescriptions()
        {
            var list = new List<string>();
            foreach (var cmd in _redoStack)
            {
                list.Add(cmd.Description);
            }
            return list;
        }

        private static int _savedUndoCount = 0;
        public static void MarkSaved()
        {
            _savedUndoCount = _undoStack.Count;
            OnHistoryChanged?.Invoke();
        }
        public static bool IsModified => _undoStack.Count != _savedUndoCount;
    }
}
