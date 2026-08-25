using System;
using OpenTK.Mathematics;
using Silk.NET.OpenAL;

namespace Virtual3D.Audio
{
    /// <summary>
    /// Represents an active audio source in the OpenAL hardware.
    /// Provides controls for volume, pitch, and real-time EFX filters.
    /// Defaults to <b>2D</b> (listener-relative, no distance attenuation). Call
    /// <see cref="SetWorldPosition"/> for positional 3D playback (e.g. <c>SoundNode</c>).
    /// </summary>
    public class Channel : IDisposable, ITimeScalableAudio
    {
        private uint _sourceId;
        private float _basePitch = 1f;
        private bool _affectedByTimeTracks = true;
        private bool _isSpatial;
        private float _authoredVolume = 1f;
        private Vector3 _worldPosition;
        private float _maxDistance = 50f;

        public uint SourceId => _sourceId;

        /// <summary>True after <see cref="SetWorldPosition"/>; false for flat 2D sources.</summary>
        public bool IsSpatial => _isSpatial;

        /// <summary>World position used for stereo + distance gain (3D sources only).</summary>
        public Vector3 WorldPosition => _worldPosition;

        /// <summary>Distance at which 3D gain reaches silence.</summary>
        public float MaxDistance => _maxDistance;

        public Channel()
        {
            _sourceId = GameAudio.AL.GenSource();
            GameAudio.CheckError("GenSource");
            ConfigureAs2D();
            TimedAudio.Register(this);
            SpatialAudio.Register(this);
        }

        /// <summary>
        /// When true, playback pitch follows cinematic time tracks / <see cref="TimedAudio.CurrentScale"/>.
        /// Default true for gameplay SFX; set false for realtime-locked audio (cine tracks, narration).
        /// </summary>
        public bool AffectedByTimeTracks
        {
            get => _affectedByTimeTracks;
            set
            {
                if (_affectedByTimeTracks == value) return;
                _affectedByTimeTracks = value;
                RefreshTimeScalePitch(TimedAudio.CurrentScale);
            }
        }

        /// <summary>Authored pitch (1 = normal). OpenAL pitch is this times time scale when affected.</summary>
        public float BasePitch
        {
            get => _basePitch;
            set
            {
                _basePitch = Math.Max(0.0001f, value);
                RefreshTimeScalePitch(TimedAudio.CurrentScale);
            }
        }

        /// <summary>
        /// Authored volume (1 = normal). For spatial sources, OpenAL gain is this times
        /// <see cref="GameAudio.DistanceGain"/> relative to the listener.
        /// </summary>
        public float Volume
        {
            get => _authoredVolume;
            set
            {
                _authoredVolume = Math.Max(0f, value);
                RefreshSpatialGain();
            }
        }

        /// <summary>Authored pitch. Prefer this over reading OpenAL directly — time scale is applied underneath.</summary>
        public float Pitch
        {
            get => _basePitch;
            set => BasePitch = value;
        }

        public bool Looping
        {
            get { bool val; GameAudio.AL.GetSourceProperty(_sourceId, SourceBoolean.Looping, out val); return val; }
            set { GameAudio.AL.SetSourceProperty(_sourceId, SourceBoolean.Looping, value); }
        }

        public bool IsPlaying
        {
            get
            {
                int state;
                GameAudio.AL.GetSourceProperty(_sourceId, GetSourceInteger.SourceState, out state);
                return (SourceState)state == SourceState.Playing;
            }
        }

        public void RefreshTimeScalePitch(float timeScale)
        {
            if (_sourceId == 0) return;
            float scale = _affectedByTimeTracks ? Math.Max(0.0001f, timeScale) : 1f;
            float effective = Math.Max(0.0001f, _basePitch * scale);
            GameAudio.AL.SetSourceProperty(_sourceId, SourceFloat.Pitch, effective);
        }

        public void Play() => GameAudio.AL.SourcePlay(_sourceId);
        public void Pause() => GameAudio.AL.SourcePause(_sourceId);

        /// <summary>Seek a buffered source to <paramref name="seconds"/> (clamped ≥ 0).</summary>
        public void Seek(float seconds)
        {
            if (_sourceId == 0) return;
            GameAudio.AL.SetSourceProperty(_sourceId, SourceFloat.SecOffset, Math.Max(0f, seconds));
        }

        public void Stop()
        {
            GameAudio.AL.SourceStop(_sourceId);
        }

        public void BindBuffer(uint bufferId)
        {
            GameAudio.AL.SetSourceProperty(_sourceId, SourceInteger.Buffer, (int)bufferId);
        }

        /// <summary>
        /// Flat 2D playback: follows the listener, no distance attenuation.
        /// Default for all non-<c>SoundNode</c> sources (narration, conversation, UI, cine music).
        /// </summary>
        public void ConfigureAs2D()
        {
            if (_sourceId == 0) return;
            var al = GameAudio.AL;
            al.SetSourceProperty(_sourceId, SourceBoolean.SourceRelative, true);
            al.SetSourceProperty(_sourceId, SourceVector3.Position, 0f, 0f, 0f);
            al.SetSourceProperty(_sourceId, SourceFloat.RolloffFactor, 0f);
            al.SetSourceProperty(_sourceId, SourceFloat.ReferenceDistance, 1f);
            al.SetSourceProperty(_sourceId, SourceFloat.MaxDistance, 1_000_000f);
            _isSpatial = false;
            _worldPosition = Vector3.Zero;
            RefreshSpatialGain();
        }

        /// <summary>
        /// Enable positional 3D playback. Stereo panning uses world position vs listener;
        /// volume falls linearly to silence at <paramref name="maxDistance"/>.
        /// </summary>
        public void SetWorldPosition(Vector3 worldPosition, float maxDistance = 50f)
        {
            var al = GameAudio.AL;
            _worldPosition = worldPosition;
            _maxDistance = Math.Max(0.1f, maxDistance);
            al.SetSourceProperty(_sourceId, SourceBoolean.SourceRelative, false);
            al.SetSourceProperty(_sourceId, SourceVector3.Position, worldPosition.X, worldPosition.Y, worldPosition.Z);
            // Distance attenuation is applied in RefreshSpatialGain (authored MaxDistance → silence).
            // Keep OpenAL rolloff off so we don't double-attenuate.
            al.SetSourceProperty(_sourceId, SourceFloat.RolloffFactor, 0f);
            al.SetSourceProperty(_sourceId, SourceFloat.ReferenceDistance, 1f);
            al.SetSourceProperty(_sourceId, SourceFloat.MaxDistance, _maxDistance);
            _isSpatial = true;
            RefreshSpatialGain();
        }

        /// <summary>
        /// Recompute OpenAL gain from authored volume and (for 3D) distance to
        /// <see cref="GameAudio.ListenerWorldPosition"/>.
        /// </summary>
        public void RefreshSpatialGain()
        {
            if (_sourceId == 0) return;
            float gain = _authoredVolume;
            if (_isSpatial)
            {
                float dist = (_worldPosition - GameAudio.ListenerWorldPosition).Length;
                gain *= GameAudio.DistanceGain(dist, _maxDistance);
            }
            GameAudio.AL.SetSourceProperty(_sourceId, SourceFloat.Gain, Math.Max(0f, gain));
        }

        /// <summary>Distance from this spatial source to the current audio listener.</summary>
        public float DistanceToListener =>
            _isSpatial ? (_worldPosition - GameAudio.ListenerWorldPosition).Length : 0f;

        /// <summary>Authored volume × distance falloff (what OpenAL Gain is set to).</summary>
        public float EffectiveVolume
        {
            get
            {
                if (!_isSpatial) return _authoredVolume;
                return _authoredVolume * GameAudio.DistanceGain(DistanceToListener, _maxDistance);
            }
        }

        public void Dispose()
        {
            SpatialAudio.Unregister(this);
            TimedAudio.Unregister(this);
            if (_sourceId != 0)
            {
                Stop();
                GameAudio.AL.DeleteSource(_sourceId);
                _sourceId = 0;
            }
        }
    }

    /// <summary>
    /// Keeps live 3D channels' distance gain in sync when the listener moves
    /// (camera / cinematic camera track).
    /// </summary>
    public static class SpatialAudio
    {
        private static readonly HashSet<Channel> _live = new();
        private static readonly List<Channel> _pausedByGame = new();
        private static readonly object _lock = new();

        public static void Register(Channel channel)
        {
            if (channel == null) return;
            lock (_lock)
                _live.Add(channel);
        }

        public static void Unregister(Channel channel)
        {
            if (channel == null) return;
            lock (_lock)
            {
                _live.Remove(channel);
                _pausedByGame.Remove(channel);
            }
        }

        /// <summary>Refresh gain on every registered spatial source (call after listener moves).</summary>
        public static void RefreshAll()
        {
            lock (_lock)
            {
                foreach (var ch in _live)
                {
                    try
                    {
                        if (ch.IsSpatial)
                            ch.RefreshSpatialGain();
                    }
                    catch { /* disposed mid-iteration */ }
                }
            }
        }

        /// <summary>Pause every currently playing Channel (editor Play-mode freeze).</summary>
        public static void PauseAllPlaying()
        {
            lock (_lock)
            {
                _pausedByGame.Clear();
                foreach (var ch in _live)
                {
                    try
                    {
                        if (ch.IsPlaying)
                        {
                            ch.Pause();
                            _pausedByGame.Add(ch);
                        }
                    }
                    catch { /* disposed mid-iteration */ }
                }
            }
        }

        /// <summary>Resume channels paused by <see cref="PauseAllPlaying"/>.</summary>
        public static void ResumeAllPausedByGame()
        {
            lock (_lock)
            {
                foreach (var ch in _pausedByGame)
                {
                    try { ch.Play(); }
                    catch { /* disposed mid-iteration */ }
                }
                _pausedByGame.Clear();
            }
        }
    }
}
