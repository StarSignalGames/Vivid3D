using System;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Input;

namespace Virtual3D.UI
{
    public static class UiCoordinates
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct WinPoint
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out WinPoint lpPoint);

        [DllImport("user32.dll")]
        private static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll")]
        private static extern bool ClientToScreen(IntPtr hWnd, ref WinPoint lpPoint);

        [DllImport("user32.dll")]
        private static extern bool ScreenToClient(IntPtr hWnd, ref WinPoint lpPoint);

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(WinPoint point);

        [DllImport("user32.dll")]
        private static extern IntPtr GetParent(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(WinPoint pt, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfoEx lpmi);

        private const uint MonitorDefaultToNearest = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct WinRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct MonitorInfoEx
        {
            public int Size;
            public WinRect Monitor;
            public WinRect Work;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string DeviceName;
        }

        public static Vector2 GetCursorScreenPosition()
        {
            if (!OperatingSystem.IsWindows())
            {
                // Wayland has no global window position; keep client-space mouse as "screen".
                if (Virtual3D.Core.GlfwPlatformBootstrap.IsWayland)
                    return new Vector2(GameInput.MouseX, GameInput.MouseY);
                if (GameManager.StateHost is LightWindow lw)
                    return new Vector2(lw.Location.X + GameInput.MouseX, lw.Location.Y + GameInput.MouseY);
                return new Vector2(GameInput.ScreenMouseX, GameInput.ScreenMouseY);
            }

            GetCursorPos(out WinPoint pt);
            return new Vector2(pt.X, pt.Y);
        }

        public static void SyncScreenMouse()
        {
            Vector2 screen = GetCursorScreenPosition();
            GameInput.ScreenMouseX = screen.X;
            GameInput.ScreenMouseY = screen.Y;
        }

        public static void SetCursorScreenPosition(Vector2 screen)
        {
            if (OperatingSystem.IsWindows())
            {
                SetCursorPos((int)MathF.Round(screen.X), (int)MathF.Round(screen.Y));
                SyncScreenMouse();
                return;
            }

            // Wayland forbids cursor warp unless the pointer is locked; editor look uses Grabbed
            // relative deltas instead (see SceneView.TickEditorLook). Sync bookkeeping only.
            if (Virtual3D.Core.GlfwPlatformBootstrap.IsWayland)
            {
                GameInput.ScreenMouseX = screen.X;
                GameInput.ScreenMouseY = screen.Y;
                return;
            }

            // X11: warp via OpenTK client MousePosition (glfwSetCursorPos).
            if (GameManager.StateHost is LightWindow lw)
            {
                float clientX = screen.X - lw.Location.X;
                float clientY = screen.Y - lw.Location.Y;
                lw.MousePosition = new Vector2(clientX, clientY);
                GameInput.MouseX = clientX;
                GameInput.MouseY = clientY;
            }

            GameInput.ScreenMouseX = screen.X;
            GameInput.ScreenMouseY = screen.Y;
        }

        /// <summary>
        /// If the cursor is within <paramref name="margin"/> px of a monitor edge and
        /// <paramref name="movementDelta"/> is pushing further outward, warp it to the opposite side.
        /// Returns true when a warp happened; caller should ignore mouse delta for that sample.
        /// </summary>
        public static bool TryWrapCursorAtMonitorEdges(Vector2 movementDelta, int margin = 4)
        {
            if (!OperatingSystem.IsWindows())
                return false;

            // No outward motion → never teleport (avoids wrap loops while idle on an edge).
            bool pushLeft = movementDelta.X < -0.01f;
            bool pushRight = movementDelta.X > 0.01f;
            bool pushUp = movementDelta.Y < -0.01f;
            bool pushDown = movementDelta.Y > 0.01f;
            if (!pushLeft && !pushRight && !pushUp && !pushDown)
                return false;

            GetCursorPos(out WinPoint pt);
            IntPtr monitor = MonitorFromPoint(pt, MonitorDefaultToNearest);
            if (monitor == IntPtr.Zero)
                return false;

            var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
            if (!GetMonitorInfo(monitor, ref info))
                return false;

            int left = info.Monitor.Left;
            int top = info.Monitor.Top;
            int right = info.Monitor.Right - 1;
            int bottom = info.Monitor.Bottom - 1;
            int width = right - left;
            int height = bottom - top;
            if (width < margin * 4 || height < margin * 4)
                return false;

            int x = pt.X;
            int y = pt.Y;
            bool wrapped = false;

            if (pushLeft && x <= left + margin)
            {
                x = right - margin;
                wrapped = true;
            }
            else if (pushRight && x >= right - margin)
            {
                x = left + margin;
                wrapped = true;
            }

            if (pushUp && y <= top + margin)
            {
                y = bottom - margin;
                wrapped = true;
            }
            else if (pushDown && y >= bottom - margin)
            {
                y = top + margin;
                wrapped = true;
            }

            if (!wrapped)
                return false;

            SetCursorPos(x, y);
            SyncScreenMouse();
            // Next OpenTK/host sample will see a large jump — swallow it.
            GameInput.SuppressMouseDeltaFrames = Math.Max(GameInput.SuppressMouseDeltaFrames, 2);
            return true;
        }

        public static Vector2 ClientToScreen(IntPtr hwnd, Vector2 client)
        {
            if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero)
            {
                if (Virtual3D.Core.GlfwPlatformBootstrap.IsWayland)
                    return client;
                if (GameManager.StateHost is LightWindow lw)
                    return new Vector2(lw.Location.X + client.X, lw.Location.Y + client.Y);
                return client;
            }

            var pt = new WinPoint
            {
                X = (int)MathF.Round(client.X),
                Y = (int)MathF.Round(client.Y)
            };
            ClientToScreen(hwnd, ref pt);
            return new Vector2(pt.X, pt.Y);
        }

        public static Vector2 ScreenToClient(IntPtr hwnd, Vector2 screen)
        {
            if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero)
            {
                if (Virtual3D.Core.GlfwPlatformBootstrap.IsWayland)
                    return screen;
                if (GameManager.StateHost is LightWindow lw)
                    return new Vector2(screen.X - lw.Location.X, screen.Y - lw.Location.Y);
                return screen;
            }

            var pt = new WinPoint
            {
                X = (int)MathF.Round(screen.X),
                Y = (int)MathF.Round(screen.Y)
            };
            ScreenToClient(hwnd, ref pt);
            return new Vector2(pt.X, pt.Y);
        }

        public static Vector2 GetMainWindowClientMouse()
        {
            if (OperatingSystem.IsWindows()
                && GameManager.StateHost is LightWindow lw
                && lw.NativeHandle != IntPtr.Zero)
                return ScreenToClient(lw.NativeHandle, GetCursorScreenPosition());
            return new Vector2(GameInput.MouseX, GameInput.MouseY);
        }

        /// <summary>
        /// True when the topmost window under the cursor is <paramref name="hwnd"/> or one of its children.
        /// Ignores windows covered by another (e.g. main editor over a floating panel).
        /// </summary>
        public static bool IsMouseOverWindowHwnd(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            if (!OperatingSystem.IsWindows())
            {
                // OS floating windows are Windows-only; treat the main OpenTK window as under the cursor.
                return true;
            }

            GetCursorPos(out WinPoint pt);
            IntPtr hit = WindowFromPoint(pt);
            return IsSameOrChildWindow(hit, hwnd);
        }

        private static bool IsSameOrChildWindow(IntPtr hwnd, IntPtr root)
        {
            IntPtr current = hwnd;
            while (current != IntPtr.Zero)
            {
                if (current == root) return true;
                current = GetParent(current);
            }
            return false;
        }

        public static Vector2 MainClientToScreen(Vector2 client)
        {
            if (OperatingSystem.IsWindows()
                && GameManager.StateHost is LightWindow lw
                && lw.NativeHandle != IntPtr.Zero)
                return ClientToScreen(lw.NativeHandle, client);
            if (Virtual3D.Core.GlfwPlatformBootstrap.IsWayland)
                return client;
            if (GameManager.StateHost is LightWindow host)
                return new Vector2(host.Location.X + client.X, host.Location.Y + client.Y);
            return client;
        }

        /// <summary>
        /// Maps a tab-strip grab point to a floating window title-bar local offset.
        /// Tab title text starts at <paramref name="tabLeftX"/> + 12px; window title at 10px.
        /// </summary>
        public static Vector2 TabStripToTitleGrab(
            Vector2 mouseClient,
            Vector2 containerAbs,
            float tabLeftX,
            float titleBarHeight)
        {
            const float tabTitlePad = 12f;
            const float winTitlePad = 10f;
            float mouseInContainerX = mouseClient.X - containerAbs.X;
            float mouseInContainerY = mouseClient.Y - containerAbs.Y;
            return new Vector2(
                winTitlePad + (mouseInContainerX - (tabLeftX + tabTitlePad)),
                Math.Clamp(mouseInContainerY, 0f, titleBarHeight));
        }
    }
}
