using System;
using System.IO;
using OpenTK.Mathematics;
using OpenTK.Graphics.OpenGL4;
using Virtual3D.Draw;

namespace Virtual3D.World
{
    public class SSGIPostProcess : PostProcess
    {
        public override string Name => "SSGI";

        public float Intensity { get; set; } = 1.0f;
        public int MaxSteps { get; set; } = 32;
        public float StepSize { get; set; } = 0.15f;
        public float Thickness { get; set; } = 0.005f;
        public int RayCount { get; set; } = 4; // Lowered for temporal accumulation
        public float BlurRadius { get; set; } = 4.0f;

        private Shader? _ssgiShader;
        private Shader? _pyramidShader;
        private Shader? _blurShader;
        private Shader? _compositeShader;
        
        private int _pyramidTex;
        private int _pyramidFbo;
        private int _pyramidWidth;
        private int _pyramidHeight;
        private const int PYRAMID_LEVELS = 6;

        private RenderTarget2D? _giTarget;
        private RenderTarget2D? _blurTarget;
        private RenderTarget2D? _prevGITarget;

        public SSGIPostProcess()
        {
            Console.WriteLine("[SSGI] Initializing PostProcess...");
            InitializeShaders();
        }

        private string? GetShaderPath(string filename)
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string localPath = Path.Combine(baseDir, "Shaders", filename);
            if (File.Exists(localPath)) return localPath;

            string? dir = baseDir;
            while (dir != null)
            {
                string sourcePath = Path.Combine(dir, "Virtual3D", "Shaders", filename);
                if (File.Exists(sourcePath)) return sourcePath;
                
                sourcePath = Path.Combine(dir, "Shaders", filename);
                if (File.Exists(sourcePath)) return sourcePath;

                var parent = Directory.GetParent(dir);
                if (parent == null) break;
                dir = parent.FullName;
            }
            return null;
        }

        private void InitializeShaders()
        {
            try
            {
                string? vPath = GetShaderPath("pp_vert.vert");
                if (vPath == null) throw new Exception("Could not find pp_vert.vert");

                _ssgiShader = new Shader(vPath, GetShaderPath("ssgi.frag") ?? throw new Exception("ssgi.frag missing"));
                _pyramidShader = new Shader(vPath, GetShaderPath("depth_pyramid.frag") ?? throw new Exception("depth_pyramid.frag missing"));
                _blurShader = new Shader(vPath, GetShaderPath("ssgi_blur.frag") ?? throw new Exception("ssgi_blur.frag missing"));
                _compositeShader = new Shader(vPath, GetShaderPath("ssgi_composite.frag") ?? throw new Exception("ssgi_composite.frag missing"));

                Console.WriteLine($"[SSGI] Shaders loaded. SSGI Handle: {_ssgiShader.Handle}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SSGI] FATAL SHADER ERROR: {ex.Message}");
            }
        }

        public override void Resize(int width, int height)
        {
            base.Resize(width, height);
            Console.WriteLine($"[SSGI] Resizing targets to {width}x{height}");
            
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

            _giTarget?.Dispose();
            _blurTarget?.Dispose();
            _prevGITarget?.Dispose();

            // HALF-RESOLUTION PERFORMANCE: 1/4 total pixels for 4x speedup
            int halfW = width / 2;
            int halfH = height / 2;

            _giTarget = new RenderTarget2D(halfW, halfH, PixelInternalFormat.Rgba16f);
            _blurTarget = new RenderTarget2D(halfW, halfH, PixelInternalFormat.Rgba16f);
            _prevGITarget = new RenderTarget2D(halfW, halfH, PixelInternalFormat.Rgba16f);
            
            Console.WriteLine($"[SSGI] Half-Res Targets created: {halfW}x{halfH}");
        }

        public override void Apply(Draw2D renderer, RenderTarget2D source, RenderTarget2D? destination, Action<Draw2D, string>? maskRequest = null)
        {
            // Safety: Ensure targets are created
            if (_giTarget == null || _blurTarget == null)
            {
                Console.WriteLine("[SSGI] Targets were null in Apply, forcing Resize...");
                Resize(source.Width, source.Height);
            }

            if (_ssgiShader == null || _pyramidShader == null || _blurShader == null || _compositeShader == null) return;

            var gBuffer = Renderer.GBuffer;
            if (gBuffer == null) return;

            // Diagnostic: Log FBO status once per few seconds if needed, but here just check for nulls
            if (source.Handle == 0) { Console.WriteLine("[SSGI] WARNING: Source handle is 0"); return; }

            // 1. Generate Depth Pyramid (Hi-Z)
            _pyramidShader.Use();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, _pyramidFbo);
            GL.Disable(EnableCap.DepthTest);
            GL.Disable(EnableCap.Blend);
            GL.DepthMask(false);

            for (int i = 0; i < PYRAMID_LEVELS; i++)
            {
                int mipW = Math.Max(1, _pyramidWidth >> i);
                int mipH = Math.Max(1, _pyramidHeight >> i);

                GL.Viewport(0, 0, mipW, mipH);
                GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, _pyramidTex, i);

                int srcW = (i == 0) ? gBuffer.Width : Math.Max(1, _pyramidWidth >> (i - 1));
                int srcH = (i == 0) ? gBuffer.Height : Math.Max(1, _pyramidHeight >> (i - 1));
                int srcTex = (i == 0) ? gBuffer.DepthBufferHandle : _pyramidTex;

                _pyramidShader.SetVector2("uInputSize", new Vector2(srcW, srcH));
                _pyramidShader.SetMatrix4("projection", Matrix4.CreateOrthographicOffCenter(0, 1, 1, 0, -1, 1));
                
                GL.ActiveTexture(TextureUnit.Texture0);
                GL.BindTexture(TextureTarget.Texture2D, srcTex);
                if (i > 0) GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureBaseLevel, i - 1);
                _pyramidShader.SetInt("uInputDepth", 0);
                
                renderer.DrawFBOToScreenToCurrentFBO(); 
                
                if (i > 0) GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureBaseLevel, 0);
            }

            // 2. SSGI Pass
            _ssgiShader.Use();
            _ssgiShader.SetMatrix4("uProjection", Renderer.ProjectionMatrix);
            _ssgiShader.SetMatrix4("uInvProjection", Matrix4.Invert(Renderer.ProjectionMatrix));
            _ssgiShader.SetMatrix4("uView", Renderer.ViewMatrix);
            _ssgiShader.SetFloat("uIntensity", Intensity);
            _ssgiShader.SetInt("uMaxSteps", MaxSteps);
            _ssgiShader.SetFloat("uStepSize", StepSize);
            _ssgiShader.SetFloat("uThickness", Thickness);
            _ssgiShader.SetInt("uRayCount", RayCount);
            _ssgiShader.SetInt("uFrameCount", (int)Renderer.FrameCount);
            _ssgiShader.SetFloat("uNear", Renderer.NearPlane);
            _ssgiShader.SetFloat("uFar", Renderer.FarPlane);

            _ssgiShader.SetInt("texture0", 0);
            _ssgiShader.SetInt("uDepthMap", 1);
            _ssgiShader.SetInt("uNormalMap", 2);
            _ssgiShader.SetInt("uAlbedoMap", 3);
            _ssgiShader.SetInt("uDepthPyramid", 4);
            _ssgiShader.SetInt("uVelocityMap", 5);
            _ssgiShader.SetInt("uPrevGI", 6);

            DirectDraw.Blit(_giTarget, _ssgiShader, 
                (0, source.Handle), 
                (1, gBuffer.DepthBufferHandle), 
                (2, gBuffer.GetAttachmentHandle(1)), 
                (3, gBuffer.GetAttachmentHandle(4)), 
                (4, _pyramidTex),
                (5, gBuffer.GetAttachmentHandle(3)), // Velocity Buffer
                (6, _prevGITarget?.Handle ?? 0)     // Previous Frame GI
            );

            // 3. Denoise Pass
            _blurShader.Use();
            _blurShader.SetInt("texture0", 0);
            _blurShader.SetInt("uDepthMap", 1);
            _blurShader.SetInt("uNormalMap", 2);
            _blurShader.SetVector2("uTexelSize", new Vector2(1.0f / _giTarget.Width, 1.0f / _giTarget.Height));
            _blurShader.SetFloat("uRadius", BlurRadius);
            _blurShader.SetFloat("uNear", Renderer.NearPlane);
            _blurShader.SetFloat("uFar", Renderer.FarPlane);

            DirectDraw.Blit(_blurTarget, _blurShader, 
                (0, _giTarget.Handle),
                (1, gBuffer.DepthBufferHandle),
                (2, gBuffer.GetAttachmentHandle(1))
            );

            // 4. Final Composition
            _compositeShader.Use();
            _compositeShader.SetInt("texture0", 0);
            _compositeShader.SetInt("uIndirectLight", 1);
            _compositeShader.SetInt("uAlbedoMap", 2);
            _compositeShader.SetFloat("uIntensity", Intensity);

            DirectDraw.Blit(destination, _compositeShader, 
                (0, source.Handle),
                (1, _blurTarget.Handle),
                (2, gBuffer.GetAttachmentHandle(4))
            );

            // 5. Store result for next frame temporal accumulation
            // We store the blurred/denoised version for higher stability
            if (_blurTarget != null && _prevGITarget != null) {
                DirectDraw.Blit(_blurTarget, _prevGITarget);
            }
        }

        public override void Dispose()
        {
            base.Dispose();
            _ssgiShader?.Dispose();
            _pyramidShader?.Dispose();
            _blurShader?.Dispose();
            _compositeShader?.Dispose();
            _giTarget?.Dispose();
            _blurTarget?.Dispose();
            _prevGITarget?.Dispose();
            if (_pyramidTex != 0) GL.DeleteTexture(_pyramidTex);
            if (_pyramidFbo != 0) GL.DeleteFramebuffer(_pyramidFbo);
        }
    }
}
