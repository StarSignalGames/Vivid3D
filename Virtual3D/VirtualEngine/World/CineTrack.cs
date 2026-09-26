using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json.Serialization;
using OpenTK.Mathematics;
using Virtual3D.UI;

namespace Virtual3D.World
{
    /// <summary>
    /// Base class for all cinematic tracks. A track controls one property or effect over time
    /// using keyframes. Derived classes define the value type and evaluation logic.
    /// </summary>
    [JsonDerivedType(typeof(CineFloatTrack), typeDiscriminator: "float")]
    [JsonDerivedType(typeof(CineVector2Track), typeDiscriminator: "vec2")]
    [JsonDerivedType(typeof(CineVector4Track), typeDiscriminator: "vec4")]
    [JsonDerivedType(typeof(CineEventTrack), typeDiscriminator: "event")]
    [JsonDerivedType(typeof(CineSpriteTrack), typeDiscriminator: "sprite")]
    [JsonDerivedType(typeof(CineAudioTrack), typeDiscriminator: "audio")]
    [JsonDerivedType(typeof(CineCameraTrack), typeDiscriminator: "camera")]
    [JsonDerivedType(typeof(CinePostProcessTrack), typeDiscriminator: "postprocess")]
    [JsonDerivedType(typeof(CineScriptTrack), typeDiscriminator: "script")]
    [JsonDerivedType(typeof(CineNarrationTrack), typeDiscriminator: "narration")]
    [JsonDerivedType(typeof(Cine3DNodeTrack), typeDiscriminator: "node3d")]
    [JsonDerivedType(typeof(CineGameEventTrack), typeDiscriminator: "gameevent")]
    [JsonDerivedType(typeof(CineTimeTrack), typeDiscriminator: "time")]
    [JsonDerivedType(typeof(CineParticleTrack), typeDiscriminator: "particle")]
    [JsonDerivedType(typeof(CineParticleOneShotTrack), typeDiscriminator: "particleoneshot")]
    [JsonDerivedType(typeof(Cine3DSoundTrack), typeDiscriminator: "sound3d")]
    [JsonDerivedType(typeof(CineSkeletalAnimTrack), typeDiscriminator: "skeletal")]
    [JsonDerivedType(typeof(CineCameraShotTrack), typeDiscriminator: "camerashot")]
    [JsonDerivedType(typeof(CineVideoTrack), typeDiscriminator: "video")]
    [JsonDerivedType(typeof(CineTextTrack), typeDiscriminator: "text")]
    [JsonDerivedType(typeof(CineScreenColorTrack), typeDiscriminator: "screencolor")]
    [JsonDerivedType(typeof(CineCinematicTrack), typeDiscriminator: "cinematic")]
    public abstract class CineTrackBase
    {
        /// <summary>Display name of the track (e.g. "Camera Position", "Music Volume").</summary>
        [ShowInEditor]
        [Category("Track")]
        public string Name { get; set; } = "Track";

        /// <summary>Optional folder label for editor grouping (empty = root).</summary>
        [ShowInEditor]
        [Category("Track")]
        [Description("Group this track under a named folder in the cinematic editor.")]
        public string FolderName { get; set; } = "";

        /// <summary>Whether this track is enabled for playback.</summary>
        public bool IsEnabled { get; set; } = true;

        /// <summary>Whether this track is muted (skipped during playback but kept in data).</summary>
        [ShowInEditor]
        [Category("Track")]
        public bool IsMuted { get; set; } = false;

        /// <summary>
        /// When any track is soloed, only soloed tracks play. Independent of mute
        /// (a soloed+muted track still does not play).
        /// </summary>
        [ShowInEditor]
        [Category("Track")]
        public bool IsSoloed { get; set; } = false;

        /// <summary>Whether this track is locked from editing.</summary>
        [ShowInEditor]
        [Category("Track")]
        public bool IsLocked { get; set; } = false;

        /// <summary>Track color for the editor timeline (serialized).</summary>
        [ShowInEditor]
        [Category("Track")]
        public Vector4 TrackColor { get; set; } = new Vector4(0.4f, 0.6f, 0.9f, 1.0f);

        /// <summary>Whether this track is expanded in the editor.</summary>
        [JsonIgnore]
        public bool IsExpanded { get; set; } = true;

        /// <summary>Editor-only: folder header collapse state lives on GameCine.</summary>
        [JsonIgnore]
        public bool IsFolderHeader { get; set; }

        /// <summary>Returns the total number of keyframes in this track.</summary>
        public abstract int KeyframeCount { get; }

        /// <summary>Returns the time of the last keyframe, or 0 if empty.</summary>
        public abstract float Duration { get; }

        /// <summary>
        /// Latest keyframe time on this track (ignores clip tails such as full audio file length).
        /// Used to decide when cinematic playback should end.
        /// </summary>
        public virtual float GetLastKeyframeTime()
        {
            int count = KeyframeCount;
            if (count <= 0)
                return 0f;

            float max = 0f;
            for (int i = 0; i < count; i++)
            {
                float t = GetKeyframeTime(i);
                if (t > max)
                    max = t;
            }
            return max;
        }

        /// <summary>Get the time of a keyframe by index.</summary>
        public abstract float GetKeyframeTime(int index);

        /// <summary>Set the time of a keyframe by index (re-sorts internally).</summary>
        public abstract void SetKeyframeTime(int index, float newTime);

        /// <summary>Remove a keyframe by index.</summary>
        public abstract void RemoveKeyframe(int index);

        /// <summary>Remove all keyframes.</summary>
        public abstract void ClearKeyframes();

        /// <summary>Called when the cinematic starts playback from a stopped state.</summary>
        public virtual void OnPlaybackStart(object? context) { }

        /// <summary>Called when the cinematic stops or finishes playback.</summary>
        public virtual void OnPlaybackStop(object? context) { }

        /// <summary>Apply this track's value at the given time (used during playback).</summary>
        public abstract void Apply(float time, object? context = null);

        /// <summary>Called when the cinematic is stopped (silence audio, reset state).</summary>
        public virtual void Stop() { }

        /// <summary>Called when the cinematic is paused.</summary>
        public virtual void Pause() { }

        /// <summary>Called when the cinematic resumes after <see cref="Pause"/>.</summary>
        public virtual void Resume() { }

        /// <summary>
        /// Editor-only: scrub audible preview under the playhead (does not require Playing state).
        /// </summary>
        public virtual void ScrubAudio(float time, object? context = null) { }

        /// <summary>Finds a keyframe index within a specific time tolerance. Returns -1 if not found.</summary>
        public abstract int FindKeyframeIndexAt(float time, float tolerance);

        /// <summary>Sorts all keyframes in this track by time.</summary>
        public virtual void SortKeyframes() { }

        /// <summary>Visits all keyframes in this track (and sub-tracks).</summary>
        public virtual void VisitKeyframes(Action<CineTrackBase, object, float> visitor) { }
    }

    /// <summary>
    /// A typed track that holds keyframes of a specific value type with interpolation support.
    /// </summary>
    public abstract class CineTrack<T> : CineTrackBase, IJsonOnDeserialized
    {
        public List<CineKeyframe<T>> Keyframes { get; set; } = new List<CineKeyframe<T>>();

        public virtual void OnDeserialized()
        {
            // Upcast base keyframes to specialized types if necessary (handles old saves)
            for (int i = 0; i < Keyframes.Count; i++)
            {
                var kf = Keyframes[i];
                if (kf != null && kf.GetType() == typeof(CineKeyframe<T>))
                {
                    // Call the virtual factory method which is overridden in specialized tracks
                    var upgraded = CreateKeyframe(kf.Time, kf.Value, kf.Easing);
                    
                    // Preserve base GameObject properties
                    upgraded.Name = kf.Name;
                    upgraded.Category = kf.Category;
                    upgraded.IsActive = kf.IsActive;
                    
                    Keyframes[i] = upgraded;
                }
            }

            SortKeyframes();
        }

        public override int KeyframeCount => Keyframes.Count;

        public override float Duration => Keyframes.Count > 0 ? Keyframes[^1].Time : 0f;

        public override float GetLastKeyframeTime() => Duration;

        public override float GetKeyframeTime(int index) => Keyframes[index].Time;

        public override int FindKeyframeIndexAt(float time, float tolerance)
        {
            for (int i = 0; i < Keyframes.Count; i++)
            {
                if (Math.Abs(Keyframes[i].Time - time) <= tolerance) return i;
            }
            return -1;
        }

        public override void SetKeyframeTime(int index, float newTime)
        {
            Keyframes[index].Time = newTime;
            SortKeyframes();
        }

        public override void RemoveKeyframe(int index)
        {
            if (index >= 0 && index < Keyframes.Count)
                Keyframes.RemoveAt(index);
        }

        public override void ClearKeyframes() => Keyframes.Clear();

        /// <summary>Add a keyframe, maintaining sorted order by time. If replaceThreshold is > 0 and a keyframe exists within that range, it is updated instead.</summary>
        public CineKeyframe<T> AddKeyframe(float time, T value, float replaceThreshold = 0f, EasingType easing = EasingType.Linear)
        {
            // Check for existing keyframe to replace
            if (replaceThreshold > 0)
            {
                foreach (var existing in Keyframes)
                {
                    if (Math.Abs(existing.Time - time) <= replaceThreshold)
                    {
                        existing.Value = value;
                        // We also update the time to the new exact time
                        existing.Time = time; 
                        return existing;
                    }
                }
            }

            var kf = CreateKeyframe(time, value, easing);
            
            // Insert in sorted position
            int insertIdx = Keyframes.Count;
            for (int i = 0; i < Keyframes.Count; i++)
            {
                if (Keyframes[i].Time > time)
                {
                    insertIdx = i;
                    break;
                }
            }
            Keyframes.Insert(insertIdx, kf);
            return kf;
        }

        /// <summary>Sort keyframes by time (call after batch modifications).</summary>
        public override void SortKeyframes()
        {
            Keyframes.Sort((a, b) => a.Time.CompareTo(b.Time));
        }

        public override void VisitKeyframes(Action<CineTrackBase, object, float> visitor)
        {
            foreach (var kf in Keyframes)
            {
                visitor(this, kf, kf.Time);
            }
        }

        /// <summary>
        /// Find the two bracketing keyframes for a given time.
        /// Returns the indices; -1 if no keyframe exists on that side.
        /// </summary>
        protected (int prevIdx, int nextIdx) FindBracket(float time)
        {
            if (Keyframes.Count == 0) return (-1, -1);

            // Before first keyframe
            if (time <= Keyframes[0].Time)
                return (-1, 0);

            // After last keyframe
            if (time >= Keyframes[^1].Time)
                return (Keyframes.Count - 1, -1);

            // Binary-ish search for bracket
            for (int i = 0; i < Keyframes.Count - 1; i++)
            {
                if (time >= Keyframes[i].Time && time <= Keyframes[i + 1].Time)
                    return (i, i + 1);
            }

            return (Keyframes.Count - 1, -1);
        }

        /// <summary>
        /// Factory method to create a keyframe of the appropriate type.
        /// Derived classes can override this to return specialized keyframe subclasses.
        /// </summary>
        public virtual CineKeyframe<T> CreateKeyframe(float time, T value, EasingType easing = EasingType.Linear)
        {
            return new CineKeyframe<T>(time, value, easing);
        }

        /// <summary>
        /// Evaluate the interpolated value at the given time.
        /// Derived classes must implement the actual interpolation.
        /// </summary>
        public abstract T Evaluate(float time);
    }

    // ─────────────────────────────────────────────
    // Concrete Track Types
    // ─────────────────────────────────────────────

    /// <summary>Float keyframe with an editable Value in the Properties panel.</summary>
    public class CineFloatKeyframe : CineKeyframe<float>
    {
        public CineFloatKeyframe() { }

        public CineFloatKeyframe(float time, float value, EasingType easing = EasingType.Linear)
            : base(time, value, easing) { }

        [ShowInEditor]
        [Category("Value")]
        [Description("Animated float at this keyframe. Blend to the next key uses this keyframe's Easing.")]
        [DisplayName("Value")]
        public float FloatValue
        {
            get => Value;
            set => Value = value;
        }
    }

    /// <summary>Track that controls a float value over time.</summary>
    public class CineFloatTrack : CineTrack<float>
    {
        /// <summary>Optional callback to apply the evaluated value during playback.</summary>
        [JsonIgnore]
        public Action<float>? OnApply { get; set; }

        public override CineKeyframe<float> CreateKeyframe(float time, float value, EasingType easing = EasingType.Linear)
            => new CineFloatKeyframe(time, value, easing);

        public override float Evaluate(float time)
        {
            if (Keyframes.Count == 0) return 0f;
            if (Keyframes.Count == 1) return Keyframes[0].Value;

            var (prevIdx, nextIdx) = FindBracket(time);
            if (prevIdx == -1) return Keyframes[nextIdx].Value;
            if (nextIdx == -1) return Keyframes[prevIdx].Value;

            var prev = Keyframes[prevIdx];
            var next = Keyframes[nextIdx];
            float t = (time - prev.Time) / (next.Time - prev.Time);
            return Easing.Lerp(prev.Value, next.Value, t, prev.Easing);
        }

        public override void Apply(float time, object? context = null)
        {
            if (!IsEnabled || IsMuted || Keyframes.Count == 0) return;
            OnApply?.Invoke(Evaluate(time));
        }
    }

    /// <summary>Track that controls a Vector2 value over time (positions, scales, etc.).</summary>
    public class CineVector2Track : CineTrack<Vector2>
    {
        [JsonIgnore]
        public Action<Vector2>? OnApply { get; set; }

        public override Vector2 Evaluate(float time)
        {
            if (Keyframes.Count == 0) return Vector2.Zero;
            if (Keyframes.Count == 1) return Keyframes[0].Value;

            var (prevIdx, nextIdx) = FindBracket(time);
            if (prevIdx == -1) return Keyframes[nextIdx].Value;
            if (nextIdx == -1) return Keyframes[prevIdx].Value;

            var prev = Keyframes[prevIdx];
            var next = Keyframes[nextIdx];
            float t = (time - prev.Time) / (next.Time - prev.Time);
            return Easing.Lerp(prev.Value, next.Value, t, prev.Easing);
        }

        public override void Apply(float time, object? context = null)
        {
            if (!IsEnabled || IsMuted || Keyframes.Count == 0) return;
            OnApply?.Invoke(Evaluate(time));
        }
    }

    /// <summary>Track that controls a Vector4 value over time (colors, tints, etc.).</summary>
    public class CineVector4Track : CineTrack<Vector4>
    {
        [JsonIgnore]
        public Action<Vector4>? OnApply { get; set; }

        public override Vector4 Evaluate(float time)
        {
            if (Keyframes.Count == 0) return Vector4.Zero;
            if (Keyframes.Count == 1) return Keyframes[0].Value;

            var (prevIdx, nextIdx) = FindBracket(time);
            if (prevIdx == -1) return Keyframes[nextIdx].Value;
            if (nextIdx == -1) return Keyframes[prevIdx].Value;

            var prev = Keyframes[prevIdx];
            var next = Keyframes[nextIdx];
            float t = (time - prev.Time) / (next.Time - prev.Time);
            return Easing.Lerp(prev.Value, next.Value, t, prev.Easing);
        }

        public override void Apply(float time, object? context = null)
        {
            if (!IsEnabled || IsMuted || Keyframes.Count == 0) return;
            OnApply?.Invoke(Evaluate(time));
        }
    }

    /// <summary>
    /// Track that triggers string-based events at specific times (sound cues, dialogue, etc.).
    /// No interpolation — uses Step/Hold semantics.
    /// </summary>
    public class CineEventTrack : CineTrack<string>
    {
        [JsonIgnore]
        public Action<string>? OnApply { get; set; }

        /// <summary>
        /// Tracks which events have already fired this playback to prevent re-triggering.
        /// </summary>
        [JsonIgnore]
        private float _lastAppliedTime = -1f;

        public override string Evaluate(float time)
        {
            if (Keyframes.Count == 0) return "";

            // Find the most recent event at or before this time
            string result = "";
            for (int i = Keyframes.Count - 1; i >= 0; i--)
            {
                if (Keyframes[i].Time <= time)
                {
                    result = Keyframes[i].Value;
                    break;
                }
            }
            return result;
        }

        public override void Apply(float time, object? context = null)
        {
            if (!IsEnabled || IsMuted) return;
            
            // Fire events that occur between _lastAppliedTime and current time
            foreach (var kf in Keyframes)
            {
                if (kf.Time > _lastAppliedTime && kf.Time <= time)
                    FireKeyframe(kf, context);
            }
            _lastAppliedTime = time;
        }

        /// <summary>Called once for each key crossed while advancing the playhead.</summary>
        protected virtual void FireKeyframe(CineKeyframe<string> kf, object? context)
        {
            OnApply?.Invoke(kf.Value);
        }

        /// <summary>Reset the event firing tracker (call on stop/seek).</summary>
        public void ResetPlayback()
        {
            _lastAppliedTime = -1f;
        }
    }
}
