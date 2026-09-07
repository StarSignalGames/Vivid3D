using Virtual3D.States;
using Virtual3D.Draw;
using Virtual3D.Video;
using Virtual3D.Core;
using Virtual3D.World;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using System;

namespace Y.States
{
    /// <summary>
    /// Plays the HW intro video after New Game, then advances to <see cref="SBeginGame"/>.
    /// Skippable with Left Mouse or Space (same input as skippable cinematics).
    /// </summary>
    public class SIntroVideo : State
    {
        private const string VideoPath = "assets/videos/HWIntro.mp4";

        private Draw2D? _fallbackRenderer;
        private GameVideo? _video;
        private bool _finished;
        private bool _openFailed;

        public override void InitState()
        {
            base.InitState();

            int w = Math.Max(1, Window.ClientSize.X);
            int h = Math.Max(1, Window.ClientSize.Y);
            GameManager.ScreenSize = new Vector2(w, h);

            if (GameManager.Renderer == null)
                _fallbackRenderer = new Draw2D(w, h);

            Console.WriteLine($"[SIntroVideo] Loading: {VideoPath}");

            _video = new GameVideo(VideoPath)
            {
                IsLooping = false
            };

            if (_video.Open())
            {
                _video.Play();
            }
            else
            {
                Console.WriteLine($"[SIntroVideo] Failed to open {VideoPath} — skipping to SBeginGame.");
                _openFailed = true;
            }
        }

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);

            if (_finished)
                return;

            if (_openFailed)
            {
                GoToBeginGame();
                return;
            }

            _video?.Update();

            bool skip = GameCine.WantsSkipInput();
            bool finishedNaturally = _video != null && _video.HasEnded && !_video.IsPlaying;

            if (skip || finishedNaturally)
                GoToBeginGame();
        }

        private void GoToBeginGame()
        {
            if (_finished)
                return;
            _finished = true;

            Console.WriteLine("[SIntroVideo] Advancing to SBeginGame.");
            _video?.Stop();

            Window.PopState();
            var next = ResourceManager.GetState("SBeginGame");
            if (next != null)
                Window.PushState(next);
            else
                Console.WriteLine("[SIntroVideo] ERROR: Could not load SBeginGame.");
        }

        public override void RenderState(FrameEventArgs args)
        {
            base.RenderState(args);

            Draw2D? renderer = GameManager.Renderer ?? _fallbackRenderer;
            if (renderer == null)
                return;

            int w = Math.Max(1, Window.ClientSize.X);
            int h = Math.Max(1, Window.ClientSize.Y);

            bool ownFrame = Draw2D.Current != renderer;
            if (ownFrame)
            {
                if (renderer.ScreenWidth != w || renderer.ScreenHeight != h)
                    renderer.Resize(w, h);
                renderer.Begin();
            }

            // Letterbox / black clear behind the video.
            renderer.DrawRect(Vector2.Zero, new Vector2(w, h), new Vector4(0, 0, 0, 1), null, BlendMode.Solid);

            if (_video != null)
                _video.DrawVideo(Vector2.Zero, new Vector2(w, h), Vector4.One);

            if (ownFrame)
                renderer.End();
        }

        public override void ResizeState(ResizeEventArgs e)
        {
            base.ResizeState(e);
            GameManager.ScreenSize = new Vector2(e.Width, e.Height);
            _fallbackRenderer?.Resize(e.Width, e.Height);
        }

        public override void DestroyState()
        {
            Virtual3D.Core.MemDiag.Checkpoint("SIntroVideo.DestroyState before video Dispose");
            base.DestroyState();
            _video?.Dispose();
            _video = null;
            _fallbackRenderer?.Dispose();
            _fallbackRenderer = null;
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Virtual3D.Core.MemDiag.Checkpoint("SIntroVideo.DestroyState after video Dispose+GC");
        }
    }
}
