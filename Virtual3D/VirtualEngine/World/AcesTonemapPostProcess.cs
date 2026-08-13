using System;
using System.ComponentModel;
using Virtual3D.Draw;

namespace Virtual3D.World
{
    /// <summary>
    /// Hollywood-style ACES tone mapper with per-map exposure, contrast and saturation controls.
    /// Apply last in the post-process stack so it linearises the full HDR result.
    /// </summary>
    public class AcesTonemapPostProcess : PostProcess
    {
        public override string Name => "ACES Tone Mapping";

        [Category("Tone Mapping")]
        [Description("Overall scene brightness multiplier. >1 brightens, <1 darkens.")]
        public float Exposure { get; set; } = 1.0f;

        [Category("Tone Mapping")]
        [Description("Mid-tone contrast curve. 1 = neutral, <1 washes out, >1 punches mid-tones.")]
        public float Contrast { get; set; } = 1.0f;

        [Category("Tone Mapping")]
        [Description("Colour saturation. 1 = neutral, 0 = greyscale, >1 more vivid.")]
        public float Saturation { get; set; } = 1.1f;

        private static readonly IReadOnlyList<PostProcessPreset> _presets = new[]
        {
            new PostProcessPreset("Natural",         new() { ["Exposure"]=1.0f, ["Contrast"]=1.00f, ["Saturation"]=1.00f }),
            new PostProcessPreset("Vivid",           new() { ["Exposure"]=1.1f, ["Contrast"]=1.05f, ["Saturation"]=1.30f }),
            new PostProcessPreset("Cinematic Cool",  new() { ["Exposure"]=0.9f, ["Contrast"]=1.10f, ["Saturation"]=0.85f }),
            new PostProcessPreset("Golden Hour",     new() { ["Exposure"]=1.2f, ["Contrast"]=0.95f, ["Saturation"]=1.20f }),
            new PostProcessPreset("Dark & Moody",    new() { ["Exposure"]=0.7f, ["Contrast"]=1.20f, ["Saturation"]=0.80f }),
            new PostProcessPreset("Bleach Bypass",   new() { ["Exposure"]=0.8f, ["Contrast"]=1.40f, ["Saturation"]=0.50f }),
        };
        public override IReadOnlyList<PostProcessPreset> Presets => _presets;


        private Shader? _shader;

        public AcesTonemapPostProcess()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string vertPath = System.IO.Path.Combine(baseDir, "Shaders/pp_vert.vert");
            string fragPath = System.IO.Path.Combine(baseDir, "Shaders/pp_aces_tonemap.frag");
            _shader = new Shader(vertPath, fragPath);
        }

        public override void Apply(Draw2D renderer, RenderTarget2D source, RenderTarget2D? destination, Action<Draw2D, string>? maskRequest = null)
        {
            if (_shader == null) return;

            if (destination != null) renderer.PushRenderTarget(destination);

            renderer.Begin();
            renderer.SetShader(_shader);
            _shader.SetFloat("uExposure",   Exposure);
            _shader.SetFloat("uContrast",   Contrast);
            _shader.SetFloat("uSaturation", Saturation);
            _shader.SetInt("texture0", 0);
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
