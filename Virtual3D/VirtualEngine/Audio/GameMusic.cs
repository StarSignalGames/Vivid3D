using System;
using System.IO;
using System.Collections.Generic;
using OpenTK.Mathematics;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Collections.Concurrent;
using Virtual3D.Core;

namespace Virtual3D.Audio
{
    /// <summary>
    /// A high-level music player that uses a software DSP streaming engine over OpenAL.
    /// Supports asynchronous loading, playback control, volume fading, and real-time DSP tails.
    /// </summary>
    public class GameMusic : IDisposable
    {
        private static readonly ConcurrentDictionary<string, RawSoundData> _pcmCache =
            new ConcurrentDictionary<string, RawSoundData>(StringComparer.OrdinalIgnoreCase);

        private StreamChannel? _activeChannel;
        private string? _currentPath;
        private float _clipDuration;
        private float _basePitch = 1f;
        private bool _affectedByTimeTracks = true;
        /// <summary>Bumped on every hard stop so late async Play callbacks cannot restart audio.</summary>
        private int _playbackGeneration;

        public bool IsLooping { get; set; } = false;

        /// <summary>
        /// When true, stream pitch follows cinematic time tracks.
        /// Default true for gameplay / conversation; cinematic music tracks set this false unless opted in.
        /// </summary>
        public bool AffectedByTimeTracks
        {
            get => _affectedByTimeTracks;
            set
            {
                _affectedByTimeTracks = value;
                if (_activeChannel != null)
                    _activeChannel.AffectedByTimeTracks = value;
            }
        }

        /// <summary>Seconds of the clip currently (or last) loaded for playback.</summary>
        public float ClipDuration => _clipDuration;

        /// <summary>Current stream position in seconds (0 while loading / stopped).</summary>
        public float PlaybackPosition
        {
            get
            {
                if (_activeChannel == null)
                    return 0f;
                _activeChannel.UpdateClock();
                return Math.Max(0f, _activeChannel.PlaybackPosition);
            }
        }

        /// <summary>True while a stream channel is actively playing.</summary>
        public bool IsPlaying => _activeChannel != null && _activeChannel.IsPlaying;

        /// <summary>True while PCM is decoding / waiting for main-thread StartPlayback.</summary>
        public bool IsLoading => _isAsyncLoading;

        private List<SoftwareAudioFilter> _dspChain = new List<SoftwareAudioFilter>();
        
        private CancellationTokenSource? _activeCts;
        private Action? _signalStopToActiveThread;

        private bool _isAsyncLoading = false;
        private bool _isFadePending = false;
        private float _pendingFadeTarget = 1.0f;
        private float _pendingFadeTime = 0f;

        private float _fadeTarget = 1.0f;
        private float _fadeStartVolume = 0f;
        private float _fadeTotalTime = 0f;
        private float _fadeElapsed = 0f;
        private float _volume = 1.0f;

        private volatile bool _pauseRequested = false;

        /// <summary>Playback position (seconds) when Pause was last called; Resume restarts from here if the stream ran dry.</summary>
        private float _pausedAt = 0f;

        public float Volume 
        { 
            get => _volume;
            // OpenAL gain may exceed 1 to boost quiet sources (e.g. conversation VO).
            set { _volume = Math.Max(0f, value); if (_activeChannel != null) _activeChannel.Volume = _volume; }
        }

        /// <summary>Decode and cache music PCM so <see cref="Play"/> can start without a hitch.</summary>
        public static void Precache(string filePath)
        {
            if (string.IsNullOrEmpty(filePath))
                return;

            string key = Core.ResourceManager.NormalizePath(filePath);
            if (_pcmCache.ContainsKey(key))
                return;

            try
            {
                if (!Core.ResourceManager.VFileExists(key))
                {
                    Console.WriteLine($"[GameMusic] Precache skipped (missing): {key}");
                    return;
                }

                var data = GameSound.DecodeFile(key);
                _pcmCache[key] = data;
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[GameMusic] Precached: {key}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GameMusic] Precache failed for {key}: {ex.Message}");
            }
        }

        public static bool TryGetCached(string filePath, out RawSoundData data)
        {
            data = default;
            if (string.IsNullOrEmpty(filePath))
                return false;
            return _pcmCache.TryGetValue(Core.ResourceManager.NormalizePath(filePath), out data);
        }

        public void SetEcho(float delay = 0.4f, float feedback = 0.7f)
        {
            _dspChain.Clear();
            _dspChain.Add(new EchoDSP { Delay = delay, Feedback = feedback });
        }

        /// <summary>Asset path of the clip currently loading or playing, if any.</summary>
        public string? CurrentPath => _currentPath;

        public void Play(string filePath, float initialVolume = 1.0f, float startSeconds = 0f)
        {
            string key = Core.ResourceManager.NormalizePath(filePath);
            if (_currentPath == key && _activeChannel != null && _activeChannel.IsPlaying && startSeconds <= 0.001f)
                return;

            // Soft Stop orphans the streaming thread with a DSP tail. That is fine for
            // intentional crossfades during play, but scrubbing / editor seeks must not
            // leave orphan streams — use an immediate halt whenever scrubbing.
            if (Virtual3D.World.GameCine.IsAudioScrubbing)
                StopImmediate();
            else
                Stop();

            _currentPath = key;
            int generation = _playbackGeneration;
            float seek = Math.Max(0f, startSeconds);

            var filters = new List<SoftwareAudioFilter>();
            foreach (var f in _dspChain)
            {
                if (f is EchoDSP echo) filters.Add(new EchoDSP { Delay = echo.Delay, Feedback = echo.Feedback });
            }

            if (TryGetCached(key, out var cached))
            {
                StartPlayback(cached, filters, initialVolume, seek);
                return;
            }

            _isAsyncLoading = true;
            _isFadePending = false;

            Task.Run(() => {
                try
                {
                    if (!Core.ResourceManager.VFileExists(key))
                    {
                        Console.WriteLine($"[GameMusic] File not found: {key}");
                        _isAsyncLoading = false;
                        return;
                    }

                    var data = GameSound.DecodeFile(key);
                    _pcmCache[key] = data;

                    // Stop / scrub-end happened while we were decoding — do not restart.
                    if (generation != _playbackGeneration || _currentPath != key)
                    {
                        _isAsyncLoading = false;
                        return;
                    }

                    // OpenAL GenSource must run on the context thread (main).
                    ScheduleStartPlayback(data, filters, initialVolume, seek, generation, key);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[GameMusic] Error loading music asynchronously: {ex.Message}");
                    _isAsyncLoading = false;
                }
            });
        }

        void ScheduleStartPlayback(
            RawSoundData data,
            List<SoftwareAudioFilter> filters,
            float initialVolume,
            float startSeconds,
            int generation,
            string key)
        {
            void Start()
            {
                if (generation != _playbackGeneration || _currentPath != key)
                {
                    _isAsyncLoading = false;
                    return;
                }
                StartPlayback(data, filters, initialVolume, startSeconds);
                _isAsyncLoading = false;
            }

            if (GameAudio.IsMainThread)
                Start();
            else
                FrameDefer.Once(FramePhase.BeforeUpdate, Start);
        }

        private void StartPlayback(RawSoundData data, List<SoftwareAudioFilter> filters, float initialVolume, float startSeconds = 0f)
        {
            GameAudio.EnsureContextCurrent();

            var channel = new StreamChannel();
            channel.ConfigureAs2D(); // Music / VO streams are always 2D
            channel.Volume = Math.Max(0f, initialVolume);
            channel.AffectedByTimeTracks = _affectedByTimeTracks;
            channel.Pitch = _basePitch;

            _activeChannel = channel;
            _clipDuration = data.Duration > 0f ? data.Duration : 0f;
            _volume = Math.Max(0f, initialVolume);
            _pauseRequested = false;
            if (startSeconds > 0.001f)
                channel.SetPlaybackOrigin(startSeconds);

            var cts = new CancellationTokenSource();
            _activeCts = cts;

            bool threadStopRequested = false;
            _signalStopToActiveThread = () => threadStopRequested = true;

            // StreamLoop only queues PCM; GenSource already happened on the main thread.
            Task.Run(() => StreamLoop(data, channel, filters, cts.Token, () => threadStopRequested, IsLooping, startSeconds));

            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[GameMusic] Playing '{_currentPath}' vol={initialVolume:0.##} dur={_clipDuration:0.#}s");

            if (_isFadePending) FadeTo(_pendingFadeTarget, _pendingFadeTime);
            else
            {
                _fadeTarget = initialVolume;
                _fadeTotalTime = 0;
                _fadeElapsed = 0;
            }

            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[GameMusic] Started streaming playback: {_currentPath}");
        }

        /// <summary>
        /// Restart (or start) playback at <paramref name="seconds"/> into the current clip.
        /// Used by cinematic audio scrubbing.
        /// </summary>
        public void Seek(float seconds)
        {
            if (string.IsNullOrEmpty(_currentPath))
                return;

            seconds = Math.Max(0f, seconds);
            string key = _currentPath;
            // Use the playing channel's real volume: fades change the channel volume but not _volume, so a clip
            // started at 0 and faded up would otherwise restart silent here.
            float vol = _activeChannel != null ? _activeChannel.Volume : _volume;

            if (!TryGetCached(key, out var data))
            {
                // Fall back to Play from start if not cached yet.
                Play(key, vol);
                return;
            }

            float dur = data.Duration > 0.01f ? data.Duration : _clipDuration;
            if (dur > 0.01f)
                seconds = Math.Min(seconds, Math.Max(0f, dur - 0.01f));

            var filters = new List<SoftwareAudioFilter>();
            foreach (var f in _dspChain)
            {
                if (f is EchoDSP echo) filters.Add(new EchoDSP { Delay = echo.Delay, Feedback = echo.Feedback });
            }

            // Scrubbing must hard-stop the previous stream. Soft Stop() orphans the
            // streaming thread with a DSP tail — every scrub Seek then stacked another
            // audible stream that Outlived OnAudioScrubEnd / track.Stop().
            StopImmediate();
            _currentPath = key;
            StartPlayback(data, filters, vol, seconds);
        }

        private void StreamLoop(RawSoundData data, StreamChannel channel, List<SoftwareAudioFilter> dspChain, CancellationToken token, Func<bool> isStopRequested, bool loop, float startSeconds = 0f)
        {
            try
            {
                int bytesPerSample = data.BitsPerSample == 16 ? 2 : 1;
                int bytesPerFrame = bytesPerSample * (int)data.Channels; 
                
                int framesPerChunk = 4096;
                int bytesPerChunk = framesPerChunk * bytesPerFrame;
                
                byte[] srcBuffer = data.PCM;
                int srcPos = 0;
                if (startSeconds > 0.001f && data.SampleRate > 0 && bytesPerFrame > 0)
                {
                    long startFrame = (long)(startSeconds * data.SampleRate);
                    long startByte = startFrame * bytesPerFrame;
                    if (startByte > 0 && startByte < srcBuffer.Length)
                        srcPos = (int)(startByte - (startByte % bytesPerFrame));
                }
                
                float[] floatBuffer = new float[framesPerChunk * data.Channels];
                byte[] outBuffer = new byte[bytesPerChunk];

                while (!token.IsCancellationRequested)
                {
                    if (_pauseRequested && channel == _activeChannel) { Thread.Sleep(10); continue; }

                    uint freeBuffer = channel.GetAvailableBuffer();
                    if (freeBuffer == 0)
                    {
                        Thread.Sleep(5); // Wait for OpenAL to digest a buffer
                        continue;
                    }

                    bool sourceSilent = false;
                    if (isStopRequested() || srcPos >= srcBuffer.Length)
                    {
                        if (!isStopRequested())
                        {
                            if (loop) srcPos = 0; 
                            else sourceSilent = true; // Natural end of file
                        }
                        else
                        {
                            sourceSilent = true; // User requested stop
                        }
                    }

                    if (sourceSilent)
                    {
                        Array.Clear(floatBuffer, 0, floatBuffer.Length);
                    }
                    else
                    {
                        int toCopy = Math.Min(bytesPerChunk, srcBuffer.Length - srcPos);
                        
                        if (data.BitsPerSample == 16)
                        {
                            // Cast safely
                            var byteSpan = new ReadOnlySpan<byte>(srcBuffer, srcPos, toCopy);
                            var shortSpan = MemoryMarshal.Cast<byte, short>(byteSpan);
                            
                            for(int i = 0; i < shortSpan.Length; i++)
                                floatBuffer[i] = shortSpan[i] / 32768f;
                            
                            for(int i = shortSpan.Length; i < floatBuffer.Length; i++) 
                                floatBuffer[i] = 0f;
                        }
                        else
                        {
                            // 8-bit fallback
                            for(int i = 0; i < toCopy; i++)
                                floatBuffer[i] = (srcBuffer[srcPos + i] - 128f) / 128f;
                            for(int i = toCopy; i < floatBuffer.Length; i++) 
                                floatBuffer[i] = 0f;
                        }
                        srcPos += toCopy;
                    }

                    bool tailActive = false;
                    foreach(var dsp in dspChain)
                    {
                        dsp.SourceStopped = sourceSilent;
                        bool active = dsp.Process(floatBuffer, (int)data.Channels, (int)data.SampleRate);
                        tailActive = tailActive || active;
                    }

                    if (sourceSilent && !tailActive)
                    {
                        break; // Thread finished producing sound and tails!
                    }

                    if (data.BitsPerSample == 16)
                    {
                        var outSpan = MemoryMarshal.Cast<byte, short>(new Span<byte>(outBuffer));
                        for(int i = 0; i < floatBuffer.Length; i++)
                            outSpan[i] = (short)Math.Clamp(floatBuffer[i] * 32767f, short.MinValue, short.MaxValue);
                    }
                    else
                    {
                        for(int i = 0; i < floatBuffer.Length; i++)
                            outBuffer[i] = (byte)Math.Clamp((floatBuffer[i] * 128f) + 128f, 0, 255);
                    }

                    channel.QueueData(freeBuffer, outBuffer, data.Format, (int)data.SampleRate);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[StreamLoop] Error: {ex.Message}");
            }
            finally
            {
                channel.Dispose();
            }
        }

        public void Stop()
        {
            // Invalidate pending async Play callbacks (same as StopImmediate).
            _playbackGeneration++;

            // Orphan the current thread setup.
            // By triggering the stop flag, the thread realizes the dry track is done,
            // but continues generating FX tails until they decay, then self-destructs.
            if (_signalStopToActiveThread != null)
            {
                _signalStopToActiveThread.Invoke();
                _signalStopToActiveThread = null;
            }

            _activeChannel = null;
            _activeCts = null;
            _currentPath = null;
            _clipDuration = 0f;
            _isAsyncLoading = false;
        }

        /// <summary>
        /// Immediately halt playback (no DSP tail). Used when closing a game preview.
        /// Leaves this instance reusable for a later Play().
        /// </summary>
        public void StopImmediate()
        {
            _playbackGeneration++;
            _signalStopToActiveThread?.Invoke();
            _signalStopToActiveThread = null;

            if (_activeCts != null)
            {
                try { _activeCts.Cancel(); } catch { }
                try { _activeCts.Dispose(); } catch { }
                _activeCts = null;
            }

            var channel = _activeChannel;
            _activeChannel = null;
            if (channel != null)
            {
                try { channel.Volume = 0f; } catch { }
                // Dispose alone is enough (idempotent). Calling Stop() first raced with
                // StreamLoop's finally Dispose and could Flush after _buffers was nulled.
                try { channel.Dispose(); } catch { }
            }

            _currentPath = null;
            _clipDuration = 0f;
            _isAsyncLoading = false;
            _isFadePending = false;
            _fadeTotalTime = 0f;
        }

        public void Pause() 
        { 
            _pausedAt = PlaybackPosition;
            _pauseRequested = true;
            _activeChannel?.Pause();
        }

        public void Resume() 
        { 
            _pauseRequested = false;
            if (_activeChannel == null)
                return;

            _activeChannel.Play();
            if (!_activeChannel.IsPlaying)
            {
                // The paused stream ran dry (nothing left queued to play). Restart it at the paused point.
                Seek(_pausedAt);
            }
        }

        public void SetVolume(float volume)
        {
            Volume = volume;
            _fadeTarget = Volume;
            _fadeTotalTime = 0;
            _isFadePending = false;
        }

        public void FadeTo(float target, float duration)
        {
            if (_activeChannel == null) 
            {
                if (_isAsyncLoading)
                {
                    _isFadePending = true;
                    _pendingFadeTarget = target;
                    _pendingFadeTime = duration;
                }
                return;
            }
            
            _fadeStartVolume = _activeChannel.Volume;
            _fadeTarget = Math.Clamp(target, 0f, 1f);
            _fadeTotalTime = duration;
            _fadeElapsed = 0;
            _isFadePending = false;
        }

        public void Update(float deltaTime)
        {
            if (_activeChannel == null)
                return;

            _activeChannel.UpdateClock();

            if (_fadeTotalTime <= 0)
                return;

            _fadeElapsed += deltaTime;
            float t = Math.Clamp(_fadeElapsed / _fadeTotalTime, 0f, 1f);
            _activeChannel.Volume = MathHelper.Lerp(_fadeStartVolume, _fadeTarget, t);
            
            if (t >= 1.0f)
            {
                _fadeTotalTime = 0;
            }
        }

        /// <summary>Sets authored (base) pitch. Time scale is applied by <see cref="TimedAudio"/> when affected.</summary>
        public void SetPitch(float pitch)
        {
            _basePitch = Math.Max(0.0001f, pitch);
            if (_activeChannel != null)
                _activeChannel.Pitch = _basePitch;
        }

        public void Dispose()
        {
            // On hard dispose, kill any active streaming thread immediately
            if (_activeCts != null)
            {
                _activeCts.Cancel();
                _activeCts.Dispose();
                _activeCts = null;
            }
            _activeChannel?.Dispose();
            _activeChannel = null;
        }
    }
}
