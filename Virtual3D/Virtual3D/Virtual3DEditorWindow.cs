using Virtual3D.Core;
using OpenTK.Windowing.Desktop;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using VirtualEditor.States;
using VirtualEditor.Utils;
using VirtualEditor.Docs;

namespace VirtualEditor
{
    public class Virtual3DEditorWindow : LightWindow
    {
        private System.Threading.Tasks.Task? _asyncLoadTask;
        private bool _isAsyncLoadFinished = false;

        public Virtual3DEditorWindow(GameWindowSettings gameWindowSettings, NativeWindowSettings nativeWindowSettings)
            : base(gameWindowSettings, nativeWindowSettings)
        {
            BaseTitle = ProductInfo.Title;
            Editor.ActiveWindow = this;
            // Uncapped Mailbox. Do not enable present_wait pacing here — on Windows ICDs
            // VK_KHR_present_wait paces QueuePresent to vblank even without WaitForPresent,
            // which fights PreferUncappedPresent and makes FPS swing everywhere (not sky-only).
            ProjectInfo.Mode = EngineMode.Editor;
            UseCustomShellChrome = true;
            Virtual3D.Vulkan.VulkanSwapchain.PreferUncappedPresent = true;
            Virtual3D.Vulkan.VulkanSwapchain.PresentPacingFramesBack = 0;
        }

        protected override void OnLoad()
        {
            try
            {
                Virtual3D.Audio.GameAudio.InitAudio();
            }
            catch (System.Exception ex)
            {
                Console.WriteLine($"[Audio] Failed to initialize audio early: {ex.Message}");
            }

            base.OnLoad();

            // After the GLFW HWND exists: OpenTK Icon + Win32 LoadImage (Win11 taskbar needs ICON_BIG).
            if (ProjectIcons.OsWindowIcon != null)
                Icon = ProjectIcons.OsWindowIcon;
            ProjectIcons.ApplyTaskbarIcon(NativeHandle);

            if (DocsCaptureSession.IsActive)
            {
                DisableSplash = true;
                var opt = DocsCaptureSession.Options!;
                ClientSize = new Vector2i(opt.ClientWidth, opt.ClientHeight);
                WindowState = WindowState.Normal;
                WindowBorder = UseCustomShellChrome ? WindowBorder.Hidden : WindowBorder.Resizable;
                ApplyDwmapiChromeAttrs();
            }
            else
            {
                StartSplash();
            }

            global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[AsyncLoad] Spawning background thread to initialize VFS and compile shaders...");
            _asyncLoadTask = System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[AsyncLoad] Loading editor config in background...");
                    EditorGlobals.LoadEditorConfig();

                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[AsyncLoad] Compiling other shaders in background...");
                    Virtual3D.Draw.VulkanShaderCompiler.CompileAllShaders(Virtual3D.Draw.VulkanShaderCompiler.SHADER_DIR);
                    Virtual3D.Draw.VulkanShaderCompiler.CompileEditorShaders();
                }
                catch (System.Exception ex)
                {
                    Console.WriteLine($"[AsyncLoad] ERROR during background initialization: {ex.Message}\n{ex.StackTrace}");
                }
            });
        }

        protected override void OnUpdateFrame(FrameEventArgs args)
        {
            bool splashReady = DisableSplash || SplashElapsed >= 0.5;
            if (_asyncLoadTask != null && !_isAsyncLoadFinished && _asyncLoadTask.IsCompleted && splashReady)
            {
                _isAsyncLoadFinished = true;
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[AsyncLoad] Background shader compilation finished. Initializing audio and editor main state on main thread...");

                try
                {
                    Virtual3D.Audio.GameAudio.InitAudio();
                    if (DocsCaptureSession.IsActive &&
                        (string.Equals(DocsCaptureSession.Options?.ToolId, "s3d-editor", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(DocsCaptureSession.Options?.ToolId, "tutorials", StringComparison.OrdinalIgnoreCase)))
                    {
                        PushState(new S3DEditor());
                    }
                    else if (DocsCaptureSession.IsActive &&
                             string.Equals(DocsCaptureSession.Options?.ToolId, "material-editor", StringComparison.OrdinalIgnoreCase))
                    {
                        PushState(new SMaterialEditor());
                    }
                    else if (DocsCaptureSession.IsActive &&
                             string.Equals(DocsCaptureSession.Options?.ToolId, "editor-hub", StringComparison.OrdinalIgnoreCase))
                    {
                        PushState(new SEditorMain());
                    }
                    else
                    {
                        PushState(new SEditorMain());
                    }
                }
                catch (System.Exception ex)
                {
                    Console.WriteLine($"[AsyncLoad] ERROR during main-thread initialization: {ex.Message}\n{ex.StackTrace}");
                }
            }

            base.OnUpdateFrame(args);
        }

        public static Virtual3DEditorWindow Create()
        {
            var gameWindowSettings = GameWindowSettings.Default;
            gameWindowSettings.UpdateFrequency = 0;

            int w = 960;
            int h = 540;
            if (DocsCaptureSession.IsActive && DocsCaptureSession.Options != null)
            {
                w = DocsCaptureSession.Options.ClientWidth;
                h = DocsCaptureSession.Options.ClientHeight;
            }

            var nativeWindowSettings = new NativeWindowSettings()
            {
                ClientSize = new Vector2i(w, h),
                Title = ProductInfo.Title,
                WindowState = WindowState.Normal,
                WindowBorder = WindowBorder.Resizable,
                TransparentFramebuffer = false,
                APIVersion = new System.Version(0, 0),
                API = ContextAPI.NoAPI,
                Flags = ContextFlags.ForwardCompatible,
                NumberOfSamples = 0,
                StencilBits = 8,
            };

            if (ProjectIcons.OsWindowIcon != null)
                nativeWindowSettings.Icon = ProjectIcons.OsWindowIcon;

            nativeWindowSettings.IsEventDriven = false;

            return new Virtual3DEditorWindow(gameWindowSettings, nativeWindowSettings);
        }
    }
}
