using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Text.Json.Serialization;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.UI;

namespace Virtual3D.World
{
    /// <summary>
    /// A nested cinematic clip on a <see cref="CineCinematicTrack"/>.
    /// Plays while the playhead is inside <c>[Time, Time + Duration)</c>.
    /// Duration is the hosted cinematic's Length value, not the sum of its tracks.
    /// </summary>
    public class CineCinematicKeyframe : CineKeyframe
    {
        private float _time;
        private float _duration = 1f;
        private string _cinematicPath = "";
        private EasingType _easing = EasingType.Step;

        public CineCinematicKeyframe()
        {
            Name = "Cinematic";
        }

        public CineCinematicKeyframe(float time, string cinematicPath, float duration)
        {
            Name = string.IsNullOrWhiteSpace(cinematicPath)
                ? "Cinematic"
                : Path.GetFileNameWithoutExtension(cinematicPath);
            Time = time;
            CinematicPath = cinematicPath ?? "";
            Duration = duration;
        }

        [ShowInEditor]
        [Category("Timeline")]
        [Description("Start time of this cinematic on the parent timeline.")]
        public override float Time
        {
            get => _time;
            set => _time = Math.Max(0f, value);
        }

        [Browsable(false)]
        public override EasingType Easing
        {
            get => _easing;
            set => _easing = value;
        }

        [ShowInEditor]
        [Category("Cinematic")]
        [Description("Path to the .cine file hosted by this clip.")]
        public string CinematicPath
        {
            get => _cinematicPath;
            set
            {
                string next = value ?? "";
                bool changed = !string.Equals(_cinematicPath, next, StringComparison.OrdinalIgnoreCase);
                _cinematicPath = next;
                if (!string.IsNullOrWhiteSpace(_cinematicPath))
                    Name = Path.GetFileNameWithoutExtension(_cinematicPath);
                if (changed && !string.IsNullOrWhiteSpace(_cinematicPath))
                    Duration = CineCinematicTrack.ProbeLengthSeconds(_cinematicPath);
            }
        }

        /// <summary>
        /// Clip length on the parent timeline. Always the hosted cine's Length field
        /// (even when that is shorter than the sum of its tracks).
        /// </summary>
        [ShowInEditor]
        [Category("Cinematic")]
        [Description("Clip length in seconds, taken from the cinematic Length value.")]
        public float Duration
        {
            get => _duration;
            set => _duration = Math.Max(0.01f, value);
        }

        [Browsable(false)]
        [JsonIgnore]
        public float EndTime => Time + Duration;

        public bool ContainsTime(float time)
            => time >= Time && time < EndTime;

        public float LocalTimeSeconds(float cineTime)
            => Math.Max(0f, cineTime - Time);
    }

    /// <summary>
    /// Hosts multiple cinematics in sequence. Clips cannot overlap; dropping a .cine onto
    /// an existing clip is rejected. After each nested cine finishes, the scene is restored
    /// so the next clip starts from a clean state.
    /// </summary>
    public class CineCinematicTrack : CineTrackBase, IJsonOnDeserialized
    {
        private static readonly HashSet<string> ApplyStack = new(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> ProbeStack = new(StringComparer.OrdinalIgnoreCase);

        private GameCine? _activeCine;
        private CineCinematicKeyframe? _activeClip;
        private string? _stackPath;
        private float _lastApplyTime = float.NaN;
        private CameraComponent? _cameraBeforeNested;

        public List<CineCinematicKeyframe> Keyframes { get; set; } = new();

        /// <summary>Clip currently being nested, if any.</summary>
        [JsonIgnore]
        public CineCinematicKeyframe? ActiveClip => _activeClip;

        /// <summary>Loaded nested cinematic for <see cref="ActiveClip"/>, if any.</summary>
        [JsonIgnore]
        public GameCine? ActiveNestedCine => _activeCine;

        public CineCinematicTrack()
        {
            Name = "Cinematic Track";
            TrackColor = new Vector4(1.0f, 0.7f, 0.2f, 1.0f);
        }

        /// <summary>Drop leaked recursion-guard entries (e.g. after an aborted Play).</summary>
        public static void ClearApplyStack() => ApplyStack.Clear();

        public static bool IsCineExtension(string? ext)
        {
            if (string.IsNullOrWhiteSpace(ext)) return false;
            ext = ext.StartsWith('.') ? ext.ToLowerInvariant() : ("." + ext.ToLowerInvariant());
            return ext == ".cine";
        }

        public static bool IsCinePath(string? path)
            => IsCineExtension(Path.GetExtension(path ?? ""));

        /// <summary>
        /// Length of a .cine file from its Duration (Length) field, not auto-calculated track extents.
        /// </summary>
        public static float ProbeLengthSeconds(string cinematicPath)
        {
            if (string.IsNullOrWhiteSpace(cinematicPath))
                return 1f;

            string key = ResourceManager.NormalizePath(cinematicPath);
            if (string.IsNullOrEmpty(key) || !ProbeStack.Add(key))
                return 1f;

            try
            {
                var cine = ResourceManager.LoadCinematic(key);
                if (cine == null)
                    return 1f;
                return Math.Max(0.01f, cine.Duration);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CineCinematicTrack] Failed to probe length for '{cinematicPath}': {ex.Message}");
                return 1f;
            }
            finally
            {
                ProbeStack.Remove(key);
            }
        }

        public void OnDeserialized()
        {
            foreach (var kf in Keyframes)
            {
                if (kf == null) continue;
                if (kf.Duration < 0.01f) kf.Duration = 1f;
                if (string.IsNullOrWhiteSpace(kf.Name) && !string.IsNullOrWhiteSpace(kf.CinematicPath))
                    kf.Name = Path.GetFileNameWithoutExtension(kf.CinematicPath);
                if (!string.IsNullOrWhiteSpace(kf.CinematicPath))
                    kf.Duration = ProbeLengthSeconds(kf.CinematicPath);
            }
            SortKeyframes();
        }

        public override int KeyframeCount => Keyframes.Count;

        public override float Duration
        {
            get
            {
                float max = 0f;
                foreach (var kf in Keyframes)
                {
                    if (kf == null) continue;
                    max = Math.Max(max, kf.EndTime);
                }
                return max;
            }
        }

        public override float GetLastKeyframeTime() => Duration;

        public override float GetKeyframeTime(int index)
            => index >= 0 && index < Keyframes.Count ? Keyframes[index].Time : 0f;

        public override int FindKeyframeIndexAt(float time, float tolerance)
        {
            for (int i = 0; i < Keyframes.Count; i++)
            {
                if (Math.Abs(Keyframes[i].Time - time) <= tolerance)
                    return i;
            }
            return -1;
        }

        public override void SetKeyframeTime(int index, float newTime)
        {
            if (index < 0 || index >= Keyframes.Count) return;
            Keyframes[index].Time = ClampKeyframeTime(Keyframes[index], newTime);
            SortKeyframes();
        }

        public override void RemoveKeyframe(int index)
        {
            if (index >= 0 && index < Keyframes.Count)
                Keyframes.RemoveAt(index);
        }

        public override void ClearKeyframes() => Keyframes.Clear();

        public override void SortKeyframes()
            => Keyframes.Sort((a, b) => a.Time.CompareTo(b.Time));

        public override void VisitKeyframes(Action<CineTrackBase, object, float> visitor)
        {
            foreach (var kf in Keyframes)
                visitor(this, kf, kf.Time);
        }

        /// <summary>
        /// Clamp a clip start so it does not overlap neighbors.
        /// Pass <paramref name="neighborAnchorTime"/> (drag start time) so neighbors stay stable mid-drag.
        /// </summary>
        public float ClampKeyframeTime(CineCinematicKeyframe moving, float proposedTime, float? neighborAnchorTime = null)
        {
            proposedTime = Math.Max(0f, proposedTime);
            float dur = Math.Max(0.01f, moving.Duration);
            float anchor = neighborAnchorTime ?? moving.Time;

            float prevEnd = 0f;
            float nextStart = float.MaxValue;

            foreach (var other in Keyframes)
            {
                if (other == null || ReferenceEquals(other, moving)) continue;

                if (other.Time < anchor - 1e-4f
                    || (Math.Abs(other.Time - anchor) <= 1e-4f
                        && other.GetHashCode() < moving.GetHashCode()))
                {
                    prevEnd = Math.Max(prevEnd, other.EndTime);
                }
                else
                {
                    nextStart = Math.Min(nextStart, other.Time);
                }
            }

            float maxT = nextStart - dur;
            if (maxT < prevEnd)
                return prevEnd;
            return Math.Clamp(proposedTime, prevEnd, maxT);
        }

        public bool OverlapsAny(float time, float duration, CineCinematicKeyframe? except = null)
        {
            float end = time + Math.Max(0.01f, duration);
            foreach (var kf in Keyframes)
            {
                if (kf == null || ReferenceEquals(kf, except)) continue;
                if (time < kf.EndTime && end > kf.Time)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Add a nested cine at <paramref name="time"/> if the slot is free.
        /// Returns null when the drop would overlap an existing clip (rejected).
        /// </summary>
        public CineCinematicKeyframe? TryAddClip(float time, string cinematicPath)
        {
            if (string.IsNullOrWhiteSpace(cinematicPath) || !IsCinePath(cinematicPath))
                return null;

            string path = ResourceManager.NormalizePath(cinematicPath);
            float dur = ProbeLengthSeconds(path);
            time = Math.Max(0f, time);
            if (OverlapsAny(time, dur))
                return null;

            var kf = new CineCinematicKeyframe(time, path, dur);
            Keyframes.Add(kf);
            SortKeyframes();
            return kf;
        }

        public CineCinematicKeyframe? FindClipAt(float time)
        {
            foreach (var kf in Keyframes)
            {
                if (kf != null && kf.ContainsTime(time))
                    return kf;
            }
            return null;
        }

        /// <summary>
        /// Nested cine under the playhead at <paramref name="parentTime"/>, if any.
        /// Loads from disk when the clip is not already active (Edit Mode scrub skips
        /// <see cref="Apply"/>, so Preview Camera still needs the nested tracks).
        /// </summary>
        public bool TryGetNestedAt(float parentTime, out GameCine? nested, out float localTime)
        {
            nested = null;
            localTime = 0f;
            var clip = FindClipAt(parentTime);
            if (clip == null)
                return false;

            localTime = clip.LocalTimeSeconds(parentTime);
            if (_activeCine != null && ReferenceEquals(_activeClip, clip))
            {
                nested = _activeCine;
                return true;
            }

            if (string.IsNullOrWhiteSpace(clip.CinematicPath))
                return false;

            string path = ResourceManager.NormalizePath(clip.CinematicPath);
            if (string.IsNullOrEmpty(path))
                return false;

            try
            {
                nested = ResourceManager.LoadCinematic(path);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CineCinematicTrack] Preview load '{path}' failed: {ex.Message}");
                nested = null;
            }

            return nested != null;
        }

        public override void Apply(float time, object? context = null)
        {
            ApplyClipAt(time, context, scrubPreview: false);
        }

        /// <summary>
        /// Parent Edit Mode scrub: start/stop nested clips and fully evaluate every nested
        /// track (poses, audio scrub, particle scrub, nested-nested clips).
        /// </summary>
        public void ApplyForScrub(float time, object? context = null)
        {
            ApplyClipAt(time, context, scrubPreview: true);
        }

        private void ApplyClipAt(float time, object? context, bool scrubPreview)
        {
            if (!IsEnabled || IsMuted)
            {
                StopNested(context);
                _lastApplyTime = time;
                return;
            }

            var clip = FindClipAt(time);

            // Playhead jumped backwards (loop / seek) while still on the same clip — restart it.
            if (clip != null && ReferenceEquals(_activeClip, clip)
                && !float.IsNaN(_lastApplyTime) && time + 1e-4f < _lastApplyTime)
            {
                StopNested(context);
            }

            if (!ReferenceEquals(_activeClip, clip))
            {
                StopNested(context);
                if (clip != null)
                    StartNested(clip, context);
            }

            if (_activeCine != null && _activeClip != null)
            {
                float local = Math.Min(
                    _activeClip.LocalTimeSeconds(time),
                    Math.Max(0.01f, _activeClip.Duration));
                if (scrubPreview)
                    _activeCine.ApplyForEditorScrub(local, context);
                else
                    _activeCine.ApplyNested(local, context);
            }

            _lastApplyTime = time;
        }

        /// <summary>
        /// Re-evaluate the active nested cine at <paramref name="parentTime"/> without
        /// start/stop transitions. Used after sibling nests stop so shared camera nodes
        /// are rewritten by the remaining (usually later-starting) clip.
        /// </summary>
        public void ReapplyActiveNested(float parentTime, object? context)
        {
            if (!IsEnabled || IsMuted || _activeCine == null || _activeClip == null)
                return;

            float local = Math.Min(
                _activeClip.LocalTimeSeconds(parentTime),
                Math.Max(0.01f, _activeClip.Duration));
            _activeCine.ApplyNested(local, context);
        }

        public override void OnPlaybackStart(object? context)
        {
            StopNested(context);
            _lastApplyTime = float.NaN;
        }

        public override void OnPlaybackStop(object? context)
        {
            StopNested(context);
            _lastApplyTime = float.NaN;
        }

        public override void Stop()
        {
            StopNested(PlaybackContextFromActive());
        }

        public override void Pause()
        {
            if (_activeCine == null) return;
            foreach (var track in _activeCine.Tracks)
                track.Pause();
        }

        public override void Resume()
        {
            if (_activeCine == null) return;
            foreach (var track in _activeCine.Tracks)
                track.Resume();
        }

        /// <summary>Reset one-shot tracks on the active nested cine (parent Seek / loop).</summary>
        public void ResetNestedOneShots()
        {
            _activeCine?.ResetOneShotTracks();
        }

        private void StartNested(CineCinematicKeyframe clip, object? context)
        {
            if (clip == null || string.IsNullOrWhiteSpace(clip.CinematicPath))
                return;

            string path = ResourceManager.NormalizePath(clip.CinematicPath);
            if (string.IsNullOrEmpty(path) || !ApplyStack.Add(path))
                return;

            GameCine? cine = null;
            try
            {
                cine = ResourceManager.LoadCinematic(path);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CineCinematicTrack] Failed to load '{path}': {ex.Message}");
            }

            if (cine == null)
            {
                ApplyStack.Remove(path);
                return;
            }

            clip.Duration = Math.Max(0.01f, cine.Duration);

            if (context is CinePlaybackContext playback)
                _cameraBeforeNested = playback.ActiveCamera3DOverride;

            _activeCine = cine;
            _activeClip = clip;
            _stackPath = path;
            cine.BeginNestedPlayback(context);
        }

        private void StopNested(object? context)
        {
            if (_activeCine == null && _activeClip == null)
                return;

            var cine = _activeCine;
            var playback = context as CinePlaybackContext;
            var cameraToRestore = _cameraBeforeNested;

            _activeCine = null;
            _activeClip = null;
            _cameraBeforeNested = null;

            if (_stackPath != null)
            {
                ApplyStack.Remove(_stackPath);
                _stackPath = null;
            }

            cine?.EndNestedPlayback(context);

            if (playback == null)
                return;

            // Overlapping nested clips on sibling cinematic tracks (e.g. OpeningFull:
            // BirdFlyBy1 then NyBridge_Opening) — leave the override alone. Parent
            // ApplyAllTracks re-applies the latest-starting active nest afterward.
            if (playback.CinematicNestLevel > 0)
                return;

            if (cameraToRestore != null)
                playback.ApplyCinematicCameraOverride(cameraToRestore);
            else if (playback.SavedActiveCamera3D != null)
                playback.ApplyCinematicCameraOverride(playback.SavedActiveCamera3D);
        }

        private static object? PlaybackContextFromActive()
            => GameManager.ActiveCinematicContext ?? (object?)GameManager.ActiveCinematic;
    }
}
