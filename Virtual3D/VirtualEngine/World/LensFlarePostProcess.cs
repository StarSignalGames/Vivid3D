using System;
using System.ComponentModel;
using OpenTK.Mathematics;
using Virtual3D.Draw;
using Virtual3D.UI;
using System.IO;

namespace Virtual3D.World
{
    public enum IrisType
    {
        Radial,
        Cinema
    }

    public class LensFlarePostProcess : PostProcess, Virtual3D.UI.IDynamicProperties
    {
        public override string Name => "Lens Flare";

        [Category("Lens Flare")]
        [Description("Brightness threshold for flare generation.")]
        [Range(0.0f, 1.0f)]
        public float Threshold { get; set; } = 0.5f;

        [Category("Lens Flare")]
        [Description("Overall strength of the lens flare.")]
        [Range(0.0f, 10.0f)]
        public float Intensity { get; set; } = 0.5f;

        [Category("Lens Flare")]
        [Description("Number of reflection ghosts.")]
        public int GhostCount { get; set; } = 6;

        [Category("Lens Flare")]
        [Description("Spacing between ghosts.")]
        [Range(0.01f, 1.0f)]
        public float GhostSpacing { get; set; } = 0.4f;

        [Category("Lens Flare")]
        [Description("Color tint of the flares.")]
        public Vector3 FlareColor { get; set; } = new Vector3(1.0f, 0.9f, 0.8f);

        [Category("Lens Flare")]
        [Description("Enable anamorphic cinematic streaks instead of circular ghosts.")]
        public bool CinematicMode { get; set; } = false;

        [Category("Lens Flare")]
        [Description("Length of the cinematic streak.")]
        [Range(0.0f, 1.0f)]
        public float StreakLength { get; set; } = 0.5f;

        [Category("Cinematic - Iris")]
        [Description("Enable diffraction starburst on the core flare.")]
        public bool EnableIris { get; set; } = false;

        [Category("Cinematic - Iris")]
        [Description("Type of iris starburst.")]
        public IrisType IrisType { get; set; } = IrisType.Radial;

        [Category("Cinematic - Iris")]
        [Description("Strength of the diffraction spikes.")]
        public float IrisIntensity { get; set; } = 0.4f;

        [Category("Cinematic - Iris")]
        [Description("Length of the diffraction spikes.")]
        public float IrisStreakLength { get; set; } = 0.2f;

        [Category("Cinematic - Iris")]
        [Description("Angular spread of the fan in Cinema mode.")]
        public float IrisFanSpread { get; set; } = 0.08f;

        [Category("Cinematic - Iris")]
        [Description("Color of the diffraction spikes.")]
        public Vector3 IrisColor { get; set; } = new Vector3(0.7f, 0.85f, 1.0f);

        private Shader? _thresholdShader;
        private Shader? _genShader;
        private Shader? _blurShader;
        private Shader? _streakShader;
        private Shader? _irisShader;
        private Shader? _compositeShader;

        private RenderTarget2D? _thresholdTarget;
        private RenderTarget2D? _flareTarget;
        private RenderTarget2D? _blurTarget;

        public LensFlarePostProcess()
        {
            InitializeShaders();
        }

        private void InitializeShaders()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string vertPath = Path.Combine(baseDir, "Shaders/pp_vert.vert");
            
            _thresholdShader = new Shader(vertPath, Path.Combine(baseDir, "Shaders/pp_bloom_threshold.frag"));
            _genShader = new Shader(vertPath, Path.Combine(baseDir, "Shaders/pp_lensflare_gen.frag"));
            _blurShader = new Shader(vertPath, Path.Combine(baseDir, "Shaders/pp_bloom_blur.frag"));
            _streakShader = new Shader(vertPath, Path.Combine(baseDir, "Shaders/pp_lensflare_streak.frag"));
            _irisShader = new Shader(vertPath, Path.Combine(baseDir, "Shaders/pp_lensflare_starburst.frag"));
            _compositeShader = new Shader(vertPath, Path.Combine(baseDir, "Shaders/pp_lensflare_composite.frag"));
        }

        public bool IsPropertyVisible(string propertyName)
        {
            if (propertyName == nameof(EnableIris) || propertyName == nameof(IrisType) || 
                propertyName == nameof(IrisIntensity) || propertyName == nameof(IrisStreakLength) || 
                propertyName == nameof(IrisColor))
            {
                return CinematicMode;
            }
            if (propertyName == nameof(IrisFanSpread)) return CinematicMode && IrisType == IrisType.Cinema;
            if (propertyName == nameof(StreakLength)) return CinematicMode;
            if (propertyName == nameof(GhostCount) || propertyName == nameof(GhostSpacing) || propertyName == nameof(FlareColor)) return !CinematicMode;
            
            return true;
        }

        public override void Resize(int width, int height)
        {
            base.Resize(width, height);
            
            _thresholdTarget?.Dispose();
            _flareTarget?.Dispose();
            _blurTarget?.Dispose();

            // Run at quarter resolution for performance and softer look
            int fw = width / 4;
            int fh = height / 4;
            
            _thresholdTarget = new RenderTarget2D(fw, fh);
            _flareTarget = new RenderTarget2D(fw, fh);
            _blurTarget = new RenderTarget2D(fw, fh);
        }

        public override void Apply(Draw2D renderer, RenderTarget2D source, RenderTarget2D? destination, Action<Draw2D, string>? maskRequest = null)
        {
            if (_thresholdTarget == null || _flareTarget == null || _blurTarget == null || 
                _thresholdShader == null || _genShader == null || _blurShader == null || 
                _streakShader == null || _compositeShader == null)
            {
                return;
            }

            // 1. Threshold
            _thresholdShader.SetFloat("uThreshold", Threshold);
            renderer.DrawFBOToFBO(source, _thresholdTarget, _thresholdShader);

            // 2. Generation Pass
            if (CinematicMode)
            {
                // Cinematic Anamorphic Streak
                _streakShader.SetInt("uSamples", 32);
                _streakShader.SetFloat("uSpacing", StreakLength / 32.0f);
                _streakShader.SetVector3("uStreakColor", new Vector3(0.5f, 0.7f, 1.0f)); // Cinematic Blue
                renderer.DrawFBOToFBO(_thresholdTarget, _flareTarget, _streakShader);

                if (EnableIris)
                {
                    _irisShader.SetInt("uSamples", 32);
                    _irisShader.SetInt("uIrisType", (int)IrisType);
                    _irisShader.SetFloat("uSpacing", IrisStreakLength / 32.0f);
                    _irisShader.SetVector3("uIrisColor", IrisColor * IrisIntensity);
                    _irisShader.SetVector2("uCenter", new Vector2(0.5f, 0.5f));
                    _irisShader.SetFloat("uAspect", (float)_flareTarget.Width / _flareTarget.Height);
                    _irisShader.SetFloat("uFanSpread", IrisFanSpread);
                    
                    renderer.DrawFBOToFBO(_thresholdTarget, _flareTarget, _irisShader, BlendMode.Additive);
                }
            }
            else
            {
                // Standard Ghosts
                _genShader.SetInt("uGhostCount", GhostCount);
                _genShader.SetFloat("uGhostSpacing", GhostSpacing);
                _genShader.SetVector3("uFlareColor", FlareColor);
                renderer.DrawFBOToFBO(_thresholdTarget, _flareTarget, _genShader);
            }

            // 3. Blur the flares (2 passes)
            _blurShader.SetFloat("uBlurRadius", 1.0f);
            
            // Horizontal Pass
            _blurShader.SetBool("horizontal", true);
            renderer.DrawFBOToFBO(_flareTarget, _blurTarget, _blurShader);
            
            // Vertical Pass
            _blurShader.SetBool("horizontal", false);
            renderer.DrawFBOToFBO(_blurTarget, _flareTarget, _blurShader);

            // 4. Composite
            if (destination != null) renderer.PushRenderTarget(destination);
            
            renderer.Begin();
            renderer.SetShader(_compositeShader);
            _compositeShader.SetFloat("uIntensity", Intensity);
            
            // Bind generated (and blurred) flare to texture unit 1
            OpenTK.Graphics.OpenGL4.GL.ActiveTexture(OpenTK.Graphics.OpenGL4.TextureUnit.Texture1);
            OpenTK.Graphics.OpenGL4.GL.BindTexture(OpenTK.Graphics.OpenGL4.TextureTarget.Texture2D, _flareTarget.Handle);
            _compositeShader.SetInt("texture0", 0);
            _compositeShader.SetInt("texture1", 1);
            
            renderer.DrawFBOToScreen(source);
            renderer.End();

            if (destination != null) renderer.PopRenderTarget();
            OpenTK.Graphics.OpenGL4.GL.ActiveTexture(OpenTK.Graphics.OpenGL4.TextureUnit.Texture0);
        }

        public override void Dispose()
        {
            base.Dispose();
            _thresholdShader?.Dispose();
            _genShader?.Dispose();
            _blurShader?.Dispose();
            _streakShader?.Dispose();
            _irisShader?.Dispose();
            _compositeShader?.Dispose();
            _thresholdTarget?.Dispose();
            _flareTarget?.Dispose();
            _blurTarget?.Dispose();
        }
    }
}
