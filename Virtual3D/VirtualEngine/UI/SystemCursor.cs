using System;
using System.Runtime.InteropServices;

namespace Virtual3D.UI
{
    /// <summary>Applies Win32 stock cursors for all editor UI interaction.</summary>
    public static class SystemCursor
    {
        private const int IdcArrow = 32512;
        private const int IdcIbeam = 32513;
        private const int IdcHand = 32649;
        private const int IdcSizeWe = 32644;
        private const int IdcSizeNs = 32645;
        private const int IdcSizeNwse = 32642;
        private const int IdcSizeNesw = 32643;

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr LoadCursor(IntPtr hInstance, int lpCursorName);

        [DllImport("user32.dll")]
        private static extern IntPtr SetCursor(IntPtr hCursor);

        public static void ApplyArrow()
        {
            if (!OperatingSystem.IsWindows()) return;
            SetCursor(LoadCursor(IntPtr.Zero, IdcArrow));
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
            SetCursor(LoadCursor(IntPtr.Zero, id));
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
            if (Virtual3D.Core.GameCursorOverlay.IsActive)
                return;

            if (GameUI.MouseLockedControl is IWindow lockedWindow && lockedWindow.IsResizing)
            {
                ApplyResizeEdges(lockedWindow.GetActiveResizeEdges());
                return;
            }

            if (GameUI.MouseLockedControl is ISplitter lockedSplitter && lockedSplitter.IsSplitterDragging)
            {
                Apply(lockedSplitter.Orientation == SplitterOrientation.Horizontal
                    ? UICursorKind.SizeWestEast
                    : UICursorKind.SizeNorthSouth);
                return;
            }

            if (GameUI.HoveredControl?.CursorKind is UICursorKind hovered)
            {
                Apply(hovered);
                return;
            }

            ApplyArrow();
        }
    }
}
