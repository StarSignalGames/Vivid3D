using System;
using System.ComponentModel;
using OpenTK.Mathematics;
using Virtual3D.Draw;

namespace Virtual3D.World
{
    public class BloomPostProcess : PostProcess
    {
        public override string Name => "Bloom";

        [Category("Bloom")]
        [Description("Minimum brightness level that will bloom.")]
        public float Threshold { get; set; } = 0.8f;

        [Category("Bloom")]
        [Description("Strength of the bloom effect.")]
        public float Intensity { get; set; } = 1.0f;

        [Category("Bloom")]
        [Description("Size of the blur. Higher is softer.")]
        public float BlurRadius { get; set; } = 2.0f;

        private static readonly IReadOnlyList<PostProcessPreset> _presets = new[]
        {
            new PostProcessPreset("Subtle Glow",      new() { ["Threshold"]=0.85f, ["Intensity"]=0.4f, ["BlurRadius"]=1.5f }),
            new PostProcessPreset("Soft Cinematic",   new() { ["Threshold"]=0.75f, ["Intensity"]=0.8f, ["BlurRadius"]=2.5f }),
            new PostProcessPreset("Dreamy",           new() { ["Threshold"]=0.60f, ["Intensity"]=1.2f, ["BlurRadius"]=4.0f }),
            new PostProcessPreset("High Contrast",    new() { ["Threshold"]=0.90f, ["Intensity"]=1.6f, ["BlurRadius"]=1.5f }),
            new PostProcessPreset("Neon City",        new() { ["Threshold"]=0.70f, ["Intensity"]=2.0f, ["BlurRadius"]=3.0f }),
            new PostProcessPreset("Nuclear",          new() { ["Threshold"]=0.50f, ["Intensity"]=3.5f, ["BlurRadius"]=5.0f }),
        };
        public override IReadOnlyList<PostProcessPreset> Presets => _presets;

        private Shader? _thresholdShader;
        private Shader? _kawaseDownShader;
        private Shader? _kawaseUpShader;
        private Shader? _compositeShader;

        private RenderTarget2D[]? _pyramidDown;
        private RenderTarget2D[]? _pyramidUp;
        private const int LEVELS = 5;

        public BloomPostProcess()
        {
            InitializeShaders();
        }

        private void InitializeShaders()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string vertPath = System.IO.Path.Combine(baseDir, "Shaders/pp_vert.vert");
            string threshFragPath = System.IO.Path.Combine(baseDir, "Shaders/pp_bloom_threshold.frag");
            string downFragPath = System.IO.Path.Combine(baseDir, "Shaders/pp_kawase_down.frag");
            string upFragPath = System.IO.Path.Combine(baseDir, "Shaders/pp_kawase_up.frag");
            string compFragPath = System.IO.Path.Combine(baseDir, "Shaders/pp_bloom_composite.frag");
            
            _thresholdShader = new Shader(vertPath, threshFragPath);
            _kawaseDownShader = new Shader(vertPath, downFragPath);
            _kawaseUpShader = new Shader(vertPath, upFragPath);
            _compositeShader = new Shader(vertPath, compFragPath);
        }

        public override void Resize(int width, int height)
        {
            base.Resize(width, height);
            
            if (_pyramidDown != null) foreach (var rt in _pyramidDown) rt?.Dispose();
            if (_pyramidUp != null) foreach (var rt in _pyramidUp) rt?.Dispose();

            _pyramidDown = new RenderTarget2D[LEVELS];
            _pyramidUp = new RenderTarget2D[LEVELS];

            int currW = width / 2;
            int currH = height / 2;

            for (int i = 0; i < LEVELS; i++)
            {
                _pyramidDown[i] = new RenderTarget2D(Math.Max(1, currW), Math.Max(1, currH));
                _pyramidUp[i] = new RenderTarget2D(Math.Max(1, currW), Math.Max(1, currH));
                currW /= 2;
                currH /= 2;
            }
        }

        public override void Apply(Draw2D renderer, RenderTarget2D source, RenderTarget2D? destination, Action<Draw2D, string>? maskRequest = null)
        {
            if (_pyramidDown == null || _pyramidUp == null || _thresholdShader == null || _kawaseDownShader == null || _kawaseUpShader == null || _compositeShader == null)
            {
                return;
            }

            // 1. Extract bright areas into first pyramid level
            _thresholdShader.SetFloat("uThreshold", Threshold);
            renderer.DrawFBOToFBO(source, _pyramidDown[0], _thresholdShader);

            // 2. Progressive Downsample
            for (int i = 0; i < LEVELS - 1; i++)
            {
                renderer.DrawFBOToFBO(_pyramidDown[i], _pyramidDown[i + 1], _kawaseDownShader);
            }

            // 3. Progressive Upsample and Blend
            _kawaseUpShader.SetFloat("uRadius", BlurRadius);

            // First upsample pass (lowest level to second lowest)
            renderer.DrawFBOToFBO(_pyramidDown[LEVELS - 1], _pyramidUp[LEVELS - 2], _kawaseUpShader);

            // Subsequent upsamples
            for (int i = LEVELS - 2; i > 0; i--)
            {
                // Combine with the downsampled level at this scale
                renderer.DrawFBOToFBO(_pyramidDown[i], _pyramidUp[i - 1]); // Base
                renderer.DrawFBOToFBO(_pyramidUp[i], _pyramidUp[i - 1], _kawaseUpShader, BlendMode.Additive); // Add blurred contribution
            }

            // 4. Composite original and final blurred level (pyramidUp[0])
            if (destination != null)
            {
                renderer.PushRenderTarget(destination);
            }

            renderer.Begin();
            renderer.SetShader(_compositeShader);
            _compositeShader.SetFloat("uIntensity", Intensity);
            
            // Bind the bloom texture to texture unit 1
            OpenTK.Graphics.OpenGL4.GL.ActiveTexture(OpenTK.Graphics.OpenGL4.TextureUnit.Texture1);
            OpenTK.Graphics.OpenGL4.GL.BindTexture(OpenTK.Graphics.OpenGL4.TextureTarget.Texture2D, _pyramidUp[0].Handle);
            _compositeShader.SetInt("texture0", 0); 
            _compositeShader.SetInt("texture1", 1); 
            
            renderer.DrawFBOToScreen(source);
            renderer.End();

            if (destination != null)
            {
                renderer.PopRenderTarget();
            }

            OpenTK.Graphics.OpenGL4.GL.ActiveTexture(OpenTK.Graphics.OpenGL4.TextureUnit.Texture0);
        }

        public override void Dispose()
        {
            base.Dispose();
            _thresholdShader?.Dispose();
            _kawaseDownShader?.Dispose();
            _kawaseUpShader?.Dispose();
            _compositeShader?.Dispose();
            
            if (_pyramidDown != null) foreach (var rt in _pyramidDown) rt?.Dispose();
            if (_pyramidUp != null) foreach (var rt in _pyramidUp) rt?.Dispose();
        }
    }
}
