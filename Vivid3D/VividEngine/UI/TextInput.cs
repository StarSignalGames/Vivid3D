using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Vivid3D.Draw;
using Vivid3D.Input;
using System;
using System.ComponentModel;

namespace Vivid3D.UI
{
    public class TextInput : UIControl
    {
        public override Vector2 DefaultSize => new Vector2(150, 24);

        [ShowInEditor]
        [Category("Appearance")]
        public string Placeholder { get; set; } = "";

        [Browsable(false)]
        public Action<string>? OnValueChanged { get; set; }

        [Browsable(false)]
        public new bool IsFocused { get; private set; }

        [ShowInEditor]
        [Category("Appearance")]
        public new Vector4 BackgroundColor { get; set; } = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);

        [ShowInEditor]
        [Category("Appearance")]
        public Vector4 FocusedBackgroundColor { get; set; } = new Vector4(0.18f, 0.22f, 0.26f, 1.0f);

        [ShowInEditor]
        [Category("Appearance")]
        public Vector4 SelectionColor { get; set; } = new Vector4(0.1f, 0.4f, 0.7f, 0.6f);

        [ShowInEditor]
        [Category("Appearance")]
        public Vector4 BorderColor { get; set; } = new Vector4(0.3f, 0.3f, 0.32f, 1.0f);

        [ShowInEditor]
        [Category("Appearance")]
        public Vector4 CursorColor { get; set; } = Vector4.One;

        [Browsable(false)]
        public Action<string>? OnTextChanged { get; set; }
        [Browsable(false)]
        public Action<string>? OnFocusGained { get; set; }
        [Browsable(false)]
        public Action<string>? OnFocusLost { get; set; }
        [Browsable(false)]
        public Action<string>? OnEnter { get; set; }

        /// <summary>When true, unfocused text is scrolled to show the trailing end (e.g. long folder paths).</summary>
        [ShowInEditor]
        [Category("Behavior")]
        public bool ScrollToEndWhenUnfocused { get; set; }
        
        public int CursorPos 
        { 
            get => _cursorPos; 
            set => _cursorPos = Math.Clamp(value, 0, Text.Length); 
        }
        protected int _cursorPos = 0;

        public int SelectionStart
        {
            get => _selectionStart;
            set => _selectionStart = Math.Clamp(value, 0, Text.Length);
        }
        protected int _selectionStart = 0; // The anchor point where dragging started
        protected float _blinkTimer;
        protected float _scrollOffset;
        protected bool _isDragging;

        protected void ClampCursorToText()
        {
            int len = (Text ?? "").Length;
            if (_cursorPos > len) _cursorPos = len;
            else if (_cursorPos < 0) _cursorPos = 0;
            if (_selectionStart > len) _selectionStart = len;
            else if (_selectionStart < 0) _selectionStart = 0;
        }

        private Keys _repeatingKey = Keys.Unknown;
        private float _keyRepeatTimer;
        private const float InitialRepeatDelay = 0.5f;
        private const float RepeatInterval = 0.05f;

        public override void ActivateFirst()
        {
            if (OwnerUI != null) GameUI.FocusedControl = this;
        }

        public override void OnFocused()
        {
            IsFocused = true;
            _selectionStart = 0;
            _cursorPos = Text.Length;
            _blinkTimer = 0;
            OnFocusGained?.Invoke(Text);
        }

        public override void OnUnfocused()
        {
            BeforeFocusLost();
            IsFocused = false;
            _scrollOffset = 0f;
            OnFocusLost?.Invoke(Text);
        }

        private string? _fitText; private float _fitW = -1f, _fitScale; private bool _fitResult;

        /// <summary>True when the unfocused text (or placeholder) fits in <paramref name="visibleW"/>, so it needs no clip. Cached.</summary>
        private bool TextFitsUnclipped(Font font, float visibleW)
        {
            if (HasKeyboardFocus || _scrollOffset != 0f)
                return false;
            string s = string.IsNullOrEmpty(Text) ? (Placeholder ?? "") : Text!;
            if (!ReferenceEquals(s, _fitText) && s != _fitText || _fitW != visibleW || _fitScale != TextScale)
            {
                _fitText = s; _fitW = visibleW; _fitScale = TextScale;
                _fitResult = s.Length == 0 || font.MeasureString(s, TextScale).X <= visibleW - 1f;
            }
            return _fitResult;
        }

        private void ApplyUnfocusedScroll(Font font, float visibleWidth)
        {
            if (ScrollToEndWhenUnfocused && !string.IsNullOrEmpty(Text))
            {
                float textWidth = font.MeasureString(Text, TextScale).X;
                _scrollOffset = Math.Max(0f, textWidth - visibleWidth);
            }
            else
            {
                _scrollOffset = 0f;
            }
        }

        protected virtual void BeforeFocusLost()
        {
        }
        public TextInput()
        {
            TextColor = GameUI.CurrentTheme.TextColor;
            CanFocus = true;
            ClipsContent = true;
            FastClipRedundant = () => true; // fast GUI: field content stays inside its box (text has its own inner clip)
            CanBeEdited = true;
            _blinkTimer = 0f;
        }

        /// <summary>Corner radius of the field in flat chrome mode.</summary>
        protected virtual float FieldCornerRadius => 6f;

        protected virtual float TextPaddingLeft => 5f;
        protected virtual float TextPaddingRight => 4f;

        protected bool HasKeyboardFocus => GameUI.FocusedControl == this;

        protected float GetTextLocalMouseX()
        {
            Vector2 mouse = OwnerUI != null ? OwnerUI.LocalMousePosition : GameInput.MousePosition;
            return mouse.X - GetAbsolutePosition().X;
        }

        protected float GetTextVisibleWidth() => Math.Max(0f, Size.X - TextPaddingLeft - TextPaddingRight);

        public override void OnMouseDown(MouseButton button)
        {
            if (button == MouseButton.Right)
            {
                Focus();
                OpenEditContextMenu();
                return;
            }

            base.OnMouseDown(button);
            if (button == MouseButton.Left)
            {
                _cursorPos = GetCursorIndexFromMouse();
                _selectionStart = _cursorPos;
                _isDragging = true;
                GameUI.MouseLockedControl = this;
                _blinkTimer = 0;
            }
        }

        public override void OnMouseMove(Vector2 position)
        {
            base.OnMouseMove(position);
            if (_isDragging)
            {
                _cursorPos = GetCursorIndexFromMouse();
                _blinkTimer = 0;
            }
        }

        public override void OnMouseUp(MouseButton button)
        {
            base.OnMouseUp(button);
            if (button == MouseButton.Left)
            {
                _isDragging = false;
                if (GameUI.MouseLockedControl == this)
                    GameUI.MouseLockedControl = null;
            }
        }

        public override void OnMouseEnter()
        {
            base.OnMouseEnter();
            CursorKind = UICursorKind.IBeam;
        }

        public override void OnMouseLeave()
        {
            base.OnMouseLeave();
            CursorKind = null;
        }

        private int GetCursorIndexFromMouse()
        {
            var font = GameUI.CurrentFont;
            if (font == null) return 0;

            float relativeX = GetTextLocalMouseX() - TextPaddingLeft + _scrollOffset;

            float currentX = 0;
            for (int i = 0; i < Text.Length; i++)
            {
                float charWidth = font.MeasureWidth(Text, i, 1, TextScale);
                if (relativeX < currentX + charWidth * 0.5f) return i;
                currentX += charWidth;
            }
            return Text.Length;
        }

        private float _focusT;
        private float _hoverT;

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
            float dt = Math.Max(0.0001f, (float)args.Time);
            _focusT = UIAnim.Approach(_focusT, HasKeyboardFocus ? 1f : 0f, dt, UIAnim.Fast);
            _hoverT = UIAnim.Approach(_hoverT, _isHovered && !HasKeyboardFocus ? 1f : 0f, dt, UIAnim.Fast);

            if (!HasKeyboardFocus)
            {
                _blinkTimer = 0;
                return;
            }

            // Clamp cursor if text changed externally
            ClampCursorToText();

            _blinkTimer += (float)args.Time;

            // Handle Typing
            foreach (char c in GameInput.TypedChars)
            {
                if (!char.IsControl(c) && IsValidChar(c))
                {
                    ReplaceSelection(c.ToString());
                }
            }

            // Keyboard Commands
            HandleKeyboardInput(args);

            // Key Repeat Logic
            if (_repeatingKey != Keys.Unknown)
            {
                if (GameInput.IsKeyDown(_repeatingKey))
                {
                    _keyRepeatTimer += (float)args.Time;
                    float delay = _keyRepeatTimer > InitialRepeatDelay ? RepeatInterval : InitialRepeatDelay;

                    if (_keyRepeatTimer >= delay)
                    {
                        _keyRepeatTimer -= delay;
                        if (delay == InitialRepeatDelay) _keyRepeatTimer = 0;

                        ProcessKeyAction(_repeatingKey);
                    }
                }
                else
                {
                    _repeatingKey = Keys.Unknown;
                }
            }

            UpdateScroll();
        }

        protected void CutSelection()
        {
            string selectedText = GetSelectedText();
            if (string.IsNullOrEmpty(selectedText)) return;
            GameInput.ClipboardString = selectedText;
            ReplaceSelection("");
        }

        protected void CopySelection()
        {
            string selectedText = GetSelectedText();
            if (!string.IsNullOrEmpty(selectedText))
                GameInput.ClipboardString = selectedText;
        }

        protected void PasteFromClipboard()
        {
            string clipboard = GameInput.ClipboardString;
            if (!string.IsNullOrEmpty(clipboard))
                ReplaceSelection(clipboard);
        }

        private void OpenEditContextMenu()
        {
            if (OwnerUI == null) return;

            if (GameUI.ActiveContextMenu != null && GameUI.ActiveContextMenu.IsVisible)
                GameUI.ActiveContextMenu.Close();

            string selectedText = GetSelectedText();
            bool hasSelection = !string.IsNullOrEmpty(selectedText);
            bool hasPaste = !string.IsNullOrEmpty(GameInput.ClipboardString);

            var menu = new IVerticalMenu();
            menu.AddItem(new IMenuItem("Cut", CutSelection) { IsEnabled = hasSelection });
            menu.AddItem(new IMenuItem("Copy", CopySelection) { IsEnabled = hasSelection });
            menu.AddItem(new IMenuItem("Paste", PasteFromClipboard) { IsEnabled = hasPaste });

            OwnerUI.AddOverlay(menu);
            menu.Open(OwnerUI.LocalMousePosition);
        }

        protected virtual void HandleKeyboardInput(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            bool control = GameInput.IsKeyDown(Keys.LeftControl) || GameInput.IsKeyDown(Keys.RightControl);
            bool shift = GameInput.IsKeyDown(Keys.LeftShift) || GameInput.IsKeyDown(Keys.RightShift);

            // Select All
            if (control && GameInput.IsKeyPressed(Keys.A))
            {
                _selectionStart = 0;
                _cursorPos = Text.Length;
            }

            // Copy
            if (control && GameInput.IsKeyPressed(Keys.C))
            {
                CopySelection();
            }

            // Cut
            if (control && GameInput.IsKeyPressed(Keys.X))
            {
                CutSelection();
            }

            // Paste
            if (control && GameInput.IsKeyPressed(Keys.V))
            {
                PasteFromClipboard();
            }

            // Backspace / Delete
            if (GameInput.IsKeyPressed(Keys.Backspace)) StartKeyRepeat(Keys.Backspace);
            if (GameInput.IsKeyPressed(Keys.Delete)) StartKeyRepeat(Keys.Delete);

            // Navigation
            if (GameInput.IsKeyPressed(Keys.Left)) { MoveCursor(-1, shift); StartKeyRepeat(Keys.Left); }
            if (GameInput.IsKeyPressed(Keys.Right)) { MoveCursor(1, shift); StartKeyRepeat(Keys.Right); }
            if (GameInput.IsKeyPressed(Keys.Home)) MoveCursor(-_cursorPos, shift);
            if (GameInput.IsKeyPressed(Keys.End)) MoveCursor(Text.Length - _cursorPos, shift);
            if (GameInput.IsKeyPressed(Keys.Enter))
            {
                BeforeFocusLost();
                OnEnter?.Invoke(Text);
                if (OwnerUI != null) GameUI.FocusedControl = null;
            }
        }

        private void StartKeyRepeat(Keys key)
        {
            _repeatingKey = key;
            _keyRepeatTimer = 0;
            ProcessKeyAction(key);
        }

        private void ProcessKeyAction(Keys key)
        {
            bool shift = GameInput.IsKeyDown(Keys.LeftShift) || GameInput.IsKeyDown(Keys.RightShift);
            
            switch (key)
            {
                case Keys.Backspace: Delete(true); break;
                case Keys.Delete: Delete(false); break;
                case Keys.Left: MoveCursor(-1, shift); break;
                case Keys.Right: MoveCursor(1, shift); break;
            }
        }

        private void MoveCursor(int delta, bool shift)
        {
            _cursorPos = Math.Clamp(_cursorPos + delta, 0, Text.Length);
            if (!shift) _selectionStart = _cursorPos;
            _blinkTimer = 0;
        }

        private string GetSelectedText()
        {
            ClampCursorToText();
            int start = Math.Min(_selectionStart, _cursorPos);
            int length = Math.Abs(_selectionStart - _cursorPos);
            if (length == 0) return "";
            string text = Text ?? "";
            if (start + length > text.Length)
                length = Math.Max(0, text.Length - start);
            return text.Substring(start, length);
        }

        protected virtual void SetTextDirect(string text)
        {
            base.Text = text ?? "";
        }

        private void ReplaceSelection(string replacement)
        {
            replacement = ValidateText(replacement);
            ClampCursorToText();
            if (string.IsNullOrEmpty(replacement) && Math.Abs(_selectionStart - _cursorPos) == 0) return;

            int start = Math.Min(_selectionStart, _cursorPos);
            int length = Math.Abs(_selectionStart - _cursorPos);
            string current = base.Text ?? "";
            if (start > current.Length) start = current.Length;
            if (start + length > current.Length) length = current.Length - start;
            
            SetTextDirect(current.Remove(start, length).Insert(start, replacement));
            _cursorPos = start + replacement.Length;
            _selectionStart = _cursorPos;
            OnTextChanged?.Invoke(Text);
            _blinkTimer = 0;
        }

        protected virtual string ValidateText(string text)
        {
            return text;
        }

        private void Delete(bool backspace)
        {
            ClampCursorToText();
            if (_selectionStart != _cursorPos)
            {
                ReplaceSelection("");
            }
            else
            {
                string current = base.Text ?? "";
                if (backspace && _cursorPos > 0 && _cursorPos <= current.Length)
                {
                    SetTextDirect(current.Remove(_cursorPos - 1, 1));
                    _cursorPos--;
                    _selectionStart = _cursorPos;
                    OnTextChanged?.Invoke(Text);
                }
                else if (!backspace && _cursorPos < current.Length)
                {
                    SetTextDirect(current.Remove(_cursorPos, 1));
                    OnTextChanged?.Invoke(Text);
                }
            }
            _blinkTimer = 0;
        }

        private void UpdateScroll()
        {
            var font = GameUI.CurrentFont;
            if (font == null) return;
            float visibleWidth = GetTextVisibleWidth();
            
            int clampPos = Math.Clamp(_cursorPos, 0, Text.Length);
            float cursorRelX = font.MeasureWidth(Text, 0, clampPos, TextScale);
            
            if (cursorRelX - _scrollOffset < 0) _scrollOffset = cursorRelX;
            if (cursorRelX - _scrollOffset > visibleWidth) _scrollOffset = cursorRelX - visibleWidth;
            
            _scrollOffset = Math.Max(0, _scrollOffset);
        }

        public bool IsSearchBar => Placeholder != null && Placeholder.StartsWith("Search", StringComparison.OrdinalIgnoreCase);

        public override void OnRender(Draw2D renderer, Font? font)
        {
            base.OnRender(renderer, font);

            Vector4 bg = HasKeyboardFocus 
                ? (IsSearchBar ? GameUI.CurrentTheme.SearchBarFocusedBgColor : GameUI.CurrentTheme.InputFocusedBgColor) 
                : (IsSearchBar ? GameUI.CurrentTheme.SearchBarBgColor : GameUI.CurrentTheme.InputBgColor);
            Vector4 border = IsSearchBar ? GameUI.CurrentTheme.SearchBarBorderColor : GameUI.CurrentTheme.InputBorderColor;
            Vector4 selection = IsSearchBar ? GameUI.CurrentTheme.SearchBarSelectionColor : GameUI.CurrentTheme.InputSelectionColor;
            Vector4 cursor = IsSearchBar ? GameUI.CurrentTheme.SearchBarCursorColor : GameUI.CurrentTheme.InputCursorColor;

            var theme = GameUI.CurrentTheme;
            float fieldRadius = 0f;
            if (theme.FlatChrome)
            {
                fieldRadius = Math.Min(FieldCornerRadius, Size.Y * 0.5f);
                Vector4 accent = theme.ButtonSelectedBorderColor;
                if (_hoverT > 0.01f)
                    border = Vector4.Lerp(border, theme.ButtonHoverBorderColor, _hoverT * 0.7f);
                if (_focusT > 0.01f)
                    border = Vector4.Lerp(border, accent, _focusT);
                renderer.DrawRoundedRect(Vector2.Zero, Size, bg, fieldRadius);
                renderer.DrawRoundedRectOutline(Vector2.Zero, Size, border, fieldRadius, 1f);
                if (_focusT > 0.02f)
                    renderer.DrawRoundedRectOutline(new Vector2(-1f, -1f), Size + new Vector2(2f, 2f),
                        new Vector4(accent.X, accent.Y, accent.Z, 0.35f * _focusT), fieldRadius + 1f, 1.5f);
            }
            else
            {
                renderer.DrawRect(Vector2.Zero, Size, bg, null, BlendMode.Solid);
                renderer.DrawRectOutline(Vector2.Zero, Size, border, 1.0f);
            }

            if (font != null)
            {
                float padding = TextPaddingLeft;
                float y = (Size.Y - font.Height * TextScale) * 0.5f + font.Ascent * TextScale;
                float x = padding;
                float visibleW = GetTextVisibleWidth();

                if (!HasKeyboardFocus)
                    ApplyUnfocusedScroll(font, visibleW);

                // Fast GUI: an unfocused field whose text fits needs no text clip.
                bool textClip = !(renderer.InFastSection && TextFitsUnclipped(font, visibleW));
                if (textClip)
                    renderer.PushScissor(new Vector2(padding, 0), new Vector2(visibleW, Size.Y));
                if (renderer.InFastSection && Draw2D.FastNestedClipStats != null && textClip)
                    Draw2D.FastNestedClipStats["TextInput.text"] = Draw2D.FastNestedClipStats.GetValueOrDefault("TextInput.text") + 1;

                ClampCursorToText();
                string text = Text ?? "";

                // Selection Highlight
                if (HasKeyboardFocus && _selectionStart != _cursorPos)
                {
                    int startIdx = Math.Min(_selectionStart, _cursorPos);
                    int endIdx = Math.Max(_selectionStart, _cursorPos);
                    
                    float selStartX = font.MeasureWidth(text, 0, startIdx, TextScale) - _scrollOffset;
                    float selEndX = font.MeasureWidth(text, 0, endIdx, TextScale) - _scrollOffset;
                    
                    float drawSelX = Math.Max(0, selStartX);
                    float drawSelEndX = Math.Min(visibleW, selEndX);
                    
                    if (drawSelEndX > drawSelX)
                    {
                        Vector2 selPos = new Vector2(x + drawSelX, 4);
                        Vector2 selSize = new Vector2(drawSelEndX - drawSelX, Size.Y - 8);
                        if (theme.FlatChrome)
                            renderer.DrawRoundedRect(selPos, selSize, selection, 3f, BlendMode.Alpha);
                        else
                            renderer.DrawRect(selPos, selSize, selection, null, BlendMode.Alpha);
                    }
                }

                // Text
                string textToDraw = string.IsNullOrEmpty(text) && !HasKeyboardFocus ? Placeholder : text;
                Vector4 color = string.IsNullOrEmpty(text) && !HasKeyboardFocus
                    ? (IsSearchBar ? GameUI.CurrentTheme.SearchBarPlaceholderColor : new Vector4(0.5f, 0.5f, 0.5f, 1.0f)) 
                    : (IsSearchBar ? GameUI.CurrentTheme.SearchBarTextColor : TextColor);
                
                font.DrawString(renderer, textToDraw, new Vector2(x - _scrollOffset, y), TextScale, color);

                // Cursor
                if (HasKeyboardFocus && (int)(_blinkTimer * 3) % 2 == 0)
                {
                    float cursorX = font.MeasureWidth(text, 0, _cursorPos, TextScale) - _scrollOffset;
                    if (cursorX >= 0 && cursorX <= visibleW)
                    {
                        float cursorW = theme.FlatChrome ? 1.5f : 2f;
                        renderer.DrawRect(new Vector2(x + cursorX, 4), new Vector2(cursorW, Size.Y - 8), cursor, null, BlendMode.Solid);
                    }
                }

                if (textClip)
                    renderer.PopScissor();
            }
        }

        public override void OnDrop(object data)
        {
            base.OnDrop(data);
            
            // Handle DragContent from Content Browser or similar
            if (data is DragContent drag)
            {
                string path = drag.FilePath;
                if (string.IsNullOrEmpty(path)) path = drag.Text;
                if (!string.IsNullOrEmpty(path))
                {
                    // Make path relative to project if it's absolute and inside project
                    string projectPath = Vivid3D.Core.ProjectInfo.CurrentProjectPath;
                    if (!string.IsNullOrEmpty(projectPath) && path.StartsWith(projectPath, StringComparison.OrdinalIgnoreCase))
                    {
                        path = path.Substring(projectPath.Length).TrimStart('\\', '/');
                    }
                    
                    Text = path;
                    OnTextChanged?.Invoke(Text);
                }
            }
            else if (data is string s)
            {
                Text = s;
                OnTextChanged?.Invoke(Text);
            }
        }

        protected virtual bool IsValidChar(char c)
        {
            return true;
        }
    }
}
