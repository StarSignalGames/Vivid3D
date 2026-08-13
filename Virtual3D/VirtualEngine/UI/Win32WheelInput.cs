using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Virtual3D.Core;

namespace Virtual3D.UI
{
    /// <summary>
    /// Routes WM_MOUSEWHEEL on Windows directly to the HWND under the cursor.
    /// Avoids GLFW/OpenTK duplicate or opposing scroll deltas on satellite OS windows.
    /// Vulkan is unaffected — this only reads Win32 messages; windows stay ContextAPI.NoAPI.
    /// </summary>
    internal static class Win32WheelInput
    {
        private const uint WmMouseWheel = 0x020A;
        private const int WheelDelta = 120;

        [StructLayout(LayoutKind.Sequential)]
        private struct WinPoint
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out WinPoint lpPoint);

        [DllImport("user32.dll")]
        private static extern bool ScreenToClient(IntPtr hWnd, ref WinPoint lpPoint);

        [DllImport("comctl32.dll", SetLastError = true)]
        private static extern bool SetWindowSubclass(
            IntPtr hWnd, SubclassProc pfnSubclass, UIntPtr uIdSubclass, IntPtr dwRefData);

        [DllImport("comctl32.dll", SetLastError = true)]
        private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

        [DllImport("comctl32.dll", SetLastError = true)]
        private static extern bool RemoveWindowSubclass(
            IntPtr hWnd, SubclassProc pfnSubclass, UIntPtr uIdSubclass);

        private delegate IntPtr SubclassProc(
            IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, IntPtr dwRefData);

        private sealed class HostEntry
        {
            public required IntPtr Hwnd { get; init; }
            public float PendingScrollY;
        }

        private static readonly Dictionary<IntPtr, HostEntry> _hosts = new();
        private static readonly object _lock = new();
        private static SubclassProc? _hostProc;
        private static SubclassProc? _mainProc;
        private static IntPtr _mainHwnd;
        private static bool _mainHooked;

        public static bool IsSupported =>
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

        public static void RegisterHost(IntPtr hwnd)
        {
            if (!IsSupported || hwnd == IntPtr.Zero) return;

            _hostProc ??= HostSubclassProc;

            lock (_lock)
            {
                if (!_hosts.ContainsKey(hwnd))
                    _hosts[hwnd] = new HostEntry { Hwnd = hwnd };

                SetWindowSubclass(hwnd, _hostProc, UIntPtr.Zero, hwnd);
            }

            EnsureMainHook();
        }

        public static void UnregisterHost(IntPtr hwnd)
        {
            if (!IsSupported || hwnd == IntPtr.Zero || _hostProc == null) return;

            lock (_lock)
            {
                _hosts.Remove(hwnd);
                RemoveWindowSubclass(hwnd, _hostProc, UIntPtr.Zero);
            }
        }

        private static void EnsureMainHook()
        {
            if (_mainHooked || GameManager.StateHost is not LightWindow main || main.NativeHandle == IntPtr.Zero)
                return;

            _mainProc ??= MainSubclassProc;
            _mainHwnd = main.NativeHandle;
            if (SetWindowSubclass(_mainHwnd, _mainProc, new UIntPtr(1), _mainHwnd))
                _mainHooked = true;
        }

        /// <summary>Peek accumulated wheel lines without draining.</summary>
        public static float PeekScrollY(IntPtr hwnd)
        {
            if (!IsSupported || hwnd == IntPtr.Zero) return 0f;

            lock (_lock)
            {
                return _hosts.TryGetValue(hwnd, out var entry) ? entry.PendingScrollY : 0f;
            }
        }

        /// <summary>Drains accumulated wheel lines for one host (GLFW scroll units).</summary>
        public static float ConsumeScrollY(IntPtr hwnd)
        {
            if (!IsSupported || hwnd == IntPtr.Zero) return 0f;

            lock (_lock)
            {
                if (!_hosts.TryGetValue(hwnd, out var entry)) return 0f;
                float y = entry.PendingScrollY;
                entry.PendingScrollY = 0f;
                return y;
            }
        }

        private static IntPtr HostSubclassProc(
            IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, IntPtr dwRefData)
        {
            if (uMsg == WmMouseWheel)
            {
                Accumulate(hWnd, wParam);
                return IntPtr.Zero;
            }

            return DefSubclassProc(hWnd, uMsg, wParam, lParam);
        }

        private static IntPtr MainSubclassProc(
            IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, IntPtr dwRefData)
        {
            if (uMsg == WmMouseWheel && TryRouteToHostUnderCursor(wParam))
                return IntPtr.Zero;

            return DefSubclassProc(hWnd, uMsg, wParam, lParam);
        }

        private static bool TryRouteToHostUnderCursor(IntPtr wParam)
        {
            GetCursorPos(out WinPoint screen);
            lock (_lock)
            {
                foreach (var entry in _hosts.Values)
                {
                    if (!IsScreenPointInClient(entry.Hwnd, screen))
                        continue;

                    AddDelta(entry, wParam);
                    return true;
                }
            }

            return false;
        }

        private static void Accumulate(IntPtr hwnd, IntPtr wParam)
        {
            lock (_lock)
            {
                if (!_hosts.TryGetValue(hwnd, out var entry))
                {
                    entry = new HostEntry { Hwnd = hwnd };
                    _hosts[hwnd] = entry;
                }

                AddDelta(entry, wParam);
            }
        }

        private static void AddDelta(HostEntry entry, IntPtr wParam)
        {
            int delta = (short)((wParam.ToInt64() >> 16) & 0xffff);
            entry.PendingScrollY += delta / (float)WheelDelta;
        }

        private static bool IsScreenPointInClient(IntPtr hwnd, WinPoint screen)
        {
            var client = screen;
            if (!ScreenToClient(hwnd, ref client))
                return false;

            if (!GetClientRect(hwnd, out RECT rect))
                return false;

            return client.X >= rect.Left && client.X < rect.Right
                && client.Y >= rect.Top && client.Y < rect.Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);
    }
}
