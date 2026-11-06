using System;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using Virtual3D.UI;
using Virtual3D.World;

namespace Virtual3D.Core
{
    /// <summary>
    /// Project-wide settings (packed with the game). Stored as <c>project.settings.json</c>
    /// beside <c>project.info</c>. Edit via Tools → Project Settings.
    /// </summary>
    public sealed class ProjectSettings
    {
        public const string FileName = "project.settings.json";

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        private static bool _suppressNotify;
        private string? _gameGlobalClass;
        private string? _splashImagePath;
        private string? _buildIconPath;
        private bool _embedBuildIcon = true;
        private string? _productDisplayName;
        private string? _introVideoPath;
        private string? _gameCursorPath;
        private bool _compressBuild = true;
        private bool _encryptBuild = true;
        private string? _lastBuildFolder;
        private string? _loadedProjectPath;

        /// <summary>Mutable singleton for the Properties editor.</summary>
        public static ProjectSettings Current { get; } = new();

        /// <summary>
        /// Script class deriving from <see cref="GameGlobal"/> (e.g. Player).
        /// Empty = no game-wide session object.
        /// </summary>
        [ShowInEditor]
        [ClassReference(typeof(GameGlobal))]
        [Category("Session")]
        [DisplayName("Game Global")]
        [Description("Project script class (GameGlobal) created once per play session. Survives scene loads.")]
        public string? GameGlobalClass
        {
            get => _gameGlobalClass;
            set
            {
                string? v = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
                if (string.Equals(_gameGlobalClass, v, StringComparison.Ordinal))
                    return;
                _gameGlobalClass = v;
                if (_suppressNotify)
                    return;
                Save();
            }
        }

        /// <summary>Project-relative path to splash PNG (optional). Default lookup: game/UI/splash.png.</summary>
        [ShowInEditor]
        [Category("Branding")]
        [DisplayName("Splash Image")]
        [Description("Shown while the game loads (standalone). Leave empty to use game/UI/splash.png if present.")]
        public string? SplashImagePath
        {
            get => _splashImagePath;
            set => SetBrandingField(ref _splashImagePath, value);
        }

        /// <summary>Project-relative path to build icon PNG (optional). Default lookup: game/UI/icon.png.</summary>
        [ShowInEditor]
        [Category("Branding")]
        [DisplayName("Build Icon")]
        [Description("Source image for the Windows EXE icon (PNG/JPEG). Leave empty to use game/UI/icon.png if present.")]
        public string? BuildIconPath
        {
            get => _buildIconPath;
            set => SetBrandingField(ref _buildIconPath, value);
        }

        /// <summary>When true, Create Build embeds the icon into launcher / GamePlayer / Settings.exe and does not leave a loose .ico.</summary>
        [ShowInEditor]
        [Category("Branding")]
        [DisplayName("Embed Icon In EXE")]
        [Description("Embed the build icon into launcher, GamePlayer, and Settings executables. When on, no loose gameicon.ico is left in the build folder.")]
        public bool EmbedBuildIcon
        {
            get => _embedBuildIcon;
            set
            {
                if (_embedBuildIcon == value)
                    return;
                _embedBuildIcon = value;
                if (_suppressNotify)
                    return;
                Save();
            }
        }

        /// <summary>Window title for standalone GamePlayer; defaults to the project folder name.</summary>
        [ShowInEditor]
        [Category("Branding")]
        [DisplayName("Product Name")]
        [Description("Display name in the standalone game window title.")]
        public string? ProductDisplayName
        {
            get => _productDisplayName;
            set => SetBrandingField(ref _productDisplayName, value);
        }

        /// <summary>Project-relative intro video (optional). Default lookup: game/UI/company.mp4.</summary>
        [ShowInEditor]
        [Category("Branding")]
        [DisplayName("Company Video")]
        [Description("Plays once before the startup State (Test Project and standalone builds).")]
        public string? IntroVideoPath
        {
            get => _introVideoPath;
            set => SetBrandingField(ref _introVideoPath, value);
        }

        /// <summary>Project-relative cursor image (optional). Drawn at 24×24 in Test Project / GamePlayer when the mouse is free.</summary>
        [ShowInEditor]
        [Category("Branding")]
        [DisplayName("Game Cursor")]
        [Description("Replaces the OS cursor in Test Project and GamePlayer (24×24). BMP/PNG/JPG or animated .ani (engine-decoded). Leave empty for the standard arrow.")]
        public string? GameCursorPath
        {
            get => _gameCursorPath;
            set
            {
                SetBrandingField(ref _gameCursorPath, value);
                GameCursorOverlay.Invalidate();
            }
        }

        /// <summary>When packing content (Create Content / Create Build), zlib-compress entries that benefit.</summary>
        [ShowInEditor]
        [Category("Build")]
        [DisplayName("Compress Build")]
        [Description("Compress packed assets (Create Content and Create Build). Turn off for faster packs / easier inspection.")]
        public bool CompressBuild
        {
            get => _compressBuild;
            set
            {
                if (_compressBuild == value)
                    return;
                _compressBuild = value;
                if (_suppressNotify)
                    return;
                Save();
            }
        }

        /// <summary>When packing content, encrypt YPAK entries and write project.contentkey.</summary>
        [ShowInEditor]
        [Category("Build")]
        [DisplayName("Encrypt Build")]
        [Description("Encrypt packed assets (Create Content and Create Build). Recommended for shipping.")]
        public bool EncryptBuild
        {
            get => _encryptBuild;
            set
            {
                if (_encryptBuild == value)
                    return;
                _encryptBuild = value;
                if (_suppressNotify)
                    return;
                Save();
            }
        }

        /// <summary>
        /// Absolute path of the last successful Create Build folder (Project Manager Rebuild target).
        /// Not shown in the properties editor — set automatically after Create Build.
        /// </summary>
        public string? LastBuildFolder
        {
            get => _lastBuildFolder;
            set => SetBrandingField(ref _lastBuildFolder, value);
        }

        /// <summary>Remember the standalone build folder for Rebuild (batch save).</summary>
        public static void ApplyLastBuildFolder(string? absoluteFolder)
        {
            _suppressNotify = true;
            try
            {
                Current._lastBuildFolder = string.IsNullOrWhiteSpace(absoluteFolder)
                    ? null
                    : Path.GetFullPath(absoluteFolder.Trim());
            }
            finally
            {
                _suppressNotify = false;
            }
            Save();
        }

        private void SetBrandingField(ref string? field, string? value)
        {
            string? v = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (string.Equals(field, v, StringComparison.Ordinal))
                return;
            field = v;
            if (_suppressNotify)
                return;
            Save();
        }

        /// <summary>Persist branding fields without triggering per-property Save (Project Manager batch save).</summary>
        public static void ApplyBranding(
            string? splashImagePath,
            string? buildIconPath,
            string? productDisplayName,
            string? introVideoPath = null,
            string? gameCursorPath = null)
        {
            _suppressNotify = true;
            try
            {
                Current._splashImagePath = string.IsNullOrWhiteSpace(splashImagePath) ? null : splashImagePath.Trim();
                Current._buildIconPath = string.IsNullOrWhiteSpace(buildIconPath) ? null : buildIconPath.Trim();
                Current._productDisplayName = string.IsNullOrWhiteSpace(productDisplayName) ? null : productDisplayName.Trim();
                Current._introVideoPath = string.IsNullOrWhiteSpace(introVideoPath) ? null : introVideoPath.Trim();
                Current._gameCursorPath = string.IsNullOrWhiteSpace(gameCursorPath) ? null : gameCursorPath.Trim();
            }
            finally
            {
                _suppressNotify = false;
            }
            GameCursorOverlay.Invalidate();
            Save();
        }

        /// <summary>Persist pack toggles without per-property Save (Project Manager).</summary>
        public static void ApplyPackOptions(bool compressBuild, bool encryptBuild, bool? embedBuildIcon = null)
        {
            _suppressNotify = true;
            try
            {
                Current._compressBuild = compressBuild;
                Current._encryptBuild = encryptBuild;
                if (embedBuildIcon.HasValue)
                    Current._embedBuildIcon = embedBuildIcon.Value;
            }
            finally
            {
                _suppressNotify = false;
            }
            Save();
        }

        private static string? SettingsPathFor(string? projectPath)
        {
            if (string.IsNullOrWhiteSpace(projectPath) || !Directory.Exists(projectPath))
                return null;
            return Path.Combine(projectPath, FileName);
        }

        /// <summary>Load settings for <paramref name="projectPath"/> (or <see cref="ProjectInfo.CurrentProjectPath"/>).</summary>
        public static void Load(string? projectPath = null)
        {
            string? root = projectPath ?? ProjectInfo.CurrentProjectPath;
            _suppressNotify = true;
            try
            {
                Current._gameGlobalClass = null;
                Current._splashImagePath = null;
                Current._buildIconPath = null;
                Current._embedBuildIcon = true;
                Current._productDisplayName = null;
                Current._introVideoPath = null;
                Current._gameCursorPath = null;
                Current._compressBuild = true;
                Current._encryptBuild = true;
                Current._lastBuildFolder = null;
                Current._loadedProjectPath = root;
                GameCursorOverlay.Invalidate();

                string? path = SettingsPathFor(root);
                if (path == null || !File.Exists(path))
                    return;

                string json = File.ReadAllText(path);
                var dto = JsonSerializer.Deserialize<ProjectSettingsDto>(json, JsonOptions);
                if (dto == null)
                    return;

                Current._gameGlobalClass = string.IsNullOrWhiteSpace(dto.GameGlobal)
                    ? null
                    : dto.GameGlobal.Trim();
                Current._splashImagePath = NormalizeOptionalPath(dto.SplashImage);
                Current._buildIconPath = NormalizeOptionalPath(dto.BuildIcon);
                Current._embedBuildIcon = dto.EmbedBuildIcon ?? true;
                Current._productDisplayName = string.IsNullOrWhiteSpace(dto.ProductName)
                    ? null
                    : dto.ProductName.Trim();
                Current._introVideoPath = NormalizeOptionalPath(dto.IntroVideo);
                Current._gameCursorPath = NormalizeOptionalPath(dto.GameCursor);
                Current._compressBuild = dto.CompressBuild ?? true;
                Current._encryptBuild = dto.EncryptBuild ?? true;
                Current._lastBuildFolder = string.IsNullOrWhiteSpace(dto.LastBuildFolder)
                    ? null
                    : dto.LastBuildFolder.Trim();
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ProjectSettings] Loaded GameGlobal={Current._gameGlobalClass ?? "(none)"}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ProjectSettings] Load failed: {ex.Message}");
                Current._gameGlobalClass = null;
            }
            finally
            {
                _suppressNotify = false;
            }
        }

        /// <summary>Write <c>project.settings.json</c> under the project that was last loaded.</summary>
        public static void Save()
        {
            string? root = Current._loadedProjectPath ?? ProjectInfo.CurrentProjectPath;
            string? path = SettingsPathFor(root);
            if (path == null)
                return;

            try
            {
                Current._loadedProjectPath = root;
                var dto = new ProjectSettingsDto
                {
                    GameGlobal = Current._gameGlobalClass,
                    SplashImage = Current._splashImagePath,
                    BuildIcon = Current._buildIconPath,
                    EmbedBuildIcon = Current._embedBuildIcon,
                    ProductName = Current._productDisplayName,
                    IntroVideo = Current._introVideoPath,
                    GameCursor = Current._gameCursorPath,
                    CompressBuild = Current._compressBuild,
                    EncryptBuild = Current._encryptBuild,
                    LastBuildFolder = Current._lastBuildFolder
                };
                string json = JsonSerializer.Serialize(dto, JsonOptions);
                File.WriteAllText(path, json);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ProjectSettings] Save failed: {ex.Message}");
            }
        }

        private static string? NormalizeOptionalPath(string? value) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Trim().Replace('\\', '/');

        private sealed class ProjectSettingsDto
        {
            public string? GameGlobal { get; set; }
            public string? SplashImage { get; set; }
            public string? BuildIcon { get; set; }
            public bool? EmbedBuildIcon { get; set; }
            public string? ProductName { get; set; }
            public string? IntroVideo { get; set; }
            public string? GameCursor { get; set; }
            public bool? CompressBuild { get; set; }
            public bool? EncryptBuild { get; set; }
            public string? LastBuildFolder { get; set; }
        }
    }
}
