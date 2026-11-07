using OpenTK.Mathematics;
using Virtual3D.Draw;
using System;
using System.ComponentModel;

namespace Virtual3D.UI
{
    public class IProgressBar : UIControl
    {
        private float _progress;
        private float _visualProgress;

        [ShowInEditor]
        [Category("State")]
        [Range(0f, 1f)]
        public float Progress
        {
            get => _progress;
            set
            {
                _progress = MathHelper.Clamp(value, 0f, 1f);
                // Keep fill in sync when Progress is set after OnUpdate (e.g. load UI).
                if (!SmoothAnimation)
                    _visualProgress = _progress;
            }
        }

        [ShowInEditor]
        [Category("Appearance")]
        public bool ShowPercentage { get; set; } = true;

        [ShowInEditor]
        [Category("Appearance")]
        public bool SmoothAnimation { get; set; } = true;
        
        [ShowInEditor]
        [Category("Appearance")]
        public new Vector4 BackgroundColor { get; set; } = new Vector4(0.15f, 0.15f, 0.15f, 1.0f);

        [ShowInEditor]
        [Category("Appearance")]
        public Vector4 FillColor { get; set; } = new Vector4(0.2f, 0.6f, 1.0f, 1.0f);

        [ShowInEditor]
        [Category("Appearance")]
        public Vector4 BorderColor { get; set; } = new Vector4(0.3f, 0.3f, 0.3f, 1.0f);

        public override Vector2 DefaultSize => new Vector2(200, 20);
        public IProgressBar()
        {
            CanBeEdited = true;
            Size = DefaultSize;
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
            if (SmoothAnimation)
            {
                float t = MathHelper.Clamp((float)args.Time * 10.0f, 0f, 1f);
                _visualProgress = MathHelper.Lerp(_visualProgress, _progress, t);
                // Lerp asymptotes — snap when close so 100% fill can actually complete.
                if (Math.Abs(_visualProgress - _progress) < 0.002f)
                    _visualProgress = _progress;
            }
            else
            {
                _visualProgress = _progress;
            }
        }

        private int _pctCachedValue = int.MinValue;
        private Font? _pctCachedFont;
        private float _pctCachedScale = float.NaN;
        private string _pctCachedText = "";
        private Vector2 _pctCachedSize;

        public override void OnRender(Draw2D renderer, Font? font)
        {
            base.OnRender(renderer, font);

            // Using local coordinates (relative to Vector2.Zero)
            // because the renderer already has our world transform pushed.

            float display = MathHelper.Clamp(_visualProgress, 0f, 1f);
            var theme = GameUI.CurrentTheme;
            if (theme.FlatChrome)
            {
                float radius = Size.Y * 0.5f;
                Vector4 track = BackgroundColor.W > 0.01f ? BackgroundColor : theme.SliderTrackBgTopColor;
                Vector4 fill = FillColor.W > 0.01f ? FillColor : theme.ButtonSelectedBorderColor;
                renderer.DrawRoundedRect(Vector2.Zero, Size, track, radius, BlendMode.Solid);
                if (display > 0)
                {
                    float fillWidth = Size.X * display;
                    float fillRadius = Math.Min(radius, fillWidth * 0.5f);
                    renderer.DrawRoundedRect(Vector2.Zero, new Vector2(fillWidth, Size.Y), fill, fillRadius, BlendMode.Alpha);
                }
                renderer.DrawRoundedRectOutline(Vector2.Zero, Size, BorderColor, radius, 1.0f);
            }
            else
            {
                renderer.DrawRect(Vector2.Zero, Size, BackgroundColor, null, BlendMode.Solid);

                if (display > 0)
                {
                    float fillWidth = Size.X * display;
                    renderer.DrawRect(Vector2.Zero, new Vector2(fillWidth, Size.Y), FillColor, null, BlendMode.Alpha);

                    if (fillWidth > 2)
                        renderer.DrawRect(new Vector2(fillWidth - 2, 0), new Vector2(2, Size.Y), new Vector4(1, 1, 1, 0.3f), null);
                }

                renderer.DrawRectOutline(Vector2.Zero, Size, BorderColor, 1.0f);
            }

            // Draw percentage text — same value as fill (not the unsmoothed target).
            // Prefer play/game font when UseGameChrome (GamePlayer has no editor CurrentFont).
            Font? drawFont = GameUI.GetActiveFont(OwnerUI) ?? font ?? GameUI.CurrentFont;
            if (ShowPercentage && drawFont != null)
            {
                int percentage = (int)(display * 100f + 0.5f);
                float titleScale = TextScale * 0.8f;
                // Label text and its measurement only change when the whole percentage or font/scale does.
                if (percentage != _pctCachedValue || !ReferenceEquals(drawFont, _pctCachedFont) || titleScale != _pctCachedScale)
                {
                    _pctCachedValue = percentage;
                    _pctCachedFont = drawFont;
                    _pctCachedScale = titleScale;
                    _pctCachedText = $"{percentage}%";
                    _pctCachedSize = drawFont.MeasureString(_pctCachedText, titleScale);
                }
                string text = _pctCachedText;
                Vector2 textSize = _pctCachedSize;
                float textX = (Size.X - textSize.X) / 2;
                float textY = (Size.Y - drawFont.Height * titleScale) * 0.5f + drawFont.Ascent * titleScale;
                drawFont.DrawString(renderer, text, new Vector2(textX, textY), titleScale, Vector4.One);
            }
        }
    }
}
