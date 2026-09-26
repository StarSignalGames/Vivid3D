using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OpenTK.Mathematics;
using Virtual3D.Audio;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.World;

namespace Virtual3D.Video
{
    public delegate bool CineExportFrameCaptureFn(int width, int height, out byte[] bgra, out int outW, out int outH);

    public enum CineVideoExportPhase
    {
        Idle,
        Preparing,
        Capturing,
        Encoding,
        Succeeded,
        Failed
    }

    /// <summary>
    /// Incremental cinematic export: main thread captures GPU frames; CPU encodes on a worker,
    /// GPU (AMF) encodes on the main thread because the device context is not thread-safe.
    /// </summary>
    public sealed class CineVideoExportSession : IDisposable
    {
        private const int MaxFramesPerTick = 10;
        private const int FrameQueueCapacity = 10;

        private readonly object _sync = new();
        private readonly object _encoderLock = new();
        private BlockingCollection<CineExportFramePacket>? _frameQueue;
        private Task? _encodeTask;
        private CancellationTokenSource? _cts;
        private ManualResetEventSlim? _encodePipelineReady;

        private GameCine? _cine;
        private CinePlaybackContext? _context;
        private CineExportSettings? _settings;
        private CineExportFrameCaptureFn? _captureFrame;
        private CineMp4Encoder? _encoder;
        private float[]? _audioMix;
        private bool _hasAudio;
        private readonly List<CineExportSpatialFrame> _spatialFrames = new();
        private float _rainShelter;
        private bool _encodeOnMainThread;
        private bool _encodeFinalized;
        private string _outputPath = "";

        private CinePlaybackState _savedState;
        private float _savedTime;
        private bool _wasExport;
        private bool _wasGlobalExport;
        private bool _wasOverlayOnly;

        private int _frameCount;
        private int _captureIndex;
        private int _encodedCount;
        private float _frameDt;
        private double _startTime;
        private int _width;
        private int _height;
        private bool _captureComplete;
        private bool _disposed;
        private bool _stateRestored;

        private CineExportFramePacket? _pendingFrame;

        private CineVideoExportPhase _phase = CineVideoExportPhase.Idle;
        private float _progress;
        private string _status = "";

        public CineVideoExportPhase Phase => _phase;
        public float Progress => _progress;
        public string StatusMessage => _status;
        public string OutputPath => _outputPath;
        public string? ErrorMessage { get; private set; }

        public bool IsActive =>
            _phase is CineVideoExportPhase.Preparing
                or CineVideoExportPhase.Capturing
                or CineVideoExportPhase.Encoding;

        public bool Begin(
            GameCine cine,
            CinePlaybackContext context,
            CineExportSettings settings,
            string outputPath,
            CineExportFrameCaptureFn captureFrame)
        {
            if (IsActive)
                return false;
            if (cine == null || context == null || settings == null || captureFrame == null)
                return false;
            if (string.IsNullOrWhiteSpace(outputPath))
                return false;

            _cine = cine;
            _context = context;
            _settings = settings;
            _outputPath = outputPath;
            _captureFrame = captureFrame;
            ErrorMessage = null;
            _pendingFrame = null;
            _encoder = null;
            _audioMix = null;
            _hasAudio = false;
            _spatialFrames.Clear();
            _rainShelter = 0f;
            _encodeOnMainThread = false;
            _encodeFinalized = false;

            settings.GetOutputSize(out _width, out _height);
            int fps = Math.Clamp(settings.FrameRate, 1, 120);
            _frameDt = 1f / fps;

            double endTime = cine.GetPlaybackEndTime();
            _startTime = cine.UsePlayRange ? cine.GetResolvedPlayRangeIn() : 0;
            double duration = Math.Max(0.1, endTime - _startTime);
            _frameCount = Math.Max(1, (int)Math.Ceiling(duration * fps));

            _savedState = cine.State;
            _savedTime = cine.CurrentTime;
            _wasExport = context.OfflineExport;
            _wasGlobalExport = GameManager.CineExportInProgress;
            _wasOverlayOnly = GameManager.CineExportOverlayOnly;

            GameManager.CineExportInProgress = true;
            GameManager.CineExportFrameDelta = _frameDt;
            GameManager.CineExportOverlayOnly = IsOverlayOnlyExport(cine);
            context.OfflineExport = true;
            context.Cinematic = cine;
            cine.PlaybackContext = context;
            GameManager.ActiveCinematic = cine;
            GameManager.ActiveCinematicContext = context;

            cine.BeginOfflineExport(context);
            SoundNode.PrepareForCineExport(context.Graph ?? CurrentScene.Graph);

            CineVideoTrack.StopAllActive();
            CineScreenColorTrack.StopAllActive();
            CineTextTrack.StopAllActive();

            _captureIndex = 0;
            _encodedCount = 0;
            _captureComplete = false;
            _frameQueue = new BlockingCollection<CineExportFramePacket>(FrameQueueCapacity);
            _encodePipelineReady = new ManualResetEventSlim(false);
            _cts = new CancellationTokenSource();

            if (!PrepareExportPipeline(duration))
                return false;

            if (!_encodeOnMainThread)
                StartCpuEncodeWorker();

            return true;
        }

        /// <summary>Audio planning + encoder open — must run on the main/UI thread (GPU + FFmpeg init).</summary>
        private bool PrepareExportPipeline(double durationSeconds)
        {
            try
            {
                SetPhase(CineVideoExportPhase.Preparing, 0.01f, "Planning audio…");

                var segments = CineExportAudioPlanner.Collect(_cine!, _startTime, _startTime + durationSeconds);
                _audioMix = CineExportAudioMixer.Mix(segments, durationSeconds);
                _hasAudio = _audioMix.Length > 0;

                SetPhase(CineVideoExportPhase.Preparing, 0.03f, "Opening encoder…");

                var effectiveType = _settings!.GetEffectiveEncoderType();
                _encodeOnMainThread = CineExportSettings.UsesGpu(effectiveType);

                _encoder = new CineMp4Encoder();
                _encoder.Open(_outputPath, _settings, _hasAudio);

                _encodePipelineReady!.Set();
                SetPhase(
                    CineVideoExportPhase.Capturing,
                    0.05f,
                    FormatCaptureStatus(0));

                if (_encodeOnMainThread)
                    Console.WriteLine("[CineVideoExportSession] GPU encoder — encoding on main thread.");

                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CineVideoExportSession] Prepare failed: {ex.Message}");
                ErrorMessage = ex.Message;
                Fail("Export failed.");
                DisposeEncoder();
                return false;
            }
        }

        public int TickMainThread()
        {
            if (_disposed || !IsActive || _captureComplete || _encodePipelineReady == null)
                return 0;

            if (!_encodePipelineReady.IsSet)
            {
                SetPhase(CineVideoExportPhase.Preparing, Math.Min(_progress, 0.04f), "Opening encoder…");
                return 0;
            }

            if (_encodeOnMainThread)
                return TickMainThreadGpuEncode();

            return TickMainThreadCaptureToQueue();
        }

        private int TickMainThreadGpuEncode()
        {
            int encoded = 0;

            for (int batch = 0; batch < MaxFramesPerTick && _captureIndex < _frameCount; batch++)
            {
                if (_cts!.Token.IsCancellationRequested)
                    return encoded;

                if (!TryCaptureNextFrame(out CineExportFramePacket packet))
                    return encoded;

                lock (_encoderLock)
                {
                    _encoder!.WriteVideoFrameBgra(packet.Bgra, packet.Width, packet.Height);
                }

                _captureIndex++;
                encoded++;
                ReportEncodeProgress(_captureIndex);
            }

            if (_captureIndex >= _frameCount)
            {
                FinishCapture();
                TryFinalizeEncode();
            }

            return encoded;
        }

        private int TickMainThreadCaptureToQueue()
        {
            if (_frameQueue == null)
                return 0;

            if (_phase == CineVideoExportPhase.Preparing)
                SetPhase(CineVideoExportPhase.Capturing, 0.05f, FormatCaptureStatus(_captureIndex));

            int queued = 0;

            if (_pendingFrame == null && _captureIndex < _frameCount)
            {
                for (int batch = 0; batch < MaxFramesPerTick && _captureIndex < _frameCount; batch++)
                {
                    if (_pendingFrame == null)
                    {
                        if (!TryCaptureNextFrame(out CineExportFramePacket packet))
                            return queued;
                        _pendingFrame = packet;
                    }

                    if (_frameQueue.TryAdd(_pendingFrame.Value, 0))
                    {
                        _pendingFrame = null;
                        _captureIndex++;
                        queued++;
                    }
                    else
                    {
                        break;
                    }
                }
            }
            else if (_pendingFrame != null)
            {
                if (_frameQueue.TryAdd(_pendingFrame.Value, 0))
                {
                    _pendingFrame = null;
                    _captureIndex++;
                    queued++;
                }
            }

            if (queued > 0)
            {
                float captureProgress = _captureIndex / (float)_frameCount;
                SetPhase(
                    CineVideoExportPhase.Capturing,
                    0.05f + captureProgress * 0.80f,
                    FormatCaptureStatus(_captureIndex));
            }

            if (_captureIndex >= _frameCount && _pendingFrame == null)
                FinishCapture();

            return queued;
        }

        public void PollCompletion()
        {
            if (_disposed || _stateRestored)
                return;

            if (_encodeOnMainThread)
            {
                if (_captureComplete)
                    TryFinalizeEncode();
                // Do not RestoreCinematicState here — SceneView must ReleaseCinematicExportTarget
                // first (FinishExportSessionUi), or deferred 3D resumes on a poisoned FrameSync.
                return;
            }

            if (_encodeTask == null)
                return;

            if (!_encodeTask.IsCompleted)
                return;

            try
            {
                _encodeTask.GetAwaiter().GetResult();
            }
            catch
            {
                // Worker records failure details.
            }

            // Same as main-thread path: restore only from Dispose after export RT release.
        }

        public void Cancel()
        {
            if (_disposed || _phase is CineVideoExportPhase.Succeeded or CineVideoExportPhase.Failed)
                return;

            _cts?.Cancel();
            try { _frameQueue?.CompleteAdding(); } catch { }
            Fail("Export cancelled.");
            TryFinalizeEncode();
            // Leave CineExportInProgress set until FinishExportSessionUi releases the export RT
            // and Disposes this session — restoring early lets SceneView resume on a poisoned
            // FrameSync for one or more frames.
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;

            _cts?.Cancel();
            try { _frameQueue?.CompleteAdding(); } catch { }

            if (!_encodeOnMainThread)
            {
                try
                {
                    _encodeTask?.Wait(TimeSpan.FromSeconds(2));
                }
                catch { }
            }
            else
            {
                TryFinalizeEncode();
            }

            _frameQueue?.Dispose();
            _encodePipelineReady?.Dispose();
            _cts?.Dispose();
            RestoreCinematicState();
        }

        private bool TryCaptureNextFrame(out CineExportFramePacket packet)
        {
            packet = default;
            float t = (float)(_startTime + _captureIndex * _frameDt);

            // Each export frame must refresh GPU bone matrices. Without this, _animationMatricesFresh
            // stays latched after the first capture in a batch and skeletal poses repeat for ~N frames.
            var graph = _context!.Graph ?? CurrentScene.Graph;
            graph?.BeginSimulationFrame();

            // Pose tracks before capture. Wait for any in-flight editor GPU work first so
            // UpdateAnimationMatrices cannot early-out on _animationMatricesInProgress.
            GameRenderer.Current?.Wait();

            _cine!.ApplyTracksAtTime(t, _context);
            GameManager.ActiveCinematic = _cine;
            GameManager.ActiveCinematicContext = _context;
            CaptureSpatialAudioSnapshot();

            if (_captureFrame == null ||
                !_captureFrame(_width, _height, out byte[]? bgra, out int outW, out int outH) ||
                bgra == null)
            {
                Fail($"Frame {_captureIndex + 1} capture failed.");
                return false;
            }

            packet = new CineExportFramePacket(bgra, outW, outH);
            return true;
        }

        private void CaptureSpatialAudioSnapshot()
        {
            var graph = _context!.Graph ?? CurrentScene.Graph;
            CameraComponent? cam = _context.ActiveCamera3DOverride ?? CurrentScene.ActiveCamera;
            GraphNode? owner = cam?.Owner;
            Vector3 pos = owner?.WorldPosition ?? Vector3.Zero;
            Vector3 fwd = owner?.Forward ?? -Vector3.UnitZ;
            Vector3 right = owner?.Right ?? Vector3.UnitX;
            if (fwd.LengthSquared > 1e-8f)
                fwd.Normalize();
            if (right.LengthSquared > 1e-8f)
                right.Normalize();

            float rainVol = 0f;
            string rainPath = "";
            if (RainWeatherAudio.TryGetExportLoop(out rainPath, out float openVol))
            {
                float target = RainWeatherAudio.IsShelteredAt(pos, graph) ? 1f : 0f;
                float dt = Math.Max(_frameDt, 1f / 120f);
                _rainShelter += (target - _rainShelter) * (1f - MathF.Exp(-7f * dt));
                _rainShelter = Math.Clamp(_rainShelter, 0f, 1f);
                rainVol = openVol * (1f - 0.5f * _rainShelter);
            }
            else
            {
                _rainShelter = 0f;
            }

            var frame = new CineExportSpatialFrame
            {
                ListenerPos = pos,
                ListenerForward = fwd,
                ListenerRight = right,
                Voices = new List<CineExportSpatialVoice>(),
                RainVolume = rainVol,
                RainFilePath = rainPath
            };

            SoundNode.CollectForCineExport(graph, sound =>
            {
                string? path = sound.GetResolvedAudioFile();
                if (path == null)
                    return;

                bool playing = sound.IsSoundPlaying || sound.MixInCineExport || sound.StartOnPlay;
                frame.Voices.Add(new CineExportSpatialVoice
                {
                    FilePath = path,
                    Position = sound.WorldPosition,
                    Volume = sound.Volume,
                    MaxDistance = sound.MaxDistance,
                    Pitch = sound.Pitch,
                    Playing = playing,
                    Looping = sound.Looping
                });
            });

            _spatialFrames.Add(frame);
        }

        private void StartCpuEncodeWorker()
        {
            var queue = _frameQueue!;
            var token = _cts!.Token;
            int frameCount = _frameCount;

            _encodeTask = Task.Run(() =>
            {
                try
                {
                    foreach (var packet in queue.GetConsumingEnumerable(token))
                    {
                        token.ThrowIfCancellationRequested();
                        lock (_encoderLock)
                        {
                            _encoder!.WriteVideoFrameBgra(packet.Bgra, packet.Width, packet.Height);
                        }

                        int encoded = Interlocked.Increment(ref _encodedCount);
                        ReportEncodeProgress(encoded);
                    }

                    TryFinalizeEncode();
                }
                catch (OperationCanceledException)
                {
                    SetPhase(CineVideoExportPhase.Failed, _progress, "Export cancelled.");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[CineVideoExportSession] Encode failed: {ex.Message}");
                    ErrorMessage = ex.Message;
                    SetPhase(CineVideoExportPhase.Failed, _progress, "Export failed.");
                }
            }, token);
        }

        private void TryFinalizeEncode()
        {
            if (_encodeFinalized || _encoder == null)
                return;

            if (!_captureComplete)
                return;

            lock (_encoderLock)
            {
                if (_encodeFinalized)
                    return;

                try
                {
                    if (_hasAudio && _audioMix != null)
                    {
                        SetPhase(CineVideoExportPhase.Encoding, 0.97f, "Encoding audio…");
                        if (_spatialFrames.Count > 0)
                            CineExportAudioMixer.Mix3D(_audioMix, _spatialFrames, _frameDt);
                        _encoder.WriteAudioFloatInterleaved(_audioMix, CineExportAudioMixer.ExportSampleRate);
                    }

                    _encoder.Close();
                    _encodeFinalized = true;
                    SetPhase(CineVideoExportPhase.Succeeded, 1f, "Export complete.");
                    Console.WriteLine($"[CineVideoExportSession] Wrote {_outputPath} ({_frameCount} frames).");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[CineVideoExportSession] Finalize failed: {ex.Message}");
                    ErrorMessage = ex.Message;
                    SetPhase(CineVideoExportPhase.Failed, _progress, "Export failed.");
                    _encodeFinalized = true;
                }
            }
        }

        private void DisposeEncoder()
        {
            lock (_encoderLock)
            {
                try { _encoder?.Dispose(); } catch { }
                _encoder = null;
            }
        }

        private void ReportEncodeProgress(int encoded)
        {
            if (encoded == 1 || encoded == _frameCount || encoded % 10 == 0)
            {
                float encodeT = encoded / (float)Math.Max(1, _frameCount);
                SetPhase(
                    _captureComplete ? CineVideoExportPhase.Encoding : CineVideoExportPhase.Capturing,
                    0.05f + encodeT * 0.80f,
                    FormatCaptureStatus(Math.Min(encoded, _frameCount)));
            }
        }

        private void FinishCapture()
        {
            if (_captureComplete)
                return;

            _captureComplete = true;
            try { _frameQueue?.CompleteAdding(); } catch { }

            if (!_encodeOnMainThread)
                SetPhase(CineVideoExportPhase.Encoding, 0.85f, "Encoding video…");
        }

        private void Fail(string message)
        {
            ErrorMessage ??= message;
            SetPhase(CineVideoExportPhase.Failed, _progress, "Export failed.");
            Console.WriteLine($"[CineVideoExportSession] {message}");
            _cts?.Cancel();
            try { _frameQueue?.CompleteAdding(); } catch { }
        }

        private void RestoreCinematicState()
        {
            if (_stateRestored || _cine == null || _context == null)
                return;

            _stateRestored = true;
            GameManager.CineExportOverlayOnly = _wasOverlayOnly;
            _context.OfflineExport = _wasExport;
            GameManager.CineExportInProgress = _wasGlobalExport;
            GameManager.CineExportFrameDelta = 0f;

            _cine.EndOfflineExport(_context);
            _cine.Seek(_savedTime, _context, applyTracks: true);

            if (_savedState == CinePlaybackState.Playing)
                _cine.Play();
            else if (_savedState == CinePlaybackState.Paused)
                _cine.Pause();
            else
                _cine.Stop();

            CineVideoTrack.StopAllActive();
            CineScreenColorTrack.StopAllActive();
            CineTextTrack.StopAllActive();

            DisposeEncoder();

            _cine = null;
            _context = null;
        }

        private static bool IsOverlayOnlyExport(GameCine cine)
        {
            foreach (var track in cine.Tracks)
            {
                if (track == null || !track.IsEnabled || track.IsMuted)
                    continue;

                if (track is CineTextTrack or CineScreenColorTrack or CineVideoTrack or CineAudioTrack or CineNarrationTrack)
                    continue;

                return false;
            }

            return true;
        }

        private void SetPhase(CineVideoExportPhase phase, float progress, string status)
        {
            lock (_sync)
            {
                _phase = phase;
                _progress = Math.Clamp(progress, 0f, 1f);
                _status = status;
            }
        }

        private string FormatCaptureStatus(int captured)
            => $"Rendering frame {Math.Min(captured + 1, _frameCount)}/{_frameCount}…";

        private readonly struct CineExportFramePacket
        {
            public CineExportFramePacket(byte[] bgra, int width, int height)
            {
                Bgra = bgra;
                Width = width;
                Height = height;
            }

            public byte[] Bgra { get; }
            public int Width { get; }
            public int Height { get; }
        }
    }

    /// <summary>Legacy synchronous export entry point.</summary>
    public static class CineVideoExporter
    {
        public static bool Export(
            GameCine cine,
            CinePlaybackContext context,
            CineExportSettings settings,
            string outputPath,
            CineExportFrameCaptureFn captureFrame,
            Action<float, string>? progress = null)
        {
            using var session = new CineVideoExportSession();
            if (!session.Begin(cine, context, settings, outputPath, captureFrame))
                return false;

            while (session.IsActive)
            {
                session.TickMainThread();
                session.PollCompletion();

                if (session.Phase == CineVideoExportPhase.Succeeded)
                {
                    progress?.Invoke(1f, session.StatusMessage);
                    return true;
                }

                if (session.Phase == CineVideoExportPhase.Failed)
                {
                    progress?.Invoke(session.Progress, session.StatusMessage);
                    return false;
                }

                progress?.Invoke(session.Progress, session.StatusMessage);
            }

            return session.Phase == CineVideoExportPhase.Succeeded;
        }
    }
}
