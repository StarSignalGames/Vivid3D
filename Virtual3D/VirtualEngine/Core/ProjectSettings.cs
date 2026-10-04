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
                Current._loadedProjectPath = root;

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
                Console.WriteLine($"[ProjectSettings] Loaded GameGlobal={Current._gameGlobalClass ?? "(none)"}");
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
                    GameGlobal = Current._gameGlobalClass
                };
                string json = JsonSerializer.Serialize(dto, JsonOptions);
                File.WriteAllText(path, json);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ProjectSettings] Save failed: {ex.Message}");
            }
        }

        private sealed class ProjectSettingsDto
        {
            public string? GameGlobal { get; set; }
        }
    }
}
