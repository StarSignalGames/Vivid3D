using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Virtual3D.Core;
using Virtual3D.IO;
using Virtual3D.Scripting;
using Virtual3D.UI;
using OpenTK.Windowing.Desktop;
using OpenTK.Windowing.Common;
using OpenTK.Mathematics;

namespace GamePlayer
{
    internal class Program
    {
        static void ExitWithError(string message)
        {
            Console.WriteLine(message);
            try
            {
                Virtual3D.Input.GameInput.ClipboardString = message;
                Console.WriteLine("(Error text copied to clipboard.)");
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
            catch
            {
                Console.WriteLine("Press Enter to exit...");
                Console.ReadLine();
            }

            Environment.Exit(1);
        }

        [STAThread]
        static void Main(string[] args)
        {
            RuntimeGc.EnableSustainedLowLatency();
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

            try
            {
                ResourceManager.InitEngineVFS(AppDomain.CurrentDomain.BaseDirectory);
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
            MemDiag.Enabled = true;
            MemDiag.ResetSession("GamePlayer.Main");
            Console.WriteLine("[GamePlayer] Mode=Editor (Test Project parity); IsStandaloneGamePlayer=true");

            Console.WriteLine($"[GamePlayer] Setting CurrentProjectPath to: {parentDir}");
            ProjectInfo.CurrentProjectPath = parentDir;
            GameManager.ProjectPath = parentDir;

            // Load branding / pack settings before splash + compile so splash can resolve.
            ProjectSettings.Load(parentDir);
            EngineSettings.Load(parentDir);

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

            int width = Math.Max(320, EngineSettings.Current.ResolutionWidth);
            int height = Math.Max(240, EngineSettings.Current.ResolutionHeight);
            bool fullscreen = EngineSettings.Current.Fullscreen;
            bool sizeFromCli = false;
            bool fullscreenFromCli = false;

            for (int i = 0; i < args.Length; i++)
            {
                if (args[i].Equals("-width", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    if (int.TryParse(args[i + 1], out int w) && w >= 320)
                    {
                        width = w;
                        sizeFromCli = true;
                    }
                }
                else if (args[i].Equals("-height", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    if (int.TryParse(args[i + 1], out int h) && h >= 240)
                    {
                        height = h;
                        sizeFromCli = true;
                    }
                }
                else if (args[i].Equals("-fullscreen", StringComparison.OrdinalIgnoreCase))
                {
                    fullscreen = true;
                    fullscreenFromCli = true;
                }
                else if (args[i].Equals("-windowed", StringComparison.OrdinalIgnoreCase))
                {
                    fullscreen = false;
                    fullscreenFromCli = true;
                }
            }

            if (sizeFromCli)
                EngineSettings.Current.SetResolution(width, height);
            if (fullscreenFromCli && EngineSettings.Current.Fullscreen != fullscreen)
                EngineSettings.Current.Fullscreen = fullscreen;

            string? splashPath = ProjectBuildBranding.ResolveSplashAbsolutePath(parentDir);
            byte[]? splashBytes = splashPath == null
                ? ProjectBuildBranding.TryLoadSplashImageBytes(parentDir)
                : null;
            bool bootWithSplash = !string.IsNullOrEmpty(splashPath) || splashBytes != null;
            int createWidth = bootWithSplash ? 960 : width;
            int createHeight = bootWithSplash ? 540 : height;

            string windowTitle = ProjectBuildBranding.ResolveProductDisplayName(parentDir);
            Console.WriteLine(
                $"[GamePlayer] Window: {createWidth}x{createHeight} (splash={bootWithSplash}), target={width}x{height}, fullscreen={fullscreen}, Title={windowTitle}");

            var gameWindowSettings = GameWindowSettings.Default;
            var nativeWindowSettings = new NativeWindowSettings()
            {
                ClientSize = new Vector2i(createWidth, createHeight),
                Title = windowTitle,
                WindowState = bootWithSplash ? WindowState.Normal : (fullscreen ? WindowState.Fullscreen : WindowState.Normal),
                WindowBorder = bootWithSplash ? WindowBorder.Hidden : (fullscreen ? WindowBorder.Hidden : WindowBorder.Resizable),
                TransparentFramebuffer = false,
                APIVersion = new Version(0, 0),
                API = ContextAPI.NoAPI,
                Flags = ContextFlags.ForwardCompatible,
                NumberOfSamples = 0,
                StencilBits = 8,
            };

            var osIcon = ProjectBuildBranding.TryLoadOsWindowIcon(
                ProjectBuildBranding.ResolveIconSourceAbsolutePath(parentDir));
            if (osIcon != null)
                nativeWindowSettings.Icon = osIcon;

            gameWindowSettings.UpdateFrequency = 0;
            using (var window = new GamePlayerWindow(
                       gameWindowSettings,
                       nativeWindowSettings,
                       parentDir,
                       initialStatePath,
                       listedStates,
                       width,
                       height,
                       fullscreen,
                       bootWithSplash))
            {
                window.Run();
            }
        }
    }
}
