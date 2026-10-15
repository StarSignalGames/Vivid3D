using OpenTK.Mathematics;
using Virtual3D.Draw;
using System;
using System.Collections.Generic;
using Font = Virtual3D.Draw.Font;

namespace Virtual3D.UI
{
    /// <summary>Text control that word-wraps to its width and lays out within its height.</summary>
    public class ISmartText : UIControl
    {
        public UIAlignment HorizontalAlignment { get; set; } = UIAlignment.Left;
        public bool EllipsisOverflow { get; set; } = true;

        public ISmartText()
        {
            CanBeEdited = true;
        }

        private readonly List<string> _wrapLines = new();
        private string? _wrapText;
        private Font? _wrapFont;
        private int _wrapWidthPx = int.MinValue;
        private float _wrapScale;
        private string? _ellipsisSource;
        private string? _ellipsisResult;
        private int _ellipsisWidthPx = int.MinValue;
        private float _ellipsisScale;

        public override float GetContentHeight()
        {
            Font? font = ResolveFont(null);
            if (font == null || string.IsNullOrEmpty(Text) || Size.X <= 0f)
                return Size.Y > 0f ? Size.Y : font?.Height * TextScale ?? 0f;

            float wrapped = MeasureWrappedHeight(font, Size.X);
            return Size.Y > 0f ? Math.Min(wrapped, Size.Y) : wrapped;
        }

        public float MeasureWrappedHeight(Font? font = null, float? maxWidth = null)
        {
            font ??= ResolveFont(null);
            if (font == null || string.IsNullOrEmpty(Text))
                return 0f;

            float width = maxWidth ?? Size.X;
            if (width <= 0f)
                return font.Height * TextScale;

            EnsureWrap(font, width);
            return _wrapLines.Count * font.Height * TextScale;
        }

        private void EnsureWrap(Font font, float width)
        {
            int widthPx = (int)MathF.Round(width);
            if (ReferenceEquals(_wrapText, Text) && ReferenceEquals(_wrapFont, font)
                && _wrapWidthPx == widthPx && _wrapScale == TextScale)
                return;

            _wrapText = Text;
            _wrapFont = font;
            _wrapWidthPx = widthPx;
            _wrapScale = TextScale;
            FillWrap(font, Text ?? "", width, TextScale, _wrapLines);
        }

        public static List<string> WrapText(Font font, string text, float maxWidth, float scale)
        {
            var lines = new List<string>();
            FillWrap(font, text, maxWidth, scale, lines);
            return lines;
        }

        private static void FillWrap(Font font, string text, float maxWidth, float scale, List<string> lines)
        {
            lines.Clear();
            if (string.IsNullOrEmpty(text) || maxWidth <= 0f)
                return;

            foreach (string paragraph in text.Split('\n'))
            {
                if (string.IsNullOrEmpty(paragraph))
                {
                    lines.Add("");
                    continue;
                }

                if (NeedsCjkWrap(paragraph))
                {
                    WrapCjkParagraph(font, paragraph, maxWidth, scale, lines);
                    continue;
                }

                string[] words = paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                string currentLine = "";

                foreach (string word in words)
                {
                    if (font.MeasureString(word, scale).X > maxWidth)
                    {
                        if (!string.IsNullOrEmpty(currentLine))
                        {
                            lines.Add(currentLine);
                            currentLine = "";
                        }
                        WrapCjkParagraph(font, word, maxWidth, scale, lines);
                        continue;
                    }

                    string testLine = string.IsNullOrEmpty(currentLine) ? word : currentLine + " " + word;
                    if (font.MeasureString(testLine, scale).X > maxWidth && !string.IsNullOrEmpty(currentLine))
                    {
                        lines.Add(currentLine);
                        currentLine = word;
                    }
                    else
                    {
                        currentLine = testLine;
                    }
                }

                if (!string.IsNullOrEmpty(currentLine))
                    lines.Add(currentLine);
            }
        }

        private static bool NeedsCjkWrap(string text)
        {
            if (string.IsNullOrEmpty(text))
                return false;

            // Japanese/CJK copy often mixes spaces (e.g. around "3D"). Still wrap by character
            // so long runs without spaces do not overflow the control width.
            foreach (char c in text)
            {
                if (IsCjk(c))
                    return true;
            }

            return false;
        }

        private static bool IsCjk(char c) =>
            (c >= 0x3000 && c <= 0x30FF) || (c >= 0x4E00 && c <= 0x9FFF) || (c >= 0xFF00 && c <= 0xFFEF);

        private static void WrapCjkParagraph(Font font, string paragraph, float maxWidth, float scale, List<string> lines)
        {
            string currentLine = "";
            for (int i = 0; i < paragraph.Length; i++)
            {
                string ch = char.IsHighSurrogate(paragraph[i]) && i + 1 < paragraph.Length
                    ? paragraph.Substring(i, 2)
                    : paragraph[i].ToString();
                if (ch.Length == 2) i++;

                string testLine = currentLine + ch;
                if (!string.IsNullOrEmpty(currentLine) && font.MeasureString(testLine, scale).X > maxWidth)
                {
                    lines.Add(currentLine);
                    currentLine = ch;
                }
                else
                {
                    currentLine = testLine;
                }
            }

            if (!string.IsNullOrEmpty(currentLine))
                lines.Add(currentLine);
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            Font? drawFont = ResolveFont(font);
            if (drawFont == null || string.IsNullOrEmpty(Text) || Size.X <= 0f)
                return;

            EnsureWrap(drawFont, Size.X);
            if (_wrapLines.Count == 0)
                return;

            float lineHeight = drawFont.Height * TextScale;
            int maxLines = Size.Y > 0f ? Math.Max(1, (int)Math.Floor(Size.Y / lineHeight)) : _wrapLines.Count;
            Vector4 color = ResolveColor();

            float y = drawFont.Ascent * TextScale;
            bool perChar = CharacterAlphas != null && CharacterAlphas.Length >= Text.Length;

            for (int i = 0; i < _wrapLines.Count && i < maxLines; i++)
            {
                string line = _wrapLines[i];
                int lineStart = IndexOfLineInText(Text, _wrapLines, i);
                bool isLastVisible = i == maxLines - 1;
                bool hasMore = i < _wrapLines.Count - 1;
                bool truncated = isLastVisible && hasMore && EllipsisOverflow;

                if (truncated)
                    line = EllipsisLine(drawFont, line, Size.X, TextScale);

                float x = HorizontalAlignment switch
                {
                    UIAlignment.Center => (Size.X - drawFont.MeasureString(line, TextScale).X) * 0.5f,
                    UIAlignment.Right => Size.X - drawFont.MeasureString(line, TextScale).X,
                    _ => 0f
                };

                if (perChar && !truncated)
                {
                    Span<float> slice = stackalloc float[line.Length];
                    for (int c = 0; c < line.Length; c++)
                    {
                        int src = lineStart + c;
                        slice[c] = src >= 0 && src < CharacterAlphas!.Length ? CharacterAlphas[src] : 1f;
                    }
                    drawFont.DrawString(renderer, line, new Vector2(x, y), TextScale, color, slice);
                }
                else
                {
                    drawFont.DrawString(renderer, line, new Vector2(x, y), TextScale, color);
                }

                if (isLastVisible && hasMore)
                    break;

                y += lineHeight;
            }
        }

        private static int IndexOfLineInText(string text, List<string> lines, int lineIndex)
        {
            if (string.IsNullOrEmpty(text) || lineIndex < 0 || lineIndex >= lines.Count)
                return 0;

            int pos = 0;
            for (int i = 0; i < lineIndex; i++)
            {
                string line = lines[i];
                int found = text.IndexOf(line, pos, StringComparison.Ordinal);
                if (found < 0)
                    return pos;
                pos = found + line.Length;
                while (pos < text.Length && (text[pos] == ' ' || text[pos] == '\n' || text[pos] == '\r'))
                    pos++;
            }

            int start = text.IndexOf(lines[lineIndex], pos, StringComparison.Ordinal);
            return start >= 0 ? start : pos;
        }

        private Font? ResolveFont(Font? font)
        {
            var theme = GameUI.GetActiveTheme(OwnerUI);
            return theme?.Font ?? font ?? GameUI.GetActiveFont(OwnerUI);
        }

        private Vector4 ResolveColor()
        {
            if (TextColor != Vector4.One)
                return TextColor;
            return GameUI.GetActiveTheme(OwnerUI)?.TextColor ?? Vector4.One;
        }

        private string EllipsisLine(Font font, string line, float maxWidth, float scale)
        {
            int widthPx = (int)MathF.Round(maxWidth);
            if (ReferenceEquals(_ellipsisSource, line) && _ellipsisWidthPx == widthPx
                && _ellipsisScale == scale && _ellipsisResult != null)
                return _ellipsisResult;

            _ellipsisSource = line;
            _ellipsisWidthPx = widthPx;
            _ellipsisScale = scale;
            _ellipsisResult = TruncateWithEllipsis(font, line, maxWidth, scale);
            return _ellipsisResult;
        }

        private static string TruncateWithEllipsis(Font font, string line, float maxWidth, float scale = -1f)
        {
            const string ellipsis = "...";
            scale = scale > 0f ? scale : 1f;
            if (font.MeasureString(line, scale).X <= maxWidth)
                return line;

            string trimmed = line;
            while (trimmed.Length > 0 && font.MeasureString(trimmed + ellipsis, scale).X > maxWidth)
                trimmed = trimmed[..^1];

            return trimmed.Length == 0 ? ellipsis : trimmed + ellipsis;
        }
    }
}
