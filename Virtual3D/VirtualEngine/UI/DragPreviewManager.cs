using System;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Input;
using Virtual3D.Vulkan;

namespace Virtual3D.UI
{
    /// <summary>
    /// Owns the OS drag-preview window so drag ghosts render above every editor window.
    /// </summary>
    public static class DragPreviewManager
    {
        private const int VkLButton = 0x01;

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        public static readonly Vector2 DefaultPreviewSize = new(220, 96);
        public static readonly Vector2 DefaultCursorAnchor = new(16, 16);

        private static DragPreviewHost? _host;
        private static Vector2 _cursorAnchor = DefaultCursorAnchor;
        private static Vector2 _previewSize = DefaultPreviewSize;
        private static byte[]? _lastPixels;
        private static int _lastWidth;
        private static int _lastHeight;

        public static bool IsActive => _host != null;

        public static void Start(Vector2 previewSize, Vector2? cursorAnchor = null)
        {
            Stop();
            if (GameUI.DragVisualRenderer == null) return;
            if (VulkanEngine.Context == null) return;
            // Without OS floating panels, GameUI draws the drag ghost in-canvas — skip the
            // layered Win32 host (and its DeviceWaitIdle capture) entirely.
            if (!FloatingWindowManager.EnableOsFloatingWindows) return;

            _cursorAnchor = cursorAnchor ?? DefaultCursorAnchor;
            _previewSize = previewSize;
            Vector2 screen = UiCoordinates.GetCursorScreenPosition();
            var loc = new Vector2i(
                (int)MathF.Round(screen.X - _cursorAnchor.X),
                (int)MathF.Round(screen.Y - _cursorAnchor.Y));

            try
            {
                _host = new DragPreviewHost(previewSize, loc);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[DragPreview] Failed to create OS preview window: {ex.Message}");
                _host = null;
            }
        }

        public static void Stop()
        {
            if (_host == null) return;
            try
            {
                _host.Dispose();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[DragPreview] Error disposing preview host: {ex.Message}");
            }
            _host = null;
            _lastPixels = null;
            _lastWidth = 0;
            _lastHeight = 0;
        }

        /// <summary>
        /// While dragging, read LMB from Win32 so release is detected across OS windows.
        /// No-op on Linux/macOS — OpenTK already owns mouse buttons (user32.dll is unavailable).
        /// </summary>
        public static void SyncGlobalMouseButtonsDuringDrag()
        {
            if (GameUI.DragData == null) return;
            if (!OperatingSystem.IsWindows()) return;
            int left = (int)MouseButton.Left;
            GameInput.MouseButtons[left] = (GetAsyncKeyState(VkLButton) & 0x8000) != 0;
        }

        /// <summary>
        /// Reconcile GameInput with global Win32 state after the main window may have overwritten
        /// mouse buttons from OpenTK (clicks that began on satellite windows are invisible there).
        /// </summary>
        public static void SyncGlobalInputDuringDrag()
        {
            if (GameUI.DragData == null) return;
            SyncGlobalMouseButtonsDuringDrag();
            Vector2 mainClient = UiCoordinates.GetMainWindowClientMouse();
            GameInput.MouseX = mainClient.X;
            GameInput.MouseY = mainClient.Y;
        }

        public static void EarlyFrame(FrameEventArgs args)
        {
            if (GameUI.DragData != null)
                SyncGlobalMouseButtonsDuringDrag();

            if (_host == null) return;

            if (GameUI.DragData == null || GameUI.DragVisualRenderer == null)
            {
                Stop();
                return;
            }

            SyncPosition();
        }

        /// <summary>
        /// Final drag-end check after UI had a chance to handle drops (runs before GameInput.Update).
        /// Used for cross-OS-window releases. Must never bare-EndDrag without delivering the sticky
        /// drop — a post-UI AsyncKeyState sync can invent a release edge GameUI never saw, which
        /// used to cancel Content Browser → Properties drops ~90% of the time.
        /// </summary>
        public static void LateFrame(FrameEventArgs args)
        {
            if (GameUI.DragData == null)
            {
                if (_host != null) Stop();
                return;
            }

            // In-canvas editor (no OS floating panels / preview host): GameUI.HandleGlobalDragEnd
            // already owns release. Re-syncing LMB here creates a late release edge and EndDrag
            // without OnDrop — that is the intermittent SceneImage / Tex2D drop failure.
            if (!FloatingWindowManager.EnableOsFloatingWindows && _host == null)
                return;

            SyncGlobalMouseButtonsDuringDrag();

            if (GameUI.DragData is IWindow { IsExternalFloating: true })
                return;

            if (!GameInput.IsButtonReleased((int)MouseButton.Left))
                return;

            if (!GameUI.DragDropHandled
                && GameUI.DragDropTarget is { IsVisible: true, IsEnabled: true } target)
            {
                try
                {
                    Console.WriteLine($"[DragPreview] LateFrame DROP on {target.GetType().Name} ({target.Name})");
                    target.OnDrop(GameUI.DragData);
                    GameUI.DragDropHandled = true;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[DragPreview] LateFrame drop failed: {ex.Message}");
                }
            }

            GameUI.EndDrag();
        }

        public static void Render()
        {
            if (_host == null || GameUI.DragVisualRenderer == null) return;
            SyncPosition();
            if (DragPreviewBitmapCapture.TryCapture(GameUI.DragVisualRenderer, _previewSize, out var pixels, out int w, out int h))
            {
                _lastPixels = pixels;
                _lastWidth = w;
                _lastHeight = h;
            }

            if (_lastPixels != null && _lastWidth > 0 && _lastHeight > 0)
                _host.UpdateBitmap(_lastPixels, _lastWidth, _lastHeight);
        }

        public static void Shutdown()
        {
            Stop();
            DragPreviewBitmapCapture.Dispose();
        }

        private static void SyncPosition()
        {
            if (_host == null) return;
            Vector2 screen = UiCoordinates.GetCursorScreenPosition();
            _host.MoveToScreen(new Vector2i(
                (int)MathF.Round(screen.X - _cursorAnchor.X),
                (int)MathF.Round(screen.Y - _cursorAnchor.Y)));
        }
    }
}
