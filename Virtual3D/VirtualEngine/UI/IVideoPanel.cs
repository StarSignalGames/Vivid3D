using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.Video;

namespace Virtual3D.UI
{
    /// <summary>
    /// Full-rect video backdrop using <see cref="GameVideo"/> (FFmpeg decode + Vulkan YUV draw).
    /// Supports silent playback via <see cref="EnableAudio"/> = false.
    /// Use <see cref="Warm"/> / <see cref="PumpWarms"/> to open ahead of first show (avoids UI hitch).
    /// </summary>
    public class IVideoPanel : UIControl
    {
        public override Vector2 DefaultSize => new Vector2(256, 144);

        private sealed class WarmEntry
        {
            public required GameVideo Video;
            public required string Key;
            public bool Ready;
            public bool InUse;
        }

        private static readonly object WarmGate = new();
        private static readonly Dictionary<string, WarmEntry> Warms =
            new(StringComparer.OrdinalIgnoreCase);

        private string _videoPath = "";
        private GameVideo? _video;
        private bool _openAttempted;
        private bool _fromWarmCache;
        private bool _enableAudio = true;
        private bool _isLooping = true;
        private float _volume = 1f;
        private bool _autoPlay = true;

        public IVideoPanel()
        {
            CanBeEdited = true;
            AcceptsChildren = false;
            Size = DefaultSize;
            IsVisible = true;
            IsEnabled = true;
            BackgroundColor = Vector4.Zero;
        }

        /// <summary>Cosmetic backdrop — does not steal mouse hits from UI above.</summary>
        public override bool IsCosmeticBackdrop => true;

        [ShowInEditor]
        [Category("Video")]
        [DisplayName("Video Path")]
        [Description("Project-relative or absolute path to a video file (mp4, etc.).")]
        public string VideoPath
        {
            get => _videoPath;
            set
            {
                string next = value ?? "";
                if (string.Equals(_videoPath, next, StringComparison.OrdinalIgnoreCase))
                    return;
                ReleaseCurrentVideo();
                _videoPath = next;
                _openAttempted = false;
            }
        }

        [ShowInEditor]
        [Category("Video")]
        [DisplayName("Enable Audio")]
        [Description("When false, decode video only (no OpenAL). Set before the path is opened.")]
        public bool EnableAudio
        {
            get => _enableAudio;
            set
            {
                if (_enableAudio == value) return;
                _enableAudio = value;
                if (_video != null)
                {
                    ReleaseCurrentVideo();
                    _openAttempted = false;
                }
            }
        }

        [ShowInEditor]
        [Category("Video")]
        [Range(0f, 1f)]
        public float Volume
        {
            get => _volume;
            set
            {
                _volume = Math.Clamp(value, 0f, 1f);
                if (_video != null)
                    _video.Volume = _volume;
            }
        }

        [ShowInEditor]
        [Category("Video")]
        public bool IsLooping
        {
            get => _isLooping;
            set
            {
                _isLooping = value;
                if (_video != null)
                    _video.IsLooping = value;
            }
        }

        [ShowInEditor]
        [Category("Video")]
        [DisplayName("Auto Play")]
        public bool AutoPlay
        {
            get => _autoPlay;
            set => _autoPlay = value;
        }

        private double _maxPresentFps = 30.0;

        /// <summary>
        /// Cap on video frame uploads per second. Backdrops default to 30 fps: the GPU upload is a
        /// synchronous copy, and a full-screen 60 fps source costs frame time while menus are open.
        /// 0 = present every decoded frame.
        /// </summary>
        [ShowInEditor]
        [Category("Video")]
        [DisplayName("Max Present FPS")]
        public double MaxPresentFps
        {
            get => _maxPresentFps;
            set
            {
                _maxPresentFps = Math.Max(0.0, value);
                if (_video != null)
                    _video.MaxPresentFps = _maxPresentFps;
            }
        }

        [ShowInEditor]
        [Category("Appearance")]
        [DisplayName("Cover Fill")]
        [Description("Fill the control by cropping (cover) instead of letterboxing.")]
        public bool CoverFill { get; set; } = true;

        [Browsable(false)]
        public GameVideo? Video => _video;

        /// <summary>
        /// Open and start decoding <paramref name="path"/> in the shared warm cache.
        /// Call <see cref="PumpWarms"/> each frame until ready; first show then adopts the instance.
        /// </summary>
        public static void Warm(string path, bool enableAudio = true, bool isLooping = true, float volume = 1f)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;

            string resolved = ResolvePath(path);
            string key = MakeWarmKey(resolved, enableAudio, isLooping);

            lock (WarmGate)
            {
                if (Warms.ContainsKey(key))
                    return;
            }

            try
            {
                var video = new GameVideo(resolved)
                {
                    EnableAudio = enableAudio,
                    IsLooping = isLooping,
                    Volume = Math.Clamp(volume, 0f, 1f),
                    AffectedByTimeTracks = false
                };

                if (!video.Open())
                {
                    Console.WriteLine($"[IVideoPanel] Warm failed to open: {resolved}");
                    video.Dispose();
                    return;
                }

                video.Play();

                lock (WarmGate)
                {
                    if (Warms.ContainsKey(key))
                    {
                        video.Dispose();
                        return;
                    }

                    Warms[key] = new WarmEntry
                    {
                        Video = video,
                        Key = key,
                        Ready = false,
                        InUse = false
                    };
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[IVideoPanel] Warm error ({resolved}): {ex.Message}");
            }
        }

        /// <summary>Advance warm-cache decode until a frame is uploaded, then pause and keep GPU textures.</summary>
        public static void PumpWarms()
        {
            WarmEntry[] snapshot;
            lock (WarmGate)
            {
                if (Warms.Count == 0)
                    return;
                snapshot = new WarmEntry[Warms.Count];
                Warms.Values.CopyTo(snapshot, 0);
            }

            for (int i = 0; i < snapshot.Length; i++)
            {
                WarmEntry entry = snapshot[i];
                if (entry.Ready || entry.InUse)
                    continue;

                try
                {
                    entry.Video.Update();
                    if (!entry.Video.HasPresentedFrame)
                        continue;

                    entry.Video.Pause();
                    entry.Ready = true;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[IVideoPanel] Warm pump error: {ex.Message}");
                }
            }
        }

        /// <summary>Dispose all unused warm-cache players (e.g. leaving play).</summary>
        public static void ClearWarms()
        {
            List<GameVideo> disposeList = new();
            lock (WarmGate)
            {
                var removeKeys = new List<string>();
                foreach (var kv in Warms)
                {
                    if (kv.Value.InUse)
                        continue;
                    disposeList.Add(kv.Value.Video);
                    removeKeys.Add(kv.Key);
                }

                for (int i = 0; i < removeKeys.Count; i++)
                    Warms.Remove(removeKeys[i]);
            }

            for (int i = 0; i < disposeList.Count; i++)
            {
                try { disposeList[i].Dispose(); }
                catch { /* best effort */ }
            }
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);

            if (_video == null && !_openAttempted && !string.IsNullOrWhiteSpace(_videoPath))
                TryOpenAndPlay();

            _video?.Update();
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var video = _video;
            if (video == null || video.FrameWidth < 1 || video.FrameHeight < 1)
            {
                // Soft fallback so missing media doesn't leave a hole.
                renderer.DrawRect(Vector2.Zero, Size, new Vector4(0.04f, 0.045f, 0.06f, 1f), null, BlendMode.Solid);
                base.OnRender(renderer, font);
                return;
            }

            int w = Math.Max(1, video.FrameWidth);
            int h = Math.Max(1, video.FrameHeight);
            float aspect = (float)w / h;
            float drawW, drawH;
            Vector2 pos;

            if (CoverFill)
            {
                if (Size.X / Size.Y > aspect)
                {
                    drawW = Size.X;
                    drawH = drawW / aspect;
                }
                else
                {
                    drawH = Size.Y;
                    drawW = drawH * aspect;
                }

                pos = new Vector2((Size.X - drawW) * 0.5f, (Size.Y - drawH) * 0.5f);
            }
            else
            {
                if (Size.X / Size.Y > aspect)
                {
                    drawH = Size.Y;
                    drawW = drawH * aspect;
                }
                else
                {
                    drawW = Size.X;
                    drawH = drawW / aspect;
                }

                pos = new Vector2((Size.X - drawW) * 0.5f, (Size.Y - drawH) * 0.5f);
            }

            video.DrawVideo(pos, new Vector2(drawW, drawH), Vector4.One);
            base.OnRender(renderer, font);
        }

        public override void Dispose()
        {
            ReleaseCurrentVideo();
            base.Dispose();
        }

        private void TryOpenAndPlay()
        {
            _openAttempted = true;
            if (string.IsNullOrWhiteSpace(_videoPath))
                return;

            string resolved = ResolvePath(_videoPath);
            string key = MakeWarmKey(resolved, _enableAudio, _isLooping);

            lock (WarmGate)
            {
                if (Warms.TryGetValue(key, out WarmEntry? entry) && entry.Video != null)
                {
                    entry.InUse = true;
                    _video = entry.Video;
                    _fromWarmCache = true;
                    _video.Volume = _volume;
                    _video.IsLooping = _isLooping;
                    _video.MaxPresentFps = _maxPresentFps;
                    if (_autoPlay && !_video.IsPlaying)
                        _video.Play();
                    return;
                }
            }

            try
            {
                var video = new GameVideo(resolved)
                {
                    EnableAudio = _enableAudio,
                    IsLooping = _isLooping,
                    Volume = _volume,
                    AffectedByTimeTracks = false
                };

                if (!video.Open())
                {
                    Console.WriteLine($"[IVideoPanel] Failed to open video: {resolved}");
                    video.Dispose();
                    return;
                }

                _video = video;
                _video.MaxPresentFps = _maxPresentFps;
                _fromWarmCache = true;

                lock (WarmGate)
                {
                    Warms[key] = new WarmEntry
                    {
                        Video = video,
                        Key = key,
                        Ready = video.HasPresentedFrame,
                        InUse = true
                    };
                }

                if (_autoPlay)
                    _video.Play();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[IVideoPanel] Open error ({resolved}): {ex.Message}");
                _video = null;
                _fromWarmCache = false;
            }
        }

        private void ReleaseCurrentVideo()
        {
            if (_video == null)
                return;

            GameVideo video = _video;
            _video = null;

            if (_fromWarmCache)
            {
                _fromWarmCache = false;
                try
                {
                    if (video.IsPlaying)
                        video.Pause();
                }
                catch
                {
                    // ignore teardown races
                }

                lock (WarmGate)
                {
                    foreach (var kv in Warms)
                    {
                        if (!ReferenceEquals(kv.Value.Video, video))
                            continue;
                        kv.Value.InUse = false;
                        // Keep last presented frame ready for the next adopt.
                        kv.Value.Ready = video.HasPresentedFrame || kv.Value.Ready;
                        return;
                    }
                }

                // Not in cache anymore — dispose.
                try { video.Dispose(); }
                catch { /* ignore */ }
                return;
            }

            try
            {
                video.Pause();
            }
            catch
            {
                // ignore teardown races
            }

            try { video.Dispose(); }
            catch { /* ignore */ }
        }

        private static string MakeWarmKey(string resolvedPath, bool enableAudio, bool isLooping)
            => $"{resolvedPath}|a={(enableAudio ? 1 : 0)}|l={(isLooping ? 1 : 0)}";

        private static string ResolvePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return path;

            try
            {
                if (File.Exists(path))
                    return Path.GetFullPath(path);

                string viaRm = ResourceManager.GetPath(path);
                if (!string.IsNullOrWhiteSpace(viaRm) && File.Exists(viaRm))
                    return viaRm;

                // Keep original key for VFS / packed Content opens inside GameVideo.Open().
                return path;
            }
            catch
            {
                return path;
            }
        }
    }
}
