using OpenTK.Mathematics;
using System;
using System.Collections.Generic;

namespace Virtual3D.Draw
{
    public class FX2DStaticStars
    {
        private struct Star
        {
            public Vector2 Position;
            public float Size;
            public Vector4 BaseColor;
            public float TwinkleOffset;
            public float TwinkleSpeed;
            public float Depth; // 0..1 (0 is near, 1 is far)
        }

        private List<Star> _stars = new List<Star>();
        private Random _random = new Random();
        private float _time = 0;

        private static readonly Vector4[] StarColors = new Vector4[]
        {
            new Vector4(1.0f, 1.0f, 1.0f, 1.0f), // White
            new Vector4(0.8f, 0.9f, 1.0f, 1.0f), // Pale Blue
            new Vector4(1.0f, 0.95f, 0.8f, 1.0f), // Soft Yellow
            new Vector4(1.0f, 0.8f, 0.7f, 1.0f)  // Soft Orange
        };

        public FX2DStaticStars(int count, Vector2 screenSize)
        {
            for (int i = 0; i < count; i++)
            {
                _stars.Add(new Star
                {
                    Position = new Vector2(
                        (float)_random.NextDouble() * screenSize.X,
                        (float)_random.NextDouble() * screenSize.Y
                    ),
                    Depth = (float)_random.NextDouble(),
                    BaseColor = StarColors[_random.Next(StarColors.Length)],
                    TwinkleOffset = (float)_random.NextDouble() * MathF.PI * 2,
                    TwinkleSpeed = 0.5f + (float)_random.NextDouble() * 2.0f
                });
            }
        }

        public void Update(float deltaTime)
        {
            _time += deltaTime;
        }

        public void Render(Draw2D renderer, Vector2 parallaxOffset = default)
        {
            foreach (var s in _stars)
            {
                // Depth-based scaling (Far stars are smaller and darker)
                float size = MathHelper.Lerp(3.5f, 0.8f, s.Depth);
                Vector4 color = s.BaseColor;
                color.W *= MathHelper.Lerp(1.0f, 0.3f, s.Depth); // Fade distant stars

                // Depth-based Parallax: Far stars move LESS than near stars
                // Depth 0 (Near) -> full parallaxOffset
                // Depth 1 (Far) -> very little parallax
                Vector2 layerOffset = parallaxOffset * MathHelper.Lerp(1.0f, 0.1f, s.Depth);

                // Twinkle effect
                float twinkle = MathF.Sin(_time * s.TwinkleSpeed + s.TwinkleOffset);
                float alphaPulse = (twinkle * 0.3f) + 0.7f;
                float sizePulse = size * ((twinkle * 0.1f) + 0.9f);

                color.W *= alphaPulse;

                renderer.DrawRect(s.Position + layerOffset, new Vector2(sizePulse, sizePulse), color, null);
            }
        }
    }
}
