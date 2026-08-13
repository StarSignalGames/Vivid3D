using OpenTK.Mathematics;
using System;
using System.Collections.Generic;
namespace Virtual3D.Draw
{
    public enum NarrationAlignment
    {
        Centered,
        GrowingFromMiddle
    }

    public class NarrationRenderer
    {
        private string[] _lines = Array.Empty<string>();
        private float _timer = 0;
        private float _charsPerSecond = 30f;
        private float _charFadeDuration = 0.5f;

        public NarrationAlignment Alignment { get; set; } = NarrationAlignment.Centered;
        public bool IsFinished { get; private set; }

        public NarrationRenderer(string[] lines, float charsPerSecond = 30f, float charFadeDuration = 0.5f)
        {
            _lines = lines;
            _charsPerSecond = charsPerSecond;
            _charFadeDuration = charFadeDuration;
        }

        public void Update(float deltaTime)
        {
            _timer += deltaTime;
            
            // Calculate total chars to check if finished
            int totalChars = 0;
            foreach (var line in _lines) totalChars += line.Length;
            
            // We are finished when the last character has fully faded in
            float totalTime = (totalChars / _charsPerSecond) + _charFadeDuration;
            if (_timer >= totalTime)
            {
                IsFinished = true;
            }
        }

        public void Render(Draw2D renderer, Font font, Vector2 screenCenter, float scale, Vector4 targetColor, float lineSpacing = 10f)
        {
            float totalHeight = (_lines.Length * font.Height * scale) + ((_lines.Length - 1) * lineSpacing);
            float currentY = screenCenter.Y - (totalHeight * 0.5f) + font.Ascent * scale;

            int globalCharIndex = 0;

            for (int i = 0; i < _lines.Length; i++)
            {
                string line = _lines[i];
                float lineStartX = screenCenter.X;

                if (Alignment == NarrationAlignment.Centered)
                {
                    Vector2 lineSize = font.MeasureString(line, scale);
                    lineStartX = screenCenter.X - (lineSize.X * 0.5f);
                }
                else if (Alignment == NarrationAlignment.GrowingFromMiddle)
                {
                    // Calculate width of characters that have started appearing
                    float visibleWidth = 0;
                    int tempCharIndex = globalCharIndex;
                    for (int j = 0; j < line.Length; j++)
                    {
                        float birthTime = tempCharIndex / _charsPerSecond;
                        if (_timer >= birthTime)
                        {
                            // Measure visible chars to center the currently typed substring
                            visibleWidth += font.DrawChar(null!, line[j], Vector2.Zero, scale, Vector4.Zero);
                        }
                        tempCharIndex++;
                    }
                    // Centering the visible portion makes it grow from the center outwards
                    lineStartX = screenCenter.X - (visibleWidth * 0.5f);
                }
                
                RenderLine(renderer, font, line, new Vector2(lineStartX, currentY), scale, targetColor, ref globalCharIndex);

                currentY += (font.Height * scale) + lineSpacing;
            }
        }

        private unsafe void RenderLine(Draw2D renderer, Font font, string line, Vector2 position, float scale, Vector4 targetColor, ref int globalCharIndex)
        {
            float x = position.X;
            float y = position.Y;

            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];

                // Calculate birth time for this character
                float birthTime = globalCharIndex / _charsPerSecond;
                float localAge = _timer - birthTime;

                if (localAge >= 0)
                {
                    float fadeProgress = Math.Clamp(localAge / _charFadeDuration, 0, 1);
                    
                    // Fade RGB from (0,0,0) to targetColor.RGB
                    Vector3 fadedRGB = Vector3.Lerp(Vector3.Zero, targetColor.Xyz, fadeProgress);
                    Vector4 finalColor = new Vector4(fadedRGB, targetColor.W);

                    x += font.DrawChar(renderer, c, new Vector2(x, y), scale, finalColor);
                }
                else
                {
                    // Even if not visible, we must advance x to keep the layout consistent if we were centered,
                    // but for GrowingFromMiddle, we've already handled the offset.
                    // However, we still need to increment globalCharIndex.
                }

                globalCharIndex++;
            }
        }
    }
}
