using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Draw;
using Virtual3D.Input;
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Windowing.Common;

namespace Virtual3D.UI
{
    public class ITextEditor : UIControl
    {
        public override Vector2 DefaultSize => new Vector2(300, 200);
        public List<string> Lines { get; set; } = new List<string> { "" };
        public Action<string>? OnTextChanged { get; set; }
        /// <summary>Fired when the editor loses keyboard focus (commit hook for property binders).</summary>
        public Action? OnFocusLost { get; set; }
        public bool IsFocused { get; private set; }
        
        public Vector4 BackgroundColor { get; set; } = new Vector4(0.1f, 0.1f, 0.12f, 1.0f);
        public Vector4 FocusedBackgroundColor { get; set; } = new Vector4(0.14f, 0.14f, 0.18f, 1.0f);
        public Vector4 SelectionColor { get; set; } = new Vector4(0.2f, 0.4f, 0.8f, 0.5f);
        public Vector4 CursorColor { get; set; } = Vector4.One;
        public Vector4 BorderColor { get; set; } = new Vector4(0.3f, 0.3f, 0.35f, 1.0f);
        public float LineHeight { get; set; } = 20.0f;
        public float Padding { get; set; } = 5.0f;
        public bool IsReadOnly { get; set; } = false;
        public bool WordWrap { get; set; } = false;
        public bool ShowScrollbar { get; set; } = true;

        public override float TextScale
        {
            get => base.TextScale;
            set
            {
                if (base.TextScale != value)
                {
                    base.TextScale = value;
                    _wrapCacheDirty = true;
                }
            }
        }

        protected int _cursorLine = 0;
        protected int _cursorCol = 0;
        protected int _selStartLine = -1;
        protected int _selStartCol = -1;
        
        protected float _blinkTimer;
        protected Vector2 _scroll = Vector2.Zero;
        protected bool _isDragging;
        protected IVerticalScroller? _vScrollbar;

        protected Keys _repeatingKey = Keys.Unknown;
        protected float _keyRepeatTimer;
        protected const float InitialRepeatDelay = 0.5f;
        protected const float RepeatInterval = 0.04f;

        public struct WrappedLineInfo
        {
            public int OriginalLineIndex;
            public int StartCharIndex;
            public string Text;
        }
        protected List<WrappedLineInfo> _wrappedLines = new List<WrappedLineInfo>();
        protected List<string> _wrappedDisplayLines = new List<string>();
        protected bool _wrapCacheDirty = true;
        protected float _lastWrapWidth = 0;

        /// <summary>
        /// When true, replacing <see cref="FullText"/> leaves the scroll position where it was (clamped
        /// to the new length) instead of jumping back to the cursor. For read-only views whose text
        /// is rewritten while the player is reading it. Off by default, so editors are unchanged.
        /// </summary>
        [ShowInEditor]
        [System.ComponentModel.Category("Behavior")]
        [System.ComponentModel.DisplayName("Keep Scroll On Text Change")]
        public bool KeepScrollOnTextChange { get; set; } = false;

        public String FullText
        {
            get => string.Join("\n", Lines);
            set
            {
                Vector2 keptScroll = _scroll;
                Lines = value.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None).ToList();
                if (Lines.Count == 0) Lines.Add("");
                ClampCursor();
                _wrapCacheDirty = true;
                if (KeepScrollOnTextChange)
                    _scroll = keptScroll;
                else
                    EnsureCursorVisible();
            }
        }

        /// <summary>Tells GameUI not to cycle focus on Tab — this editor handles Tab itself (inserts spaces).</summary>
        public override bool ConsumesTab => IsFocused && !IsReadOnly;

        public ITextEditor()
        {
            CanFocus = true;
            ClipsContent = true;
            BackgroundColor = new Vector4(0.08f, 0.08f, 0.1f, 1.0f);

            _vScrollbar = new IVerticalScroller();
            _vScrollbar.OnValueChanged = (val) => {
                float totalH = GetContentScrollHeight();
                float viewH = Size.Y - Padding * 2;
                if (totalH > viewH) _scroll.Y = val * (totalH - viewH);
            };
            AddChild(_vScrollbar);

            OnResized += (old, @new) =>
            {
                _wrapCacheDirty = true;
                // Resize must NOT re-snap to the cursor — that fights free mouse-wheel /
                // scrollbar scrolling whenever parent layout tweaks Size each frame.
                ClampScrollToBounds();
            };
        }

        public override void OnFocused()
        {
            IsFocused = true;
            _blinkTimer = 0;
        }

        public override void OnUnfocused()
        {
            IsFocused = false;
            OnFocusLost?.Invoke();
        }

        private void ClampCursor()
        {
            _cursorLine = Math.Clamp(_cursorLine, 0, Lines.Count - 1);
            _cursorCol = Math.Clamp(_cursorCol, 0, Lines[_cursorLine].Length);
        }

        public override void OnMouseDown(MouseButton button)
        {
            base.OnMouseDown(button);
            if (button == MouseButton.Left)
            {
                SetCursorFromMouse(GameInput.MousePosition);
                bool shift = GameInput.IsKeyDown(Keys.LeftShift) || GameInput.IsKeyDown(Keys.RightShift);
                if (!shift)
                {
                    _selStartLine = _cursorLine;
                    _selStartCol = _cursorCol;
                }
                _isDragging = true;
                _blinkTimer = 0;
            }
        }

        public override void OnMouseMove(Vector2 position)
        {
            base.OnMouseMove(position);
            if (_isDragging)
            {
                SetCursorFromMouse(GameInput.MousePosition);
                _blinkTimer = 0;
            }
        }

        public override void OnMouseUp(MouseButton button)
        {
            base.OnMouseUp(button);
            if (button == MouseButton.Left) _isDragging = false;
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

        public override float GetContentHeight() => Size.Y;

        public override bool OnMouseWheel(Vector2 delta)
        {
            float totalH = GetContentScrollHeight();
            float viewH = GetViewHeight();
            if (totalH > viewH)
            {
                _scroll.Y -= delta.Y * LineHeight * 2;
                ClampScrollToBounds();
                return true;
            }
            return false;
        }

        private void SetCursorFromMouse(Vector2 mousePos)
        {
            var font = GameUI.CurrentFont;
            if (font == null) return;

            Vector2 absPos = GetAbsolutePosition();
            float relX = mousePos.X - (absPos.X + Padding) + _scroll.X;
            float relY = mousePos.Y - (absPos.Y + Padding) + _scroll.Y;

            if (WordWrap)
            {
                if (_wrappedLines.Count == 0) return;
                int visualLine = Math.Clamp((int)(relY / LineHeight), 0, _wrappedLines.Count - 1);
                var wl = _wrappedLines[visualLine];
                _cursorLine = wl.OriginalLineIndex;
                
                float curX = 0;
                string lineText = wl.Text;
                int visualCol = lineText.Length;
                for (int i = 0; i < lineText.Length; i++)
                {
                    float charW = font.MeasureWidth(lineText, i, 1, TextScale);
                    if (relX < curX + charW * 0.5f)
                    {
                        visualCol = i;
                        break;
                    }
                    curX += charW;
                }
                _cursorCol = wl.StartCharIndex + visualCol;
            }
            else
            {
                _cursorLine = Math.Clamp((int)(relY / LineHeight), 0, Lines.Count - 1);
                
                float curX = 0;
                string lineText = Lines[_cursorLine];
                _cursorCol = lineText.Length;
                for (int i = 0; i < lineText.Length; i++)
                {
                    float charW = font.MeasureWidth(lineText, i, 1, TextScale);
                    if (relX < curX + charW * 0.5f)
                    {
                        _cursorCol = i;
                        break;
                    }
                    curX += charW;
                }
            }
            ClampCursor();
            EnsureCursorVisible();
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);

            if (_vScrollbar != null)
            {
                float totalH = GetContentScrollHeight();
                float viewH = Size.Y - Padding * 2;
                _vScrollbar.IsVisible = ShowScrollbar && totalH > viewH;
                if (_vScrollbar.IsVisible)
                {
                    _vScrollbar.Position = new Vector2(Size.X - 12 - Padding, Padding);
                    _vScrollbar.Size = new Vector2(12, Size.Y - Padding * 2);
                    _vScrollbar.ThumbSize = (viewH / totalH) * _vScrollbar.Size.Y;
                    _vScrollbar.Value = totalH > viewH ? _scroll.Y / (totalH - viewH) : 0;
                }
            }

            if (!IsFocused) return;

            _blinkTimer += (float)args.Time;

            // Typing
            if (!IsReadOnly)
            {
                foreach (char c in GameInput.TypedChars)
                {
                    if (!char.IsControl(c))
                    {
                        InsertText(c.ToString());
                    }
                }
            }

            HandleKeys(args);
            UpdateKeyRepeat(args);
        }

        protected void UpdateWrapCache(Font font)
        {
            float rightMargin = (ShowScrollbar ? 20 : 5);
            float maxWidth = Size.X - Padding * 2 - rightMargin;

            if (maxWidth < 20) return;

            _lastWrapWidth = Size.X;
            _wrappedLines.Clear();
            _wrappedDisplayLines.Clear();
            if (font == null) return;

            for (int lineIdx = 0; lineIdx < Lines.Count; lineIdx++)
            {
                string line = Lines[lineIdx] ?? "";
                if (line.Length == 0)
                {
                    EmitWrapSegment(lineIdx, 0, "");
                    continue;
                }

                // Keep certain lines intact (e.g. embedded [Image:...] tags) so layout height stays correct.
                if (KeepLineUnwrapped(line))
                {
                    EmitWrapSegment(lineIdx, 0, line);
                    continue;
                }

                // Character-preserving wrap: never Split on spaces (that collapses
                // leading / multiple whitespace and breaks caret mapping).
                int start = 0;
                while (start < line.Length)
                {
                    int fitEnd = start; // exclusive end of largest prefix that fits
                    int breakEnd = -1;  // exclusive end after last whitespace in that prefix

                    for (int i = start; i < line.Length; i++)
                    {
                        if (font.MeasureWidth(line, start, i - start + 1, TextScale) > maxWidth)
                            break;
                        fitEnd = i + 1;
                        if (char.IsWhiteSpace(line[i]))
                            breakEnd = i + 1;
                    }

                    int emitEnd;
                    if (fitEnd == start)
                        emitEnd = start + 1; // force at least one char (glyph wider than view)
                    else if (fitEnd >= line.Length)
                        emitEnd = line.Length;
                    else
                        emitEnd = breakEnd > start ? breakEnd : fitEnd;

                    EmitWrapSegment(lineIdx, start, line.Substring(start, emitEnd - start));
                    start = emitEnd;
                }
            }
            _wrapCacheDirty = false;
        }

        /// <summary>When true, the line is emitted as a single wrap segment (no word-wrap).</summary>
        protected virtual bool KeepLineUnwrapped(string line) => false;

        private void EmitWrapSegment(int originalLineIndex, int startCharIndex, string text)
        {
            _wrappedLines.Add(new WrappedLineInfo
            {
                OriginalLineIndex = originalLineIndex,
                StartCharIndex = startCharIndex,
                Text = text
            });
            _wrappedDisplayLines.Add(text);
        }

        private void HandleKeys(FrameEventArgs args)
        {
            bool shift = GameInput.IsKeyDown(Keys.LeftShift) || GameInput.IsKeyDown(Keys.RightShift);
            bool ctrl = GameInput.IsKeyDown(Keys.LeftControl) || GameInput.IsKeyDown(Keys.RightControl);

            if (ctrl && GameInput.IsKeyPressed(Keys.A)) { _selStartLine = 0; _selStartCol = 0; _cursorLine = Lines.Count - 1; _cursorCol = Lines.Last().Length; }
            if (ctrl && GameInput.IsKeyPressed(Keys.C)) { string s = GetSelectedText(); if (!string.IsNullOrEmpty(s)) GameInput.ClipboardString = s; }
            if (ctrl && GameInput.IsKeyPressed(Keys.X) && !IsReadOnly) { string s = GetSelectedText(); if (!string.IsNullOrEmpty(s)) { GameInput.ClipboardString = s; DeleteSelection(); } }
            if (ctrl && GameInput.IsKeyPressed(Keys.V) && !IsReadOnly) { string s = GameInput.ClipboardString; if (!string.IsNullOrEmpty(s)) InsertText(s); }

            if (GameInput.IsKeyPressed(Keys.Left)) StartKeyRepeat(Keys.Left);
            if (GameInput.IsKeyPressed(Keys.Right)) StartKeyRepeat(Keys.Right);
            if (GameInput.IsKeyPressed(Keys.Up)) StartKeyRepeat(Keys.Up);
            if (GameInput.IsKeyPressed(Keys.Down)) StartKeyRepeat(Keys.Down);
            if (GameInput.IsKeyPressed(Keys.Backspace)) StartKeyRepeat(Keys.Backspace);
            if (GameInput.IsKeyPressed(Keys.Delete)) StartKeyRepeat(Keys.Delete);
            if (GameInput.IsKeyPressed(Keys.Enter)) StartKeyRepeat(Keys.Enter);
            if (GameInput.IsKeyPressed(Keys.Home)) MoveCursor(0, -_cursorCol, shift, ctrl);
            if (GameInput.IsKeyPressed(Keys.End)) MoveCursor(0, Lines[_cursorLine].Length - _cursorCol, shift, ctrl);
            // Tab inserts 4 spaces (GameUI skips focus-cycling when ConsumesTab is true)
            if (!IsReadOnly && GameInput.IsKeyPressed(Keys.Tab)) InsertText("    ");
        }

        private void UpdateKeyRepeat(FrameEventArgs args)
        {
            if (_repeatingKey == Keys.Unknown) return;
            if (!GameInput.IsKeyDown(_repeatingKey)) { _repeatingKey = Keys.Unknown; return; }

            _keyRepeatTimer += (float)args.Time;
            float delay = _keyRepeatTimer > InitialRepeatDelay ? RepeatInterval : InitialRepeatDelay;
            if (_keyRepeatTimer >= delay)
            {
                _keyRepeatTimer -= delay;
                ProcessKeyAction(_repeatingKey);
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
            bool ctrl = GameInput.IsKeyDown(Keys.LeftControl) || GameInput.IsKeyDown(Keys.RightControl);

            switch (key)
            {
                case Keys.Left: MoveCursor(0, -1, shift, ctrl); break;
                case Keys.Right: MoveCursor(0, 1, shift, ctrl); break;
                case Keys.Up: MoveCursor(-1, 0, shift, ctrl); break;
                case Keys.Down: MoveCursor(1, 0, shift, ctrl); break;
                case Keys.Backspace: if (!IsReadOnly) HandleBackspace(); break;
                case Keys.Delete: if (!IsReadOnly) HandleDelete(); break;
                case Keys.Enter: if (!IsReadOnly) HandleEnter(); break;
            }
        }

        private void MoveCursor(int dLine, int dCol, bool shift, bool ctrl)
        {
            if (!shift) { _selStartLine = -1; _selStartCol = -1; }
            else if (_selStartLine == -1) { _selStartLine = _cursorLine; _selStartCol = _cursorCol; }

            if (ctrl)
            {
                if (dLine != 0) { _cursorLine = dLine < 0 ? 0 : Lines.Count - 1; _cursorCol = dLine < 0 ? 0 : Lines[_cursorLine].Length; }
            }

            _cursorLine += dLine;
            _cursorLine = Math.Clamp(_cursorLine, 0, Lines.Count - 1);
            
            _cursorCol += dCol;
            if (_cursorCol < 0 && _cursorLine > 0) { _cursorLine--; _cursorCol = Lines[_cursorLine].Length; }
            else if (_cursorCol > Lines[_cursorLine].Length && _cursorLine < Lines.Count - 1) { _cursorLine++; _cursorCol = 0; }
            
            ClampCursor();
            _blinkTimer = 0;
            EnsureCursorVisible();
        }

        private void HandleEnter()
        {
            DeleteSelection();
            _selStartLine = -1;
            _selStartCol = -1;
            string line = Lines[_cursorLine];
            string left = line.Substring(0, _cursorCol);
            string right = line.Substring(_cursorCol);
            Lines[_cursorLine] = left;
            Lines.Insert(_cursorLine + 1, right);
            _cursorLine++;
            _cursorCol = 0;
            _wrapCacheDirty = true;
            OnTextChanged?.Invoke(FullText);
            EnsureCursorVisible();
        }

        private void HandleBackspace()
        {
            if (HasSelection()) { DeleteSelection(); return; }
            _selStartLine = -1;
            _selStartCol = -1;
            if (_cursorCol > 0)
            {
                Lines[_cursorLine] = Lines[_cursorLine].Remove(_cursorCol - 1, 1);
                _cursorCol--;
            }
            else if (_cursorLine > 0)
            {
                int prevLineLen = Lines[_cursorLine - 1].Length;
                Lines[_cursorLine - 1] += Lines[_cursorLine];
                Lines.RemoveAt(_cursorLine);
                _cursorLine--;
                _cursorCol = prevLineLen;
            }
            _wrapCacheDirty = true;
            OnTextChanged?.Invoke(FullText);
            EnsureCursorVisible();
        }

        private void HandleDelete()
        {
            if (HasSelection()) { DeleteSelection(); return; }
            _selStartLine = -1;
            _selStartCol = -1;
            if (_cursorCol < Lines[_cursorLine].Length)
            {
                Lines[_cursorLine] = Lines[_cursorLine].Remove(_cursorCol, 1);
            }
            else if (_cursorLine < Lines.Count - 1)
            {
                Lines[_cursorLine] += Lines[_cursorLine + 1];
                Lines.RemoveAt(_cursorLine + 1);
            }
            _wrapCacheDirty = true;
            OnTextChanged?.Invoke(FullText);
            EnsureCursorVisible();
        }

        protected bool HasSelection() => _selStartLine != -1 && (_selStartLine != _cursorLine || _selStartCol != _cursorCol);

        protected void GetSelectionRange(out int sL, out int sC, out int eL, out int eC)
        {
            int startL = Math.Clamp(_selStartLine, 0, Lines.Count - 1);
            int startC = Math.Clamp(_selStartCol, 0, Lines[startL].Length);
            int cursorL = Math.Clamp(_cursorLine, 0, Lines.Count - 1);
            int cursorC = Math.Clamp(_cursorCol, 0, Lines[cursorL].Length);

            if (startL < cursorL || (startL == cursorL && startC < cursorC))
            {
                sL = startL; sC = startC; eL = cursorL; eC = cursorC;
            }
            else
            {
                sL = cursorL; sC = cursorC; eL = startL; eC = startC;
            }
        }

        private string GetSelectedText()
        {
            if (!HasSelection()) return "";
            GetSelectionRange(out int sL, out int sC, out int eL, out int eC);
            if (sL == eL) return Lines[sL].Substring(sC, eC - sC);
            
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(Lines[sL].Substring(sC));
            for (int i = sL + 1; i < eL; i++) sb.AppendLine(Lines[i]);
            sb.Append(Lines[eL].Substring(0, eC));
            return sb.ToString();
        }

        private void DeleteSelection()
        {
            if (!HasSelection()) return;
            GetSelectionRange(out int sL, out int sC, out int eL, out int eC);
            
            sL = Math.Clamp(sL, 0, Lines.Count - 1);
            eL = Math.Clamp(eL, 0, Lines.Count - 1);
            sC = Math.Clamp(sC, 0, Lines[sL].Length);
            eC = Math.Clamp(eC, 0, Lines[eL].Length);

            string left = Lines[sL].Substring(0, sC);
            string right = Lines[eL].Substring(eC);
            Lines[sL] = left + right;
            for (int i = 0; i < (eL - sL); i++) Lines.RemoveAt(sL + 1);
            _cursorLine = sL; _cursorCol = sC;
            _selStartLine = -1; _selStartCol = -1;
            _wrapCacheDirty = true;
            OnTextChanged?.Invoke(FullText);
            EnsureCursorVisible();
        }

        protected void InsertText(string text)
        {
            DeleteSelection();
            _selStartLine = -1;
            _selStartCol = -1;
            var newLines = text.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
            string line = Lines[_cursorLine];
            string left = line.Substring(0, _cursorCol);
            string right = line.Substring(_cursorCol);

            if (newLines.Length == 1)
            {
                Lines[_cursorLine] = left + newLines[0] + right;
                _cursorCol += newLines[0].Length;
            }
            else
            {
                Lines[_cursorLine] = left + newLines[0];
                for (int i = 1; i < newLines.Length - 1; i++) Lines.Insert(_cursorLine + i, newLines[i]);
                Lines.Insert(_cursorLine + newLines.Length - 1, newLines.Last() + right);
                _cursorLine += newLines.Length - 1;
                _cursorCol = newLines.Last().Length;
            }
            _wrapCacheDirty = true;
            OnTextChanged?.Invoke(FullText);
            EnsureCursorVisible();
        }

        protected void GetVisualPosition(int line, int col, out int visualLine, out int visualCol)
        {
            visualLine = 0;
            visualCol = 0;
            if (!WordWrap)
            {
                visualLine = line;
                visualCol = col;
                return;
            }

            int fallbackVisual = -1;
            for (int i = 0; i < _wrappedLines.Count; i++)
            {
                var wl = _wrappedLines[i];
                if (wl.OriginalLineIndex == line)
                {
                    fallbackVisual = i;
                    int len = wl.Text.Length;
                    bool isLast = (i == _wrappedLines.Count - 1 || _wrappedLines[i + 1].OriginalLineIndex != line);
                    int maxCol = isLast ? len : len + 1;

                    if (col >= wl.StartCharIndex && (col < wl.StartCharIndex + maxCol || isLast))
                    {
                        visualLine = i;
                        visualCol = Math.Clamp(col - wl.StartCharIndex, 0, len);
                        return;
                    }
                }
            }

            // Stale/missing wrap segment: keep caret on the logical line's last wrap row.
            if (fallbackVisual >= 0)
            {
                visualLine = fallbackVisual;
                visualCol = Math.Clamp(col - _wrappedLines[fallbackVisual].StartCharIndex, 0, _wrappedLines[fallbackVisual].Text.Length);
                return;
            }

            visualLine = Math.Clamp(line, 0, Math.Max(0, _wrappedDisplayLines.Count - 1));
            visualCol = 0;
        }

        /// <summary>Total scrollable content height in pixels (override for variable-height lines).</summary>
        protected virtual float GetContentScrollHeight()
            => (WordWrap ? _wrappedDisplayLines.Count : Lines.Count) * LineHeight;

        private float GetViewHeight()
            => Math.Max(0f, Size.Y - Padding * 2);

        /// <summary>
        /// Clamp scroll offsets into the valid range for the current size/content.
        /// Does not move the view to follow the caret.
        /// </summary>
        private void ClampScrollToBounds()
        {
            float viewH = GetViewHeight();
            float totalH = GetContentScrollHeight();
            float maxY = Math.Max(0f, totalH - viewH);
            _scroll.Y = Math.Clamp(_scroll.Y, 0f, maxY);

            if (WordWrap)
            {
                _scroll.X = 0;
                return;
            }

            var font = GameUI.CurrentFont;
            float viewW = Math.Max(0f, Size.X - Padding * 2);
            if (font == null || viewW <= 0f || _cursorLine < 0 || _cursorLine >= Lines.Count)
            {
                _scroll.X = Math.Max(0f, _scroll.X);
                return;
            }

            float lineW = font.MeasureString(Lines[_cursorLine], TextScale).X;
            float maxX = Math.Max(0f, lineW - viewW + 10f);
            _scroll.X = Math.Clamp(_scroll.X, 0f, maxX);
        }

        /// <summary>
        /// Keep the caret inside the visible viewport (call after caret moves / edits only).
        /// </summary>
        private void EnsureCursorVisible()
        {
            float viewH = GetViewHeight();

            int visualCursorLine = _cursorLine;
            if (WordWrap)
                GetVisualPosition(_cursorLine, _cursorCol, out visualCursorLine, out _);

            if (viewH <= 0)
            {
                _scroll.Y = 0;
            }
            else
            {
                float targetY = visualCursorLine * LineHeight;
                if (targetY - _scroll.Y < 0) _scroll.Y = targetY;
                if (targetY - _scroll.Y + LineHeight > viewH) _scroll.Y = targetY - viewH + LineHeight;
            }

            var font = GameUI.CurrentFont;
            if (font != null && !WordWrap)
            {
                float viewW = Size.X - Padding * 2;
                if (viewW <= 0)
                {
                    _scroll.X = 0;
                }
                else if (_cursorLine >= 0 && _cursorLine < Lines.Count)
                {
                    int col = Math.Clamp(_cursorCol, 0, Lines[_cursorLine].Length);
                    float targetX = font.MeasureWidth(Lines[_cursorLine], 0, col, TextScale);
                    if (targetX - _scroll.X < 0) _scroll.X = targetX;
                    if (targetX - _scroll.X > viewW) _scroll.X = targetX - viewW + 10;
                }
            }

            ClampScrollToBounds();
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            // Robust font resolution: Priority is passed font -> static GameUI.CurrentFont
            Font? drawFont = font ?? GameUI.CurrentFont;



            // Theme input chrome so properties multiline matches TextInput.
            var theme = GameUI.CurrentTheme;
            Vector4 bg = IsFocused ? theme.InputFocusedBgColor : theme.InputBgColor;
            Vector4 border = theme.InputBorderColor;
            Vector4 selection = theme.InputSelectionColor;
            Vector4 cursor = theme.InputCursorColor;
            Vector4 textColor = theme.TextColor;

            renderer.DrawRect(Vector2.Zero, Size, bg, null, BlendMode.Solid);
            renderer.DrawRectOutline(Vector2.Zero, Size, border, 1.0f);

            if (drawFont == null) return;
            float textScale = TextScale;
            
            float scissorW = Size.X - Padding * 2;
            if (_vScrollbar != null && _vScrollbar.IsVisible)
            {
                scissorW -= 14.0f; // Clip text before the vertical scrollbar
            }
            renderer.PushScissor(new Vector2(Padding), new Vector2(scissorW, Size.Y - Padding * 2));
            
            if (WordWrap && (_wrapCacheDirty || Math.Abs(Size.X - _lastWrapWidth) > 0.1f)) UpdateWrapCache(drawFont);
            
            int startLine = (int)(_scroll.Y / LineHeight);
            var displayLines = WordWrap ? _wrappedDisplayLines : Lines;
            int endLine = Math.Min(displayLines.Count, startLine + (int)(Size.Y / LineHeight) + 2);


            GetSelectionRange(out int sL, out int sC, out int eL, out int eC);
            int visualStartLine = sL;
            int visualStartCol = sC;
            int visualEndLine = eL;
            int visualEndCol = eC;
            if (WordWrap)
            {
                GetVisualPosition(sL, sC, out visualStartLine, out visualStartCol);
                GetVisualPosition(eL, eC, out visualEndLine, out visualEndCol);
            }

            int visualCursorLine = _cursorLine;
            int visualCursorCol = _cursorCol;
            if (WordWrap)
            {
                GetVisualPosition(_cursorLine, _cursorCol, out visualCursorLine, out visualCursorCol);
            }

            for (int i = startLine; i < endLine; i++)
            {
                float y = Padding + (i * LineHeight) - _scroll.Y;
                string lineText = displayLines[i];

                // Selection for this line
                if (HasSelection() && i >= visualStartLine && i <= visualEndLine)
                {
                    int startCol = Math.Clamp((i == visualStartLine) ? visualStartCol : 0, 0, lineText.Length);
                    int endCol = Math.Clamp((i == visualEndLine) ? visualEndCol : lineText.Length, 0, lineText.Length);
                    if (endCol < startCol) endCol = startCol;
                    float selX = drawFont.MeasureWidth(lineText, 0, startCol, textScale);
                    float selW = drawFont.MeasureWidth(lineText, startCol, endCol - startCol, textScale);
                    if (i < visualEndLine) selW += 5; // Visual hint for newline
                    renderer.DrawRect(new Vector2(Padding + selX - _scroll.X, y), new Vector2(selW, LineHeight), selection, null, BlendMode.Alpha);
                }

                float drawY = y + (LineHeight - drawFont.Height * textScale) * 0.5f + drawFont.Ascent * textScale;
                float drawX = Padding - _scroll.X;

                drawFont.DrawString(renderer, lineText, new Vector2(drawX, drawY), textScale, textColor);

                // Cursor - Show cursor when ReadOnly is false, support both word wrap and standard modes
                if (!IsReadOnly && IsFocused && i == visualCursorLine && (int)(_blinkTimer * 3) % 2 == 0)
                {
                    int safeCursorCol = Math.Clamp(visualCursorCol, 0, lineText.Length);
                    float cursorX = drawFont.MeasureWidth(lineText, 0, safeCursorCol, textScale);
                    renderer.DrawRect(new Vector2(Padding + cursorX - _scroll.X, y + 2), new Vector2(2, LineHeight - 4), cursor, null, BlendMode.Solid);
                }
            }
            
            renderer.PopScissor();

            if (_vScrollbar != null && _vScrollbar.IsVisible)
            {
                _vScrollbar.Render(renderer, drawFont);
            }
        }

        public float ScrollY
        {
            get => _scroll.Y;
            set => _scroll.Y = value;
        }

        public void ScrollToEnd()
        {
            float totalH = GetContentScrollHeight();
            float viewH = Size.Y - Padding * 2;
            if (totalH > viewH)
            {
                _scroll.Y = totalH - viewH;
            }
        }

        public bool IsAtEnd()
        {
            float totalH = GetContentScrollHeight();
            float viewH = Size.Y - Padding * 2;
            if (totalH <= viewH) return true;
            return _scroll.Y >= (totalH - viewH - LineHeight * 2); // Allow a small buffer of 2 lines
        }
    }
}
