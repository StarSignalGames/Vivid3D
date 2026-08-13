using System;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    /// <summary>
    /// V4: Unified Hardened DirectDraw utility.
    /// Standardized 0..1 coordinate system with enforced Sampler Completeness.
    /// Strictly eliminates the "Black Screen" bug by forcing Linear filtering on all source textures.
    /// </summary>
    public static class DirectDraw
    {
        private static int _vao;
        private static int _vbo;
        private static int _ebo;
        private static bool _initialized = false;
        private static Shader _blitShader;

        public static void Initialize()
        {
            if (_initialized) return;

            // Load Pass-Through Shader
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            _blitShader = new Shader(
                System.IO.Path.Combine(baseDir, "Shaders/pp_vert.vert"), 
                System.IO.Path.Combine(baseDir, "Shaders/pp_blit.frag")
            );

            // Unified Normalized Quad: 0.0 to 1.0
            // Mapping: (0,0) Top-Left, (1,1) Bottom-Right
            float[] vertices = {
                // Pos (x, y, z, w)      // UV        // Color (R, G, B, A)
                0.0f, 0.0f, 0.0f, 1.0f,  0.0f, 1.0f,  1.0f, 1.0f, 1.0f, 1.0f, // 0: Top-Left
                0.0f, 1.0f, 0.0f, 1.0f,  0.0f, 0.0f,  1.0f, 1.0f, 1.0f, 1.0f, // 1: Bottom-Left
                1.0f, 1.0f, 0.0f, 1.0f,  1.0f, 0.0f,  1.0f, 1.0f, 1.0f, 1.0f, // 2: Bottom-Right
                1.0f, 0.0f, 0.0f, 1.0f,  1.0f, 1.0f,  1.0f, 1.0f, 1.0f, 1.0f, // 3: Top-Right
            };

            uint[] indices = {
                0, 1, 2, 
                0, 2, 3
            };

            _vao = GL.GenVertexArray();
            _vbo = GL.GenBuffer();
            _ebo = GL.GenBuffer();

            GL.BindVertexArray(_vao);

            GL.BindBuffer(BufferTarget.ArrayBuffer, _vbo);
            GL.BufferData(BufferTarget.ArrayBuffer, vertices.Length * sizeof(float), vertices, BufferUsageHint.StaticDraw);

            GL.BindBuffer(BufferTarget.ElementArrayBuffer, _ebo);
            GL.BufferData(BufferTarget.ElementArrayBuffer, indices.Length * sizeof(uint), indices, BufferUsageHint.StaticDraw);

            const int stride = 10 * sizeof(float);

            GL.EnableVertexAttribArray(0);
            GL.VertexAttribPointer(0, 4, VertexAttribPointerType.Float, false, stride, 0);

            GL.EnableVertexAttribArray(1);
            GL.VertexAttribPointer(1, 2, VertexAttribPointerType.Float, false, stride, 4 * sizeof(float));

            GL.EnableVertexAttribArray(2);
            GL.VertexAttribPointer(2, 4, VertexAttribPointerType.Float, false, stride, 6 * sizeof(float));

            GL.BindVertexArray(0);
            _initialized = true;
        }

        public static void Blit(int srcHandle, RenderTarget2D dst)
        {
            if (!_initialized) Initialize();
            _blitShader.SetInt("uColorMap", 0);
            Blit(dst, _blitShader, (0, srcHandle));
        }

        public static void Blit(RenderTarget2D src, RenderTarget2D dst)
        {
            Blit(src.Handle, dst);
        }

        public static void Blit(RenderTarget2D? dst, Shader shader, params (int, int)[] textures)
        {
            if (!_initialized) Initialize();

            // 1. Setup Target and Viewport
            if (dst != null)
            {
                GL.BindFramebuffer(FramebufferTarget.Framebuffer, dst.FboHandle);
                GL.Viewport(0, 0, dst.Width, dst.Height);
            }
            else
            {
                GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
            }

            // 2. HARDENED PIPELINE STATE
            GL.Disable(EnableCap.DepthTest);
            GL.Disable(EnableCap.CullFace);
            GL.Disable(EnableCap.Blend);
            GL.Disable(EnableCap.ScissorTest);
            GL.Disable(EnableCap.StencilTest);
            GL.DepthMask(false);
            GL.ColorMask(true, true, true, true);

            // 3. Setup Shader and Projection
            shader.Use();
            // Unified Ortho: Maps our 0..1 quad to -1..1 NDC.
            var projection = Matrix4.CreateOrthographicOffCenter(0, 1, 1, 0, -1, 1);
            shader.SetMatrix4("projection", projection);

            // 4. BIND TEXTURES WITH SAMPLER HARDENING
            if (textures != null)
            {
                foreach (var tex in textures)
                {
                    if (tex.Item2 <= 0) continue;

                    GL.ActiveTexture((TextureUnit)((int)TextureUnit.Texture0 + tex.Item1));
                    GL.BindTexture(TextureTarget.Texture2D, tex.Item2);
                    
                    // Unified Sampler Selection:
                    // Color and Velocity maps use Linear for smooth transitions.
                    // Depth and NeighborMax use Nearest for mathematical precision.
                    TextureMinFilter minFilter = TextureMinFilter.Linear;
                    TextureMagFilter magFilter = TextureMagFilter.Linear;

                    // FORCE NEAREST: NeighborMax (Unit 3) and Depth (Unit 1) 
                    // must NOT interpolate to maintain sharp search boundaries.
                    bool needsNearest = (tex.Item1 == 1 && (shader.Name?.Contains("coc") == true || shader.Name?.Contains("cmblur") == true));
                    needsNearest = needsNearest || (tex.Item1 == 3);

                    if (needsNearest)
                    {
                        minFilter = TextureMinFilter.Nearest;
                        magFilter = TextureMagFilter.Nearest;
                    }

                    GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)minFilter);
                    GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)magFilter);
                    GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
                    GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
                }
            }

            // 5. Render
            GL.BindVertexArray(_vao);
            GL.DrawElements(PrimitiveType.Triangles, 6, DrawElementsType.UnsignedInt, 0);
            GL.BindVertexArray(0);

            // 6. Final Cleanup
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
            GL.ActiveTexture(TextureUnit.Texture0);
            GL.BindTexture(TextureTarget.Texture2D, 0);
            GL.UseProgram(0);
        }

        public static void Dispose()
        {
            if (!_initialized) return;
            _blitShader?.Dispose();
            GL.DeleteVertexArray(_vao);
            GL.DeleteBuffer(_vbo);
            GL.DeleteBuffer(_ebo);
            _initialized = false;
        }
    }
}
