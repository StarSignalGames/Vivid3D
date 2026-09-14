using System;
using System.IO;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.Input;
using Virtual3D.UI;
using Virtual3D.Video;
using VirtualEditor.Localization;
using VirtualEditor.Utils;
using Font = Virtual3D.Draw.Font;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Fun-menu media player. Opens files through the engine FileBrowser and plays them with
    /// <see cref="GameVideo"/> (FFmpeg decode, YUV Vulkan draw, OpenAL audio).
    /// </summary>
    public class IMediaPlayerWindow : IWindow
    {
        public override Vector2 DefaultSize => new Vector2(780, 540);

        private enum TransportState { Stopped, Playing, Paused }

        private const float TimelineHeight = 42f;
        private const float StripHeight = 58f;
        private const float ChromeHeight = TimelineHeight + StripHeight;
        private const double SkipSecondsAmount = 10.0;
        private const string VideoFilter = "*.mp4;*.mov;*.webm;*.mkv;*.avi;*.m4v;*.wmv";

        private readonly MediaStagePanel _stage;
        private readonly MediaTimelineBar _timeline;
        private readonly MediaTransportStrip _strip;
        private string? _transportThemeName;
        private TransportState _state = TransportState.Stopped;
        private float _volume = 0.8f;
        private float _volumeBeforeMute = 0.8f;
        private bool _muted;
        private GameVideo? _video;
        private bool _resumeAfterScrub;

        public IMediaPlayerWindow()
        {
            ApplyStandardChrome(DefaultSize, Loc.T("Media Player"));
            Icon = ProceduralIcons.Audio32;
            FooterHeight = ChromeHeight;
            ShowMaximizeButton = true;

            _stage = new MediaStagePanel();
            AddChild(_stage);

            _timeline = new MediaTimelineBar { IsInternal = true, OnSeek = OnTimelineSeek };
            AddChild(_timeline);

            _strip = new MediaTransportStrip
            {
                IsInternal = true,
                Volume = _volume,
                OnPlay = PlayMedia,
                OnPause = PauseMedia,
                OnStop = StopMedia,
                OnRewind = () => SkipSeconds(-SkipSecondsAmount),
                OnFastForward = () => SkipSeconds(SkipSecondsAmount),
                OnVolumeChanged = OnVolumeChanged,
                OnMuteToggle = ToggleMute
            };
            AddChild(_strip);

            BuildMainMenu();
            SetState(TransportState.Stopped);
            OnClose = UnloadVideo;
        }

        private void BuildMainMenu()
        {
            var fileMenu = new IVerticalMenu();
            fileMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Open Media..."),
                Icon = ProceduralIcons.Load,
                Tooltip = Loc.T("Browse to a video file, then click Open."),
                OnClick = OpenMedia
            });
            fileMenu.AddItem(new IMenuItem { IsSeparator = true });
            fileMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Close"),
                Icon = ProceduralIcons.Exit,
                OnClick = CloseFromUser
            });

            var playbackMenu = new IVerticalMenu();
            playbackMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Play"),
                Icon = ProceduralIcons.Play,
                OnClick = PlayMedia
            });
            playbackMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Pause"),
                OnClick = PauseMedia
            });
            playbackMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Stop"),
                OnClick = StopMedia
            });
            playbackMenu.AddItem(new IMenuItem { IsSeparator = true });
            playbackMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Rewind"),
                OnClick = () => SkipSeconds(-SkipSecondsAmount)
            });
            playbackMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Fast Forward"),
                OnClick = () => SkipSeconds(SkipSecondsAmount)
            });

            var menu = new IMainMenu();
            menu.AddItem(new IMenuItem { Text = Loc.T("File"), SubMenu = fileMenu });
            menu.AddItem(new IMenuItem { Text = Loc.T("Playback"), SubMenu = playbackMenu });
            MainMenu = menu;
        }

        private void OpenMedia()
        {
            if (OwnerUI == null) return;

            string? initialDir = GameManager.ProjectPath;
            if (!string.IsNullOrEmpty(initialDir))
            {
                string movies = Path.Combine(initialDir, "Assets", "Movies");
                if (Directory.Exists(movies))
                    initialDir = movies;
            }

            FileBrowser.Show(OwnerUI, new FileBrowserOptions
            {
                MemoryKey = "IMediaPlayerWindow.OpenMedia",
                Title = Loc.T("Open Media..."),
                Description = Loc.T("Browse to a video file, then click Open."),
                Mode = FileBrowserMode.Open,
                InitialDirectory = initialDir,
                Filter = VideoFilter,
                FilterDisplayName = Loc.T("Video Files"),
                SelectButtonText = Loc.T("Open"),
                ClampToProjectRoot = false
            }, path =>
            {
                if (!string.IsNullOrWhiteSpace(path))
                    LoadMedia(path);
            });
        }

        private void LoadMedia(string path)
        {
            UnloadVideo();

            GameVideo? video = null;
            try
            {
                video = new GameVideo(path) { IsLooping = false };
                if (!video.Open())
                {
                    video.Dispose();
                    video = null;
                    Notifications.Send(Loc.T("Failed to load video"), Path.GetFileName(path));
                    return;
                }
            }
            catch (Exception ex)
            {
                try { video?.Dispose(); }
                catch (Exception disposeEx) { Console.WriteLine($"[MediaPlayer] Dispose failed open: {disposeEx.Message}"); }
                Console.WriteLine($"[MediaPlayer] Open failed: {ex.Message}");
                Notifications.Send(Loc.T("Failed to load video"), Path.GetFileName(path));
                return;
            }

            video.AffectedByTimeTracks = false;
            video.Volume = EffectiveVolume();
            _video = video;
            _stage.Video = video;
            _timeline.DurationSeconds = (float)Math.Max(0.0, video.DurationSeconds);
            _timeline.NormalizedTime = 0f;
            Title = $"{Path.GetFileName(path)} — {Loc.T("Media Player")}";
            video.Play();
            SetState(TransportState.Playing);
        }

        private void UnloadVideo()
        {
            _resumeAfterScrub = false;
            if (_video != null)
            {
                try { _video.Dispose(); }
                catch (Exception ex) { Console.WriteLine($"[MediaPlayer] Dispose: {ex.Message}"); }
                _video = null;
            }
            _stage.Video = null;
            _timeline.DurationSeconds = 0f;
            _timeline.NormalizedTime = 0f;
            Title = Loc.T("Media Player");
            SetState(TransportState.Stopped);
        }

        private void PlayMedia()
        {
            if (_video == null)
            {
                OpenMedia();
                return;
            }

            if (_state == TransportState.Playing)
                return;

            double duration = Math.Max(0.01, _video.DurationSeconds);
            double t = Math.Clamp(GetPlayheadSeconds(), 0.0, duration);
            if (_video.HasEnded || t >= duration - 0.05)
                t = 0.0;

            if (_state == TransportState.Stopped && t <= 0.05 && !_video.HasEnded)
                _video.Play();
            else
                _video.Seek(t, resumePlayback: true);

            SetState(TransportState.Playing);
        }

        private void PauseMedia()
        {
            if (_video == null || _state != TransportState.Playing)
                return;
            _video.Pause();
            SetState(TransportState.Paused);
        }

        private void StopMedia()
        {
            _resumeAfterScrub = false;
            if (_video != null)
            {
                _video.Stop();
                _video.Seek(0.0, resumePlayback: false);
            }
            _timeline.NormalizedTime = 0f;
            SetState(TransportState.Stopped);
        }

        private void SkipSeconds(double delta)
        {
            if (_video == null) return;
            double duration = Math.Max(0.01, _video.DurationSeconds);
            double t = Math.Clamp(GetPlayheadSeconds() + delta, 0.0, duration);
            bool resume = _state == TransportState.Playing;
            _video.Seek(t, resumePlayback: resume);
            _timeline.NormalizedTime = (float)(t / duration);
            if (!resume && _state == TransportState.Stopped)
                SetState(TransportState.Paused);
        }

        private void OnTimelineSeek(float normalized)
        {
            if (_video == null) return;

            double duration = Math.Max(0.001, _video.DurationSeconds);
            double t = Math.Clamp(normalized * duration, 0.0, duration);

            if (_timeline.IsScrubbing)
            {
                if (!_resumeAfterScrub)
                    _resumeAfterScrub = _state == TransportState.Playing;
                _video.Seek(t, resumePlayback: false);
                SetState(TransportState.Paused);
                return;
            }

            bool resume = _resumeAfterScrub || _state == TransportState.Playing;
            _resumeAfterScrub = false;
            _video.Seek(t, resumePlayback: resume);
            SetState(resume ? TransportState.Playing : TransportState.Paused);
        }

        private double GetPlayheadSeconds()
        {
            if (_video == null) return 0.0;
            return Math.Clamp(_video.PresentationTime, 0.0, Math.Max(0.0, _video.DurationSeconds));
        }

        private float EffectiveVolume() => _muted ? 0f : _volume;

        private void ApplyVolume()
        {
            if (_video != null)
                _video.Volume = EffectiveVolume();
        }

        private void SetState(TransportState state)
        {
            _state = state;
            _strip.SyncState(state == TransportState.Playing, state == TransportState.Paused, state == TransportState.Stopped);
        }

        private void OnVolumeChanged(float value)
        {
            _volume = value;
            if (value > 0.001f)
            {
                _muted = false;
                _volumeBeforeMute = value;
            }
            else
            {
                _muted = true;
            }
            _strip.SetMuted(_muted);
            ApplyVolume();
        }

        private void ToggleMute()
        {
            if (_muted || _volume <= 0.001f)
            {
                _muted = false;
                _volume = _volumeBeforeMute > 0.001f ? _volumeBeforeMute : 0.8f;
            }
            else
            {
                _volumeBeforeMute = _volume;
                _muted = true;
                _volume = 0f;
            }
            _strip.Volume = _volume;
            _strip.SetMuted(_muted);
            ApplyVolume();
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);
            LayoutPlayer();
            RefreshTransportIcons();

            if (_video == null)
                return;

            _video.Update();

            if (_timeline.IsScrubbing)
                return;

            double duration = Math.Max(0.001, _video.DurationSeconds);
            _timeline.DurationSeconds = (float)duration;
            _timeline.NormalizedTime = (float)Math.Clamp(_video.PresentationTime / duration, 0.0, 1.0);

            if (_video.HasEnded && !_video.IsPlaying && _state == TransportState.Playing)
                SetState(TransportState.Stopped);
        }

        public override void Dispose()
        {
            UnloadVideo();
            base.Dispose();
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            LayoutPlayer();
            base.OnRender(renderer, font);
        }

        private void LayoutPlayer()
        {
            FooterHeight = ChromeHeight;
            float top = GetContentOffset();
            float stageH = Math.Max(0f, Size.Y - top - ChromeHeight);
            _stage.Size = new Vector2(Math.Max(0f, Size.X - 2f), stageH);
            _timeline.Position = new Vector2(0f, Size.Y - ChromeHeight);
            _timeline.Size = new Vector2(Size.X, TimelineHeight);
            _strip.Position = new Vector2(0f, Size.Y - StripHeight);
            _strip.Size = new Vector2(Size.X, StripHeight);
        }

        private void RefreshTransportIcons()
        {
            string themeName = GameUI.CurrentTheme?.Name ?? "Default";
            if (_transportThemeName == themeName)
                return;
            _transportThemeName = themeName;
            ProceduralIcons.InvalidateTransportIcons();
            _strip.RefreshIcons();
        }

        private static float ColorLuma(Vector4 c) => 0.2126f * c.X + 0.7152f * c.Y + 0.0722f * c.Z;

        /// <summary>
        /// Pick a fully opaque theme text color that stays readable on <paramref name="background"/>
        /// (light wells get dark ink; dark wells get light paper).
        /// </summary>
        private static Vector4 ReadableOn(UITheme theme, Vector4 background)
        {
            float bg = ColorLuma(background);
            Vector4 best = theme.TextColor;
            float bestSep = MathF.Abs(ColorLuma(best) - bg);

            void Consider(Vector4 candidate)
            {
                float sep = MathF.Abs(ColorLuma(candidate) - bg);
                if (sep > bestSep)
                {
                    bestSep = sep;
                    best = candidate;
                }
            }

            Consider(theme.WindowTitleTextColor);
            Consider(theme.TimelineRulerTextColor);
            Consider(theme.PropHeaderTextColor);

            if (bestSep < 0.28f)
                best = bg >= 0.5f
                    ? new Vector4(0.10f, 0.12f, 0.16f, 1f)
                    : new Vector4(0.92f, 0.94f, 0.97f, 1f);

            best.W = 1f;
            return best;
        }

        private sealed class MediaStagePanel : UIControl
        {
            public GameVideo? Video { get; set; }

            public MediaStagePanel()
            {
                AcceptsChildren = false;
                CanBeEdited = false;
                ClipsContent = true;
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                var theme = GameUI.GetActiveTheme(OwnerUI) ?? GameUI.CurrentTheme;
                float radius = Math.Max(6f, theme.CornerRadius);

                Vector4 screenTop = theme.WindowBgColorBottom * new Vector4(0.82f, 0.82f, 0.84f, 1f);
                Vector4 screenBot = theme.WindowBgColorBottom * new Vector4(0.55f, 0.55f, 0.58f, 1f);
                screenTop.W = 1f;
                screenBot.W = 1f;

                renderer.DrawRoundedRectGradientVertical(Vector2.Zero, Size, screenTop, screenBot, radius, BlendMode.Solid);

                Vector4 frame = theme.WindowBorderColor * new Vector4(1f, 1f, 1f, 0.45f);
                Vector2 innerPos = new Vector2(10f, 10f);
                Vector2 innerSize = Size - new Vector2(20f);
                if (innerSize.X < 1f || innerSize.Y < 1f)
                {
                    base.OnRender(renderer, font);
                    return;
                }

                renderer.DrawRoundedRectOutline(innerPos, innerSize, frame, radius, 1f, BlendMode.Alpha);

                var video = Video;
                if (video != null)
                {
                    int w = Math.Max(1, video.FrameWidth);
                    int h = Math.Max(1, video.FrameHeight);
                    float aspect = (float)w / h;
                    float drawW, drawH;
                    if (innerSize.X / innerSize.Y > aspect)
                    {
                        drawH = innerSize.Y;
                        drawW = drawH * aspect;
                    }
                    else
                    {
                        drawW = innerSize.X;
                        drawH = drawW / aspect;
                    }

                    Vector2 pos = innerPos + new Vector2((innerSize.X - drawW) * 0.5f, (innerSize.Y - drawH) * 0.5f);
                    renderer.DrawRect(pos, new Vector2(drawW, drawH), new Vector4(0f, 0f, 0f, 1f), null, BlendMode.Solid);
                    video.DrawVideo(pos, new Vector2(drawW, drawH), Vector4.One);
                    base.OnRender(renderer, font);
                    return;
                }

                Vector2 center = Size * 0.5f;
                float plate = Math.Clamp(Math.Min(Size.X, Size.Y) * 0.22f, 56f, 96f);
                Vector2 platePos = center - new Vector2(plate * 0.5f, plate * 0.72f);
                Vector2 plateSize = new Vector2(plate);

                Vector4 plateTop = theme.IconButtonBgTopColor;
                Vector4 plateBot = theme.IconButtonBgBottomColor;
                renderer.DrawRoundedRect(platePos + new Vector2(0f, 2f), plateSize, new Vector4(0f, 0f, 0f, 0.28f), plate * 0.5f, BlendMode.Alpha);
                renderer.DrawRoundedRectGradientVertical(platePos, plateSize, plateTop, plateBot, plate * 0.5f, BlendMode.Solid);
                renderer.DrawRoundedRectOutline(platePos, plateSize, theme.TabActiveHeaderLineColor * new Vector4(1f, 1f, 1f, 0.55f), plate * 0.5f, 1.25f, BlendMode.Alpha);

                Tex2D play = ProceduralIcons.Play32;
                float icon = plate * 0.42f;
                Vector2 iconPos = platePos + new Vector2((plate - icon) * 0.54f, (plate - icon) * 0.5f);
                renderer.DrawRect(iconPos, new Vector2(icon), Vector4.One, play, BlendMode.Alpha);

                Font? f = GameUI.GetActiveFont(OwnerUI) ?? font ?? GameUI.CurrentFont;
                if (f != null)
                {
                    string title = Loc.T("No media loaded");
                    float titleScale = 0.95f;
                    Vector2 ts = f.MeasureString(title, titleScale);
                    Vector2 titlePos = new Vector2((Size.X - ts.X) * 0.5f, platePos.Y + plate + 18f);
                    f.DrawString(renderer, title, titlePos, titleScale, theme.TextColor);
                }

                base.OnRender(renderer, font);
            }
        }

        private sealed class MediaTimelineBar : UIControl
        {
            private float _normalized = 0f;
            private bool _dragging;
            private long _lastScrubMs;

            /// <summary>Playhead, 0 = start, 1 = end of current media.</summary>
            public float NormalizedTime
            {
                get => _normalized;
                set => _normalized = Math.Clamp(value, 0f, 1f);
            }

            /// <summary>Length of the loaded clip in seconds. 0 when nothing is loaded.</summary>
            public float DurationSeconds { get; set; }

            /// <summary>True while the user is dragging the playhead.</summary>
            public bool IsScrubbing => _dragging;

            public Action<float>? OnSeek;

            public MediaTimelineBar()
            {
                AcceptsChildren = false;
                CanBeEdited = false;
                Tooltip = Loc.T("Timeline");
            }

            public void Nudge(float delta) => Seek(NormalizedTime + delta);

            public void Seek(float normalized)
            {
                NormalizedTime = normalized;
                OnSeek?.Invoke(_normalized);
            }

            private static float TrackLeft => 14f;
            private float TrackWidth => Math.Max(1f, Size.X - TrackLeft * 2f);
            private float TrackY => 8f;
            private float TrackH => (_isHovered || _dragging) ? 8f : 6f;

            public override void OnMouseDown(MouseButton button)
            {
                base.OnMouseDown(button);
                if (button != MouseButton.Left)
                    return;
                _dragging = true;
                GameUI.MouseLockedControl = this;
                SeekFromMouse(commit: true);
            }

            public override void OnMouseMove(Vector2 position)
            {
                base.OnMouseMove(position);
                if (_dragging && GameUI.MouseLockedControl == this && GameInput.IsButtonDown((int)MouseButton.Left))
                    SeekFromMouse(commit: false);
            }

            public override void OnUpdate(FrameEventArgs args)
            {
                base.OnUpdate(args);
                if (_dragging && !GameInput.IsButtonDown((int)MouseButton.Left))
                    EndDrag();
            }

            public override void OnMouseUp(MouseButton button)
            {
                base.OnMouseUp(button);
                if (button == MouseButton.Left)
                    EndDrag();
            }

            public override void ResetInteractionState()
            {
                base.ResetInteractionState();
                EndDrag();
            }

            private void EndDrag()
            {
                if (!_dragging)
                    return;
                _dragging = false;
                if (GameUI.MouseLockedControl == this)
                    GameUI.MouseLockedControl = null;
                OnSeek?.Invoke(_normalized);
            }

            private void SeekFromMouse(bool commit)
            {
                NormalizedTime = (LocalMouseHit.X - TrackLeft) / TrackWidth;
                if (commit)
                {
                    _lastScrubMs = Environment.TickCount64;
                    OnSeek?.Invoke(_normalized);
                    return;
                }

                long now = Environment.TickCount64;
                if (now - _lastScrubMs >= 80)
                {
                    _lastScrubMs = now;
                    OnSeek?.Invoke(_normalized);
                }
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                var theme = GameUI.GetActiveTheme(OwnerUI) ?? GameUI.CurrentTheme;
                Vector4 wellTop = theme.SliderTrackBgTopColor;
                Vector4 wellBot = theme.WindowBgColorBottom;
                renderer.DrawRectGradientVertical(Vector2.Zero, Size, wellTop, wellBot, null);
                renderer.DrawRect(Vector2.Zero, new Vector2(Size.X, 1f), theme.TabActiveHeaderLineColor * new Vector4(1f, 1f, 1f, 0.55f), null);
                renderer.DrawRect(new Vector2(0f, Size.Y - 1f), new Vector2(Size.X, 1f), theme.ToolBarBorderColor, null);

                float trackH = TrackH;
                float trackY = TrackY + (8f - trackH) * 0.5f;
                Vector2 trackPos = new Vector2(TrackLeft, trackY);
                Vector2 trackSize = new Vector2(TrackWidth, trackH);
                float radius = trackH * 0.5f;

                renderer.DrawRoundedRectGradientVertical(
                    trackPos, trackSize,
                    theme.SliderTrackBgTopColor, theme.SliderTrackBgBottomColor,
                    radius, BlendMode.Solid);
                renderer.DrawRoundedRectOutline(
                    trackPos, trackSize,
                    theme.SliderTrackBorderColor * new Vector4(1f, 1f, 1f, 0.8f),
                    radius, 1f, BlendMode.Solid);

                for (int i = 0; i <= 4; i++)
                {
                    float tx = TrackLeft + TrackWidth * (i / 4f);
                    float tickH = (i == 0 || i == 4) ? 5f : 3f;
                    renderer.DrawRect(
                        new Vector2(tx, trackY + trackH + 2f),
                        new Vector2(1f, tickH),
                        theme.SliderTrackBorderColor * new Vector4(1f, 1f, 1f, 0.55f),
                        null);
                }

                float fillW = TrackWidth * _normalized;
                if (fillW > 0.5f)
                {
                    Vector4 accent = theme.TabActiveHeaderLineColor;
                    Vector4 fillTop = Vector4.Lerp(theme.SliderFillTopColor, accent, 0.35f);
                    Vector4 fillBot = Vector4.Lerp(theme.SliderFillBottomColor, accent * new Vector4(0.7f, 0.7f, 0.7f, 1f), 0.35f);
                    float fillRadius = Math.Min(radius, fillW * 0.5f);
                    renderer.DrawRoundedRectGradientVertical(
                        trackPos, new Vector2(fillW, trackH),
                        fillTop, fillBot, fillRadius, BlendMode.Solid);
                }

                float handleR = (_isHovered || _dragging) ? 7f : 5.5f;
                float handleX = TrackLeft + TrackWidth * _normalized;
                Vector2 handleC = new Vector2(handleX, trackY + trackH * 0.5f);
                renderer.DrawCircle(handleC + new Vector2(0f, 1f), handleR, new Vector4(0f, 0f, 0f, 0.35f), 20);
                Vector4 knobTop = _dragging ? theme.ButtonPressedTopColor : theme.ButtonHoverTopColor;
                Vector4 knobBot = _dragging ? theme.ButtonPressedBottomColor : theme.ButtonNormalBottomColor;
                renderer.DrawCircle(handleC, handleR, knobBot, 20);
                renderer.DrawCircle(handleC - new Vector2(0f, handleR * 0.22f), handleR * 0.72f, knobTop, 16);
                renderer.DrawCircleOutline(handleC, handleR, theme.TabActiveHeaderLineColor, 1.25f, 22);

                Font? f = GameUI.GetActiveFont(OwnerUI) ?? font ?? GameUI.CurrentFont;
                if (f != null)
                {
                    float scale = 0.68f;
                    string elapsed = FormatTime(_normalized * DurationSeconds);
                    string total = FormatTime(DurationSeconds);
                    Vector2 eSize = f.MeasureString(elapsed, scale);
                    Vector2 tSize = f.MeasureString(total, scale);
                    float textY = Size.Y - 6f - eSize.Y + f.Ascent * scale * 0.2f;
                    Vector4 timeColor = ReadableOn(theme, wellBot);
                    f.DrawString(renderer, elapsed, new Vector2(TrackLeft, textY), scale, timeColor);
                    f.DrawString(renderer, total, new Vector2(Size.X - TrackLeft - tSize.X, textY), scale, timeColor);
                }

                base.OnRender(renderer, font);
            }

            private static string FormatTime(float seconds)
            {
                int total = (int)MathF.Floor(Math.Max(0f, seconds));
                int h = total / 3600;
                int m = (total % 3600) / 60;
                int s = total % 60;
                return h > 0 ? $"{h}:{m:00}:{s:00}" : $"{m:00}:{s:00}";
            }
        }

        private sealed class MediaTransportStrip : UIControl
        {
            public Action? OnPlay;
            public Action? OnPause;
            public Action? OnStop;
            public Action? OnRewind;
            public Action? OnFastForward;
            public Action<float>? OnVolumeChanged;
            public Action? OnMuteToggle;

            private readonly IButton _btnRewind;
            private readonly IButton _btnPlay;
            private readonly IButton _btnPause;
            private readonly IButton _btnStop;
            private readonly IButton _btnFastForward;
            private readonly IButton _btnMute;
            private readonly ISlider _volume;
            private bool _suppressVolume;

            public float Volume
            {
                get => _volume.Value;
                set
                {
                    _suppressVolume = true;
                    _volume.Value = Math.Clamp(value, 0f, 1f);
                    _suppressVolume = false;
                }
            }

            public MediaTransportStrip()
            {
                AcceptsChildren = true;
                CanBeEdited = false;

                _btnRewind = MakeButton(ProceduralIcons.Rewind32, Loc.T("Rewind"), () => OnRewind?.Invoke(), new Vector2(34, 34));
                _btnPlay = MakeButton(ProceduralIcons.Play32, Loc.T("Play"), () => OnPlay?.Invoke(), new Vector2(44, 44));
                _btnPause = MakeButton(ProceduralIcons.Pause32, Loc.T("Pause"), () => OnPause?.Invoke(), new Vector2(34, 34));
                _btnStop = MakeButton(ProceduralIcons.Stop32, Loc.T("Stop"), () => OnStop?.Invoke(), new Vector2(34, 34));
                _btnFastForward = MakeButton(ProceduralIcons.FastForward32, Loc.T("Fast Forward"), () => OnFastForward?.Invoke(), new Vector2(34, 34));
                _btnMute = MakeButton(ProceduralIcons.Audio32, Loc.T("Volume"), () => OnMuteToggle?.Invoke(), new Vector2(28, 28));

                _volume = new ISlider { Value = 0.8f, Size = new Vector2(108, 22) };
                _volume.OnValueChanged = v =>
                {
                    if (!_suppressVolume)
                        OnVolumeChanged?.Invoke(v);
                };
                AddChild(_volume);

                _btnPlay.HoverIconScale = 1.08f;
                SetMuted(false);
            }

            private IButton MakeButton(Tex2D icon, string tooltip, Action onClick, Vector2 size)
            {
                var button = new IButton
                {
                    Icon = icon,
                    IconOnly = true,
                    Size = size,
                    TintIcon = false,
                    UseIconButtonStyle = true,
                    HoverIconScale = 1.05f,
                    Tooltip = tooltip,
                    OnClick = onClick
                };
                AddChild(button);
                return button;
            }

            public void RefreshIcons()
            {
                _btnRewind.Icon = ProceduralIcons.Rewind32;
                _btnPlay.Icon = ProceduralIcons.Play32;
                _btnPause.Icon = ProceduralIcons.Pause32;
                _btnStop.Icon = ProceduralIcons.Stop32;
                _btnFastForward.Icon = ProceduralIcons.FastForward32;
                _btnMute.Icon = ProceduralIcons.Audio32;
            }

            public void SyncState(bool playing, bool paused, bool stopped)
            {
                _btnPlay.IsSelected = playing;
                _btnPause.IsSelected = paused;
                _btnStop.IsSelected = stopped;
            }

            public void SetMuted(bool muted)
            {
                _btnMute.Tooltip = muted ? Loc.T("Unmute") : Loc.T("Mute");
                _btnMute.IsSelected = muted;
            }

            public override void OnUpdate(FrameEventArgs args)
            {
                LayoutStrip();
                base.OnUpdate(args);
            }

            private void LayoutStrip()
            {
                float padX = 16f;
                float play = _btnPlay.Size.Y;
                float small = _btnRewind.Size.Y;
                float gap = 6f;
                float clusterW = small * 4f + play + gap * 4f;
                float rowY = (Size.Y - play) * 0.5f;
                float x = Math.Max(padX, (Size.X - clusterW) * 0.5f);
                float cy = rowY + (play - small) * 0.5f;

                Place(_btnRewind, x, cy);
                x += small + gap;
                Place(_btnPlay, x, rowY);
                x += play + gap;
                Place(_btnPause, x, cy);
                x += small + gap;
                Place(_btnStop, x, cy);
                x += small + gap;
                Place(_btnFastForward, x, cy);

                float pctW = 36f;
                float volW = Math.Clamp(Size.X * 0.16f, 72f, 120f);
                float mute = _btnMute.Size.X;
                float right = Size.X - padX - pctW;
                _volume.Size = new Vector2(volW, 22f);
                _volume.Position = new Vector2(right - volW, (Size.Y - _volume.Size.Y) * 0.5f);
                _btnMute.Position = new Vector2(_volume.Position.X - mute - 6f, (Size.Y - mute) * 0.5f);
            }

            private static void Place(UIControl control, float x, float y)
            {
                control.Position = new Vector2(x, y);
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                var theme = GameUI.GetActiveTheme(OwnerUI) ?? GameUI.CurrentTheme;
                renderer.DrawRectGradientVertical(Vector2.Zero, Size, theme.ToolBarBgColorTop, theme.ToolBarBgColorBottom, null);

                base.OnRender(renderer, font);

                Font? f = GameUI.GetActiveFont(OwnerUI) ?? font ?? GameUI.CurrentFont;
                if (f == null)
                    return;

                float padX = 16f;
                string pct = $"{MathF.Round(_volume.Value * 100f)}%";
                float pctScale = 0.68f;
                Vector2 pSize = f.MeasureString(pct, pctScale);
                float pctX = Size.X - padX - pSize.X;
                float pctY = _volume.Position.Y + (_volume.Size.Y - pSize.Y) * 0.5f + f.Ascent * pctScale * 0.15f;
                f.DrawString(renderer, pct, new Vector2(pctX, pctY), pctScale, ReadableOn(theme, theme.ToolBarBgColorBottom));
            }
        }
    }
}
