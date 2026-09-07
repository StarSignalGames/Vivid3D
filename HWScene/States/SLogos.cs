using Virtual3D.States;
using Virtual3D.Draw;
using OpenTK.Windowing.Common;
using OpenTK.Mathematics;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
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
        private bool _assetsReady;
        private float _assetWaitTimer;

        private const float FadeTime = 1.0f;
        private const float StayTime = 2.0f;
        private const float WaitTimeAfterLast = 2.0f;
        private const float AssetWaitTimeout = 8.0f;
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
                var tex = TryLoadLogo(path);
                if (tex != null)
                    _logos.Add(tex);
            }

            WaitForLogos(1500);
            _assetsReady = _logos.Count == 0 || LogosReady();

            // Start theme music with fade-in (continues into SMainMenu)
            try
            {
                Window.ThemeMusic.Play("game/music/menus/YTheme.mp3", 0f);
                Window.ThemeMusic.FadeTo(1f, 7.0f);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SLogos] Theme music failed: {ex.Message}");
            }
        }

        private static Tex2D? TryLoadLogo(string path)
        {
            try
            {
                var tex = ResourceManager.LoadTexture(path);
                tex.EnsureGpuUpload();
                Console.WriteLine($"[SLogos] Queued logo: {path} loading={tex.IsLoading} size={tex.Width}x{tex.Height}");
                return tex;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SLogos] Failed to load logo '{path}': {ex.Message}");
                return null;
            }
        }

        private void WaitForLogos(int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                bool pending = false;
                foreach (var logo in _logos)
                {
                    logo.EnsureGpuUpload();
                    if (logo.IsLoading)
                        pending = true;
                }
                if (!pending)
                    break;
                Thread.Sleep(5);
            }
        }

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);

            if (!_assetsReady)
            {
                _assetWaitTimer += (float)args.Time;
                if (LogosReady() || _assetWaitTimer >= AssetWaitTimeout)
                {
                    _assetsReady = true;
                    if (_logos.Count == 0 || !HasUsableLogo())
                    {
                        Console.WriteLine("[SLogos] No usable logo textures after wait — skipping to menu.");
                        TransitionToMainMenu();
                        return;
                    }
                }
                else
                {
                    return;
                }
            }

            float totalLogoTime = _logos.Count * TotalTimePerLogo;
            if (_logos.Count == 0 || !HasUsableLogo())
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
            if (_assetsReady && _logos.Count > 0 && _timer < totalLogoTime)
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

                // Same plain DrawRect path as SMainMenu background (no blur pipeline).
                if (!logo.IsLoading && logo.Width > 1 && logo.Height > 1)
                {
                    float scaleX = (w * 0.9f) / logo.Width;
                    float scaleY = (h * 0.9f) / logo.Height;
                    float scale = Math.Min(scaleX, scaleY);

                    Vector2 size = new Vector2(logo.Width * scale, logo.Height * scale);
                    Vector2 pos = new Vector2((w - size.X) * 0.5f, (h - size.Y) * 0.5f);

                    renderer.DrawRect(pos, size, new Vector4(1, 1, 1, alpha), logo);
                }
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

        private bool LogosReady()
        {
            if (_logos.Count == 0)
                return true;

            foreach (var logo in _logos)
            {
                logo.EnsureGpuUpload();
                if (logo.IsLoading)
                    return false;
            }
            return true;
        }

        private bool HasUsableLogo()
        {
            foreach (var logo in _logos)
            {
                if (!logo.IsLoading && logo.Width > 1 && logo.Height > 1)
                    return true;
            }
            return false;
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
