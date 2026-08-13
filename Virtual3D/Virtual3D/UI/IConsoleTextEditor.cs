using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Draw;
using Virtual3D.UI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Read-only text view that renders per-run RGB colors for the editor console.
    /// </summary>
    public class IConsoleTextEditor : ITextEditor
    {
        private const int MaxChars = 20000;
        private const int TrimToChars = 10000;

        private readonly List<List<TextRun>> _coloredLines = new() { new List<TextRun>() };
        private readonly List<(string Text, Vector4 Color, bool Newline)> _pending = new();
        private readonly object _bufferLock = new();
        private bool _bufferDirty;

        public IConsoleTextEditor()
        {
            IsReadOnly = true;
            ShowScrollbar = true;
        }

        public void EnqueueWrite(string text, Vector4 color, bool newline)
        {
            if (string.IsNullOrEmpty(text) && !newline) return;

            lock (_bufferLock)
            {
                _pending.Add((text, color, newline));
                _bufferDirty = true;
            }
        }

        public void ClearBuffer()
        {
            lock (_bufferLock)
            {
                _pending.Clear();
                _coloredLines.Clear();
                _coloredLines.Add(new List<TextRun>());
                Lines = new List<string> { "" };
                _bufferDirty = false;
                _wrapCacheDirty = true;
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
            foreach (var (text, color, newline) in _pending)
            {
                if (!string.IsNullOrEmpty(text))
                    AppendTextLocked(text, color);
                if (newline)
                    StartNewLineLocked();
            }
            _pending.Clear();

            TrimBufferLocked();
            RebuildPlainLinesLocked();
            _wrapCacheDirty = true;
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

        private void AppendTextLocked(string text, Vector4 color)
        {
            if (string.IsNullOrEmpty(text)) return;

            string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
            var parts = normalized.Split('\n');
            for (int i = 0; i < parts.Length; i++)
            {
                if (i > 0)
                    StartNewLineLocked();

                if (parts[i].Length == 0)
                    continue;

                var line = _coloredLines[^1];
                if (line.Count > 0 && line[^1].Color == color)
                    line[^1] = new TextRun { Text = line[^1].Text + parts[i], Color = color };
                else
                    line.Add(new TextRun { Text = parts[i], Color = color });
            }
        }

        private void StartNewLineLocked()
        {
            _coloredLines.Add(new List<TextRun>());
        }

        private void RebuildPlainLinesLocked()
        {
            Lines = _coloredLines
                .Select(line => string.Concat(line.Select(r => r.Text)))
                .ToList();
            if (Lines.Count == 0)
                Lines.Add("");
        }

        private void TrimBufferLocked()
        {
            int total = _coloredLines.Sum(line => line.Sum(r => r.Text.Length));
            while (total > MaxChars && _coloredLines.Count > 1)
            {
                total -= _coloredLines[0].Sum(r => r.Text.Length);
                _coloredLines.RemoveAt(0);
            }

            if (total <= MaxChars)
                return;

            var sb = new StringBuilder();
            foreach (var line in _coloredLines)
            {
                foreach (var run in line)
                    sb.Append(run.Text);
            }

            string trimmed = sb.ToString();
            if (trimmed.Length > TrimToChars)
                trimmed = trimmed.Substring(trimmed.Length - TrimToChars);

            _coloredLines.Clear();
            _coloredLines.Add(new List<TextRun> { new TextRun { Text = trimmed, Color = Vector4.One } });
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
            int lineCount = WordWrap ? _wrappedDisplayLines.Count : _coloredLines.Count;
            int endLine = Math.Min(lineCount, startLine + (int)(Size.Y / LineHeight) + 2);

            for (int i = startLine; i < endLine; i++)
            {
                float y = Padding + (i * LineHeight) - _scroll.Y;
                List<TextRun> runs;

                if (WordWrap)
                {
                    string displayLine = _wrappedDisplayLines[i];
                    runs = new List<TextRun> { new TextRun { Text = displayLine, Color = Vector4.One } };
                }
                else if (i < _coloredLines.Count)
                {
                    runs = _coloredLines[i];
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
    }
}
