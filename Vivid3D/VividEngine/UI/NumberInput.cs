using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using System;
using System.Globalization;
using Vivid3D.Draw;
using Vivid3D.Input;

namespace Vivid3D.UI
{
    public class NumberInput : TextInput
    {
        private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

        // Up/down spinner strip on the right edge.
        private const float SpinnerWidth = 16f;
        private const float SpinnerInitialRepeat = 0.4f;
        private const float SpinnerRepeatInterval = 0.05f;

        private double _value;
        private bool _isEditing;

        private float _increment = 1.0f;
        private bool _incrementIsManual;

        // Spinner interaction state: +1 = up half, -1 = down half, 0 = none.
        private int _hoverSpin;
        private int _heldSpin;
        private float _spinHoldTimer;
        private bool _spinHoldRepeating;

        public bool IsEditing => _isEditing;

        /// <summary>
        /// Step used by the spinner arrows and Up/Down keys. When not set explicitly it is derived
        /// from the Min/Max range (nice 1/2/5 × 10^n step giving roughly 100 steps across the range).
        /// </summary>
        public float Increment
        {
            get => _incrementIsManual ? _increment : GetAutoIncrement();
            set
            {
                _increment = value;
                _incrementIsManual = true;
            }
        }

        public float Min { get; set; } = float.MinValue;
        public float Max { get; set; } = float.MaxValue;
        public float DefaultValue { get; set; } = 0.0f;
        public double EmptyValue { get; set; } = 0.0;
        public bool IntegerMode { get; set; }
        public int DecimalPlaces { get; set; } = 3;

        public double Value
        {
            get => _value;
            set => SetValue(value, notify: true);
        }

        public NumberInput()
        {
            _value = DefaultValue;
            CanBeEdited = true;
            base.Text = FormatDisplay(_value);
        }

        /// <summary>Up/down stepper strip. Off for dense editors (vector components): no strip, wider text area, cheaper draw/update. Up/Down keys and scrubbing still work.</summary>
        public bool ShowSpinner { get; set; } = true;

        protected override float TextPaddingRight => ShowSpinner ? 4f + SpinnerWidth : 4f;

        /// <summary>Square corners so neighbouring fields in a vector row join without notches.</summary>
        public bool SquareCorners { get; set; }

        protected override float FieldCornerRadius => SquareCorners ? 0f : base.FieldCornerRadius;

        public override void OnMouseDown(MouseButton button)
        {
            // Spinner presses are handled in OnUpdate (polled), so they never start a text-selection drag.
            if (ShowSpinner && button == MouseButton.Left && SpinnerAt(GetLocalMouse()) != 0)
                return;

            base.OnMouseDown(button);
        }

        public override void OnMouseUp(MouseButton button)
        {
            base.OnMouseUp(button);
            if (button == MouseButton.Left)
                _heldSpin = 0;
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
            if (!ShowSpinner)
            {
                if (_isHovered)
                    CursorKind = UICursorKind.IBeam;
                return;
            }


            _hoverSpin = _isHovered ? SpinnerAt(GetLocalMouse()) : 0;

            // Plain arrow cursor over the spinner, text cursor over the number.
            if (_isHovered)
                CursorKind = _hoverSpin != 0 ? null : UICursorKind.IBeam;

            if (_heldSpin == 0 && _hoverSpin != 0 && GameInput.IsButtonPressed((int)MouseButton.Left))
            {
                Focus();
                _heldSpin = _hoverSpin;
                _spinHoldTimer = 0f;
                _spinHoldRepeating = false;
                NudgeValue(_heldSpin);
            }

            if (_heldSpin != 0)
            {
                // Release may have happened over another control; poll the button directly.
                if (!GameInput.IsButtonDown((int)MouseButton.Left))
                {
                    _heldSpin = 0;
                    return;
                }

                _spinHoldTimer += Math.Max(0.0001f, (float)args.Time);
                float threshold = _spinHoldRepeating ? SpinnerRepeatInterval : SpinnerInitialRepeat;
                if (_spinHoldTimer >= threshold)
                {
                    _spinHoldTimer -= threshold;
                    _spinHoldRepeating = true;
                    NudgeValue(_heldSpin);
                }
            }
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            base.OnRender(renderer, font);
            if (ShowSpinner)
                DrawSpinner(renderer);
        }

        private Vector2 GetLocalMouse()
        {
            Vector2 mouse = OwnerUI != null ? OwnerUI.LocalMousePosition : GameInput.MousePosition;
            return mouse - GetAbsolutePosition();
        }

        /// <summary>Returns +1 for the up half, -1 for the down half, 0 when outside the spinner strip.</summary>
        private int SpinnerAt(Vector2 local)
        {
            if (!ShowSpinner) return 0;
            if (local.X < Size.X - SpinnerWidth || local.X > Size.X) return 0;
            if (local.Y < 0f || local.Y > Size.Y) return 0;
            return local.Y < Size.Y * 0.5f ? 1 : -1;
        }

        private void DrawSpinner(Draw2D renderer)
        {
            var theme = GameUI.CurrentTheme;
            float x0 = Size.X - SpinnerWidth;
            float h = Size.Y;
            float mid = h * 0.5f;

            // Prominent stepper: each half is a visible button. Rest = soft fill, hover = brighter,
            // pressed = accent fill with a full-strength glyph.
            bool anyHover = _isHovered;
            for (int spin = 1; spin >= -1; spin -= 2)
            {
                bool pressed = _heldSpin == spin;
                bool hovered = _hoverSpin == spin;

                float top = spin > 0 ? 1f : mid + 1f;
                float bottom = spin > 0 ? mid - 1f : h - 1f;
                Vector2 pos = new Vector2(x0 + 1f, top);
                Vector2 size = new Vector2(SpinnerWidth - 2f, bottom - top);

                Vector4 fill;
                if (pressed)
                    fill = theme.ButtonSelectedBorderColor;
                else if (hovered)
                    fill = Vector4.Lerp(theme.InputBorderColor, theme.TextColor, 0.35f);
                else
                    fill = Vector4.Lerp(theme.InputBgColor, theme.InputBorderColor, anyHover ? 0.9f : 0.6f);

                renderer.DrawRoundedRect(pos, size, fill, 3f);
            }

            Vector4 glyph;
            if (_heldSpin != 0)
                glyph = Vector4.One;
            else
                glyph = theme.TextColor;
            glyph.W = _heldSpin != 0 ? 1f : (anyHover ? 1f : 0.75f);

            DrawArrow(renderer, new Vector2(x0 + SpinnerWidth * 0.5f, mid * 0.5f + 0.5f), up: true, _hoverSpin == 1 || _heldSpin == 1 ? glyph : Dim(glyph));
            DrawArrow(renderer, new Vector2(x0 + SpinnerWidth * 0.5f, mid + (h - mid) * 0.5f - 0.5f), up: false, _hoverSpin == -1 || _heldSpin == -1 ? glyph : Dim(glyph));
        }

        private static Vector4 Dim(Vector4 c) => new Vector4(c.X, c.Y, c.Z, c.W * 0.7f);

        private static void DrawArrow(Draw2D renderer, Vector2 center, bool up, Vector4 color)
        {
            const float halfW = 3.2f;
            const float halfH = 2.0f;
            float tipY = up ? -halfH : halfH;
            float baseY = -tipY;
            Vector2 tip = center + new Vector2(0f, tipY);
            Vector2 left = center + new Vector2(-halfW, baseY);
            Vector2 right = center + new Vector2(halfW, baseY);
            renderer.DrawLine(left, tip, color, 1.5f);
            renderer.DrawLine(tip, right, color, 1.5f);
        }

        /// <summary>
        /// Picks a "nice" step (1, 2, 5 × 10^n) so the range is covered by roughly 100 steps,
        /// never finer than the displayed precision. Falls back to 1 for unbounded ranges.
        /// </summary>
        private float GetAutoIncrement()
        {
            double range = (double)Max - Min;
            if (!(range > 0) || double.IsInfinity(range) || range > 1e30)
                return 1f;

            double minStep = IntegerMode ? 1.0 : (DecimalPlaces >= 0 ? Math.Pow(10, -DecimalPlaces) : 1e-6);
            double raw = Math.Max(range / 100.0, minStep);

            double magnitude = Math.Pow(10, Math.Floor(Math.Log10(raw)));
            double normalized = raw / magnitude;
            double nice = normalized <= 1.0 ? 1.0 : normalized <= 2.0 ? 2.0 : normalized <= 5.0 ? 5.0 : 10.0;
            double step = nice * magnitude;

            if (IntegerMode)
                step = Math.Max(1.0, Math.Round(step));

            return (float)step;
        }

        public override string Text
        {
            get => base.Text;
            set
            {
                if (_isEditing)
                {
                    base.Text = NormalizeEditText(value);
                    return;
                }

                if (TryParseNumber(value, IntegerMode, out double parsed))
                    SetValue(parsed, notify: false);
                else if (!string.IsNullOrEmpty(value))
                    base.Text = NormalizeEditText(value);
            }
        }

        public void SetValue(double value, bool notify = true)
        {
            _value = Clamp(value);
            if (IntegerMode)
                _value = Math.Round(_value);

            if (!_isEditing)
            {
                string formatted = FormatDisplay(_value);
                if (base.Text != formatted)
                    base.Text = formatted;
            }

            if (notify)
                OnTextChanged?.Invoke(FormatDisplay(_value));
        }

        public override void OnFocused()
        {
            _isEditing = true;
            base.OnFocused();
            _selectionStart = 0;
            _cursorPos = Text.Length;
        }

        protected override void BeforeFocusLost()
        {
            CommitEdit();
        }

        protected override void HandleKeyboardInput(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            bool control = GameInput.IsKeyDown(Keys.LeftControl) || GameInput.IsKeyDown(Keys.RightControl);
            if (!control)
            {
                if (GameInput.IsKeyPressed(Keys.Up))
                {
                    NudgeValue(1);
                    return;
                }

                if (GameInput.IsKeyPressed(Keys.Down))
                {
                    NudgeValue(-1);
                    return;
                }
            }

            base.HandleKeyboardInput(args);
        }

        protected override bool IsValidChar(char c)
        {
            if (char.IsDigit(c))
                return true;

            // Decimal separators are float-only.
            if (c == '.' || c == ',')
                return !IntegerMode;

            if (c == '-')
                return true;

            return false;
        }

        protected override void SetTextDirect(string text)
        {
            _isEditing = true;
            base.Text = NormalizeEditText(text);
        }

        protected override string ValidateText(string text)
        {
            if (string.IsNullOrEmpty(text))
                return text;

            var builder = new System.Text.StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsDigit(c))
                {
                    builder.Append(c);
                    continue;
                }

                if (!IntegerMode && (c == '.' || c == ',') && !builder.ToString().Contains('.'))
                {
                    builder.Append('.');
                    continue;
                }

                if (c == '-' && builder.Length == 0)
                    builder.Append(c);
            }

            return builder.ToString();
        }

        /// <summary>Commits in-progress typed text into <see cref="Value"/> (e.g. before reading from another control).</summary>
        public void CommitPendingEdit() => CommitEdit(reformat: !IsFocused);

        private bool _committing;

        private void CommitEdit() => CommitEdit(reformat: true);

        private void CommitEdit(bool reformat)
        {
            if (_committing || !_isEditing)
                return;

            _committing = true;
            try
            {
                double newValue;
                string editText = base.Text;
                if (string.IsNullOrWhiteSpace(editText))
                {
                    newValue = EmptyValue;
                }
                else if (TryParseNumber(editText, IntegerMode, out double parsed))
                {
                    newValue = parsed;
                }
                else
                {
                    newValue = _value;
                }

                _value = Clamp(newValue);
                if (IntegerMode)
                    _value = Math.Round(_value);

                string formatted = FormatDisplay(_value);
                if (reformat)
                {
                    _isEditing = false;
                    if (base.Text != formatted)
                        base.Text = formatted;
                    ClampCursorToText();
                }

                OnTextChanged?.Invoke(formatted);
            }
            finally
            {
                _committing = false;
            }
        }

        private void NudgeValue(int direction)
        {
            double current = _value;
            if (_isEditing && TryParseNumber(base.Text, IntegerMode, out double parsed))
                current = parsed;

            SetValue(current + direction * Increment, notify: true);

            if (IsFocused)
            {
                _isEditing = true;
                base.Text = FormatDisplay(_value);
                _selectionStart = 0;
                _cursorPos = Text.Length;
            }
        }

        private double Clamp(double value)
        {
            return Math.Clamp(value, Min, Max);
        }

        private string FormatDisplay(double value)
        {
            if (IntegerMode)
                return ((long)Math.Round(value)).ToString(Culture);

            if (DecimalPlaces < 0)
                return value.ToString("0.######", Culture);

            if (DecimalPlaces == 0)
                return Math.Round(value, MidpointRounding.AwayFromZero).ToString(Culture);

            double rounded = Math.Round(value, DecimalPlaces, MidpointRounding.AwayFromZero);
            return rounded.ToString("0." + new string('#', DecimalPlaces), Culture);
        }

        private static string NormalizeEditText(string text)
        {
            return text?.Replace(',', '.') ?? "";
        }

        private static bool TryParseNumber(string text, bool integerMode, out double result)
        {
            result = 0;
            if (string.IsNullOrWhiteSpace(text))
                return false;

            text = text.Trim().Replace(',', '.');

            if (text == "-" || text == "." || text == "-.")
                return false;

            var styles = integerMode ? NumberStyles.Integer : NumberStyles.Float;
            return double.TryParse(text, styles, Culture, out result);
        }
    }
}
