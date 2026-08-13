using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text.Json.Serialization;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.UI;

namespace Virtual3D.World
{
    /// <summary>
    /// Duration block on a <see cref="CineTimeTrack"/> that sets <see cref="GameManager.TimeScale"/>
    /// while the playhead is inside <c>[Time, Time + Duration)</c>.
    /// </summary>
    public class CineTimeKeyframe : CineKeyframe<float>
    {
        private float _duration = 1f;
        private float _timeFactor = 1f;

        public CineTimeKeyframe()
        {
            Name = "Time Event";
            Value = 1f;
            Easing = EasingType.Step;
        }

        public CineTimeKeyframe(float time, float timeFactor = 1f, float duration = 1f, EasingType easing = EasingType.Step)
            : base(time, timeFactor, easing)
        {
            Name = "Time Event";
            TimeFactor = timeFactor;
            Duration = duration;
        }

        [ShowInEditor]
        [Category("Time")]
        [Range(0.01f, 10f)]
        [Description("Playback speed factor while this event is active (0.1 = 10% speed, 2 = double speed).")]
        public float TimeFactor
        {
            get => _timeFactor;
            set
            {
                _timeFactor = Math.Clamp(value, 0.01f, 10f);
                Value = _timeFactor;
            }
        }

        [ShowInEditor]
        [Category("Time")]
        [Description("How long this time scale event lasts in cinematic seconds.")]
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
    }

    /// <summary>
    /// Cinematic track of time-scale windows. Extends <see cref="CineTrackBase"/> directly
    /// (like <see cref="CineAudioTrack"/>) so <see cref="CineTimeKeyframe"/> lists serialize
    /// <c>Duration</c>/<c>TimeFactor</c> without a polymorphic type converter.
    /// </summary>
    public class CineTimeTrack : CineTrackBase, IJsonOnDeserialized
    {
        public List<CineTimeKeyframe> Keyframes { get; set; } = new List<CineTimeKeyframe>();

        public CineTimeTrack()
        {
            Name = "Time Track";
            TrackColor = new Vector4(0.35f, 0.75f, 0.95f, 1.0f);
        }

        public void OnDeserialized()
        {
            // Older saves stored factor only in Value and omitted Duration.
            foreach (var kf in Keyframes)
            {
                if (kf == null) continue;
                if (Math.Abs(kf.TimeFactor - 1f) < 0.0001f && Math.Abs(kf.Value - 1f) > 0.0001f)
                    kf.TimeFactor = kf.Value;
                if (kf.Duration < 0.01f)
                    kf.Duration = 1f;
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
                    float end = kf.EndTime;
                    if (end > max) max = end;
                }
                return max;
            }
        }

        public override float GetLastKeyframeTime() => Duration;

        public override float GetKeyframeTime(int index) => Keyframes[index].Time;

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

        public override int FindKeyframeIndexAt(float time, float tolerance)
        {
            for (int i = 0; i < Keyframes.Count; i++)
            {
                if (Math.Abs(Keyframes[i].Time - time) <= tolerance) return i;
            }
            return -1;
        }

        public override void SortKeyframes()
        {
            Keyframes.Sort((a, b) => a.Time.CompareTo(b.Time));
        }

        public override void VisitKeyframes(Action<CineTrackBase, object, float> visitor)
        {
            foreach (var kf in Keyframes)
                visitor(this, kf, kf.Time);
        }

        public override void Apply(float time, object? context = null)
        {
            // TimeScale is aggregated in GameCine.ApplyAllTracks.
        }

        /// <summary>
        /// Active keyframe for <paramref name="time"/>. Overlapping windows: latest start wins.
        /// </summary>
        public CineTimeKeyframe? FindActiveKeyframe(float time)
        {
            CineTimeKeyframe? best = null;
            foreach (var kf in Keyframes)
            {
                if (kf == null || !kf.ContainsTime(time)) continue;
                if (best == null || kf.Time >= best.Time)
                    best = kf;
            }
            return best;
        }

        public float ResolveActiveFactor(float time)
            => FindActiveKeyframe(time)?.TimeFactor ?? 1f;

        /// <summary>Add a default 1-second time event at <paramref name="time"/>.</summary>
        public CineTimeKeyframe AddTimeEvent(float time, float timeFactor = 1f, float duration = 1f)
        {
            var kf = new CineTimeKeyframe(Math.Max(0f, time), timeFactor, duration);
            int insertIdx = Keyframes.Count;
            for (int i = 0; i < Keyframes.Count; i++)
            {
                if (Keyframes[i].Time > kf.Time)
                {
                    insertIdx = i;
                    break;
                }
            }
            Keyframes.Insert(insertIdx, kf);
            return kf;
        }
    }
}
