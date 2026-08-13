using Virtual3D.States;
using Virtual3D.Draw;
using Virtual3D.Video;
using Virtual3D.Core;
using Virtual3D.UI;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using System;

namespace VirtualEditor.States
{
    /// <summary>
    /// Engine Test State for verifying synchronized video and audio playback.
    /// Draws the video full-screen using our new GameVideo system.
    /// </summary>
    public class SVideoPlayback : State
    {
        private GameVideo? _video;
        private Draw2D? _renderer;
        private IWindow? _uiWindow;

        public override void InitState()
        {
            base.InitState();
            _renderer = new Draw2D(Window.ClientSize.X, Window.ClientSize.Y);

            // Path to test video
            string videoPath = ResourceManager.GetPath("test/video1.mp4");
            Console.WriteLine($"[SVideoPlayback] Loading video: {videoPath}");

            _video = new GameVideo(videoPath);
            if (_video.Open())
            {
                _video.Play();
            }
            else
            {
                Console.WriteLine("[SVideoPlayback] ERROR: Could not open test/video.mp4. Is it missing?");
            }

            // Simple UI Control window
            _uiWindow = new IWindow
            {
                Title = "Video Playback Test",
                Size = new Vector2(300, 100),
                Position = new Vector2(20, 20),
                ShowTitleBar = true,
                GlassTitleBar = true,
                BackgroundColor = new Vector4(0.05f, 0.05f, 0.07f, 0.8f),
                IsDraggable = true
            };

            var backBtn = new TextButton
            {
                Text = "Back to Selector",
                Size = new Vector2(260, 40),
                Position = new Vector2(20, 10),
                ShowBody = true,
                Tooltip = "Exit video playback and return to the test selector"
            };
            backBtn.OnClick = () => Window.PopState();
            _uiWindow.AddChild(backBtn);
            
            UI.AddControl(_uiWindow);
        }

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);
            
            // Critical: Update the video to sync audio/video and upload new frames
            _video?.Update();
        }

        public override void RenderState(FrameEventArgs args)
        {
            base.RenderState(args);

            if (_renderer != null)
            {
                _renderer.Begin();
                
                if (_video != null)
                {
                    // Draw video fullscreen
                    // Note: We use Window.ClientSize because the window might have been resized
                    _video.DrawVideo(Vector2.Zero, new Vector2(Window.ClientSize.X, Window.ClientSize.Y), Vector4.One);
                }
                else
                {
                    // Fallback if video failed to load
                    _renderer.DrawRect(Vector2.Zero, new Vector2(Window.ClientSize.X, Window.ClientSize.Y), new Vector4(0.1f, 0, 0, 1), null);
                }
                
                UI.Render(_renderer);
                _renderer.End();
            }
        }

        public override void ResizeState(ResizeEventArgs e)
        {
            base.ResizeState(e);
            _renderer?.Resize(e.Width, e.Height);
            
            // Keep UI in top-left
            if (_uiWindow != null)
            {
                _uiWindow.Position = new Vector2(20, 20);
            }
        }

        public override void DestroyState()
        {
            base.DestroyState();
            
            Console.WriteLine("[SVideoPlayback] Disposing video and renderer.");
            _video?.Dispose();
            _renderer?.Dispose();
            
            if (_uiWindow != null)
            {
                UI.RemoveControl(_uiWindow);
                _uiWindow = null;
            }
        }
    }
}
