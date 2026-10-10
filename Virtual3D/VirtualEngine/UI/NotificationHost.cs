using System;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.Vulkan;

namespace Virtual3D.UI
{
    /// <summary>
    /// Small borderless topmost OS window for a single toast notification.
    /// </summary>
    internal sealed class NotificationHost : NativeWindow, IDisposable
    {
        private const int GwlExstyle = -20;
        private const int WsExTopmost = 0x00000008;
        private const int WsExToolwindow = 0x00000080;
        private const int WsExNoactivate = 0x08000000;
        private const uint SwpShowwindow = 0x0040;

        private static readonly IntPtr HwndTopmost = new(-1);

        [StructLayout(LayoutKind.Sequential)]
        private struct Margins
        {
            public int cxLeftWidth;
            public int cxRightWidth;
            public int cyTopHeight;
            public int cyBottomHeight;
        }

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(
            IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern bool DestroyWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("dwmapi.dll")]
        private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref Margins pMarInset);

        private const int SwHide = 0;

        private readonly IntPtr _hwnd;
        private readonly VulkanSwapchain _swapchain;
        private readonly Draw2D _renderer;
        private readonly Vector2i _clientSize;
        private bool _disposed;

        public NotificationManager.WinRect ScreenBounds
        {
            get
            {
                int pad = 8;
                return new NotificationManager.WinRect
                {
                    Left = Location.X - pad,
                    Top = Location.Y - pad,
                    Right = Location.X + _clientSize.X + pad,
                    Bottom = Location.Y + _clientSize.Y + pad
                };
            }
        }

        public NotificationHost(Vector2i screenLocation, Vector2i clientSize)
            : base(new NativeWindowSettings
            {
                ClientSize = clientSize,
                Title = "Notification",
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
            _clientSize = clientSize;
            unsafe { _hwnd = LightWindow.GetWin32Window(WindowPtr); }
            ApplyOsChrome();

            unsafe
            {
                _swapchain = new VulkanSwapchain(
                    VulkanEngine.Context,
                    WindowPtr,
                    (uint)Math.Max(1, FramebufferSize.X),
                    (uint)Math.Max(1, FramebufferSize.Y),
                    preferTransparentAlpha: true);
            }

            _renderer = new Draw2D(ClientSize.X, ClientSize.Y, _swapchain);
        }

        private void ApplyOsChrome()
        {
            if (_hwnd == IntPtr.Zero) return;

            int ex = GetWindowLong(_hwnd, GwlExstyle);
            SetWindowLong(_hwnd, GwlExstyle, ex | WsExTopmost | WsExToolwindow | WsExNoactivate);

            Margins margins = new Margins { cxLeftWidth = -1, cxRightWidth = -1, cyTopHeight = -1, cyBottomHeight = -1 };
            DwmExtendFrameIntoClientArea(_hwnd, ref margins);

            SetWindowPos(_hwnd, HwndTopmost, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | SwpShowwindow);
        }

        public void MoveToScreen(Vector2i screenLocation)
        {
            if (_hwnd == IntPtr.Zero) return;
            Location = screenLocation;
            SetWindowPos(
                _hwnd, HwndTopmost,
                screenLocation.X, screenLocation.Y, 0, 0,
                SwpShowwindow | 0x0001);
        }

        public void PollEvents() => ProcessEvents(0);

        public bool TryHandleCloseClick(Vector2 screenMouse, NotificationEntry entry)
        {
            if (_hwnd == IntPtr.Zero) return false;
            if (!UiCoordinates.IsMouseOverWindowHwnd(_hwnd)) return false;

            Vector2 local = UiCoordinates.ScreenToClient(_hwnd, screenMouse);
            if (entry.CloseButtonRect.Contains(local))
            {
                entry.BeginDismiss();
                return true;
            }

            return true;
        }

        public void Render(NotificationEntry entry)
        {
            if (_disposed || entry.IsExpired) return;
            if (FramebufferSize.X <= 0 || FramebufferSize.Y <= 0) return;

            var (imageIndex, result) = _swapchain.AcquireNextImage();
            if (result == Silk.NET.Vulkan.Result.ErrorOutOfDateKhr || result == Silk.NET.Vulkan.Result.ErrorSurfaceLostKhr)
            {
                _swapchain.Recreate((uint)FramebufferSize.X, (uint)FramebufferSize.Y);
                return;
            }

            if (result != Silk.NET.Vulkan.Result.Success && result != Silk.NET.Vulkan.Result.SuboptimalKhr)
                return;

            VulkanEngine.TransitionSwapchainImage(
                _swapchain, imageIndex,
                Silk.NET.Vulkan.ImageLayout.Undefined,
                Silk.NET.Vulkan.ImageLayout.ColorAttachmentOptimal,
                false,
                new Vector4(0, 0, 0, 0));

            _renderer.Resize(ClientSize.X, ClientSize.Y);
            _renderer.Begin();

            var theme = GameUI.CurrentTheme;
            Font? font = theme.Font ?? GameUI.CurrentFont;
            DrawToast(_renderer, font, theme, entry, Vector2.Zero);

            _renderer.End();

            var layoutResult = VulkanEngine.TransitionSwapchainImage(
                _swapchain, imageIndex,
                Silk.NET.Vulkan.ImageLayout.ColorAttachmentOptimal,
                Silk.NET.Vulkan.ImageLayout.PresentSrcKhr,
                false);
            if (layoutResult != OneTimeCommandResult.Succeeded)
            {
                if (layoutResult == OneTimeCommandResult.SubmittedTimedOut)
                {
                    try { _swapchain.Recreate((uint)ClientSize.X, (uint)ClientSize.Y); }
                    catch (Exception ex) { Console.WriteLine($"[NotificationHost] Swapchain recreate: {ex.Message}"); }
                }
                return;
            }

            _swapchain.Present(imageIndex);
        }

        private static void DrawToast(Draw2D renderer, Font? font, UITheme theme, NotificationEntry entry, Vector2 pos)
        {
            Vector2 size = new Vector2(entry.Width, entry.Height);
            float radius = theme.CornerRadius + 2f;

            renderer.DrawRoundedRectGradientVertical(
                pos,
                size,
                theme.WindowBgColorTop,
                theme.WindowBgColorBottom,
                radius);

            renderer.DrawRectGradientVertical(
                pos,
                new Vector2(size.X, NotificationManager.TitleBarHeight),
                theme.WindowTitleBarColorTop,
                theme.WindowTitleBarColorBottom,
                null);

            renderer.DrawLine(
                new Vector2(pos.X, pos.Y + NotificationManager.TitleBarHeight - 1f),
                new Vector2(pos.X + size.X, pos.Y + NotificationManager.TitleBarHeight - 1f),
                theme.WindowBorderColor * new Vector4(1, 1, 1, 0.55f));

            Vector2 closePos = pos + entry.CloseButtonRect.Location;
            float closeW = entry.CloseButtonRect.Width;
            float closeH = entry.CloseButtonRect.Height;
            renderer.DrawRoundedRect(
                closePos,
                new Vector2(closeW, closeH),
                theme.ButtonNormalTopColor,
                4f);
            renderer.DrawRoundedRectOutline(
                closePos,
                new Vector2(closeW, closeH),
                theme.ButtonNormalBorderColor,
                4f,
                1f);
            DrawCloseMark(renderer, closePos, closeW, closeH, theme.WindowTitleTextColor);

            if (entry.Image != null)
            {
                Vector2 iconPos = pos + entry.IconRect.Location;
                renderer.DrawRect(
                    iconPos,
                    new Vector2(entry.IconRect.Width, entry.IconRect.Height),
                    Vector4.One,
                    entry.Image);
            }

            if (font != null)
            {
                float titleY = pos.Y + (NotificationManager.TitleBarHeight - font.Height * NotificationManager.TitleScale) * 0.5f
                    + font.Ascent * NotificationManager.TitleScale;
                float titleMaxW = size.X - NotificationManager.CloseButtonSize
                    - NotificationManager.CloseButtonInset * 2f - 20f;
                string title = TruncateToWidth(font, entry.Title, titleMaxW, NotificationManager.TitleScale);
                font.DrawString(
                    renderer,
                    title,
                    new Vector2(pos.X + 12f, titleY),
                    NotificationManager.TitleScale,
                    theme.WindowTitleTextColor);

                float bodyY = pos.Y + NotificationManager.TitleBarHeight + NotificationManager.ContentPadding
                    + NotificationManager.BodyTextOffsetY;
                foreach (string line in entry.BodyLines)
                {
                    font.DrawString(
                        renderer,
                        line,
                        new Vector2(pos.X + entry.BodyTextX, bodyY),
                        NotificationManager.BodyScale,
                        theme.TextColor);
                    bodyY += NotificationManager.BodyLineHeight;
                }
            }

            renderer.DrawRoundedRectOutline(
                pos,
                size,
                theme.WindowBorderColor,
                radius,
                1.2f);
        }

        private static void DrawCloseMark(Draw2D renderer, Vector2 pos, float w, float h, Vector4 color)
        {
            float pad = MathF.Max(6f, w * 0.30f);
            Vector2 tl = pos + new Vector2(pad, pad);
            Vector2 br = pos + new Vector2(w - pad, h - pad);
            Vector2 tr = pos + new Vector2(w - pad, pad);
            Vector2 bl = pos + new Vector2(pad, h - pad);
            renderer.DrawLine(tl, br, color, 1.6f);
            renderer.DrawLine(tr, bl, color, 1.6f);
        }

        private static string TruncateToWidth(Font font, string text, float maxWidth, float scale)
        {
            if (font.MeasureString(text, scale).X <= maxWidth)
                return text;

            string ellipsized = text;
            while (ellipsized.Length > 1 && font.MeasureString(ellipsized + "…", scale).X > maxWidth)
                ellipsized = ellipsized[..^1];
            return ellipsized + "…";
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            HideNativeWindow();

            try
            {
                VulkanEngine.Context?.SafeDeviceWaitIdle();
                _renderer?.Dispose();
                _swapchain?.Dispose();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[NotificationHost] Error releasing GPU resources: {ex.Message}");
            }

            try
            {
                if (_hwnd != IntPtr.Zero)
                    DestroyWindow(_hwnd);
                if (Exists)
                    Close();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[NotificationHost] Error closing native window: {ex.Message}");
            }
        }

        private void HideNativeWindow()
        {
            if (_hwnd == IntPtr.Zero) return;
            ShowWindow(_hwnd, SwHide);
        }
    }

    internal enum NotificationPhase
    {
        Entering,
        Holding,
        Exiting,
        Done
    }

    internal sealed class NotificationEntry
    {
        public string Title { get; }
        public string Content { get; }
        public string[] BodyLines { get; }
        public float Width { get; }
        public float Height { get; }
        public float Duration { get; set; }
        public float SlideOffsetX { get; private set; }
        public float SlideOffsetY { get; private set; }
        public Rect CloseButtonRect { get; private set; }
        public Rect IconRect { get; private set; }
        public float BodyTextX { get; private set; }
        public Tex2D? Image { get; }
        public NotificationPhase Phase { get; private set; } = NotificationPhase.Entering;

        private float _enterAge;
        private float _holdAge;
        private float _exitAge;

        public NotificationEntry(string title, string content, float width, float height, string[] bodyLines, Tex2D? image = null)
        {
            Title = title;
            Content = content;
            Width = width;
            Height = height;
            BodyLines = bodyLines;
            Image = image;
            SlideOffsetX = width;
            SlideOffsetY = NotificationManager.EnterSlideY;
        }

        public void LayoutChrome()
        {
            CloseButtonRect = new Rect(
                Width - NotificationManager.CloseButtonSize - NotificationManager.CloseButtonInset,
                (NotificationManager.TitleBarHeight - NotificationManager.CloseButtonSize) * 0.5f,
                NotificationManager.CloseButtonSize,
                NotificationManager.CloseButtonSize);

            if (Image != null)
            {
                float iconY = NotificationManager.TitleBarHeight + NotificationManager.ContentPadding;
                IconRect = new Rect(
                    NotificationManager.ContentPadding,
                    iconY,
                    NotificationManager.IconDisplaySize,
                    NotificationManager.IconDisplaySize);
                BodyTextX = NotificationManager.ContentPadding + NotificationManager.IconDisplaySize + NotificationManager.IconGap;
            }
            else
            {
                IconRect = default;
                BodyTextX = NotificationManager.ContentPadding;
            }
        }

        public void BeginDismiss()
        {
            if (Phase == NotificationPhase.Exiting || Phase == NotificationPhase.Done)
                return;

            Phase = NotificationPhase.Exiting;
            _exitAge = 0f;
        }

        public void Update(float dt)
        {
            switch (Phase)
            {
                case NotificationPhase.Entering:
                    _enterAge += dt;
                    {
                        float t = Math.Clamp(_enterAge / NotificationManager.EnterDuration, 0f, 1f);
                        float eased = 1f - MathF.Pow(1f - t, 3f);
                        SlideOffsetX = Width * (1f - eased);
                        SlideOffsetY = NotificationManager.EnterSlideY * (1f - eased);
                        if (t >= 1f)
                        {
                            Phase = NotificationPhase.Holding;
                            SlideOffsetX = 0f;
                            SlideOffsetY = 0f;
                        }
                    }
                    break;

                case NotificationPhase.Holding:
                    _holdAge += dt;
                    SlideOffsetX = 0f;
                    SlideOffsetY = 0f;
                    if (Duration > 0f && _holdAge >= Duration)
                        BeginDismiss();
                    break;

                case NotificationPhase.Exiting:
                    _exitAge += dt;
                    {
                        float t = Math.Clamp(_exitAge / NotificationManager.ExitDuration, 0f, 1f);
                        float eased = t * t;
                        SlideOffsetX = Width * eased;
                        SlideOffsetY = 0f;
                        if (t >= 1f)
                            Phase = NotificationPhase.Done;
                    }
                    break;
            }
        }

        public bool IsExpired => Phase == NotificationPhase.Done;
    }

    internal readonly struct Rect
    {
        public readonly float X;
        public readonly float Y;
        public readonly float Width;
        public readonly float Height;

        public Rect(float x, float y, float width, float height)
        {
            X = x;
            Y = y;
            Width = width;
            Height = height;
        }

        public Vector2 Location => new(X, Y);

        public bool Contains(Vector2 point) =>
            point.X >= X && point.X <= X + Width &&
            point.Y >= Y && point.Y <= Y + Height;
    }
}
