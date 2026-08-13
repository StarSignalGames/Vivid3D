using System;
using System.IO;
using Virtual3D.Draw;
using OpenTK.Mathematics;
using OpenTK.Graphics.OpenGL4;
using System.ComponentModel;

namespace Virtual3D.World
{
    public enum CDOFDebugMode
    {
        Normal = 0,
        ShowCoC = 1,
        ShowBlur = 2,
        ShowDepth = 3
    }

    /// <summary>
    /// V6: Simplified Artistic Cinematic Depth of Field.
    /// Reverted to intuitive Point/Range/Blur controls as requested.
    /// </summary>
    public class CinematicDepthOfField : PostProcess
    {
        public override string Name => "Cinematic Depth of Field";

        [Category("Focus")]
        public float FocusPoint { get; set; } = 12.0f; // Focal Distance (meters)

        [Category("Focus")]
        public float FocusRange { get; set; } = 10.0f; // Softness ramp (meters)

        [Category("Blur")]
        public float BlurFactor { get; set; } = 60.0f; // Max pixel radius

        [Category("Blur")]
        public float BokehIntensity { get; set; } = 4.0f;

        [Category("Debug")]
        public CDOFDebugMode DebugMode { get; set; } = CDOFDebugMode.Normal;

        private Shader? _cocShader;
        private Shader? _blurShader;
        private Shader? _compositeShader;

        private RenderTarget2D? _cocTarget;
        private RenderTarget2D? _blurTarget;

        public CinematicDepthOfField()
        {
            InitializeShaders();
        }

        private void InitializeShaders()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string ppVert = Path.Combine(baseDir, "Shaders/pp_vert.vert");

            _cocShader = new Shader(ppVert, Path.Combine(baseDir, "Shaders/cdof_v5_coc.frag"));
            _blurShader = new Shader(ppVert, Path.Combine(baseDir, "Shaders/cdof_v6_blur.frag"));
            _compositeShader = new Shader(ppVert, Path.Combine(baseDir, "Shaders/cdof_v5_composite.frag"));
        }

        public override void Resize(int width, int height)
        {
            _cocTarget?.Dispose();
            _blurTarget?.Dispose();

            _cocTarget = new RenderTarget2D(width, height, PixelInternalFormat.Rg16f);
            _blurTarget = new RenderTarget2D(width / 2, height / 2, PixelInternalFormat.Rgba16f);
        }

        public override void Apply(Draw2D renderer, RenderTarget2D source, RenderTarget2D? destination, Action<Draw2D, string>? maskRequest = null)
        {
            if (_cocShader == null || _blurShader == null || _compositeShader == null) return;
            if (_cocTarget == null || _blurTarget == null) Resize(source.Width, source.Height);

            // 1. Pass 1: Simple Artistic CoC
            _cocShader.SetInt("uDepthMap", 1);
            _cocShader.SetFloat("uNear", Renderer.NearPlane);
            _cocShader.SetFloat("uFar", Renderer.FarPlane);
            _cocShader.SetFloat("uFocusPoint", FocusPoint);
            _cocShader.SetFloat("uFocusRange", FocusRange);

            DirectDraw.Blit(_cocTarget, _cocShader, 
                (0, source.Handle), 
                (1, Renderer.GBuffer?.DepthHandle ?? source.DepthHandle)
            );

            if (DebugMode == CDOFDebugMode.ShowCoC)
            {
                DirectDraw.Blit(destination, _cocTarget);
                return;
            }

            // 2. Pass 2: Weighted Bokeh Blur
            _blurShader.SetInt("uColorMap", 0);
            _blurShader.SetInt("uCoCMap", 1);
            _blurShader.SetFloat("uBlurAmount", BlurFactor);
            _blurShader.SetVector2("uTexelSize", new Vector2(1.0f / source.Width, 1.0f / source.Height));
            
            DirectDraw.Blit(_blurTarget, _blurShader, 
                (0, source.Handle), 
                (1, _cocTarget!.Handle)
            );

            if (DebugMode == CDOFDebugMode.ShowBlur)
            {
                DirectDraw.Blit(destination, _blurTarget);
                return;
            }

            // 3. Pass 3: Composite
            _compositeShader.SetInt("uColorMap", 0);
            _compositeShader.SetInt("uBlurMap", 1);
            _compositeShader.SetInt("uCoCMap", 2);
            _compositeShader.SetInt("uDebugMode", (int)DebugMode);

            DirectDraw.Blit(destination, _compositeShader, 
                (0, source.Handle), 
                (1, _blurTarget!.Handle), 
                (2, _cocTarget!.Handle)
            );
        }

        public override void Dispose()
        {
            _cocShader?.Dispose();
            _blurShader?.Dispose();
            _compositeShader?.Dispose();
            _cocTarget?.Dispose();
            _blurTarget?.Dispose();
        }
    }
}
