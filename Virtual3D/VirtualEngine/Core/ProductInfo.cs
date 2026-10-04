using System;
using System.IO;
using System.Reflection;
using System.Text.Json;

namespace Virtual3D.Core
{
    /// <summary>
    /// Product name + version for window titles / boot banner.
    /// Source of truth: <c>Virtual3D/version.json</c> (copied beside the exe; also embedded).
    /// Display: <c>Virtual3D - V{major}.{minor}.{patch}</c> (e.g. Virtual3D - V1.0.5).
    /// </summary>
    public static class ProductInfo
    {
        private const string EmbeddedName = "Virtual3D.version.json";
        private const string FileName = "version.json";

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        static ProductInfo()
        {
            Load();
        }

        public static string ProductName { get; private set; } = "Virtual3D";

        /// <summary>First component of V1.0.5 — only bump when the user explicitly asks for a major upgrade.</summary>
        public static int Major { get; private set; } = 1;

        /// <summary>Second component of V1.0.5 — part of the major line (reset on major upgrade).</summary>
        public static int Minor { get; private set; }

        /// <summary>
        /// Third component of V1.0.5 — auto-increment on every feature / edit / bug fix
        /// (what the project calls the “minor” bump).
        /// </summary>
        public static int Patch { get; private set; } = 1;

        public static string VersionString => $"V{Major}.{Minor}.{Patch}";

        public static string Title => $"{ProductName} - {VersionString}";

        public static string GuiDesignerTitle => $"{ProductName} GUI Designer - {VersionString}";

        private static void Load()
        {
            try
            {
                string? json = TryReadLooseFile() ?? TryReadEmbedded();
                if (string.IsNullOrWhiteSpace(json))
                    return;

                var data = JsonSerializer.Deserialize<VersionFile>(json, JsonOptions);
                if (data == null)
                    return;

                if (!string.IsNullOrWhiteSpace(data.Product))
                    ProductName = data.Product.Trim();

                Major = Math.Max(0, data.Major);
                Minor = Math.Max(0, data.Minor);
                Patch = Math.Max(0, data.Patch);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ProductInfo] Failed to load {FileName}: {ex.Message}");
            }
        }

        private static string? TryReadLooseFile()
        {
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, FileName);
                if (File.Exists(path))
                    return File.ReadAllText(path);

                // Editor / tools sometimes run with a different cwd; walk up a few levels.
                string? dir = AppDomain.CurrentDomain.BaseDirectory;
                for (int i = 0; i < 6 && !string.IsNullOrEmpty(dir); i++)
                {
                    string candidate = Path.Combine(dir, FileName);
                    if (File.Exists(candidate))
                        return File.ReadAllText(candidate);
                    dir = Directory.GetParent(dir)?.FullName;
                }
            }
            catch
            {
                // fall through
            }

            return null;
        }

        private static string? TryReadEmbedded()
        {
            try
            {
                var asm = typeof(ProductInfo).Assembly;
                using Stream? stream = asm.GetManifestResourceStream(EmbeddedName);
                if (stream == null)
                {
                    // Fallback: any resource ending with version.json
                    foreach (string name in asm.GetManifestResourceNames())
                    {
                        if (!name.EndsWith("version.json", StringComparison.OrdinalIgnoreCase))
                            continue;
                        using var s = asm.GetManifestResourceStream(name);
                        if (s == null) continue;
                        using var r = new StreamReader(s);
                        return r.ReadToEnd();
                    }

                    return null;
                }

                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }
            catch
            {
                return null;
            }
        }

        private sealed class VersionFile
        {
            public string? Product { get; set; }
            public int Major { get; set; } = 1;
            public int Minor { get; set; }
            public int Patch { get; set; } = 1;
        }
    }
}
