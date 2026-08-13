using System;
using Virtual3D.Draw;

namespace Virtual3D.World
{
    public class TonemappingPostProcess : PostProcess
    {
        public override string Name => "Tonemapping";
        private Shader? _tonemapShader;

        public TonemappingPostProcess()
        {
            InitializeShaders();
        }

        private void InitializeShaders()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string vPath = System.IO.Path.Combine(baseDir, "Shaders/pp_vert.vert");
            string fPath = System.IO.Path.Combine(baseDir, "Shaders/tonemap.frag");
            _tonemapShader = new Shader(vPath, fPath);
        }

        public override void Apply(Draw2D renderer, RenderTarget2D source, RenderTarget2D? destination, Action<Draw2D, string>? maskRequest = null)
        {
            if (_tonemapShader == null) return;
            
            // Standardize sampler uniform to match tonemap.frag
            _tonemapShader.SetInt("texture0", 0);
            DirectDraw.Blit(destination, _tonemapShader, (0, source.Handle));
        }

        public override void Dispose()
        {
            base.Dispose();
            _tonemapShader?.Dispose();
        }
    }
}
