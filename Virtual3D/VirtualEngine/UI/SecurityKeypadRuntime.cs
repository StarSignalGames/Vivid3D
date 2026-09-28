using System;
using Virtual3D.Core;
using Virtual3D.World;

namespace Virtual3D.UI
{
    /// <summary>Optional bind settings for <see cref="SecurityKeypadRuntime.TryBind"/>.</summary>
    public sealed class SecurityKeypadBindOptions
    {
        /// <summary>2D one-shot on each accepted digit (not when the entry is already full).</summary>
        public string? KeySoundPath { get; set; }

        /// <summary>Played when four digits are entered and do not match <see cref="ExpectedCode"/>.</summary>
        public string? ErrorSoundPath { get; set; }

        /// <summary>Played when four digits match <see cref="ExpectedCode"/>.</summary>
        public string? SuccessSoundPath { get; set; }

        /// <summary>Expected 4-digit code (e.g. <c>1342</c>). Compared when the entry is full.</summary>
        public string? ExpectedCode { get; set; }

        /// <summary>Invoked after a matching code (success sound already played).</summary>
        public Action? OnSuccess { get; set; }

        /// <summary>Invoked after a mismatched code (error sound already played; entry is cleared).</summary>
        public Action? OnFailure { get; set; }
    }

    /// <summary>
    /// Binds a designer keypad <c>.ui</c> that uses the standard control names:
    /// <c>KEntry</c> (readout), <c>K1</c>–<c>K9</c> (and optional <c>K0</c>), <c>KCE</c>, <c>KEnter</c>.
    /// Digit presses fill <c>KEntry</c> left-to-right up to 4 digits; <c>KCE</c> resets to <c>0000</c>.
    /// When the entry is full, the code is checked against <see cref="SecurityKeypadBindOptions.ExpectedCode"/>.
    /// </summary>
    public static class SecurityKeypadRuntime
    {
        public const int CodeLength = 4;

        private static UICollection? _bound;
        private static TextPanel? _entry;
        private static readonly char[] _digits = { '0', '0', '0', '0' };
        private static int _cursor;
        private static string? _keySoundPath;
        private static string? _errorSoundPath;
        private static string? _successSoundPath;
        private static string? _expectedCode;
        private static Action? _onSuccess;
        private static Action? _onFailure;
        private static bool _evaluating;

        /// <summary>Current 4-digit readout (always length <see cref="CodeLength"/>).</summary>
        public static string CurrentCode => new string(_digits);

        /// <summary>How many digits have been entered since the last clear (0–4).</summary>
        public static int EnteredCount => _cursor;

        public static bool IsBound => _bound != null;

        /// <summary>
        /// If <paramref name="collection"/> looks like a security keypad, wire buttons and reset the entry.
        /// Returns false when required controls are missing (non-keypad overlays are ignored).
        /// </summary>
        public static bool TryBind(UICollection collection, SecurityKeypadBindOptions? options = null)
        {
            Detach();
            if (collection == null || collection.Count == 0)
                return false;

            var entry = FindNamed<TextPanel>(collection, "KEntry");
            if (entry == null)
                return false;

            bool anyDigit = false;
            for (int i = 0; i <= 9; i++)
            {
                if (FindNamed<UIControl>(collection, $"K{i}") != null)
                {
                    anyDigit = true;
                    break;
                }
            }

            if (!anyDigit)
                return false;

            _bound = collection;
            _entry = entry;
            _keySoundPath = NormalizeAudio(options?.KeySoundPath);
            _errorSoundPath = NormalizeAudio(options?.ErrorSoundPath);
            _successSoundPath = NormalizeAudio(options?.SuccessSoundPath);
            _expectedCode = NormalizeExpectedCode(options?.ExpectedCode);
            _onSuccess = options?.OnSuccess;
            _onFailure = options?.OnFailure;
            ResetCode();

            for (int i = 0; i <= 9; i++)
            {
                int digit = i;
                BindClick(FindNamed<UIControl>(collection, $"K{i}"), () => PressDigit(digit));
            }

            BindClick(FindNamed<UIControl>(collection, "KCE"), ClearEntry);
            BindClick(FindNamed<UIControl>(collection, "KEnter"), SubmitIfComplete);

            foreach (var root in collection)
            {
                if (root is IWindow window)
                {
                    window.OnClose = () =>
                    {
                        Detach();
                        GameManager.ClearActiveUI();
                    };
                    break;
                }
            }

            Console.WriteLine("[SecurityKeypad] Bound KEntry / K0–K9 / KCE / KEnter.");
            return true;
        }

        /// <summary>Backward-compatible bind with key-click sound only.</summary>
        public static bool TryBind(UICollection collection, string? keySoundPath)
            => TryBind(collection, new SecurityKeypadBindOptions { KeySoundPath = keySoundPath });

        public static void Detach()
        {
            if (_bound == null)
            {
                ClearBindState();
                return;
            }

            for (int i = 0; i <= 9; i++)
                BindClick(FindNamed<UIControl>(_bound, $"K{i}"), null);

            BindClick(FindNamed<UIControl>(_bound, "KCE"), null);
            BindClick(FindNamed<UIControl>(_bound, "KEnter"), null);

            foreach (var root in _bound)
            {
                if (root is IWindow window)
                {
                    window.OnClose = null;
                    break;
                }
            }

            _bound = null;
            ClearBindState();
        }

        private static void ClearBindState()
        {
            _entry = null;
            _cursor = 0;
            _keySoundPath = null;
            _errorSoundPath = null;
            _successSoundPath = null;
            _expectedCode = null;
            _onSuccess = null;
            _onFailure = null;
            _evaluating = false;
        }

        private static void PressDigit(int digit)
        {
            if (_entry == null || _cursor >= CodeLength || _evaluating)
                return;

            if (!string.IsNullOrEmpty(_keySoundPath))
                CurrentScene.PlaySound(_keySoundPath);

            _digits[_cursor++] = (char)('0' + digit);
            SyncEntryText();

            if (_cursor >= CodeLength)
                EvaluateCode();
        }

        private static void SubmitIfComplete()
        {
            if (_cursor >= CodeLength)
                EvaluateCode();
        }

        private static void EvaluateCode()
        {
            if (_evaluating || _cursor < CodeLength)
                return;

            _evaluating = true;
            try
            {
                string entered = CurrentCode;
                bool match = !string.IsNullOrEmpty(_expectedCode)
                    && string.Equals(entered, _expectedCode, StringComparison.Ordinal);

                if (match)
                {
                    if (!string.IsNullOrEmpty(_successSoundPath))
                        CurrentScene.PlaySound(_successSoundPath);
                    _onSuccess?.Invoke();
                }
                else
                {
                    if (!string.IsNullOrEmpty(_errorSoundPath))
                        CurrentScene.PlaySound(_errorSoundPath);
                    _onFailure?.Invoke();
                    ResetCode();
                }
            }
            finally
            {
                _evaluating = false;
            }
        }

        private static void ClearEntry()
        {
            if (_evaluating)
                return;
            ResetCode();
        }

        private static void ResetCode()
        {
            for (int i = 0; i < CodeLength; i++)
                _digits[i] = '0';
            _cursor = 0;
            SyncEntryText();
        }

        private static void SyncEntryText()
        {
            if (_entry != null)
                _entry.Text = CurrentCode;
        }

        private static string? NormalizeAudio(string? path)
            => string.IsNullOrWhiteSpace(path) ? null : ResourceManager.NormalizePath(path);

        private static string? NormalizeExpectedCode(string? code)
        {
            if (string.IsNullOrWhiteSpace(code))
                return null;

            string trimmed = code.Trim();
            if (trimmed.Length != CodeLength)
            {
                Console.WriteLine(
                    $"[SecurityKeypad] ExpectedCode '{trimmed}' length {trimmed.Length} (want {CodeLength}).");
            }

            return trimmed;
        }

        private static void BindClick(UIControl? control, Action? handler)
        {
            if (control == null)
                return;

            // IButton shadows OnClick — must set the derived property for clicks to fire.
            if (control is IButton button)
                button.OnClick = handler;
            else
                control.OnClick = handler;
        }

        private static T? FindNamed<T>(UICollection collection, string name) where T : UIControl
        {
            foreach (var root in collection)
            {
                var found = FindNamedRecursive<T>(root, name);
                if (found != null)
                    return found;
            }
            return null;
        }

        private static T? FindNamedRecursive<T>(UIControl control, string name) where T : UIControl
        {
            if (control is T match
                && string.Equals(control.Name, name, StringComparison.OrdinalIgnoreCase))
                return match;

            foreach (var child in control.Children)
            {
                if (child is UIControl ui)
                {
                    var found = FindNamedRecursive<T>(ui, name);
                    if (found != null)
                        return found;
                }
            }

            return null;
        }
    }
}
