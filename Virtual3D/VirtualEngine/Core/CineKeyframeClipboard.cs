using System;
using System.Collections.Generic;
using System.Text.Json;
using Virtual3D.World;

namespace Virtual3D.Core
{
    /// <summary>
    /// Editor clipboard for cinematic keyframes (Ctrl+C / Ctrl+V / Ctrl+D).
    /// </summary>
    public static class CineKeyframeClipboard
    {
        public sealed class Entry
        {
            public required CineTrackBase SourceTrack { get; init; }
            public required Type SourceTrackType { get; init; }
            public required string SourceTrackName { get; init; }
            public required object ClonedKeyframe { get; init; }
            public float RelativeTime { get; init; }
        }

        private static readonly List<Entry> _entries = new();

        public static bool HasEntries => _entries.Count > 0;

        public static IReadOnlyList<Entry> Entries => _entries;

        public static void Clear() => _entries.Clear();

        public static void Set(IEnumerable<(CineTrackBase track, object keyframe)> items)
        {
            _entries.Clear();
            float minTime = float.MaxValue;
            var raw = new List<(CineTrackBase track, object kf, float time)>();

            foreach (var (track, keyframe) in items)
            {
                float time = GetTime(keyframe);
                if (time < minTime) minTime = time;
                raw.Add((track, keyframe, time));
            }

            if (raw.Count == 0 || minTime == float.MaxValue)
                return;

            foreach (var (track, keyframe, time) in raw)
            {
                var clone = CloneKeyframe(keyframe);
                if (clone == null) continue;
                SetTime(clone, time);
                _entries.Add(new Entry
                {
                    SourceTrack = track,
                    SourceTrackType = track.GetType(),
                    SourceTrackName = track.Name,
                    ClonedKeyframe = clone,
                    RelativeTime = time - minTime
                });
            }
        }

        public static object? CloneKeyframe(object keyframe)
        {
            try
            {
                var type = keyframe.GetType();
                var options = new JsonSerializerOptions
                {
                    WriteIndented = false,
                    IncludeFields = false,
                    PropertyNameCaseInsensitive = true
                };
                string json = JsonSerializer.Serialize(keyframe, type, options);
                return JsonSerializer.Deserialize(json, type, options);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CineKeyframeClipboard] Clone failed: {ex.Message}");
                return null;
            }
        }

        public static float GetTime(object keyframe)
        {
            var prop = keyframe.GetType().GetProperty("Time");
            if (prop?.GetValue(keyframe) is float f) return f;
            return 0f;
        }

        public static void SetTime(object keyframe, float time)
        {
            var prop = keyframe.GetType().GetProperty("Time");
            prop?.SetValue(keyframe, Math.Max(0f, time));
        }
    }
}
