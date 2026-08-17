using OpenTK.Windowing.GraphicsLibraryFramework;
using System;
using System.Globalization;
using Virtual3D.Input;

namespace Virtual3D.UI
{
    public class NumberInput : TextInput
    {
        private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

        private double _value;
        private bool _isEditing;

        public bool IsEditing => _isEditing;

        public float Increment { get; set; } = 1.0f;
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
