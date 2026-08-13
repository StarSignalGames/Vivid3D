using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.Vulkan;

namespace Virtual3D.UI
{
    /// <summary>
    /// Themed toast notifications — one small OS window per toast, bottom-right stack.
    /// Currently disabled: satellite Vulkan swapchains (same class of cost as floating panels)
    /// tank editor FPS. Re-enable with in-app toasts later.
    /// </summary>
    public static class NotificationManager
    {
        /// <summary>Master switch — leave false until toasts render inside the main client.</summary>
        public static bool Enabled { get; set; } = false;

        private const int VkLButton = 0x01;

        public const float ToastWidth = 440f;
        public const float ToastGap = 12f;
        public const float TitleBarHeight = 32f;
        public const float ContentPadding = 16f;
        public const float CloseButtonSize = 22f;
        public const float CloseButtonInset = 6f;
        public const float IconDisplaySize = 56f;
        public const float IconGap = 12f;
        public const float BodyTextOffsetY = 15f;
        public const float TitleScale = 0.88f;
        public const float BodyScale = 0.86f;
        public const float BodyLineHeight = 20f;
        public const float ScreenMargin = 16f;
        public const float DefaultDuration = 4.5f;
        public const float EnterDuration = 0.38f;
        public const float ExitDuration = 0.42f;
        public const float EnterSlideY = 56f;

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, bool bErase);

        private static readonly List<NotificationInstance> _instances = new();
        private static bool _clickWasDown;

        public static int ActiveCount => _instances.Count;

        public static void Send(string title, string content, float durationSeconds = DefaultDuration, Tex2D? image = null)
        {
            if (!Enabled) return;
            if (VulkanEngine.Context == null) return;

            title = string.IsNullOrWhiteSpace(title) ? "Notification" : title.Trim();
            content = content?.Trim() ?? string.Empty;

            float bodyTextWidth = ToastWidth - ContentPadding * 2f;
            if (image != null)
                bodyTextWidth -= IconDisplaySize + IconGap;

            var bodyLines = WrapBody(content, bodyTextWidth, 4);
            float textHeight = ContentPadding * 2f + BodyTextOffsetY
                + Math.Max(BodyLineHeight, bodyLines.Length * BodyLineHeight);
            float iconHeight = image != null ? ContentPadding * 2f + IconDisplaySize : 0f;
            float bodyHeight = Math.Max(textHeight, iconHeight);
            float height = TitleBarHeight + Math.Max(56f, bodyHeight);

            var entry = new NotificationEntry(title, content, ToastWidth, height, bodyLines, image)
            {
                Duration = Math.Max(0f, durationSeconds)
            };
            entry.LayoutChrome();

            _instances.Add(new NotificationInstance { Entry = entry });
        }

        public static void EarlyFrame(FrameEventArgs args)
        {
            if (!Enabled)
            {
                if (_instances.Count > 0)
                    Shutdown();
                return;
            }

            foreach (var inst in _instances)
                inst.Host?.PollEvents();

            HandleInput();
        }

        public static void LateFrame(FrameEventArgs args)
        {
            if (!Enabled) return;
            if (_instances.Count == 0)
                return;

            float dt = (float)args.Time;
            for (int i = _instances.Count - 1; i >= 0; i--)
            {
                _instances[i].Entry.Update(dt);
                if (_instances[i].Entry.IsExpired)
                {
                    DisposeInstance(_instances[i]);
                    _instances.RemoveAt(i);
                }
            }

            if (_instances.Count == 0)
                return;

            // Mark hosts that already existed last frame as ready to render.
            // This must happen BEFORE SyncHosts so that newly created hosts
            // (HostReadyToRender = false) don't get promoted until the next LateFrame.
            foreach (var inst in _instances)
            {
                if (inst.Host != null)
                    inst.HostReadyToRender = true;
            }

            SyncHosts();
            LayoutHosts();
        }

        public static void Render()
        {
            if (!Enabled) return;
            if (_instances.Count == 0)
                return;

            SyncHosts();
            LayoutHosts();

            foreach (var inst in _instances)
            {
                // Skip the very first frame after host creation.
                // Draw2D descriptor sets / pipelines are lazily initialised;
                // calling RecordFlushRust before they are ready causes a native
                // access violation inside VR_Draw2D_RecordFlush (0xC0000005).
                if (inst.Host != null && inst.HostReadyToRender)
                    inst.Host.Render(inst.Entry);
            }
        }

        public static void Shutdown()
        {
            foreach (var inst in _instances.ToArray())
                DisposeInstance(inst);
            _instances.Clear();
            _clickWasDown = false;
        }

        private static void SyncHosts()
        {
            foreach (var inst in _instances)
            {
                if (inst.Host != null) continue;

                try
                {
                    var size = new Vector2i(
                        (int)MathF.Ceiling(inst.Entry.Width),
                        (int)MathF.Ceiling(inst.Entry.Height));
                    inst.Host = new NotificationHost(new Vector2i(0, 0), size);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[NotificationManager] Failed to create host: {ex.Message}");
                }
            }
        }

        private static void LayoutHosts()
        {
            WinRect work = QueryPrimaryWorkArea();
            float stackFromBottom = ScreenMargin;

            for (int i = _instances.Count - 1; i >= 0; i--)
            {
                var inst = _instances[i];
                if (inst.Host == null) continue;

                var entry = inst.Entry;
                int screenX = work.Right - (int)ScreenMargin - (int)MathF.Ceiling(entry.Width) + (int)MathF.Round(entry.SlideOffsetX);
                int screenY = work.Bottom - (int)ScreenMargin - (int)MathF.Ceiling(entry.Height) - (int)MathF.Round(stackFromBottom) + (int)MathF.Round(entry.SlideOffsetY);

                inst.Host.MoveToScreen(new Vector2i(screenX, screenY));
                stackFromBottom += entry.Height + ToastGap;
            }
        }

        private static void HandleInput()
        {
            bool down = (GetAsyncKeyState(VkLButton) & 0x8000) != 0;
            if (!down || _clickWasDown)
            {
                _clickWasDown = down;
                return;
            }

            Vector2 screen = UiCoordinates.GetCursorScreenPosition();
            for (int i = _instances.Count - 1; i >= 0; i--)
            {
                var inst = _instances[i];
                if (inst.Host?.TryHandleCloseClick(screen, inst.Entry) == true)
                    break;
            }

            _clickWasDown = down;
        }

        private static void DisposeInstance(NotificationInstance inst)
        {
            if (inst.Host == null) return;

            var rect = inst.Host.ScreenBounds;
            inst.Host.Dispose();
            inst.Host = null;
            InvalidateEditorRegion(rect);
        }

        private static void InvalidateEditorRegion(WinRect screenRect)
        {
            if (GameManager.StateHost is not LightWindow lw || lw.NativeHandle == IntPtr.Zero)
                return;

            InvalidateRect(lw.NativeHandle, IntPtr.Zero, true);
        }

        private static WinRect QueryPrimaryWorkArea()
        {
            WinRect area = default;
            SystemParametersInfo(SpiGetWorkArea, 0, ref area, 0);
            return area;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct WinRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        private const uint SpiGetWorkArea = 0x0030;

        [DllImport("user32.dll")]
        private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref WinRect pvParam, uint fWinIni);

        private static string[] WrapBody(string text, float maxWidth, int maxLines)
        {
            if (string.IsNullOrEmpty(text))
                return Array.Empty<string>();

            Font? font = GameUI.CurrentTheme.Font ?? GameUI.CurrentFont;
            if (font == null)
                return new[] { Truncate(text, 100) };

            var lines = new List<string>();
            string[] words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            string current = "";

            foreach (string word in words)
            {
                string candidate = string.IsNullOrEmpty(current) ? word : current + " " + word;
                if (font.MeasureString(candidate, BodyScale).X <= maxWidth)
                {
                    current = candidate;
                    continue;
                }

                if (!string.IsNullOrEmpty(current))
                    lines.Add(current);

                current = word;
                if (lines.Count >= maxLines)
                    break;
            }

            if (lines.Count < maxLines && !string.IsNullOrEmpty(current))
                lines.Add(current);

            if (lines.Count == 0)
                lines.Add(Truncate(text, 100));
            else if (lines.Count == maxLines && words.Length > 0)
            {
                string last = lines[^1];
                if (font.MeasureString(last + "…", BodyScale).X > maxWidth)
                    last = Truncate(last, Math.Max(8, last.Length - 4));
                if (!last.EndsWith('…'))
                    last += "…";
                lines[^1] = last;
            }

            return lines.ToArray();
        }

        private static string Truncate(string text, int maxChars)
        {
            if (text.Length <= maxChars) return text;
            return text.Substring(0, Math.Max(0, maxChars - 1)) + "…";
        }

        private sealed class NotificationInstance
        {
            public NotificationEntry Entry = null!;
            public NotificationHost? Host;
            /// <summary>
            /// False on the frame the host is first created; set to true by LateFrame
            /// on the following frame so the Draw2D has time to finish lazy init.
            /// </summary>
            public bool HostReadyToRender = false;
        }
    }
}
