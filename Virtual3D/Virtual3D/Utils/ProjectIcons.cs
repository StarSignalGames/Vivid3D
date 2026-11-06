using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using OpenTK.Windowing.Common.Input;
using StbImageSharp;
using Virtual3D.Draw;
using Virtual3D.UI;

namespace VirtualEditor.Utils
{
    public static class ProjectIcons
    {
        public const string V3DIconFileName = WindowIcons.V3DIconFileName;
        public const string V3DIcoFileName = "v3dicon.ico";

        private static WindowIcon? _osWindowIcon;
        private static byte[]? _iconRgba;
        private static int _iconWidth;
        private static int _iconHeight;

        public static string V3DIconPath => WindowIcons.V3DIconPath;

        public static string V3DIcoPath =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "editor", V3DIcoFileName);

        /// <summary>OpenTK / GLFW window icon (title bar). Prefer square sizes Windows accepts.</summary>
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
                    var images = new List<OpenTK.Windowing.Common.Input.Image>();
                    // Non-square source PNG — always ship square sizes for GLFW.
                    images.Add(DownscaleImage(_iconRgba!, _iconWidth, _iconHeight, 256, 256));
                    images.Add(DownscaleImage(_iconRgba!, _iconWidth, _iconHeight, 48, 48));
                    images.Add(DownscaleImage(_iconRgba!, _iconWidth, _iconHeight, 32, 32));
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

        /// <summary>
        /// Taskbar / Alt-Tab icon. On Win11 the taskbar wants a large ICON_BIG (often 256).
        /// Load the .ico with LoadImage — Bitmap.GetHicon() does not update the taskbar reliably.
        /// </summary>
        public static void ApplyTaskbarIcon(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero)
                return;

            string ico = V3DIcoPath;
            if (!File.Exists(ico))
            {
                Console.WriteLine($"[ProjectIcons] Taskbar ico missing: {ico}");
                return;
            }

            // ICON_BIG first (Win11 taskbar). Zero size = pick the largest entry in the .ico.
            IntPtr big = LoadImage(IntPtr.Zero, ico, ImageIcon, 0, 0, LrLoadFromFile | LrDefaultSize);
            if (big == IntPtr.Zero)
                big = LoadImage(IntPtr.Zero, ico, ImageIcon, 256, 256, LrLoadFromFile);
            IntPtr small = LoadImage(IntPtr.Zero, ico, ImageIcon, 32, 32, LrLoadFromFile);
            if (small == IntPtr.Zero)
                small = big;
            if (big == IntPtr.Zero && small == IntPtr.Zero)
            {
                Console.WriteLine($"[ProjectIcons] LoadImage failed for {ico} (err {Marshal.GetLastWin32Error()})");
                return;
            }

            if (big != IntPtr.Zero)
            {
                SendMessage(hwnd, WmSetIcon, (IntPtr)IconBig, big);
                SetClassLongPtr(hwnd, GclpHIcon, big);
            }
            if (small != IntPtr.Zero)
            {
                SendMessage(hwnd, WmSetIcon, (IntPtr)IconSmall, small);
                SetClassLongPtr(hwnd, GclpHIconSm, small);
            }

            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ProjectIcons] Applied taskbar icon from {ico}");
        }

        private const int WmSetIcon = 0x0080;
        private const int IconSmall = 0;
        private const int IconBig = 1;
        private const int ImageIcon = 1;
        private const int GclpHIcon = -14;
        private const int GclpHIconSm = -34;
        private const uint LrLoadFromFile = 0x0010;
        private const uint LrDefaultSize = 0x0040;

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadImage(IntPtr hInst, string name, int type, int cx, int cy, uint fuLoad);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", EntryPoint = "SetClassLongPtrW", CharSet = CharSet.Unicode)]
        private static extern IntPtr SetClassLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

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
