using System;
using System.Collections.Generic;
using System.IO;
using Virtual3D.Core;
using Virtual3D.World;

namespace Virtual3D.Video
{
    /// <summary>One audio clip placed on the cinematic timeline for export mixing.</summary>
    public sealed class CineExportAudioSegment
    {
        public string FilePath { get; init; } = "";
        public double TimelineStart { get; init; }
        public double SourceStart { get; init; }
        public double Duration { get; init; }
        public float Volume { get; init; } = 1f;
        public bool Looping { get; init; }
    }

    /// <summary>
    /// Collects audible timeline audio from music, narration, and video tracks.
    /// </summary>
    public static class CineExportAudioPlanner
    {
        public static List<CineExportAudioSegment> Collect(GameCine cine, double exportStart, double exportEnd)
            => Collect(cine, exportStart, exportEnd, null);

        private static List<CineExportAudioSegment> Collect(
            GameCine cine,
            double exportStart,
            double exportEnd,
            HashSet<string>? visitedCines)
        {
            var segments = new List<CineExportAudioSegment>();
            if (exportEnd <= exportStart)
                return segments;

            foreach (var track in cine.Tracks)
            {
                if (!cine.IsTrackAudible(track))
                    continue;

                switch (track)
                {
                    case CineAudioTrack audio:
                        CollectMusic(audio, exportStart, exportEnd, segments);
                        break;
                    case CineNarrationTrack narration:
                        CollectNarration(narration, exportStart, exportEnd, segments);
                        break;
                    case CineVideoTrack video:
                        CollectVideoAudio(video, exportStart, exportEnd, segments);
                        break;
                    case CineCinematicTrack nested:
                        CollectNestedCinematic(nested, exportStart, exportEnd, segments, visitedCines);
                        break;
                }
            }

            return segments;
        }

        private static void CollectNestedCinematic(
            CineCinematicTrack track,
            double exportStart,
            double exportEnd,
            List<CineExportAudioSegment> segments,
            HashSet<string>? visitedCines)
        {
            visitedCines ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var clip in track.Keyframes)
            {
                if (clip == null || string.IsNullOrWhiteSpace(clip.CinematicPath))
                    continue;

                string key = ResourceManager.NormalizePath(clip.CinematicPath);
                if (string.IsNullOrEmpty(key) || !visitedCines.Add(key))
                    continue;

                try
                {
                    var nested = ResourceManager.LoadCinematic(key);
                    if (nested == null)
                        continue;

                    double clipStart = clip.Time;
                    double clipDur = Math.Max(0.01, clip.Duration);
                    double nestedStart = Math.Max(0, exportStart - clipStart);
                    double nestedEnd = Math.Min(clipDur, exportEnd - clipStart);
                    if (nestedEnd <= nestedStart)
                        continue;

                    var inner = Collect(nested, nestedStart, nestedEnd, visitedCines);
                    foreach (var seg in inner)
                    {
                        segments.Add(new CineExportAudioSegment
                        {
                            FilePath = seg.FilePath,
                            TimelineStart = clipStart + seg.TimelineStart,
                            SourceStart = seg.SourceStart,
                            Duration = seg.Duration,
                            Volume = seg.Volume,
                            Looping = seg.Looping
                        });
                    }
                }
                finally
                {
                    visitedCines.Remove(key);
                }
            }
        }

        private static void CollectMusic(CineAudioTrack track, double exportStart, double exportEnd, List<CineExportAudioSegment> segments)
        {
            if (string.IsNullOrWhiteSpace(track.AudioPath))
                return;

            string path = ResolvePath(track.AudioPath);
            if (!File.Exists(path))
                return;

            double fileDur = Math.Max(0.01, track.AudioDuration);
            bool playing = false;
            float vol = 1f;
            double playStart = 0;

            foreach (var kf in track.TriggerTrack.Keyframes)
            {
                if (kf is not CineAudioTriggerKeyframe trig)
                    continue;

                double t = trig.Time;
                if (string.Equals(trig.Value, "Play", StringComparison.OrdinalIgnoreCase))
                {
                    playing = true;
                    playStart = t;
                    vol = trig.Volume;
                }
                else if (string.Equals(trig.Value, "Stop", StringComparison.OrdinalIgnoreCase))
                {
                    if (playing)
                        TryAdd(segments, path, playStart, 0, t - playStart, vol, exportStart, exportEnd);
                    playing = false;
                }
            }

            if (playing)
                TryAdd(segments, path, playStart, 0, Math.Max(0.01, exportEnd - playStart), vol, exportStart, exportEnd);
        }

        private static void CollectNarration(CineNarrationTrack track, double exportStart, double exportEnd, List<CineExportAudioSegment> segments)
        {
            foreach (var kf in track.Keyframes)
            {
                if (string.IsNullOrWhiteSpace(kf.Value))
                    continue;

                var conv = track.GetOrLoadConversation(kf.Value);
                if (conv?.RootNode == null)
                    continue;

                double timeline = kf.Time;
                var node = conv.RootNode;
                while (node != null)
                {
                    if (!string.IsNullOrWhiteSpace(node.AudioPath))
                    {
                        string path = ResolvePath(node.AudioPath);
                        if (File.Exists(path))
                        {
                            double dur = Math.Max(0.01, node.AudioDuration > 0.01f ? node.AudioDuration : node.Duration);
                            TryAdd(segments, path, timeline, 0, dur, 1f, exportStart, exportEnd);
                        }
                    }

                    timeline += node.Duration;
                    node = node.Choices != null && node.Choices.Count > 0 ? node.Choices[0] : null;
                }
            }
        }

        private static void CollectVideoAudio(CineVideoTrack track, double exportStart, double exportEnd, List<CineExportAudioSegment> segments)
        {
            foreach (var clip in track.Keyframes)
            {
                if (clip == null || string.IsNullOrWhiteSpace(clip.VideoPath))
                    continue;

                string path = ResolvePath(clip.VideoPath);
                if (!File.Exists(path))
                    continue;

                TryAdd(segments, path, clip.Time, 0, clip.Duration, 1f, exportStart, exportEnd);
            }
        }

        private static void TryAdd(
            List<CineExportAudioSegment> segments,
            string path,
            double timelineStart,
            double sourceStart,
            double duration,
            float volume,
            double exportStart,
            double exportEnd)
        {
            double segEnd = timelineStart + duration;
            if (segEnd <= exportStart || timelineStart >= exportEnd)
                return;

            double clipStart = Math.Max(timelineStart, exportStart);
            double clipEnd = Math.Min(segEnd, exportEnd);
            double src = sourceStart + (clipStart - timelineStart);
            segments.Add(new CineExportAudioSegment
            {
                FilePath = path,
                TimelineStart = clipStart,
                SourceStart = src,
                Duration = clipEnd - clipStart,
                Volume = volume
            });
        }

        private static string ResolvePath(string relativeOrAbsolute)
        {
            if (Path.IsPathRooted(relativeOrAbsolute) && File.Exists(relativeOrAbsolute))
                return relativeOrAbsolute;

            try
            {
                string resolved = ResourceManager.GetPath(relativeOrAbsolute);
                if (!string.IsNullOrWhiteSpace(resolved))
                    return resolved;
            }
            catch { }

            return relativeOrAbsolute;
        }
    }
}
