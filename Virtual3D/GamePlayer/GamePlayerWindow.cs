using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using Virtual3D.Core;
using Virtual3D.Scripting;
using Virtual3D.States;

namespace GamePlayer
{
    public class GamePlayerWindow : LightWindow
    {
        private const int SplashWidth = 960;
        private const int SplashHeight = 540;

        private readonly string _projectDir;
        private readonly string _initialStatePath;
        private readonly IReadOnlyList<string> _listedStates;
        private readonly int _targetWidth;
        private readonly int _targetHeight;
        private readonly bool _targetFullscreen;
        private readonly bool _bootWithProjectSplash;
        private readonly ProjectIntroVideoPlayer _intro = new();
        private readonly Task<CompileBootResult> _compileTask;

        private Type? _initialStateType;
        private bool _engineBootReady;
        private int _bootPhase;
        private bool _fatalHandled;

        public GamePlayerWindow(
            GameWindowSettings gameWindowSettings,
            NativeWindowSettings nativeWindowSettings,
            string projectDir,
            string initialStatePath,
            IReadOnlyList<string> listedStates,
            int targetWidth,
            int targetHeight,
            bool targetFullscreen,
            bool bootWithProjectSplash)
            : base(gameWindowSettings, nativeWindowSettings)
        {
            _projectDir = projectDir;
            _initialStatePath = initialStatePath;
            _listedStates = listedStates;
            _targetWidth = targetWidth;
            _targetHeight = targetHeight;
            _targetFullscreen = targetFullscreen;
            _bootWithProjectSplash = bootWithProjectSplash;
            _bootPhase = bootWithProjectSplash ? 0 : -1;

            OnBeforeEndProjectSplash = ApplyTargetGameDisplay;
            OnProjectSplashEnded = BeginIntroOrInitialState;
            OnStandaloneIntroFinished = PushInitialState;

            // Compile off the UI thread so the splash can paint while scripts build.
            _compileTask = Task.Run(CompileGameScripts);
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

            if (_bootWithProjectSplash)
            {
                CenterSplashWindow();
                if (!BeginSplashFromBranding())
                {
                    Console.WriteLine("[GamePlayer] Splash requested but image missing — continuing without splash.");
                    _bootPhase = -1;
                    if (!TryFinishCompileOrExit())
                        return;
                    CompleteEngineBoot();
                    BeginIntroOrInitialState();
                    return;
                }

                return;
            }

            if (!TryFinishCompileOrExit())
                return;
            CompleteEngineBoot();
            BeginIntroOrInitialState();
        }

        protected override void OnUpdateFrame(FrameEventArgs args)
        {
            if (_bootWithProjectSplash && _bootPhase == 0)
            {
                if (!_compileTask.IsCompleted)
                {
                    // Keep splash alive while Roslyn runs.
                    base.OnUpdateFrame(args);
                    return;
                }

                if (!TryFinishCompileOrExit())
                    return;

                CompleteEngineBoot();
                SignalProjectSplashBootComplete();
                _bootPhase = 1;
            }

            base.OnUpdateFrame(args);
        }

        private bool BeginSplashFromBranding()
        {
            string? splashPath = ProjectBuildBranding.ResolveSplashAbsolutePath(_projectDir);
            if (!string.IsNullOrEmpty(splashPath))
            {
                StartProjectSplash(splashPath);
                return IsSplashActive;
            }

            byte[]? bytes = ProjectBuildBranding.TryLoadSplashImageBytes(_projectDir);
            if (bytes != null)
            {
                StartProjectSplash(bytes);
                return IsSplashActive;
            }

            Console.WriteLine("[GamePlayer] No splash image on disk or in VFS.");
            return false;
        }

        private bool TryFinishCompileOrExit()
        {
            if (_fatalHandled)
                return false;

            CompileBootResult result;
            try
            {
                result = _compileTask.GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                ExitFatal($"[GamePlayer] ERROR: Compilation exception!\n\n{ex}");
                return false;
            }

            if (!result.Success || (result.StateType == null && !result.IsResonance))
            {
                ExitFatal(result.ErrorMessage ?? "[GamePlayer] ERROR: Compilation failed!");
                return false;
            }

            _initialStateType = result.StateType;
            if (result.Assembly != null)
                ScriptManager.Instance.CurrentAssembly = result.Assembly;
            return true;
        }

        private void ExitFatal(string message)
        {
            if (_fatalHandled)
                return;
            _fatalHandled = true;
            Console.WriteLine(message);
            try
            {
                Virtual3D.Input.GameInput.ClipboardString = message;
            }
            catch { }

            try
            {
                System.Windows.Forms.MessageBox.Show(
                    message,
                    "GamePlayer Error",
                    System.Windows.Forms.MessageBoxButtons.OK,
                    System.Windows.Forms.MessageBoxIcon.Error);
            }
            catch { }

            try { Close(); } catch { }
            Environment.Exit(1);
        }

        private bool IsResonanceInitialState =>
            _initialStatePath.EndsWith(".rl", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Resonance (<c>.rl</c>) initial state: no Roslyn compile. Binds the project's Resonance
        /// session and checks the class is a State; the instance is created in <see cref="PushInitialState"/>.
        /// </summary>
        private CompileBootResult CompileResonanceInitialState()
        {
            try
            {
                var session = VirtualEngine.Resonance.ResonanceSession.Current;
                session.BindProject(_projectDir);
                if (!session.TryLoadScript(_initialStatePath, out string loadError))
                    return CompileBootResult.Fail("[GamePlayer] ERROR: " + loadError);

                string className = Path.GetFileNameWithoutExtension(_initialStatePath);
                if (!session.IsRlClassOfKind(className, "State") && !session.IsRlClassOfKind(className, "GameState"))
                {
                    return CompileBootResult.Fail(
                        $"[GamePlayer] ERROR: Could not find State class '{className}' in {_initialStatePath}.");
                }

                return CompileBootResult.OkResonance();
            }
            catch (Exception ex)
            {
                return CompileBootResult.Fail("[GamePlayer] ERROR: Resonance load exception!\n\n" + ex);
            }
        }

        private CompileBootResult CompileGameScripts()
        {
            if (IsResonanceInitialState)
                return CompileResonanceInitialState();

            try
            {
                var compileList = ScriptManager.CollectGameCompileFiles(
                    _projectDir, _initialStatePath, _listedStates);

                foreach (string vfsFile in ResourceManager.GetVfsFiles(""))
                {
                    if (!vfsFile.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                        continue;
                    string nf = vfsFile.Replace('\\', '/');
                    if (!ScriptManager.ShouldCompileGameScript(nf))
                        continue;
                    if (!compileList.Contains(nf))
                        compileList.Add(nf);
                }

                Console.WriteLine($"[GamePlayer] Compiling {compileList.Count} source files...");
                Assembly? compiledAssembly = GamePlayerBootstrap.CompileFiles(compileList, out string compileErrors);
                if (compiledAssembly == null)
                {
                    return CompileBootResult.Fail("[GamePlayer] ERROR: Compilation failed!\n\n" + compileErrors);
                }

                string initialClassName = Path.GetFileNameWithoutExtension(_initialStatePath);
                Type? stateType = GamePlayerBootstrap.FindStateType(compiledAssembly, initialClassName);
                if (stateType == null)
                {
                    return CompileBootResult.Fail(
                        $"[GamePlayer] ERROR: Could not find State class '{initialClassName}' in compiled assembly.");
                }

                return CompileBootResult.Ok(compiledAssembly, stateType);
            }
            catch (Exception ex)
            {
                return CompileBootResult.Fail("[GamePlayer] ERROR: Compilation exception!\n\n" + ex);
            }
        }

        private void CompleteEngineBoot()
        {
            if (_engineBootReady)
                return;

            GameManager.StateHost = this;
            GameManager.Initialize(ClientSize.X, ClientSize.Y);
            EngineSettings.ApplyForBoot();
            _engineBootReady = true;
        }

        private void BeginIntroOrInitialState()
        {
            CompleteEngineBoot();

            string? configured = ProjectSettings.Current.IntroVideoPath;
            if (_intro.TryBegin(configured, ProjectInfo.CurrentProjectPath))
            {
                ActiveIntroVideo = _intro;
                return;
            }

            PushInitialState();
        }

        private void PushInitialState()
        {
            if (GetCurrentState() != null || (_initialStateType == null && !IsResonanceInitialState))
                return;

            try
            {
                State? stateInstance;
                if (IsResonanceInitialState)
                {
                    string rlClass = Path.GetFileNameWithoutExtension(_initialStatePath);
                    Console.WriteLine($"[GamePlayer] Instantiating Resonance initial state: {rlClass}");
                    stateInstance = ResourceManager.GetState(rlClass);
                    if (stateInstance == null)
                        Console.WriteLine($"[GamePlayer] ERROR: Failed to create Resonance state {rlClass}");
                }
                else
                {
                    Console.WriteLine($"[GamePlayer] Instantiating initial state: {_initialStateType!.Name}");
                    stateInstance = (State?)Activator.CreateInstance(_initialStateType!);
                    if (stateInstance == null)
                        Console.WriteLine($"[GamePlayer] ERROR: Failed to instantiate initial state type {_initialStateType!.Name}");
                }

                if (stateInstance != null)
                    PushState(stateInstance);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GamePlayer] ERROR during state instantiation: {ex.Message}\n{ex.StackTrace}");
            }
        }

        private void ApplyTargetGameDisplay()
        {
            Console.WriteLine($"[GamePlayer] Applying display: {_targetWidth}x{_targetHeight}, fullscreen={_targetFullscreen}");

            if (_targetFullscreen)
            {
                WindowBorder = WindowBorder.Hidden;
                WindowState = WindowState.Fullscreen;
            }
            else
            {
                WindowBorder = WindowBorder.Resizable;
                WindowState = WindowState.Normal;
                ClientSize = new Vector2i(_targetWidth, _targetHeight);
            }

            int w = ClientSize.X;
            int h = ClientSize.Y;
            GameManager.ScreenSize = new Vector2(w, h);
            GameManager.Renderer?.Resize(w, h);
        }

        private void CenterSplashWindow()
        {
            try
            {
                var monitor = Monitors.GetMonitorFromWindow(this);
                int screenWidth = monitor.ClientArea.Max.X - monitor.ClientArea.Min.X;
                int screenHeight = monitor.ClientArea.Max.Y - monitor.ClientArea.Min.Y;
                Location = new Vector2i(
                    monitor.ClientArea.Min.X + (screenWidth - SplashWidth) / 2,
                    monitor.ClientArea.Min.Y + (screenHeight - SplashHeight) / 2);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GamePlayer] Could not center splash window: {ex.Message}");
            }
        }

        protected override void OnResize(ResizeEventArgs e)
        {
            base.OnResize(e);
            GameManager.Renderer?.Resize(ClientSize.X, ClientSize.Y);
            GameManager.ScreenSize = new Vector2(ClientSize.X, ClientSize.Y);
        }

        protected override void OnUnload()
        {
            ActiveIntroVideo = null;
            _intro.Dispose();
            base.OnUnload();
        }

        private sealed class CompileBootResult
        {
            public bool Success { get; init; }
            public Assembly? Assembly { get; init; }
            public Type? StateType { get; init; }
            public string? ErrorMessage { get; init; }

            /// <summary>True for a Resonance (.rl) initial state: nothing compiled, class resolved at push time.</summary>
            public bool IsResonance { get; init; }

            public static CompileBootResult OkResonance() => new()
            {
                Success = true,
                IsResonance = true
            };

            public static CompileBootResult Ok(Assembly assembly, Type stateType) => new()
            {
                Success = true,
                Assembly = assembly,
                StateType = stateType
            };

            public static CompileBootResult Fail(string message) => new()
            {
                Success = false,
                ErrorMessage = message
            };
        }
    }
}
