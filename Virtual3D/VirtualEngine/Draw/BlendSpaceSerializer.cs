using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Virtual3D.Core;

namespace Virtual3D.Draw
{
    /// <summary>
    /// JSON serialization for blend space editor assets.
    /// </summary>
    public static class BlendSpaceSerializer
    {
        public const int CurrentVersion = 1;

        public class BlendSpaceData
        {
            public int Version { get; set; } = CurrentVersion;
            public string MeshPath { get; set; } = "";
            public float PreviewBlendX { get; set; }
            public float PreviewBlendY { get; set; }
            public List<AnimationEntryData> Animations { get; set; } = new();
            public List<BlendPointData> Points { get; set; } = new();
        }

        public class AnimationEntryData
        {
            /// <summary>Clip name used by blend points (after remap / rename).</summary>
            public string Name { get; set; } = "";

            /// <summary>Project-relative or VFS path to the source FBX.</summary>
            public string SourcePath { get; set; } = "";
        }

        public class BlendPointData
        {
            public string AnimName { get; set; } = "";
            public float X { get; set; }
            public float Y { get; set; }
        }

        public static string Serialize(BlendSpaceData data)
        {
            var options = new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNameCaseInsensitive = true
            };
            return JsonSerializer.Serialize(data, options);
        }

        public static BlendSpaceData? Deserialize(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return null;

            try
            {
                var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                var data = JsonSerializer.Deserialize<BlendSpaceData>(json, options);
                if (data == null)
                    return null;

                data.Animations ??= new List<AnimationEntryData>();
                data.Points ??= new List<BlendPointData>();

                data.MeshPath = ResourceManager.NormalizePath(data.MeshPath);
                foreach (var anim in data.Animations)
                {
                    anim.Name = anim.Name?.Trim() ?? "";
                    anim.SourcePath = ResourceManager.NormalizePath(anim.SourcePath);
                }

                foreach (var point in data.Points)
                    point.AnimName = point.AnimName?.Trim() ?? "";

                return data;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[BlendSpaceSerializer] Deserialize error: {ex.Message}");
                return null;
            }
        }

        public static void SaveToFile(string path, BlendSpaceData data)
        {
            string json = Serialize(data);
            string dir = Path.GetDirectoryName(path) ?? "";
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(path, json);
        }

        /// <summary>
        /// Load blend space JSON from disk or content VFS via ResourceManager.
        /// </summary>
        public static BlendSpaceData? LoadFromPath(string path)
        {
            string? json = ResourceManager.LoadBlendSpaceJson(path);
            return json != null ? Deserialize(json) : null;
        }
    }
}
