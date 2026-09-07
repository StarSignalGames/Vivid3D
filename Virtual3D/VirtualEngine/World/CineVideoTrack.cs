using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Text.Json.Serialization;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.UI;
using Virtual3D.Video;

namespace Virtual3D.World
{
    /// <summary>
    /// A video clip block on a <see cref="CineVideoTrack"/>.
    /// Plays while the playhead is inside <c>[Time, Time + Duration)</c>.
    /// </summary>
    public class CineVideoKeyframe : CineKeyframe
    {
        private float _time;
        private float _duration = 1f;
        private string _videoPath = "";
        private EasingType _easing = EasingType.Step;

        public CineVideoKeyframe()
        {
            Name = "Video Clip";
        }

        public CineVideoKeyframe(float time, string videoPath, float duration)
        {
            Name = string.IsNullOrWhiteSpace(videoPath)
                ? "Video Clip"
                : Path.GetFileNameWithoutExtension(videoPath);
            Time = time;
            VideoPath = videoPath ?? "";
            Duration = duration;
        }

        [ShowInEditor]
        [Category("Timeline")]
        [Description("Start time of this video clip on the cinematic timeline.")]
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
        [Category("Video")]
        [Description("Path to the video file (mp4, mov, webm, …).")]
        public string VideoPath
        {
            get => _videoPath;
            set => _videoPath = value ?? "";
        }

        [ShowInEditor]
        [Category("Video")]
        [Description("Clip length on the timeline in seconds (usually the file duration).")]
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
    /// Cinematic track that plays fullscreen video clips. Multiple non-overlapping
    /// clips per track; drop videos from the Content Browser onto the track.
    /// </summary>
    public class CineVideoTrack : CineTrackBase, IJsonOnDeserialized
    {
        private GameVideo? _player;
        private string? _activePath;
        private CineVideoKeyframe? _activeClip;
        private float _lastSeekLocal = -1f;
        private bool _hasFrame;

        private static readonly List<CineVideoTrack> _liveTracks = new();
        private static CineVideoTrack? _drawOwner;

        public List<CineVideoKeyframe> Keyframes { get; set; } = new();

        public CineVideoTrack()
        {
            Name = "Video Track";
            TrackColor = new Vector4(0.15f, 0.55f, 0.85f, 1.0f);
        }

        public static bool IsVideoExtension(string? ext)
        {
            if (string.IsNullOrWhiteSpace(ext)) return false;
            ext = ext.StartsWith('.') ? ext.ToLowerInvariant() : ("." + ext.ToLowerInvariant());
            return ext is ".mp4" or ".mov" or ".webm" or ".mkv" or ".avi" or ".m4v" or ".wmv";
        }

        public static bool IsVideoPath(string? path)
            => IsVideoExtension(Path.GetExtension(path ?? ""));

        public void OnDeserialized()
        {
            foreach (var kf in Keyframes)
            {
                if (kf == null) continue;
                if (kf.Duration < 0.01f) kf.Duration = 1f;
                if (string.IsNullOrWhiteSpace(kf.Name) && !string.IsNullOrWhiteSpace(kf.VideoPath))
                    kf.Name = Path.GetFileNameWithoutExtension(kf.VideoPath);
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
        /// Moving left stops at the previous clip's end; moving right stops before the next clip's start.
        /// Pass <paramref name="neighborAnchorTime"/> (drag start time) so neighbors stay stable mid-drag.
        /// </summary>
        public float ClampKeyframeTime(CineVideoKeyframe moving, float proposedTime, float? neighborAnchorTime = null)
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

        /// <summary>Find a non-overlapping start near <paramref name="preferredTime"/>.</summary>
        public float FindFreeStart(float preferredTime, float duration)
        {
            preferredTime = Math.Max(0f, preferredTime);
            duration = Math.Max(0.01f, duration);
            SortKeyframes();

            float t = preferredTime;
            foreach (var kf in Keyframes)
            {
                if (kf == null) continue;
                if (t + duration <= kf.Time + 0.001f)
                    return t;
                if (t < kf.EndTime)
                    t = kf.EndTime;
            }
            return t;
        }

        public CineVideoKeyframe AddClip(float time, string videoPath, float? durationOverride = null)
        {
            string resolved = ResolveMediaPath(videoPath);
            float dur = durationOverride ?? (float)GameVideo.ProbeDurationSeconds(resolved);
            if (dur < 0.01f) dur = 1f;

            float start = FindFreeStart(time, dur);
            var kf = new CineVideoKeyframe(start, videoPath, dur);
            Keyframes.Add(kf);
            SortKeyframes();
            return kf;
        }

        public CineVideoKeyframe? FindClipAt(float time)
        {
            foreach (var kf in Keyframes)
            {
                if (kf != null && kf.ContainsTime(time))
                    return kf;
            }
            return null;
        }

        public override void Apply(float time, object? context = null)
        {
            if (!IsEnabled || IsMuted)
            {
                StopPlayback(clearDraw: true);
                return;
            }

            RegisterLive();

            var clip = FindClipAt(time);
            if (clip == null || string.IsNullOrWhiteSpace(clip.VideoPath))
            {
                StopPlayback(clearDraw: true);
                return;
            }

            bool cinePlaying = false;
            if (context is GameCine gc)
                cinePlaying = gc.State == CinePlaybackState.Playing;
            else if (context is CinePlaybackContext pctx)
                cinePlaying = pctx.Cinematic?.State == CinePlaybackState.Playing;

            float local = clip.LocalTimeSeconds(time);
            EnsurePlayer(clip, local, cinePlaying);

            if (_player != null)
            {
                if (cinePlaying)
                    _player.Update();
                _hasFrame = _player.TexY != null;
                _drawOwner = this;
            }
        }

        public override void Stop()
        {
            StopPlayback(clearDraw: true);
            UnregisterLive();
        }

        public override void OnPlaybackStop(object? context)
        {
            StopPlayback(clearDraw: true);
        }

        public override void Pause()
        {
            _player?.Pause();
        }

        public override void Resume()
        {
            if (_activeClip == null || _player == null) return;
            float local = _lastSeekLocal >= 0f ? _lastSeekLocal : 0f;
            _player.Seek(local, resumePlayback: true);
        }

        private void EnsurePlayer(CineVideoKeyframe clip, float localTime, bool playing)
        {
            string path = ResolveMediaPath(clip.VideoPath);
            bool pathChanged = !string.Equals(_activePath, path, StringComparison.OrdinalIgnoreCase)
                || !ReferenceEquals(_activeClip, clip);

            if (pathChanged)
            {
                DisposePlayer();
                _activeClip = clip;
                _activePath = path;
                _lastSeekLocal = -1f;

                // Absolute when on disk; otherwise project-relative key so Open() can use VFS memory.
                string openPath = File.Exists(path) ? path : clip.VideoPath;
                _player = new GameVideo(openPath) { IsLooping = false };
                if (!_player.Open())
                {
                    Console.WriteLine($"[CineVideoTrack] Failed to open video: {openPath}");
                    DisposePlayer();
                    return;
                }
            }

            if (_player == null) return;

            if (pathChanged)
            {
                _player.Seek(localTime, resumePlayback: playing);
                _lastSeekLocal = localTime;
                return;
            }

            if (playing)
            {
                double present = _player.PresentationTime;
                if (!_player.IsPlaying && !_player.HasEnded)
                {
                    _player.Seek(localTime, resumePlayback: true);
                    _lastSeekLocal = localTime;
                }
                else if (Math.Abs(localTime - (float)present) > 0.4f)
                {
                    // Large jump (range edit / seek) — resync.
                    _player.Seek(localTime, resumePlayback: true);
                    _lastSeekLocal = localTime;
                }
                else
                {
                    _lastSeekLocal = (float)present;
                }
            }
            else
            {
                if (_player.IsPlaying)
                    _player.Pause();
                if (Math.Abs(localTime - _lastSeekLocal) > 0.05f)
                {
                    _player.Seek(localTime, resumePlayback: false);
                    _lastSeekLocal = localTime;
                }
            }
        }

        private void StopPlayback(bool clearDraw)
        {
            DisposePlayer();
            _activeClip = null;
            _activePath = null;
            _lastSeekLocal = -1f;
            _hasFrame = false;
            if (clearDraw && ReferenceEquals(_drawOwner, this))
                _drawOwner = null;
        }

        private void DisposePlayer()
        {
            try { _player?.Dispose(); }
            catch (Exception ex) { Console.WriteLine($"[CineVideoTrack] Dispose player: {ex.Message}"); }
            _player = null;
        }

        private void RegisterLive()
        {
            if (!_liveTracks.Contains(this))
                _liveTracks.Add(this);
        }

        private void UnregisterLive()
        {
            _liveTracks.Remove(this);
            if (ReferenceEquals(_drawOwner, this))
                _drawOwner = null;
        }

        public static void StopAllActive()
        {
            foreach (var track in _liveTracks.ToArray())
                track.Stop();
            _liveTracks.Clear();
            _drawOwner = null;
            _overlayDrawRenderer = null;
            _overlayDrawSerial = -1;
        }

        /// <summary>
        /// Draw the active cinematic video into the given local rect (UI transform + scissor).
        /// Only one draw is allowed per <see cref="Draw2D.Begin"/> so docked SceneView / preview
        /// cannot stack a second ghost copy in the same frame.
        /// </summary>
        public static void RenderActiveOverlay(Draw2D renderer, Vector2 position, Vector2 size)
        {
            var owner = _drawOwner;
            if (owner?._player == null || !owner._hasFrame) return;
            if (owner._player.TexY == null) return;

            if (ReferenceEquals(_overlayDrawRenderer, renderer) && _overlayDrawSerial == renderer.BeginSerial)
                return;
            _overlayDrawRenderer = renderer;
            _overlayDrawSerial = renderer.BeginSerial;

            // Keep decoding while Playing so audio/video stay in sync even if Apply skipped a frame.
            if (GameManager.ActiveCinematic?.State == CinePlaybackState.Playing)
                owner._player.Update();

            owner._player.DrawVideo(position, size, Vector4.One);
        }

        public static bool HasActiveOverlay
            => _drawOwner?._player?.TexY != null && _drawOwner._hasFrame;

        private static Draw2D? _overlayDrawRenderer;
        private static int _overlayDrawSerial = -1;

        private static string ResolveMediaPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return path;
            try
            {
                if (File.Exists(path)) return path;
                return ResourceManager.GetPath(path);
            }
            catch
            {
                return path;
            }
        }
    }
}
