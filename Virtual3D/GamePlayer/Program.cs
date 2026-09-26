using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using Virtual3D.Core;
using Virtual3D.IO;
using Virtual3D.States;
using Virtual3D.Scripting;
using Virtual3D.UI;
using OpenTK.Windowing.Desktop;
using OpenTK.Windowing.Common;
using OpenTK.Mathematics;

namespace GamePlayer
{
    public class GamePlayerWindow : LightWindow
    {
        private Type _initialStateType;

        public GamePlayerWindow(GameWindowSettings gameWindowSettings, NativeWindowSettings nativeWindowSettings, Type initialStateType)
            : base(gameWindowSettings, nativeWindowSettings)
        {
            _initialStateType = initialStateType;
        }

        protected override void OnLoad()
        {
            // 1. Initialize Audio
            try
            {
                Virtual3D.Audio.GameAudio.InitAudio();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Audio] Failed to initialize audio early: {ex.Message}");
            }

            // 2. Call base OnLoad (Initializes Vulkan engine)
            base.OnLoad();

            // 3. Setup global state host and renderer early
            Virtual3D.Core.GameManager.StateHost = this;
            Virtual3D.Core.GameManager.Initialize(ClientSize.X, ClientSize.Y);

            // 4. Instantiate and push the initial state
            try
            {
                Console.WriteLine($"[GamePlayer] Instantiating initial state: {_initialStateType.Name}");
                var stateInstance = (State?)Activator.CreateInstance(_initialStateType);
                if (stateInstance != null)
                {
                    PushState(stateInstance);
                }
                else
                {
                    Console.WriteLine($"[GamePlayer] ERROR: Failed to instantiate initial state type {_initialStateType.Name}");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GamePlayer] ERROR during state instantiation: {ex.Message}\n{ex.StackTrace}");
            }
        }

        protected override void OnResize(ResizeEventArgs e)
        {
            base.OnResize(e);
            Virtual3D.Core.GameManager.Renderer?.Resize(ClientSize.X, ClientSize.Y);
            Virtual3D.Core.GameManager.ScreenSize = new Vector2(ClientSize.X, ClientSize.Y);
        }
    }

    internal class Program
    {
        static void ExitWithError(string message)
        {
            Console.WriteLine(message);
            Console.WriteLine("Press Enter to exit...");
            Console.ReadLine();
            Environment.Exit(1);
        }

        [STAThread]
        static void Main(string[] args)
        {
            Console.WriteLine("Starting GamePlayer...");

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string? parentDir = Directory.GetParent(baseDir.TrimEnd('\\', '/'))?.FullName;
            if (string.IsNullOrEmpty(parentDir))
            {
                ExitWithError("[GamePlayer] ERROR: Could not determine parent directory of bin/");
            }

            string contentKeyPath = Path.Combine(parentDir, "data", ContentKeyStore.ProjectContentKeyFileName);
            if (ContentKeyStore.TryLoadProjectContentKeyFile(contentKeyPath, out byte[]? fileKey) && fileKey != null)
            {
                ContentKeyStore.SetProjectContentKey(fileKey);
                ProjectInfo.UseShippedEnginePack = true;
                Console.WriteLine("[GamePlayer] Loaded project content key from game/data.");
            }
            else if (EmbeddedProjectContentKey.HasKey)
            {
                ContentKeyStore.SetProjectContentKey(EmbeddedProjectContentKey.GetKey());
                ProjectInfo.UseShippedEnginePack = true;
                Console.WriteLine("[GamePlayer] Loaded embedded project content key.");
            }

            // Initialize Engine VFS fallback
            try
            {
                Virtual3D.Core.ResourceManager.InitEngineVFS(AppDomain.CurrentDomain.BaseDirectory);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GamePlayer] Failed to load Engine VFS: {ex.Message}");
            }

            // Match Test Project lighting: GameRunner keeps Mode=Editor. Standalone present
            // uses IsStandaloneGamePlayer (swapchain UI chain) — not Mode.Game render forks.
            ProjectInfo.IsStandaloneGamePlayer = true;
            ProjectInfo.Mode = EngineMode.Editor;
            ProjectInfo.CurrentRunMode = RunMode.Playing;
            Virtual3D.Vulkan.VulkanSwapchain.PreferUncappedPresent = true;
            // Do not ApplyGameBuildDefaults — Test Project never does (Mode stays Editor).
            MemDiag.Enabled = true;
            MemDiag.ResetSession("GamePlayer.Main");
            Console.WriteLine("[GamePlayer] Mode=Editor (Test Project parity); IsStandaloneGamePlayer=true");

            Console.WriteLine($"[GamePlayer] Setting CurrentProjectPath to: {parentDir}");
            ProjectInfo.CurrentProjectPath = parentDir;
            GameManager.ProjectPath = parentDir;

            // GamePlayer has no editor chrome fonts — seed CurrentFont from menufont so
            // loading UI / progress % still draw if PlayFont was cleared between states.
            try
            {
                if (GameUI.CurrentFont == null)
                {
                    GameUI.CurrentFont = ResourceManager.LoadFont("game/UI/menufont.ttf", 24)
                        ?? ResourceManager.LoadFont("game/UI/gamefont.ttf", 24);
                    if (GameUI.CurrentFont != null)
                        Console.WriteLine("[GamePlayer] Seeded CurrentFont from game UI font.");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GamePlayer] Warning: could not seed CurrentFont: {ex.Message}");
            }

            // Read game.info to find launch states (initial + additional)
            string gameInfoPath = Path.Combine(parentDir, "game.info");
            var listedStates = new List<string>();

            byte[]? infoData = ResourceManager.LoadVFileData("game.info");
            if (infoData != null)
            {
                using var ms = new MemoryStream(infoData);
                using var reader = new StreamReader(ms);
                while (reader.ReadLine() is { } line)
                {
                    string trimmed = line.Trim();
                    if (!string.IsNullOrWhiteSpace(trimmed))
                        listedStates.Add(trimmed.Replace('\\', '/'));
                }
            }

            if (listedStates.Count == 0 && File.Exists(gameInfoPath))
            {
                listedStates.AddRange(
                    File.ReadAllLines(gameInfoPath)
                        .Select(line => line.Trim().Replace('\\', '/'))
                        .Where(line => !string.IsNullOrWhiteSpace(line)));
            }

            if (listedStates.Count == 0)
            {
                ExitWithError("[GamePlayer] ERROR: Could not read initial state from game.info");
            }

            string initialStatePath = listedStates[0];
            Console.WriteLine($"[GamePlayer] Initial state from game.info: {initialStatePath}");

            // 4. Discover C# files to compile
            var compileList = ScriptManager.CollectGameCompileFiles(parentDir, initialStatePath, listedStates);

            // Add VFS-only .cs scripts (non-state helpers), but filter unlisted States
            var listedSet = new HashSet<string>(listedStates, StringComparer.OrdinalIgnoreCase);
            foreach (string vfsFile in ResourceManager.GetVfsFiles(""))
            {
                if (!vfsFile.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                    continue;
                string nf = vfsFile.Replace('\\', '/');
                if (!ScriptManager.ShouldCompileGameScript(nf))
                    continue;
                bool isState = nf.StartsWith("States/", StringComparison.OrdinalIgnoreCase)
                    || nf.Contains("/States/", StringComparison.OrdinalIgnoreCase);
                if (isState && !listedSet.Contains(nf))
                    continue;
                if (!compileList.Contains(nf))
                    compileList.Add(nf);
            }

            // 5. Compile state files
            Console.WriteLine($"[GamePlayer] Compiling {compileList.Count} source files...");
            var compiledAssembly = CompileFiles(compileList);
            if (compiledAssembly == null)
            {
                ExitWithError("[GamePlayer] ERROR: Compilation failed!");
            }

            // 6. Hook compiled assembly into ScriptManager
            ScriptManager.Instance.CurrentAssembly = compiledAssembly;

            // 7. Find initial state class type
            string initialClassName = Path.GetFileNameWithoutExtension(initialStatePath);
            Type? stateType = FindStateType(compiledAssembly, initialClassName);
            if (stateType == null)
            {
                ExitWithError($"[GamePlayer] ERROR: Could not find State class '{initialClassName}' in compiled assembly.");
            }

            // 8. Launch window with parsed/default settings
            int width = 1920;
            int height = 1080;
            bool fullscreen = true;

            for (int i = 0; i < args.Length; i++)
            {
                if (args[i].Equals("-width", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    int.TryParse(args[i + 1], out width);
                }
                else if (args[i].Equals("-height", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    int.TryParse(args[i + 1], out height);
                }
                else if (args[i].Equals("-fullscreen", StringComparison.OrdinalIgnoreCase))
                {
                    fullscreen = true;
                }
                else if (args[i].Equals("-windowed", StringComparison.OrdinalIgnoreCase))
                {
                    fullscreen = false;
                }
            }

            Console.WriteLine($"[GamePlayer] Creating window with settings: Size={width}x{height}, Fullscreen={fullscreen}");

            var gameWindowSettings = GameWindowSettings.Default;
            var nativeWindowSettings = new NativeWindowSettings()
            {
                ClientSize = new Vector2i(width, height),
                Title = ProductInfo.Title,
                WindowState = fullscreen ? WindowState.Fullscreen : WindowState.Normal,
                WindowBorder = fullscreen ? WindowBorder.Hidden : WindowBorder.Resizable,
                TransparentFramebuffer = false,
                APIVersion = new Version(0, 0), // Disable OpenGL context, run Vulkan
                API = ContextAPI.NoAPI,
                Flags = ContextFlags.ForwardCompatible,
                NumberOfSamples = 0,
                StencilBits = 8,
            };

            gameWindowSettings.UpdateFrequency = 0;
            using (var window = new GamePlayerWindow(gameWindowSettings, nativeWindowSettings, stateType))
            {
                window.Run();
            }
        }

        private static readonly HashSet<string> LegacyEngineAssemblyNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "VirtualEngine",
            "LightFolds"
        };

        private static bool ShouldSkipRoslynReference(string assemblyPath, string binDir)
        {
            try
            {
                string? assemblyName = System.Reflection.AssemblyName.GetAssemblyName(assemblyPath).Name;
                if (string.IsNullOrEmpty(assemblyName) || !LegacyEngineAssemblyNames.Contains(assemblyName))
                    return false;

                return File.Exists(Path.Combine(binDir, "Virtual3D.dll"));
            }
            catch
            {
                return false;
            }
        }

        private static Assembly? CompileFiles(List<string> files)
        {
            try
            {
                var syntaxTrees = files.Select(file =>
                {
                    string? scriptSource = Virtual3D.Core.ResourceManager.LoadVFileText(file);
                    if (scriptSource == null)
                    {
                        var fullPath = Virtual3D.Core.ResourceManager.GetPath(file);
                        scriptSource = File.Exists(fullPath) ? File.ReadAllText(fullPath) : "";
                    }
                    return Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(scriptSource, path: file);
                }).ToArray();

                string assemblyName = $"GameStandalone_{Guid.NewGuid()}";

                 var references = new List<Microsoft.CodeAnalysis.MetadataReference>();
                 var loadedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                 // 1. Add currently loaded assemblies
                 string binDir = AppDomain.CurrentDomain.BaseDirectory;
                 foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                 {
                     try
                     {
                         if (assembly.IsDynamic || string.IsNullOrWhiteSpace(assembly.Location))
                             continue;
                         if (ShouldSkipRoslynReference(assembly.Location, binDir))
                             continue;
                         references.Add(Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(assembly.Location));
                         loadedPaths.Add(assembly.Location);
                     }
                     catch { }
                 }

                 // 2. Add all DLLs from the application directory (dependencies)
                 if (Directory.Exists(binDir))
                 {
                     foreach (string dllFile in Directory.GetFiles(binDir, "*.dll"))
                     {
                         try
                         {
                             if (!loadedPaths.Contains(dllFile) && !ShouldSkipRoslynReference(dllFile, binDir))
                             {
                                 System.Reflection.AssemblyName.GetAssemblyName(dllFile);
                                 references.Add(Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(dllFile));
                                 loadedPaths.Add(dllFile);
                             }
                         }
                         catch (BadImageFormatException) { }
                         catch (Exception) { }
                     }
                 }

                 // 3. Add system runtime assemblies from runtime directory
                 string runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location) ?? "";
                 if (!string.IsNullOrEmpty(runtimeDir) && Directory.Exists(runtimeDir))
                 {
                     foreach (string dllFile in Directory.GetFiles(runtimeDir, "*.dll"))
                     {
                         try
                         {
                             if (!loadedPaths.Contains(dllFile))
                             {
                                 System.Reflection.AssemblyName.GetAssemblyName(dllFile);
                                 references.Add(Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(dllFile));
                                 loadedPaths.Add(dllFile);
                             }
                         }
                         catch (BadImageFormatException) { }
                         catch (Exception) { }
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
                        var errors = result.Diagnostics.Where(d => d.IsWarningAsError || d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
                        Console.WriteLine("[GamePlayer] Roslyn compile error:");
                        foreach (var diag in errors)
                        {
                            Console.WriteLine($"  {diag.GetMessage()}");
                        }
                        return null;
                    }

                    ms.Seek(0, SeekOrigin.Begin);
                    return Assembly.Load(ms.ToArray());
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GamePlayer] Roslyn compilation exception: {ex.Message}");
                return null;
            }
        }

        private static Type? FindStateType(Assembly assembly, string className)
        {
            return assembly.GetTypes().FirstOrDefault(t =>
                (t.Name == className || t.FullName?.EndsWith("." + className) == true) &&
                typeof(State).IsAssignableFrom(t) &&
                !t.IsAbstract);
        }
    }
}
