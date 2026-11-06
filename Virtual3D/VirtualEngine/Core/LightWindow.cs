using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using Virtual3D.Input;
using Virtual3D.States;
using System.Collections.Generic;
using OpenTK.Mathematics;
using System;
using System.IO;
using System.Runtime.InteropServices;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Video;
using Virtual3D.UI;

namespace Virtual3D.Core
{
    public class LightWindow : GameWindow, IStateHost
    {
        private Stack<State> _stateStack = new Stack<State>();
        private readonly Queue<Action> _deferredStateActions = new Queue<Action>();
        private bool _processingStateUpdate;
        public Virtual3D.Audio.GameMusic ThemeMusic { get; } = new Virtual3D.Audio.GameMusic();
        private Draw.Draw2D? _cursorRenderer;
        public new Draw.Tex2D? Cursor { get; set; }
        
        public string BaseTitle { get; set; } = ProductInfo.Title;
        public bool DisableSplash { get; set; } = false;

        /// <inheritdoc cref="IStateHost.UseCustomShellChrome"/>
        public bool UseCustomShellChrome { get; set; }

        /// <summary>When false, suppresses the editor FPS counter overlay (e.g. for the installer).</summary>
        public bool ShowFpsOverlay { get; set; } = true;

        private double _fpsTimer = 0;
        private int _fpsCount = 0;
        private int _currentFps = 0;
        private float _fpsEma = -1f;
        public int FPS => _currentFps;
        private bool _titleDirtyCached;
        private string? _cachedWindowTitle;
        private int _cachedOverlayFps = int.MinValue;
        private int _cachedOverlayViewFps = int.MinValue;
        private string? _cachedFpsOverlayText;
        public double SplashElapsed => _splashElapsed;
        public bool IsSplashActive => _isSplashActive;

        /// <summary>
        /// Editor 3D must submit after swapchain present. If SceneView records onto the
        /// graphics queue during UI (Content Browser / Scene Graph), Acquire's in-flight
        /// fence waits that 3D work and the whole editor locks to ~display refresh.
        /// </summary>
        public static Action? AfterSwapchainPresent;

        /// <summary>Standalone GamePlayer: resize to game resolution immediately before the project splash ends.</summary>
        public Action? OnBeforeEndProjectSplash { get; set; }

        /// <summary>Standalone GamePlayer: optional company video before the initial State (drawn on the swapchain).</summary>
        public ProjectIntroVideoPlayer? ActiveIntroVideo { get; set; }

        /// <summary>Invoked when <see cref="ActiveIntroVideo"/> finishes or is skipped.</summary>
        public Action? OnStandaloneIntroFinished { get; set; }

        /// <summary>Invoked after the project splash closes (standalone only).</summary>
        public Action? OnProjectSplashEnded { get; set; }

        private Draw.Tex2D? _splashImage;
        private bool _isSplashActive = false;
        private bool _isSplashInitComplete = false;
        private bool _hasShownSplash = false;
        private double _splashElapsed = 0;
        private bool _splashTickedThisFrame;
        /// <summary>True after <see cref="TickSplash"/> advanced time this frame (avoids double-count).</summary>
        protected bool SplashTickedThisFrame => _splashTickedThisFrame;
        private WindowState _preSplashState = WindowState.Maximized;
        private bool _splashRestoresEditorChrome;

        [StructLayout(LayoutKind.Sequential)]
        public struct MARGINS
        {
            public int cxLeftWidth;
            public int cxRightWidth;
            public int cyTopHeight;
            public int cyBottomHeight;
        }

        [DllImport("dwmapi.dll")]
        public static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS pMarInset);

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
        private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

        private const int GWL_STYLE = -16;
        private const int GWL_EXSTYLE = -20;
        private const int WS_CAPTION = 0x00C00000;
        private const int WS_SYSMENU = 0x00080000;
        private const int WS_THICKFRAME = 0x00040000;
        private const int WS_MINIMIZEBOX = 0x00020000;
        private const int WS_MAXIMIZEBOX = 0x00010000;
        private const int WS_EX_LAYERED = 0x80000;
        private const int WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
        private const uint LWA_ALPHA = 0x00000002;
        private const uint SWP_FRAMECHANGED = 0x0020;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOZORDER = 0x0004;

        [DllImport("user32.dll")]
        public static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateCompatibleDC(IntPtr hDC);

        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateCompatibleBitmap(IntPtr hDC, int nWidth, int nHeight);

        [DllImport("gdi32.dll")]
        public static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);

        [DllImport("gdi32.dll")]
        public static extern bool BitBlt(IntPtr hDestDC, int x, int y, int nWidth, int nHeight, IntPtr hSrcDC, int xSrc, int ySrc, uint dwRop);

        [DllImport("gdi32.dll")]
        public static extern bool DeleteDC(IntPtr hDC);

        [DllImport("gdi32.dll")]
        public static extern bool DeleteObject(IntPtr hObject);

        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAPINFOHEADER
        {
            public uint biSize;
            public int biWidth;
            public int biHeight;
            public ushort biPlanes;
            public ushort biBitCount;
            public uint biCompression;
            public uint biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public uint biClrUsed;
            public uint biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAPINFO
        {
            public BITMAPINFOHEADER bmiHeader;
            public uint bmiColors;
        }

        [DllImport("gdi32.dll")]
        public static extern int GetDIBits(IntPtr hdc, IntPtr hbmp, uint uStartScan, uint cScanLines, [Out] byte[] lpvBits, ref BITMAPINFO lpbi, uint uUsage);

        private const uint SRCCOPY = 0x00CC0020;
        private const uint DIB_RGB_COLORS = 0;

        [DllImport("glfw3", EntryPoint = "glfwGetWin32Window", CallingConvention = CallingConvention.Cdecl)]
        public static unsafe extern IntPtr GetWin32Window(Window* window);

        /// <summary>Win32 HWND when on Windows; otherwise Zero (use OpenTK/GLFW mouse + Location).</summary>
        public unsafe IntPtr NativeHandle =>
            OperatingSystem.IsWindows() ? GetWin32Window(WindowPtr) : IntPtr.Zero;

        public new Vector2i Location
        {
            get => base.Location;
            set => base.Location = value;
        }

        public new WindowBorder WindowBorder
        {
            get => base.WindowBorder;
            set => base.WindowBorder = value;
        }

        public new WindowState WindowState
        {
            get => base.WindowState;
            set => base.WindowState = value;
        }

        public new Vector2i FramebufferSize => base.FramebufferSize;

        public LightWindow(GameWindowSettings gameWindowSettings, NativeWindowSettings nativeWindowSettings)
            : base(gameWindowSettings, nativeWindowSettings)
        {
            RuntimeGc.EnableSustainedLowLatency();
            Virtual3D.Core.GameManager.StateHost = this;
            GameInput.GetClipboardFunc = () => ClipboardString;
            GameInput.SetClipboardAction = (val) => ClipboardString = val;

            // Uncapped. Simulation uses delta time; do not sleep to 60 Hz.
            UpdateFrequency = 0;
            ExpectedSchedulerPeriod = 1;
        }

        protected override unsafe void OnLoad()
        {
            base.OnLoad();
            
            // Force disable VSync
            //OpenTK.Windowing.GraphicsLibraryFramework.GLFW.SwapInterval(0);
            
            // global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[System] Renderer: {OpenTK.Graphics.OpenGL4.GL.GetString(OpenTK.Graphics.OpenGL4.StringName.Renderer)}");
            global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[System] Window Loaded. Initializing Vulkan...");

            if (System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows))
            {
                IntPtr hWnd = GetWin32Window(WindowPtr);
                if (hWnd != IntPtr.Zero && WindowState != WindowState.Fullscreen)
                {
                    int cornerPreference = 2; // DWMWCP_ROUND
                    DwmSetWindowAttribute(hWnd, 33, ref cornerPreference, sizeof(int));
                    // Residual DWM frame follows Modern Light/Dark (custom caption is client-drawn).
                    int darkActive = (UI.GameUI.CurrentTheme?.IsLight == true) ? 0 : 1;
                    DwmSetWindowAttribute(hWnd, 20, ref darkActive, sizeof(int));
                    // Do not DwmExtendFrameIntoClientArea(-1): that redirects the client
                    // through DWM composition and locks present to refresh.
                    //
                    // NOTE: WS_EX_NOREDIRECTIONBITMAP was tried (via a CBT hook patching
                    // CreateWindowEx's CREATESTRUCT, plus a post-create SetWindowLongPtr
                    // re-apply) to get the swapchain HWND off the DWM redirection surface.
                    // Neither stuck — GLFW/OpenTK overwrites EXSTYLE right after creation, and
                    // Windows silently ignores attempts to add this flag post-create. Removed;
                    // we just use the natural OpenTK/GLFW window for the Vulkan surface and
                    // accept normal DWM composition.
                }
            }

            // Vulkan-only (editor, Test Project, GamePlayer). DX12 path kept for a later return.
            _ = Virtual3D.Graphics.Graphics.DetectPreferredBackend();
            Vulkan.VulkanEngine.Initialize(WindowPtr, (uint)FramebufferSize.X, (uint)FramebufferSize.Y);
            Virtual3D.Graphics.Graphics.Attach(Virtual3D.Graphics.GraphicsBackend.Vulkan);
            global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[LightWindow] Graphics backend: Vulkan");
            Virtual3D.Graphics.GraphicsBackendPreferences.Save(Virtual3D.Graphics.GraphicsBackend.Vulkan);
        }

        public void StartSplash()
        {
            if (DisableSplash) return;
            if (_isSplashActive || _hasShownSplash) return;
            global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[Splash] Starting Splash Screen...");
            Virtual3D.Core.ResourceLoadTrace.SetSection("Splash");
            _preSplashState = WindowState;
            _splashRestoresEditorChrome = true;
            _splashElapsed = 0;
            _isSplashInitComplete = false;
            _isSplashActive = true;

            int splashWidth = 960;
            int splashHeight = 540;

            WindowState = WindowState.Normal;
            WindowBorder = WindowBorder.Hidden;
            ClientSize = new Vector2i(splashWidth, splashHeight);

            // Wayland: GetMonitorFromWindow / Location query window position → GLFW error.
            if (!GlfwPlatformBootstrap.IsWayland)
            {
                try
                {
                    var monitor = Monitors.GetMonitorFromWindow(this);
                    int screenWidth = monitor.ClientArea.Max.X - monitor.ClientArea.Min.X;
                    int screenHeight = monitor.ClientArea.Max.Y - monitor.ClientArea.Min.Y;
                    Location = new Vector2i(
                        monitor.ClientArea.Min.X + (screenWidth - splashWidth) / 2,
                        monitor.ClientArea.Min.Y + (screenHeight - splashHeight) / 2
                    );
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Splash] Warning: Could not center window: {ex.Message}");
                }
            }

            string? imagePath = ProjectBuildBranding.ResolveSplashAbsolutePath();
            if (string.IsNullOrEmpty(imagePath))
                imagePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "editor/splash.png");

            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[Splash] Loading image: {imagePath}");

            try
            {
                if (File.Exists(imagePath))
                {
                    _splashImage = new Draw.Tex2D(imagePath);
                }
                else
                {
                    Console.WriteLine($"[Splash] Image not found at '{imagePath}' — window will clear-color until boot ends.");
                    // Last-resort: editor icon so Wayland/Linux builds without copied splash aren't blank.
                    string iconFallback = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "editor/v3dicon.png");
                    if (File.Exists(iconFallback))
                    {
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[Splash] Using fallback: {iconFallback}");
                        _splashImage = new Draw.Tex2D(iconFallback);
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Splash] Exception loading splash: {ex.Message}");
            }
        }

        /// <summary>Standalone GamePlayer: brief splash from project branding before the first state.</summary>
        public void StartProjectSplash(string? imagePath)
        {
            if (DisableSplash || string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
                return;
            if (_isSplashActive || _hasShownSplash)
                return;

            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[Splash] Project splash: {imagePath}");
            try
            {
                BeginProjectSplash(new Draw.Tex2D(imagePath));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Splash] Project splash load failed: {ex.Message}");
            }
        }

        /// <summary>Standalone GamePlayer: splash from encoded image bytes (disk or VFS).</summary>
        public void StartProjectSplash(byte[]? imageBytes)
        {
            if (DisableSplash || imageBytes == null || imageBytes.Length < 16)
                return;
            if (_isSplashActive || _hasShownSplash)
                return;

            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[Splash] Project splash from bytes ({imageBytes.Length})");
            try
            {
                BeginProjectSplash(new Draw.Tex2D(imageBytes));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Splash] Project splash bytes load failed: {ex.Message}");
            }
        }

        private void BeginProjectSplash(Draw.Tex2D image)
        {
            _splashRestoresEditorChrome = false;
            _splashElapsed = 0;
            _isSplashInitComplete = false;
            _isSplashActive = true;
            _splashImage = image;
        }

        /// <summary>Call when standalone boot (engine + initial state) finished loading; allows splash to dismiss.</summary>
        public void SignalProjectSplashBootComplete()
        {
            if (!_isSplashActive || _splashRestoresEditorChrome)
                return;
            _isSplashInitComplete = true;
        }

        public void EndSplash()
        {
            global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[Splash] EndSplash requested.");
            _isSplashInitComplete = true;
        }

        /// <summary>
        /// Advance splash clock and end when ready. Prefer OnUpdateFrame; OnRenderFrame
        /// calls with advanceTime only when Update did not tick this frame (Wayland).
        /// </summary>
        protected void TickSplash(double dt, bool advanceTime = true)
        {
            if (!_isSplashActive)
                return;

            if (advanceTime)
            {
                _splashElapsed += dt;
                _splashTickedThisFrame = true;
            }

            bool skipRequested = KeyboardState.IsAnyKeyDown || MouseState.IsAnyButtonDown;
            bool standalone = ProjectInfo.IsStandaloneGamePlayer && !_splashRestoresEditorChrome;
            // Editor boot splash: leave quickly once init signals. Project splash keeps the longer brand hold.
            double minHold = _splashRestoresEditorChrome ? 0.5 : 10.0;
            bool canEnd = _isSplashInitComplete
                && (_splashElapsed >= minHold || skipRequested || (standalone && _splashElapsed >= 0.35));
            if (canEnd)
                EndSplashInternal();
        }

        private void EndSplashInternal()
        {
            global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[Splash] Ending Splash Screen and maximizing window...");
            _isSplashActive = false;
            _hasShownSplash = true;

            try
            {
                Vulkan.VulkanEngine.Context?.SafeDeviceWaitIdle();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Splash] Warning during SafeDeviceWaitIdle: {ex.Message}");
            }

            if (Virtual3D.Graphics.Graphics.IsInitialized
                && Virtual3D.Graphics.Graphics.Backend == Virtual3D.Graphics.GraphicsBackend.DX12)
            {
                try { Virtual3D.Graphics.Graphics.API.WaitIdle(); }
                catch (Exception ex) { global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[Splash] DX12 WaitIdle: {ex.Message}"); }
            }

            if (!_splashRestoresEditorChrome)
            {
                try { OnBeforeEndProjectSplash?.Invoke(); }
                catch (Exception ex) { global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[Splash] OnBeforeEndProjectSplash: {ex.Message}"); }

                try { OnProjectSplashEnded?.Invoke(); }
                catch (Exception ex) { global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[Splash] OnProjectSplashEnded: {ex.Message}"); }
            }

            _splashImage?.Dispose();
            _splashImage = null;

            // Warm VRAM overlay off-thread before the first post-splash FPS draw.
            try { Virtual3D.Graphics.GpuVramMonitor.TryFormatOverlayLine(); } catch { }

            if (_splashRestoresEditorChrome)
            {
                WindowState = WindowState.Maximized;
                // Custom shell draws its own caption + edge resize; keep OS chrome off.
                WindowBorder = UseCustomShellChrome ? WindowBorder.Hidden : WindowBorder.Resizable;
                ApplyDwmapiChromeAttrs();
            }
        }

        /// <summary>Refresh DWM corner + light/dark caption attrs after chrome mode changes.</summary>
        public unsafe void ApplyDwmapiChromeAttrs()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
            if (WindowState == WindowState.Fullscreen) return;
            IntPtr hWnd = GetWin32Window(WindowPtr);
            if (hWnd == IntPtr.Zero) return;
            int cornerPreference = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(hWnd, 33, ref cornerPreference, sizeof(int));
            int darkActive = (UI.GameUI.CurrentTheme?.IsLight == true) ? 0 : 1;
            DwmSetWindowAttribute(hWnd, 20, ref darkActive, sizeof(int));
        }

        // --- Custom shell: client-edge resize (OS thickframe is gone when border is Hidden) ---
        private enum ShellResizeEdge : byte
        {
            None = 0, Left, Right, Top, Bottom, TopLeft, TopRight, BottomLeft, BottomRight
        }

        private ShellResizeEdge _shellResizeEdge;
        private bool _shellResizing;
        private Vector2i _shellResizeStartLoc;
        private Vector2i _shellResizeStartSize;
        private Vector2 _shellResizeStartScreenMouse;
        private const float ShellEdgeHit = 6f;
        private const int ShellMinW = 640;
        private const int ShellMinH = 400;

        /// <summary>Call each frame while custom shell chrome is active.</summary>
        public void UpdateCustomShellChromeFrame()
        {
            if (!UseCustomShellChrome || _isSplashActive) return;
            if (WindowState is WindowState.Fullscreen or WindowState.Maximized)
            {
                _shellResizing = false;
                _shellResizeEdge = ShellResizeEdge.None;
                return;
            }

            Vector2 mouse = new Vector2(MouseState.X, MouseState.Y);
            float w = ClientSize.X;
            float h = ClientSize.Y;
            bool l = mouse.X <= ShellEdgeHit;
            bool r = mouse.X >= w - ShellEdgeHit;
            bool t = mouse.Y <= ShellEdgeHit;
            bool b = mouse.Y >= h - ShellEdgeHit;

            ShellResizeEdge hover = ShellResizeEdge.None;
            if (t && l) hover = ShellResizeEdge.TopLeft;
            else if (t && r) hover = ShellResizeEdge.TopRight;
            else if (b && l) hover = ShellResizeEdge.BottomLeft;
            else if (b && r) hover = ShellResizeEdge.BottomRight;
            else if (l) hover = ShellResizeEdge.Left;
            else if (r) hover = ShellResizeEdge.Right;
            else if (t) hover = ShellResizeEdge.Top;
            else if (b) hover = ShellResizeEdge.Bottom;

            bool lmb = MouseState.IsButtonDown(MouseButton.Left);
            bool lmbPressed = MouseState.IsButtonPressed(MouseButton.Left);

            if (!_shellResizing && lmbPressed && hover != ShellResizeEdge.None)
            {
                _shellResizing = true;
                _shellResizeEdge = hover;
                _shellResizeStartLoc = Location;
                _shellResizeStartSize = ClientSize;
                _shellResizeStartScreenMouse = GameInput.ScreenMousePosition;
            }

            if (_shellResizing)
            {
                if (!lmb)
                {
                    _shellResizing = false;
                    _shellResizeEdge = ShellResizeEdge.None;
                }
                else
                {
                    Vector2 screen = GameInput.ScreenMousePosition;
                    Vector2 delta = screen - _shellResizeStartScreenMouse;
                    int nx = _shellResizeStartLoc.X;
                    int ny = _shellResizeStartLoc.Y;
                    int nw = _shellResizeStartSize.X;
                    int nh = _shellResizeStartSize.Y;
                    int dx = (int)MathF.Round(delta.X);
                    int dy = (int)MathF.Round(delta.Y);

                    switch (_shellResizeEdge)
                    {
                        case ShellResizeEdge.Left:
                            nx += dx; nw -= dx; break;
                        case ShellResizeEdge.Right:
                            nw += dx; break;
                        case ShellResizeEdge.Top:
                            ny += dy; nh -= dy; break;
                        case ShellResizeEdge.Bottom:
                            nh += dy; break;
                        case ShellResizeEdge.TopLeft:
                            nx += dx; nw -= dx; ny += dy; nh -= dy; break;
                        case ShellResizeEdge.TopRight:
                            nw += dx; ny += dy; nh -= dy; break;
                        case ShellResizeEdge.BottomLeft:
                            nx += dx; nw -= dx; nh += dy; break;
                        case ShellResizeEdge.BottomRight:
                            nw += dx; nh += dy; break;
                    }

                    if (nw < ShellMinW)
                    {
                        if (_shellResizeEdge is ShellResizeEdge.Left or ShellResizeEdge.TopLeft or ShellResizeEdge.BottomLeft)
                            nx -= ShellMinW - nw;
                        nw = ShellMinW;
                    }
                    if (nh < ShellMinH)
                    {
                        if (_shellResizeEdge is ShellResizeEdge.Top or ShellResizeEdge.TopLeft or ShellResizeEdge.TopRight)
                            ny -= ShellMinH - nh;
                        nh = ShellMinH;
                    }

                    Location = new Vector2i(nx, ny);
                    ClientSize = new Vector2i(nw, nh);
                }
            }
            else
            {
                _shellResizeEdge = hover;
            }
        }

        public bool IsShellEdgeResizeHot =>
            UseCustomShellChrome && (_shellResizing || _shellResizeEdge != ShellResizeEdge.None);

        public void PushState(State state)
        {
            if (_processingStateUpdate)
            {
                _deferredStateActions.Enqueue(() => PushStateImmediate(state));
                return;
            }

            PushStateImmediate(state);
        }

        private void PushStateImmediate(State state)
        {
            // Fully initialize the logic library system before entering a new state context
            Virtual3D.Graphs.LogicLibraryManager.Initialize();

            Virtual3D.Core.GameManager.StateHost = this;
            state.Window = this;
            // Attribute loads during InitState to this section (must be set before InitState).
            Virtual3D.Core.ResourceLoadTrace.SetSection(Virtual3D.Core.ResourceLoadTrace.SectionForState(state));
            _stateStack.Push(state);
            // Sync CurrentUI before Init so ScriptManager / dialogs attach to this state, not the previous one.
            SyncActiveStateContext();
            state.InitState();
        }

        public void PopState()
        {
            if (_processingStateUpdate)
            {
                _deferredStateActions.Enqueue(PopStateImmediate);
                return;
            }

            PopStateImmediate();
        }

        private void PopStateImmediate()
        {
            if (_stateStack.Count == 0)
                return;

            var state = _stateStack.Pop();
            state.DestroyState();
            SyncActiveStateContext();
        }

        private void SyncActiveStateContext()
        {
            if (_stateStack.Count > 0)
            {
                Virtual3D.Core.GameManager.StateHost = this;
                var top = _stateStack.Peek();
                GameManager.CurrentUI = top.UI;
                Virtual3D.Core.ResourceLoadTrace.SetSection(Virtual3D.Core.ResourceLoadTrace.SectionForState(top));
            }
            else
            {
                GameManager.CurrentUI = null;
                Virtual3D.Core.ResourceLoadTrace.SetSection("None");
            }
        }

        private void FlushDeferredStateActions()
        {
            while (_deferredStateActions.Count > 0)
                _deferredStateActions.Dequeue().Invoke();
        }

        public State? GetCurrentState()
        {
            return _stateStack.Count > 0 ? _stateStack.Peek() : null;
        }

        protected override void OnResize(ResizeEventArgs e)
        {
            base.OnResize(e);
            // Use FramebufferSize (physical pixels) not e.Width/e.Height (logical/client pixels)
            // to avoid blurry rendering on high-DPI displays
            if (Vulkan.VulkanEngine.Swapchain != null && FramebufferSize.X > 0 && FramebufferSize.Y > 0)
            {
                Vulkan.VulkanEngine.Swapchain.Recreate((uint)FramebufferSize.X, (uint)FramebufferSize.Y);
            }
            else if (Virtual3D.Graphics.Graphics.IsInitialized
                     && Virtual3D.Graphics.Graphics.Backend == Virtual3D.Graphics.GraphicsBackend.DX12
                     && FramebufferSize.X > 0 && FramebufferSize.Y > 0)
            {
                Virtual3D.Graphics.Graphics.Resize((uint)FramebufferSize.X, (uint)FramebufferSize.Y);
            }
            GetCurrentState()?.ResizeState(e);
        }

        private Vector2 _lastScreenMouse = Vector2.Zero;
        private bool _firstMouseUpdate = true;

        private static long _frameTimingStart;

        protected override void OnUpdateFrame(FrameEventArgs args)
        {
            _frameTimingStart = System.Diagnostics.Stopwatch.GetTimestamp();
            long t = FrameTimingLog.Start();
            try { OnUpdateFrameCore(args); }
            finally { FrameTimingLog.Add("update", t); }
        }

        private void OnUpdateFrameCore(FrameEventArgs args)
        {
            // Update window title with modified indicator if dirty (avoid per-frame string alloc).
            bool dirty = HistoryManager.IsModified;
            if (dirty != _titleDirtyCached || _cachedWindowTitle == null)
            {
                _titleDirtyCached = dirty;
                string baseTitle = BaseTitle;
                _cachedWindowTitle = dirty ? string.Concat(baseTitle, " *") : baseTitle;
            }
            if (Title != _cachedWindowTitle)
                Title = _cachedWindowTitle;

            base.OnUpdateFrame(args);
            ThemeMusic.Update((float)args.Time);
            UpdateCustomShellChromeFrame();

            if (_isSplashActive)
            {
                TickSplash(args.Time);
                // FPS Calculation (EMA — matches main update path)
                _fpsTimer += args.Time;
                _fpsCount++;
                if (_fpsTimer >= 0.5)
                {
                    float instant = (float)(_fpsCount / _fpsTimer);
                    _fpsEma = _fpsEma < 0f ? instant : _fpsEma * 0.7f + instant * 0.3f;
                    _currentFps = (int)Math.Round(_fpsEma);
                    GameManager.FPS = _currentFps;
                    _fpsCount = 0;
                    _fpsTimer = 0.0;
                }
                EditorPerfSample.OnFrame(args.Time, _currentFps);
                EditorProfilerCapture.OnFrame(args.Time, _currentFps);
                return;
            }

            if (ProjectInfo.IsStandaloneGamePlayer && ActiveIntroVideo is { IsActive: true } intro)
            {
                intro.UpdateFromHost(this);
                if (!intro.IsActive)
                {
                    ActiveIntroVideo = null;
                    try { OnStandaloneIntroFinished?.Invoke(); }
                    catch (Exception ex) { Console.WriteLine($"[IntroVideo] OnStandaloneIntroFinished: {ex.Message}"); }
                }
            }

            // Cursor visibility is managed by Win32 (SystemCursor.ApplyForUi).
            NotificationManager.EarlyFrame(args);
            FloatingWindowManager.EarlyFrame(args);

            if (!FloatingWindowManager.SuppressMainUiInput)
            {
                // Play FPS look needs Grabbed before we read MouseState.Delta. SceneView also
                // syncs later; doing it here avoids a frame where Mode=Game but cursor is free
                // and Delta stays 0 while ScreenMouseDelta is ignored.
                if (GameInput.IsGameMouseLocked)
                    GameInput.SyncHostCursor(this);

                // OS cursor position every update — OpenTK MouseState.Delta is often 0 at
                // uncapped editor rates, so RMB look would skip 50–100px of motion.
                Vector2 currentScreenMouse = UiCoordinates.GetCursorScreenPosition();
                if (_firstMouseUpdate || GameInput.ResetScreenMouseBaseline)
                {
                    _lastScreenMouse = currentScreenMouse;
                    _firstMouseUpdate = false;
                    GameInput.ResetScreenMouseBaseline = false;
                    GameInput.ScreenMouseDeltaX = 0f;
                    GameInput.ScreenMouseDeltaY = 0f;
                }
                else
                {
                    GameInput.ScreenMouseDeltaX = currentScreenMouse.X - _lastScreenMouse.X;
                    GameInput.ScreenMouseDeltaY = currentScreenMouse.Y - _lastScreenMouse.Y;
                    _lastScreenMouse = currentScreenMouse;
                }
                GameInput.ScreenMouseX = currentScreenMouse.X;
                GameInput.ScreenMouseY = currentScreenMouse.Y;

                GameInput.MouseX = MouseState.X;
                GameInput.MouseY = MouseState.Y;
                // Grabbed cursor reports raw relative motion (screen pos is pinned).
                // Only trust MouseState.Delta when the host is actually Grabbed — Mode=Game
                // alone with a free/hidden cursor yields Delta≈0 and kills FPS look.
                bool hostGrabbed = CursorState == CursorState.Grabbed;
                bool playLocked = GameInput.IsGameMouseLocked;
                bool editorGrabbed = GameInput.EditorLookCursorGrabbed;
                bool useGrabbedDelta = hostGrabbed && (playLocked || editorGrabbed);
                if (useGrabbedDelta)
                {
                    GameInput.MouseDeltaX = MouseState.Delta.X;
                    GameInput.MouseDeltaY = MouseState.Delta.Y;
                    // Screen fallback is for editor pin-look when OpenTK Delta is quiet.
                    // Never use it for play lock / Wayland: grab recenters the pointer and that
                    // jump would yaw the FPS camera off into empty space.
                    bool allowScreenFallback = editorGrabbed
                        && !playLocked
                        && !GlfwPlatformBootstrap.IsWayland;
                    if (allowScreenFallback
                        && MathF.Abs(GameInput.MouseDeltaX) < 1e-4f
                        && MathF.Abs(GameInput.MouseDeltaY) < 1e-4f
                        && (MathF.Abs(GameInput.ScreenMouseDeltaX) > 0.01f
                            || MathF.Abs(GameInput.ScreenMouseDeltaY) > 0.01f))
                    {
                        GameInput.MouseDeltaX = GameInput.ScreenMouseDeltaX;
                        GameInput.MouseDeltaY = GameInput.ScreenMouseDeltaY;
                    }
                }
                else if (playLocked)
                {
                    // Play look needs Grabbed relative motion only. Falling back to screen
                    // deltas (esp. Wayland virtual cursor coords) yaws continuously into void.
                    GameInput.MouseDeltaX = 0f;
                    GameInput.MouseDeltaY = 0f;
                }
                else
                {
                    GameInput.MouseDeltaX = GameInput.ScreenMouseDeltaX;
                    GameInput.MouseDeltaY = GameInput.ScreenMouseDeltaY;
                }
                GameInput.ConsumeMouseDeltaSuppression();
                GameInput.SuppressLookDeltaInGuiMode();
                // Sanity: a single-frame teleport must never drive FPS look (any OS).
                const float maxLookDeltaPx = 120f;
                if (playLocked
                    && (MathF.Abs(GameInput.MouseDeltaX) > maxLookDeltaPx
                        || MathF.Abs(GameInput.MouseDeltaY) > maxLookDeltaPx))
                {
                    GameInput.MouseDeltaX = 0f;
                    GameInput.MouseDeltaY = 0f;
                }
                GameInput.MouseScrollDelta = MouseState.ScrollDelta;

                for (int i = 0; i < GameInput.MouseButtons.Length; i++)
                {
                    if (i < (int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Last)
                    {
                        GameInput.MouseButtons[i] = MouseState.IsButtonDown((OpenTK.Windowing.GraphicsLibraryFramework.MouseButton)i);
                    }
                }

                // Named GLFW keys only (sparse enum — integer fill caused Linux phantom WASD).
                GameInput.PollKeyboard(KeyboardState);
                GameInput.TickGameplayInputSuppression();
            }

            // Same poll the FPS controller consumes. Apply editor look here, before the UI walk.
            GameInput.EditorLookTick?.Invoke();
            // Editor RMB look pins the cursor; clear the warp so it is not a backward delta.
            // Skip while Playing — wiping deltas here kills FPS look if the editor-look flag sticks.
            if (GameInput.EditorLookCursorHidden
                && ProjectInfo.CurrentRunMode != RunMode.Playing
                && NativeHandle != IntPtr.Zero)
            {
                Vector2 pinned = UiCoordinates.GetCursorScreenPosition();
                _lastScreenMouse = pinned;
                GameInput.ScreenMouseX = pinned.X;
                GameInput.ScreenMouseY = pinned.Y;
                Vector2 client = UiCoordinates.ScreenToClient(NativeHandle, pinned);
                GameInput.MouseX = client.X;
                GameInput.MouseY = client.Y;
                GameInput.MouseDeltaX = 0f;
                GameInput.MouseDeltaY = 0f;
                GameInput.ScreenMouseDeltaX = 0f;
                GameInput.ScreenMouseDeltaY = 0f;
            }

            // Clicks that start on satellite OS windows are not tracked by main-window MouseState.
            // Without this, LMB reads as released one frame after drag start and EndDrag kills the preview.
            if (GameUI.DragData != null)
                DragPreviewManager.SyncGlobalInputDuringDrag();

            _processingStateUpdate = true;
            try
            {
                FrameDefer.Run(FramePhase.BeforeUpdate);
                GetCurrentState()?.UpdateState(args);
            }
            finally
            {
                _processingStateUpdate = false;
            }

            FlushDeferredStateActions();
            FloatingWindowManager.LateFrame(args);
            NotificationManager.LateFrame(args);
            GameInput.Update((float)args.Time);

            // FPS Calculation (EMA — raw 1s buckets jump wildly under uncapped Mailbox).
            _fpsTimer += args.Time;
            _fpsCount++;
            if (_fpsTimer >= 0.5)
            {
                float instant = (float)(_fpsCount / _fpsTimer);
                _fpsEma = _fpsEma < 0f ? instant : _fpsEma * 0.7f + instant * 0.3f;
                _currentFps = (int)Math.Round(_fpsEma);
                GameManager.FPS = _currentFps;
                _fpsCount = 0;
                _fpsTimer = 0.0;
            }
            EditorPerfSample.OnFrame(args.Time, _currentFps);
            EditorProfilerCapture.OnFrame(args.Time, _currentFps);
        }

        private void DrawEditorFpsOverlay(Draw.Draw2D renderer)
        {
            var font = GameUI.CurrentFont;
            if (font == null)
                return;

            int viewFps = Draw.GameRenderer.SampleViewportFramesPerSecond();
            if (_cachedOverlayFps != _currentFps || _cachedOverlayViewFps != viewFps || _cachedFpsOverlayText == null)
            {
                _cachedOverlayFps = _currentFps;
                _cachedOverlayViewFps = viewFps;
                _cachedFpsOverlayText = string.Concat("FPS: ", _currentFps.ToString(), "  View: ", viewFps.ToString());
            }
            string fpsText = _cachedFpsOverlayText;
            string? vramText = Virtual3D.Graphics.GpuVramMonitor.TryFormatOverlayLine();
            const float textScale = 2.8f * 0.4f;
            const float lineGap = 2f;
            Vector2 fpsSize = font.MeasureString(fpsText, textScale);
            Vector2 vramSize = vramText != null ? font.MeasureString(vramText, textScale) : Vector2.Zero;
            float contentW = MathF.Max(fpsSize.X, vramSize.X);
            float lineH = MathF.Max(font.Height * textScale, fpsSize.Y);
            float contentH = lineH + (vramText != null ? lineGap + lineH : 0f);
            const float padX = 8f;
            const float padY = 5f;
            float xRight = ClientSize.X - 20.0f;
            float y = 35.0f;
            // DrawString treats Y as the glyph baseline; Ascent is the rise above it.
            float top = y - font.Ascent * textScale;
            float boxX = xRight - contentW - padX;
            renderer.DrawRect(
                new Vector2(boxX, top - padY),
                new Vector2(contentW + padX * 2f, contentH + padY * 2f),
                new Vector4(0.32f, 0.32f, 0.32f, 1f),
                null,
                Draw.BlendMode.Solid);
            font.DrawString(renderer, fpsText, new Vector2(xRight - fpsSize.X, y), textScale, new Vector4(0, 1, 0, 1));
            if (vramText != null)
            {
                float vramY = y + lineH + lineGap;
                font.DrawString(renderer, vramText, new Vector2(xRight - vramSize.X, vramY), textScale, new Vector4(0.55f, 0.95f, 0.55f, 1f));
            }
        }



        protected override void OnTextInput(TextInputEventArgs e)
        {
            base.OnTextInput(e);
            GameInput.TypedChars.Add((char)e.Unicode);
        }

        protected override void OnRenderFrame(FrameEventArgs args)
        {
            long t = FrameTimingLog.Start();
            try { OnRenderFrameCore(args); }
            finally
            {
                FrameTimingLog.Add("render", t);
                double frameMs = _frameTimingStart == 0 ? 0
                    : System.Diagnostics.Stopwatch.GetElapsedTime(_frameTimingStart).TotalMilliseconds;
                FrameTimingLog.EndFrame(frameMs);
            }
        }

        private void OnRenderFrameCore(FrameEventArgs args)
        {
            if (Size.X <= 0 || Size.Y <= 0 || FramebufferSize.X <= 0 || FramebufferSize.Y <= 0)
            {
                return;
            }

            // Wayland can starve OnUpdateFrame; advance splash only if Update did not this frame.
            if (_isSplashActive && !_splashTickedThisFrame)
                TickSplash(args.Time);
            _splashTickedThisFrame = false;

            base.OnRenderFrame(args);

            bool useDx12 = Virtual3D.Graphics.Graphics.IsInitialized
                && Virtual3D.Graphics.Graphics.Backend == Virtual3D.Graphics.GraphicsBackend.DX12;

            if (useDx12)
            {
                RenderFrameDx12(args);
                return;
            }

            if (Vulkan.VulkanEngine.Swapchain == null) 
            {
                return;
            }

            var swapchain = Vulkan.VulkanEngine.Swapchain;
            bool asyncGamePresent = ProjectInfo.IsStandaloneGamePlayer || ProjectInfo.Mode == EngineMode.Game;
            // Editor must not CPU-wait swapchain layout CBs: those submits sit on the same
            // graphics queue as SceneView 3D, so WaitForFences becomes a ~60 Hz lock whenever
            // 3D is still in flight (and a high-FPS spike when it is not).
            bool asyncSwapchain = !_isSplashActive;
            bool swapchainUiSignaled = false;

            Profiler.BeginSampleIfCapturing("Window: Pace");
            swapchain.Pace();
            Profiler.EndSampleIfCapturing("Window: Pace");

            bool editorUncapped = ProjectInfo.Mode == EngineMode.Editor && !_isSplashActive;
            Profiler.BeginSampleIfCapturing("Window: Acquire");
            var (imageIndex, result) = swapchain.AcquireNextImage(nonBlocking: editorUncapped);
            Profiler.EndSampleIfCapturing("Window: Acquire");
            
            if (result == Silk.NET.Vulkan.Result.ErrorOutOfDateKhr || result == Silk.NET.Vulkan.Result.ErrorSurfaceLostKhr)
            {
                swapchain.Recreate((uint)FramebufferSize.X, (uint)FramebufferSize.Y);
                return;
            }

            // InFlightFence still owns the prior PresentSrc (SceneView Raster+RT ahead on the
            // graphics queue). Skip without Acquire — re-Acquire would poison ImageAvailable.
            if (result == Silk.NET.Vulkan.Result.Timeout)
                return;
            
            if (result != Silk.NET.Vulkan.Result.Success && result != Silk.NET.Vulkan.Result.SuboptimalKhr)
            {
                // Failed to acquire image, skip this frame
                return;
            }

            // Do NOT early-prepare GameState here. Test Project (GameRunner) only prepares inside
            // RenderScene during RenderState. Early prepare + Mode=Editor "skip if task in flight"
            // can mark a frame prepared without recording CSM/lighting, then blit a dead directional.

            Profiler.BeginSampleIfCapturing("Window: TransitionToColor");
            Vulkan.VulkanEngine.TransitionSwapchainImage(
                imageIndex,
                Silk.NET.Vulkan.ImageLayout.Undefined,
                Silk.NET.Vulkan.ImageLayout.ColorAttachmentOptimal,
                asyncSwapchain,
                new Vector4(0.04f, 0.04f, 0.04f, 1.0f));
            Profiler.EndSampleIfCapturing("Window: TransitionToColor");
            if (_isSplashActive)
            {
                if (_splashImage != null)
                {
                    _splashImage.EnsureGpuUpload();

                    // Use framebuffer pixels (Wayland scaling: Size can diverge from swapchain).
                    int fw = FramebufferSize.X;
                    int fh = FramebufferSize.Y;
                    if (_cursorRenderer == null)
                        _cursorRenderer = new Draw.Draw2D(fw, fh);

                    _cursorRenderer.Resize(fw, fh);
                    _cursorRenderer.Begin();
                    _cursorRenderer.DrawRect(Vector2.Zero, new Vector2(fw, fh), Vector4.One, _splashImage);

                    // Top and bottom black bars
                    float barHeight = fh * 0.12f + 25.0f;
                    _cursorRenderer.DrawRect(Vector2.Zero, new Vector2(fw, barHeight), new Vector4(0, 0, 0, 1), null);
                    _cursorRenderer.DrawRect(new Vector2(0, fh - barHeight), new Vector2(fw, barHeight), new Vector4(0, 0, 0, 1), null);

                    // Loading Throbber (3 bouncing dots)
                    float time = (float)SplashElapsed;
                    for (int i = 0; i < 3; i++)
                    {
                        float yOff = (float)System.Math.Sin(time * 5.0 + i * 1.5) * 8.0f;
                        float lerpAmount = ((float)System.Math.Sin(time * 3.0 + i * 1.5) + 1.0f) * 0.5f;
                        Vector4 dotColor = Vector4.Lerp(new Vector4(0.0f, 0.3f, 0.8f, 1.0f), new Vector4(0.6f, 0.9f, 1.0f, 1.0f), lerpAmount);
                        _cursorRenderer.DrawRoundedRect(new Vector2(fw - 80 + i * 20, fh - (barHeight * 0.5f) + yOff), new Vector2(10, 10), dotColor, 5.0f);
                    }

                    _cursorRenderer.End();
                }
            }
            else
            {
                try
                {
                    // Menu/logo/video states End() Draw2D without a present signal. Inject the
                    // game UI semaphore so Present waits for their GPU work (otherwise black).
                    if (asyncGamePresent)
                        Draw.Draw2D.SetDefaultEndSignal(swapchain.UiDrawFinishedSemaphore);

                    Profiler.BeginSampleIfCapturing("Window: RenderState");
                    bool drewStandaloneIntro = TryRenderStandaloneIntroVideo(
                        asyncGamePresent, ref swapchainUiSignaled, swapchain, args);
                    if (!drewStandaloneIntro)
                    {
                        FrameDefer.Run(FramePhase.BeforeRender);
                        GetCurrentState()?.RenderState(args);
                        FrameDefer.Run(FramePhase.AfterRender);
                        if (asyncGamePresent && Draw.Draw2D.TakeDefaultEndSignalUsed())
                            swapchainUiSignaled = true;
                    }

                    if (!ProjectInfo.IsStandaloneGamePlayer && ProjectInfo.Mode != EngineMode.Game)
                        FloatingWindowManager.Render();

                    bool showEditorFps = ShowFpsOverlay && ProjectInfo.Mode == EngineMode.Editor
                        && !ProjectInfo.IsStandaloneGamePlayer
                        && Virtual3D.UI.GameUI.CurrentFont != null;
                    if (showEditorFps)
                    {
                        if (_cursorRenderer == null)
                            _cursorRenderer = new Draw.Draw2D(ClientSize.X, ClientSize.Y);
                        
                        _cursorRenderer.Resize(ClientSize.X, ClientSize.Y);
                        _cursorRenderer.Begin();

                        DrawEditorFpsOverlay(_cursorRenderer);

                        var uiDoneSem = asyncGamePresent ? swapchain.UiDrawFinishedSemaphore : default;
                        bool waitGameUi = asyncGamePresent
                            && (swapchainUiSignaled
                                || (GetCurrentState() is Virtual3D.States.GameState gameState
                                    && gameState.SubmittedSwapchainUi));
                        // Only signal if nothing has signaled uiSem yet this frame (avoid double-signal).
                        bool signalGameUi = asyncGamePresent && !swapchainUiSignaled && !waitGameUi;
                        _cursorRenderer.End(
                            waitSemaphore: waitGameUi ? uiDoneSem : default,
                            signalSemaphore: signalGameUi ? uiDoneSem : default);
                        if (asyncGamePresent && (waitGameUi || signalGameUi))
                            swapchainUiSignaled = true;
                    }
                    Profiler.EndSampleIfCapturing("Window: RenderState");
                }
                catch (Exception ex) when (ex.Message.Contains("ErrorDeviceLost") || ex.Message.Contains("DeviceLost"))
                {
                    // A satellite window or drag-preview GPU submission lost the device.
                    // Log and skip this frame's final transition + present — the next
                    // AcquireNextImage call will either succeed (driver recovered) or return
                    // an error that we handle above.
                    Console.WriteLine($"[Render] Frame skipped due to device loss: {ex.Message}");
                    Draw.Draw2D.SetDefaultEndSignal(default);
                    return;
                }
                finally
                {
                    if (asyncGamePresent)
                        Draw.Draw2D.SetDefaultEndSignal(default);
                }
            }

            Silk.NET.Vulkan.Semaphore presentWaitSem = default;
            if (asyncGamePresent
                && (swapchainUiSignaled
                    || (GetCurrentState() is Virtual3D.States.GameState chainedState && chainedState.SubmittedSwapchainUi)))
            {
                presentWaitSem = swapchain.UiDrawFinishedSemaphore;
            }

            FrameDefer.Run(FramePhase.BeforePresent);
            Profiler.BeginSampleIfCapturing("Window: TransitionToPresent");
            var presentResult = Vulkan.VulkanEngine.TransitionSwapchainImage(
                imageIndex,
                Silk.NET.Vulkan.ImageLayout.ColorAttachmentOptimal,
                Silk.NET.Vulkan.ImageLayout.PresentSrcKhr,
                asyncSwapchain,
                waitSemaphore: presentWaitSem,
                useInFlightFenceForPresent: true);
            if (presentResult == Vulkan.OneTimeCommandResult.Failed)
            {
                Console.WriteLine("[LightWindow] PresentSrc via InFlightFence failed — retrying with sync fence.");
                presentResult = Vulkan.VulkanEngine.TransitionSwapchainImage(
                    imageIndex,
                    Silk.NET.Vulkan.ImageLayout.ColorAttachmentOptimal,
                    Silk.NET.Vulkan.ImageLayout.PresentSrcKhr,
                    async: false,
                    waitSemaphore: default,
                    useInFlightFenceForPresent: false);
            }
            Profiler.EndSampleIfCapturing("Window: TransitionToPresent");

            // Final transition is a sync one-time submit (CPU-joins). Do not
            // pass a wait semaphore into QueuePresent — Windows WSI vblank-paces
            // that wait as soon as the frame has real pixels (Content Browser / 3D).
            //
            // PresentSrc sits behind SceneView Raster+RT on the shared graphics queue.
            // A heavy deferred/CSM frame (e.g. Rasterizer bridge entering view) often
            // exceeds the 2s transfer wait without being wedged — join longer, then Present.
            // Skipping Present leaves ImageAvailable pending → Acquire VUID-01779 crash.
            if (presentResult == Vulkan.OneTimeCommandResult.SubmittedTimedOut)
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[LightWindow] PresentSrc 2s wait timed out — joining behind SceneView (up to 30s).");
                Virtual3D.Draw.RtHangDiag.Note("PresentSrc join behind SceneView");
                presentResult = Vulkan.VulkanEngine.Transfer.JoinPendingSubmit(30_000_000_000UL);
                if (presentResult != Vulkan.OneTimeCommandResult.Succeeded)
                {
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[LightWindow] PresentSrc still live after 30s — DeviceWaitIdle then Present.");
                    Virtual3D.Draw.RtHangDiag.Dump("PresentSrc join failed — DeviceWaitIdle");
                    try { Vulkan.VulkanEngine.Context?.SafeDeviceWaitIdle(); }
                    catch (Exception ex) { global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[LightWindow] DeviceWaitIdle: {ex.Message}"); }
                    presentResult = Vulkan.VulkanEngine.Transfer.JoinPendingSubmit(1_000_000_000UL);
                }
            }

            if (presentResult != Vulkan.OneTimeCommandResult.Succeeded)
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[LightWindow] PresentSrc result={presentResult} — skipping Present (diag dump).");
                Virtual3D.Draw.RtHangDiag.NotePresent($"skip:{presentResult}");
                Virtual3D.Draw.RtHangDiag.Dump($"PresentSrc {presentResult} — Present skipped");
                Draw.Draw2D.SetDefaultEndSignal(default);
                return;
            }

            Profiler.BeginSampleIfCapturing("Window: Present");
            Vulkan.VulkanEngine.Swapchain.Present(imageIndex, waitOnRenderFinished: false);
            Virtual3D.Draw.RtHangDiag.NotePresent("Succeeded");
            Profiler.EndSampleIfCapturing("Window: Present");

            // AfterPresent kicks deferred SceneView 3D (sampled inside SceneView / GameRenderer).
            try { AfterSwapchainPresent?.Invoke(); }
            catch (Exception ex) { global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[LightWindow] AfterSwapchainPresent: {ex.Message}"); }
            FrameDefer.Run(FramePhase.AfterPresent);

            if (!_isSplashActive)
                NotificationManager.Render();

        }

        private bool TryRenderStandaloneIntroVideo(
            bool asyncGamePresent,
            ref bool swapchainUiSignaled,
            Virtual3D.Vulkan.VulkanSwapchain swapchain,
            FrameEventArgs args)
        {
            if (!ProjectInfo.IsStandaloneGamePlayer || ActiveIntroVideo is not { IsActive: true } intro)
                return false;

            var renderer = GameManager.Renderer;
            if (renderer == null)
                return false;

            if (asyncGamePresent)
                Draw.Draw2D.SetDefaultEndSignal(swapchain.UiDrawFinishedSemaphore);

            try
            {
                renderer.Begin();
                intro.Render(renderer, new Vector2(ClientSize.X, ClientSize.Y));
                if (asyncGamePresent)
                {
                    renderer.End(signalSemaphore: swapchain.UiDrawFinishedSemaphore);
                    swapchainUiSignaled = true;
                    Draw.Draw2D.TakeDefaultEndSignalUsed();
                }
                else
                {
                    renderer.End();
                }
            }
            finally
            {
                if (asyncGamePresent)
                    Draw.Draw2D.SetDefaultEndSignal(default);
            }

            return true;
        }

        /// <summary>DX12 present path: HAL BeginFrame → UI/scene → EndFrame.</summary>
        private void RenderFrameDx12(FrameEventArgs args)
        {
            var api = Virtual3D.Graphics.Graphics.API;
            if (!api.BeginFrame())
                return;

            // Match Test Project: prepare only inside GameState.RenderScene (see VK path comment).

            if (_isSplashActive)
            {
                if (_splashImage != null)
                {
                    _splashImage.EnsureGpuUpload();
                    if (_cursorRenderer == null)
                        _cursorRenderer = new Draw.Draw2D(FramebufferSize.X, FramebufferSize.Y);
                    _cursorRenderer.Resize(Size.X, Size.Y);
                    _cursorRenderer.Begin();
                    _cursorRenderer.DrawRect(Vector2.Zero, new Vector2(Size.X, Size.Y), Vector4.One, _splashImage);
                    float barHeight = Size.Y * 0.12f + 25.0f;
                    _cursorRenderer.DrawRect(Vector2.Zero, new Vector2(Size.X, barHeight), new Vector4(0, 0, 0, 1), null);
                    _cursorRenderer.DrawRect(new Vector2(0, Size.Y - barHeight), new Vector2(Size.X, barHeight), new Vector4(0, 0, 0, 1), null);
                    float time = (float)SplashElapsed;
                    for (int i = 0; i < 3; i++)
                    {
                        float yOff = (float)System.Math.Sin(time * 5.0 + i * 1.5) * 8.0f;
                        float lerpAmount = ((float)System.Math.Sin(time * 3.0 + i * 1.5) + 1.0f) * 0.5f;
                        Vector4 dotColor = Vector4.Lerp(new Vector4(0.0f, 0.3f, 0.8f, 1.0f), new Vector4(0.6f, 0.9f, 1.0f, 1.0f), lerpAmount);
                        _cursorRenderer.DrawRoundedRect(new Vector2(Size.X - 80 + i * 20, Size.Y - (barHeight * 0.5f) + yOff), new Vector2(10, 10), dotColor, 5.0f);
                    }
                    _cursorRenderer.End();
                }
            }
            else
            {
                try
                {
                    FrameDefer.Run(FramePhase.BeforeRender);
                    GetCurrentState()?.RenderState(args);
                    FrameDefer.Run(FramePhase.AfterRender);
                    if (!ProjectInfo.IsStandaloneGamePlayer && ProjectInfo.Mode != EngineMode.Game)
                        FloatingWindowManager.Render();

                    bool showEditorFps = ShowFpsOverlay && ProjectInfo.Mode == EngineMode.Editor
                        && Virtual3D.UI.GameUI.CurrentFont != null;
                    if (showEditorFps)
                    {
                        if (_cursorRenderer == null)
                            _cursorRenderer = new Draw.Draw2D(ClientSize.X, ClientSize.Y);
                        _cursorRenderer.Resize(ClientSize.X, ClientSize.Y);
                        _cursorRenderer.Begin();
                        DrawEditorFpsOverlay(_cursorRenderer);
                        _cursorRenderer.End();
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Render/DX12] Frame skipped: {ex.Message}");
                    if (api is Virtual3D.Graphics.DX12.GraphicsAPIDX12 dxApi)
                        dxApi.DumpDebugMessages("RenderFrameDx12");
                }
            }

            FrameDefer.Run(FramePhase.BeforePresent);
            api.EndFrame();
            try { AfterSwapchainPresent?.Invoke(); }
            catch (Exception ex) { global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[LightWindow] AfterSwapchainPresent: {ex.Message}"); }
            FrameDefer.Run(FramePhase.AfterPresent);
            if (!_isSplashActive)
                NotificationManager.Render();
        }
    }
}
