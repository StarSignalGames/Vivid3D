using FFmpeg.AutoGen;
using Virtual3D.Audio;
using Virtual3D.Draw;
using OpenTK.Mathematics;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

using Virtual3D.Core;
using Silk.NET.Vulkan;
using Virtual3D.Vulkan;

namespace Virtual3D.Video
{
    /// <summary>
    /// High-performance Video Player class using FFmpeg.AutoGen.
    /// Handles decoding, YUV->RGBA conversion, and Audio synchronization via OpenAL.
    /// </summary>
    public unsafe class GameVideo : IDisposable
    {
        private static bool _ffmpegInitialized = false;
        private static readonly object _ffmpegInitLock = new();

        /// <summary>Ensure native FFmpeg libraries are loaded (decode or encode).</summary>
        public static void EnsureFfmpegInitialized() => SetupFFmpeg();

        private static void SetupFFmpeg()
        {
            lock (_ffmpegInitLock)
            {
                if (_ffmpegInitialized) return;

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string runtimesPath = System.IO.Path.Combine(baseDir, "runtimes", "win-x64", "native");
            
            string dllName = "avcodec-62.dll";
            
            // Check Root
            if (File.Exists(System.IO.Path.Combine(baseDir, dllName)))
            {
                ffmpeg.RootPath = baseDir;
            }
            // Check Runtimes folder (Standard for RID-specific NuGet packages)
            else if (File.Exists(System.IO.Path.Combine(runtimesPath, dllName)))
            {
                ffmpeg.RootPath = runtimesPath;
            }
            else
            {
                // Fallback: Recursive search in base directory
                try
                {
                    string[] files = Directory.GetFiles(baseDir, dllName, SearchOption.AllDirectories);
                    if (files.Length > 0)
                    {
                        ffmpeg.RootPath = System.IO.Path.GetDirectoryName(files[0]);
                    }
                    else
                    {
                        // One last try for older versions
                        string[] fallbackFiles = Directory.GetFiles(baseDir, "avcodec-*.dll", SearchOption.AllDirectories);
                        if (fallbackFiles.Length > 0)
                        {
                            ffmpeg.RootPath = System.IO.Path.GetDirectoryName(fallbackFiles[0]);
                        }
                        else
                        {
                            throw new FileNotFoundException($"CRITICAL: FFmpeg native libraries ({dllName}) not found in application directory or subfolders.");
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[GameVideo] FFmpeg Search Error: {ex.Message}");
                    throw;
                }
            }
            
            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[GameVideo] Initializing FFmpeg from: {ffmpeg.RootPath}");
            
            try
            {
                ffmpeg.avformat_network_init();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GameVideo] CRITICAL: Failed to initialize FFmpeg network (Bindings issue): {ex.Message}");
                throw;
            }
            
            _ffmpegInitialized = true;
            }
        }

        public string Path { get; private set; }
        public Tex2D? VideoTexture { get; private set; }
        public bool IsPlaying { get; private set; }
        /// <summary>True after a non-looping decode reaches EOF (or Stop was called after natural end).</summary>
        public bool HasEnded { get; private set; }
        /// <summary>True once at least one decoded frame has been uploaded to GPU textures.</summary>
        public bool HasPresentedFrame => _firstFrameUploaded;
        public bool IsLooping { get; set; } = true;

        /// <summary>
        /// Upper bound on GPU uploads per second (0 = every decoded frame). Each upload is a
        /// synchronous staging copy + submit, so backdrops that do not need the full source rate
        /// (e.g. the player-menu background) should cap it. Frames over the cap are dropped.
        /// </summary>
        public double MaxPresentFps { get; set; } = 0.0;
        private double _lastPresentedPts = double.NegativeInfinity;

        /// <summary>
        /// When false, video opens without OpenAL / audio decode (silent playback).
        /// Must be set before <see cref="Open"/>. Default true.
        /// </summary>
        public bool EnableAudio { get; set; } = true;

        /// <summary>Container duration in seconds (set after successful <see cref="Open"/>).</summary>
        public double DurationSeconds { get; private set; }

        /// <summary>Presentation clock in seconds (audio-synced when available).</summary>
        public double PresentationTime => GetPresentationTime();

        /// <summary>Decoded frame size after a successful <see cref="Open"/> (0 before that).</summary>
        public int FrameWidth { get; private set; }

        /// <summary>Decoded frame size after a successful <see cref="Open"/> (0 before that).</summary>
        public int FrameHeight { get; private set; }

        private float _volume = 1f;
        private bool _affectedByTimeTracks = true;

        /// <summary>OpenAL gain for the optional audio stream (0–1). Applied when a channel exists.</summary>
        public float Volume
        {
            get => _volume;
            set
            {
                _volume = Math.Clamp(value, 0f, 1f);
                if (_audioChannel != null)
                    _audioChannel.Volume = _volume;
            }
        }

        /// <summary>
        /// When false, cinematic time-scale tracks do not pitch-shift this player's audio
        /// (standalone Fun Media Player). Default true matches in-world cinematic clips.
        /// </summary>
        public bool AffectedByTimeTracks
        {
            get => _audioChannel?.AffectedByTimeTracks ?? _affectedByTimeTracks;
            set
            {
                _affectedByTimeTracks = value;
                if (_audioChannel != null)
                    _audioChannel.AffectedByTimeTracks = value;
            }
        }

        public Tex2D? TexY => _texY;
        public Tex2D? TexU => _texU;
        public Tex2D? TexV => _texV;

        public DescriptorSet CachedDescriptorSet { get; set; }
        public ulong LastViewY { get; set; }
        public ulong LastViewU { get; set; }
        public ulong LastViewV { get; set; }

        // FFmpeg Core
        private AVFormatContext* _pFormatContext;
        private AVCodecContext* _pVideoCodecContext;
        private AVCodecContext* _pAudioCodecContext;
        private SwrContext* _pSwrContext;
        private Tex2D? _texY, _texU, _texV;
        private int _videoStreamIndex = -1;
        private int _audioStreamIndex = -1;

        // Sync and Timing
        private double _videoTimeBase;
        private double _audioTimeBase;
        private Stopwatch _masterClock = new Stopwatch();
        private double _startTimePts = 0;
        private double _currentPts = 0;

        // Threads and Queues
        private Thread? _decodeThread;
        private bool _shouldStop = false;
        private struct YuvPacket { public byte[] Y; public byte[] U; public byte[] V; public double Pts; }
        private ConcurrentQueue<YuvPacket> _videoFrameQueue = new ConcurrentQueue<YuvPacket>();
        private readonly ConcurrentQueue<byte[]> _audioPcmQueue = new ConcurrentQueue<byte[]>();
        private readonly ConcurrentBag<byte[]> _poolY = new();
        private readonly ConcurrentBag<byte[]> _poolU = new();
        private readonly ConcurrentBag<byte[]> _poolV = new();
        private readonly ConcurrentBag<byte[]> _poolPcm = new();
        private const int MAX_QUEUE_SIZE = 45;
        private const int MAX_AUDIO_QUEUE = 64;
        private const int MIN_VIDEO_PREBUFFER = 10;
        private bool _firstFrameUploaded = false;
        private bool _playbackArmed = false;
        /// <summary>Set by decode thread at loop seek; Update snaps the presentation clock when the first new frame arrives.</summary>
        private volatile bool _loopResyncPending = false;
        private int _planeYSize;
        private int _planeUvSize;

        // Persistent staging — avoid alloc + WaitIdle per plane per frame
        private VulkanBuffer? _stagingY;
        private VulkanBuffer? _stagingU;
        private VulkanBuffer? _stagingV;

        // Audio System
        private StreamChannel? _audioChannel;
        private const int AUDIO_SAMPLE_RATE = 44100;

        // Vulkan Rendering Resources (pipeline/layout/pool/VBO are process-shared; set is per player)
        private VulkanDescriptorSetLayout? _videoDescriptorSetLayout;
        private VulkanPipeline? _videoPipeline;
        private VulkanDescriptorPool? _videoDescriptorPool;
        private VulkanBuffer? _vbo;
        private bool _ownsDescriptorSet;

        /// <summary>
        /// Shared YUV draw state — creating a graphics pipeline per <see cref="Open"/> was the
        /// dominant open-time cost after FFmpeg probe.
        /// Pipelines are cached per raster sample count so GUI MSAA passes can draw video too.
        /// </summary>
        private static class VideoGpuShared
        {
            private static readonly object Gate = new();
            private static VulkanDescriptorSetLayout? Layout;
            private static VulkanDescriptorPool? Pool;
            private static readonly Dictionary<int, VulkanPipeline> Pipelines = new();
            private static VulkanBuffer? Vbo;
            private static Format PipelineFormat;
            private static Draw.VulkanRTContext? Context;

            public static bool TryAcquire(
                out VulkanPipeline pipeline,
                out VulkanDescriptorSetLayout layout,
                out VulkanDescriptorPool pool,
                out VulkanBuffer vbo,
                out DescriptorSet descriptorSet)
            {
                pipeline = null!;
                layout = null!;
                pool = null!;
                vbo = null!;
                descriptorSet = default;

                if (!EnsureShared(sampleCount: 1))
                    return false;

                lock (Gate)
                {
                    if (!Pipelines.TryGetValue(1, out var pipe) || pipe == null || Layout == null || Pool == null || Vbo == null)
                        return false;

                    pipeline = pipe;
                    layout = Layout;
                    pool = Pool;
                    vbo = Vbo;
                    descriptorSet = pool.Allocate(layout.Handle);
                    return descriptorSet.Handle != 0;
                }
            }

            /// <summary>YUV pipeline matching the active Draw2D color target sample count (1 or GUI MSAA).</summary>
            public static VulkanPipeline? GetPipelineForSamples(int sampleCount)
            {
                int samples = Math.Max(1, sampleCount);
                if (!EnsureShared(samples))
                    return null;
                lock (Gate)
                    return Pipelines.TryGetValue(samples, out var pipe) ? pipe : null;
            }

            private static bool EnsureShared(int sampleCount)
            {
                var ctx = VulkanEngine.Context;
                if (ctx == null || VulkanEngine.Swapchain == null)
                    return false;

                Format format = VulkanEngine.Swapchain.ImageFormat;
                int samples = Math.Max(1, sampleCount);

                lock (Gate)
                {
                    if (Layout == null
                        || Pool == null
                        || Vbo == null
                        || Context != ctx
                        || PipelineFormat != format)
                    {
                        foreach (var kv in Pipelines)
                        {
                            try { kv.Value.Dispose(); } catch { /* ignore */ }
                        }
                        Pipelines.Clear();
                        try { Layout?.Dispose(); } catch { /* ignore */ }
                        try { Pool?.Dispose(); } catch { /* ignore */ }
                        try { Vbo?.Dispose(); } catch { /* ignore */ }
                        Layout = null;
                        Pool = null;
                        Vbo = null;

                        Layout = new VulkanDescriptorSetLayout(ctx, 3);
                        // 32 concurrent players; 3 Y/U/V samplers each.
                        Pool = new VulkanDescriptorPool(ctx, maxSets: 32, descriptorsPerSet: 3);

                        Vbo = new VulkanBuffer(
                            ctx.Vk, ctx.Device, ctx.PhysicalDevice,
                            (ulong)(6 * sizeof(Draw2DVertexLegacy)),
                            BufferUsageFlags.VertexBufferBit,
                            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

                        Context = ctx;
                        PipelineFormat = format;
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[GameVideo] Shared YUV resources ready.");
                    }

                    if (!Pipelines.ContainsKey(samples))
                    {
                        byte[] vertCode = VulkanShaderCompiler.LoadShaderBytes("default.vert.spv");
                        byte[] videoFragCode = VulkanShaderCompiler.LoadShaderBytes("video_yuv.frag.spv");
                        var videoLayouts = new[] { Layout!.Handle };
                        var sampleFlags = Virtual3D.Graphics.Vulkan.VulkanConversions.ToVkSampleCount(samples);
                        Pipelines[samples] = new VulkanPipeline(
                            ctx, vertCode, videoFragCode, videoLayouts, format, true,
                            BlendFactor.SrcAlpha, BlendFactor.OneMinusSrcAlpha, BlendOp.Add,
                            pushConstants: null,
                            rasterizationSamples: sampleFlags);
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[GameVideo] YUV pipeline ready ({samples}× samples).");
                    }

                    return Pipelines.ContainsKey(samples);
                }
            }

            public static void ReleaseDescriptorSet(DescriptorSet set)
            {
                if (set.Handle == 0)
                    return;

                lock (Gate)
                {
                    Pool?.Free(set);
                }
            }
        }

        // In-memory / VFS open (custom AVIO)
        private byte[]? _memorySource;
        private long _memoryPosition;
        private bool _ownsCustomAvio;
        private AVIOContext* _avioContext;
        private avio_alloc_context_read_packet? _avioReadPacket;
        private avio_alloc_context_seek? _avioSeek;

        public GameVideo(string path)
        {
            Path = path;
            SetupFFmpeg();
        }

        /// <summary>
        /// Opens from a loose file if present; otherwise loads the path through
        /// <see cref="ResourceManager.LoadVFileData"/> (disk or packed VFS) and feeds FFmpeg via AVIO.
        /// </summary>
        public bool Open()
        {
            if (!string.IsNullOrWhiteSpace(Path) && File.Exists(Path))
                return OpenFromFile(Path);

            // Absolute GetPath misses that don't exist — try as project/VFS-relative key.
            string vfsKey = Path;
            if (System.IO.Path.IsPathRooted(Path))
                vfsKey = ResourceManager.NormalizePath(Path);

            byte[]? data = ResourceManager.LoadVFileData(vfsKey);
            if (data == null && !string.Equals(vfsKey, Path, StringComparison.OrdinalIgnoreCase))
                data = ResourceManager.LoadVFileData(Path);

            if (data == null || data.Length == 0)
            {
                Console.WriteLine($"[GameVideo] Failed to open (file/VFS missing): {Path}");
                return false;
            }

            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[GameVideo] Opening from memory ({data.Length} bytes): {Path}");
            return OpenFromMemory(data, displayName: Path);
        }

        public bool OpenFromMemory(byte[] data, string? displayName = null)
        {
            if (data == null || data.Length == 0)
                return false;

            if (!string.IsNullOrWhiteSpace(displayName))
                Path = displayName;

            _memorySource = data;
            _memoryPosition = 0;

            const int ioBufferSize = 64 * 1024;
            byte* ioBuffer = (byte*)ffmpeg.av_malloc((ulong)ioBufferSize);
            if (ioBuffer == null)
            {
                Console.WriteLine("[GameVideo] av_malloc failed for AVIO buffer.");
                return false;
            }

            _avioReadPacket = AvioReadPacket;
            _avioSeek = AvioSeek;

            AVIOContext* avio = ffmpeg.avio_alloc_context(
                ioBuffer,
                ioBufferSize,
                0,
                null,
                _avioReadPacket,
                null,
                _avioSeek);

            if (avio == null)
            {
                ffmpeg.av_free(ioBuffer);
                Console.WriteLine("[GameVideo] avio_alloc_context failed.");
                return false;
            }

            _avioContext = avio;
            _ownsCustomAvio = true;

            AVFormatContext* pFormatContext = ffmpeg.avformat_alloc_context();
            if (pFormatContext == null)
            {
                FreeCustomAvio();
                return false;
            }

            pFormatContext->pb = avio;
            pFormatContext->flags |= ffmpeg.AVFMT_FLAG_CUSTOM_IO;

            if (ffmpeg.avformat_open_input(&pFormatContext, displayName ?? "memory", null, null) < 0)
            {
                Console.WriteLine($"[GameVideo] Failed to open memory input: {Path}");
                // open_input failed — free format context without touching our AVIO twice
                pFormatContext->pb = null;
                ffmpeg.avformat_free_context(pFormatContext);
                FreeCustomAvio();
                return false;
            }

            _pFormatContext = pFormatContext;
            return FinishOpenAfterFormatContext();
        }

        private bool OpenFromFile(string filePath)
        {
            var pFormatContext = _pFormatContext;
            if (ffmpeg.avformat_open_input(&pFormatContext, filePath, null, null) < 0)
            {
                Console.WriteLine($"[GameVideo] Failed to open: {filePath}");
                return false;
            }
            _pFormatContext = pFormatContext;
            return FinishOpenAfterFormatContext();
        }

        private int AvioReadPacket(void* opaque, byte* buf, int bufSize)
        {
            if (_memorySource == null || bufSize <= 0)
                return ffmpeg.AVERROR_EOF;

            long remaining = _memorySource.Length - _memoryPosition;
            if (remaining <= 0)
                return ffmpeg.AVERROR_EOF;

            int toCopy = (int)Math.Min(bufSize, remaining);
            Marshal.Copy(_memorySource, (int)_memoryPosition, (IntPtr)buf, toCopy);
            _memoryPosition += toCopy;
            return toCopy;
        }

        private long AvioSeek(void* opaque, long offset, int whence)
        {
            if (_memorySource == null)
                return -1;

            if (whence == ffmpeg.AVSEEK_SIZE)
                return _memorySource.Length;

            long newPos = whence switch
            {
                0 => offset, // SEEK_SET
                1 => _memoryPosition + offset, // SEEK_CUR
                2 => _memorySource.Length + offset, // SEEK_END
                _ => -1
            };

            if (newPos < 0 || newPos > _memorySource.Length)
                return -1;

            _memoryPosition = newPos;
            return _memoryPosition;
        }

        private void FreeCustomAvio()
        {
            if (!_ownsCustomAvio || _avioContext == null)
                return;

            // avio_context_free frees the internal buffer allocated with av_malloc.
            var avio = _avioContext;
            ffmpeg.avio_context_free(&avio);
            _avioContext = null;
            _ownsCustomAvio = false;
            _avioReadPacket = null;
            _avioSeek = null;
        }

        private bool FinishOpenAfterFormatContext()
        {
            // Faster probe: game/UI clips are short, well-formed MP4s. Defaults (5MB / 5s) dominate open time.
            _pFormatContext->probesize = 256 * 1024;
            _pFormatContext->max_analyze_duration = 500_000; // 0.5s in AV_TIME_BASE units

            // Skip demux/analyze work for streams we will never play.
            if (!EnableAudio)
            {
                for (uint i = 0; i < _pFormatContext->nb_streams; i++)
                {
                    if (_pFormatContext->streams[i]->codecpar->codec_type == AVMediaType.AVMEDIA_TYPE_AUDIO)
                        _pFormatContext->streams[i]->discard = AVDiscard.AVDISCARD_ALL;
                }
            }

            if (ffmpeg.avformat_find_stream_info(_pFormatContext, null) < 0)
            {
                Console.WriteLine("[GameVideo] Could not find stream info.");
                return false;
            }

            // 1. Find Streams
            _videoStreamIndex = -1;
            _audioStreamIndex = -1;
            for (int i = 0; i < _pFormatContext->nb_streams; i++)
            {
                var type = _pFormatContext->streams[i]->codecpar->codec_type;
                if (_videoStreamIndex < 0 && type == AVMediaType.AVMEDIA_TYPE_VIDEO)
                    _videoStreamIndex = i;
                else if (EnableAudio
                    && _audioStreamIndex < 0
                    && type == AVMediaType.AVMEDIA_TYPE_AUDIO)
                    _audioStreamIndex = i;
            }

            if (_videoStreamIndex == -1) return false;
            if (!EnableAudio)
                _audioStreamIndex = -1;

            // 2. Setup Video Decoder
            var vStream = _pFormatContext->streams[_videoStreamIndex];
            var pVideoCodec = ffmpeg.avcodec_find_decoder(vStream->codecpar->codec_id);
            if (pVideoCodec == null) return false;

            _pVideoCodecContext = ffmpeg.avcodec_alloc_context3(pVideoCodec);
            ffmpeg.avcodec_parameters_to_context(_pVideoCodecContext, vStream->codecpar);
            // Let FFmpeg pick a decode thread count (slice/frame threads where supported).
            _pVideoCodecContext->thread_count = 0;
            if (ffmpeg.avcodec_open2(_pVideoCodecContext, pVideoCodec, null) < 0) return false;

            _videoTimeBase = ffmpeg.av_q2d(vStream->time_base);

            // Duration from container (fallback: stream duration).
            DurationSeconds = 0.0;
            if (_pFormatContext->duration > 0)
                DurationSeconds = _pFormatContext->duration / (double)ffmpeg.AV_TIME_BASE;
            else if (vStream->duration > 0)
                DurationSeconds = vStream->duration * _videoTimeBase;
            if (DurationSeconds < 0.01)
                DurationSeconds = 1.0;

            int w = _pVideoCodecContext->width;
            int h = _pVideoCodecContext->height;
            if (w < 1 || h < 1) return false;

            FrameWidth = w;
            FrameHeight = h;
            _planeYSize = w * h;
            _planeUvSize = (w / 2) * (h / 2);
            _texY = new Tex2D(w, h, null) { GenerateMipmaps = false };
            _texU = new Tex2D(w / 2, h / 2, null) { GenerateMipmaps = false };
            _texV = new Tex2D(w / 2, h / 2, null) { GenerateMipmaps = false };

            // 3. Setup Audio Decoder (if present)
            if (_audioStreamIndex != -1)
            {
                var aStream = _pFormatContext->streams[_audioStreamIndex];
                var pAudioCodec = ffmpeg.avcodec_find_decoder(aStream->codecpar->codec_id);
                _pAudioCodecContext = ffmpeg.avcodec_alloc_context3(pAudioCodec);
                ffmpeg.avcodec_parameters_to_context(_pAudioCodecContext, aStream->codecpar);
                _pAudioCodecContext->thread_count = 0;
                ffmpeg.avcodec_open2(_pAudioCodecContext, pAudioCodec, null);

                _audioTimeBase = ffmpeg.av_q2d(aStream->time_base);
                // Extra OpenAL buffers so the decode thread never has to block on audio.
                _audioChannel = new StreamChannel(12);
                _audioChannel.Volume = _volume;
                _audioChannel.AffectedByTimeTracks = _affectedByTimeTracks;

                // Setup Audio Resampler (Modern FFmpeg 7/8 API)
                AVChannelLayout outLayout;
                ffmpeg.av_channel_layout_default(&outLayout, 2);

                SwrContext* pSwrContext = null;
                int ret = ffmpeg.swr_alloc_set_opts2(
                    &pSwrContext,
                    &outLayout, AVSampleFormat.AV_SAMPLE_FMT_S16, AUDIO_SAMPLE_RATE,
                    &_pAudioCodecContext->ch_layout, _pAudioCodecContext->sample_fmt, _pAudioCodecContext->sample_rate,
                    0, null);

                if (ret < 0)
                {
                    Console.WriteLine($"[GameVideo] Failed to initialize SwrContext: {ret}");
                }
                else
                {
                    _pSwrContext = pSwrContext;
                    ffmpeg.swr_init(_pSwrContext);
                }

                ffmpeg.av_channel_layout_uninit(&outLayout);
            }

            // Shared pipeline/layout/pool/VBO — only descriptor set is owned by this player.
            try
            {
                if (!VideoGpuShared.TryAcquire(
                        out var pipeline,
                        out var layout,
                        out var pool,
                        out var vbo,
                        out DescriptorSet descSet))
                {
                    Console.WriteLine("[GameVideo] ERROR: VulkanEngine not initialized — video requires the Vulkan backend.");
                    return false;
                }

                _videoPipeline = pipeline;
                _videoDescriptorSetLayout = layout;
                _videoDescriptorPool = pool;
                _vbo = vbo;
                CachedDescriptorSet = descSet;
                _ownsDescriptorSet = descSet.Handle != 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GameVideo] ERROR initializing Vulkan resources for video: {ex.Message}\n{ex.StackTrace}");
                return false;
            }

            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[GameVideo] Opened: {Path} ({w}x{h})");
            return true;
        }

        public void Play()
        {
            if (IsPlaying) return;
            if (_pFormatContext == null) return;
            IsPlaying = true;
            HasEnded = false;
            _shouldStop = false;
            _playbackArmed = false;
            _loopResyncPending = false;
            _firstFrameUploaded = false;
            _masterClock.Reset();
            
            _decodeThread = new Thread(DecodeLoop);
            _decodeThread.IsBackground = true;
            _decodeThread.Name = "GameVideo.Decode";
            _decodeThread.Start();
        }

        /// <summary>
        /// Seek to <paramref name="seconds"/>. When <paramref name="resumePlayback"/> is true,
        /// restarts the decode thread from that point; otherwise presents a still frame.
        /// </summary>
        public void Seek(double seconds, bool resumePlayback = false)
        {
            if (_pFormatContext == null) return;

            seconds = Math.Clamp(seconds, 0.0, Math.Max(0.0, DurationSeconds - 0.01));

            Stop();

            long ts = (long)(seconds / _videoTimeBase);
            if (_videoStreamIndex >= 0 && _videoTimeBase > 1e-9)
                ffmpeg.av_seek_frame(_pFormatContext, _videoStreamIndex, ts, ffmpeg.AVSEEK_FLAG_BACKWARD);
            else
                ffmpeg.av_seek_frame(_pFormatContext, -1, (long)(seconds * ffmpeg.AV_TIME_BASE), ffmpeg.AVSEEK_FLAG_BACKWARD);

            if (_pVideoCodecContext != null)
                ffmpeg.avcodec_flush_buffers(_pVideoCodecContext);
            if (_pAudioCodecContext != null)
                ffmpeg.avcodec_flush_buffers(_pAudioCodecContext);

            _startTimePts = seconds;
            _currentPts = seconds;
            HasEnded = false;
            _firstFrameUploaded = false;
            _playbackArmed = false;
            _loopResyncPending = false;

            if (resumePlayback)
                Play();
            else
                DecodeAndPresentOneFrame();
        }

        /// <summary>Stop continuous playback but keep the last uploaded frame for drawing.</summary>
        public void Pause()
        {
            if (!IsPlaying) return;
            _shouldStop = true;
            _decodeThread?.Join();
            _decodeThread = null;
            _masterClock.Stop();
            IsPlaying = false;
            _playbackArmed = false;
            _audioChannel?.Pause();
        }

        /// <summary>Probe container duration without creating a full player (file or VFS bytes).</summary>
        public static double ProbeDurationSeconds(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return 1.0;
            SetupFFmpeg();

            string openPath = path;
            byte[]? memory = null;
            if (!File.Exists(path))
            {
                string vfsKey = System.IO.Path.IsPathRooted(path)
                    ? ResourceManager.NormalizePath(path)
                    : path;
                memory = ResourceManager.LoadVFileData(vfsKey);
                if (memory == null || memory.Length == 0)
                    return 1.0;
            }

            AVFormatContext* fmt = null;
            AVIOContext* avio = null;
            byte* ioBuffer = null;
            // Keep delegates alive for the probe duration.
            avio_alloc_context_read_packet? read = null;
            avio_alloc_context_seek? seek = null;
            long memPos = 0;

            try
            {
                if (memory != null)
                {
                    const int ioBufferSize = 64 * 1024;
                    ioBuffer = (byte*)ffmpeg.av_malloc((ulong)ioBufferSize);
                    read = (void* opaque, byte* buf, int bufSize) =>
                    {
                        long remaining = memory.Length - memPos;
                        if (remaining <= 0) return ffmpeg.AVERROR_EOF;
                        int toCopy = (int)Math.Min(bufSize, remaining);
                        Marshal.Copy(memory, (int)memPos, (IntPtr)buf, toCopy);
                        memPos += toCopy;
                        return toCopy;
                    };
                    seek = (void* opaque, long offset, int whence) =>
                    {
                        if (whence == ffmpeg.AVSEEK_SIZE) return memory.Length;
                        long newPos = whence switch
                        {
                            0 => offset,
                            1 => memPos + offset,
                            2 => memory.Length + offset,
                            _ => -1
                        };
                        if (newPos < 0 || newPos > memory.Length) return -1;
                        memPos = newPos;
                        return memPos;
                    };

                    avio = ffmpeg.avio_alloc_context(ioBuffer, ioBufferSize, 0, null, read, null, seek);
                    if (avio == null) return 1.0;

                    fmt = ffmpeg.avformat_alloc_context();
                    fmt->pb = avio;
                    fmt->flags |= ffmpeg.AVFMT_FLAG_CUSTOM_IO;
                    openPath = "memory";
                    if (ffmpeg.avformat_open_input(&fmt, openPath, null, null) < 0)
                        return 1.0;
                }
                else if (ffmpeg.avformat_open_input(&fmt, openPath, null, null) < 0)
                {
                    return 1.0;
                }

                if (ffmpeg.avformat_find_stream_info(fmt, null) < 0)
                    return 1.0;

                double dur = 0.0;
                if (fmt->duration > 0)
                    dur = fmt->duration / (double)ffmpeg.AV_TIME_BASE;
                else
                {
                    for (uint i = 0; i < fmt->nb_streams; i++)
                    {
                        var st = fmt->streams[i];
                        if (st->codecpar->codec_type != AVMediaType.AVMEDIA_TYPE_VIDEO)
                            continue;
                        if (st->duration > 0)
                        {
                            dur = st->duration * ffmpeg.av_q2d(st->time_base);
                            break;
                        }
                    }
                }
                return dur > 0.01 ? dur : 1.0;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GameVideo] ProbeDuration failed: {ex.Message}");
                return 1.0;
            }
            finally
            {
                if (fmt != null)
                {
                    if (avio != null)
                        fmt->pb = null;
                    ffmpeg.avformat_close_input(&fmt);
                }
                if (avio != null)
                    ffmpeg.avio_context_free(&avio);
                // Prevent GC of callbacks while native code might still hold them during free.
                GC.KeepAlive(read);
                GC.KeepAlive(seek);
            }
        }

        /// <summary>Decode a single frame at the current demux position and upload it (for scrub / stills).</summary>
        private void DecodeAndPresentOneFrame()
        {
            if (_pFormatContext == null || _pVideoCodecContext == null) return;

            var pPacket = ffmpeg.av_packet_alloc();
            var pFrame = ffmpeg.av_frame_alloc();
            try
            {
                int safety = 0;
                while (safety++ < 200)
                {
                    if (ffmpeg.av_read_frame(_pFormatContext, pPacket) < 0)
                        break;

                    if (pPacket->stream_index != _videoStreamIndex)
                    {
                        ffmpeg.av_packet_unref(pPacket);
                        continue;
                    }

                    if (ffmpeg.avcodec_send_packet(_pVideoCodecContext, pPacket) < 0)
                    {
                        ffmpeg.av_packet_unref(pPacket);
                        continue;
                    }
                    ffmpeg.av_packet_unref(pPacket);

                    if (ffmpeg.avcodec_receive_frame(_pVideoCodecContext, pFrame) >= 0)
                    {
                        int w = _pVideoCodecContext->width;
                        int h = _pVideoCodecContext->height;
                        byte[] yData = RentPlane(_poolY, _planeYSize);
                        byte[] uData = RentPlane(_poolU, _planeUvSize);
                        byte[] vData = RentPlane(_poolV, _planeUvSize);

                        for (int i = 0; i < h; i++)
                            Marshal.Copy((IntPtr)(pFrame->data[0] + i * pFrame->linesize[0]), yData, i * w, w);
                        for (int i = 0; i < h / 2; i++)
                        {
                            Marshal.Copy((IntPtr)(pFrame->data[1] + i * pFrame->linesize[1]), uData, i * (w / 2), w / 2);
                            Marshal.Copy((IntPtr)(pFrame->data[2] + i * pFrame->linesize[2]), vData, i * (w / 2), w / 2);
                        }

                        UploadYuvFrame(yData, uData, vData);
                        _poolY.Add(yData);
                        _poolU.Add(uData);
                        _poolV.Add(vData);
                        _firstFrameUploaded = true;
                        break;
                    }
                }
            }
            finally
            {
                var pf = pFrame;
                var pp = pPacket;
                ffmpeg.av_frame_free(&pf);
                ffmpeg.av_packet_free(&pp);
            }
        }

        public void Update()
        {
            // Keep draining after EOF so the last buffered frames still display.
            if (!IsPlaying && !HasEnded) return;

            // Seamless loop: keep the last uploaded frame on screen while demux seeks to 0,
            // then snap the clock as soon as the first new frame is queued (no re-prebuffer pause).
            if (_loopResyncPending && _videoFrameQueue.TryPeek(out var loopFirst))
            {
                _startTimePts = loopFirst.Pts;
                _masterClock.Restart();
                if (_audioChannel != null)
                {
                    _audioChannel.Stop();
                    _audioChannel.SetPlaybackOrigin(0f);
                }
                _loopResyncPending = false;
            }

            // Hold presentation until we have a small lead-in so demux hitch can't underrun immediately.
            if (!_playbackArmed)
            {
                bool videoReady = _videoFrameQueue.Count >= MIN_VIDEO_PREBUFFER || HasEnded;
                bool audioReady = _audioChannel == null
                    || _audioPcmQueue.Count >= 8
                    || HasEnded;
                if (!videoReady || !audioReady)
                    return;

                _playbackArmed = true;
                _masterClock.Restart();
            }

            PumpAudioToOpenAL();

            double currentTime = GetPresentationTime();

            // Present at most one frame per tick. Drop late frames without uploading them.
            YuvPacket? present = null;
            while (_videoFrameQueue.TryPeek(out var packet))
            {
                bool due = !_firstFrameUploaded || packet.Pts <= currentTime;
                if (!due)
                    break;

                if (!_videoFrameQueue.TryDequeue(out packet))
                    break;

                if (present.HasValue)
                    ReturnPacket(present.Value);
                present = packet;
            }

            // Rate cap: skip the upload when the candidate is too close to the last presented frame.
            // A PTS that jumps backwards (loop restart) always presents.
            if (present.HasValue && _firstFrameUploaded && MaxPresentFps > 0.0)
            {
                double minInterval = 1.0 / MaxPresentFps;
                double sinceLast = present.Value.Pts - _lastPresentedPts;
                if (sinceLast >= 0.0 && sinceLast < minInterval - 1e-4)
                {
                    ReturnPacket(present.Value);
                    present = null;
                }
            }

            if (present.HasValue)
            {
                var packet = present.Value;
                if (!_firstFrameUploaded)
                {
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[GameVideo] Uploading first frame: PTS={packet.Pts:F4}");
                    _firstFrameUploaded = true;
                }

                UploadYuvFrame(packet.Y, packet.U, packet.V);
                _lastPresentedPts = packet.Pts;
                ReturnPacket(packet);
            }

            if (HasEnded && _videoFrameQueue.IsEmpty && _audioPcmQueue.IsEmpty)
                IsPlaying = false;
        }

        /// <summary>
        /// Prefer OpenAL playback position when audio is present so video never races a wall clock
        /// while the decode thread is busy. Falls back to Stopwatch when silent / not yet started.
        /// </summary>
        private double GetPresentationTime()
        {
            if (_audioChannel != null)
            {
                _audioChannel.UpdateClock();
                // SecOffset jumps per buffer; UpdateClock accumulates finished buffers into PlaybackPosition.
                double audioSeconds = _audioChannel.PlaybackPosition;
                if (audioSeconds > 0.0 || _audioChannel.IsPlaying || _audioChannel.BuffersQueued > 0)
                    return _startTimePts + audioSeconds;
            }

            return _startTimePts + _masterClock.Elapsed.TotalSeconds;
        }

        private void PumpAudioToOpenAL()
        {
            if (_audioChannel == null) return;

            _audioChannel.UpdateClock();
            while (_audioPcmQueue.TryPeek(out var pcm))
            {
                uint bufferId = _audioChannel.GetAvailableBuffer();
                if (bufferId == 0)
                    break;

                if (!_audioPcmQueue.TryDequeue(out pcm))
                    break;

                _audioChannel.QueueData(bufferId, pcm, Silk.NET.OpenAL.BufferFormat.Stereo16, AUDIO_SAMPLE_RATE);
                if (pcm != null)
                    _poolPcm.Add(pcm);
            }
        }

        private byte[] RentPlane(ConcurrentBag<byte[]> pool, int size)
        {
            if (pool.TryTake(out var buf) && buf.Length == size)
                return buf;
            return new byte[size];
        }

        private void ReturnPacket(YuvPacket packet)
        {
            if (packet.Y != null) _poolY.Add(packet.Y);
            if (packet.U != null) _poolU.Add(packet.U);
            if (packet.V != null) _poolV.Add(packet.V);
        }

        private void EnsureStagingBuffers()
        {
            if (_stagingY != null) return;
            var ctx = VulkanEngine.Context;
            _stagingY = new VulkanBuffer(ctx.Vk, ctx.Device, ctx.PhysicalDevice, (ulong)_planeYSize,
                BufferUsageFlags.TransferSrcBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            _stagingU = new VulkanBuffer(ctx.Vk, ctx.Device, ctx.PhysicalDevice, (ulong)_planeUvSize,
                BufferUsageFlags.TransferSrcBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            _stagingV = new VulkanBuffer(ctx.Vk, ctx.Device, ctx.PhysicalDevice, (ulong)_planeUvSize,
                BufferUsageFlags.TransferSrcBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        }

        private void UploadYuvFrame(byte[] y, byte[] u, byte[] v)
        {
            // First frame creates the Vulkan images (one-time path).
            if (_texY?.VulkanTexture == null || _texU?.VulkanTexture == null || _texV?.VulkanTexture == null)
            {
                _texY!.Update(y, Format.R8Unorm);
                _texU!.Update(u, Format.R8Unorm);
                _texV!.Update(v, Format.R8Unorm);
                EnsureStagingBuffers();
                return;
            }

            EnsureStagingBuffers();

            var vkY = _texY.VulkanTexture!;
            var vkU = _texU.VulkanTexture!;
            var vkV = _texV.VulkanTexture!;

            fixed (byte* pY = y)
            fixed (byte* pU = u)
            fixed (byte* pV = v)
            {
                _stagingY!.CopyFrom(pY, (ulong)_planeYSize);
                _stagingU!.CopyFrom(pU, (ulong)_planeUvSize);
                _stagingV!.CopyFrom(pV, (ulong)_planeUvSize);
            }

            // One submit for all three planes — was previously 3× device WaitIdle.
            VulkanEngine.Transfer.ExecuteOneTimeCommand(cmd =>
            {
                vkY.RecordUploadFromStaging(cmd, _stagingY.Buffer);
                vkU.RecordUploadFromStaging(cmd, _stagingU.Buffer);
                vkV.RecordUploadFromStaging(cmd, _stagingV.Buffer);
            });
        }

        public void Render(Draw2D renderer, Vector2 position, Vector2 size)
        {
            DrawVideo(position, size, Vector4.One);
        }

        /// <summary>
        /// Draw the current frame as a UI quad in <paramref name="position"/>/<paramref name="size"/>
        /// (local control space). Always clips to the active Draw2D scissor intersected with the
        /// transformed quad AABB so docked editor panels cannot show a second "ghost" copy.
        /// </summary>
        public void DrawVideo(Vector2 position, Vector2 size, Vector4 color)
        {
            var renderer = Draw2D.Current;
            if (renderer == null || _vbo == null) return;

            // GUI MSAA: YUV is 1×-only — stamp via resolve so the menu bg stays opaque under panels.
            if (renderer.GuiMsaaActive && renderer.GuiMsaaSampleCount > 1)
            {
                if (!GuiMsaaPass.TryStampVideoBackground(renderer, () => DrawVideoRaw(renderer, position, size, color, sampleCount: 1)))
                {
                    renderer.DrawRect(position, size, new Vector4(0.04f, 0.045f, 0.06f, 1f), null, BlendMode.Solid);
                }
                return;
            }

            DrawVideoRaw(renderer, position, size, color, sampleCount: 1);
        }

        private void DrawVideoRaw(Draw2D renderer, Vector2 position, Vector2 size, Vector4 color, int sampleCount)
        {
            var videoPipeline = VideoGpuShared.GetPipelineForSamples(sampleCount) ?? _videoPipeline;
            if (videoPipeline == null) return;

            var texY = _texY;
            var texU = _texU;
            var texV = _texV;
            
            if (texY == null || texU == null || texV == null) return;

            texY.PrepareVulkanTexture();
            texU.PrepareVulkanTexture();
            texV.PrepareVulkanTexture();

            var vkY = texY.VulkanTexture;
            var vkU = texU.VulkanTexture;
            var vkV = texV.VulkanTexture;
            
            if (vkY == null || vkU == null || vkV == null) return;

            DescriptorSet descSet = CachedDescriptorSet;
            if (descSet.Handle == 0) return;

            // Update descriptors if views changed
            if (LastViewY != vkY.ImageView.Handle || 
                LastViewU != vkU.ImageView.Handle || 
                LastViewV != vkV.ImageView.Handle)
            {
                var views = new[] { vkY.ImageView, vkU.ImageView, vkV.ImageView };
                var samplers = new[] { 
                    vkY.Sampler.Handle != 0 ? vkY.Sampler : renderer.WhiteTexture.Sampler, 
                    vkU.Sampler.Handle != 0 ? vkU.Sampler : renderer.WhiteTexture.Sampler, 
                    vkV.Sampler.Handle != 0 ? vkV.Sampler : renderer.WhiteTexture.Sampler 
                };
                var layouts = new[] { vkY.PreferredLayout, vkU.PreferredLayout, vkV.PreferredLayout };
                _videoDescriptorPool!.UpdateImages(descSet, views, samplers, layouts);

                LastViewY = vkY.ImageView.Handle;
                LastViewU = vkU.ImageView.Handle;
                LastViewV = vkV.ImageView.Handle;
            }

            // Flush so pending PushScissor/PushTransform are applied to Draw2D state before we read them.
            renderer.Flush();
            renderer.EnsureInsideRenderPass();

            var cmd = renderer.ActiveCommandBuffer.Handle;
            var ctx = VulkanEngine.Context;

            uint vpW = (uint)Math.Max(1, renderer.CurrentWidth);
            uint vpH = (uint)Math.Max(1, renderer.CurrentHeight);
            var viewport = new Viewport(0, 0, vpW, vpH, 0, 1);
            ctx.Vk.CmdSetViewport(cmd, 0, 1, &viewport);

            Matrix4 transform = renderer.CurrentTransform;
            Vector4 Map(float x, float y) => new Vector4(x, y, 0.0f, 1.0f) * transform;

            float left = position.X;
            float right = position.X + size.X;
            float top = position.Y;
            float bottom = position.Y + size.Y;

            Vector4 c0 = Map(left, top);
            Vector4 c1 = Map(left, bottom);
            Vector4 c2 = Map(right, bottom);
            Vector4 c3 = Map(right, top);
            float minX = MathF.Min(MathF.Min(c0.X, c1.X), MathF.Min(c2.X, c3.X));
            float maxX = MathF.Max(MathF.Max(c0.X, c1.X), MathF.Max(c2.X, c3.X));
            float minY = MathF.Min(MathF.Min(c0.Y, c1.Y), MathF.Min(c2.Y, c3.Y));
            float maxY = MathF.Max(MathF.Max(c0.Y, c1.Y), MathF.Max(c2.Y, c3.Y));

            int qx = (int)MathF.Floor(minX);
            int qy = (int)MathF.Floor(minY);
            int qw = (int)MathF.Ceiling(maxX) - qx;
            int qh = (int)MathF.Ceiling(maxY) - qy;

            renderer.GetCurrentScissor(out int sx, out int sy, out int sw, out int sh);

            int x1 = Math.Max(sx, qx);
            int y1 = Math.Max(sy, qy);
            int x2 = Math.Min(sx + sw, qx + qw);
            int y2 = Math.Min(sy + sh, qy + qh);
            sx = Math.Clamp(x1, 0, Math.Max(0, (int)vpW));
            sy = Math.Clamp(y1, 0, Math.Max(0, (int)vpH));
            sw = Math.Clamp(x2 - x1, 0, Math.Max(0, (int)vpW - sx));
            sh = Math.Clamp(y2 - y1, 0, Math.Max(0, (int)vpH - sy));
            if (sw <= 0 || sh <= 0)
                return;

            var scissor = new Rect2D(new Offset2D(sx, sy), new Extent2D((uint)sw, (uint)sh));
            ctx.Vk.CmdSetScissor(cmd, 0, 1, &scissor);

            ctx.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, videoPipeline.Handle);

            Matrix4 proj = renderer.Projection;
            ctx.Vk.CmdPushConstants(cmd, videoPipeline.Layout, ShaderStageFlags.VertexBit, 0, 64, &proj);

            ctx.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, videoPipeline.Layout, 0, 1, &descSet, 0, null);

            Draw2DVertexLegacy* vertices = (Draw2DVertexLegacy*)_vbo.MappedData;
            
            vertices[0].Position = c0;
            vertices[0].TexCoord = new Vector2(0.0f, 0.0f);
            vertices[0].Color = color;

            vertices[1].Position = c1;
            vertices[1].TexCoord = new Vector2(0.0f, 1.0f);
            vertices[1].Color = color;

            vertices[2].Position = c2;
            vertices[2].TexCoord = new Vector2(1.0f, 1.0f);
            vertices[2].Color = color;

            vertices[3].Position = c0;
            vertices[3].TexCoord = new Vector2(0.0f, 0.0f);
            vertices[3].Color = color;

            vertices[4].Position = c2;
            vertices[4].TexCoord = new Vector2(1.0f, 1.0f);
            vertices[4].Color = color;

            vertices[5].Position = c3;
            vertices[5].TexCoord = new Vector2(1.0f, 0.0f);
            vertices[5].Color = color;

            var vboHandle = _vbo.Buffer;
            ulong offset = 0;
            ctx.Vk.CmdBindVertexBuffers(cmd, 0, 1, &vboHandle, &offset);
            ctx.Vk.CmdDraw(cmd, 6, 1, 0, 0);

            renderer.ForceStateReset();
        }

        private void DecodeLoop()
        {
            var pPacket = ffmpeg.av_packet_alloc();
            var pFrame = ffmpeg.av_frame_alloc();
            
            bool clockSeeded = false;
            while (!_shouldStop)
            {
                // Back-pressure without blocking on OpenAL — that used to stall demux on a
                // fixed audio-buffer period (~0.5s) and freeze video on the same cadence.
                bool videoFull = _videoFrameQueue.Count >= MAX_QUEUE_SIZE;
                bool audioFull = _audioChannel != null && _audioPcmQueue.Count >= MAX_AUDIO_QUEUE;
                if (videoFull || audioFull)
                {
                    Thread.Sleep(1);
                    continue;
                }

                if (ffmpeg.av_read_frame(_pFormatContext, pPacket) < 0)
                {
                    if (IsLooping)
                    {
                        // Drop end-of-clip backlog so Update does not wait on stale high-PTS frames.
                        ClearQueuedFrames();
                        ClearQueuedAudio();

                        // Seek to the first video keyframe (frame 0).
                        if (_videoStreamIndex >= 0 && _videoTimeBase > 1e-9)
                            ffmpeg.av_seek_frame(_pFormatContext, _videoStreamIndex, 0, ffmpeg.AVSEEK_FLAG_BACKWARD);
                        else
                            ffmpeg.av_seek_frame(_pFormatContext, -1, 0, ffmpeg.AVSEEK_FLAG_BACKWARD);

                        ffmpeg.avcodec_flush_buffers(_pVideoCodecContext);
                        if (_pAudioCodecContext != null)
                            ffmpeg.avcodec_flush_buffers(_pAudioCodecContext);

                        clockSeeded = false;
                        // Keep _playbackArmed so we do not freeze waiting for a full re-prebuffer.
                        // Update snaps the presentation clock when the first post-seek frame arrives.
                        _loopResyncPending = true;
                        continue;
                    }
                    HasEnded = true;
                    break;
                }

                if (pPacket->stream_index == _videoStreamIndex)
                {
                    if (ffmpeg.avcodec_send_packet(_pVideoCodecContext, pPacket) >= 0)
                    {
                        while (ffmpeg.avcodec_receive_frame(_pVideoCodecContext, pFrame) >= 0)
                        {
                            double pts = pFrame->best_effort_timestamp * _videoTimeBase;
                            if (pFrame->best_effort_timestamp == ffmpeg.AV_NOPTS_VALUE)
                                pts = 0;

                            if (!clockSeeded)
                            {
                                _startTimePts = pts;
                                clockSeeded = true;
                            }
                            
                            int w = _pVideoCodecContext->width;
                            int h = _pVideoCodecContext->height;

                            byte[] yData = RentPlane(_poolY, _planeYSize);
                            byte[] uData = RentPlane(_poolU, _planeUvSize);
                            byte[] vData = RentPlane(_poolV, _planeUvSize);

                            for (int i = 0; i < h; i++)
                                Marshal.Copy((IntPtr)(pFrame->data[0] + i * pFrame->linesize[0]), yData, i * w, w);

                            for (int i = 0; i < h / 2; i++)
                            {
                                Marshal.Copy((IntPtr)(pFrame->data[1] + i * pFrame->linesize[1]), uData, i * (w / 2), w / 2);
                                Marshal.Copy((IntPtr)(pFrame->data[2] + i * pFrame->linesize[2]), vData, i * (w / 2), w / 2);
                            }

                            _videoFrameQueue.Enqueue(new YuvPacket { Y = yData, U = uData, V = vData, Pts = pts });
                        }
                    }
                }
                else if (pPacket->stream_index == _audioStreamIndex && _audioChannel != null && _pSwrContext != null)
                {
                    if (ffmpeg.avcodec_send_packet(_pAudioCodecContext, pPacket) >= 0)
                    {
                        while (ffmpeg.avcodec_receive_frame(_pAudioCodecContext, pFrame) >= 0)
                        {
                            int outSamples = ffmpeg.swr_get_out_samples(_pSwrContext, pFrame->nb_samples);
                            if (outSamples <= 0 || pFrame->nb_samples <= 0)
                                continue;

                            byte* outBuffer;
                            ffmpeg.av_samples_alloc(&outBuffer, null, 2, outSamples, AVSampleFormat.AV_SAMPLE_FMT_S16, 0);

                            int convertedSamples = ffmpeg.swr_convert(
                                _pSwrContext, &outBuffer, outSamples, (byte**)&pFrame->data, pFrame->nb_samples);

                            if (convertedSamples > 0)
                            {
                                int bufferSize = convertedSamples * 2 * 2; // stereo S16
                                byte[] managedAudio = RentPlane(_poolPcm, bufferSize);
                                if (managedAudio.Length != bufferSize)
                                {
                                    // RentPlane only returns exact size or new — if pool had wrong size, replace.
                                    managedAudio = new byte[bufferSize];
                                }
                                Marshal.Copy((IntPtr)outBuffer, managedAudio, 0, bufferSize);
                                _audioPcmQueue.Enqueue(managedAudio);
                            }

                            ffmpeg.av_free(outBuffer);
                        }
                    }
                }

                ffmpeg.av_packet_unref(pPacket);
            }

            ffmpeg.av_frame_free(&pFrame);
            ffmpeg.av_packet_free(&pPacket);

            // Natural EOF (non-loop): mark ended; Update() keeps draining until the queue is empty.
            if (!_shouldStop)
                HasEnded = true;
        }

        public void Stop()
        {
            _shouldStop = true;
            _decodeThread?.Join();
            _masterClock.Stop();
            IsPlaying = false;
            _playbackArmed = false;
            _loopResyncPending = false;

            ClearQueuedFrames();
            ClearQueuedAudio();
            _audioChannel?.Stop();
        }

        private void ClearQueuedFrames()
        {
            while (_videoFrameQueue.TryDequeue(out var packet))
                ReturnPacket(packet);
        }

        private void ClearQueuedAudio()
        {
            while (_audioPcmQueue.TryDequeue(out var pcm))
            {
                if (pcm != null)
                    _poolPcm.Add(pcm);
            }
        }

        public void Dispose()
        {
            Stop();

            if (_pSwrContext != null)
            {
                var pSwr = _pSwrContext;
                ffmpeg.swr_free(&pSwr);
                _pSwrContext = null;
            }

            var pVideoCodecContext = _pVideoCodecContext;
            ffmpeg.avcodec_free_context(&pVideoCodecContext);
            _pVideoCodecContext = null;

            var pAudioCodecContext = _pAudioCodecContext;
            ffmpeg.avcodec_free_context(&pAudioCodecContext);
            _pAudioCodecContext = null;

            if (_pFormatContext != null && _ownsCustomAvio)
            {
                // Prevent avformat_close_input from freeing our AVIO; we own it.
                _pFormatContext->pb = null;
            }

            var pFormatContext = _pFormatContext;
            ffmpeg.avformat_close_input(&pFormatContext);
            _pFormatContext = null;

            FreeCustomAvio();
            _memorySource = null;

            while (_poolY.TryTake(out _)) { }
            while (_poolU.TryTake(out _)) { }
            while (_poolV.TryTake(out _)) { }
            while (_poolPcm.TryTake(out _)) { }

            if (_ownsDescriptorSet)
            {
                VideoGpuShared.ReleaseDescriptorSet(CachedDescriptorSet);
                CachedDescriptorSet = default;
                _ownsDescriptorSet = false;
            }

            // Pipeline / layout / pool / VBO are shared — do not dispose them per player.
            _videoPipeline = null;
            _videoDescriptorSetLayout = null;
            _videoDescriptorPool = null;
            _vbo = null;

            _stagingY?.Dispose();
            _stagingU?.Dispose();
            _stagingV?.Dispose();
            _stagingY = _stagingU = _stagingV = null;

            _audioChannel?.Dispose();
            VideoTexture?.Dispose();
            _texY?.Dispose();
            _texU?.Dispose();
            _texV?.Dispose();
            _texY = _texU = _texV = null;
            LastViewY = LastViewU = LastViewV = 0;
        }
    }
}
