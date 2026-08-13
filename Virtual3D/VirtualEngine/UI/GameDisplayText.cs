using System;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;

namespace Virtual3D.UI
{
    /// <summary>
    /// Fullscreen play-surface text overlay driven by <see cref="World.GameActionType.DisplayText"/>.
    /// Uses the scene GUI settings font (<see cref="GameUI.PlayFont"/> / <see cref="SceneGuiSettings"/>).
    /// Stays visible until <see cref="Clear"/> / Clear Display Text — no auto-timeout.
    /// </summary>
    public static class GameDisplayText
    {
        private const float DefaultFadeInDuration = 0.6f;
        /// <summary>Default on-screen size in pixels (readable title/body on typical viewports).</summary>
        public const float DefaultFontSize = 48f;

        private static string? _text;
        private static Vector2 _position;
        private static float _fontSize = DefaultFontSize;
        private static Vector4 _color = Vector4.One;
        private static bool _active;
        private static bool _fadeLeftToRight;
        private static float _fadeInDuration = DefaultFadeInDuration;
        private static float _fadeElapsed;
        private static float[]? _charAlphas;

        public static bool IsActive => _active && !string.IsNullOrEmpty(_text);

        /// <summary>True while the fade-in animation is still running.</summary>
        public static bool IsFadingIn =>
            _active && _fadeElapsed < _fadeInDuration - 0.001f;

        /// <summary>Fade-in length used by the current display (for event wait).</summary>
        public static float FadeInDuration => _fadeInDuration;

        /// <summary>
        /// Show text on the play surface until <see cref="Clear"/> is called.
        /// </summary>
        public static void Show(
            string? text,
            Vector2 position,
            float fontSize,
            Vector4 color,
            bool fadeLeftToRight = false,
            float fadeInDuration = DefaultFadeInDuration)
        {
            if (string.IsNullOrEmpty(text))
            {
                Clear();
                return;
            }

            _text = text;
            _position = position;
            _fontSize = fontSize > 0f ? fontSize : DefaultFontSize;
            _color = color;
            _fadeLeftToRight = fadeLeftToRight;
            _fadeInDuration = fadeInDuration > 0.001f ? fadeInDuration : DefaultFadeInDuration;
            _fadeElapsed = 0f;
            _active = true;

            if (_fadeLeftToRight)
            {
                _charAlphas = new float[text.Length];
                Array.Fill(_charAlphas, 0f);
            }
            else
            {
                _charAlphas = null;
            }
        }

        public static void Clear()
        {
            _text = null;
            _active = false;
            _fadeElapsed = 0f;
            _charAlphas = null;
        }

        public static void Update(float dt)
        {
            if (!_active)
                return;

            _fadeElapsed += dt;
            UpdateFadeAlphas();
        }

        private static void UpdateFadeAlphas()
        {
            if (_text == null || !_fadeLeftToRight)
                return;

            if (_charAlphas == null || _charAlphas.Length != _text.Length)
                _charAlphas = new float[_text.Length];

            int len = _text.Length;
            if (len == 0)
                return;

            float t = Math.Clamp(_fadeElapsed / _fadeInDuration, 0f, 1f);
            // Soft per-glyph window so the reveal sweeps left → right instead of popping.
            float window = Math.Max(1.5f, len * 0.15f);
            float head = t * (len + window);

            for (int i = 0; i < len; i++)
            {
                float local = (head - i) / window;
                _charAlphas[i] = Math.Clamp(local, 0f, 1f);
            }
        }

        public static void Render(Draw2D renderer, GameUI? ownerUi)
        {
            if (!IsActive || renderer == null)
                return;

            Font? font = GameUI.GetActiveFont(ownerUi) ?? GameUI.PlayFont ?? GameUI.CurrentFont;
            if (font == null)
                return;

            // FontSize is on-screen pixel height relative to the baked atlas size.
            float baked = font.PixelHeight > 1f ? font.PixelHeight : SceneGuiSettings.DefaultGameFontSize;
            float scale = _fontSize / baked;
            if (scale <= 0f)
                scale = 1f;

            Vector4 color = _color;
            if (!_fadeLeftToRight)
            {
                float a = Math.Clamp(_fadeElapsed / _fadeInDuration, 0f, 1f);
                color.W *= a;
                font.DrawString(renderer, _text!, _position, scale, color);
            }
            else
            {
                UpdateFadeAlphas();
                font.DrawString(renderer, _text!, _position, scale, color, _charAlphas);
            }
        }
    }
}
