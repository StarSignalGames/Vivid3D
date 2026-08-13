using OpenTK.Mathematics;
using Virtual3D.Draw;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using Font = Virtual3D.Draw.Font;

namespace Virtual3D.UI
{
    /// <summary>
    /// Word-wrapping text control. When a word would exceed the control width,
    /// the entire word moves to the next line (no mid-word breaks).
    /// </summary>
    public class ICleverText : UIControl
    {
        public override Vector2 DefaultSize => new Vector2(200, 60);

        public ICleverText()
        {
            CanBeEdited = true;
            Size = DefaultSize;
            Text = "Clever Text";
            TextScale = 1f;
        }

        [ShowInEditor]
        [Category("Appearance")]
        public UIAlignment HorizontalAlignment { get; set; } = UIAlignment.Left;

        [ShowInEditor]
        [Category("Appearance")]
        [Description("Vertical alignment of the wrapped text block within the control.")]
        public VAlignment VerticalAlignment { get; set; } = VAlignment.Top;

        [ShowInEditor]
        [Category("Appearance")]
        [Description("Extra space between wrapped lines, in pixels (before TextScale).")]
        public float LineSpacing { get; set; } = 0f;

        [ShowInEditor]
        [Category("Appearance")]
        public float PaddingLeft { get; set; } = 0f;

        [ShowInEditor]
        [Category("Appearance")]
        public float PaddingRight { get; set; } = 0f;

        [ShowInEditor]
        [Category("Appearance")]
        public float PaddingTop { get; set; } = 0f;

        [ShowInEditor]
        [Category("Appearance")]
        public float PaddingBottom { get; set; } = 0f;

        public override float GetContentHeight()
        {
            Font? font = ResolveFont(null);
            if (font == null || string.IsNullOrEmpty(Text))
                return Math.Max(Size.Y, font?.Height * TextScale ?? 0f);

            float innerW = Math.Max(1f, Size.X - PaddingLeft - PaddingRight);
            var lines = WrapByWord(font, Text, innerW, TextScale);
            float lineH = font.Height * TextScale + LineSpacing;
            return PaddingTop + PaddingBottom + Math.Max(0, lines.Count) * lineH;
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            base.OnRender(renderer, font);

            Font? drawFont = ResolveFont(font);
            if (drawFont == null || string.IsNullOrEmpty(Text))
                return;

            float innerW = Math.Max(1f, Size.X - PaddingLeft - PaddingRight);
            float innerH = Math.Max(1f, Size.Y - PaddingTop - PaddingBottom);
            var lineStarts = new List<int>();
            var lines = WrapByWord(drawFont, Text, innerW, TextScale, lineStarts);
            if (lines.Count == 0)
                return;

            float lineH = drawFont.Height * TextScale + LineSpacing;
            float blockH = lines.Count * lineH - LineSpacing;
            float startY = PaddingTop + VerticalAlignment switch
            {
                VAlignment.Center => Math.Max(0f, (innerH - blockH) * 0.5f),
                VAlignment.Bottom => Math.Max(0f, innerH - blockH),
                _ => 0f
            };

            Vector4 color = ResolveColor();
            float y = startY + drawFont.Ascent * TextScale;

            for (int i = 0; i < lines.Count; i++)
            {
                string line = lines[i];
                float lineW = drawFont.MeasureString(line, TextScale).X;
                float x = PaddingLeft + HorizontalAlignment switch
                {
                    UIAlignment.Center => Math.Max(0f, (innerW - lineW) * 0.5f),
                    UIAlignment.Right => Math.Max(0f, innerW - lineW),
                    _ => 0f
                };

                // Soft clip: stop drawing once past the bottom padding edge.
                if (y - drawFont.Ascent * TextScale > Size.Y - PaddingBottom)
                    break;

                if (CharacterAlphas != null && CharacterAlphas.Length >= Text.Length)
                {
                    int start = i < lineStarts.Count ? lineStarts[i] : 0;
                    DrawLineWithAlphas(drawFont, renderer, line, start, new Vector2(x, y), color);
                }
                else
                    drawFont.DrawString(renderer, line, new Vector2(x, y), TextScale, color);
                y += lineH;
            }
        }

        private void DrawLineWithAlphas(Font font, Draw2D renderer, string line, int startIndex, Vector2 pos, Vector4 color)
        {
            if (CharacterAlphas == null || line.Length == 0)
            {
                font.DrawString(renderer, line, pos, TextScale, color);
                return;
            }

            Span<float> slice = stackalloc float[line.Length];
            for (int i = 0; i < line.Length; i++)
            {
                int src = startIndex + i;
                slice[i] = src >= 0 && src < CharacterAlphas.Length ? CharacterAlphas[src] : 1f;
            }
            font.DrawString(renderer, line, pos, TextScale, color, slice);
        }

        /// <summary>
        /// Wrap text so any word that would exceed <paramref name="maxWidth"/> starts a new line.
        /// Words longer than the width stay intact on their own line (no character splitting).
        /// </summary>
        public static List<string> WrapByWord(Font font, string text, float maxWidth, float scale)
        {
            return WrapByWord(font, text, maxWidth, scale, null);
        }

        private static List<string> WrapByWord(Font font, string text, float maxWidth, float scale, List<int>? lineStarts)
        {
            var lines = new List<string>();
            lineStarts?.Clear();
            if (string.IsNullOrEmpty(text) || maxWidth <= 0f)
                return lines;

            int abs = 0;
            foreach (string paragraph in text.Split('\n'))
            {
                if (paragraph.Length == 0)
                {
                    lines.Add("");
                    lineStarts?.Add(abs);
                    abs += 1; // newline
                    continue;
                }

                // Map words back to indices in the original paragraph (and thus absolute text).
                int searchFrom = 0;
                string[] words = paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (words.Length == 0)
                {
                    lines.Add("");
                    lineStarts?.Add(abs);
                    abs += paragraph.Length + 1;
                    continue;
                }

                int FirstIndexOfWord(string word, int from)
                {
                    int idx = paragraph.IndexOf(word, from, StringComparison.Ordinal);
                    return idx < 0 ? from : idx;
                }

                int word0Pos = FirstIndexOfWord(words[0], 0);
                string current = words[0];
                int currentStart = abs + word0Pos;
                searchFrom = word0Pos + words[0].Length;

                for (int i = 1; i < words.Length; i++)
                {
                    int wordPos = FirstIndexOfWord(words[i], searchFrom);
                    string candidate = current + " " + words[i];
                    if (font.MeasureString(candidate, scale).X > maxWidth)
                    {
                        lines.Add(current);
                        lineStarts?.Add(currentStart);
                        current = words[i];
                        currentStart = abs + wordPos;
                    }
                    else
                    {
                        current = candidate;
                    }
                    searchFrom = wordPos + words[i].Length;
                }

                lines.Add(current);
                lineStarts?.Add(currentStart);
                abs += paragraph.Length + 1; // + newline separator
            }

            return lines;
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
    }
}
