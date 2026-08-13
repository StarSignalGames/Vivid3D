using OpenTK.Mathematics;
using System;
using System.Collections.Generic;

namespace Virtual3D.Draw
{
    public class FX2DBokeh
    {
        private struct Particle
        {
            public Vector2 Position;
            public Vector2 Velocity;
            public float Size;
            public Vector4 Color;
            public float AlphaMod; // Oscillates
        }

        private List<Particle> _particles = new List<Particle>();
        private Random _random = new Random();
        private Shader? _shader;
        private float _time = 0;

        public FX2DBokeh(int count, Vector2 screenSize)
        {
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                _shader = new Shader(
                    System.IO.Path.Combine(baseDir, "Shaders/default.vert"),
                    System.IO.Path.Combine(baseDir, "Shaders/bokeh.frag")
                );
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Warning: Could not load bokeh shader: {ex.Message}");
            }

            for (int i = 0; i < count; i++)
            {
                _particles.Add(CreateParticle(screenSize));
            }
        }

        private Particle CreateParticle(Vector2 screenSize)
        {
            float size = 50f + (float)_random.NextDouble() * 150f;
            return new Particle
            {
                Position = new Vector2(
                    (float)_random.NextDouble() * screenSize.X,
                    (float)_random.NextDouble() * screenSize.Y
                ),
                Velocity = new Vector2(
                    ((float)_random.NextDouble() - 0.5f) * 10f,
                    ((float)_random.NextDouble() - 0.5f) * 10f
                ),
                Size = size,
                Color = new Vector4(
                    0.5f + (float)_random.NextDouble() * 0.5f,
                    0.6f + (float)_random.NextDouble() * 0.4f,
                    1.0f,
                    0.05f + (float)_random.NextDouble() * 0.1f // Very subtle
                ),
                AlphaMod = (float)_random.NextDouble() * MathF.PI * 2
            };
        }

        public void Update(float deltaTime, Vector2 screenSize)
        {
            _time += deltaTime;
            for (int i = 0; i < _particles.Count; i++)
            {
                Particle p = _particles[i];
                p.Position += p.Velocity * deltaTime;

                // Wrap around
                if (p.Position.X < -p.Size) p.Position.X = screenSize.X + p.Size;
                if (p.Position.X > screenSize.X + p.Size) p.Position.X = -p.Size;
                if (p.Position.Y < -p.Size) p.Position.Y = screenSize.Y + p.Size;
                if (p.Position.Y > screenSize.Y + p.Size) p.Position.Y = -p.Size;

                _particles[i] = p;
            }
        }

        public void Render(Draw2D renderer, Vector2 parallaxOffset = default)
        {
            renderer.Flush();
            Shader? prev = renderer.ActiveShader;
            if (_shader != null) renderer.SetShader(_shader);

            foreach (var p in _particles)
            {
                // Pulsing alpha for life-like feel
                float pulse = MathF.Sin(_time * 0.5f + p.AlphaMod);
                Vector4 color = p.Color;
                color.W *= (pulse * 0.2f + 0.8f);

                renderer.DrawRect(p.Position - new Vector2(p.Size * 0.5f) + parallaxOffset, new Vector2(p.Size), color, null);
            }

            if (_shader != null) renderer.SetShader(prev);
        }
    }
}
