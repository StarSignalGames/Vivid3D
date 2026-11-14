using System;
using System.Runtime.InteropServices;
using Vivid3D.Core;

namespace Vivid3D.UI
{
    /// <summary>
    /// Applies Win32 stock cursors for all editor UI interaction.
    ///
    /// Windows sends WM_SETCURSOR on every mouse move and resets the cursor to the window
    /// class cursor unless the window answers that message. Setting the cursor only once per
    /// change (or every frame) therefore loses to that reset and flickers. The main window
    /// answers WM_SETCURSOR itself with the cursor chosen here, so the pointer shape stays
    /// stable while the mouse moves.
    /// </summary>
    public static class SystemCursor
    {
        private const int IdcArrow = 32512;
        private const int IdcIbeam = 32513;
        private const int IdcHand = 32649;
        private const int IdcSizeWe = 32644;
        private const int IdcSizeNs = 32645;
        private const int IdcSizeNwse = 32642;
        private const int IdcSizeNesw = 32643;

        private const uint WmSetCursor = 0x0020;
        private const int HtClient = 1;
        private const uint MainSubclassId = 2;

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr LoadCursor(IntPtr hInstance, int lpCursorName);

        [DllImport("user32.dll")]
        private static extern IntPtr SetCursor(IntPtr hCursor);

        [DllImport("comctl32.dll", SetLastError = true)]
        private static extern bool SetWindowSubclass(
            IntPtr hWnd, SubclassProc pfnSubclass, UIntPtr uIdSubclass, IntPtr dwRefData);

        [DllImport("comctl32.dll", SetLastError = true)]
        private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

        private delegate IntPtr SubclassProc(
            IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, IntPtr dwRefData);

        /// <summary>Cursor the main window shows for its client area (answered in WM_SETCURSOR).</summary>
        private static IntPtr _desired;
        private static SubclassProc? _mainProc;
        private static bool _mainHooked;

        /// <summary>True while the editor's Scene View is playing the game.</summary>
        public static bool SceneViewPlayActive { get; set; }

        /// <summary>
        /// True while the project game cursor is drawn under the pointer (Scene View play, mouse over the
        /// viewport). The OS pointer is blanked instead of showing the last editor cursor on top of it.
        /// </summary>
        public static bool HideOsPointer { get; private set; }

        /// <summary>Blank (or give back) the OS pointer. Applies immediately; the hook keeps it blank afterwards.</summary>
        public static void SetHideOsPointer(bool hide)
        {
            if (hide == HideOsPointer)
            {
                if (hide && OperatingSystem.IsWindows())
                    SetCursor(IntPtr.Zero);
                return;
            }

            HideOsPointer = hide;
            _hasHoverState = false; // re-apply the editor cursor once the pointer is given back
            if (!OperatingSystem.IsWindows())
                return;
            if (hide)
            {
                EnsureMainHook();
                SetCursor(IntPtr.Zero);
            }
            else
            {
                ApplyArrow();
            }
        }

        private static bool _hasHoverState;
        private static UIControl? _lastHovered;
        private static UICursorKind? _lastKind;

        private static void SetDesired(IntPtr handle)
        {
            _desired = handle;
            SetCursor(handle);
        }

        public static void ApplyArrow()
        {
            if (!OperatingSystem.IsWindows()) return;
            SetDesired(LoadCursor(IntPtr.Zero, IdcArrow));
        }

        public static void Apply(UICursorKind kind)
        {
            if (!OperatingSystem.IsWindows()) return;
            int id = kind switch
            {
                UICursorKind.IBeam => IdcIbeam,
                UICursorKind.Hand => IdcHand,
                UICursorKind.SizeWestEast => IdcSizeWe,
                UICursorKind.SizeNorthSouth => IdcSizeNs,
                UICursorKind.SizeNorthWestSouthEast => IdcSizeNwse,
                UICursorKind.SizeNorthEastSouthWest => IdcSizeNesw,
                _ => IdcArrow,
            };
            SetDesired(LoadCursor(IntPtr.Zero, id));
        }

        public static void ApplyResizeEdges(WindowResizeEdges edges)
        {
            if (!OperatingSystem.IsWindows()) return;
            if (edges == WindowResizeEdges.None)
            {
                ApplyArrow();
                return;
            }

            bool horizontal = (edges & (WindowResizeEdges.Left | WindowResizeEdges.Right)) != 0;
            bool vertical = (edges & (WindowResizeEdges.Top | WindowResizeEdges.Bottom)) != 0;

            if (horizontal && vertical)
            {
                bool hasLeft = (edges & WindowResizeEdges.Left) != 0;
                bool hasRight = (edges & WindowResizeEdges.Right) != 0;
                bool hasTop = (edges & WindowResizeEdges.Top) != 0;
                bool hasBottom = (edges & WindowResizeEdges.Bottom) != 0;
                Apply((hasLeft && hasTop) || (hasRight && hasBottom)
                    ? UICursorKind.SizeNorthWestSouthEast
                    : UICursorKind.SizeNorthEastSouthWest);
            }
            else if (horizontal)
                Apply(UICursorKind.SizeWestEast);
            else if (vertical)
                Apply(UICursorKind.SizeNorthSouth);
            else
                ApplyArrow();
        }

        /// <summary>Pick the cursor for the current UI hover / drag state.</summary>
        public static void ApplyForUi()
        {
            // Project game cursor owns the pointer (drawn in Draw2D) — do not force a Win32 stock cursor.
            if (Vivid3D.Core.GameCursorOverlay.IsActive)
            {
                if (HideOsPointer)
                {
                    // Over the Scene View play surface: blank the OS pointer so only the game cursor shows.
                    if (OperatingSystem.IsWindows())
                    {
                        EnsureMainHook();
                        SetCursor(IntPtr.Zero);
                    }
                    _hasHoverState = false; // re-apply the editor cursor once the pointer leaves
                    return;
                }
                // Test Project / GamePlayer own their window's pointer; editor play over editor chrome falls through.
                if (!SceneViewPlayActive)
                    return;
            }

            EnsureMainHook();

            if (GameUI.MouseLockedControl is IWindow lockedWindow && lockedWindow.IsResizing)
            {
                ApplyResizeEdges(lockedWindow.GetActiveResizeEdges());
                _hasHoverState = false; // force a hover re-apply once the drag ends
                return;
            }

            if (GameUI.MouseLockedControl is ISplitter lockedSplitter && lockedSplitter.IsSplitterDragging)
            {
                Apply(lockedSplitter.Orientation == SplitterOrientation.Horizontal
                    ? UICursorKind.SizeWestEast
                    : UICursorKind.SizeNorthSouth);
                _hasHoverState = false;
                return;
            }

            // Only change the cursor when the control under the pointer or its cursor kind changes.
            UIControl? hovered = GameUI.HoveredControl;
            UICursorKind? kind = hovered?.CursorKind;
            if (_hasHoverState && ReferenceEquals(hovered, _lastHovered) && kind == _lastKind)
                return;

            _hasHoverState = true;
            _lastHovered = hovered;
            _lastKind = kind;
            if (kind is UICursorKind k)
                Apply(k);
            else
                ApplyArrow();
        }

        /// <summary>Installs the WM_SETCURSOR handler on the main editor window once it exists.</summary>
        private static void EnsureMainHook()
        {
            if (_mainHooked || !OperatingSystem.IsWindows())
                return;
            if (GameManager.StateHost is not LightWindow main || main.NativeHandle == IntPtr.Zero)
                return;

            _mainProc ??= MainSubclassProc;
            if (SetWindowSubclass(main.NativeHandle, _mainProc, new UIntPtr(MainSubclassId), IntPtr.Zero))
                _mainHooked = true;
        }

        private static IntPtr MainSubclassProc(
            IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, IntPtr dwRefData)
        {
            // Hit-test code is the low word of lParam. Only the client area uses our cursor.
            if (uMsg == WmSetCursor && (lParam.ToInt64() & 0xFFFF) == HtClient && HideOsPointer)
            {
                SetCursor(IntPtr.Zero);
                return new IntPtr(1);
            }

            if (uMsg == WmSetCursor && (lParam.ToInt64() & 0xFFFF) == HtClient && _desired != IntPtr.Zero)
            {
                SetCursor(_desired);
                return new IntPtr(1); // handled: stop Windows from resetting the cursor
            }

            return DefSubclassProc(hWnd, uMsg, wParam, lParam);
        }
    }
}
