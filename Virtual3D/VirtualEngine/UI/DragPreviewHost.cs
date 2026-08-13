using System;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;

namespace Virtual3D.UI
{
    /// <summary>
    /// Borderless topmost OS window that displays drag-preview pixels captured from the
    /// main Vulkan device. Mouse-transparent so drop targets underneath still receive input.
    /// </summary>
    public sealed class DragPreviewHost : NativeWindow, IDisposable
    {
        private const int GwlExstyle = -20;
        private const int WsExTopmost = 0x00000008;
        private const int WsExToolwindow = 0x00000080;
        private const int WsExNoactivate = 0x08000000;
        private const int WsExTransparent = 0x00000020;
        private const int WsExLayered = 0x00080000;
        private const uint SwpNomove = 0x0002;
        private const uint SwpNosize = 0x0001;
        private const uint SwpNoactivate = 0x0010;
        private const uint SwpShowwindow = 0x0040;
        private const uint UlwAlpha = 0x00000002;
        private const byte AcSrcOver = 0x00;
        private const byte AcSrcAlpha = 0x01;

        private static readonly IntPtr HwndTopmost = new(-1);

        [StructLayout(LayoutKind.Sequential)]
        private struct Point
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Size
        {
            public int Cx;
            public int Cy;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BlendFunction
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(
            IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool DestroyWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool UpdateLayeredWindow(
            IntPtr hwnd,
            IntPtr hdcDst,
            IntPtr pptDst,
            ref Size psize,
            IntPtr hdcSrc,
            ref Point pptSrc,
            uint crKey,
            ref BlendFunction pblend,
            uint dwFlags);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateDIBSection(
            IntPtr hdc,
            ref Virtual3D.Core.LightWindow.BITMAPINFO pbmi,
            uint usage,
            out IntPtr ppvBits,
            IntPtr hSection,
            uint dwOffset);

        private const int SwHide = 0;
        private const uint DibRgbColors = 0;

        private readonly IntPtr _hwnd;
        private readonly Vector2 _clientSize;
        private IntPtr _dibSection;
        private IntPtr _dibBits;
        private IntPtr _memDc;
        private IntPtr _oldBitmap;
        private int _bitmapWidth;
        private int _bitmapHeight;
        private bool _disposed;

        public DragPreviewHost(Vector2 clientSize, Vector2i screenLocation)
            : base(new NativeWindowSettings
            {
                ClientSize = new Vector2i(
                    Math.Max(32, (int)MathF.Round(clientSize.X)),
                    Math.Max(24, (int)MathF.Round(clientSize.Y))),
                Title = "DragPreview",
                API = ContextAPI.NoAPI,
                Flags = ContextFlags.ForwardCompatible,
                WindowBorder = WindowBorder.Hidden,
                WindowState = WindowState.Normal,
                StartVisible = true,
                Location = screenLocation,
                NumberOfSamples = 0,
                StencilBits = 8,
            })
        {
            _clientSize = new Vector2(ClientSize.X, ClientSize.Y);
            unsafe { _hwnd = Virtual3D.Core.LightWindow.GetWin32Window(WindowPtr); }
            ApplyOsChrome();
            EnsureBitmap(ClientSize.X, ClientSize.Y);
        }

        private void ApplyOsChrome()
        {
            if (_hwnd == IntPtr.Zero) return;
            int ex = GetWindowLong(_hwnd, GwlExstyle);
            SetWindowLong(_hwnd, GwlExstyle, ex | WsExTopmost | WsExToolwindow | WsExNoactivate | WsExTransparent | WsExLayered);
            SetWindowPos(_hwnd, HwndTopmost, 0, 0, 0, 0, SwpNomove | SwpNosize | SwpNoactivate | SwpShowwindow);
        }

        public void MoveToScreen(Vector2i topLeft)
        {
            if (_hwnd == IntPtr.Zero) return;
            SetWindowPos(
                _hwnd, HwndTopmost,
                topLeft.X, topLeft.Y, 0, 0,
                SwpNosize | SwpNoactivate | SwpShowwindow);
        }

        public void UpdateBitmap(byte[] premultipliedBgra, int width, int height)
        {
            if (_disposed || _hwnd == IntPtr.Zero || premultipliedBgra == null) return;
            if (width <= 0 || height <= 0) return;

            EnsureBitmap(width, height);
            int expected = width * height * 4;
            if (premultipliedBgra.Length < expected) return;

            Marshal.Copy(premultipliedBgra, 0, _dibBits, expected);

            var size = new Size { Cx = width, Cy = height };
            var src = new Point();
            var blend = new BlendFunction
            {
                BlendOp = AcSrcOver,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = AcSrcAlpha
            };

            // pptDst = NULL: only update content/alpha here. Window positioning is owned by
            // MoveToScreen; passing a dst point would re-position the window (to 0,0) every
            // bitmap update, fighting MoveToScreen and causing the preview to flicker to the
            // top-left corner.
            UpdateLayeredWindow(_hwnd, IntPtr.Zero, IntPtr.Zero, ref size, _memDc, ref src, 0, ref blend, UlwAlpha);
        }

        public void HideNativeWindow()
        {
            if (_hwnd == IntPtr.Zero) return;
            ShowWindow(_hwnd, SwHide);
        }

        public void DestroyNativeWindow()
        {
            if (_hwnd == IntPtr.Zero) return;
            DestroyWindow(_hwnd);
        }

        private void EnsureBitmap(int width, int height)
        {
            if (_dibSection != IntPtr.Zero && _bitmapWidth == width && _bitmapHeight == height)
                return;

            ReleaseBitmap();

            var bmi = new Virtual3D.Core.LightWindow.BITMAPINFO
            {
                bmiHeader = new Virtual3D.Core.LightWindow.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<Virtual3D.Core.LightWindow.BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -height,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0
                }
            };

            _memDc = CreateCompatibleDC(IntPtr.Zero);
            _dibSection = CreateDIBSection(_memDc, ref bmi, DibRgbColors, out _dibBits, IntPtr.Zero, 0);
            _oldBitmap = SelectObject(_memDc, _dibSection);
            _bitmapWidth = width;
            _bitmapHeight = height;
        }

        private void ReleaseBitmap()
        {
            if (_memDc != IntPtr.Zero)
            {
                if (_oldBitmap != IntPtr.Zero)
                    SelectObject(_memDc, _oldBitmap);
                DeleteDC(_memDc);
            }
            if (_dibSection != IntPtr.Zero)
                DeleteObject(_dibSection);

            _memDc = IntPtr.Zero;
            _dibSection = IntPtr.Zero;
            _dibBits = IntPtr.Zero;
            _oldBitmap = IntPtr.Zero;
            _bitmapWidth = 0;
            _bitmapHeight = 0;
        }

        public new void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            HideNativeWindow();
            ReleaseBitmap();

            try
            {
                DestroyNativeWindow();
                if (Exists)
                    Close();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[DragPreview] Error closing native window: {ex.Message}");
            }
        }
    }
}
