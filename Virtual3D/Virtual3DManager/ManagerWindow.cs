using Virtual3D.Core;
using OpenTK.Windowing.Desktop;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using System;

namespace Virtual3D.Manager
{
    public class ManagerWindow : LightWindow
    {
        private System.Threading.Tasks.Task? _asyncLoadTask;
        private bool _isAsyncLoadFinished = false;

        public ManagerWindow(GameWindowSettings gameWindowSettings, NativeWindowSettings nativeWindowSettings)
            : base(gameWindowSettings, nativeWindowSettings)
        {
            BaseTitle = "Virtual3D Manager";
            DisableSplash = true;
        }

        protected override void OnLoad()
        {
            try
            {
                Virtual3D.Audio.GameAudio.InitAudio();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Audio] Failed to initialize audio early: {ex.Message}");
            }

            base.OnLoad();

            // Compile shaders in background
            Console.WriteLine("[AsyncLoad] Spawning background thread to compile shaders...");
            _asyncLoadTask = System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    Console.WriteLine("[AsyncLoad] Compiling shaders in background...");
                    Virtual3D.Draw.VulkanShaderCompiler.CompileAllShaders(Virtual3D.Draw.VulkanShaderCompiler.SHADER_DIR);
                    Virtual3D.Draw.VulkanShaderCompiler.CompileEditorShaders();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[AsyncLoad] ERROR during background initialization: {ex.Message}\n{ex.StackTrace}");
                }
            });
        }

        protected override void OnUpdateFrame(FrameEventArgs args)
        {
            if (_asyncLoadTask != null && !_isAsyncLoadFinished && _asyncLoadTask.IsCompleted)
            {
                _isAsyncLoadFinished = true;
                Console.WriteLine("[AsyncLoad] Background shader compilation finished. Initializing state...");

                try
                {
                    Virtual3D.Audio.GameAudio.InitAudio();
                    
                    // Push Manager Main state
                    PushState(new SManagerMain());
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[AsyncLoad] ERROR during main-thread initialization: {ex.Message}\n{ex.StackTrace}");
                }
            }

            base.OnUpdateFrame(args);
        }

        public static ManagerWindow Create()
        {
            var gameWindowSettings = GameWindowSettings.Default;
            
            var nativeWindowSettings = new NativeWindowSettings()
            {
                ClientSize = new Vector2i(1280, 800),
                Title = "Virtual3D Manager",
                WindowState = WindowState.Normal,
                WindowBorder = WindowBorder.Resizable,
                TransparentFramebuffer = false,
                APIVersion = new Version(0, 0), // Disable OpenGL Context
                API = ContextAPI.NoAPI,
                Flags = ContextFlags.ForwardCompatible,
                NumberOfSamples = 0,
                StencilBits = 8,
            };

            return new ManagerWindow(gameWindowSettings, nativeWindowSettings);
        }
    }
}
