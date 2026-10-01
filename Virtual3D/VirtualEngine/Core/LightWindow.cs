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

        /// <summary>When false, suppresses the editor FPS counter overlay (e.g. for the installer).</summary>
        public bool ShowFpsOverlay { get; set; } = true;
        
        private double _fpsTimer = 0;
        private int _fpsCount = 0;
        private int _currentFps = 0;
        public int FPS => _currentFps;
        public double SplashElapsed => _splashElapsed;

        /// <summary>
        /// Editor 3D must submit after swapchain present. If SceneView records onto the
        /// graphics queue during UI (Content Browser / Scene Graph), Acquire's in-flight
        /// fence waits that 3D work and the whole editor locks to ~display refresh.
        /// </summary>
        public static Action? AfterSwapchainPresent;

        private bool _gamePerfOverlayVisible;
        private bool _perfOverlayTabWasDown;
        private Draw.Font? _gamePerfOverlayFont;

        private Draw.Tex2D? _splashImage;
        private bool _isSplashActive = false;
        private bool _isSplashInitComplete = false;
        private bool _hasShownSplash = false;
        private double _splashElapsed = 0;
        private WindowState _preSplashState = WindowState.Maximized;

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

        public unsafe IntPtr NativeHandle => GetWin32Window(WindowPtr);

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
            
            // Console.WriteLine($"[System] Renderer: {OpenTK.Graphics.OpenGL4.GL.GetString(OpenTK.Graphics.OpenGL4.StringName.Renderer)}");
            Console.WriteLine("[System] Window Loaded. Initializing Vulkan...");

            if (System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows))
            {
                IntPtr hWnd = GetWin32Window(WindowPtr);
                if (hWnd != IntPtr.Zero && WindowState != WindowState.Fullscreen)
                {
                    int cornerPreference = 2; // DWMWCP_ROUND
                    DwmSetWindowAttribute(hWnd, 33, ref cornerPreference, sizeof(int));
                    int darkActive = 1;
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
            Console.WriteLine("[LightWindow] Graphics backend: Vulkan");
            Virtual3D.Graphics.GraphicsBackendPreferences.Save(Virtual3D.Graphics.GraphicsBackend.Vulkan);
        }

        public void StartSplash()
        {
            if (DisableSplash) return;
            if (_isSplashActive || _hasShownSplash) return;
            Console.WriteLine("[Splash] Starting Splash Screen...");
            Virtual3D.Core.ResourceLoadTrace.SetSection("Splash");
            _preSplashState = WindowState;
            _splashElapsed = 0;
            _isSplashInitComplete = false;
            _isSplashActive = true;

            int splashWidth = 960;
            int splashHeight = 540;

            WindowState = WindowState.Normal;
            WindowBorder = WindowBorder.Hidden;
            ClientSize = new Vector2i(splashWidth, splashHeight);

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

            string imagePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "editor/splash.png");
            Console.WriteLine($"[Splash] Loading image: {imagePath}");

            try
            {
                _splashImage = new Draw.Tex2D(imagePath);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Splash] Exception loading splash.png: {ex.Message}");
            }
        }

        public void EndSplash()
        {
            Console.WriteLine("[Splash] EndSplash requested.");
            _isSplashInitComplete = true;
        }

        private void EndSplashInternal()
        {
            Console.WriteLine("[Splash] Ending Splash Screen and maximizing window...");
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
                catch (Exception ex) { Console.WriteLine($"[Splash] DX12 WaitIdle: {ex.Message}"); }
            }

            _splashImage?.Dispose();
            _splashImage = null;

            // Warm VRAM overlay off-thread before the first post-splash FPS draw.
            try { Virtual3D.Graphics.GpuVramMonitor.TryFormatOverlayLine(); } catch { }

            WindowState = WindowState.Maximized;
            WindowBorder = WindowBorder.Resizable;
        }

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
            state.InitState();
            SyncActiveStateContext();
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

        protected override void OnUpdateFrame(FrameEventArgs args)
        {
            // Update window title with modified indicator if dirty
            string baseTitle = BaseTitle;
            string targetTitle = HistoryManager.IsModified ? $"{baseTitle} *" : baseTitle;
            if (Title != targetTitle)
            {
                Title = targetTitle;
            }

            Profiler.BeginSample("Window: Total Update");
            Profiler.BeginSample("Window: Base Update");
            base.OnUpdateFrame(args);
            Profiler.EndSample("Window: Base Update");
            ThemeMusic.Update((float)args.Time);

            if (_isSplashActive)
            {
                _splashElapsed += args.Time;
                // No video update needed for static image splash

                bool skipRequested = KeyboardState.IsAnyKeyDown || MouseState.IsAnyButtonDown;

                if ((_splashElapsed >= 10.0 || skipRequested) && _isSplashInitComplete)
                {
                    EndSplashInternal();
                }

                // FPS Calculation
                _fpsTimer += args.Time;
                _fpsCount++;
                if (_fpsTimer >= 1.0)
                {
                    _currentFps = _fpsCount;
                    GameManager.FPS = _currentFps;
                    _fpsCount = 0;
                    _fpsTimer -= 1.0;
                }
                Profiler.EndSample("Window: Total Update");
                return;
            }

            // Cursor visibility is managed by Win32 (SystemCursor.ApplyForUi).
            NotificationManager.EarlyFrame(args);
            FloatingWindowManager.EarlyFrame(args);

            if (!FloatingWindowManager.SuppressMainUiInput)
            {
                Vector2 currentScreenMouse = new Vector2(Location.X + MouseState.X, Location.Y + MouseState.Y);
                if (_firstMouseUpdate)
                {
                    _lastScreenMouse = currentScreenMouse;
                    _firstMouseUpdate = false;
                }

                GameInput.ScreenMouseDeltaX = currentScreenMouse.X - _lastScreenMouse.X;
                GameInput.ScreenMouseDeltaY = currentScreenMouse.Y - _lastScreenMouse.Y;
                _lastScreenMouse = currentScreenMouse;

                GameInput.MouseX = MouseState.X;
                GameInput.MouseY = MouseState.Y;
                GameInput.MouseDeltaX = MouseState.Delta.X;
                GameInput.MouseDeltaY = MouseState.Delta.Y;
                GameInput.ConsumeMouseDeltaSuppression();
                GameInput.SuppressLookDeltaInGuiMode();
                GameInput.MouseScrollDelta = MouseState.ScrollDelta;

                for (int i = 0; i < GameInput.MouseButtons.Length; i++)
                {
                    if (i < (int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Last)
                    {
                        GameInput.MouseButtons[i] = MouseState.IsButtonDown((OpenTK.Windowing.GraphicsLibraryFramework.MouseButton)i);
                    }
                }

                for (int i = 0; i < GameInput.Keys.Length; i++)
                {
                    if (i < (int)OpenTK.Windowing.GraphicsLibraryFramework.Keys.LastKey)
                    {
                        GameInput.Keys[i] = KeyboardState.IsKeyDown((OpenTK.Windowing.GraphicsLibraryFramework.Keys)i);
                    }
                }
            }

            // Clicks that start on satellite OS windows are not tracked by main-window MouseState.
            // Without this, LMB reads as released one frame after drag start and EndDrag kills the preview.
            if (GameUI.DragData != null)
                DragPreviewManager.SyncGlobalInputDuringDrag();

            Profiler.BeginSample("Window: State Update");
            _processingStateUpdate = true;
            try
            {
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
            Profiler.EndSample("Window: State Update");


            if (ProjectInfo.IsStandaloneGamePlayer || ProjectInfo.Mode == EngineMode.Game)
                UpdateGamePerfOverlayToggle();

            // FPS Calculation
            _fpsTimer += args.Time;
            _fpsCount++;
            if (_fpsTimer >= 1.0)
            {
                _currentFps = _fpsCount;
                GameManager.FPS = _currentFps;
                _fpsCount = 0;
                _fpsTimer -= 1.0;
            }
            Profiler.EndSample("Window: Total Update");
        }

        private void UpdateGamePerfOverlayToggle()
        {
            bool shiftHeld = KeyboardState.IsKeyDown(Keys.LeftShift);
            bool tabDown = KeyboardState.IsKeyDown(Keys.Tab);
            if (shiftHeld && tabDown && !_perfOverlayTabWasDown)
            {
                _gamePerfOverlayVisible = !_gamePerfOverlayVisible;
                Profiler.SetGameProfileFileEnabled(_gamePerfOverlayVisible);
            }
            _perfOverlayTabWasDown = tabDown;
        }

        private Draw.Font? EnsureGamePerfOverlayFont()
        {
            if (_gamePerfOverlayFont != null)
                return _gamePerfOverlayFont;

            _gamePerfOverlayFont = ResourceManager.LoadFont("game/UI/menufont.ttf", 24);
            return _gamePerfOverlayFont;
        }

        private void RenderGamePerfOverlay(Draw.Draw2D renderer)
        {
            var font = EnsureGamePerfOverlayFont();
            if (font == null)
                return;

            Profiler.BeginSample("Window: Game Perf Overlay");
            string fpsText = $"FPS: {_currentFps}  |  PROFILING -> profile.txt";
            const float textScale = 1.12f;
            font.DrawString(renderer, fpsText, new Vector2(12f, 12f), textScale, new Vector4(0.25f, 1f, 0.45f, 1f));
            Profiler.EndSample("Window: Game Perf Overlay");
        }

        private void DrawEditorFpsOverlay(Draw.Draw2D renderer)
        {
            var font = GameUI.CurrentFont;
            if (font == null)
                return;

            string fpsText = $"FPS: {_currentFps}";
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
            if (Size.X <= 0 || Size.Y <= 0 || FramebufferSize.X <= 0 || FramebufferSize.Y <= 0)
            {
                return;
            }

            Profiler.BeginSample("Window: Total Render");
            
            Profiler.BeginSample("Window: Base Render");
            base.OnRenderFrame(args);
            Profiler.EndSample("Window: Base Render");

            bool useDx12 = Virtual3D.Graphics.Graphics.IsInitialized
                && Virtual3D.Graphics.Graphics.Backend == Virtual3D.Graphics.GraphicsBackend.DX12;

            if (useDx12)
            {
                RenderFrameDx12(args);
                Profiler.EndSample("Window: Total Render");
                PlayPathProfiler.EndFrame();
                Profiler.EndSample("Frame Time");
                Profiler.Update();
                Profiler.BeginSample("Frame Time");
                PlayPathProfiler.BeginFrame();
                return;
            }

            if (Vulkan.VulkanEngine.Swapchain == null) 
            {
                Profiler.EndSample("Window: Total Render");
                return;
            }

            var swapchain = Vulkan.VulkanEngine.Swapchain;
            bool asyncGamePresent = ProjectInfo.IsStandaloneGamePlayer || ProjectInfo.Mode == EngineMode.Game;
            // Editor must not CPU-wait swapchain layout CBs: those submits sit on the same
            // graphics queue as SceneView 3D, so WaitForFences becomes a ~60 Hz lock whenever
            // 3D is still in flight (and a high-FPS spike when it is not).
            bool asyncSwapchain = !_isSplashActive;
            bool swapchainUiSignaled = false;

            Profiler.BeginSample("Window: Present Pacing");
            swapchain.Pace();
            Profiler.EndSample("Window: Present Pacing");

            Profiler.BeginSample("Window: Acquire Image");
            bool editorUncapped = ProjectInfo.Mode == EngineMode.Editor && !_isSplashActive;
            var (imageIndex, result) = swapchain.AcquireNextImage(nonBlocking: editorUncapped);
            Profiler.EndSample("Window: Acquire Image");
            
            if (result == Silk.NET.Vulkan.Result.ErrorOutOfDateKhr || result == Silk.NET.Vulkan.Result.ErrorSurfaceLostKhr)
            {
                swapchain.Recreate((uint)FramebufferSize.X, (uint)FramebufferSize.Y);
                Profiler.EndSample("Window: Total Render");
                return;
            }
            
            if (result != Silk.NET.Vulkan.Result.Success && result != Silk.NET.Vulkan.Result.SuboptimalKhr)
            {
                // Failed to acquire image, skip this frame
                Profiler.EndSample("Window: Total Render");
                return;
            }

            // Do NOT early-prepare GameState here. Test Project (GameRunner) only prepares inside
            // RenderScene during RenderState. Early prepare + Mode=Editor "skip if task in flight"
            // can mark a frame prepared without recording CSM/lighting, then blit a dead directional.

            Profiler.BeginSample("Window: Clear/Transition");
            Vulkan.VulkanEngine.TransitionSwapchainImage(
                imageIndex,
                Silk.NET.Vulkan.ImageLayout.Undefined,
                Silk.NET.Vulkan.ImageLayout.ColorAttachmentOptimal,
                asyncSwapchain,
                new Vector4(0.04f, 0.04f, 0.04f, 1.0f));
            Profiler.EndSample("Window: Clear/Transition");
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

                    // Top and bottom black bars
                    float barHeight = Size.Y * 0.12f + 25.0f;
                    _cursorRenderer.DrawRect(Vector2.Zero, new Vector2(Size.X, barHeight), new Vector4(0, 0, 0, 1), null);
                    _cursorRenderer.DrawRect(new Vector2(0, Size.Y - barHeight), new Vector2(Size.X, barHeight), new Vector4(0, 0, 0, 1), null);

                    // Loading Throbber (3 bouncing dots)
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
                    // Menu/logo/video states End() Draw2D without a present signal. Inject the
                    // game UI semaphore so Present waits for their GPU work (otherwise black).
                    if (asyncGamePresent)
                        Draw.Draw2D.SetDefaultEndSignal(swapchain.UiDrawFinishedSemaphore);

                    GetCurrentState()?.RenderState(args);
                    if (asyncGamePresent && Draw.Draw2D.TakeDefaultEndSignalUsed())
                        swapchainUiSignaled = true;

                    if (!ProjectInfo.IsStandaloneGamePlayer && ProjectInfo.Mode != EngineMode.Game)
                        FloatingWindowManager.Render();

                    bool showGamePerfOverlay = (ProjectInfo.IsStandaloneGamePlayer || ProjectInfo.Mode == EngineMode.Game)
                        && _gamePerfOverlayVisible;
                    if (Virtual3D.UI.GameUI.CurrentFont != null || showGamePerfOverlay)
                    {
                        if (_cursorRenderer == null)
                            _cursorRenderer = new Draw.Draw2D(ClientSize.X, ClientSize.Y);
                        
                        _cursorRenderer.Resize(ClientSize.X, ClientSize.Y);
                        _cursorRenderer.Begin();

                        if (showGamePerfOverlay)
                            RenderGamePerfOverlay(_cursorRenderer);

                        if (ShowFpsOverlay && ProjectInfo.Mode == EngineMode.Editor
                            && !ProjectInfo.IsStandaloneGamePlayer
                            && Virtual3D.UI.GameUI.CurrentFont != null)
                        {
                            Profiler.BeginSample("Window: UI/FPS");
                            DrawEditorFpsOverlay(_cursorRenderer);
                            Profiler.EndSample("Window: UI/FPS");
                        }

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
                }
                catch (Exception ex) when (ex.Message.Contains("ErrorDeviceLost") || ex.Message.Contains("DeviceLost"))
                {
                    // A satellite window or drag-preview GPU submission lost the device.
                    // Log and skip this frame's final transition + present — the next
                    // AcquireNextImage call will either succeed (driver recovered) or return
                    // an error that we handle above.
                    Console.WriteLine($"[Render] Frame skipped due to device loss: {ex.Message}");
                    Draw.Draw2D.SetDefaultEndSignal(default);
                    Profiler.EndSample("Window: Total Render");
                    PlayPathProfiler.EndFrame();
                    Profiler.EndSample("Frame Time");
                    Profiler.Update();
                    Profiler.BeginSample("Frame Time");
                    PlayPathProfiler.BeginFrame();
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

            Profiler.BeginSample("Window: Final Transition");
            Vulkan.VulkanEngine.TransitionSwapchainImage(
                imageIndex,
                Silk.NET.Vulkan.ImageLayout.ColorAttachmentOptimal,
                Silk.NET.Vulkan.ImageLayout.PresentSrcKhr,
                asyncSwapchain,
                waitSemaphore: presentWaitSem);
            Profiler.EndSample("Window: Final Transition");

            // Final transition is a sync one-time submit (GPU done, ~0.2ms). Do not
            // pass RenderFinishedSemaphore into QueuePresent — Windows WSI vblank-paces
            // that wait as soon as the frame has real pixels (Content Browser / 3D).
            Profiler.BeginSample("Swap Buffers");   
            Vulkan.VulkanEngine.Swapchain.Present(imageIndex, waitOnRenderFinished: false);
            Profiler.EndSample("Swap Buffers");

            try { AfterSwapchainPresent?.Invoke(); }
            catch (Exception ex) { Console.WriteLine($"[LightWindow] AfterSwapchainPresent: {ex.Message}"); }

            if (!_isSplashActive)
                NotificationManager.Render();

            Profiler.EndSample("Window: Total Render");
            PlayPathProfiler.EndFrame();
            Profiler.EndSample("Frame Time");
            Profiler.Update();
            Profiler.BeginSample("Frame Time");
            PlayPathProfiler.BeginFrame();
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
                    GetCurrentState()?.RenderState(args);
                    if (!ProjectInfo.IsStandaloneGamePlayer && ProjectInfo.Mode != EngineMode.Game)
                        FloatingWindowManager.Render();

                    bool showGamePerfOverlay = (ProjectInfo.IsStandaloneGamePlayer || ProjectInfo.Mode == EngineMode.Game)
                        && _gamePerfOverlayVisible;
                    if (Virtual3D.UI.GameUI.CurrentFont != null || showGamePerfOverlay)
                    {
                        if (_cursorRenderer == null)
                            _cursorRenderer = new Draw.Draw2D(ClientSize.X, ClientSize.Y);
                        _cursorRenderer.Resize(ClientSize.X, ClientSize.Y);
                        _cursorRenderer.Begin();
                        if (showGamePerfOverlay)
                            RenderGamePerfOverlay(_cursorRenderer);
                        if (ShowFpsOverlay && ProjectInfo.Mode == EngineMode.Editor && Virtual3D.UI.GameUI.CurrentFont != null)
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

            api.EndFrame();
            try { AfterSwapchainPresent?.Invoke(); }
            catch (Exception ex) { Console.WriteLine($"[LightWindow] AfterSwapchainPresent: {ex.Message}"); }
            if (!_isSplashActive)
                NotificationManager.Render();
        }
    }
}
