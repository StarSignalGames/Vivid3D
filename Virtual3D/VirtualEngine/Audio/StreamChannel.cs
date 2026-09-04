using System;
using Silk.NET.OpenAL;

namespace Virtual3D.Audio
{
    public class StreamChannel : IDisposable, ITimeScalableAudio
    {
        private uint _sourceId;
        private float _basePitch = 1f;
        private bool _affectedByTimeTracks = true;

        public uint SourceId => _sourceId;

        private const int DefaultBufferCount = 4;
        private uint[] _buffers;
        private readonly object _lock = new object();
        private readonly System.Collections.Generic.Queue<uint> _freeBuffers = new System.Collections.Generic.Queue<uint>();
        private readonly int _bufferCount;

        public StreamChannel() : this(DefaultBufferCount) { }

        public StreamChannel(int bufferCount)
        {
            _bufferCount = Math.Max(2, bufferCount);
            var al = GameAudio.AL;
            _sourceId = al.GenSource();
            _buffers = new uint[_bufferCount];
            for (int i = 0; i < _bufferCount; i++)
            {
                _buffers[i] = al.GenBuffer();
                _freeBuffers.Enqueue(_buffers[i]);
            }
            GameAudio.CheckError("GenBuffers stream");
            ConfigureAs2D();
            TimedAudio.Register(this);
        }

        /// <summary>True after spatial setup; false for flat 2D streams (music, conversation VO).</summary>
        public bool IsSpatial { get; private set; }

        /// <summary>
        /// When true, playback pitch follows cinematic time tracks / <see cref="TimedAudio.CurrentScale"/>.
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

        public float BasePitch
        {
            get => _basePitch;
            set
            {
                _basePitch = Math.Max(0.0001f, value);
                RefreshTimeScalePitch(TimedAudio.CurrentScale);
            }
        }

        public float Volume
        {
            get
            {
                if (_sourceId == 0) return 0f;
                float val;
                GameAudio.AL.GetSourceProperty(_sourceId, SourceFloat.Gain, out val);
                return val;
            }
            set
            {
                if (_sourceId == 0) return;
                GameAudio.AL.SetSourceProperty(_sourceId, SourceFloat.Gain, Math.Max(0f, value));
            }
        }

        /// <summary>Authored pitch. Time scale is applied underneath when <see cref="AffectedByTimeTracks"/> is set.</summary>
        public float Pitch
        {
            get => _basePitch;
            set => BasePitch = value;
        }

        public void RefreshTimeScalePitch(float timeScale)
        {
            if (_sourceId == 0) return;
            float scale = _affectedByTimeTracks ? Math.Max(0.0001f, timeScale) : 1f;
            float effective = Math.Max(0.0001f, _basePitch * scale);
            GameAudio.AL.SetSourceProperty(_sourceId, SourceFloat.Pitch, effective);
        }

        /// <summary>
        /// Flat 2D playback: listener-relative, no distance attenuation.
        /// Default for streamed music, conversation, and cinematic audio.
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
            IsSpatial = false;
        }

        private double _globalTimeOffset = 0;
        private System.Collections.Generic.Queue<double> _bufferDurations = new System.Collections.Generic.Queue<double>();

        /// <summary>Seed the playback clock when starting mid-clip (cinematic scrub).</summary>
        public void SetPlaybackOrigin(float seconds)
        {
            lock (_lock)
            {
                _globalTimeOffset = Math.Max(0.0, seconds);
                _bufferDurations.Clear();
            }
        }
        
        public float PlaybackPosition
        {
            get 
            {
                if (_sourceId == 0) return (float)_globalTimeOffset;
                var al = GameAudio.AL;
                float offset; 
                al.GetSourceProperty(_sourceId, SourceFloat.SecOffset, out offset); 
                return offset + (float)_globalTimeOffset;
            }
        }

        private void UnqueueProcessedBuffers()
        {
            if (_sourceId == 0 || _buffers == null) return;
            var al = GameAudio.AL;
            al.GetSourceProperty(_sourceId, GetSourceInteger.BuffersProcessed, out int processed);
            for (int i = 0; i < processed; i++)
            {
                uint[] b = new uint[1];
                al.SourceUnqueueBuffers(_sourceId, b);
                if (b[0] != 0)
                {
                    _freeBuffers.Enqueue(b[0]);
                }
                if (_bufferDurations.Count > 0)
                {
                    _globalTimeOffset += _bufferDurations.Dequeue();
                }
            }
        }

        /// <summary>
        /// Updates the global clock by unqueuing processed buffers.
        /// Call this once per frame from the Update loop.
        /// </summary>
        public void UpdateClock()
        {
            lock (_lock)
            {
                UnqueueProcessedBuffers();
            }
        }

        public bool IsPlaying
        {
            get
            {
                if (_sourceId == 0) return false;
                int state;
                GameAudio.AL.GetSourceProperty(_sourceId, GetSourceInteger.SourceState, out state);
                return (SourceState)state == SourceState.Playing;
            }
        }

        public int BuffersQueued
        {
            get
            {
                if (_sourceId == 0) return 0;
                GameAudio.AL.GetSourceProperty(_sourceId, GetSourceInteger.BuffersQueued, out int val);
                return val;
            }
        }

        public int BuffersProcessed
        {
            get
            {
                if (_sourceId == 0) return 0;
                GameAudio.AL.GetSourceProperty(_sourceId, GetSourceInteger.BuffersProcessed, out int val);
                return val;
            }
        }

        public void Play()
        {
            if (_sourceId == 0) return;
            GameAudio.AL.SourcePlay(_sourceId);
        }

        public void Pause()
        {
            if (_sourceId == 0) return;
            GameAudio.AL.SourcePause(_sourceId);
        }
        
        public void Stop()
        {
            if (_sourceId == 0) return;
            GameAudio.AL.SourceStop(_sourceId);
            Flush();
        }

        /// <summary>
        /// Unqueues previously processed buffers if they exist.
        /// Returns a free buffer ID that can be filled, or 0 if none are available.
        /// </summary>
        public uint GetAvailableBuffer()
        {
            lock (_lock)
            {
                if (_buffers == null || _sourceId == 0)
                    return 0;

                UnqueueProcessedBuffers();
                if (_freeBuffers.Count > 0)
                {
                    return _freeBuffers.Dequeue();
                }
                return 0;
            }
        }

        public unsafe void QueueData(uint bufferId, byte[] data, BufferFormat format, int sampleRate)
        {
            if (_sourceId == 0 || _buffers == null)
                return;

            var al = GameAudio.AL;
            fixed (byte* ptr = data)
            {
                al.BufferData(bufferId, format, ptr, data.Length, sampleRate);
            }
            GameAudio.CheckError("BufferData stream");

            lock (_lock)
            {
                if (_sourceId == 0 || _buffers == null)
                    return;

                uint[] b = new uint[] { bufferId };
                al.SourceQueueBuffers(_sourceId, b);
                GameAudio.CheckError("QueueBuffers");

                // Calculate duration in seconds
                int channels = (format == BufferFormat.Stereo16 || format == BufferFormat.Stereo8) ? 2 : 1;
                int bytesPerFrame = channels * ((format == BufferFormat.Stereo16 || format == BufferFormat.Mono16) ? 2 : 1);
                
                double duration = (double)data.Length / (bytesPerFrame * sampleRate);
                _bufferDurations.Enqueue(duration);
            }

            // If we queued data but the source is not playing (e.g. initial start or starved), ensure we restart it
            if (!IsPlaying)
            {
                Play();
            }
        }

        public void Flush()
        {
            lock (_lock)
            {
                // StopImmediate + StreamLoop Dispose can race: second Flush must no-op.
                if (_buffers == null || _sourceId == 0)
                    return;

                var al = GameAudio.AL;
                try { al.SourceStop(_sourceId); } catch { }
                try
                {
                    int queued = BuffersQueued;
                    if (queued > 0)
                    {
                        uint[] arr = new uint[queued];
                        al.SourceUnqueueBuffers(_sourceId, arr);
                    }
                }
                catch { }

                _bufferDurations.Clear();
                _freeBuffers.Clear();
                for (int i = 0; i < _buffers.Length; i++)
                    _freeBuffers.Enqueue(_buffers[i]);
                _globalTimeOffset = 0;
            }
        }

        public void Dispose()
        {
            TimedAudio.Unregister(this);
            lock (_lock)
            {
                if (_sourceId == 0 && _buffers == null)
                    return;

                var al = GameAudio.AL;
                if (_sourceId != 0)
                {
                    try { al.SourceStop(_sourceId); } catch { }
                    try
                    {
                        al.GetSourceProperty(_sourceId, GetSourceInteger.BuffersQueued, out int queued);
                        if (queued > 0)
                        {
                            uint[] arr = new uint[queued];
                            al.SourceUnqueueBuffers(_sourceId, arr);
                        }
                    }
                    catch { }
                    try { al.DeleteSource(_sourceId); } catch { }
                    _sourceId = 0;
                }

                if (_buffers != null)
                {
                    try
                    {
                        foreach (var b in _buffers)
                        {
                            if (b != 0)
                                al.DeleteBuffer(b);
                        }
                    }
                    catch { }
                    _buffers = null!;
                }

                _bufferDurations.Clear();
                _freeBuffers.Clear();
            }
        }
    }
}
