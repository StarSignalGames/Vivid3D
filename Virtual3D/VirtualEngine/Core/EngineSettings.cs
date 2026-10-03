using System;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Virtual3D.UI;

namespace Virtual3D.Core
{
    /// <summary>
    /// Project-wide texture cook quality for 3D model maps.
    /// Divisor is applied to each dimension (Ultra=1, High=2, Mid=4, Low=8).
    /// </summary>
    public enum TextureQuality
    {
        Ultra = 0,
        High = 1,
        Mid = 2,
        Low = 3
    }

    /// <summary>
    /// Project-wide engine settings stored as <c>engineSettings.json</c> in the project root.
    /// Packed into content builds and loaded from disk or VFS at runtime.
    /// </summary>
    public sealed class EngineSettings
    {
        public const string FileName = "engineSettings.json";

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
        };

        private static bool _suppressNotify;

        /// <summary>Mutable singleton for the active project (properties editor binds here).</summary>
        public static EngineSettings Current { get; } = new();

        /// <summary>Raised after a user-facing property change is saved (not during <see cref="Load"/>).</summary>
        public static event Action? Changed;

        private TextureQuality _textureQuality = TextureQuality.Ultra;
        private bool _multiThreadedGraphUpdate;
        private bool _multiThreadedRender;

        [ShowInEditor]
        [Category("Textures")]
        [DisplayName("Texture Quality")]
        [Description("Downscales 3D model textures on import. Ultra keeps the original size; High/Mid/Low divide each dimension by 2/4/8.")]
        public TextureQuality TextureQuality
        {
            get => _textureQuality;
            set
            {
                if (_textureQuality == value)
                    return;
                _textureQuality = value;
                NotifyChanged();
            }
        }

        [ShowInEditor]
        [Category("Performance")]
        [DisplayName("Multi-Threaded Graph Update")]
        [Description("When on, Play scene-graph Update / world transforms / interactions fan out across EngineJobSystem workers (sibling batches; nested walks stay serial). Physics body sync stays single-threaded. Off = previous single-threaded walks (default).")]
        public bool MultiThreadedGraphUpdate
        {
            get => _multiThreadedGraphUpdate;
            set
            {
                if (_multiThreadedGraphUpdate == value)
                    return;
                _multiThreadedGraphUpdate = value;
                NotifyChanged();
            }
        }

        [ShowInEditor]
        [Category("Performance")]
        [DisplayName("Multi-Threaded Render")]
        [Description("When on, ECS dirty/cull, BakeToECS refresh, bone matrix compute, resolve transform patches (classic+no-cull DAG), VSM caster cull, and early-shadow CB recording use EngineJobSystem workers. Off = previous serial CPU prep / record (default).")]
        public bool MultiThreadedRender
        {
            get => _multiThreadedRender;
            set
            {
                if (_multiThreadedRender == value)
                    return;
                _multiThreadedRender = value;
                NotifyChanged();
            }
        }

        /// <summary>True when graph update should use <see cref="EngineJobSystem"/> fan-out.</summary>
        public static bool GraphJobsEnabled => Current._multiThreadedGraphUpdate;

        /// <summary>True when render CPU prep / early-shadow job should use <see cref="EngineJobSystem"/>.</summary>
        public static bool RenderJobsEnabled => Current._multiThreadedRender;

        private void NotifyChanged()
        {
            if (_suppressNotify)
                return;
            Save();
            Changed?.Invoke();
        }

        /// <summary>Dimension divisor for <paramref name="quality"/> (1, 2, 4, or 8).</summary>
        public static int GetScaleDivisor(TextureQuality quality) => quality switch
        {
            TextureQuality.High => 2,
            TextureQuality.Mid => 4,
            TextureQuality.Low => 8,
            _ => 1
        };

        /// <summary>
        /// Loads settings from the project folder, then VFS (<c>engineSettings.json</c>).
        /// Missing file keeps defaults (Ultra, threading off). Does not raise <see cref="Changed"/>.
        /// </summary>
        public static void Load(string? projectPath = null)
        {
            _suppressNotify = true;
            try
            {
                Current._textureQuality = TextureQuality.Ultra;
                Current._multiThreadedGraphUpdate = false;
                Current._multiThreadedRender = false;

                string? json = TryReadJson(projectPath);
                if (string.IsNullOrWhiteSpace(json))
                    return;

                var dto = JsonSerializer.Deserialize<EngineSettingsDto>(json, JsonOptions);
                if (dto == null)
                    return;

                Current._textureQuality = dto.TextureQuality;
                Current._multiThreadedGraphUpdate = dto.MultiThreadedGraphUpdate;
                Current._multiThreadedRender = dto.MultiThreadedRender;
                Console.WriteLine(
                    $"[EngineSettings] Loaded TextureQuality={Current._textureQuality}, " +
                    $"MT Graph={Current._multiThreadedGraphUpdate}, MT Render={Current._multiThreadedRender}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[EngineSettings] Load failed: {ex.Message}");
                Current._textureQuality = TextureQuality.Ultra;
                Current._multiThreadedGraphUpdate = false;
                Current._multiThreadedRender = false;
            }
            finally
            {
                _suppressNotify = false;
            }
        }

        /// <summary>Writes <c>engineSettings.json</c> next to the current project.</summary>
        public static void Save(string? projectPath = null)
        {
            projectPath ??= ProjectInfo.CurrentProjectPath;
            if (string.IsNullOrWhiteSpace(projectPath) || !Directory.Exists(projectPath))
            {
                Console.WriteLine("[EngineSettings] Save skipped — no project path.");
                return;
            }

            try
            {
                string path = Path.Combine(projectPath, FileName);
                var dto = new EngineSettingsDto
                {
                    TextureQuality = Current._textureQuality,
                    MultiThreadedGraphUpdate = Current._multiThreadedGraphUpdate,
                    MultiThreadedRender = Current._multiThreadedRender
                };
                string json = JsonSerializer.Serialize(dto, JsonOptions);
                File.WriteAllText(path, json);
                Console.WriteLine(
                    $"[EngineSettings] Saved {path} (TextureQuality={Current._textureQuality}, " +
                    $"MT Graph={Current._multiThreadedGraphUpdate}, MT Render={Current._multiThreadedRender})");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[EngineSettings] Save failed: {ex.Message}");
            }
        }

        private static string? TryReadJson(string? projectPath)
        {
            projectPath ??= ProjectInfo.CurrentProjectPath;
            if (!string.IsNullOrWhiteSpace(projectPath))
            {
                string diskPath = Path.Combine(projectPath, FileName);
                if (File.Exists(diskPath))
                    return File.ReadAllText(diskPath);
            }

            try
            {
                byte[]? vfs = ResourceManager.LoadVFileData(FileName);
                if (vfs != null && vfs.Length > 0)
                    return System.Text.Encoding.UTF8.GetString(vfs);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[EngineSettings] VFS read failed: {ex.Message}");
            }

            return null;
        }

        private sealed class EngineSettingsDto
        {
            public TextureQuality TextureQuality { get; set; } = TextureQuality.Ultra;
            public bool MultiThreadedGraphUpdate { get; set; }
            public bool MultiThreadedRender { get; set; }
        }
    }
}
