using OpenTK.Mathematics;
using Vivid3D.Draw;
using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace Vivid3D.UI
{
    public enum LabelTextStyle
    {
        Default,
        Hint,
        SectionHeader
    }

    /// <summary>A control that displays a line or block of text.</summary>
    public class TextLabel : UIControl
    {
        public override Vector2 DefaultSize => new Vector2(100, 20);
        public TextLabel() { CanBeEdited = true; }

        public LabelTextStyle LabelTextStyle { get; set; } = LabelTextStyle.Default;
        
        [ShowInEditor]
        [Category("Appearance")]
        public UIAlignment HorizontalAlignment { get; set; } = UIAlignment.Left;

        [ShowInEditor]
        [Category("Appearance")]
        public bool WordWrap { get; set; } = false;

        [ShowInEditor]
        [Category("Appearance")]
        public float LeftPadding { get; set; } = 0.0f;

        private readonly List<string> _wrapLines = new();
        private readonly List<int> _wrapStarts = new();
        private string? _wrapText;
        private Font? _wrapFont;
        private int _wrapWidthPx = int.MinValue;
        private float _wrapScale;

        public override void OnRender(Draw2D renderer, Font? font)
        {
            base.OnRender(renderer, font);

            var theme = GameUI.GetActiveTheme(OwnerUI);
            Font? drawFont = theme?.Font ?? font ?? GameUI.GetActiveFont(OwnerUI);

            if (drawFont != null && !string.IsNullOrEmpty(Text))
            {
                if (WordWrap && Size.X > 0)
                {
                    RenderWrapped(renderer, drawFont, Vector2.Zero);
                }
                else
                {
                    Vector2 textSize = drawFont.MeasureString(Text, TextScale);
                    float x = 0;
                    
                    if (HorizontalAlignment == UIAlignment.Center)
                        x += (Size.X - textSize.X) * 0.5f;
                    else if (HorizontalAlignment == UIAlignment.Right)
                        x += (Size.X - textSize.X);
                    else
                        x += LeftPadding;

                    float y = (Size.Y - drawFont.Height * TextScale) * 0.5f + drawFont.Ascent * TextScale;
                    Vector4 resolvedColor = ResolveLabelColor(theme);
                    DrawLabelString(drawFont, renderer, Text, new Vector2(x, y), resolvedColor);
                }
            }
        }

        private Vector4 ResolveLabelColor(UITheme? theme)
        {
            if (TextColor != Vector4.One)
                return TextColor;

            return LabelTextStyle switch
            {
                LabelTextStyle.Hint => theme?.HintTextColor ?? new Vector4(0.6f, 0.65f, 0.7f, 1f),
                LabelTextStyle.SectionHeader => theme?.PropListHeaderTextColor ?? theme?.TextColor ?? Vector4.One,
                _ => theme?.TextColor ?? Vector4.One
            };
        }

        private void DrawLabelString(Font font, Draw2D renderer, string text, Vector2 pos, Vector4 color)
        {
            if (CharacterAlphas != null && CharacterAlphas.Length >= text.Length)
                font.DrawString(renderer, text, pos, TextScale, color, CharacterAlphas);
            else
                font.DrawString(renderer, text, pos, TextScale, color);
        }

        private void EnsureWrap(Font font)
        {
            int widthPx = (int)MathF.Round(Size.X);
            if (ReferenceEquals(_wrapText, Text) && ReferenceEquals(_wrapFont, font)
                && _wrapWidthPx == widthPx && _wrapScale == TextScale)
                return;

            _wrapText = Text;
            _wrapFont = font;
            _wrapWidthPx = widthPx;
            _wrapScale = TextScale;
            _wrapLines.Clear();
            _wrapStarts.Clear();

            string text = Text ?? "";
            if (text.Length == 0 || Size.X <= 0f)
                return;

            string[] paragraphs = text.Split('\n');
            int globalIndex = 0;
            foreach (string paragraph in paragraphs)
            {
                if (string.IsNullOrEmpty(paragraph))
                {
                    _wrapLines.Add("");
                    _wrapStarts.Add(globalIndex);
                    if (globalIndex < text.Length && text[globalIndex] == '\n')
                        globalIndex++;
                    continue;
                }

                string[] words = paragraph.Split(' ');
                string currentLine = "";
                int lineStartIndex = globalIndex;
                foreach (string word in words)
                {
                    string testLine = string.IsNullOrEmpty(currentLine) ? word : currentLine + " " + word;
                    if (font.MeasureString(testLine, TextScale).X > Size.X && !string.IsNullOrEmpty(currentLine))
                    {
                        _wrapLines.Add(currentLine);
                        _wrapStarts.Add(lineStartIndex);
                        lineStartIndex += currentLine.Length + 1;
                        currentLine = word;
                    }
                    else
                    {
                        currentLine = testLine;
                    }
                }

                if (!string.IsNullOrEmpty(currentLine))
                {
                    _wrapLines.Add(currentLine);
                    _wrapStarts.Add(lineStartIndex);
                }

                globalIndex += paragraph.Length;
                if (globalIndex < text.Length && text[globalIndex] == '\n')
                    globalIndex++;
            }
        }

        private void RenderWrapped(Draw2D renderer, Font font, Vector2 absPos)
        {
            EnsureWrap(font);
            float lineHeight = font.Height * TextScale;
            float maxWidth = Size.X;
            float y = absPos.Y + font.Ascent * TextScale;
            Vector4 resolvedColor = ResolveLabelColor(GameUI.GetActiveTheme(OwnerUI));
            bool perChar = CharacterAlphas != null && CharacterAlphas.Length >= (Text?.Length ?? 0);

            for (int i = 0; i < _wrapLines.Count; i++)
            {
                string line = _wrapLines[i];
                if (line.Length == 0)
                {
                    y += lineHeight;
                    continue;
                }

                float lineW = font.MeasureString(line, TextScale).X;
                float xOffset = HorizontalAlignment switch
                {
                    UIAlignment.Center => (maxWidth - lineW) * 0.5f,
                    UIAlignment.Right => maxWidth - lineW,
                    _ => LeftPadding
                };
                DrawWrappedLine(font, renderer, line, _wrapStarts[i], new Vector2(absPos.X + xOffset, y), resolvedColor, perChar);
                y += lineHeight;
            }
        }

        private void DrawWrappedLine(Font font, Draw2D renderer, string line, int startIndex, Vector2 pos, Vector4 color, bool perChar)
        {
            if (!perChar || CharacterAlphas == null)
            {
                font.DrawString(renderer, line, pos, TextScale, color);
                return;
            }

            // Slice alphas for this line from the full-text CharacterAlphas buffer.
            Span<float> slice = stackalloc float[line.Length];
            for (int i = 0; i < line.Length; i++)
            {
                int src = startIndex + i;
                slice[i] = src >= 0 && src < CharacterAlphas.Length ? CharacterAlphas[src] : 1f;
            }
            font.DrawString(renderer, line, pos, TextScale, color, slice);
        }
    }
}
