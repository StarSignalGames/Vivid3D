using Virtual3D.World;
using System.Collections.Generic;
using System.Reflection;

namespace Virtual3D.Core
{
    /// <summary>Undoable keyframe time move (timeline drag).</summary>
    public class MoveKeyframesCommand : ICommand
    {
        public class Entry
        {
            public CineTrackBase Track { get; set; } = null!;
            public object Keyframe { get; set; } = null!;
            public float OldTime { get; set; }
            public float NewTime { get; set; }
        }

        private readonly List<Entry> _entries;

        public string Description =>
            _entries.Count == 1 ? "Move Keyframe" : $"Move {_entries.Count} Keyframes";

        public MoveKeyframesCommand(List<Entry> entries)
        {
            _entries = new List<Entry>(entries);
        }

        public void Execute()
        {
            foreach (var e in _entries)
                SetTime(e.Keyframe, e.NewTime);
            ReSort();
        }

        public void Undo()
        {
            foreach (var e in _entries)
                SetTime(e.Keyframe, e.OldTime);
            ReSort();
        }

        private void ReSort()
        {
            var tracks = new HashSet<CineTrackBase>();
            foreach (var e in _entries)
                tracks.Add(e.Track);
            foreach (var t in tracks)
                t.SortKeyframes();
        }

        private static void SetTime(object keyframe, float time)
        {
            var prop = keyframe.GetType().GetProperty("Time", BindingFlags.Public | BindingFlags.Instance);
            prop?.SetValue(keyframe, time);
        }
    }
}
