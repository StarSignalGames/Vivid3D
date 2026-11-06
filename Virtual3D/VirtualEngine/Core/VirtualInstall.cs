using System;
using System.IO;

namespace Virtual3D.Core
{
    public enum VirtualInstallRuntimeMode
    {
        /// <summary>Visual Studio / dotnet build output; uses local templates and editor discovery.</summary>
        Development,

        /// <summary>Exe running from the installed layout under V3D_Path.</summary>
        Installed,

        /// <summary>Self-contained Virtual3DInstaller; uses only embedded exe resources.</summary>
        Installer,
    }

    public static class VirtualInstall
    {
        public const string InstallPathEnvironmentVariable = "V3D_Path";
        public const string PublisherFolderName = "Star Signal Games";
        public const string ProductFolderName = "Virtual3D";

        private static string _installPath = string.Empty;
        private static bool _initialized;

        public static VirtualInstallRuntimeMode RuntimeMode { get; private set; } =
            VirtualInstallRuntimeMode.Development;

        public static bool IsInstalledRuntime =>
            RuntimeMode == VirtualInstallRuntimeMode.Installed;

        public static bool IsDevelopmentRuntime =>
            RuntimeMode == VirtualInstallRuntimeMode.Development;

        public static bool IsInstallerRuntime =>
            RuntimeMode == VirtualInstallRuntimeMode.Installer;

        /// <summary>
        /// Root Virtual3D install directory resolved from the V3D_Path environment variable.
        /// </summary>
        public static string InstallPath => _installPath;

        /// <summary>
        /// Installed sample projects directory: InstallPath/Sample Projects/
        /// </summary>
        public static string SampleProjectsPath =>
            string.IsNullOrEmpty(_installPath)
                ? string.Empty
                : Path.Combine(_installPath, "Sample Projects");

        /// <summary>
        /// Installed Virtual3D editor directory: InstallPath/Virtual3D/
        /// </summary>
        public static string Virtual3DPath =>
            string.IsNullOrEmpty(_installPath)
                ? string.Empty
                : Path.Combine(_installPath, "Virtual3D");

        /// <summary>
        /// Resolves the installed editor executable under <see cref="Virtual3DPath"/>, when present.
        /// </summary>
        public static bool TryGetInstalledEditorPath(out string editorPath)
        {
            editorPath = string.Empty;
            if (string.IsNullOrEmpty(Virtual3DPath))
                return false;

            string[] candidates =
            {
                Path.Combine(Virtual3DPath, "VirtualEditor.exe"),
                Path.Combine(Virtual3DPath, "Virtual3D.exe")
            };

            foreach (string candidate in candidates)
            {
                if (!File.Exists(candidate))
                    continue;

                editorPath = candidate;
                return true;
            }

            return false;
        }

        /// <summary>InstallPath/GamePlayer/ prebuilt standalone player binaries.</summary>
        public static string GamePlayerPath =>
            string.IsNullOrEmpty(_installPath)
                ? string.Empty
                : Path.Combine(_installPath, "GamePlayer");

        /// <summary>InstallPath/Settings/ prebuilt settings app binaries.</summary>
        public static string SettingsPath =>
            string.IsNullOrEmpty(_installPath)
                ? string.Empty
                : Path.Combine(_installPath, "Settings");

        /// <summary>InstallPath/StartPlayer/ prebuilt launcher binaries.</summary>
        public static string StartPlayerPath =>
            string.IsNullOrEmpty(_installPath)
                ? string.Empty
                : Path.Combine(_installPath, "StartPlayer");

        public static bool TryGetGamePlayerBinPath(out string binPath) =>
            TryGetInstallBinDirectory(GamePlayerPath, out binPath);

        public static bool TryGetSettingsBinPath(out string binPath) =>
            TryGetInstallBinDirectory(SettingsPath, out binPath);

        public static bool TryGetStartPlayerExePath(out string exePath)
        {
            exePath = string.Empty;
            if (string.IsNullOrEmpty(StartPlayerPath))
                return false;

            string direct = Path.Combine(StartPlayerPath, "StartPlayer.exe");
            if (File.Exists(direct))
            {
                exePath = direct;
                return true;
            }

            return false;
        }

        private static bool TryGetInstallBinDirectory(string directory, out string binPath)
        {
            binPath = directory;
            return !string.IsNullOrEmpty(directory) && Directory.Exists(directory);
        }

        public static string ResolveGamePlayerBinPath(string editorBaseDir)
        {
            if (IsInstallerRuntime)
            {
                throw new InvalidOperationException(
                    "ResolveGamePlayerBinPath is not available in Installer runtime mode.");
            }

            if (IsInstalledRuntime)
            {
                if (!TryGetGamePlayerBinPath(out string installPath))
                {
                    throw new DirectoryNotFoundException(
                        $"Create Build failed: GamePlayer install folder not found at {GamePlayerPath}");
                }

                return installPath;
            }

            string devPath = Path.Combine(editorBaseDir, "templates", "GamePlayer");
            if (!Directory.Exists(devPath))
            {
                throw new DirectoryNotFoundException(
                    $"Create Build failed: local GamePlayer template not found at {devPath}. Build the solution first.");
            }

            return devPath;
        }

        public static string ResolveSettingsBinPath(string editorBaseDir)
        {
            if (IsInstallerRuntime)
            {
                throw new InvalidOperationException(
                    "ResolveSettingsBinPath is not available in Installer runtime mode.");
            }

            if (IsInstalledRuntime)
            {
                if (!TryGetSettingsBinPath(out string installPath))
                {
                    throw new DirectoryNotFoundException(
                        $"Create Build failed: Settings install folder not found at {SettingsPath}");
                }

                return installPath;
            }

            string devPath = Path.Combine(editorBaseDir, "templates", "Settings");
            if (!Directory.Exists(devPath))
            {
                throw new DirectoryNotFoundException(
                    $"Create Build failed: local Settings template not found at {devPath}. Build the solution first.");
            }

            return devPath;
        }

        public static string ResolveStartPlayerExePath(string editorBaseDir)
        {
            if (IsInstallerRuntime)
            {
                throw new InvalidOperationException(
                    "ResolveStartPlayerExePath is not available in Installer runtime mode.");
            }

            if (IsInstalledRuntime)
            {
                if (!TryGetStartPlayerExePath(out string installExe))
                {
                    throw new FileNotFoundException(
                        $"Create Build failed: StartPlayer.exe not found at {Path.Combine(StartPlayerPath, "StartPlayer.exe")}");
                }

                return installExe;
            }

            string devExe = Path.Combine(editorBaseDir, "templates", "StartPlayer", "StartPlayer.exe");
            if (File.Exists(devExe))
                return devExe;

            throw new FileNotFoundException(
                $"Create Build failed: local StartPlayer.exe not found at {devExe}. Build StartPlayer first.");
        }

        public static bool TryResolveInstalledEditorPath(out string editorPath)
        {
            editorPath = string.Empty;
            if (!IsInstalledRuntime)
                return false;

            return TryGetInstalledEditorPath(out editorPath);
        }

        /// <summary>
        /// Sample projects root: install folder when running as an installed exe; empty in dev/installer.
        /// </summary>
        public static string ResolveSampleProjectsPath()
        {
            if (!IsInstalledRuntime)
                return string.Empty;

            return SampleProjectsPath;
        }

        /// <summary>
        /// Per-user LocalAppData root: %LocalAppData%\Star Signal Games\Virtual3D\
        /// </summary>
        public static string ResolveLocalAppDataRoot() =>
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                PublisherFolderName,
                ProductFolderName);

        /// <summary>
        /// Maps a path that would be written under Program Files / Windows into a mirror under
        /// <see cref="ResolveLocalAppDataRoot"/>\WritableFiles\. Writable projects are unchanged.
        /// </summary>
        public static string ResolveWritableFilePath(string intendedPath)
        {
            if (string.IsNullOrWhiteSpace(intendedPath))
                return intendedPath;

            string full;
            try
            {
                full = Path.GetFullPath(intendedPath);
            }
            catch
            {
                return intendedPath;
            }

            if (!IsPathUnderProtectedInstall(full))
                return full;

            string root = Path.GetPathRoot(full) ?? string.Empty;
            string relative = string.IsNullOrEmpty(root) ? full : full.Substring(root.Length);
            string driveKey = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Replace(":", "", StringComparison.Ordinal);
            if (string.IsNullOrWhiteSpace(driveKey))
                driveKey = "_";

            string mirror = Path.Combine(ResolveLocalAppDataRoot(), "WritableFiles", driveKey, relative);
            string? dir = Path.GetDirectoryName(mirror);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            return mirror;
        }

        /// <summary>
        /// Project <c>data/</c> folder used for content packs. Under Program Files this is mirrored
        /// to LocalAppData so packing does not require elevation.
        /// </summary>
        public static string ResolveProjectDataDirectory(string projectPath)
        {
            if (string.IsNullOrWhiteSpace(projectPath))
                return projectPath;

            string localData = Path.Combine(projectPath, "data");
            return ResolveWritableFilePath(localData);
        }

        /// <summary>
        /// Writable cache folder. Dev builds keep caches next to the exe; installed / Program Files
        /// layouts use LocalAppData so CreateDirectory does not fail under UAC.
        /// </summary>
        public static string ResolveWritableCacheDirectory(string cacheFolderName)
        {
            if (string.IsNullOrWhiteSpace(cacheFolderName))
                throw new ArgumentException("Cache folder name is required.", nameof(cacheFolderName));

            string localApp = Path.Combine(ResolveLocalAppDataRoot(), cacheFolderName);

            if (IsInstalledRuntime || IsInstallerRuntime || IsProtectedInstallDirectory(AppContext.BaseDirectory))
            {
                Directory.CreateDirectory(localApp);
                return localApp;
            }

            string besideExe = Path.Combine(AppContext.BaseDirectory, cacheFolderName);
            try
            {
                Directory.CreateDirectory(besideExe);
                return besideExe;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                Console.WriteLine(
                    $"[VirtualInstall] Cannot write '{besideExe}' ({ex.Message}); using '{localApp}'.");
                Directory.CreateDirectory(localApp);
                return localApp;
            }
        }

        /// <summary>
        /// True when <paramref name="path"/> is under Program Files / Windows (read-only for normal users).
        /// </summary>
        public static bool IsPathUnderProtectedInstall(string? path) =>
            IsProtectedInstallDirectory(path ?? string.Empty);

        private static bool IsProtectedInstallDirectory(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory))
                return false;

            string full;
            try
            {
                // Accept either a directory or a file path under Program Files.
                full = File.Exists(directory)
                    ? NormalizeDirectory(Path.GetDirectoryName(directory) ?? directory)
                    : NormalizeDirectory(directory);
            }
            catch
            {
                return false;
            }

            return IsUnderSpecialFolder(full, Environment.SpecialFolder.ProgramFiles)
                || IsUnderSpecialFolder(full, Environment.SpecialFolder.ProgramFilesX86)
                || IsUnderSpecialFolder(full, Environment.SpecialFolder.Windows);
        }

        private static bool IsUnderSpecialFolder(string fullDir, Environment.SpecialFolder folder)
        {
            string root = Environment.GetFolderPath(folder);
            if (string.IsNullOrWhiteSpace(root))
                return false;

            string normalizedRoot = NormalizeDirectory(root);
            return fullDir.Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase)
                || fullDir.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Resolves <see cref="InstallPath"/> from process, user, and machine environment scopes.
        /// Auto-detects Development vs Installed from the exe location.
        /// </summary>
        public static void Initialize()
        {
            InitializeCore(VirtualInstallRuntimeMode.Development, autoDetectInstalled: true);
        }

        /// <summary>
        /// Installer-only bootstrap. Uses embedded exe resources and does not follow dev/installed layout rules.
        /// </summary>
        public static void InitializeAsInstaller()
        {
            InitializeCore(VirtualInstallRuntimeMode.Installer, autoDetectInstalled: false);
        }

        private static void InitializeCore(VirtualInstallRuntimeMode defaultMode, bool autoDetectInstalled)
        {
            if (_initialized)
                return;

            _initialized = true;
            _installPath = ResolveInstallPathFromEnvironment();

            if (autoDetectInstalled && DetectInstalledRuntime())
                RuntimeMode = VirtualInstallRuntimeMode.Installed;
            else
                RuntimeMode = defaultMode;

            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[VirtualInstall] RuntimeMode={RuntimeMode}");
        }

        private static bool DetectInstalledRuntime()
        {
            if (string.IsNullOrEmpty(_installPath))
                return false;

            string baseDir = NormalizeDirectory(AppDomain.CurrentDomain.BaseDirectory);
            string installRoot = NormalizeDirectory(_installPath);
            return baseDir.StartsWith(installRoot, StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeDirectory(string path) =>
            Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        private static string ResolveInstallPathFromEnvironment()
        {
            string? raw = ReadEnvironmentVariable(InstallPathEnvironmentVariable);
            if (string.IsNullOrWhiteSpace(raw))
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[VirtualInstall] {InstallPathEnvironmentVariable} is not set.");
                return string.Empty;
            }

            try
            {
                string resolved = Path.GetFullPath(raw.Trim().Trim('"'));
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[VirtualInstall] InstallPath={resolved} (from {InstallPathEnvironmentVariable})");
                return resolved;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[VirtualInstall] Invalid {InstallPathEnvironmentVariable} value '{raw}': {ex.Message}");
                return string.Empty;
            }
        }

        private static string? ReadEnvironmentVariable(string name)
        {
            string? value = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrWhiteSpace(value))
                return value;

            value = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User);
            if (!string.IsNullOrWhiteSpace(value))
                return value;

            return Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.Machine);
        }
    }
}
