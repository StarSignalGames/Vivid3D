using System;
using System.IO;
using System.Text.Json;

namespace Virtual3D.Graphics
{
    /// <summary>
    /// Persists the editor's preferred graphics backend to disk.
    /// Vulkan-only for now — DX12 remains in the enum for a future return but is not selectable.
    /// </summary>
    public static class GraphicsBackendPreferences
    {
        private static string FilePath =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "graphics_backend.json");

        public static GraphicsBackend Load()
        {
            // Hard lock: all products (S3DEditor, Test Project, GamePlayer) use Vulkan.
            try
            {
                if (File.Exists(FilePath))
                {
                    string json = File.ReadAllText(FilePath);
                    var config = JsonSerializer.Deserialize<GraphicsBackendConfig>(json);
                    if (config != null
                        && Enum.TryParse(config.Backend, ignoreCase: true, out GraphicsBackend backend)
                        && backend != GraphicsBackend.Vulkan)
                    {
                        Console.WriteLine(
                            $"[GraphicsBackendPreferences] Ignoring saved backend {backend} — Vulkan-only.");
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GraphicsBackendPreferences] Failed to read {FilePath}: {ex.Message}");
            }

            return GraphicsBackend.Vulkan;
        }

        public static void Save(GraphicsBackend backend)
        {
            if (backend != GraphicsBackend.Vulkan)
            {
                Console.WriteLine(
                    $"[GraphicsBackendPreferences] Refusing to save {backend} — Vulkan-only; writing Vulkan.");
                backend = GraphicsBackend.Vulkan;
            }

            try
            {
                var config = new GraphicsBackendConfig { Backend = backend.ToString() };
                string json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(FilePath, json);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GraphicsBackendPreferences] Failed to write {FilePath}: {ex.Message}");
            }
        }

        private sealed class GraphicsBackendConfig
        {
            public string Backend { get; set; } = nameof(GraphicsBackend.Vulkan);
        }
    }
}
