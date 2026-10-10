using System;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.Input;
using Virtual3D.Vulkan;

namespace Virtual3D.UI
{
    /// <summary>
    /// A real OS window hosting a single floating <see cref="IWindow"/> panel.
    /// Shares the main Vulkan device/context — textures and shaders are not reloaded.
    /// Uses a borderless OS window plus the panel's virtual title bar so dock-drag stays
    /// in our input loop (native OS caption drag blocks the main render loop on Windows).
    /// </summary>
    public sealed class FloatingWindowHost : NativeWindow, IDisposable
    {
        private const int VkLButton = 0x01;
        private const int VkRButton = 0x02;
        private const int VkMButton = 0x04;
        private const int VkXButton1 = 0x05;
        private const int VkXButton2 = 0x06;

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out WinPoint lpPoint);

        [DllImport("user32.dll")]
        private static extern bool ScreenToClient(IntPtr hWnd, ref WinPoint lpPoint);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool DestroyWindow(IntPtr hWnd);

        private const int SwHide = 0;

        private const uint SwpNomove = 0x0002;
        private const uint SwpNosize = 0x0001;
        private const uint SwpNoactivate = 0x0010;
        private const uint SwpShowwindow = 0x0040;

        private static readonly IntPtr HwndTopmost = new(-1);
        private static readonly IntPtr HwndNotTopmost = new(-2);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(
            IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [StructLayout(LayoutKind.Sequential)]
        private struct Margins
        {
            public int cxLeftWidth;
            public int cxRightWidth;
            public int cyTopHeight;
            public int cyBottomHeight;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref Margins pMarInset);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private const int DwmwaUseImmersiveDarkMode = 20;
        private const int DwmwaWindowCornerPreference = 33;
        private const int DwmwcpRound = 2;

        private static Vector2i ToClientSize(Vector2 size) =>
            new Vector2i(Math.Max(240, (int)MathF.Round(size.X)), Math.Max(180, (int)MathF.Round(size.Y)));

        [StructLayout(LayoutKind.Sequential)]
        private struct WinPoint
        {
            public int X;
            public int Y;
        }

        private readonly IntPtr _hwnd;
        private readonly IWindow _panel;
        private readonly GameUI _ownerUi;
        private readonly VulkanSwapchain _swapchain;
        private readonly Draw2D _renderer;

        private readonly bool _savedShowTitleBar;
        private readonly bool _savedShowCloseButton;
        private readonly Vector2 _savedPosition;
        private readonly Vector2 _savedSize;
        private readonly bool _savedIsResizable;
        private readonly bool _savedIsDraggable;

        private bool _disposed;
        private bool _hasDragAnchor;
        private bool _pendingSmartResize;
        private bool _firstRenderDone;
        private bool _appliedStayOnTop;
        private Vector2 _lastDragScreenPos;
        private Vector2 _lastClientMouse;
        private Vector2 _pendingScroll;

        public IWindow Panel => _panel;

        public Vector2i ScreenLocation => Location;

        public FloatingWindowHost(IWindow panel, GameUI ownerUi, Vector2i screenLocation)
            : base(new NativeWindowSettings
            {
                ClientSize = ToClientSize(panel.GetExternalFloatingSize()),
                Title = string.IsNullOrEmpty(panel.Title) ? "Panel" : panel.Title,
                API = ContextAPI.NoAPI,
                Flags = ContextFlags.ForwardCompatible,
                // Borderless: we use the panel's virtual title bar for move/dock (not OS caption).
                WindowBorder = WindowBorder.Hidden,
                WindowState = WindowState.Normal,
                StartVisible = true,
                Location = screenLocation,
                NumberOfSamples = 0,
                StencilBits = 8,
                // Required so DWM honours per-pixel alpha from the Vulkan swapchain
                // (transparent rounded corners + acrylic glass behind the panel).
                TransparentFramebuffer = true,
            })
        {
            _panel = panel;
            _ownerUi = ownerUi;

            _savedShowTitleBar = panel.ShowTitleBar;
            _savedShowCloseButton = panel.ShowCloseButton;
            _savedPosition = panel.Position;
            _savedSize = panel.Size;
            _savedIsResizable = panel.IsResizable;
            _savedIsDraggable = panel.IsDraggable;

            panel.ApplyExternalFloatingSize();
            panel.Size = new Vector2(ClientSize.X, ClientSize.Y);

            panel.ShowCloseButton = _savedShowCloseButton;
            panel.ShowMaximizeButton = false;
            panel.ShowMinimizeButton = false;
            panel.ShowTitleBar = true;
            panel.IsDraggable = true;
            panel.IsResizable = true;
            panel.Position = Vector2.Zero;
            panel.IsExternalFloating = true;
            _pendingSmartResize = panel.SmartResize;

            unsafe { _hwnd = LightWindow.GetWin32Window(WindowPtr); }
            ApplyOsChrome();
            ApplyStayOnTop(_panel.StayOnTop);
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

            TryGetClientMouse(out _lastClientMouse, out _);

            if (Win32WheelInput.IsSupported)
                Win32WheelInput.RegisterHost(_hwnd);

            Resize += OnHostResize;
            Closing += OnHostClosing;
            TextInput += OnHostTextInput;
            if (!Win32WheelInput.IsSupported)
                MouseWheel += OnHostMouseWheel;
        }

        private void OnHostMouseWheel(MouseWheelEventArgs e)
        {
            _pendingScroll += e.Offset;
        }

        private void OnHostResize(ResizeEventArgs e)
        {
            if (_disposed || FramebufferSize.X <= 0 || FramebufferSize.Y <= 0) return;
            _panel.Size = new Vector2(ClientSize.X, ClientSize.Y);
            _swapchain.Recreate((uint)FramebufferSize.X, (uint)FramebufferSize.Y);
            _renderer.Resize(ClientSize.X, ClientSize.Y);
        }

        private void OnHostClosing(CancelEventArgs e)
        {
            // Prefer CloseFromUser so dock layout autosave drops this panel.
            _panel.CloseFromUser();
        }

        private void OnHostTextInput(TextInputEventArgs e)
        {
            // Keep typing while the cursor is outside this OS window if an editable
            // field on this panel still has keyboard focus.
            if (IsMouseInClientArea() || OwnsFocusedEditableControl())
                GameInput.TypedChars.Add((char)e.Unicode);
        }

        public bool IsMouseInClientArea()
        {
            if (_disposed || !_panel.IsVisible) return false;
            return TryGetClientMouse(out _, out bool inClient) && inClient;
        }

        /// <summary>
        /// True when a text/number (or similar) field hosted by this panel currently has keyboard focus.
        /// </summary>
        public bool OwnsFocusedEditableControl()
        {
            if (_disposed || !_panel.IsVisible)
                return false;
            if (!GameUI.FocusedControlIsTextInput())
                return false;
            return ReferenceEquals(GameUI.FocusedControl?.FindExternalFloatingWindow(), _panel);
        }

        /// <summary>
        /// Copy this native window's keyboard state into <see cref="GameInput"/> so focused
        /// editors keep working when the mouse is over another window.
        /// </summary>
        public void SyncKeyboardFromHost()
        {
            if (_disposed || !_panel.IsVisible)
                return;

            for (int i = 0; i < GameInput.Keys.Length; i++)
            {
                if (i < (int)Keys.LastKey)
                    GameInput.Keys[i] = KeyboardState.IsKeyDown((Keys)i);
            }
        }

        public void PollEvents()
        {
            if (!_disposed)
                ProcessWindowEvents(false);
        }

        /// <summary>True when this host has wheel input to deliver.</summary>
        public bool HasScrollInputThisFrame()
        {
            if (Win32WheelInput.IsSupported)
                return Math.Abs(Win32WheelInput.PeekScrollY(_hwnd)) > 0.001f;

            if (_pendingScroll != Vector2.Zero)
                return true;
            return MouseState.ScrollDelta != Vector2.Zero;
        }

        /// <summary>
        /// Geometric hit plus Win32 z-order: only true when this host is not covered at the cursor.
        /// </summary>
        public bool CanReceiveInputAtCursor() =>
            IsMouseInClientArea() && UiCoordinates.IsMouseOverWindowHwnd(_hwnd);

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

        public void SyncChrome()
        {
            if (_disposed) return;

            string title = string.IsNullOrEmpty(_panel.Title) ? "Panel" : _panel.Title;
            if (Title != title) Title = title;

            if (_panel.StayOnTop != _appliedStayOnTop)
                ApplyStayOnTop(_panel.StayOnTop);
        }

        private void ApplyOsChrome()
        {
            if (_hwnd == IntPtr.Zero) return;

            Margins margins = new Margins { cxLeftWidth = -1, cxRightWidth = -1, cyTopHeight = -1, cyBottomHeight = -1 };
            DwmExtendFrameIntoClientArea(_hwnd, ref margins);

            int dark = 1;
            DwmSetWindowAttribute(_hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
            // Round and clip the borderless window corners so the panel's rounded chrome
            // doesn't leave square corner artifacts.
            int corner = DwmwcpRound;
            DwmSetWindowAttribute(_hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int));
        }

        private void ApplyStayOnTop(bool stayOnTop)
        {
            if (_hwnd == IntPtr.Zero) return;
            IntPtr insertAfter = stayOnTop ? HwndTopmost : HwndNotTopmost;
            SetWindowPos(
                _hwnd, insertAfter, 0, 0, 0, 0,
                SwpNomove | SwpNosize | SwpNoactivate | SwpShowwindow);
            _appliedStayOnTop = stayOnTop;
        }

        private void ReassertZOrder()
        {
            if (_panel.StayOnTop)
                ApplyStayOnTop(true);
        }

        public void SetBounds(Vector2i screenTopLeft, Vector2i clientSize)
        {
            if (_disposed) return;
            Location = screenTopLeft;
            if (ClientSize != clientSize)
                ClientSize = clientSize;
            else
                _panel.Size = new Vector2(ClientSize.X, ClientSize.Y);
            ReassertZOrder();
        }

        public void ApplySmartContentSize()
        {
            if (_disposed || !_panel.SmartResize) return;
            Vector2? smart = _panel.GetSmartContentSize();
            if (smart == null) return;

            Vector2 desired = smart.Value;
            _panel.Size = desired;
            ClientSize = ToClientSize(desired);
            ReassertZOrder();
        }

        /// <summary>Sets the Win32 cursor for this OS-hosted panel.</summary>
        public void SyncSystemCursor()
        {
            if (_disposed || !_panel.IsVisible) return;
            if (Virtual3D.Input.GameInput.IsGameMouseLocked) return;

            if (_panel.IsResizing)
            {
                SystemCursor.ApplyResizeEdges(_panel.GetActiveResizeEdges());
                return;
            }

            TryGetClientMouse(out Vector2 clientMouse, out bool inClient);
            if (inClient)
            {
                WindowResizeEdges edges = _panel.GetResizeEdgesAt(clientMouse);
                if (edges != WindowResizeEdges.None)
                {
                    SystemCursor.ApplyResizeEdges(edges);
                    return;
                }
            }

            SystemCursor.ApplyForUi();
        }

        private static bool IsMouseDownGlobally(int vk) =>
            (GetAsyncKeyState(vk) & 0x8000) != 0;

        private bool TryGetClientMouse(out Vector2 client, out bool inClient)
        {
            GetCursorPos(out WinPoint pt);
            ScreenToClient(_hwnd, ref pt);
            client = new Vector2(pt.X, pt.Y);
            inClient = pt.X >= 0 && pt.X < ClientSize.X && pt.Y >= 0 && pt.Y < ClientSize.Y;
            return true;
        }

        public void SyncHostDragPosition(Vector2 panelDragOffset)
        {
            Vector2 screen = UiCoordinates.GetCursorScreenPosition();
            Location = new Vector2i(
                (int)MathF.Round(screen.X - panelDragOffset.X),
                (int)MathF.Round(screen.Y - panelDragOffset.Y));
            _lastDragScreenPos = screen;
            _hasDragAnchor = true;
            ReassertZOrder();
        }

        public void ResetPanelDrag()
        {
            _hasDragAnchor = false;
        }

        public void ApplyHostDragPosition(Vector2 panelDragOffset)
        {
            SyncHostDragPosition(panelDragOffset);
        }

        public void UpdateDockPreview(GameUI ui)
        {
            if (GameManager.StateHost is not LightWindow mainWindow) return;

            GetCursorPos(out WinPoint pt);
            ScreenToClient(mainWindow.NativeHandle, ref pt);
            var mainClient = new Vector2(pt.X, pt.Y);
            ui.LocalMousePosition = mainClient;
            GameInput.MouseX = mainClient.X;
            GameInput.MouseY = mainClient.Y;

            if (GameUI.DragData == null)
                GameUI.StartDrag(_panel, _panel, null);

            ui.Dock?.ProcessInput(false);
        }

        /// <summary>
        /// While dragging by the virtual title bar, move the OS window and keep dock preview in sync.
        /// Runs even when the cursor leaves this window (e.g. over the main editor).
        /// </summary>
        public void ProcessExternalDrag(GameUI ui)
        {
            FloatingWindowManager.SetInputHostPanel(_panel);
            ApplyHostDragPosition(_panel.DragOffset);
            UpdateDockPreview(ui);

            TryGetClientMouse(out Vector2 clientMouse, out bool inClient);
            UIControl.MouseWheelConsumed = false;
            ApplyInputToGameInput(clientMouse);
            _ownerUi.LocalMousePosition = inClient
                ? clientMouse
                : new Vector2(GameInput.MouseX, GameInput.MouseY);

            _panel.ProcessInput(false);
        }

        public void ApplyInputAndProcess()
        {
            if (_disposed || !_panel.IsVisible) return;
            // Invisible game cursor must not hover tooltips on OS-hosted editor panels.
            if (Virtual3D.Input.GameInput.IsGameMouseLocked) return;

            FloatingWindowManager.SetInputHostPanel(_panel);

            TryGetClientMouse(out Vector2 clientMouse, out bool inClient);
            bool locked = GameUI.MouseLockedControl == _panel
                && (_panel.IsResizing || _panel.IsExternalPanelDragging);
            bool keepInput = inClient || locked || HasScrollInputThisFrame();
            if (!keepInput)
                return;

            UIControl.MouseWheelConsumed = false;
            ApplyInputToGameInput(clientMouse);
            _ownerUi.LocalMousePosition = clientMouse;

            if (GameInput.IsButtonPressed((int)MouseButton.Left))
            {
                SetForegroundWindow(_hwnd);
                Focus();
            }

            _panel.ProcessInput(false);
            ProcessPanelOverlaysInput();
            bool menuConsumed = false;
            GameUI.ProcessActiveContextMenu(ref menuConsumed);
            SyncSystemCursor();
        }

        public void UpdatePanelLogic(FrameEventArgs args)
        {
            if (_disposed || !_panel.IsVisible) return;

            SyncChrome();
            _panel.OnUpdate(args);

            if (_pendingSmartResize)
            {
                ApplySmartContentSize();
                _pendingSmartResize = false;
            }
        }

        private void ApplyInputToGameInput(Vector2 clientMouse)
        {
            GameInput.MouseX = clientMouse.X;
            GameInput.MouseY = clientMouse.Y;
            GameInput.MouseDeltaX = clientMouse.X - _lastClientMouse.X;
            GameInput.MouseDeltaY = clientMouse.Y - _lastClientMouse.Y;
            GameInput.ConsumeMouseDeltaSuppression();
            GameInput.SuppressLookDeltaInGuiMode();
            _lastClientMouse = clientMouse;

            Vector2 scroll = Vector2.Zero;
            if (Win32WheelInput.IsSupported)
            {
                float wheelY = Win32WheelInput.ConsumeScrollY(_hwnd);
                if (Math.Abs(wheelY) > 0.001f)
                    scroll = new Vector2(0f, wheelY);
            }
            else
            {
                scroll = _pendingScroll;
                _pendingScroll = Vector2.Zero;
                if (scroll == Vector2.Zero)
                    scroll = MouseState.ScrollDelta;
            }

            GameInput.MouseScrollDelta = scroll;

            GameInput.MouseButtons[(int)MouseButton.Left] = IsMouseDownGlobally(VkLButton);
            GameInput.MouseButtons[(int)MouseButton.Right] = IsMouseDownGlobally(VkRButton);
            GameInput.MouseButtons[(int)MouseButton.Middle] = IsMouseDownGlobally(VkMButton);
            GameInput.MouseButtons[(int)MouseButton.Button4] = IsMouseDownGlobally(VkXButton1);
            GameInput.MouseButtons[(int)MouseButton.Button5] = IsMouseDownGlobally(VkXButton2);

            for (int i = 0; i < GameInput.Keys.Length; i++)
            {
                if (i < (int)Keys.LastKey)
                    GameInput.Keys[i] = KeyboardState.IsKeyDown((Keys)i);
            }
        }

        private void ProcessPanelOverlaysInput()
        {
            var snapshot = _ownerUi.Overlays.ToList();
            for (int i = snapshot.Count - 1; i >= 0; i--)
            {
                var overlay = snapshot[i];
                if (!_ownerUi.Overlays.Contains(overlay)) continue;
                if (OwnsOverlay(overlay))
                    overlay.ProcessInput(false);
            }
        }

        public void Render()
        {
            if (_disposed || !_panel.IsVisible) return;
            if (FramebufferSize.X <= 0 || FramebufferSize.Y <= 0) return;

            // On the very first render, any in-flight GPU work (including compute queue
            // work from post-processing) may still be executing.  Drain ALL queues via
            // SafeDeviceWaitIdle so both the graphics and compute queues are idle before
            // we start transitioning the new swapchain image.  This prevents ErrorDeviceLost
            // on the first TransitionSwapchainImage → ExecuteOneTimeCommand submission.
            if (!_firstRenderDone)
            {
                VulkanEngine.Context?.SafeDeviceWaitIdle();
                _firstRenderDone = true;
            }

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
            _panel.Render(_renderer, GameUI.CurrentFont);
            RenderPanelOverlays();
            if (TryGetClientMouse(out Vector2 clientMouse, out _))
                _ownerUi.RenderExternalPanelTooltip(_renderer, _panel, clientMouse);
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
                    try { _swapchain.Recreate((uint)FramebufferSize.X, (uint)FramebufferSize.Y); }
                    catch (Exception ex) { Console.WriteLine($"[FloatingWindowHost] Swapchain recreate: {ex.Message}"); }
                }
                return;
            }

            var presentResult = _swapchain.Present(imageIndex);
            if (presentResult == Silk.NET.Vulkan.Result.ErrorDeviceLost)
                throw new InvalidOperationException($"QueueSubmit2 failed: {presentResult}");
            if (presentResult == Silk.NET.Vulkan.Result.ErrorSurfaceLostKhr)
            {
                _swapchain.Recreate((uint)FramebufferSize.X, (uint)FramebufferSize.Y);
                return;
            }
        }

        private void RenderPanelOverlays()
        {
            foreach (var overlay in _ownerUi.Overlays)
            {
                if (!OwnsOverlay(overlay)) continue;

                if (overlay.Parent is UIControl parentUI)
                {
                    _renderer.PushTransform(parentUI.GetWorldMatrix());
                    overlay.Render(_renderer, GameUI.CurrentFont);
                    _renderer.PopTransform();
                }
                else
                {
                    overlay.Render(_renderer, GameUI.CurrentFont);
                }
            }
        }

        private bool OwnsOverlay(UIControl control) =>
            control.ExternalOverlayHost == _panel || IsOwnedByPanel(control);

        private bool IsOwnedByPanel(UIControl control)
        {
            UIControl? curr = control;
            while (curr != null)
            {
                if (curr == _panel) return true;
                curr = curr.Parent;
            }
            if (control.Parent == _panel) return true;
            return false;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (Win32WheelInput.IsSupported)
                Win32WheelInput.UnregisterHost(_hwnd);

            // Hide immediately so the stale frame is not left on screen.
            HideNativeWindow();

            _panel.IsExternalFloating = false;

            bool keepDockedLayout = _panel.IsTabbed || _panel.IsDocked
                || _panel.Parent is EditorTabGroup or WindowDockManager or ISplitter;

            if (!keepDockedLayout)
            {
                _panel.ShowTitleBar = _savedShowTitleBar;
                _panel.ShowCloseButton = _savedShowCloseButton;
                _panel.ShowMaximizeButton = true;
                _panel.ShowMinimizeButton = true;
                _panel.IsResizable = _savedIsResizable;
                _panel.IsDraggable = _savedIsDraggable;
                _panel.Position = _savedPosition;
                _panel.Size = _savedSize;
            }

            try
            {
                VulkanEngine.Context?.SafeDeviceWaitIdle();
                _renderer.Dispose();
                _swapchain.Dispose();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[FloatingWindow] Error releasing GPU resources: {ex.Message}");
            }

            try
            {
                DestroyNativeWindow();
                if (Exists)
                    Close();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[FloatingWindow] Error closing native window: {ex.Message}");
            }
        }
    }
}
