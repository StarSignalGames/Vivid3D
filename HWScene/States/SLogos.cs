using Virtual3D.States;
using Virtual3D.Draw;
using OpenTK.Windowing.Common;
using OpenTK.Mathematics;
using System;
using System.Collections.Generic;
using Virtual3D.Core;

namespace Y.States
{
    /// <summary>
    /// Startup logos: plain fade in/out sequence with theme music.
    /// Uses Draw2D only (Vulkan/DX-safe) — no legacy OpenGL FX shaders.
    /// </summary>
    public class SLogos : State
    {
        private Draw2D? _fallbackRenderer;
        private List<Tex2D> _logos = new List<Tex2D>();
        private float _timer = 0;

        private const float FadeTime = 1.0f;
        private const float StayTime = 2.0f;
        private const float WaitTimeAfterLast = 2.0f;
        private float TotalTimePerLogo => FadeTime * 2 + StayTime;

        private bool _isSkipping = false;
        private float _fadeOutAlpha = 0;

        public override void InitState()
        {
            base.InitState();

            int w = Math.Max(1, Window.ClientSize.X);
            int h = Math.Max(1, Window.ClientSize.Y);
            GameManager.ScreenSize = new Vector2(w, h);

            if (GameManager.Renderer == null)
                _fallbackRenderer = new Draw2D(w, h);

            string[] logoPaths = {
                "game/images/logos/starsignal.png",
                "game/images/logos/presents.png",
                "game/images/logos/gameby.png"
            };

            foreach (var path in logoPaths)
            {
                var tex = ResourceManager.LoadTexture(path);
                if (tex != null)
                {
                    tex.EnsureGpuUpload();
                    _logos.Add(tex);
                }
            }

            // Start theme music with fade-in (continues into SMainMenu)
            Window.ThemeMusic.Play("game/music/menus/YTheme.mp3", 0f);
            Window.ThemeMusic.FadeTo(1f, 7.0f);
        }

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);

            float totalLogoTime = _logos.Count * TotalTimePerLogo;
            if (_logos.Count == 0)
            {
                TransitionToMainMenu();
                return;
            }

            if (Window.MouseState.IsAnyButtonDown && !_isSkipping && _timer < totalLogoTime)
                _isSkipping = true;

            if (_isSkipping)
            {
                _fadeOutAlpha += (float)args.Time;
                if (_fadeOutAlpha >= 1.0f)
                    TransitionToMainMenu();
                return;
            }

            _timer += (float)args.Time;

            if (_timer >= totalLogoTime + WaitTimeAfterLast)
                TransitionToMainMenu();
        }

        public override void RenderState(FrameEventArgs args)
        {
            base.RenderState(args);

            Draw2D? renderer = GameManager.Renderer ?? _fallbackRenderer;
            if (renderer == null)
                return;

            int w = Math.Max(1, Window.ClientSize.X);
            int h = Math.Max(1, Window.ClientSize.Y);

            // Preview hosts already opened Draw2D (scissor/transform applied).
            // Standalone game owns the frame and must Begin/End.
            bool ownFrame = Draw2D.Current != renderer;
            if (ownFrame)
            {
                if (renderer.ScreenWidth != w || renderer.ScreenHeight != h)
                    renderer.Resize(w, h);
                renderer.Begin();
            }

            // Solid black backdrop
            renderer.DrawRect(Vector2.Zero, new Vector2(w, h), new Vector4(0, 0, 0, 1), null, BlendMode.Solid);

            float totalLogoTime = _logos.Count * TotalTimePerLogo;
            if (_logos.Count > 0 && _timer < totalLogoTime)
            {
                int index = Math.Clamp((int)(_timer / TotalTimePerLogo), 0, _logos.Count - 1);
                float logoTimer = _timer % TotalTimePerLogo;
                float alpha;

                if (logoTimer < FadeTime)
                    alpha = logoTimer / FadeTime;
                else if (logoTimer < FadeTime + StayTime)
                    alpha = 1.0f;
                else
                    alpha = 1.0f - ((logoTimer - (FadeTime + StayTime)) / FadeTime);

                alpha = Math.Clamp(alpha, 0f, 1f);

                var logo = _logos[index];
                logo.EnsureGpuUpload();

                float scaleX = (w * 0.9f) / Math.Max(1, logo.Width);
                float scaleY = (h * 0.9f) / Math.Max(1, logo.Height);
                float scale = Math.Min(scaleX, scaleY);

                Vector2 size = new Vector2(logo.Width * scale, logo.Height * scale);
                Vector2 pos = new Vector2((w - size.X) * 0.5f, (h - size.Y) * 0.5f);

                float blurRadius = (1.0f - alpha) * 20.0f;
                float chromaticAmount = 1.0f - alpha;
                renderer.DrawBlurred(pos, size, new Vector4(1, 1, 1, alpha), logo, blurRadius, chromaticAmount);
            }

            if (_isSkipping && _fadeOutAlpha > 0f)
            {
                renderer.DrawRect(
                    Vector2.Zero,
                    new Vector2(w, h),
                    new Vector4(0, 0, 0, Math.Clamp(_fadeOutAlpha, 0f, 1f)),
                    null);
            }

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
            base.DestroyState();
            // Don't stop ThemeMusic — it continues into SMainMenu
        }

        private void TransitionToMainMenu()
        {
            Window.PopState();
            var nextState = ResourceManager.GetState("SMainMenu");
            if (nextState != null)
                Window.PushState(nextState);
        }
    }
}
