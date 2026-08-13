using System;
using System.Collections.Generic;

namespace Virtual3D.Audio
{
    /// <summary>
    /// OpenAL source whose pitch can optionally follow <see cref="Core.GameManager.TimeScale"/>.
    /// </summary>
    public interface ITimeScalableAudio
    {
        /// <summary>When true, OpenAL pitch = BasePitch * current time scale.</summary>
        bool AffectedByTimeTracks { get; set; }

        /// <summary>Authored pitch before time-scale multiplication (1 = normal).</summary>
        float BasePitch { get; set; }

        /// <summary>Recompute OpenAL pitch from <see cref="BasePitch"/> and <paramref name="timeScale"/>.</summary>
        void RefreshTimeScalePitch(float timeScale);
    }

    /// <summary>
    /// Registry of live channels/streams. <see cref="Core.GameManager"/> pushes time-scale
    /// changes here so in-flight SFX (SoundNode, PlaySound, FanInteraction, etc.) slow/speed up.
    /// </summary>
    public static class TimedAudio
    {
        private static readonly HashSet<ITimeScalableAudio> _live = new();
        private static readonly object _lock = new();
        private static float _currentScale = 1f;

        /// <summary>Last time scale applied to registered audio (1 = realtime).</summary>
        public static float CurrentScale => _currentScale;

        public static void Register(ITimeScalableAudio audio)
        {
            if (audio == null) return;
            lock (_lock)
            {
                if (_live.Add(audio))
                    audio.RefreshTimeScalePitch(_currentScale);
            }
        }

        public static void Unregister(ITimeScalableAudio audio)
        {
            if (audio == null) return;
            lock (_lock)
                _live.Remove(audio);
        }

        /// <summary>Apply a new global time scale to every registered source.</summary>
        public static void ApplyTimeScale(float scale)
        {
            float clamped = Math.Clamp(scale, 0.01f, 10f);
            lock (_lock)
            {
                _currentScale = clamped;
                foreach (var audio in _live)
                {
                    try { audio.RefreshTimeScalePitch(clamped); }
                    catch { /* disposed mid-iteration */ }
                }
            }
        }
    }
}
