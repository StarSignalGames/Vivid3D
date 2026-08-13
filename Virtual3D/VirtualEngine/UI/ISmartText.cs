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

            var lines = WrapText(font, Text, width, TextScale);
            return lines.Count * font.Height * TextScale;
        }

        public static List<string> WrapText(Font font, string text, float maxWidth, float scale)
        {
            var lines = new List<string>();
            if (string.IsNullOrEmpty(text) || maxWidth <= 0f)
                return lines;

            foreach (string paragraph in text.Split('\n'))
            {
                if (string.IsNullOrEmpty(paragraph))
                {
                    lines.Add("");
                    continue;
                }

                string[] words = paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                string currentLine = "";

                foreach (string word in words)
                {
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

            return lines;
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            Font? drawFont = ResolveFont(font);
            if (drawFont == null || string.IsNullOrEmpty(Text) || Size.X <= 0f)
                return;

            var lines = WrapText(drawFont, Text, Size.X, TextScale);
            if (lines.Count == 0)
                return;

            float lineHeight = drawFont.Height * TextScale;
            int maxLines = Size.Y > 0f ? Math.Max(1, (int)Math.Floor(Size.Y / lineHeight)) : lines.Count;
            Vector4 color = ResolveColor();

            float y = drawFont.Ascent * TextScale;
            bool perChar = CharacterAlphas != null && CharacterAlphas.Length >= Text.Length;

            for (int i = 0; i < lines.Count && i < maxLines; i++)
            {
                string line = lines[i];
                int lineStart = IndexOfLineInText(Text, lines, i);
                bool isLastVisible = i == maxLines - 1;
                bool hasMore = i < lines.Count - 1;
                bool truncated = isLastVisible && hasMore && EllipsisOverflow;

                if (truncated)
                    line = TruncateWithEllipsis(drawFont, line, Size.X, TextScale);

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
