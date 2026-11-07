using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Draw;
using Virtual3D.Input;
using Virtual3D.Core;
using System;
using System.Collections.Generic;
using System.Text;
using OpenTK.Windowing.Common;

namespace Virtual3D.UI
{
    // ── TextRun ──────────────────────────────────────────────────────────────
    public struct TextRun
    {
        public string Text;
        public Vector4 Color;
    }

    // ── CSharpHighlighter ─────────────────────────────────────────────────────
    public static class CSharpHighlighter
    {
        private static readonly HashSet<string> Keywords = new HashSet<string>
        {
            "using", "namespace", "public", "private", "protected", "internal", "class", "interface", "struct", "enum",
            "void", "float", "int", "string", "bool", "double", "char", "var", "new", "return", "if", "else", "for",
            "foreach", "while", "do", "switch", "case", "break", "continue", "get", "set", "null", "this", "override",
            "virtual", "abstract", "static", "readonly", "const", "try", "catch", "finally", "throw", "typeof",
            "as", "is", "in", "out", "ref", "true", "false", "async", "await", "partial", "yield",
            "nameof", "when", "where", "record", "init", "with", "params", "event", "delegate"
        };

        private static string FormatColor(Vector4 color)
            => $"[Color=({color.X:0.000},{color.Y:0.000},{color.Z:0.000})]";

        public static List<string> Highlight(List<string> lines, CodeTheme theme)
        {
            var formatted   = new List<string>();
            string kwTag    = FormatColor(theme.KeywordColor);
            string numTag   = FormatColor(theme.NumberColor);
            string classTag = FormatColor(theme.ClassColor);
            string varTag   = FormatColor(theme.VariableColor);
            string strTag   = FormatColor(theme.StringColor);
            string cmtTag   = FormatColor(theme.CommentColor);
            string normal   = "[Normal]";

            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) { formatted.Add(""); continue; }

                string trimmed = line.TrimStart();
                if (trimmed.StartsWith("//")) { formatted.Add(cmtTag + line + normal); continue; }

                var sb = new StringBuilder();
                int i = 0;
                while (i < line.Length)
                {
                    char c = line[i];

                    if (c == '/' && i + 1 < line.Length && line[i + 1] == '/')
                    { sb.Append(cmtTag).Append(line.Substring(i)).Append(normal); break; }

                    if (c == '"' || c == '\'')
                    {
                        char q = c;
                        sb.Append(strTag).Append(c); i++;
                        while (i < line.Length)
                        {
                            sb.Append(line[i]);
                            if (line[i] == q && (i == 0 || line[i - 1] != '\\')) { i++; break; }
                            i++;
                        }
                        sb.Append(normal); continue;
                    }

                    if (char.IsDigit(c) || (c == '.' && i + 1 < line.Length && char.IsDigit(line[i + 1])))
                    {
                        sb.Append(numTag);
                        while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] == '.'))
                        { sb.Append(line[i]); i++; }
                        sb.Append(normal); continue;
                    }

                    if (char.IsLetter(c) || c == '_')
                    {
                        var id = new StringBuilder();
                        while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] == '_'))
                        { id.Append(line[i]); i++; }
                        string word = id.ToString();
                        if (Keywords.Contains(word))
                            sb.Append(kwTag).Append(word).Append(normal);
                        else if (char.IsUpper(word[0]))
                            sb.Append(classTag).Append(word).Append(normal);
                        else
                            sb.Append(varTag).Append(word).Append(normal);
                        continue;
                    }

                    sb.Append(c); i++;
                }
                formatted.Add(sb.ToString());
            }
            return formatted;
        }
    }

    // ── ICodeView ─────────────────────────────────────────────────────────────
    public class ICodeView : ITextEditor
    {
        // ── Syntax highlighting ──────────────────────────────────────────────
        public List<string> FormattedLines { get; set; } = new List<string>();

        // ── Semantic / intellisense ──────────────────────────────────────────
        private readonly CodeSemanticAnalyzer _csharpSemantics = new CodeSemanticAnalyzer();
        private readonly IIntellisensePopup   _popup;

        private float  _semanticDebounce  = 0f;
        private bool   _semanticDirty     = false;
        private const float SemanticDelay = 1.0f;

        // The file path used for Roslyn / Resonance (resolve imports / packs)
        public string? FilePath { get; set; }

        /// <summary>When set, used instead of the built-in C# Roslyn analyzer (e.g. Resonance).</summary>
        public ICodeCompletionProvider? CompletionProvider { get; set; }

        /// <summary>Optional highlighter; default is C#.</summary>
        public Func<List<string>, CodeTheme, List<string>>? Highlighter { get; set; }

        RoslynCompletionAdapter? _roslynAdapter;
        ICodeCompletionProvider ActiveCompletions =>
            CompletionProvider ?? (_roslynAdapter ??= new RoslynCompletionAdapter(_csharpSemantics));

        // ── Constructor ──────────────────────────────────────────────────────
        public ICodeView() : base()
        {
            BackgroundColor        = new Vector4(0.09f, 0.09f, 0.11f, 1.0f);
            FocusedBackgroundColor = new Vector4(0.12f, 0.12f, 0.15f, 1.0f);

            // Popup is a sibling overlay (added to the parent by ICodeView when needed)
            _popup = new IIntellisensePopup();
            _popup.IsVisible = false;
            _popup.OnAccept  = AcceptCompletion;
            _popup.OnDismiss = () => { /* nothing extra needed */ };

            OnTextChanged = OnTextChangedHandler;
        }

        private void OnTextChangedHandler(string text)
        {
            // Immediate re-highlight
            RunLinting();

            // Schedule a background semantic re-compile
            _semanticDirty    = true;
            _semanticDebounce = 0f;

            // Update filter if popup is open
            if (_popup.IsVisible)
            {
                string partial = CodeSemanticAnalyzer.GetPartialWord(Lines, _cursorLine, _cursorCol);
                if (CompletionProvider != null)
                {
                    // Resonance: rebuild list (member chain / catalog can change with context)
                    var items = ActiveCompletions.GetCompletions(_cursorLine, _cursorCol, Lines, FilePath);
                    _popup.Open(items, GetPopupScreenPosition(), partial);
                }
                else
                {
                    _popup.UpdateFilter(partial);
                    RepositionPopup();
                }
            }
        }

        // ── Popup management ─────────────────────────────────────────────────

        private void EnsurePopupInHierarchy()
        {
            // Add popup to our parent window's overlay so it renders on top
            if (_popup.Parent == null && OwnerUI != null)
            {
                _popup.OwnerUI = OwnerUI;
                OwnerUI.Overlays.Add(_popup);
            }
        }

        private void OpenPopup(bool memberAccess)
        {
            EnsurePopupInHierarchy();
            string partial   = CodeSemanticAnalyzer.GetPartialWord(Lines, _cursorLine, _cursorCol);
            var    items     = ActiveCompletions.GetCompletions(_cursorLine, _cursorCol, Lines, FilePath);
            if (items.Count == 0 && !memberAccess) return;

            Vector2 popupPos = GetPopupScreenPosition();
            _popup.Open(items, popupPos, partial);
        }

        private void RepositionPopup()
        {
            if (_popup.IsVisible)
                _popup.Position = GetPopupScreenPosition();
        }

        private Vector2 GetPopupScreenPosition()
        {
            var font = GameUI.CurrentFont;
            Vector2 abs = GetAbsolutePosition();
            float cursorX = font != null
                ? font.MeasureString(
                    _cursorLine < Lines.Count
                        ? Lines[_cursorLine].Substring(0, Math.Min(_cursorCol, Lines[_cursorLine].Length))
                        : "",
                    TextScale).X
                : 0;
            float x = abs.X + Padding + cursorX - _scroll.X;
            float y = abs.Y + Padding + (_cursorLine + 1) * LineHeight - _scroll.Y;

            // Clamp so popup doesn't go off-screen bottom
            float screenH = GameManager.ScreenSize.Y;
            float popupH  = _popup.Size.Y > 0 ? _popup.Size.Y : 220f;
            if (y + popupH > screenH) y = abs.Y + Padding + _cursorLine * LineHeight - _scroll.Y - popupH;

            return new Vector2(x, y);
        }

        private void AcceptCompletion(CodeCompletionItem item)
        {
            // Replace the partial word before the cursor with the completion
            string partial = CodeSemanticAnalyzer.GetPartialWord(Lines, _cursorLine, _cursorCol);
            if (partial.Length > 0)
            {
                // Delete the partial word
                int start = _cursorCol - partial.Length;
                Lines[_cursorLine] = Lines[_cursorLine].Remove(start, partial.Length);
                _cursorCol = start;
            }
            InsertText(item.InsertText);
            RunLinting();
        }

        // ── Key routing — popup gets first pick ──────────────────────────────
        public bool HandlePopupKey(Keys key)
        {
            if (!_popup.IsVisible) return false;
            return _popup.HandleKey(key);
        }

        // ── OnUpdate ─────────────────────────────────────────────────────────
        public override void OnUpdate(FrameEventArgs args)
        {
            // Handle popup key navigation BEFORE the base editor processes keys
            // (base.OnUpdate calls HandleKeys which would move the cursor instead)
            if (_popup.IsVisible && IsFocused)
            {
                // Check navigation keys
                bool shift = GameInput.IsKeyDown(Keys.LeftShift) || GameInput.IsKeyDown(Keys.RightShift);
                foreach (var key in new[] { Keys.Up, Keys.Down, Keys.PageUp, Keys.PageDown, Keys.Enter, Keys.Escape })
                {
                    if (GameInput.IsKeyPressed(key))
                    {
                        if (_popup.HandleKey(key))
                        {
                            // Reposition after nav
                            RepositionPopup();
                            // If popup closed (Escape/Accept) don't process in base
                            // We need to skip base for these consumed keys —
                            // we do this by falling through; base won't see IsKeyPressed again this frame
                        }
                    }
                }

                // Tab in popup = accept (base Tab handler inserts spaces — we block it)
                if (GameInput.IsKeyPressed(Keys.Tab) && _popup.IsVisible)
                {
                    _popup.HandleKey(Keys.Tab);
                    goto AfterBase;
                }
            }

            base.OnUpdate(args);

            // Trigger intellisense on '.' typed
            if (IsFocused && !IsReadOnly)
            {
                foreach (char c in GameInput.TypedChars)
                {
                    if (c == '.')
                    {
                        OpenPopup(memberAccess: true);
                        break;
                    }
                }

                // Auto-show on letter typing if not already open
                if (!_popup.IsVisible)
                {
                    bool anyLetter = false;
                    foreach (char c in GameInput.TypedChars)
                        if (char.IsLetter(c) || c == '_') { anyLetter = true; break; }

                    if (anyLetter)
                    {
                        string partial = CodeSemanticAnalyzer.GetPartialWord(Lines, _cursorLine, _cursorCol);
                        if (partial.Length >= 1)
                            OpenPopup(memberAccess: false);
                    }
                }

                // Ctrl+Space — force open
                if ((GameInput.IsKeyDown(Keys.LeftControl) || GameInput.IsKeyDown(Keys.RightControl))
                    && GameInput.IsKeyPressed(Keys.Space))
                {
                    OpenPopup(memberAccess: false);
                }

                // Close popup on cursor-moving keys (arrows, home, end, backspace erasing past start)
                if (_popup.IsVisible)
                {
                    if (GameInput.IsKeyPressed(Keys.Left)  || GameInput.IsKeyPressed(Keys.Right) ||
                        GameInput.IsKeyPressed(Keys.Home)  || GameInput.IsKeyPressed(Keys.End))
                    {
                        _popup.Close();
                    }
                }
            }

            AfterBase:

            // Semantic debounce
            if (_semanticDirty)
            {
                _semanticDebounce += (float)args.Time;
                if (_semanticDebounce >= SemanticDelay)
                {
                    ActiveCompletions.UpdateSourceAsync(Lines, FilePath);
                    _semanticDirty = false;
                }
            }

            // Keep FormattedLines in sync (e.g. after FullText set externally)
            if (FormattedLines.Count != Lines.Count)
            {
                RunLinting();
                _semanticDirty    = true;
                _semanticDebounce = 0f;
            }

            // Keep popup repositioned as scroll changes
            RepositionPopup();
        }

        // ── Linting ───────────────────────────────────────────────────────────
        public void RunLinting()
        {
            FormattedLines = Highlighter != null
                ? Highlighter(Lines, CodeEditorGlobal.Theme)
                : CSharpHighlighter.Highlight(Lines, CodeEditorGlobal.Theme);
        }

        // ── Formatted line parser ─────────────────────────────────────────────
        public static List<TextRun> ParseFormattedLine(string line, Vector4 defaultColor)
        {
            var runs = new List<TextRun>();
            int i = 0;
            Vector4 currentColor = defaultColor;
            var currentText = new StringBuilder();

            while (i < line.Length)
            {
                if (line[i] == '[' && i + 7 < line.Length && line.Substring(i, 8) == "[Normal]")
                {
                    if (currentText.Length > 0)
                    { runs.Add(new TextRun { Text = currentText.ToString(), Color = currentColor }); currentText.Clear(); }
                    currentColor = defaultColor;
                    i += 8;
                }
                else if (line[i] == '[' && i + 7 < line.Length && line.Substring(i, 7) == "[Color=")
                {
                    int endIdx = line.IndexOf(']', i);
                    if (endIdx != -1)
                    {
                        if (currentText.Length > 0)
                        { runs.Add(new TextRun { Text = currentText.ToString(), Color = currentColor }); currentText.Clear(); }
                        string cp = line.Substring(i + 7, endIdx - (i + 7)).Trim('(', ')');
                        var parts = cp.Split(',');
                        if (parts.Length >= 3 &&
                            float.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float r) &&
                            float.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float g) &&
                            float.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float b))
                            currentColor = new Vector4(r, g, b, 1.0f);
                        i = endIdx + 1;
                    }
                    else { currentText.Append(line[i]); i++; }
                }
                else { currentText.Append(line[i]); i++; }
            }

            if (currentText.Length > 0)
                runs.Add(new TextRun { Text = currentText.ToString(), Color = currentColor });

            return runs;
        }

        // ── Rendering ─────────────────────────────────────────────────────────
        // Parsed colour runs per formatted line, reused while the line text and default colour are unchanged.
        private readonly Dictionary<string, List<TextRun>> _runCache = new Dictionary<string, List<TextRun>>(StringComparer.Ordinal);
        private Vector4 _runCacheColor = new Vector4(float.NaN);

        private List<TextRun> CachedRuns(string line, Vector4 defaultColor)
        {
            if (defaultColor != _runCacheColor)
            {
                _runCache.Clear();
                _runCacheColor = defaultColor;
            }
            if (_runCache.TryGetValue(line, out var runs))
                return runs;
            if (_runCache.Count >= 4096)
                _runCache.Clear();
            runs = ParseFormattedLine(line, defaultColor);
            _runCache[line] = runs;
            return runs;
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            renderer.DrawRect(Vector2.Zero, Size,
                IsFocused ? FocusedBackgroundColor : BackgroundColor, null, BlendMode.Solid);
            renderer.DrawRectOutline(Vector2.Zero, Size, BorderColor, 1.0f);

            if (font == null) return;
            float textScale = TextScale;

            float scissorW = Size.X - Padding * 2;
            if (_vScrollbar != null && _vScrollbar.IsVisible) scissorW -= 14.0f;
            renderer.PushScissor(new Vector2(Padding), new Vector2(scissorW, Size.Y - Padding * 2));

            if (WordWrap && (_wrapCacheDirty || Math.Abs(Size.X - _lastWrapWidth) > 0.1f) && font != null)
                UpdateWrapCache(font);

            int startLine   = (int)(_scroll.Y / LineHeight);
            var displayLines = WordWrap ? _wrappedDisplayLines : Lines;
            int endLine     = Math.Min(displayLines.Count, startLine + (int)(Size.Y / LineHeight) + 2);

            GetSelectionRange(out int sL, out int sC, out int eL, out int eC);
            var theme = CodeEditorGlobal.Theme;

            for (int i = startLine; i < endLine; i++)
            {
                float y = Padding + (i * LineHeight) - _scroll.Y;
                string rawLine  = displayLines[i];
                string fmtLine  = (FormattedLines != null && i < FormattedLines.Count) ? FormattedLines[i] : rawLine;

                // Selection highlight
                if (!WordWrap && HasSelection() && i >= sL && i <= eL)
                {
                    int sc  = Math.Clamp((i == sL) ? sC : 0, 0, rawLine.Length);
                    int ec  = Math.Clamp((i == eL) ? eC : rawLine.Length, 0, rawLine.Length);
                    if (ec < sc) ec = sc;
                    float sx = font.MeasureString(rawLine.Substring(0, sc), textScale).X;
                    float sw = font.MeasureString(rawLine.Substring(sc, ec - sc), textScale).X;
                    if (i < eL) sw += 5;
                    renderer.DrawRect(new Vector2(Padding + sx - _scroll.X, y),
                        new Vector2(sw, LineHeight), SelectionColor, null, BlendMode.Alpha);
                }

                // Colourised text runs
                var runs = CachedRuns(fmtLine, theme.NormalColor);
                float curX = Padding - _scroll.X;
                foreach (var run in runs)
                {
                    font.DrawString(renderer, run.Text,
                        new Vector2(curX, y + (LineHeight - font.Height * textScale) * 0.5f + font.Ascent * textScale),
                        textScale, run.Color);
                    curX += font.MeasureString(run.Text, textScale).X;
                }

                // Cursor blink
                if (!IsReadOnly && !WordWrap && IsFocused && i == _cursorLine && (int)(_blinkTimer * 3) % 2 == 0)
                {
                    int safeCursorCol = Math.Clamp(_cursorCol, 0, rawLine.Length);
                    float cx = font.MeasureString(rawLine.Substring(0, safeCursorCol), textScale).X;
                    renderer.DrawRect(new Vector2(Padding + cx - _scroll.X, y + 2),
                        new Vector2(2, LineHeight - 4), CursorColor, null, BlendMode.Solid);
                }
            }

            renderer.PopScissor();

            if (_vScrollbar != null && _vScrollbar.IsVisible)
                _vScrollbar.Render(renderer, font);
        }

        // ── Dispose ───────────────────────────────────────────────────────────
        public override void Dispose()
        {
            if (_popup.Parent != null)
                OwnerUI?.Overlays.Remove(_popup);
            base.Dispose();
        }
    }

    /// <summary>Adapts the built-in Roslyn <see cref="CodeSemanticAnalyzer"/> to <see cref="ICodeCompletionProvider"/>.</summary>
    sealed class RoslynCompletionAdapter : ICodeCompletionProvider
    {
        readonly CodeSemanticAnalyzer _inner;
        public RoslynCompletionAdapter(CodeSemanticAnalyzer inner) => _inner = inner;
        public void UpdateSourceAsync(List<string> lines, string? filePath) =>
            _inner.UpdateSourceAsync(lines, filePath);
        public List<CodeCompletionItem> GetCompletions(
            int caretLine, int caretCol, List<string> lines, string? filePath) =>
            _inner.GetCompletions(caretLine, caretCol, lines, filePath);
    }
}
