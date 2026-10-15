using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Draw;
using Virtual3D.Input;
using System;

namespace Virtual3D.UI
{
    public class IVerticalScroller : UIControl
    {
        public const float GutterWidth = 16f;
        public const float RightInset = 2f;

        private const float CollapsedBarWidth = 3.5f;
        private const float ExpandedBarWidth = 10f;
        private const float ExpandSpeed = 16f;

        public float Value { get; set; } = 0.0f;
        public float ThumbSize { get; set; } = 20.0f;
        public Action<float>? OnValueChanged { get; set; }

        private bool _isDragging;
        private float _dragStartY;
        private float _dragStartValue;
        private float _expandT;
        private float _wheelHold;

        public float ExpandAmount => _expandT;

        /// <summary>
        /// Reveal and engage the thumb the same way hover/drag does, so mouse-wheel
        /// scrolling looks like the user is using the scrollbar.
        /// </summary>
        public void NotifyWheelActivity()
        {
            _wheelHold = 0.55f;
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);
            if (_isDragging && !GameInput.IsButtonDown((int)MouseButton.Left))
                EndDrag();
            _wheelHold = Math.Max(0f, _wheelHold - (float)args.Time);
            float target = (_isHovered || _isDragging || _wheelHold > 0f) ? 1f : 0f;
            float blend = 1f - MathF.Exp(-ExpandSpeed * Math.Max(0f, (float)args.Time));
            _expandT = MathHelper.Lerp(_expandT, target, blend);
        }

        private void GetThumbLayout(out float thumbY, out float thumbHeight, out float scrollableHeight)
        {
            float trackHeight = Math.Max(0f, Size.Y);
            // Track can shrink below the preferred 24px min during window snap/resize — never
            // pass min>max into Math.Clamp (throws ArgumentException).
            float minThumb = Math.Min(24f, trackHeight);
            thumbHeight = Math.Clamp(ThumbSize, minThumb, trackHeight);
            scrollableHeight = Math.Max(0f, trackHeight - thumbHeight);
            thumbY = scrollableHeight * Value;
        }

        private bool HitThumb(Vector2 mousePos, float thumbY, float thumbHeight) =>
            mousePos.Y >= thumbY && mousePos.Y <= thumbY + thumbHeight;

        public override void OnMouseDown(MouseButton button)
        {
            base.OnMouseDown(button);
            if (button != MouseButton.Left)
                return;

            GetThumbLayout(out float thumbY, out float thumbHeight, out float scrollableHeight);
            Vector2 mousePos = LocalMouseHit;

            if (HitThumb(mousePos, thumbY, thumbHeight))
            {
                _isDragging = true;
                _dragStartY = mousePos.Y;
                _dragStartValue = Value;
                return;
            }

            if (scrollableHeight > 0f)
            {
                float relativeY = mousePos.Y - (thumbHeight * 0.5f);
                Value = Math.Clamp(relativeY / scrollableHeight, 0.0f, 1.0f);
                OnValueChanged?.Invoke(Value);
            }

            _isDragging = true;
            _dragStartY = mousePos.Y;
            _dragStartValue = Value;
        }

        public override void OnMouseUp(MouseButton button)
        {
            base.OnMouseUp(button);
            if (button == MouseButton.Left)
                EndDrag();
        }

        public void ForceEndDrag() => EndDrag();

        private void EndDrag()
        {
            _isDragging = false;
            if (GameUI.MouseLockedControl == this)
                GameUI.MouseLockedControl = null;
        }

        public override bool ProcessInput(bool inputConsumed = false)
        {
            if (!IsVisible || !IsEnabled) return false;

            UpdateLocalMouseHit();

            if (_isDragging)
            {
                if (!GameInput.IsButtonDown((int)MouseButton.Left))
                {
                    EndDrag();
                    return true;
                }

                OnMouseMove(LocalMouseHit);
                return true;
            }

            return base.ProcessInput(inputConsumed);
        }

        public override void OnMouseMove(Vector2 position)
        {
            base.OnMouseMove(position);
            if (!_isDragging)
                return;

            GetThumbLayout(out _, out float thumbHeight, out float scrollableHeight);
            if (scrollableHeight <= 0f)
                return;

            float deltaY = position.Y - _dragStartY;
            Value = Math.Clamp(_dragStartValue + deltaY / scrollableHeight, 0.0f, 1.0f);
            OnValueChanged?.Invoke(Value);
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            Vector4 accent = theme.TabActiveHeaderLineColor;
            float expand = SmoothStep(_expandT);
            bool wheelEngaged = _wheelHold > 0f;
            bool engaged = expand > 0.02f || _isDragging || wheelEngaged;

            float trackW = Size.X;
            float trackH = Size.Y;
            if (trackW < 2f || trackH < 2f)
                return;

            GetThumbLayout(out float thumbY, out float thumbHeight, out float scrollableHeight);
            if (scrollableHeight <= 0.5f)
                return;

            float barW = MathHelper.Lerp(CollapsedBarWidth, ExpandedBarWidth, expand);
            float insetX = (trackW - barW) * 0.5f;
            float trackRadius = barW * 0.5f;
            Vector2 trackPos = new Vector2(insetX, 1f);
            Vector2 trackSize = new Vector2(barW, Math.Max(0f, trackH - 2f));

            float trackAlpha = MathHelper.Lerp(0f, (_isDragging || wheelEngaged) ? 0.78f : 0.62f, expand);
            bool flat = theme.FlatChrome;
            if (trackAlpha > 0.01f)
            {
                Vector4 trackTop = ScaleAlpha(theme.ScrollbarTrackTopColor, trackAlpha);
                if (flat)
                {
                    renderer.DrawRoundedRect(trackPos, trackSize, trackTop, trackRadius, BlendMode.Alpha);
                }
                else
                {
                    Vector4 trackBottom = ScaleAlpha(theme.ScrollbarTrackBottomColor, trackAlpha * 0.92f);
                    renderer.DrawRoundedRectGradientVertical(trackPos, trackSize, trackTop, trackBottom, trackRadius, BlendMode.Alpha);

                    if (engaged)
                    {
                        renderer.DrawRoundedRectOutline(
                            trackPos,
                            trackSize,
                            ScaleAlpha(theme.ScrollbarTrackBorderColor, trackAlpha * 0.7f),
                            trackRadius,
                            1.0f,
                            BlendMode.Alpha);
                    }
                }
            }

            float thumbInset = 0.5f;
            Vector2 thumbPos = new Vector2(insetX + thumbInset, thumbY + 1f);
            Vector2 thumbSize = new Vector2(Math.Max(2f, barW - thumbInset * 2f), thumbHeight);
            float thumbRadius = thumbSize.X * 0.5f;

            float thumbAlpha = MathHelper.Lerp(0.55f, 1f, expand);
            bool activeThumb = _isDragging || wheelEngaged;
            Vector4 thumbTop = activeThumb
                ? theme.ScrollbarThumbActiveTopColor
                : (engaged ? theme.ScrollbarThumbHoverTopColor : theme.ScrollbarThumbTopColor);
            Vector4 thumbBottom = activeThumb
                ? theme.ScrollbarThumbActiveBottomColor
                : (engaged ? theme.ScrollbarThumbHoverBottomColor : theme.ScrollbarThumbBottomColor);
            Vector4 thumbBorder = activeThumb
                ? Vector4.Lerp(theme.ScrollbarThumbActiveBorderColor, accent, 0.65f)
                : (engaged ? Vector4.Lerp(theme.ScrollbarThumbBorderColor, accent, 0.40f) : theme.ScrollbarThumbBorderColor);

            thumbTop = ScaleAlpha(thumbTop, thumbAlpha);
            thumbBottom = ScaleAlpha(thumbBottom, thumbAlpha);

            if (flat)
            {
                renderer.DrawRoundedRect(thumbPos, thumbSize, thumbTop, thumbRadius, BlendMode.Solid);
            }
            else
            {
                if (engaged)
                {
                    renderer.DrawRoundedRect(
                        thumbPos + new Vector2(0f, 1f),
                        thumbSize,
                        ScaleAlpha(theme.ScrollbarThumbShadowColor, expand),
                        thumbRadius,
                        BlendMode.Alpha);
                }

                renderer.DrawRoundedRectGradientVertical(thumbPos, thumbSize, thumbTop, thumbBottom, thumbRadius, BlendMode.Solid);

                if (engaged)
                {
                    renderer.DrawRoundedRectOutline(
                        thumbPos,
                        thumbSize,
                        ScaleAlpha(thumbBorder, activeThumb ? 1f : 0.85f),
                        thumbRadius,
                        1.0f,
                        BlendMode.Solid);

                    renderer.DrawRect(
                        thumbPos + new Vector2(1f, 1f),
                        new Vector2(Math.Max(0f, thumbSize.X - 2f), 1f),
                        new Vector4(1f, 1f, 1f, 0.12f * expand),
                        null,
                        BlendMode.Alpha);
                }
            }
        }

        public override void ResetInteractionState()
        {
            base.ResetInteractionState();
            _isDragging = false;
            _wheelHold = 0f;
        }

        private static float SmoothStep(float t)
        {
            t = Math.Clamp(t, 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        private static Vector4 ScaleAlpha(Vector4 color, float alpha) =>
            new Vector4(color.X, color.Y, color.Z, color.W * alpha);
    }
}
