using System;
using System.IO;
using OpenTK.Windowing.Common.Input;
using StbImageSharp;
using Virtual3D.Draw;
using Virtual3D.UI;

namespace VirtualEditor.Utils
{
    public static class ProjectIcons
    {
        public const string V3DIconFileName = WindowIcons.V3DIconFileName;

        private static WindowIcon? _osWindowIcon;
        private static byte[]? _iconRgba;
        private static int _iconWidth;
        private static int _iconHeight;

        public static string V3DIconPath => WindowIcons.V3DIconPath;

        /// <summary>Taskbar / title-bar icon for the main editor window.</summary>
        public static WindowIcon? OsWindowIcon
        {
            get
            {
                if (_osWindowIcon != null)
                    return _osWindowIcon;

                if (!TryLoadIconPixels(out string? path))
                    return null;

                try
                {
                    var images = new System.Collections.Generic.List<OpenTK.Windowing.Common.Input.Image>
                    {
                        new OpenTK.Windowing.Common.Input.Image(_iconWidth, _iconHeight, _iconRgba!)
                    };

                    if (_iconWidth > 32 || _iconHeight > 32)
                        images.Add(DownscaleImage(_iconRgba!, _iconWidth, _iconHeight, 32, 32));
                    if (_iconWidth > 16 || _iconHeight > 16)
                        images.Add(DownscaleImage(_iconRgba!, _iconWidth, _iconHeight, 16, 16));

                    _osWindowIcon = new WindowIcon(images.ToArray());
                    return _osWindowIcon;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ProjectIcons] Failed to build OS window icon from {path}: {ex.Message}");
                    return null;
                }
            }
        }

        /// <summary>Virtual3D project icon from editor/v3dicon.png next to the editor executable.</summary>
        public static Tex2D? V3DProject => WindowIcons.V3D;

        private static bool TryLoadIconPixels(out string? path)
        {
            path = V3DIconPath;
            if (_iconRgba != null)
                return true;

            if (!File.Exists(path))
            {
                Console.WriteLine($"[ProjectIcons] File not found: {path}");
                return false;
            }

            try
            {
                using Stream stream = File.OpenRead(path);
                ImageResult image = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
                _iconWidth = image.Width;
                _iconHeight = image.Height;
                _iconRgba = image.Data;
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ProjectIcons] Failed to load {path}: {ex.Message}");
                return false;
            }
        }

        private static OpenTK.Windowing.Common.Input.Image DownscaleImage(byte[] src, int sw, int sh, int dw, int dh)
        {
            byte[] data = new byte[dw * dh * 4];
            for (int y = 0; y < dh; y++)
            {
                int sy = y * sh / dh;
                for (int x = 0; x < dw; x++)
                {
                    int sx = x * sw / dw;
                    int si = (sy * sw + sx) * 4;
                    int di = (y * dw + x) * 4;
                    data[di] = src[si];
                    data[di + 1] = src[si + 1];
                    data[di + 2] = src[si + 2];
                    data[di + 3] = src[si + 3];
                }
            }

            return new OpenTK.Windowing.Common.Input.Image(dw, dh, data);
        }
    }
}
