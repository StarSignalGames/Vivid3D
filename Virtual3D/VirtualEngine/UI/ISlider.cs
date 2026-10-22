using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Draw;
using Virtual3D.Input;
using System;
using System.ComponentModel;

namespace Virtual3D.UI
{
    public class ISlider : UIControl
    {
        private float _value = 0.5f;

        [ShowInEditor]
        [Category("State")]
        [Range(0f, 1f)]
        public float Value
        {
            get => _value;
            set
            {
                float clamped = Math.Clamp(value, 0.0f, 1.0f);
                if (_value != clamped)
                {
                    _value = clamped;
                    OnValueChanged?.Invoke(_value);
                }
            }
        }

        /// <summary>
        /// When set (0–1), fill is drawn from this origin to <see cref="Value"/>
        /// instead of from the left edge. Used for bipolar property ranges (min &lt; 0 &lt; max).
        /// </summary>
        [Browsable(false)]
        public float? FillOrigin { get; set; }

        [Browsable(false)]
        public Action<float>? OnValueChanged;
        [Browsable(false)]
        public Action<float>? OnDragEnd;
        [Browsable(false)]
        public Action? OnRightClick;

        private bool _isDragging;
        private float _hotT;

        public ISlider()
        {
            Size = new Vector2(100, 26);
            CanBeEdited = true;
        }

        public override void OnMouseDown(MouseButton button)
        {
            base.OnMouseDown(button);
            if (button == MouseButton.Right)
            {
                OnRightClick?.Invoke();
                return;
            }

            if (button == MouseButton.Left)
                BeginDrag();
        }

        public override void OnMouseMove(Vector2 position)
        {
            base.OnMouseMove(position);
            if (_isDragging && GameUI.MouseLockedControl == this && GameInput.IsButtonDown((int)MouseButton.Left))
                UpdateValueFromMouse();
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);

            // GameUI drives OnUpdate, not Update(float dt). End drag as soon as LMB is up,
            // even if release happened over another control and OnMouseUp was missed.
            if (_isDragging && !GameInput.IsButtonDown((int)MouseButton.Left))
                EndDrag();

            float dt = Math.Max(0.0001f, (float)args.Time);
            _hotT = UIAnim.Approach(_hotT, (_isHovered || _isDragging) ? 1f : 0f, dt, UIAnim.Fast);
        }

        public override void OnMouseUp(MouseButton button)
        {
            base.OnMouseUp(button);
            if (button == MouseButton.Left)
                EndDrag();
        }

        private void BeginDrag()
        {
            // Steal capture from a stale slider lock (e.g. released over another slider).
            if (GameUI.MouseLockedControl is ISlider other && other != this)
                other.EndDrag();

            _isDragging = true;
            GameUI.MouseLockedControl = this;
            UpdateValueFromMouse();
        }

        private void EndDrag()
        {
            bool wasDragging = _isDragging;
            _isDragging = false;

            if (GameUI.MouseLockedControl == this)
                GameUI.MouseLockedControl = null;

            if (wasDragging)
                OnDragEnd?.Invoke(_value);
        }

        /// <summary>Called by GameUI when LMB is up but this slider still holds the mouse lock.</summary>
        public void ForceEndDrag() => EndDrag();

        private float TrackInset => GameUI.CurrentTheme.FlatChrome ? 7f : 2f;

        private void UpdateValueFromMouse()
        {
            float inset = TrackInset;
            float usableW = Math.Max(1f, Size.X - inset * 2f);
            Value = Math.Clamp((LocalMouseHit.X - inset) / usableW, 0f, 1f);
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            Vector4 accent = theme.TabActiveHeaderLineColor;
            bool active = _isHovered || _isDragging;

            if (theme.FlatChrome)
            {
                float inset = TrackInset;
                float trackH = 2f;
                float trackY = (Size.Y - trackH) * 0.5f;
                float trackW = Math.Max(0f, Size.X - inset * 2f);
                Vector2 trackPos = new Vector2(inset, trackY);
                float trackRadius = trackH * 0.5f;
                Vector4 track = theme.SliderTrackBgTopColor;
                if (trackW > 0.5f)
                    renderer.DrawRoundedRect(trackPos, new Vector2(trackW, trackH), track, trackRadius, BlendMode.Solid);

                DrawFill(renderer, trackPos, trackW, trackH, trackRadius, accent);

                float thumbR = 5f + _hotT;
                float thumbD = thumbR * 2f;
                float thumbX = inset + trackW * Value - thumbR;
                Vector2 thumbPos = new Vector2(thumbX, (Size.Y - thumbD) * 0.5f);
                Vector4 thumbFill = _isDragging ? theme.ButtonPressedTopColor : Vector4.Lerp(theme.ButtonNormalTopColor, theme.ButtonHoverTopColor, _hotT);
                Vector4 thumbBorder = Vector4.Lerp(theme.ButtonNormalBorderColor, accent, 0.35f + 0.45f * _hotT);
                renderer.DrawRoundedRect(thumbPos, new Vector2(thumbD, thumbD), thumbFill, thumbR, BlendMode.Solid);
                renderer.DrawRoundedRectOutline(thumbPos, new Vector2(thumbD, thumbD), thumbBorder, thumbR, 1f, BlendMode.Solid);
                return;
            }

            float insetLegacy = 2f;
            float trackHLegacy = 7f;
            float trackYLegacy = (Size.Y - trackHLegacy) * 0.5f;
            float trackWLegacy = Math.Max(0f, Size.X - insetLegacy * 2f);
            Vector2 trackPosLegacy = new Vector2(insetLegacy, trackYLegacy);
            float trackRadiusLegacy = trackHLegacy * 0.5f;

            Vector4 trackTop = ScaleColor(theme.SliderTrackBgTopColor, 0.95f);
            Vector4 trackBottom = ScaleColor(theme.SliderTrackBgBottomColor, 0.90f);

            if (trackWLegacy > 0.5f)
            {
                renderer.DrawRoundedRectGradientVertical(trackPosLegacy, new Vector2(trackWLegacy, trackHLegacy), trackTop, trackBottom, trackRadiusLegacy, BlendMode.Solid);
                renderer.DrawRoundedRectOutline(trackPosLegacy, new Vector2(trackWLegacy, trackHLegacy), theme.SliderTrackBorderColor * new Vector4(1f, 1f, 1f, 0.75f), trackRadiusLegacy, 1.0f, BlendMode.Solid);
            }

            Vector4 fillTop = Vector4.Lerp(theme.SliderFillTopColor, accent * new Vector4(0.78f, 0.78f, 0.78f, 1f) + new Vector4(0.08f, 0.08f, 0.10f, 0f), 0.82f);
            Vector4 fillBottom = Vector4.Lerp(theme.SliderFillBottomColor, accent * new Vector4(0.56f, 0.56f, 0.56f, 1f) + new Vector4(0.04f, 0.04f, 0.06f, 0f), 0.82f);
            DrawFill(renderer, trackPosLegacy, trackWLegacy, trackHLegacy, trackRadiusLegacy, fillTop, fillBottom);

            float handleW = active ? 9f : 7f;
            float handleH = active ? 16f : 14f;
            float handleTravel = Math.Max(0f, trackWLegacy - handleW);
            float handleX = insetLegacy + handleW * 0.5f + handleTravel * Value;
            Vector2 handlePos = new Vector2(handleX - handleW * 0.5f, (Size.Y - handleH) * 0.5f);
            float handleRadius = 3f;

            Vector4 handleTop = _isDragging ? theme.ButtonPressedTopColor : (active ? theme.ButtonHoverTopColor : theme.ButtonNormalTopColor);
            Vector4 handleBottom = _isDragging ? theme.ButtonPressedBottomColor : (active ? theme.ButtonHoverBottomColor : theme.ButtonNormalBottomColor);
            Vector4 handleBorder = _isDragging
                ? theme.ButtonPressedBorderColor
                : (active ? Vector4.Lerp(theme.ButtonHoverBorderColor, accent, 0.45f) : theme.ButtonNormalBorderColor);

            renderer.DrawRoundedRect(handlePos + new Vector2(0, 1), new Vector2(handleW, handleH), new Vector4(0f, 0f, 0f, 0.22f), handleRadius, BlendMode.Alpha);
            renderer.DrawRoundedRectGradientVertical(handlePos, new Vector2(handleW, handleH), handleTop, handleBottom, handleRadius, BlendMode.Solid);
            renderer.DrawRoundedRectOutline(handlePos, new Vector2(handleW, handleH), handleBorder, handleRadius, 1.0f, BlendMode.Solid);
        }

        public override void ResetInteractionState()
        {
            base.ResetInteractionState();
            _isDragging = false;
            if (GameUI.MouseLockedControl == this)
                GameUI.MouseLockedControl = null;
        }

        private void DrawFill(Draw2D renderer, Vector2 trackPos, float trackW, float trackH, float trackRadius, Vector4 color)
        {
            if (!TryGetFillSegment(trackW, out float fillX, out float fillW) || fillW <= 0.5f)
                return;

            float fillRadius = Math.Min(trackRadius, fillW * 0.5f);
            var fillPos = new Vector2(trackPos.X + fillX, trackPos.Y);
            renderer.DrawRoundedRect(fillPos, new Vector2(fillW, trackH), color, fillRadius, BlendMode.Solid);
        }

        private void DrawFill(Draw2D renderer, Vector2 trackPos, float trackW, float trackH, float trackRadius, Vector4 fillTop, Vector4 fillBottom)
        {
            if (!TryGetFillSegment(trackW, out float fillX, out float fillW) || fillW <= 0.5f)
                return;

            float fillRadius = Math.Min(trackRadius, fillW * 0.5f);
            var fillPos = new Vector2(trackPos.X + fillX, trackPos.Y);
            renderer.DrawRoundedRectGradientVertical(fillPos, new Vector2(fillW, trackH), fillTop, fillBottom, fillRadius, BlendMode.Solid);
            renderer.DrawRect(fillPos + new Vector2(1, 1), new Vector2(Math.Max(0f, fillW - 2), 1), new Vector4(1f, 1f, 1f, 0.12f), null, BlendMode.Alpha);
        }

        private bool TryGetFillSegment(float trackW, out float fillX, out float fillW)
        {
            float end = Math.Clamp(trackW * Value, 0f, trackW);
            if (FillOrigin is float originNorm)
            {
                float origin = Math.Clamp(trackW * originNorm, 0f, trackW);
                fillX = Math.Min(origin, end);
                fillW = Math.Abs(end - origin);
                return fillW > 0.01f;
            }

            fillX = 0f;
            fillW = end;
            return fillW > 0.01f;
        }

        private static Vector4 ScaleColor(Vector4 color, float factor) =>
            new Vector4(color.X * factor, color.Y * factor, color.Z * factor, color.W);
    }
}
