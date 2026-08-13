using OpenTK.Graphics.OpenGL4;
using System;

namespace Virtual3D.Draw
{
    public class TexCube : IDisposable
    {
        public int Handle { get; private set; }
        public int Width { get; private set; }
        public int Height { get; private set; }
        public bool Mipmapped { get; private set; }
        public Virtual3D.Vulkan.VulkanTexture? VulkanTexture { get; set; }
        /// <summary>HAL cube texture (DX12 / future backends).</summary>
        public Virtual3D.Graphics.Texture? HalTexture { get; set; }

        public static implicit operator TexCube?(Virtual3D.Vulkan.VulkanTexture? vkTex) => vkTex != null ? new TexCube() { VulkanTexture = vkTex, Width = (int)vkTex.Width, Height = (int)vkTex.Height } : null;

        public static TexCube FromHal(Virtual3D.Graphics.Texture tex)
            => new TexCube
            {
                HalTexture = tex ?? throw new ArgumentNullException(nameof(tex)),
                Width = (int)tex.Width,
                Height = (int)tex.Height,
                Mipmapped = tex.MipLevels > 1
            };

        public TexCube() { }

        public TexCube(int resolution, PixelInternalFormat internalFormat = PixelInternalFormat.Rgba16f, bool mipmaps = false)
        {
            Width = resolution;
            Height = resolution;
            Mipmapped = mipmaps;

            Handle = GL.GenTexture();
            GL.BindTexture(TextureTarget.TextureCubeMap, Handle);

            PixelType pixelType = (internalFormat == PixelInternalFormat.Rgba16f || internalFormat == PixelInternalFormat.Rgba32f) 
                ? PixelType.Float : PixelType.UnsignedByte;

            for (int i = 0; i < 6; i++)
            {
                GL.TexImage2D(TextureTarget.TextureCubeMapPositiveX + i, 0, internalFormat, resolution, resolution, 0, PixelFormat.Rgba, pixelType, IntPtr.Zero);
            }

            GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
            GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureMinFilter, mipmaps ? (int)TextureMinFilter.LinearMipmapLinear : (int)TextureMinFilter.Linear);
            GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
            GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
            GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureWrapR, (int)TextureWrapMode.ClampToEdge);

            if (mipmaps)
            {
                GL.GenerateMipmap(GenerateMipmapTarget.TextureCubeMap);
            }
        }

        public void Use(TextureUnit unit = TextureUnit.Texture0)
        {
            GL.ActiveTexture(unit);
            GL.BindTexture(TextureTarget.TextureCubeMap, Handle);
        }

        public void Dispose()
        {
            if (Handle != 0)
            {
                GL.DeleteTexture(Handle);
                Handle = 0;
            }
            HalTexture?.Dispose();
            HalTexture = null;
        }
    }
}
