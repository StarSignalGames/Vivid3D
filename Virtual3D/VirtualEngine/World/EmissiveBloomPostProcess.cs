using System;
using System.ComponentModel;
using Virtual3D.Draw;

namespace Virtual3D.World
{
    /// <summary>
    /// A dedicated bloom pass that ONLY blooms pixels driven by emissive maps (those pushed above a high threshold).
    /// Does NOT affect normal scene lighting — use the standard BloomPostProcess for that.
    /// </summary>
    public class EmissiveBloomPostProcess : PostProcess
    {
        public override string Name => "Emissive Bloom";

        [Category("Emissive Bloom")]
        [Description("Minimum brightness threshold to treat a pixel as emissive. Default: 1.2 (pixels lit above \"full white\" by the emissive * 5 multiplier in MapCine.frag).")]
        public float Threshold { get; set; } = 1.2f;

        [Category("Emissive Bloom")]
        [Description("How much the bloom is added on top of the scene.")]
        public float Intensity { get; set; } = 1.0f;

        [Category("Emissive Bloom")]
        [Description("Blur spread. Higher = larger glow radius.")]
        public float BlurRadius { get; set; } = 3.0f;

        private static readonly IReadOnlyList<PostProcessPreset> _presets = new[]
        {
            new PostProcessPreset("Barely There",    new() { ["Threshold"]=1.8f, ["Intensity"]=0.3f, ["BlurRadius"]=1.5f }),
            new PostProcessPreset("Warm Embers",     new() { ["Threshold"]=1.3f, ["Intensity"]=0.7f, ["BlurRadius"]=2.5f }),
            new PostProcessPreset("Neon Pulse",      new() { ["Threshold"]=1.1f, ["Intensity"]=1.2f, ["BlurRadius"]=3.5f }),
            new PostProcessPreset("Electric",        new() { ["Threshold"]=1.0f, ["Intensity"]=2.0f, ["BlurRadius"]=4.0f }),
            new PostProcessPreset("Reactor Core",    new() { ["Threshold"]=0.9f, ["Intensity"]=3.0f, ["BlurRadius"]=5.0f }),
            new PostProcessPreset("Plasma Overload", new() { ["Threshold"]=0.8f, ["Intensity"]=5.0f, ["BlurRadius"]=6.0f }),
        };
        public override IReadOnlyList<PostProcessPreset> Presets => _presets;


        private Shader? _thresholdShader;
        private Shader? _kawaseDownShader;
        private Shader? _kawaseUpShader;
        private Shader? _compositeShader;

        private RenderTarget2D[]? _pyramidDown;
        private RenderTarget2D[]? _pyramidUp;
        private const int LEVELS = 5;

        public EmissiveBloomPostProcess()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string vertPath = System.IO.Path.Combine(baseDir, "Shaders/pp_vert.vert");
            // Emissive-specific threshold & composite shaders, shared Kawase blur
            _thresholdShader  = new Shader(vertPath, System.IO.Path.Combine(baseDir, "Shaders/pp_emissive_bloom_threshold.frag"));
            _kawaseDownShader = new Shader(vertPath, System.IO.Path.Combine(baseDir, "Shaders/pp_kawase_down.frag"));
            _kawaseUpShader   = new Shader(vertPath, System.IO.Path.Combine(baseDir, "Shaders/pp_kawase_up.frag"));
            _compositeShader  = new Shader(vertPath, System.IO.Path.Combine(baseDir, "Shaders/pp_emissive_bloom_composite.frag"));
        }

        public override void Resize(int width, int height)
        {
            if (_pyramidDown != null) foreach (var rt in _pyramidDown) rt?.Dispose();
            if (_pyramidUp   != null) foreach (var rt in _pyramidUp)   rt?.Dispose();

            _pyramidDown = new RenderTarget2D[LEVELS];
            _pyramidUp   = new RenderTarget2D[LEVELS];
            int w = width / 2, h = height / 2;
            for (int i = 0; i < LEVELS; i++)
            {
                _pyramidDown[i] = new RenderTarget2D(Math.Max(1, w), Math.Max(1, h));
                _pyramidUp[i]   = new RenderTarget2D(Math.Max(1, w), Math.Max(1, h));
                w /= 2; h /= 2;
            }
        }

        public override void Apply(Draw2D renderer, RenderTarget2D source, RenderTarget2D? destination, Action<Draw2D, string>? maskRequest = null)
        {
            if (_pyramidDown == null || _pyramidUp == null ||
                _thresholdShader == null || _kawaseDownShader == null ||
                _kawaseUpShader == null || _compositeShader == null) return;

            // 1. Extract emissive-bright pixels
            _thresholdShader.SetFloat("uThreshold", Threshold);
            renderer.DrawFBOToFBO(source, _pyramidDown[0], _thresholdShader);

            // 2. Progressive downsample
            for (int i = 0; i < LEVELS - 1; i++)
                renderer.DrawFBOToFBO(_pyramidDown[i], _pyramidDown[i + 1], _kawaseDownShader);

            // 3. Progressive upsample
            _kawaseUpShader.SetFloat("uRadius", BlurRadius);
            renderer.DrawFBOToFBO(_pyramidDown[LEVELS - 1], _pyramidUp[LEVELS - 2], _kawaseUpShader);
            for (int i = LEVELS - 2; i > 0; i--)
            {
                renderer.DrawFBOToFBO(_pyramidDown[i], _pyramidUp[i - 1]);
                renderer.DrawFBOToFBO(_pyramidUp[i], _pyramidUp[i - 1], _kawaseUpShader, BlendMode.Additive);
            }

            // 4. Composite bloom on top of scene
            if (destination != null) renderer.PushRenderTarget(destination);

            renderer.Begin();
            renderer.SetShader(_compositeShader);
            _compositeShader.SetFloat("uIntensity", Intensity);
            OpenTK.Graphics.OpenGL4.GL.ActiveTexture(OpenTK.Graphics.OpenGL4.TextureUnit.Texture1);
            OpenTK.Graphics.OpenGL4.GL.BindTexture(OpenTK.Graphics.OpenGL4.TextureTarget.Texture2D, _pyramidUp[0].Handle);
            _compositeShader.SetInt("texture0", 0);
            _compositeShader.SetInt("texture1", 1);
            renderer.DrawFBOToScreen(source);
            renderer.End();

            if (destination != null) renderer.PopRenderTarget();
            OpenTK.Graphics.OpenGL4.GL.ActiveTexture(OpenTK.Graphics.OpenGL4.TextureUnit.Texture0);
        }

        public override void Dispose()
        {
            _thresholdShader?.Dispose();
            _kawaseDownShader?.Dispose();
            _kawaseUpShader?.Dispose();
            _compositeShader?.Dispose();
            if (_pyramidDown != null) foreach (var rt in _pyramidDown) rt?.Dispose();
            if (_pyramidUp   != null) foreach (var rt in _pyramidUp)   rt?.Dispose();
        }
    }
}
