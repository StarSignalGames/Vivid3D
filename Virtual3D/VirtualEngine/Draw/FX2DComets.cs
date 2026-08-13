using OpenTK.Mathematics;
using System;
using System.Collections.Generic;

namespace Virtual3D.Draw
{
    public class FX2DComets
    {
        private struct Comet
        {
            public Vector2 Position;
            public Vector2 Velocity;
            public float Width;
            public float Life; // 0..1
            public float MaxLife;
            public Vector4 Color;
        }

        private List<Comet> _comets = new List<Comet>();
        private Random _random = new Random();

        public void Update(float deltaTime, Vector2 screenSize)
        {
            // Rare spawn chance: Reduced from 0.005 to 0.0015 (~1 per 11 seconds at 60fps)
            if (_random.NextDouble() < 0.0015) 
            {
                SpawnComet(screenSize);
            }

            for (int i = _comets.Count - 1; i >= 0; i--)
            {
                Comet c = _comets[i];
                c.Life += deltaTime;
                c.Position += c.Velocity * deltaTime;

                if (c.Life >= c.MaxLife)
                {
                    _comets.RemoveAt(i);
                }
                else
                {
                    _comets[i] = c;
                }
            }
        }

        private void SpawnComet(Vector2 screenSize)
        {
            bool upper = _random.NextDouble() > 0.5;
            float x = upper ? (float)_random.NextDouble() * screenSize.X : 0;
            float y = upper ? 0 : (float)_random.NextDouble() * screenSize.Y;

            float speed = 400f + (float)_random.NextDouble() * 800f;
            float angle = (float)_random.NextDouble() * MathF.PI * 0.25f + MathF.PI * 0.125f; // Down-Rightish

            _comets.Add(new Comet
            {
                Position = new Vector2(x, y),
                Velocity = new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * speed,
                Width = 2f + (float)_random.NextDouble() * 3f,
                Life = 0,
                MaxLife = 0.5f + (float)_random.NextDouble() * 1.5f,
                Color = new Vector4(0.8f, 0.9f, 1.0f, 0.8f)
            });
        }

        public void Render(Draw2D renderer)
        {
            foreach (var c in _comets)
            {
                float alpha = 1.0f - (c.Life / c.MaxLife);
                Vector4 color = c.Color;
                color.W *= alpha;

                // Tapered streak
                Vector2 tailEnd = c.Position - c.Velocity * 0.05f; // Short tail for speed
                renderer.DrawStreak(tailEnd, c.Position, c.Width, color, null);
            }
        }
    }
}
