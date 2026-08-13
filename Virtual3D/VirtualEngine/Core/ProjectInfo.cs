namespace Virtual3D.Core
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
        private static string _currentProjectPath = @"C:\GameProjects\YProject";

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
                ResourceManager.InitVFS(value);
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
    }
}
