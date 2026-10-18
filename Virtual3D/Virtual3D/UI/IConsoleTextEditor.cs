using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.UI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Read-only text view that stores console lines with severity so Error/Warning
    /// filters can hide messages without losing them.
    /// </summary>
    public class IConsoleTextEditor : ITextEditor
    {
        // RT boot spam (texture imports) used to wipe early SER/device lines at 10k chars.
        private const int MaxChars = 200000;
        private const int TrimToChars = 100000;

        public static readonly Vector4 InfoColor = new(1f, 1f, 1f, 1f);
        public static readonly Vector4 WarningColor = new(0.35f, 0.55f, 1f, 1f);
        public static readonly Vector4 ErrorColor = new(1f, 0.28f, 0.28f, 1f);

        private readonly List<ConsoleLine> _allLines = new() { new ConsoleLine(ConsoleMessageKind.Info) };
        private readonly List<List<TextRun>> _visibleLines = new() { new List<TextRun>() };
        private readonly List<(string Text, Vector4 Color, ConsoleMessageKind Kind, bool Newline)> _pending = new();
        private readonly object _bufferLock = new();
        private bool _bufferDirty;
        private bool _showErrors = true;
        private bool _showWarnings = true;

        public bool ShowErrors
        {
            get => _showErrors;
            set
            {
                if (_showErrors == value) return;
                lock (_bufferLock)
                {
                    _showErrors = value;
                    RebuildVisibleLocked();
                    _bufferDirty = true;
                }
            }
        }

        public bool ShowWarnings
        {
            get => _showWarnings;
            set
            {
                if (_showWarnings == value) return;
                lock (_bufferLock)
                {
                    _showWarnings = value;
                    RebuildVisibleLocked();
                    _bufferDirty = true;
                }
            }
        }

        public IConsoleTextEditor()
        {
            IsReadOnly = true;
            ShowScrollbar = true;
        }

        public void EnqueueWrite(string text, Vector4 color, bool newline)
            => EnqueueWrite(text, color, ConsoleMessageKind.Info, newline);

        public void EnqueueWrite(string text, Vector4 color, ConsoleMessageKind kind, bool newline)
        {
            if (string.IsNullOrEmpty(text) && !newline) return;

            lock (_bufferLock)
            {
                _pending.Add((text, color, kind, newline));
                _bufferDirty = true;
            }
        }

        public void ClearBuffer()
        {
            lock (_bufferLock)
            {
                _pending.Clear();
                _allLines.Clear();
                _allLines.Add(new ConsoleLine(ConsoleMessageKind.Info));
                _visibleLines.Clear();
                _visibleLines.Add(new List<TextRun>());
                Lines = new List<string> { "" };
                _bufferDirty = false;
                _wrapCacheDirty = true;
            }
        }

        /// <summary>
        /// Plain text of all lines that pass the Error/Warning filters (full buffer, not
        /// viewport-clipped). Hidden severities are omitted.
        /// </summary>
        public string GetFilteredPlainText()
        {
            lock (_bufferLock)
            {
                FlushPendingLocked();
                _bufferDirty = false;
                var sb = new StringBuilder();
                bool any = false;
                for (int i = 0; i < _allLines.Count; i++)
                {
                    var line = _allLines[i];
                    if (!IsKindVisible(line.Kind))
                        continue;
                    if (any)
                        sb.Append('\n');
                    foreach (var run in line.Runs)
                        sb.Append(run.Text);
                    any = true;
                }
                return sb.ToString();
            }
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            if (_bufferDirty)
            {
                lock (_bufferLock)
                {
                    FlushPendingLocked();
                    _bufferDirty = false;
                }
            }

            base.OnUpdate(args);
        }

        public override void OnMouseDown(MouseButton button)
        {
            base.OnMouseDown(button);
            if (button == MouseButton.Left)
                Focus();
        }

        private void DrawSelectionHighlight(Draw2D renderer, Virtual3D.Draw.Font font, int lineIndex, float y, float textScale)
        {
            if (!HasSelection() || lineIndex < 0 || lineIndex >= Lines.Count)
                return;

            GetSelectionRange(out int sL, out int sC, out int eL, out int eC);
            if (lineIndex < sL || lineIndex > eL)
                return;

            string lineText = Lines[lineIndex];
            int startCol = lineIndex == sL ? sC : 0;
            int endCol = lineIndex == eL ? eC : lineText.Length;
            startCol = Math.Clamp(startCol, 0, lineText.Length);
            endCol = Math.Clamp(endCol, 0, lineText.Length);
            if (endCol <= startCol)
                return;

            float selX = font.MeasureString(lineText.Substring(0, startCol), textScale).X;
            float selW = font.MeasureString(lineText.Substring(startCol, endCol - startCol), textScale).X;
            renderer.DrawRect(
                new Vector2(Padding + selX - _scroll.X, y),
                new Vector2(selW, LineHeight),
                SelectionColor,
                null,
                BlendMode.Alpha);
        }

        private void FlushPendingLocked()
        {
            foreach (var (text, color, kind, newline) in _pending)
            {
                if (!string.IsNullOrEmpty(text))
                    AppendTextLocked(text, color, kind);
                if (newline)
                    StartNewLineLocked(kind);
            }
            _pending.Clear();

            TrimBufferLocked();
            RebuildVisibleLocked();
            ScrollToEnd();
        }

        public new void ScrollToEnd()
        {
            float totalH = Lines.Count * LineHeight;
            float viewH = Size.Y - Padding * 2;
            _scroll.Y = totalH > viewH ? totalH - viewH : 0f;
            if (_vScrollbar != null && _vScrollbar.IsVisible && totalH > viewH)
                _vScrollbar.Value = 1f;
        }

        private void AppendTextLocked(string text, Vector4 color, ConsoleMessageKind kind)
        {
            if (string.IsNullOrEmpty(text)) return;

            string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
            var parts = normalized.Split('\n');
            for (int i = 0; i < parts.Length; i++)
            {
                if (i > 0)
                    StartNewLineLocked(kind);

                if (parts[i].Length == 0)
                    continue;

                var line = _allLines[^1];
                line.Kind = kind;
                if (line.Runs.Count > 0 && line.Runs[^1].Color == color)
                    line.Runs[^1] = new TextRun { Text = line.Runs[^1].Text + parts[i], Color = color };
                else
                    line.Runs.Add(new TextRun { Text = parts[i], Color = color });
            }
        }

        private void StartNewLineLocked(ConsoleMessageKind kind)
        {
            _allLines.Add(new ConsoleLine(kind));
        }

        private bool IsKindVisible(ConsoleMessageKind kind)
        {
            return kind switch
            {
                ConsoleMessageKind.Error => _showErrors,
                ConsoleMessageKind.Warning => _showWarnings,
                _ => true
            };
        }

        private void RebuildVisibleLocked()
        {
            _visibleLines.Clear();
            foreach (var line in _allLines)
            {
                if (!IsKindVisible(line.Kind))
                    continue;
                _visibleLines.Add(line.Runs);
            }

            if (_visibleLines.Count == 0)
                _visibleLines.Add(new List<TextRun>());

            Lines = _visibleLines
                .Select(runs => string.Concat(runs.Select(r => r.Text)))
                .ToList();
            if (Lines.Count == 0)
                Lines.Add("");

            _wrapCacheDirty = true;
        }

        private void TrimBufferLocked()
        {
            int total = _allLines.Sum(line => line.Runs.Sum(r => r.Text.Length));
            while (total > MaxChars && _allLines.Count > 1)
            {
                total -= _allLines[0].Runs.Sum(r => r.Text.Length);
                _allLines.RemoveAt(0);
            }

            if (total <= MaxChars)
                return;

            var sb = new StringBuilder();
            foreach (var line in _allLines)
            {
                foreach (var run in line.Runs)
                    sb.Append(run.Text);
            }

            string trimmed = sb.ToString();
            if (trimmed.Length > TrimToChars)
                trimmed = trimmed.Substring(trimmed.Length - TrimToChars);

            _allLines.Clear();
            _allLines.Add(new ConsoleLine(ConsoleMessageKind.Info)
            {
                Runs = { new TextRun { Text = trimmed, Color = InfoColor } }
            });
        }

        public override void OnRender(Draw2D renderer, Virtual3D.Draw.Font? font)
        {
            renderer.DrawRect(Vector2.Zero, Size, BackgroundColor, null, BlendMode.Solid);
            renderer.DrawRectOutline(Vector2.Zero, Size, BorderColor, 1.0f);

            Virtual3D.Draw.Font? drawFont = font ?? GameUI.CurrentFont;
            if (drawFont == null) return;

            float textScale = TextScale;

            float scissorW = Size.X - Padding * 2;
            if (_vScrollbar != null && _vScrollbar.IsVisible)
                scissorW -= 14.0f;
            renderer.PushScissor(new Vector2(Padding), new Vector2(scissorW, Size.Y - Padding * 2));

            if (WordWrap && (_wrapCacheDirty || Math.Abs(Size.X - _lastWrapWidth) > 0.1f))
                UpdateWrapCache(drawFont);

            int startLine = (int)(_scroll.Y / LineHeight);
            int lineCount = WordWrap ? _wrappedDisplayLines.Count : _visibleLines.Count;
            int endLine = Math.Min(lineCount, startLine + (int)(Size.Y / LineHeight) + 2);

            for (int i = startLine; i < endLine; i++)
            {
                float y = Padding + (i * LineHeight) - _scroll.Y;
                List<TextRun> runs;

                if (WordWrap)
                {
                    string displayLine = _wrappedDisplayLines[i];
                    runs = new List<TextRun> { new TextRun { Text = displayLine, Color = InfoColor } };
                }
                else if (i < _visibleLines.Count)
                {
                    runs = _visibleLines[i];
                }
                else
                {
                    continue;
                }

                if (IsFocused)
                    DrawSelectionHighlight(renderer, drawFont, i, y, textScale);

                float curX = Padding - _scroll.X;
                foreach (var run in runs)
                {
                    if (string.IsNullOrEmpty(run.Text))
                        continue;

                    float drawY = y + (LineHeight - drawFont.Height * textScale) * 0.5f + drawFont.Ascent * textScale;
                    drawFont.DrawString(renderer, run.Text, new Vector2(curX, drawY), textScale, run.Color);
                    curX += drawFont.MeasureString(run.Text, textScale).X;
                }
            }

            renderer.PopScissor();

            if (_vScrollbar != null && _vScrollbar.IsVisible)
                _vScrollbar.Render(renderer, drawFont);
        }

        private sealed class ConsoleLine
        {
            public ConsoleMessageKind Kind;
            public List<TextRun> Runs { get; } = new();

            public ConsoleLine(ConsoleMessageKind kind) => Kind = kind;
        }
    }
}
