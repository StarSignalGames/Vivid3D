using OpenTK.Mathematics;
using System;
using System.Collections.Generic;

namespace Virtual3D.Draw
{
    public class FX2DStars
    {
        private struct Star
        {
            public float X;
            public float Y;
            public float Depth; // 0.0 (near) to 1.0 (far)
        }

        private List<Star> _stars = new List<Star>();
        private Random _random = new Random();
        public float BaseSpeed { get; set; } = 200f; // Pixels per second at Depth 0

        public FX2DStars(int count, Vector2 screenSize)
        {
            for (int i = 0; i < count; i++)
            {
                _stars.Add(new Star
                {
                    X = (float)_random.NextDouble() * screenSize.X,
                    Y = (float)_random.NextDouble() * screenSize.Y,
                    Depth = (float)_random.NextDouble()
                });
            }
        }

        public void Update(float deltaTime, Vector2 screenSize)
        {
            for (int i = 0; i < _stars.Count; i++)
            {
                Star s = _stars[i];
                
                // Parallax: closer stars move faster
                // Depth 0 -> 1x speed, Depth 1 -> 0.2x speed
                float speedFactor = MathHelper.Lerp(1.0f, 0.2f, s.Depth);
                s.X += BaseSpeed * speedFactor * deltaTime;

                // Wrap around with new random Y and Depth
                if (s.X > screenSize.X)
                {
                    s.X = -5f; // Start slightly off screen to the left
                    s.Y = (float)_random.NextDouble() * screenSize.Y;
                    s.Depth = (float)_random.NextDouble();
                }

                _stars[i] = s;
            }
        }

        public void Render(Draw2D renderer, Vector2 parallaxOffset = default)
        {
            foreach (var s in _stars)
            {
                // Visuals based on depth
                // Close (Depth 0): White, 4x4
                // Far (Depth 1): Dark Gray, 1x1
                float size = MathHelper.Lerp(4f, 1f, s.Depth);
                Vector3 color3 = Vector3.Lerp(new Vector3(1f, 1f, 1f), new Vector3(0.2f, 0.2f, 0.2f), s.Depth);
                Vector4 color = new Vector4(color3, 1f);

                // Motion Blur / Gradient Trail
                // Trail length based on speed (closer stars have longer trails)
                float speedFactor = MathHelper.Lerp(1.0f, 0.2f, s.Depth);
                float speed = BaseSpeed * speedFactor;
                float trailLength = speed * 0.15f; 

                if (trailLength > 2f)
                {
                    Vector2 trailPos = new Vector2(s.X - trailLength + parallaxOffset.X, s.Y + (size * 0.5f) - 0.5f + parallaxOffset.Y);
                    Vector2 trailSize = new Vector2(trailLength, 1f); // 1px height for the trail

                    Vector4 transparent = new Vector4(color3, 0f);
                    renderer.DrawRectGradient(trailPos, trailSize, transparent, color, null);
                }

                renderer.DrawRect(new Vector2(s.X, s.Y) + parallaxOffset, new Vector2(size, size), color, null);
            }
        }
    }
}
