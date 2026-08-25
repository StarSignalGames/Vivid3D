using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using OpenTK.Windowing.Common;
using Virtual3D.Draw;
using System;
using System.ComponentModel;

namespace Virtual3D.UI
{
    public class IToggleSwitch : UIControl
    {
        private const float LabelColumnWidth = 24f;
        private const float TrackWidth = 38f;
        private const float ContentLeft = 10f;
        private const float LabelTrackGap = 8f;

        private bool _isOn;
        private float _visualPos;
        private bool _isAnimating;

        /// <summary>When set, drawn instead of ON/OFF (multi-select mixed values).</summary>
        public string? StateTextOverride { get; set; }

        [ShowInEditor]
        [Category("State")]
        public bool IsOn
        {
            get => _isOn;
            set => SetIsOn(value, animate: false);
        }

        [Browsable(false)]
        public Action<bool>? OnValueChanged { get; set; }

        public override Vector2 DefaultSize => new Vector2(92, 24);

        public IToggleSwitch()
        {
            Size = DefaultSize;
            CanBeEdited = true;
            SnapVisualToState();
        }

        public void SetIsOn(bool value, bool animate)
        {
            if (_isOn == value)
                return;

            _isOn = value;
            if (animate)
                _isAnimating = true;
            else
                SnapVisualToState();
        }

        private void SnapVisualToState()
        {
            _visualPos = _isOn ? 1f : 0f;
            _isAnimating = false;
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);
            if (!_isAnimating)
                return;

            float target = _isOn ? 1f : 0f;
            _visualPos = MathHelper.Lerp(_visualPos, target, MathHelper.Clamp((float)args.Time * 20f, 0f, 1f));

            if (Math.Abs(_visualPos - target) < 0.01f)
            {
                _visualPos = target;
                _isAnimating = false;
            }
        }

        public override void OnMouseDown(MouseButton button)
        {
            base.OnMouseDown(button);
            if (button == MouseButton.Left && IsHovered)
            {
                StateTextOverride = null;
                SetIsOn(!_isOn, animate: true);
                OnValueChanged?.Invoke(_isOn);
            }
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            Vector4 accent = theme.TabActiveHeaderLineColor;
            float radius = theme.ButtonCornerRadius * 0.75f;

            Vector4 shellTop = theme.EnumBgColorTop;
            Vector4 shellBottom = theme.EnumBgColorBottom;
            if (_isHovered)
            {
                shellTop = Vector4.Clamp(shellTop * 1.12f, Vector4.Zero, Vector4.One);
                shellBottom = Vector4.Clamp(shellBottom * 1.12f, Vector4.Zero, Vector4.One);
            }

            renderer.DrawRoundedRectGradientVertical(Vector2.Zero, Size, shellTop, shellBottom, radius, BlendMode.Solid);
            renderer.DrawRect(new Vector2(1, 1), new Vector2(Size.X - 2, 1), new Vector4(1f, 1f, 1f, 0.06f), null, BlendMode.Alpha);
            renderer.DrawRect(new Vector2(0, Size.Y - 1), new Vector2(Size.X, 1), theme.TabBarSeparatorColor * new Vector4(1f, 1f, 1f, 0.65f), null, BlendMode.Solid);

            Vector4 border = _isHovered ? theme.EnumBorderHoverColor : theme.EnumBorderColor;
            renderer.DrawRoundedRectOutline(Vector2.Zero, Size, border, radius, 1.0f, BlendMode.Solid);

            if (_visualPos > 0.02f)
            {
                renderer.DrawRoundedRect(
                    new Vector2(1, 1),
                    new Vector2(3, Size.Y - 2),
                    accent * new Vector4(1f, 1f, 1f, 0.35f + _visualPos * 0.65f),
                    1.5f,
                    BlendMode.Solid);
            }

            Font? drawFont = theme.Font ?? font ?? GameUI.CurrentFont;
            float textScale = 0.52f;
            string stateText = !string.IsNullOrEmpty(StateTextOverride)
                ? StateTextOverride
                : (_visualPos > 0.5f ? "ON" : "OFF");
            float textY = drawFont != null
                ? (Size.Y - drawFont.Height * textScale) * 0.5f + drawFont.Ascent * textScale
                : (Size.Y - 10f) * 0.5f;

            if (drawFont != null)
            {
                Vector4 textColor = theme.PropHeaderTextColor * new Vector4(1f, 1f, 1f,
                    string.IsNullOrEmpty(StateTextOverride) ? (0.32f + _visualPos * 0.38f) : 0.85f);
                drawFont.DrawString(renderer, stateText, new Vector2(ContentLeft, textY), textScale, textColor);
            }

            float trackH = Size.Y - 10f;
            float trackX = ContentLeft + LabelColumnWidth + LabelTrackGap;
            Vector2 trackPos = new Vector2(trackX, (Size.Y - trackH) * 0.5f);
            float trackRadius = trackH * 0.5f;

            Vector4 offTop = theme.ToggleOffBgTopColor;
            Vector4 offBottom = theme.ToggleOffBgBottomColor;
            Vector4 onTop = BlendAccent(theme.ToggleOnBgTopColor, accent, 0.75f, 0.08f);
            Vector4 onBottom = BlendAccent(theme.ToggleOnBgBottomColor, accent, 0.58f, 0.04f);
            Vector4 trackTop = Vector4.Lerp(offTop, onTop, _visualPos);
            Vector4 trackBottom = Vector4.Lerp(offBottom, onBottom, _visualPos);
            Vector4 trackBorder = Vector4.Lerp(theme.ToggleOffBorderColor, accent, _visualPos * 0.85f);

            renderer.DrawRoundedRectGradientVertical(trackPos, new Vector2(TrackWidth, trackH), trackTop, trackBottom, trackRadius, BlendMode.Solid);
            renderer.DrawRoundedRectOutline(trackPos, new Vector2(TrackWidth, trackH), trackBorder, trackRadius, 1.0f, BlendMode.Solid);
            renderer.DrawRect(trackPos + new Vector2(2, 1), new Vector2(TrackWidth - 4, 1), new Vector4(1f, 1f, 1f, 0.08f * (1f - _visualPos * 0.4f)), null, BlendMode.Alpha);

            float pad = 2.5f;
            float thumbRadius = (trackH - pad * 2) * 0.5f;
            float minX = trackPos.X + pad + thumbRadius;
            float maxX = trackPos.X + TrackWidth - pad - thumbRadius;
            float thumbX = MathHelper.Lerp(minX, maxX, _visualPos);
            Vector2 thumbCenter = new Vector2(thumbX, Size.Y * 0.5f);

            Vector4 thumbTop = _isHovered ? theme.ButtonHoverTopColor : theme.ButtonNormalTopColor;
            Vector4 thumbBottom = _isHovered ? theme.ButtonHoverBottomColor : theme.ButtonNormalBottomColor;
            Vector4 thumbBorder = _isOn ? Vector4.Lerp(theme.ButtonNormalBorderColor, accent, 0.55f) : theme.ButtonNormalBorderColor;

            renderer.DrawCircle(thumbCenter + new Vector2(0, 1), thumbRadius, theme.ToggleThumbShadowColor, 24);
            renderer.DrawCircle(thumbCenter, thumbRadius, thumbBottom, 24);
            renderer.DrawCircle(thumbCenter + new Vector2(0, -thumbRadius * 0.18f), thumbRadius * 0.78f, thumbTop, 24);
            renderer.DrawCircleOutline(thumbCenter, thumbRadius, thumbBorder, 1.0f, 24);
        }

        private static Vector4 BlendAccent(Vector4 fallback, Vector4 accent, float accentWeight, float lift)
        {
            Vector4 blended = Vector4.Lerp(fallback, accent, accentWeight);
            return new Vector4(
                Math.Min(blended.X + lift, 1f),
                Math.Min(blended.Y + lift, 1f),
                Math.Min(blended.Z + lift, 1f),
                blended.W);
        }
    }
}
