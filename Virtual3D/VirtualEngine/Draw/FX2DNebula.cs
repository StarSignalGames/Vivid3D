using OpenTK.Mathematics;
using System;
using System.IO;

namespace Virtual3D.Draw
{
    public class FX2DNebula
    {
        private Shader? _shader;
        private float _time = 0;
        public Vector2 MousePos { get; set; } = new Vector2(0.5f);

        public FX2DNebula()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            try 
            {
                _shader = new Shader(
                    Path.Combine(baseDir, "Shaders/default.vert"), 
                    Path.Combine(baseDir, "Shaders/nebula.frag")
                );
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Warning: Could not load nebula shader: {ex.Message}");
            }
        }

        public void Update(float deltaTime)
        {
            _time += deltaTime;
        }

        public void Render(Draw2D renderer, Vector2 screenSize)
        {
            if (_shader == null) return;

            renderer.Flush();
            Shader? prev = renderer.ActiveShader;
            renderer.SetShader(_shader);

            _shader.SetFloat("uTime", _time);
            _shader.SetVector2("uResolution", screenSize);
            _shader.SetVector2("uMouse", MousePos);

            // Draw full screen quad
            renderer.DrawRect(Vector2.Zero, screenSize, Vector4.One, null);

            renderer.SetShader(prev);
        }
    }
}
