using System;
using OpenTK.Mathematics;
using OpenTK.Graphics.OpenGL4;
using Virtual3D.Draw;

namespace Virtual3D.World
{
    public class SSRPostProcess : PostProcess
    {
        public override string Name => "SSR";

        public float Intensity { get; set; } = 0.5f;
        public int MaxSteps { get; set; } = 48;
        public float StepSize { get; set; } = 0.15f;
        public float Thickness { get; set; } = 0.2f;
        public float BlurRadius { get; set; } = 4.0f;

        private Shader? _ssrShader;
        private Shader? _pyramidShader;
        private Shader? _blurShader;
        private Shader? _compositeShader;
        
        private int _pyramidTex;
        private int _pyramidFbo;
        private int _pyramidWidth;
        private int _pyramidHeight;
        private const int PYRAMID_LEVELS = 6;

        private RenderTarget2D? _reflTarget;
        private RenderTarget2D? _blurTarget;

        public SSRPostProcess()
        {
            InitializeShaders();
        }

        private void InitializeShaders()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string vPath = System.IO.Path.Combine(baseDir, "Shaders/pp_vert.vert");
            
            _ssrShader = new Shader(vPath, System.IO.Path.Combine(baseDir, "Shaders/ssr.frag"));
            _pyramidShader = new Shader(vPath, System.IO.Path.Combine(baseDir, "Shaders/depth_pyramid.frag"));
            _blurShader = new Shader(vPath, System.IO.Path.Combine(baseDir, "Shaders/ssr_blur.frag"));
            _compositeShader = new Shader(vPath, System.IO.Path.Combine(baseDir, "Shaders/ssr_composite.frag"));
        }

        public override void Resize(int width, int height)
        {
            base.Resize(width, height);
            
            if (_pyramidTex != 0) GL.DeleteTexture(_pyramidTex);
            if (_pyramidFbo != 0) GL.DeleteFramebuffer(_pyramidFbo);

            _pyramidWidth = width / 2;
            _pyramidHeight = height / 2;

            _pyramidTex = GL.GenTexture();
            GL.BindTexture(TextureTarget.Texture2D, _pyramidTex);
            GL.TexStorage2D(TextureTarget2d.Texture2D, PYRAMID_LEVELS, SizedInternalFormat.R32f, _pyramidWidth, _pyramidHeight);
            
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.NearestMipmapNearest);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);

            _pyramidFbo = GL.GenFramebuffer();

            _reflTarget?.Dispose();
            _blurTarget?.Dispose();
            _reflTarget = new RenderTarget2D(width, height, PixelInternalFormat.Rgba16f);
            _blurTarget = new RenderTarget2D(width, height, PixelInternalFormat.Rgba16f);
        }

        public override void Apply(Draw2D renderer, RenderTarget2D source, RenderTarget2D? destination, Action<Draw2D, string>? maskRequest = null)
        {
            if (_ssrShader == null || _pyramidShader == null || _blurShader == null || _compositeShader == null) return;
            if (_reflTarget == null || _blurTarget == null) return;

            var gBuffer = Renderer.GBuffer;
            if (gBuffer == null) return;

            // 1. Generate Depth Pyramid (Hi-Z) - Manual because it's multiple layers
            _pyramidShader.Use();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, _pyramidFbo);
            GL.Disable(EnableCap.DepthTest);
            GL.Disable(EnableCap.Blend);

            for (int i = 0; i < PYRAMID_LEVELS; i++)
            {
                int mipW = _pyramidWidth >> i;
                int mipH = _pyramidHeight >> i;
                if (mipW < 1) mipW = 1;
                if (mipH < 1) mipH = 1;

                GL.Viewport(0, 0, mipW, mipH);
                GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, _pyramidTex, i);

                int srcW = (i == 0) ? gBuffer.Width : _pyramidWidth >> (i - 1);
                int srcH = (i == 0) ? gBuffer.Height : _pyramidHeight >> (i - 1);
                int srcTex = (i == 0) ? gBuffer.DepthBufferHandle : _pyramidTex;

                _pyramidShader.SetVector2("uInputSize", new Vector2(srcW, srcH));
                GL.ActiveTexture(TextureUnit.Texture0);
                GL.BindTexture(TextureTarget.Texture2D, srcTex);
                if (i > 0) GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureBaseLevel, i - 1);
                _pyramidShader.SetInt("uInputDepth", 0);
                renderer.DrawFBOToScreenToCurrentFBO(); 
                if (i > 0) GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureBaseLevel, 0);
            }

            // 2. Initial SSR Pass (Isolate reflections)
            _reflTarget.Bind();
            GL.ClearColor(0, 0, 0, 0);
            GL.Clear(ClearBufferMask.ColorBufferBit);
            _reflTarget.Unbind(); // DrawFBOToFBO will re-bind it safely

            source.SetFilter(TextureMinFilter.LinearMipmapLinear, TextureMagFilter.Linear);
            GL.BindTexture(TextureTarget.Texture2D, source.Handle);
            GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);

            _ssrShader.Use();
            GL.ActiveTexture(TextureUnit.Texture1); GL.BindTexture(TextureTarget.Texture2D, gBuffer.DepthBufferHandle); _ssrShader.SetInt("uDepthMap", 1);
            GL.ActiveTexture(TextureUnit.Texture2); GL.BindTexture(TextureTarget.Texture2D, gBuffer.GetAttachmentHandle(1)); _ssrShader.SetInt("uNormalMap", 2);
            GL.ActiveTexture(TextureUnit.Texture3); GL.BindTexture(TextureTarget.Texture2D, gBuffer.GetAttachmentHandle(2)); _ssrShader.SetInt("uPropsMap", 3);
            GL.ActiveTexture(TextureUnit.Texture4); GL.BindTexture(TextureTarget.Texture2D, _pyramidTex); _ssrShader.SetInt("uDepthPyramid", 4);

            _ssrShader.SetMatrix4("uProjection", Renderer.ProjectionMatrix);
            _ssrShader.SetMatrix4("uView", Renderer.ViewMatrix);
            _ssrShader.SetMatrix4("uInvProjection", Matrix4.Invert(Renderer.ProjectionMatrix));
            _ssrShader.SetMatrix4("uInvView", Matrix4.Invert(Renderer.ViewMatrix));
            _ssrShader.SetFloat("uIntensity", Intensity);
            _ssrShader.SetInt("uMaxSteps", MaxSteps);
            _ssrShader.SetFloat("uStepSize", StepSize);
            _ssrShader.SetFloat("uThickness", Thickness);

            renderer.DrawFBOToFBO(source, _reflTarget, _ssrShader);

            // 3. Bilateral Blur Pass
            _blurTarget.Bind();
            GL.Clear(ClearBufferMask.ColorBufferBit);
            _blurTarget.Unbind();

            _blurShader.Use();
            GL.ActiveTexture(TextureUnit.Texture1); GL.BindTexture(TextureTarget.Texture2D, gBuffer.DepthBufferHandle); _blurShader.SetInt("uDepthMap", 1);
            GL.ActiveTexture(TextureUnit.Texture2); GL.BindTexture(TextureTarget.Texture2D, gBuffer.GetAttachmentHandle(1)); _blurShader.SetInt("uNormalMap", 2);
            GL.ActiveTexture(TextureUnit.Texture3); GL.BindTexture(TextureTarget.Texture2D, gBuffer.GetAttachmentHandle(2)); _blurShader.SetInt("uPropsMap", 3);
            
            _blurShader.SetVector2("uTexelSize", new Vector2(1.0f / source.Width, 1.0f / source.Height));
            _blurShader.SetFloat("uRadius", BlurRadius);

            renderer.DrawFBOToFBO(_reflTarget, _blurTarget, _blurShader);

            // 4. Final Composition
            _compositeShader.Use();
            GL.ActiveTexture(TextureUnit.Texture1); GL.BindTexture(TextureTarget.Texture2D, _blurTarget.Handle); _compositeShader.SetInt("uBlurredReflection", 1);
            
            renderer.DrawFBOToFBO(source, destination, _compositeShader);
            
            GL.ActiveTexture(TextureUnit.Texture0); // Clean up
        }

        public override void Dispose()
        {
            base.Dispose();
            _ssrShader?.Dispose();
            _pyramidShader?.Dispose();
            _blurShader?.Dispose();
            _compositeShader?.Dispose();
            _reflTarget?.Dispose();
            _blurTarget?.Dispose();
            if (_pyramidTex != 0) GL.DeleteTexture(_pyramidTex);
            if (_pyramidFbo != 0) GL.DeleteFramebuffer(_pyramidFbo);
        }
    }
}
