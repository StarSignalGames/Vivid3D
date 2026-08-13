using System;
using System.IO;
using StbImageSharp;
using Virtual3D.Core;
using Virtual3D.Draw;

namespace Virtual3D.UI
{
    public static class WindowIcons
    {
        public const string V3DIconFileName = "v3dicon.png";

        private static Tex2D? _v3d;
        private static bool _missingWarned;

        /// <summary>
        /// Overrides the default window icon (e.g. for the standalone installer that embeds its
        /// icon rather than shipping editor/v3dicon.png on disk).
        /// </summary>
        public static void SetDefaultIcon(Tex2D? icon)
        {
            _v3d = icon;
        }

        public static string V3DIconPath =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "editor", V3DIconFileName);

        /// <summary>
        /// Default Virtual3D window icon from editor/v3dicon.png.
        /// Decorative and optional: returns null (rather than throwing) when the file is absent,
        /// so hosts without the editor asset tree (e.g. the standalone installer) don't crash.
        /// </summary>
        public static Tex2D? V3D
        {
            get
            {
                if (_v3d != null)
                    return _v3d;

                string path = V3DIconPath;
                if (!File.Exists(path))
                {
                    if (!_missingWarned)
                    {
                        _missingWarned = true;
                        Console.WriteLine($"[WindowIcons] Optional window icon not found at {path}; using no icon.");
                    }
                    return null;
                }

                using Stream stream = File.OpenRead(path);
                ImageResult image = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
                _v3d = new Tex2D(image.Width, image.Height, image.Data)
                {
                    Path = path,
                    IsGuiPreview = true,
                    GenerateMipmaps = true
                };
                return _v3d;
            }
        }
    }
}
