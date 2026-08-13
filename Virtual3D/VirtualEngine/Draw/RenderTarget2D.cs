using OpenTK.Graphics.OpenGL4;
using System;
using System.Collections.Generic;

namespace Virtual3D.Draw
{
    public class RenderTarget2D : Tex2D
    {
        public int FboHandle { get; private set; }
        public int DepthBufferHandle { get; private set; } // This is now a Texture Handle
        public List<int> ColorBufferHandles { get; private set; } = new List<int>();
        public IReadOnlyList<int> Handles => ColorBufferHandles;
        public int DepthHandle => DepthBufferHandle;
        private DrawBuffersEnum[] _drawBuffers;
        private PixelInternalFormat[] _formats;
        public bool OwnsTextures { get; set; } = true;


        public RenderTarget2D(int width, int height, PixelInternalFormat format = PixelInternalFormat.Rgba) : base(width, height, null, format)
        {
            GenerateMipmaps = false;
            ColorBufferHandles.Add(Handle);
            _formats = new[] { format };

            if (Renderer.IsVulkan) return;
            // Create Framebuffer
            FboHandle = GL.GenFramebuffer();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, FboHandle);

            // Attach original texture to FBO attachment 0
            GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, Handle, 0);

            // Create Depth Texture
            DepthBufferHandle = GL.GenTexture();
            GL.BindTexture(TextureTarget.Texture2D, DepthBufferHandle);
            GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.DepthComponent32f, width, height, 0, PixelFormat.DepthComponent, PixelType.Float, IntPtr.Zero);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
            GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, TextureTarget.Texture2D, DepthBufferHandle, 0);

            _drawBuffers = new DrawBuffersEnum[] { DrawBuffersEnum.ColorAttachment0 };
            CheckStatus();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }

        // MRT Constructor
        public RenderTarget2D(int width, int height, PixelInternalFormat[] formats) : base(width, height, null, formats[0])
        {
            GenerateMipmaps = false;
            ColorBufferHandles.Add(Handle);
            _formats = formats;

            if (Renderer.IsVulkan) return;
            FboHandle = GL.GenFramebuffer();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, FboHandle);

            // Attachment 0 is the base texture
            GL.BindTexture(TextureTarget.Texture2D, Handle);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
            GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, Handle, 0);

            // Create additional color attachments
            for (int i = 1; i < formats.Length; i++)
            {
                int tex = GL.GenTexture();
                GL.BindTexture(TextureTarget.Texture2D, tex);
                PixelFormat pFormat = PixelFormat.Rgba;
                PixelType pType = PixelType.UnsignedByte;

                if (formats[i] == PixelInternalFormat.Rg16f || formats[i] == PixelInternalFormat.Rg32f) pFormat = PixelFormat.Rg;
                if (formats[i] == PixelInternalFormat.Rgba16f || formats[i] == PixelInternalFormat.Rgba32f || 
                    formats[i] == PixelInternalFormat.Rg16f || formats[i] == PixelInternalFormat.Rg32f) pType = PixelType.Float;

                GL.TexImage2D(TextureTarget.Texture2D, 0, formats[i], width, height, 0, pFormat, pType, IntPtr.Zero);
                
                // Set reasonable defaults for post-processing targets
                GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
                GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
                GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
                GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);

                GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0 + i, TextureTarget.Texture2D, tex, 0);
                ColorBufferHandles.Add(tex);
            }

            // Create Depth Texture
            DepthBufferHandle = GL.GenTexture();
            GL.BindTexture(TextureTarget.Texture2D, DepthBufferHandle);
            GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.DepthComponent32f, width, height, 0, PixelFormat.DepthComponent, PixelType.Float, IntPtr.Zero);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
            GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, TextureTarget.Texture2D, DepthBufferHandle, 0);

            // Setup Draw Buffers
            _drawBuffers = new DrawBuffersEnum[formats.Length];
            for (int i = 0; i < formats.Length; i++) _drawBuffers[i] = DrawBuffersEnum.ColorAttachment0 + i;
            GL.DrawBuffers(_drawBuffers.Length, _drawBuffers);

            CheckStatus();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }

        private void CheckStatus()
        {
            var status = GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
            if (status != FramebufferErrorCode.FramebufferComplete)
            {
                throw new Exception($"Framebuffer is incomplete: {status}");
            }
        }

        public void Bind()
        {
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, FboHandle);
            GL.Viewport(0, 0, Width, Height);
            if (_drawBuffers != null)
            {
                GL.DrawBuffers(_drawBuffers.Length, _drawBuffers);
            }
        }

        public void Unbind()
        {
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }

        public override void Resize(int width, int height)
        {
            if (Width == width && Height == height) return;
            base.Resize(width, height); // Resizes the first attachment (Handle)

            GL.BindFramebuffer(FramebufferTarget.Framebuffer, FboHandle);

            // Resize additional color attachments
            for (int i = 1; i < ColorBufferHandles.Count; i++)
            {
                int tex = ColorBufferHandles[i];
                GL.BindTexture(TextureTarget.Texture2D, tex);
                
                PixelFormat pFormat = PixelFormat.Rgba;
                PixelType pType = PixelType.UnsignedByte;
                PixelInternalFormat format = _formats[i];

                if (format == PixelInternalFormat.Rg16f || format == PixelInternalFormat.Rg32f) pFormat = PixelFormat.Rg;
                if (format == PixelInternalFormat.Rgba16f || format == PixelInternalFormat.Rgba32f || 
                    format == PixelInternalFormat.Rg16f || format == PixelInternalFormat.Rg32f) pType = PixelType.Float;

                GL.TexImage2D(TextureTarget.Texture2D, 0, format, width, height, 0, pFormat, pType, IntPtr.Zero);
                GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0 + i, TextureTarget.Texture2D, tex, 0);
            }

            // Resize Depth Texture
            GL.BindTexture(TextureTarget.Texture2D, DepthBufferHandle);
            GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.DepthComponent32f, width, height, 0, PixelFormat.DepthComponent, PixelType.Float, IntPtr.Zero);
            GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, TextureTarget.Texture2D, DepthBufferHandle, 0);

            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }

        public void InjectExternalTextures(int color0, int albedo, int normal, int velocity, int depth)
        {
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, FboHandle);
            
            // Rebind attachments
            GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, color0, 0);
            GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment1, TextureTarget.Texture2D, albedo, 0);
            GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment2, TextureTarget.Texture2D, normal, 0);
            GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment3, TextureTarget.Texture2D, velocity, 0);
            GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, TextureTarget.Texture2D, depth, 0);

            // Update internal handle lists so Dispose/UseAttachment work correctly
            if (ColorBufferHandles.Count >= 4)
            {
                // Prevent leaking the original GL-allocated textures before we replace them with Vulkan imports
                if (OwnsTextures)
                {
                    if (Handle != 0 && Handle != color0) GL.DeleteTexture(Handle);
                    if (ColorBufferHandles[1] != 0 && ColorBufferHandles[1] != albedo) GL.DeleteTexture(ColorBufferHandles[1]);
                    if (ColorBufferHandles[2] != 0 && ColorBufferHandles[2] != normal) GL.DeleteTexture(ColorBufferHandles[2]);
                    if (ColorBufferHandles[3] != 0 && ColorBufferHandles[3] != velocity) GL.DeleteTexture(ColorBufferHandles[3]);
                    if (DepthBufferHandle != 0 && DepthBufferHandle != depth) GL.DeleteTexture(DepthBufferHandle);
                }

                OwnsTextures = false;
                Handle = color0;
                ColorBufferHandles[0] = color0;
                ColorBufferHandles[1] = albedo;
                ColorBufferHandles[2] = normal;
                ColorBufferHandles[3] = velocity;
                DepthBufferHandle = depth;
            }

            CheckStatus();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }

        public int GetAttachmentHandle(int index) => ColorBufferHandles[index];

        public void UseAttachment(int index, TextureUnit unit)
        {
            if (index < 0 || index >= ColorBufferHandles.Count) return;
            GL.ActiveTexture(unit);
            GL.BindTexture(TextureTarget.Texture2D, ColorBufferHandles[index]);
        }

        public void UseDepth(TextureUnit unit)
        {
            GL.ActiveTexture(unit);
            GL.BindTexture(TextureTarget.Texture2D, DepthBufferHandle);
        }

        public override void Dispose()
        {
            if (FboHandle != 0)
            {
                GL.DeleteFramebuffer(FboHandle);
                FboHandle = 0;
            }
            if (OwnsTextures)
            {
                if (DepthBufferHandle != 0)
                {
                    GL.DeleteTexture(DepthBufferHandle); // Now delete texture, not renderbuffer
                    DepthBufferHandle = 0;
                }
                // First texture is handled by base Tex2D.Dispose()
                for (int i = 1; i < ColorBufferHandles.Count; i++)
                {
                    GL.DeleteTexture(ColorBufferHandles[i]);
                }
            }
            else
            {
                // We don't own these textures, prevent base.Dispose from deleting the main handle
                Handle = 0;
            }
            ColorBufferHandles.Clear();
            base.Dispose();
        }

        public void SetFilter(TextureMinFilter minFilter, TextureMagFilter magFilter)
        {
            // Dummy for now
        }
    }
}
