using Vivid3D.States;
using Vivid3D.Core;
using Vivid3D.Draw;
using Vivid3D.Scripting;
using OpenTK.Windowing.Common;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace VirtualEditor.Runtime
{
    /// <summary>
    /// A standalone state manager that runs compiled user states independently
    /// of the main editor state stack. Renders into a provided RenderTarget2D.
    /// </summary>
    public class GameRunner : IDisposable, IStateHost
    {
        private Stack<State> _stateStack = new Stack<State>();
        private IStateHost _window;
        private Draw2D? _renderer;
        private Assembly? _compiledAssembly;
        private Assembly? _previousScriptAssembly;
        private bool _isFirstFrame = true;
        private State? _pendingInitialState;
        private readonly ProjectIntroVideoPlayer _intro = new();

        public bool IsIntroPlaying => _intro.IsActive;
        public bool IsRunning => _stateStack.Count > 0 || _intro.IsActive || _pendingInitialState != null;
        public string StatusMessage { get; private set; } = "";

        // IStateHost implementation
        public Vector2i ClientSize { get; set; }
        public Vector2i FramebufferSize => ClientSize;
        public Vector2i Location { get => _window.Location; set => _window.Location = value; }
        public WindowBorder WindowBorder { get => _window.WindowBorder; set => _window.WindowBorder = value; }
        public WindowState WindowState { get => _window.WindowState; set => _window.WindowState = value; }
        public OpenTK.Windowing.GraphicsLibraryFramework.MouseState MouseState => _window.MouseState;
        public OpenTK.Windowing.GraphicsLibraryFramework.KeyboardState KeyboardState => _window.KeyboardState;
        public Vivid3D.Audio.GameMusic ThemeMusic { get; } = new Vivid3D.Audio.GameMusic();
        public Vivid3D.Draw.Tex2D? Cursor { get; set; }
        public CursorState CursorState { get => _window.CursorState; set => _window.CursorState = value; }
        public OpenTK.Mathematics.Vector2 MousePosition
        {
            get => _window.MousePosition;
            set => _window.MousePosition = value;
        }
        public bool IsFocused => _window.IsFocused;
        public string Title { get => _window.Title; set => _window.Title = value; }
        public Vivid3D.Draw.Font? CurrentFont { get; set; }
        public Vivid3D.UI.UITheme? CurrentTheme { get; set; }

        /// <summary>Game-chrome (play) theme for this runner's states. Swapped in during Render only.</summary>
        public Vivid3D.UI.UITheme? GamePlayTheme { get; set; }
        public int FPS => _window.FPS;
        public bool UseCustomShellChrome => false;

        public void Close()
        {
            Stop();
        }

        public GameRunner(IStateHost window)
        {
            _window = window;
        }

        /// <summary>
        /// Compile the state files and start running the initial state.
        /// </summary>
        /// <param name="projectDir">The project root directory.</param>
        /// <param name="initialStatePath">Relative path to the initial state .cs file.</param>
        /// <param name="additionalStatePaths">Relative paths to additional state .cs files.</param>
        /// <returns>True if compilation and instantiation succeeded.</returns>
        public bool CompileAndStart(string projectDir, string initialStatePath, List<string> additionalStatePaths)
        {
            Stop();
            _isFirstFrame = true;
            _pendingInitialState = null;
            _intro.Dispose();
            // Same project re-run (path unchanged) still needs a blank register for a fresh session.
            Register.Clear();
            ProjectInfo.CurrentRunMode = RunMode.Playing;
            ProjectInfo.UseProjectGameCursor = true;
            // Default to GUI until we know the state type; GameState switches to Game below.
            Vivid3D.Input.GameInput.SuppressHostCursorGrab = true;
            Vivid3D.Input.GameInput.SetMouseMode(Vivid3D.Input.MouseMode.GUI, this);

            // Open scene may still hold material CPU mirrors (Mode=Editor). Drop them now —
            // GPU images stay; Test Project menus must not inherit multi-GB Working Sets.
            try { Vivid3D.Core.ResourceManager.ReleaseRetainedTextureCpuPixels(); }
            catch { /* ignore */ }

            // Ensure isolated renderer is ready
            if (_renderer == null)
            {
                int w = ClientSize.X > 0 ? ClientSize.X : 800;
                int h = ClientSize.Y > 0 ? ClientSize.Y : 600;
                _renderer = new Draw2D(w, h);
            }

            // Collect all .cs files to compile, deduplicating by normalized relative path
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var filesToCompile = new List<string>();

            string initialFullPath = Path.Combine(projectDir, initialStatePath);
            bool initialExistsVFS = Vivid3D.Core.ResourceManager.LoadVFileData(initialStatePath) != null;
            bool initialExistsDisk = File.Exists(initialFullPath);

            if (!initialExistsVFS && !initialExistsDisk)
            {
                string vfsStatus = Vivid3D.Core.ResourceManager.IsVFSLoaded ? "Loaded" : "Not Loaded";
                StatusMessage = $"Initial state file not found: {initialStatePath}\n(VFS: {vfsStatus}, Disk: {(initialExistsDisk ? "Exists" : "Missing")})";
                return false;
            }

            if (seen.Add(initialStatePath))
                filesToCompile.Add(initialStatePath);

            foreach (var path in additionalStatePaths)
            {
                if (!seen.Add(path))
                    continue;

                string fullPath = Path.Combine(projectDir, path);
                bool existsVFS = Vivid3D.Core.ResourceManager.LoadVFileData(path) != null;
                bool existsDisk = File.Exists(fullPath);

                if (existsVFS || existsDisk)
                    filesToCompile.Add(path);
                else
                    Console.WriteLine($"[GameRunner] Warning: State file not found: {path}");
            }

            // Compile using Roslyn (same approach as ScriptManager)
            _compiledAssembly = CompileFiles(filesToCompile);
            if (_compiledAssembly == null)
            {
                return false;
            }

            _previousScriptAssembly = ScriptManager.Instance.CurrentAssembly;
            ScriptManager.Instance.CurrentAssembly = _compiledAssembly;

            // Find the initial state class
            string initialClassName = Path.GetFileNameWithoutExtension(initialStatePath);
            Type? stateType = FindStateType(_compiledAssembly, initialClassName);
            if (stateType == null)
            {
                StatusMessage = $"Could not find a State class named '{initialClassName}' in the compiled assembly.";
                return false;
            }

            // Ensure isolated renderer is updated to current client size if it was already created
            if (_renderer.ScreenWidth != ClientSize.X || _renderer.ScreenHeight != ClientSize.Y)
            {
                _renderer.Resize(ClientSize.X, ClientSize.Y);
            }

            // Instantiate and start the state
            try
            {
                var state = (State?)Activator.CreateInstance(stateType);
                if (state == null)
                {
                    StatusMessage = $"Failed to instantiate state: {initialClassName}";
                    return false;
                }

                // Sync renderer early so InitState can use it
                GameManager.Renderer = _renderer;
                Vivid3D.Core.GameManager.StateHost = this;

                if (_intro.TryBegin(ProjectSettings.Current.IntroVideoPath, projectDir))
                {
                    _pendingInitialState = state;
                    StatusMessage = "Playing company video (click to skip)";
                    Console.WriteLine($"[GameRunner] Intro video before: {initialClassName}");
                    return true;
                }

                PushState(state);

                // Capture the UI state set by the game's InitState
                this.CurrentFont = Vivid3D.UI.GameUI.CurrentFont;
                this.CurrentTheme = Vivid3D.UI.GameUI.CurrentTheme;

                StatusMessage = $"Running: {initialClassName}";
                Console.WriteLine($"[GameRunner] Started state: {initialClassName}");
                return true;
            }
            catch (Exception ex)
            {
                StatusMessage = $"Error starting state: {ex.Message}";
                Console.WriteLine($"[GameRunner] Error: {ex}");
                return false;
            }
        }

        /// <summary>
        /// Start a Resonance (<c>.rl</c>) initial state. No Roslyn compile: the class is loaded by
        /// <see cref="VirtualEngine.Resonance.ResonanceSession"/> and hosted by <see cref="Vivid3D.World.RlState"/>
        /// or <see cref="Vivid3D.World.RlGameState"/>.
        /// </summary>
        /// <param name="projectDir">The project root directory.</param>
        /// <param name="rlStatePath">Relative path to the initial state .rl file.</param>
        public bool StartResonanceState(string projectDir, string rlStatePath)
        {
            Stop();
            _isFirstFrame = true;
            _pendingInitialState = null;
            _intro.Dispose();
            Register.Clear();
            ProjectInfo.CurrentRunMode = RunMode.Playing;
            ProjectInfo.UseProjectGameCursor = true;
            Vivid3D.Input.GameInput.SuppressHostCursorGrab = true;
            Vivid3D.Input.GameInput.SetMouseMode(Vivid3D.Input.MouseMode.GUI, this);

            try { ResourceManager.ReleaseRetainedTextureCpuPixels(); }
            catch { /* ignore */ }

            // Project C# (ThemeDestiny and the rest) must be loaded before the RL state runs.
            // The editor scanner skips this while a play session is active, so Test Project
            // would otherwise boot a state that calls a type that was never compiled.
            try
            {
                ScriptManager.Instance.Init(projectDir);
                if (!string.IsNullOrEmpty(ScriptManager.Instance.LastCompilationError))
                    Console.WriteLine("[GameRunner] Game script compile: " + ScriptManager.Instance.LastCompilationError);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GameRunner] Game script compile failed: {ex.Message}");
            }

            if (_renderer == null)
            {
                int w = ClientSize.X > 0 ? ClientSize.X : 800;
                int h = ClientSize.Y > 0 ? ClientSize.Y : 600;
                _renderer = new Draw2D(w, h);
            }

            string fullPath = Path.Combine(projectDir, rlStatePath);
            if (!File.Exists(fullPath))
            {
                StatusMessage = $"Initial state file not found: {rlStatePath}";
                return false;
            }

            string className = Path.GetFileNameWithoutExtension(rlStatePath);
            var session = VirtualEngine.Resonance.ResonanceSession.Current;
            session.BindProject(projectDir);
            if (!session.TryLoadScript(fullPath, out string loadError))
            {
                StatusMessage = loadError;
                return false;
            }

            State state;
            if (session.IsRlClassOfKind(className, "GameState"))
                state = new Vivid3D.World.RlGameState(fullPath, className);
            else if (session.IsRlClassOfKind(className, "State"))
                state = new Vivid3D.World.RlState(fullPath, className);
            else
            {
                StatusMessage = $"Could not find a State class named '{className}' in {rlStatePath}.";
                return false;
            }

            if (_renderer.ScreenWidth != ClientSize.X || _renderer.ScreenHeight != ClientSize.Y)
            {
                _renderer.Resize(ClientSize.X, ClientSize.Y);
            }

            try
            {
                GameManager.Renderer = _renderer;
                Vivid3D.Core.GameManager.StateHost = this;

                if (_intro.TryBegin(ProjectSettings.Current.IntroVideoPath, projectDir))
                {
                    _pendingInitialState = state;
                    StatusMessage = "Playing company video (click to skip)";
                    Console.WriteLine($"[GameRunner] Intro video before: {className}");
                    return true;
                }

                // The state's InitState may set the game theme (Destiny). Keep the editor's theme untouched.
                var editorTheme = Vivid3D.UI.GameUI.CurrentTheme;
                var editorPlayTheme = Vivid3D.UI.GameUI.PlayTheme;
                PushState(state);

                this.CurrentFont = Vivid3D.UI.GameUI.CurrentFont;
                this.CurrentTheme = Vivid3D.UI.GameUI.CurrentTheme;
                this.GamePlayTheme = Vivid3D.UI.GameUI.PlayTheme;
                Vivid3D.UI.GameUI.CurrentTheme = editorTheme;
                Vivid3D.UI.GameUI.PlayTheme = editorPlayTheme;

                StatusMessage = $"Running: {className}";
                Console.WriteLine($"[GameRunner] Started Resonance state: {className}");
                return true;
            }
            catch (Exception ex)
            {
                StatusMessage = $"Error starting state: {ex.Message}";
                Console.WriteLine($"[GameRunner] Error: {ex}");
                return false;
            }
        }

        private Assembly? CompileFiles(List<string> files)
        {
            try
            {
                var syntaxTrees = files.Select(file =>
                {
                    string? scriptSource = Vivid3D.Core.ResourceManager.LoadVFileText(file);
                    if (scriptSource == null)
                    {
                        var fullPath = Vivid3D.Core.ResourceManager.GetPath(file);
                        scriptSource = File.Exists(fullPath) ? File.ReadAllText(fullPath) : "";
                    }
                    return Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(
                        scriptSource, path: file);
                }).ToArray();

                string assemblyName = $"GamePreview_{Guid.NewGuid()}";

                var references = new List<Microsoft.CodeAnalysis.MetadataReference>();
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    try
                    {
                        if (assembly.IsDynamic || string.IsNullOrWhiteSpace(assembly.Location))
                            continue;
                        references.Add(Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(assembly.Location));
                    }
                    catch
                    {
                        // Ignore assemblies that throw when fetching location
                    }
                }

                var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
                    assemblyName,
                    syntaxTrees: syntaxTrees,
                    references: references,
                    options: new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(
                        Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));

                using (var ms = new MemoryStream())
                {
                    var result = compilation.Emit(ms);

                    if (!result.Success)
                    {
                        var errors = result.Diagnostics.Where(d =>
                            d.IsWarningAsError || d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);

                        StatusMessage = "Compilation failed:\n";
                        foreach (var diag in errors)
                        {
                            StatusMessage += $"  {diag.GetMessage()}\n";
                            Console.WriteLine($"[GameRunner] {diag.Id}: {diag.GetMessage()}");
                        }
                        return null;
                    }

                    ms.Seek(0, SeekOrigin.Begin);
                    var assembly = Assembly.Load(ms.ToArray());
                    Console.WriteLine($"[GameRunner] Compiled successfully: {assemblyName}");
                    return assembly;
                }
            }
            catch (Exception ex)
            {
                StatusMessage = $"Compilation error: {ex.Message}";
                Console.WriteLine($"[GameRunner] Compile exception: {ex}");
                return null;
            }
        }

        private Type? FindStateType(Assembly assembly, string className)
        {
            return assembly.GetTypes().FirstOrDefault(t =>
                (t.Name == className || t.FullName?.EndsWith("." + className) == true) &&
                typeof(State).IsAssignableFrom(t) &&
                !t.IsAbstract);
        }

        /// <summary>
        /// Find all State types in the compiled assembly (for future Push/Pop support).
        /// </summary>
        public Type? FindCompiledStateType(string className)
        {
            if (_compiledAssembly == null) return null;
            return FindStateType(_compiledAssembly, className);
        }

        private Vector2i _notifiedClientSize;

        public void NotifyClientResize()
        {
            if (ClientSize.X < 1 || ClientSize.Y < 1)
                return;
            if (ClientSize == _notifiedClientSize)
                return;

            _notifiedClientSize = ClientSize;
            GetCurrentState()?.ResizeState(new ResizeEventArgs(ClientSize.X, ClientSize.Y));
        }

        public void PushState(State state)
        {
            state.Window = this;
            _stateStack.Push(state);
            ApplyInputModeForState(state);
            state.InitState();
            _notifiedClientSize = ClientSize;
            StatusMessage = $"Running: {state.GetType().Name}";
        }

        /// <summary>
        /// Logos/menus (plain State) use free-cursor GUI input so preview chrome stays usable.
        /// Playable GameState previews grab the cursor for look (same as S3DEditor play).
        /// </summary>
        private void ApplyInputModeForState(State state)
        {
            bool isGame = state is GameState;
            // Menus/intro: keep editor cursor free so the preview window can be dragged/closed.
            // In-world GameState: allow host grab so MouseDelta drives look like Scene View play.
            Vivid3D.Input.GameInput.SuppressHostCursorGrab = !isGame;
            Vivid3D.Input.GameInput.SetMouseMode(
                isGame ? Vivid3D.Input.MouseMode.Game : Vivid3D.Input.MouseMode.GUI,
                this);

            // Test Project keeps CurrentRunMode=Playing for the whole preview. Menu states
            // must still receive clicks (GameUI otherwise ignores input while Playing).
            if (!isGame)
                state.UI.AllowInputDuringPlay = true;
        }

        public void PopState()
        {
            if (_stateStack.Count > 0)
            {
                var state = _stateStack.Pop();
                state.DestroyState();
            }
        }

        public State? GetCurrentState()
        {
            return _stateStack.Count > 0 ? _stateStack.Peek() : null;
        }

        public void Update(FrameEventArgs args)
        {
            // Always clamp — New Game → SBeginGame loads/bakes mid-frame and the next
            // Update can see a multi-second hitch that tunnels the FPS capsule.
            double dt = Math.Min(Math.Max(args.Time, 0.0), 0.05);
            if (_isFirstFrame)
            {
                dt = 0.016;
                _isFirstFrame = false;
            }

            args = new FrameEventArgs(dt);
            ThemeMusic.Update((float)args.Time);

            if (_intro.IsActive)
            {
                _intro.UpdateFromHost(this);
                if (!_intro.IsActive && _pendingInitialState != null)
                {
                    var pending = _pendingInitialState;
                    _pendingInitialState = null;
                    PushState(pending);
                    CurrentFont = Vivid3D.UI.GameUI.CurrentFont;
                    CurrentTheme = Vivid3D.UI.GameUI.CurrentTheme;
                    StatusMessage = $"Running: {pending.GetType().Name}";
                }

                return;
            }

            GetCurrentState()?.UpdateState(args);
        }

        public void Render(Draw2D renderer)
        {
            // Game UI uses the game's theme for this draw only; the editor's theme is restored after.
            var editorTheme = Vivid3D.UI.GameUI.CurrentTheme;
            var editorPlayTheme = Vivid3D.UI.GameUI.PlayTheme;
            if (CurrentTheme != null)
                Vivid3D.UI.GameUI.CurrentTheme = CurrentTheme;
            if (GamePlayTheme != null)
                Vivid3D.UI.GameUI.PlayTheme = GamePlayTheme;
            try
            {
                RenderCore(renderer);
            }
            finally
            {
                Vivid3D.UI.GameUI.CurrentTheme = editorTheme;
                Vivid3D.UI.GameUI.PlayTheme = editorPlayTheme;
            }
        }

        private void RenderCore(Draw2D renderer)
        {
            GameManager.Renderer = renderer;

            if (_intro.IsActive)
            {
                // Embedded preview (Test Project) already has a frame open on this renderer: drawing into it
                // is enough. Beginning/ending again would skip the Begin and then End the editor's frame.
                bool ownFrame = !ReferenceEquals(Draw2D.Current, renderer);
                if (ownFrame)
                    renderer.Begin();
                // Embedded: fill the preview content rect (ClientSize), not the whole editor surface.
                var introSize = ownFrame
                    ? new Vector2(renderer.ScreenWidth, renderer.ScreenHeight)
                    : new Vector2(Math.Max(1, ClientSize.X), Math.Max(1, ClientSize.Y));
                _intro.Render(renderer, introSize);
                if (ownFrame)
                    renderer.End();
                return;
            }

            var state = GetCurrentState();
            if (state == null)
                return;

            state.RenderState(args: new FrameEventArgs(0));
        }

        public void Stop()
        {
            _intro.Dispose();
            _pendingInitialState = null;
            ThemeMusic.StopImmediate();
            Vivid3D.World.CineAudioTrack.StopAllActive();
            Vivid3D.World.CineVideoTrack.StopAllActive();
            Vivid3D.World.CineScreenColorTrack.StopAllActive();
            Vivid3D.World.CineTextTrack.StopAllActive();
            ProjectInfo.CurrentRunMode = RunMode.Stopped;
            ProjectInfo.UseProjectGameCursor = false;
            Vivid3D.Input.GameInput.SuppressHostCursorGrab = false;
            Vivid3D.Input.GameInput.SetMouseMode(Vivid3D.Input.MouseMode.GUI, _window);
            Vivid3D.Core.GameManager.StateHost = _window;

            if (_previousScriptAssembly != null)
            {
                ScriptManager.Instance.CurrentAssembly = _previousScriptAssembly;
                _previousScriptAssembly = null;
            }

            try
            {
                Vivid3D.Vulkan.VulkanEngine.Context?.SafeDeviceWaitIdle();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GameRunner] GPU wait before stop failed: {ex.Message}");
            }

            while (_stateStack.Count > 0)
            {
                var state = _stateStack.Pop();
                state.DestroyState();
            }

            _renderer?.Dispose();
            _renderer = null;
            _compiledAssembly = null;
            StatusMessage = "Stopped";
            Console.WriteLine("[GameRunner] Stopped");
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
