using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Virtual3D.Audio;
using Virtual3D.Core;
using Virtual3D.UI;
using OpenTK.Mathematics;

namespace Virtual3D.World
{
    /// <summary>
    /// Play/Stop trigger keyframe for <see cref="CineAudioTrack"/> with a per-clip volume.
    /// </summary>
    public class CineAudioTriggerKeyframe : CineKeyframe<string>
    {
        private float _volume = 1f;

        public CineAudioTriggerKeyframe()
        {
            Value = "Play";
        }

        public CineAudioTriggerKeyframe(float time, string trigger, float volume = 1f, EasingType easing = EasingType.Step)
            : base(time, trigger ?? "Play", easing)
        {
            Volume = volume;
        }

        /// <summary>Owning music track — used to edit track-level options from this keyframe's Properties.</summary>
        [JsonIgnore]
        [Browsable(false)]
        public CineAudioTrack? OwnerTrack { get; set; }

        [ShowInEditor]
        [Category("Music")]
        [Range(0f, 2f)]
        [Description("Volume for this music clip (0 = silent, 1 = full, 2 = 200%).")]
        public float Volume
        {
            get => _volume;
            set => _volume = Math.Clamp(value, 0f, 2f);
        }

        [ShowInEditor]
        [Category("Music")]
        [JsonIgnore] // Track owns serialized StopAtEndOfCine; this only mirrors it in the Properties UI.
        [Description("When enabled, stop this track's music when the cinematic ends. When disabled, music keeps playing until the next cinematic starts or another music track plays.")]
        public bool StopAtEndOfCine
        {
            get => OwnerTrack?.StopAtEndOfCine ?? true;
            set
            {
                if (OwnerTrack != null)
                    OwnerTrack.StopAtEndOfCine = value;
            }
        }

        [ShowInEditor]
        [Category("Music")]
        [JsonIgnore]
        [DisplayName("Effected By Time Tracks")]
        [Description("When enabled, this music's pitch follows time-track speed changes. Default off.")]
        public bool AffectedByTimeTracks
        {
            get => OwnerTrack?.AffectedByTimeTracks ?? false;
            set
            {
                if (OwnerTrack != null)
                    OwnerTrack.AffectedByTimeTracks = value;
            }
        }
    }

    /// <summary>Trigger sub-track that creates <see cref="CineAudioTriggerKeyframe"/> instances.</summary>
    [JsonConverter(typeof(CineAudioTriggerTrackJsonConverter))]
    public class CineAudioTriggerTrack : CineEventTrack
    {
        [JsonIgnore]
        [Browsable(false)]
        public CineAudioTrack? OwnerAudioTrack { get; set; }

        public CineAudioTriggerTrack()
        {
            Name = "Triggers";
        }

        public override CineKeyframe<string> CreateKeyframe(float time, string value, EasingType easing = EasingType.Linear)
        {
            var kf = new CineAudioTriggerKeyframe(time, value, 1f, EasingType.Step)
            {
                OwnerTrack = OwnerAudioTrack
            };
            return kf;
        }
    }

    /// <summary>
    /// Serializes audio trigger keyframes with <c>Volume</c>. Default STJ uses the declared
    /// <see cref="CineKeyframe{T}"/> list type and drops derived-only properties on save/load.
    /// </summary>
    public sealed class CineAudioTriggerTrackJsonConverter : JsonConverter<CineAudioTriggerTrack>
    {
        public override CineAudioTriggerTrack Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            var track = new CineAudioTriggerTrack();

            if (root.TryGetProperty("Name", out var nameEl))
                track.Name = nameEl.GetString() ?? track.Name;
            if (root.TryGetProperty("IsEnabled", out var en))
                track.IsEnabled = en.GetBoolean();
            if (root.TryGetProperty("IsMuted", out var muted))
                track.IsMuted = muted.GetBoolean();
            if (root.TryGetProperty("IsSoloed", out var soloed))
                track.IsSoloed = soloed.GetBoolean();
            if (root.TryGetProperty("IsLocked", out var locked))
                track.IsLocked = locked.GetBoolean();

            if (root.TryGetProperty("Keyframes", out var kfs) && kfs.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in kfs.EnumerateArray())
                {
                    float time = el.TryGetProperty("Time", out var tEl) ? tEl.GetSingle() : 0f;
                    string value = el.TryGetProperty("Value", out var vEl) ? (vEl.GetString() ?? "Play") : "Play";
                    float volume = el.TryGetProperty("Volume", out var volEl) ? volEl.GetSingle() : 1f;
                    EasingType easing = EasingType.Step;
                    if (el.TryGetProperty("Easing", out var eEl))
                    {
                        if (eEl.ValueKind == JsonValueKind.Number)
                            easing = (EasingType)eEl.GetInt32();
                        else if (eEl.ValueKind == JsonValueKind.String
                                 && Enum.TryParse(eEl.GetString(), ignoreCase: true, out EasingType parsed))
                            easing = parsed;
                    }

                    var kf = new CineAudioTriggerKeyframe(time, value, volume, easing);
                    if (el.TryGetProperty("Name", out var nEl) && nEl.GetString() is string n && n.Length > 0)
                        kf.Name = n;
                    if (el.TryGetProperty("Category", out var cEl) && cEl.GetString() is string cat)
                        kf.Category = cat;
                    if (el.TryGetProperty("IsActive", out var aEl))
                        kf.IsActive = aEl.GetBoolean();
                    track.Keyframes.Add(kf);
                }
            }

            return track;
        }

        public override void Write(Utf8JsonWriter writer, CineAudioTriggerTrack value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WriteString("Name", value.Name);
            writer.WriteBoolean("IsEnabled", value.IsEnabled);
            writer.WriteBoolean("IsMuted", value.IsMuted);
            writer.WriteBoolean("IsSoloed", value.IsSoloed);
            writer.WriteBoolean("IsLocked", value.IsLocked);
            writer.WriteNumber("KeyframeCount", value.KeyframeCount);
            writer.WriteNumber("Duration", value.Duration);

            writer.WritePropertyName("Keyframes");
            writer.WriteStartArray();
            foreach (var kf in value.Keyframes)
            {
                writer.WriteStartObject();
                writer.WriteNumber("Time", kf.Time);
                writer.WriteNumber("Easing", (int)kf.Easing);
                writer.WriteString("Value", kf.Value ?? "");
                writer.WriteNumber("Volume", kf is CineAudioTriggerKeyframe audioKf ? audioKf.Volume : 1f);
                writer.WriteString("Name", kf.Name ?? "Keyframe");
                writer.WriteString("Category", kf.Category ?? "Cinematic");
                writer.WriteBoolean("IsActive", kf.IsActive);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
    }

    /// <summary>
    /// A high-level cinematic music track (2D music / bed).
    /// Manages volume interpolation and Play/Stop triggers.
    /// Only one cine music clip plays at a time — starting a new track stops the previous one.
    /// </summary>
    public class CineAudioTrack : CineTrackBase, IJsonOnDeserialized
    {
        /// <summary>Relative path to the audio file.</summary>
        [ShowInEditor]
        [Category("Music")]
        public string AudioPath { get; set; } = "";

        /// <summary>Whether the audio should loop when played.</summary>
        [ShowInEditor]
        [Category("Music")]
        public bool IsLooping { get; set; } = false;

        /// <summary>Base volume multiplier for this track (1 = full, up to 2 = 200%).</summary>
        [ShowInEditor]
        [Category("Music")]
        [Range(0f, 2f)]
        public float MasterVolumeMultiplier
        {
            get => _masterVolumeMultiplier;
            set => _masterVolumeMultiplier = Math.Clamp(value, 0f, 2f);
        }

        private float _masterVolumeMultiplier = 1.0f;

        /// <summary>
        /// When enabled, stop this track's music when the cinematic ends.
        /// When false, music keeps playing after the cine finishes (until another music track plays or play mode ends).
        /// </summary>
        [ShowInEditor]
        [Category("Music")]
        [Description("When enabled, stop this music when the cinematic ends. When disabled, music keeps playing until the next cinematic starts or another music track plays.")]
        public bool StopAtEndOfCine { get; set; } = true;

        /// <summary>
        /// When true, this track's music pitch follows cinematic time tracks.
        /// Default false so cine music stays realtime unless explicitly opted in.
        /// </summary>
        [ShowInEditor]
        [Category("Music")]
        [DisplayName("Effected By Time Tracks")]
        [Description("When enabled, this music's pitch follows time-track speed changes. Default off.")]
        public bool AffectedByTimeTracks
        {
            get => _affectedByTimeTracks;
            set
            {
                _affectedByTimeTracks = value;
                if (_audioInstance != null)
                    _audioInstance.AffectedByTimeTracks = value;
            }
        }

        private bool _affectedByTimeTracks = false;

        /// <summary>Stored duration of the audio file in seconds (metadata).</summary>
        public float AudioDuration { get; set; } = 5.0f;

        // Internal sub-tracks
        public CineFloatTrack VolumeTrack { get; set; } = new CineFloatTrack { Name = "Volume" };
        public CineAudioTriggerTrack TriggerTrack { get; set; } = new CineAudioTriggerTrack();

        [JsonIgnore]
        private GameMusic? _audioInstance;

        [JsonIgnore]
        private string? _currentPlayingPath;

        /// <summary>All GameMusic instances started by cinematic music tracks (including after-cine persist).</summary>
        private static readonly System.Collections.Generic.List<GameMusic> _activeCineMusic = new();

        /// <summary>Tracks that currently own or have handed off cine music (cleared on <see cref="StopAllActive"/>).</summary>
        private static readonly System.Collections.Generic.HashSet<CineAudioTrack> _liveAudioTracks = new();

        public CineAudioTrack()
        {
            Name = "Music Track";
            TrackColor = new Vector4(0.8f, 0.4f, 0.8f, 1.0f);
            BindTriggerOwners();
        }

        /// <summary>
        /// Stop every cinematic music clip still playing (active tracks and post-cine persist).
        /// Call when leaving play mode (Stop button / Escape).
        /// </summary>
        public static void StopAllActive()
        {
            for (int i = 0; i < _activeCineMusic.Count; i++)
            {
                // Hard stop — editor Stop / leave play mode must silence immediately
                // (soft Stop can leave a streaming thread feeding buffers briefly).
                try { _activeCineMusic[i]?.StopImmediate(); }
                catch (Exception ex) { Console.WriteLine($"[CineAudioTrack] StopAllActive failed: {ex.Message}"); }
            }
            _activeCineMusic.Clear();

            foreach (var track in _liveAudioTracks)
            {
                track._audioInstance = null;
                track._currentPlayingPath = null;
            }
            _liveAudioTracks.Clear();
        }

        /// <summary>
        /// End music left running after a previous cinematic finished with
        /// <see cref="StopAtEndOfCine"/> disabled. Call when a cinematic begins from stopped.
        /// </summary>
        public static void StopPersistedMusic()
        {
            for (int i = _activeCineMusic.Count - 1; i >= 0; i--)
            {
                var music = _activeCineMusic[i];
                bool heldByPlayingTrack = false;
                foreach (var track in _liveAudioTracks)
                {
                    if (track._audioInstance != null && ReferenceEquals(track._audioInstance, music))
                    {
                        heldByPlayingTrack = true;
                        break;
                    }
                }

                if (heldByPlayingTrack)
                    continue;

                try { music?.Stop(); }
                catch (Exception ex) { Console.WriteLine($"[CineAudioTrack] StopPersistedMusic failed: {ex.Message}"); }
                _activeCineMusic.RemoveAt(i);
            }

            foreach (var track in _liveAudioTracks.ToArray())
            {
                if (track._audioInstance == null)
                    _liveAudioTracks.Remove(track);
            }
        }

        /// <summary>
        /// Stop every other cine music source so only <paramref name="keep"/> can play.
        /// Covers other tracks in the same cine and music left running from a previous cine.
        /// </summary>
        private static void StopOtherActiveMusic(CineAudioTrack keep)
        {
            foreach (var track in _liveAudioTracks.ToArray())
            {
                if (ReferenceEquals(track, keep))
                    continue;
                track.Stop();
            }

            // Orphaned GameMusic from StopAtEndOfCine=false (track handle already cleared).
            for (int i = _activeCineMusic.Count - 1; i >= 0; i--)
            {
                var music = _activeCineMusic[i];
                if (music == null)
                {
                    _activeCineMusic.RemoveAt(i);
                    continue;
                }
                if (keep._audioInstance != null && ReferenceEquals(music, keep._audioInstance))
                    continue;

                try { music.StopImmediate(); }
                catch (Exception ex) { Console.WriteLine($"[CineAudioTrack] StopOtherActiveMusic failed: {ex.Message}"); }
                _activeCineMusic.RemoveAt(i);
            }

            // Drop live entries that only marked a handed-off persist from another track.
            foreach (var track in _liveAudioTracks.ToArray())
            {
                if (!ReferenceEquals(track, keep) && track._audioInstance == null)
                    _liveAudioTracks.Remove(track);
            }
        }

        /// <summary>Apply OpenAL pitch via the universal TimedAudio registry (opt-in per source).</summary>
        public static void ApplyGlobalPitch(float pitch)
        {
            TimedAudio.ApplyTimeScale(pitch);
        }

        private static void RegisterActive(CineAudioTrack track, GameMusic music)
        {
            if (music == null) return;
            music.AffectedByTimeTracks = track.AffectedByTimeTracks;
            _liveAudioTracks.Add(track);
            if (!_activeCineMusic.Contains(music))
                _activeCineMusic.Add(music);
        }

        private static void UnregisterMusic(GameMusic? music)
        {
            if (music != null)
                _activeCineMusic.Remove(music);
        }

        public void OnDeserialized()
        {
            if (string.Equals(Name, "Audio Track", StringComparison.Ordinal))
                Name = "Music Track";

            if (TriggerTrack == null)
                TriggerTrack = new CineAudioTriggerTrack();

            // Upgrade plain trigger keyframes to volume-capable ones.
            for (int i = 0; i < TriggerTrack.Keyframes.Count; i++)
            {
                var kf = TriggerTrack.Keyframes[i];
                if (kf is CineAudioTriggerKeyframe)
                    continue;
                TriggerTrack.Keyframes[i] = new CineAudioTriggerKeyframe(kf.Time, kf.Value, 1f, kf.Easing)
                {
                    Name = kf.Name,
                    Category = kf.Category,
                    IsActive = kf.IsActive
                };
            }

            TriggerTrack.OnDeserialized();
            VolumeTrack?.OnDeserialized();
            BindTriggerOwners();
        }

        private void BindTriggerOwners()
        {
            TriggerTrack.OwnerAudioTrack = this;
            foreach (var kf in TriggerTrack.Keyframes)
            {
                if (kf is CineAudioTriggerKeyframe audioKf)
                    audioKf.OwnerTrack = this;
            }
        }

        public override int KeyframeCount =>
            VolumeTrack.KeyframeCount +
            TriggerTrack.KeyframeCount;

        /// <summary>
        /// Playback-end contribution is the last Play/Stop/volume key — not the full audio file length.
        /// (Duration still includes clip tails so the timeline workspace can show the sound block.)
        /// </summary>
        public override float GetLastKeyframeTime()
            => Math.Max(VolumeTrack.GetLastKeyframeTime(), TriggerTrack.GetLastKeyframeTime());

        public override float Duration
        {
            get
            {
                float maxTime = Math.Max(VolumeTrack.Duration, TriggerTrack.Duration);

                if (string.IsNullOrEmpty(AudioPath) || TriggerTrack.Keyframes.Count == 0 || AudioDuration <= 0)
                    return maxTime;

                for (int i = 0; i < TriggerTrack.Keyframes.Count; i++)
                {
                    var kf = TriggerTrack.Keyframes[i];
                    if (kf.Value.Equals("Play", StringComparison.OrdinalIgnoreCase))
                    {
                        float playTime = kf.Time;
                        float playEnd = playTime + AudioDuration;

                        for (int j = i + 1; j < TriggerTrack.Keyframes.Count; j++)
                        {
                            var nextKf = TriggerTrack.Keyframes[j];
                            if (nextKf.Value.Equals("Stop", StringComparison.OrdinalIgnoreCase))
                            {
                                if (nextKf.Time < playEnd)
                                    playEnd = nextKf.Time;
                                break;
                            }
                        }

                        maxTime = Math.Max(maxTime, playEnd);
                    }
                }

                return maxTime;
            }
        }

        private System.Collections.Generic.List<float> GetUniqueTimes()
        {
            var times = new System.Collections.Generic.HashSet<float>();
            foreach (var kf in VolumeTrack.Keyframes) times.Add(kf.Time);
            foreach (var kf in TriggerTrack.Keyframes) times.Add(kf.Time);

            var sorted = System.Linq.Enumerable.ToList(times);
            sorted.Sort();
            return sorted;
        }

        public override float GetKeyframeTime(int index)
        {
            var times = GetUniqueTimes();
            if (index >= 0 && index < times.Count) return times[index];
            return 0;
        }

        public override int FindKeyframeIndexAt(float time, float tolerance)
        {
            var times = GetUniqueTimes();
            for (int i = 0; i < times.Count; i++)
            {
                if (Math.Abs(times[i] - time) <= tolerance) return i;
            }
            return -1;
        }

        public override void SetKeyframeTime(int index, float newTime)
        {
            float oldTime = GetKeyframeTime(index);

            void UpdateTrack<T>(CineTrack<T> track)
            {
                for (int i = 0; i < track.Keyframes.Count; i++)
                {
                    if (Math.Abs(track.Keyframes[i].Time - oldTime) < 0.001f)
                        track.SetKeyframeTime(i, newTime);
                }
            }

            UpdateTrack(VolumeTrack);
            UpdateTrack(TriggerTrack);
        }

        public override void RemoveKeyframe(int index)
        {
            float time = GetKeyframeTime(index);

            void RemoveFromTrack<T>(CineTrack<T> track)
            {
                for (int i = track.Keyframes.Count - 1; i >= 0; i--)
                {
                    if (Math.Abs(track.Keyframes[i].Time - time) < 0.001f)
                        track.RemoveKeyframe(i);
                }
            }

            RemoveFromTrack(VolumeTrack);
            RemoveFromTrack(TriggerTrack);
        }

        public override void ClearKeyframes()
        {
            VolumeTrack.ClearKeyframes();
            TriggerTrack.ClearKeyframes();
        }

        public override void Apply(float time, object? context = null)
        {
            if (!IsEnabled || IsMuted)
            {
                Stop();
                return;
            }

            if (TriggerTrack.KeyframeCount > 0)
            {
                string trigger = TriggerTrack.Evaluate(time);
                if (trigger.Equals("Play", StringComparison.OrdinalIgnoreCase))
                {
                    // Prefer the root/event cinematic (OpeningFull) over a nested clip context:
                    // nested ApplyAllTracks can leave Cinematic pointing at a stopped sub-cine.
                    GameCine? cine = context as GameCine
                        ?? (context as CinePlaybackContext)?.Cinematic
                        ?? GameManager.ActiveCinematic;
                    bool rootPlaying = GameManager.ActiveCinematic != null
                        && GameManager.ActiveCinematic.State == CinePlaybackState.Playing;
                    // ScrubAudio owns start/seek while dragging the playhead — Apply must not
                    // start a second stream (or keep one alive after scrub ends).
                    bool canPlay = !GameCine.IsAudioScrubbing
                        && (cine == null || cine.State == CinePlaybackState.Playing || rootPlaying);

                    if (canPlay) Play(ResolveTriggerVolume(time));
                    else if (GameCine.IsAudioScrubbing)
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[CineAudioTrack] Skip Play — IsAudioScrubbing");
                }
                else if (trigger.Equals("Stop", StringComparison.OrdinalIgnoreCase))
                {
                    Stop();
                }
            }

            if (_audioInstance == null) return;

            _audioInstance.SetVolume(ResolveOutputVolume(time));
            _audioInstance.Update(0);
        }

        public override void ScrubAudio(float time, object? context = null)
        {
            GameCine? cine = context as GameCine
                ?? (context as CinePlaybackContext)?.Cinematic;
            if (cine != null && !cine.IsTrackAudible(this))
            {
                Stop();
                return;
            }

            if (!IsEnabled || IsMuted || string.IsNullOrEmpty(AudioPath))
            {
                Stop();
                return;
            }

            var playKf = GetActiveTriggerKeyframe(time);
            if (playKf == null || !string.Equals(playKf.Value, "Play", StringComparison.OrdinalIgnoreCase))
            {
                Stop();
                return;
            }

            float offset = Math.Max(0f, time - playKf.Time);
            if (AudioDuration > 0.01f && offset > AudioDuration)
            {
                Stop();
                return;
            }

            Play(ResolveTriggerVolume(time));
            if (_audioInstance != null)
            {
                // Avoid restarting the stream every frame when already near the target.
                float pos = _audioInstance.PlaybackPosition;
                if (Math.Abs(pos - offset) > 0.08f || !_audioInstance.IsPlaying)
                    _audioInstance.Seek(offset);
                _audioInstance.SetVolume(ResolveOutputVolume(time));
                _audioInstance.Update(0);
            }
        }

        private float ResolveTriggerVolume(float time)
        {
            var kf = GetActiveTriggerKeyframe(time);
            if (kf is CineAudioTriggerKeyframe audioKf)
                return audioKf.Volume;
            return 1f;
        }

        private float ResolveOutputVolume(float time)
        {
            float vol = MasterVolumeMultiplier * ResolveTriggerVolume(time);
            if (VolumeTrack.KeyframeCount > 0)
                vol *= VolumeTrack.Evaluate(time);
            return Math.Clamp(vol, 0f, 2f);
        }

        private CineKeyframe<string>? GetActiveTriggerKeyframe(float time)
        {
            CineKeyframe<string>? result = null;
            foreach (var kf in TriggerTrack.Keyframes)
            {
                if (kf.Time <= time)
                    result = kf;
                else
                    break;
            }
            return result;
        }

        private void Play(float triggerVolume = 1f)
        {
            if (string.IsNullOrEmpty(AudioPath)) return;
            if (GameManager.CineExportInProgress) return;

            // Exclusive music bed: a new Play kills any other cine music still running
            // (other tracks in this cine, or music left from a previous cine).
            StopOtherActiveMusic(this);

            if (_audioInstance == null)
            {
                _audioInstance = new GameMusic();
                _audioInstance.IsLooping = this.IsLooping;
            }

            _audioInstance.AffectedByTimeTracks = AffectedByTimeTracks;

            float startVol = Math.Clamp(MasterVolumeMultiplier * triggerVolume, 0f, 2f);
            bool needsStart = _currentPlayingPath != AudioPath
                || (!_audioInstance.IsPlaying && !_audioInstance.IsLoading);
            if (needsStart)
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[CineAudioTrack] Play '{AudioPath}' vol={startVol:0.##} (track '{Name}')");
                _audioInstance.Play(AudioPath, startVol);
                _currentPlayingPath = AudioPath;
            }
            else
            {
                _audioInstance.SetVolume(startVol);
            }

            RegisterActive(this, _audioInstance);
            // Base pitch stays 1; TimedAudio multiplies only when AffectedByTimeTracks is true.
            _audioInstance.SetPitch(1f);
        }

        public override void Stop()
        {
            if (_audioInstance != null)
            {
                UnregisterMusic(_audioInstance);
                // Immediate halt so editor/manual Stop doesn't leave a streaming bed running.
                _audioInstance.StopImmediate();
                _audioInstance = null;
            }
            _currentPlayingPath = null;
            _liveAudioTracks.Remove(this);
        }

        public override void OnPlaybackStop(object? context)
        {
            if (StopAtEndOfCine)
            {
                Stop();
            }
            else if (_audioInstance != null)
            {
                // Leave GameMusic running until play mode ends (StopAllActive).
                // Keep it in _activeCineMusic; drop the per-track handle.
                RegisterActive(this, _audioInstance);
                _audioInstance = null;
                _currentPlayingPath = null;
            }
        }

        public override void Pause()
        {
            _audioInstance?.Pause();
        }

        public override void Resume()
        {
            _audioInstance?.Resume();
        }

        public void AddPlayTrigger(float time, float volume = 1f)
        {
            BindTriggerOwners();
            var kf = TriggerTrack.AddKeyframe(time, "Play");
            if (kf is CineAudioTriggerKeyframe audioKf)
            {
                audioKf.OwnerTrack = this;
                audioKf.Volume = Math.Clamp(volume, 0f, 2f);
            }
        }

        public void Reset()
        {
            Stop();
            TriggerTrack.ResetPlayback();
        }

        public override void VisitKeyframes(Action<CineTrackBase, object, float> visitor)
        {
            BindTriggerOwners();
            foreach (var kf in VolumeTrack.Keyframes)
                visitor(this, kf, kf.Time);
            foreach (var kf in TriggerTrack.Keyframes)
                visitor(this, kf, kf.Time);
        }

        public override void SortKeyframes()
        {
            VolumeTrack.SortKeyframes();
            TriggerTrack.SortKeyframes();
        }
    }
}
