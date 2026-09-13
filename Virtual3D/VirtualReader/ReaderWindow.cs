using System;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using Virtual3D.Core;

namespace VirtualReader
{
    public class ReaderWindow : LightWindow
    {
        private System.Threading.Tasks.Task? _asyncLoadTask;
        private bool _isAsyncLoadFinished;

        public ReaderWindow(GameWindowSettings gameWindowSettings, NativeWindowSettings nativeWindowSettings)
            : base(gameWindowSettings, nativeWindowSettings)
        {
            BaseTitle = "VirtualReader";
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
                Console.WriteLine("[AsyncLoad] Background shader compilation finished. Initializing reader...");

                try
                {
                    PushState(new SReaderMain());
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[AsyncLoad] ERROR during main-thread initialization: {ex.Message}\n{ex.StackTrace}");
                }
            }

            base.OnUpdateFrame(args);
        }

        public static ReaderWindow Create()
        {
            var gameWindowSettings = GameWindowSettings.Default;

            var nativeWindowSettings = new NativeWindowSettings()
            {
                ClientSize = new Vector2i(1280, 800),
                Title = "VirtualReader",
                WindowState = WindowState.Normal,
                WindowBorder = WindowBorder.Resizable,
                TransparentFramebuffer = false,
                APIVersion = new Version(0, 0),
                API = ContextAPI.NoAPI,
                Flags = ContextFlags.ForwardCompatible,
                NumberOfSamples = 0,
                StencilBits = 8,
            };

            return new ReaderWindow(gameWindowSettings, nativeWindowSettings);
        }
    }
}
