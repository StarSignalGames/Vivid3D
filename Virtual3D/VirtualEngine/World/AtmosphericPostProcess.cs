using System;
using System.ComponentModel;
using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.UI;
using OpenTK.Mathematics;

namespace Virtual3D.World
{
    public class AtmosphericPostProcess : PostProcess
    {
        private Shader? _shader;
        private float _time = 0.0f;

        public override string Name => "Atmospheric";

        [Category("Chromatic Aberration")]
        [Range(0.0f, 0.05f)]
        public float Strength { get; set; } = 0.005f;

        [Category("Film Grain")]
        [Range(0.0f, 0.5f)]
        public float Grain { get; set; } = 0.05f;

        [Category("Vignette")]
        [Range(0.0f, 2.0f)]
        public float Vignette { get; set; } = 0.5f;

        private static readonly IReadOnlyList<PostProcessPreset> _presets = new[]
        {
            new PostProcessPreset("Clean",            new() { ["Strength"]=0.000f, ["Grain"]=0.00f, ["Vignette"]=0.10f }),
            new PostProcessPreset("Cinema",           new() { ["Strength"]=0.004f, ["Grain"]=0.04f, ["Vignette"]=0.55f }),
            new PostProcessPreset("Gritty Film",      new() { ["Strength"]=0.007f, ["Grain"]=0.15f, ["Vignette"]=0.80f }),
            new PostProcessPreset("Lo-Fi",            new() { ["Strength"]=0.012f, ["Grain"]=0.25f, ["Vignette"]=0.90f }),
            new PostProcessPreset("Horror",           new() { ["Strength"]=0.002f, ["Grain"]=0.30f, ["Vignette"]=1.50f }),
            new PostProcessPreset("Psychedelic",      new() { ["Strength"]=0.025f, ["Grain"]=0.12f, ["Vignette"]=0.40f }),
        };
        public override IReadOnlyList<PostProcessPreset> Presets => _presets;

        public AtmosphericPostProcess()
        {
            Enabled = true;
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string vert = System.IO.Path.Combine(baseDir, "Shaders/MapCine.vert"); // Reuse basic vert
            string frag = System.IO.Path.Combine(baseDir, "Shaders/Atmospheric.frag");
            if (System.IO.File.Exists(frag))
            {
                _shader = new Shader(vert, frag);
            }
        }

        public override void Apply(Draw2D renderer, RenderTarget2D source, RenderTarget2D? destination, Action<Draw2D, string>? maskRequest = null)
        {
            if (_shader == null) return;

            _time += GameManager.DeltaTime;

            if (destination != null) renderer.PushRenderTarget(destination);
            
            renderer.Begin();
            renderer.SetShader(_shader);
            _shader.SetFloat("uTime", _time);
            _shader.SetFloat("uChrAbStrength", Strength);
            _shader.SetFloat("uGrainStrength", Grain);
            _shader.SetFloat("uVignetteStrength", Vignette);
            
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
