using System;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using Virtual3D.Core;
using Virtual3D.UI;

namespace VirtualEditor
{
    /// <summary>
    /// Per-machine editor preferences (not packed into game builds).
    /// Stored as <c>editorSettings.json</c> beside the editor (or LocalAppData overlay).
    /// </summary>
    public sealed class EditorSettings
    {
        public const string FileName = "editorSettings.json";

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        private static bool _suppressNotify;

        /// <summary>Mutable singleton for the Properties editor.</summary>
        public static EditorSettings Current { get; } = new();

        /// <summary>Raised after a user-facing property change is saved (not during <see cref="Load"/>).</summary>
        public static event Action? Changed;

        private float _cameraSpeed = 1f;

        [ShowInEditor]
        [Category("Camera")]
        [DisplayName("Camera Speed")]
        [Description("Editor camera fly / pan / dolly multiplier. 1 = default speed; 0.1–10.")]
        [Range(0.1f, 10f)]
        public float CameraSpeed
        {
            get => _cameraSpeed;
            set
            {
                float v = Math.Clamp(value, 0.1f, 10f);
                if (Math.Abs(_cameraSpeed - v) < 1e-5f)
                    return;
                _cameraSpeed = v;
                if (_suppressNotify)
                    return;
                Save();
                Changed?.Invoke();
            }
        }

        private static string ConfigFilePath =>
            VirtualInstall.ResolveWritableFilePath(
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, FileName));

        private static string LegacyConfigFilePath =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, FileName);

        /// <summary>Loads settings from disk. Missing file keeps defaults. Does not raise <see cref="Changed"/>.</summary>
        public static void Load()
        {
            _suppressNotify = true;
            try
            {
                Current._cameraSpeed = 1f;

                string path = ConfigFilePath;
                if (!File.Exists(path)
                    && !string.Equals(path, LegacyConfigFilePath, StringComparison.OrdinalIgnoreCase)
                    && File.Exists(LegacyConfigFilePath))
                {
                    path = LegacyConfigFilePath;
                }

                if (!File.Exists(path))
                    return;

                string json = File.ReadAllText(path);
                var dto = JsonSerializer.Deserialize<EditorSettingsDto>(json, JsonOptions);
                if (dto == null)
                    return;

                Current._cameraSpeed = Math.Clamp(dto.CameraSpeed, 0.1f, 10f);
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[EditorSettings] Loaded CameraSpeed={Current._cameraSpeed}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[EditorSettings] Load failed: {ex.Message}");
                Current._cameraSpeed = 1f;
            }
            finally
            {
                _suppressNotify = false;
            }
        }

        /// <summary>Writes <c>editorSettings.json</c> to the writable editor config location.</summary>
        public static void Save()
        {
            try
            {
                string path = ConfigFilePath;
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                var dto = new EditorSettingsDto { CameraSpeed = Current._cameraSpeed };
                string json = JsonSerializer.Serialize(dto, JsonOptions);
                File.WriteAllText(path, json);
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[EditorSettings] Saved {path} (CameraSpeed={Current._cameraSpeed})");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[EditorSettings] Save failed: {ex.Message}");
            }
        }

        private sealed class EditorSettingsDto
        {
            public float CameraSpeed { get; set; } = 1f;
        }
    }
}
