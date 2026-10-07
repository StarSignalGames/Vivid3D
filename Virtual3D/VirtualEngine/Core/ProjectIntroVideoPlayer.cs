using System;
using System.IO;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Draw;
using Virtual3D.Video;

namespace Virtual3D.Core
{
    /// <summary>
    /// Optional full-screen company / team video once per session, before the initial State runs.
    /// </summary>
    public sealed class ProjectIntroVideoPlayer : IDisposable
    {
        private GameVideo? _video;
        private bool _finished;
        /// <summary>Skip only after a full press→release so the next state does not see the same click.</summary>
        private bool _lmbSkipArmed;
        private bool _prevLmbDown;
        private bool _keySkipArmed;
        private bool _prevKeyDown;

        public bool IsActive => _video != null && !_finished;

        public static bool IsVideoExtension(string? ext)
        {
            if (string.IsNullOrEmpty(ext))
                return false;
            if (!ext.StartsWith('.'))
                ext = "." + ext;
            return ext.Equals(".mp4", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".webm", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".mov", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".mkv", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".avi", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".m4v", StringComparison.OrdinalIgnoreCase);
        }

        public bool TryBegin(string? configuredRelativePath, string? projectRoot = null)
        {
            Finish();

            // Loose disk path first (Create Build ships company.* into game/; Test Project uses project path).
            string? path = ProjectBuildBranding.ResolveIntroVideoAbsolutePath(configuredRelativePath, projectRoot);
            // Packed builds: fall back to project-relative VFS key (GameVideo loads via ResourceManager).
            if (string.IsNullOrWhiteSpace(path))
                path = ProjectBuildBranding.ResolveIntroVideoVfsKey(configuredRelativePath);

            if (string.IsNullOrWhiteSpace(path))
                return false;

            // Skip VFS default when nothing was configured and the default key is not present.
            if (!File.Exists(path)
                && string.IsNullOrWhiteSpace(configuredRelativePath)
                && string.IsNullOrWhiteSpace(ProjectSettings.Current.IntroVideoPath)
                && string.Equals(path, ProjectBuildBranding.DefaultIntroVideoRelative, StringComparison.OrdinalIgnoreCase)
                && ResourceManager.LoadVFileData(path) == null)
            {
                return false;
            }

            try
            {
                _video = new GameVideo(path)
                {
                    EnableAudio = true,
                    IsLooping = false,
                    Volume = 1f,
                    AffectedByTimeTracks = false
                };

                if (!_video.Open())
                {
                    Console.WriteLine($"[ProjectIntroVideo] Failed to open: {path}");
                    Finish();
                    return false;
                }

                _video.Play();
                _finished = false;
                _lmbSkipArmed = false;
                _prevLmbDown = false;
                _keySkipArmed = false;
                _prevKeyDown = false;
                Console.WriteLine($"[ProjectIntroVideo] Playing: {path}");
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ProjectIntroVideo] Error opening {path}: {ex.Message}");
                Finish();
                return false;
            }
        }

        public void Update(double deltaSeconds, bool skipRequested)
        {
            if (_video == null || _finished)
                return;

            if (skipRequested)
            {
                Finish();
                return;
            }

            _video.Update();

            if (!_video.IsLooping && _video.HasEnded)
                Finish();
        }

        /// <summary>
        /// Advances the intro. Skip only after LMB (or any key) has been pressed and then released,
        /// so the following state does not receive the same press as a click.
        /// </summary>
        public void UpdateFromHost(IStateHost host)
        {
            bool lmbDown = host.MouseState.IsButtonDown(MouseButton.Left);
            bool keyDown = host.KeyboardState.IsAnyKeyDown;

            bool skip = false;
            if (lmbDown && !_prevLmbDown)
                _lmbSkipArmed = true;
            if (_lmbSkipArmed && _prevLmbDown && !lmbDown)
                skip = true;

            if (keyDown && !_prevKeyDown)
                _keySkipArmed = true;
            if (_keySkipArmed && _prevKeyDown && !keyDown)
                skip = true;

            _prevLmbDown = lmbDown;
            _prevKeyDown = keyDown;

            Update(0, skip);
        }

        public void Render(Draw2D renderer, Vector2 viewportSize)
        {
            if (_video == null || _finished || _video.FrameWidth < 1 || _video.FrameHeight < 1)
            {
                renderer.DrawRect(Vector2.Zero, viewportSize, new Vector4(0.02f, 0.02f, 0.03f, 1f), null, BlendMode.Solid);
                return;
            }

            float aspect = (float)_video.FrameWidth / Math.Max(1, _video.FrameHeight);
            float drawW, drawH;
            if (viewportSize.X / viewportSize.Y > aspect)
            {
                drawW = viewportSize.X;
                drawH = drawW / aspect;
            }
            else
            {
                drawH = viewportSize.Y;
                drawW = drawH * aspect;
            }

            var pos = new Vector2((viewportSize.X - drawW) * 0.5f, (viewportSize.Y - drawH) * 0.5f);
            renderer.DrawRect(Vector2.Zero, viewportSize, new Vector4(0f, 0f, 0f, 1f), null, BlendMode.Solid);
            _video.DrawVideo(pos, new Vector2(drawW, drawH), Vector4.One);
        }

        public void Dispose() => Finish();

        private void Finish()
        {
            _finished = true;
            if (_video == null)
                return;
            try
            {
                _video.Pause();
                _video.Dispose();
            }
            catch
            {
                // ignore teardown races
            }

            _video = null;
        }
    }
}
