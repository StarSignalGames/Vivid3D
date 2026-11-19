namespace Vivid3D.Core
{
    public enum EngineMode
    {
        Game,
        Editor
    }

    public enum RunMode
    {
        Stopped,
        Playing,
        Paused
    }

    public static class ProjectInfo
    {
        // No Windows-only default — hub / CLI / editor_config set a real path.
        private static string _currentProjectPath = "";

        /// <summary>
        /// The root directory of the currently loaded game project.
        /// Changing this automatically triggers engine-wide VFS mounting
        /// and clears the global <see cref="Register"/> (fresh project = blank flags).
        /// </summary>
        public static string CurrentProjectPath 
        { 
            get => _currentProjectPath;
            set 
            {
                if (string.Equals(_currentProjectPath, value, StringComparison.OrdinalIgnoreCase))
                    return;
                _currentProjectPath = value;
                Register.Clear();
                StoryState.Clear();
                ResourceManager.InitVFS(value);
                ProjectSettings.Load(value);
                Profiler.ConfigureLogFiles(
                    Profiler.LogDirectoryOverride,
                    Profiler.LatestLogFileName,
                    Profiler.HistoryLogFileName);
            }
        }
        
        /// <summary>
        /// The current mode the engine is running in.
        /// </summary>
        public static EngineMode Mode { get; set; } = EngineMode.Game;

        /// <summary>
        /// True for Create Build / GamePlayer.exe. Keeps swapchain present + UI chaining on the
        /// standalone path while <see cref="Mode"/> can stay <see cref="EngineMode.Editor"/> so
        /// lighting matches Test Project (GameRunner never sets Mode=Game).
        /// </summary>
        public static bool IsStandaloneGamePlayer { get; set; }

        /// <summary>
        /// Test Project preview session: enable project <c>Game Cursor</c> branding inside the preview.
        /// Cleared when the preview stops. Standalone builds use <see cref="IsStandaloneGamePlayer"/> instead.
        /// </summary>
        public static bool UseProjectGameCursor { get; set; }

        /// <summary>
        /// The current run mode of the game logic.
        /// </summary>
        public static RunMode CurrentRunMode { get; set; } = RunMode.Stopped;

        /// <summary>True while the scene is in a Play session (playing or paused).</summary>
        public static bool IsPlaySession =>
            CurrentRunMode == RunMode.Playing || CurrentRunMode == RunMode.Paused;

        /// <summary>
        /// When true (standalone export with embedded content key), engine.content is preferred
        /// over the local development shader tree.
        /// </summary>
        public static bool UseShippedEnginePack { get; set; }

        /// <summary>True when <paramref name="projectPath"/> contains a <c>project.info</c> file.</summary>
        public static bool HasProjectInfo(string? projectPath)
        {
            if (string.IsNullOrWhiteSpace(projectPath) || !Directory.Exists(projectPath))
                return false;
            return File.Exists(Path.Combine(projectPath, "project.info"));
        }

        /// <summary>
        /// Creates a minimal <c>project.info</c> when missing. Prefers an existing States entry for line 1.
        /// </summary>
        /// <returns>True if the file exists after the call (created or already present).</returns>
        public static bool EnsureProjectInfo(string? projectPath)
        {
            if (string.IsNullOrWhiteSpace(projectPath) || !Directory.Exists(projectPath))
                return false;

            string infoPath = Path.Combine(projectPath, "project.info");
            if (File.Exists(infoPath))
                return true;

            try
            {
                File.WriteAllText(infoPath, GuessInitialStateLine(projectPath));
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ProjectInfo] Failed to create project.info at {infoPath}: {ex.Message}");
                return false;
            }
        }

        private static string GuessInitialStateLine(string projectPath)
        {
            string gameMain = Path.Combine(projectPath, "States", "GameMain.cs");
            if (File.Exists(gameMain))
                return "States/GameMain.cs\n";

            string statesDir = Path.Combine(projectPath, "States");
            if (Directory.Exists(statesDir))
            {
                try
                {
                    string? first = Directory.EnumerateFiles(statesDir, "*.cs", SearchOption.TopDirectoryOnly)
                        .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                        .FirstOrDefault();
                    if (!string.IsNullOrEmpty(first))
                        return "States/" + Path.GetFileName(first) + "\n";
                }
                catch { /* fall through */ }
            }

            return "\n";
        }
    }
}
