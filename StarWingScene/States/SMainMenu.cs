using Virtual3D.States;
using Virtual3D.Draw;
using OpenTK.Windowing.Common;
using OpenTK.Mathematics;
using Virtual3D.UI;
using System;
using Virtual3D.Core;

namespace Y.States
{
    /// <summary>
    /// Main menu: background image + UI. No legacy OpenGL FX shaders.
    /// </summary>
    public class SMainMenu : State
    {
        private Draw2D? _fallbackRenderer;
        private Tex2D? _backgroundTex;
        private float _fadeTimer = 0;
        private const float FadeDuration = 2.0f;
        private float _screenAlpha = 0;
        private bool _isTransitioning = false;

        public override void InitState()
        {
            base.InitState();

            int w = Math.Max(1, Window.ClientSize.X);
            int h = Math.Max(1, Window.ClientSize.Y);
            GameManager.ScreenSize = new Vector2(w, h);

            // Preview runs with CurrentRunMode=Playing; allow menu buttons to receive clicks.
            UI.AllowInputDuringPlay = true;
            UI.Host = Window;

            if (GameManager.Renderer == null)
                _fallbackRenderer = new Draw2D(w, h);

            _backgroundTex = ResourceManager.LoadTexture("game/images/menu/title1.png");
            _backgroundTex?.EnsureGpuUpload();

            GameUI.CurrentFont = ResourceManager.LoadFont("game/UI/menufont.ttf", 24) ?? GameUI.CurrentFont;

            GameUI.CurrentTheme = new UITheme
            {
                ButtonMid = ResourceManager.LoadTexture("game/UI/Theme/BlueOcean/ButtonMid.png"),
                ButtonTextColor = Vector4.One,
                TextColor = Vector4.One
            };

            var collection = ResourceManager.LoadUI("ui/mainmenu.ui", Window.ClientSize);
            Console.WriteLine($"[SMainMenu] Loaded UI collection. Roots count: {collection.Count}");
            foreach (var root in collection)
            {
                Console.WriteLine($"[SMainMenu] Collection Root: {root.GetType().Name} (Name: {root.Name})");
            }
            UI.AddCollection(collection);

            var newGameBtn = collection.FindControl<TextButton>("New Game");
            if (newGameBtn != null)
            {
                Console.WriteLine("[SMainMenu] Found New Game button.");
                newGameBtn.OnClick = () =>
                {
                    Console.WriteLine("[SMainMenu] New Game button clicked.");
                    if (!_isTransitioning)
                    {
                        Console.WriteLine("[SMainMenu] Starting transition to StarWingNewGame.");
                        _isTransitioning = true;
                        Window.ThemeMusic.FadeTo(0f, 1.0f);
                    }
                };
            }
            else
            {
                Console.WriteLine("[SMainMenu] ERROR: Could not find New Game button in UI collection!");
            }

            var exitBtn = collection.FindControl<TextButton>("Exit To OS");
            if (exitBtn != null)
            {
                Console.WriteLine("[SMainMenu] Found Exit To OS button.");
                exitBtn.OnClick = () => Window.Close();
            }
        }

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);

            if (_isTransitioning)
            {
                _screenAlpha += (float)args.Time;
                if (_screenAlpha >= 1.0f)
                {
                    _screenAlpha = 1.0f;
                    Console.WriteLine("[SMainMenu] Transition complete. Pushing StarWingNewGame.");
                    Window.PopState();
                    var nextState = ResourceManager.GetState("StarWingNewGame");
                    if (nextState != null)
                        Window.PushState(nextState);
                    else
                        Console.WriteLine("[SMainMenu] ERROR: Could not load StarWingNewGame.");
                }
                return;
            }

            _fadeTimer += (float)args.Time;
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

            renderer.DrawRect(Vector2.Zero, new Vector2(w, h), new Vector4(0, 0, 0, 1), null, BlendMode.Solid);

            if (_backgroundTex != null)
            {
                _backgroundTex.EnsureGpuUpload();
                float alpha = Math.Clamp(_fadeTimer / FadeDuration, 0, 1);

                float scaleX = (float)w / Math.Max(1, _backgroundTex.Width);
                float scaleY = (float)h / Math.Max(1, _backgroundTex.Height);
                float scale = Math.Min(scaleX, scaleY);

                Vector2 size = new Vector2(_backgroundTex.Width * scale, _backgroundTex.Height * scale);
                Vector2 pos = new Vector2((w - size.X) * 0.5f, (h - size.Y) * 0.5f);

                renderer.DrawRect(pos, size, new Vector4(1, 1, 1, alpha), _backgroundTex);
            }

            UI.Render(renderer);

            if (_isTransitioning && _screenAlpha > 0f)
            {
                renderer.DrawRect(
                    Vector2.Zero,
                    new Vector2(w, h),
                    new Vector4(0, 0, 0, Math.Clamp(_screenAlpha, 0f, 1f)),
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
        }
    }
}
