using System;
using System.ComponentModel;
using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.UI;
using OpenTK.Mathematics;

namespace Virtual3D.World
{
    public class ColorGradingPostProcess : PostProcess
    {
        private Shader? _shader;
        
        public override string Name => "Color Grading";

        [Category("Settings")]
        [Range(0.0f, 1.0f)]
        public float Intensity { get; set; } = 1.0f;

        [Category("Resource")]
        [Description("The LUT texture (e.g. 256x16) used for color grading.")]
        public Tex2D? LUT { get; set; }

        public ColorGradingPostProcess()
        {
            Enabled = false; // Off by default until a LUT is assigned
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string vert = System.IO.Path.Combine(baseDir, "Shaders/MapCine.vert"); // Reuse basic vert
            string frag = System.IO.Path.Combine(baseDir, "Shaders/ColorGrading.frag");
            if (System.IO.File.Exists(frag))
            {
                _shader = new Shader(vert, frag);
            }
        }

        public override void Apply(Draw2D renderer, RenderTarget2D source, RenderTarget2D? destination, Action<Draw2D, string>? maskRequest = null)
        {
            if (_shader == null || LUT == null)
            {
                // Fallback: Just copy
                if (destination != null) renderer.DrawFBOToFBO(source, destination, renderer.DefaultShader);
                else { renderer.Begin(); renderer.DrawFBOToScreen(source); renderer.End(); }
                return;
            }

            if (destination != null) renderer.PushRenderTarget(destination);
            
            renderer.Begin();
            renderer.SetShader(_shader);
            
            LUT.Use(OpenTK.Graphics.OpenGL4.TextureUnit.Texture1);
            _shader.SetInt("uLUT", 1);
            _shader.SetFloat("uStrength", Intensity);
            
            renderer.DrawFBOToScreen(source);
            renderer.End();

            if (destination != null) renderer.PopRenderTarget();
        }

        public override void Dispose()
        {
            _shader?.Dispose();
        }
    }
}
