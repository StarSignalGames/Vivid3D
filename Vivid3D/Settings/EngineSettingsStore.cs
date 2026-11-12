using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Settings
{
    /// <summary>
    /// Standalone read/write of <c>game/engineSettings.json</c> — same schema as VirtualEngine.EngineSettings
    /// so the Settings launcher stays in sync with in-game NegativePlus SettingsMenu options.
    /// </summary>
    internal static class EngineSettingsStore
    {
        public const string FileName = "engineSettings.json";

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
        };

        public static readonly (int W, int H)[] ResolutionPresets =
        {
            (1280, 720), (1600, 900), (1920, 1080), (2560, 1440), (3840, 2160)
        };

        public static readonly float[] RenderScalePresets = { 1.00f, 0.77f, 0.67f, 0.59f, 0.50f };

        public static string FormatRenderScale(float scale) => scale switch
        {
            >= 0.99f => "Native (100%)",
            >= 0.76f => "Quality (77%)",
            >= 0.66f => "Balanced (67%)",
            >= 0.58f => "Performance (59%)",
            _ => "Ultra Performance (50%)"
        };

        public static string FormatAa(AntiAliasingQuality q) => q switch
        {
            AntiAliasingQuality.Off => "Off",
            AntiAliasingQuality.X2 => "2x",
            AntiAliasingQuality.X4 => "4x",
            AntiAliasingQuality.X8 => "8x",
            _ => q.ToString()
        };

        public static string FormatAi(AiScalingMode m) => m switch
        {
            AiScalingMode.None => "None",
            AiScalingMode.FSR3 => "FSR 3",
            AiScalingMode.TSR => "TSR",
            _ => m.ToString()
        };

        public static string FormatPost(PostEffectQuality q) => q switch
        {
            PostEffectQuality.Off => "Off",
            PostEffectQuality.High => "High",
            PostEffectQuality.Mid => "Mid",
            PostEffectQuality.Low => "Low",
            _ => q.ToString()
        };

        public static string ResolveGameFolder(string settingsExeDirectory)
        {
            string gameBeside = Path.Combine(settingsExeDirectory, "game");
            if (Directory.Exists(gameBeside))
                return gameBeside;
            return settingsExeDirectory;
        }

        public static EngineSettingsData Load(string gameFolder)
        {
            string path = Path.Combine(gameFolder, FileName);
            if (!File.Exists(path))
                return EngineSettingsData.CreateDefault();

            try
            {
                string json = File.ReadAllText(path);
                var data = JsonSerializer.Deserialize<EngineSettingsData>(json, JsonOptions);
                return data ?? EngineSettingsData.CreateDefault();
            }
            catch
            {
                return EngineSettingsData.CreateDefault();
            }
        }

        public static void Save(string gameFolder, EngineSettingsData data)
        {
            Directory.CreateDirectory(gameFolder);
            string path = Path.Combine(gameFolder, FileName);
            string json = JsonSerializer.Serialize(data, JsonOptions);
            File.WriteAllText(path, json);
        }

        public static void ApplyPreset(EngineSettingsData data, GraphicsPreset preset)
        {
            data.GraphicsPreset = preset;
            if (preset == GraphicsPreset.Custom)
                return;

            var snap = GetPresetSnapshot(preset);
            data.TextureQuality = snap.Texture;
            data.ShaderQuality = snap.Shader;
            data.ShadowQuality = snap.Shadow;
            data.SceneAntiAliasing = snap.SceneAa;
            data.GuiAntiAliasing = snap.GuiAa;
            data.AiScaling = snap.Ai;
            data.RenderScale = snap.Scale;
            data.BloomQuality = snap.Bloom;
            data.LensFlareQuality = snap.Flare;
            data.VolumetricLighting = snap.Volumetric;
        }

        public static bool MatchesPreset(EngineSettingsData data, GraphicsPreset preset)
        {
            if (preset == GraphicsPreset.Custom)
                return true;
            var snap = GetPresetSnapshot(preset);
            return data.TextureQuality == snap.Texture
                && data.ShaderQuality == snap.Shader
                && data.ShadowQuality == snap.Shadow
                && data.SceneAntiAliasing == snap.SceneAa
                && data.GuiAntiAliasing == snap.GuiAa
                && data.AiScaling == snap.Ai
                && Math.Abs(data.RenderScale - snap.Scale) < 0.0001f
                && data.BloomQuality == snap.Bloom
                && data.LensFlareQuality == snap.Flare
                && data.VolumetricLighting == snap.Volumetric;
        }

        private static (TextureQuality Texture, ShaderQuality Shader, ShadowQuality Shadow,
            AntiAliasingQuality SceneAa, AntiAliasingQuality GuiAa, AiScalingMode Ai, float Scale,
            PostEffectQuality Bloom, PostEffectQuality Flare, bool Volumetric) GetPresetSnapshot(GraphicsPreset preset) =>
            preset switch
            {
                GraphicsPreset.Ultra => (TextureQuality.Ultra, ShaderQuality.High, ShadowQuality.Ultra,
                    AntiAliasingQuality.X8, AntiAliasingQuality.X4, AiScalingMode.None, 1.00f,
                    PostEffectQuality.High, PostEffectQuality.High, true),
                GraphicsPreset.High => (TextureQuality.High, ShaderQuality.High, ShadowQuality.High,
                    AntiAliasingQuality.X4, AntiAliasingQuality.X2, AiScalingMode.None, 1.00f,
                    PostEffectQuality.High, PostEffectQuality.Mid, true),
                GraphicsPreset.Mid => (TextureQuality.Mid, ShaderQuality.Mid, ShadowQuality.Mid,
                    AntiAliasingQuality.X2, AntiAliasingQuality.Off, AiScalingMode.FSR3, 0.67f,
                    PostEffectQuality.Mid, PostEffectQuality.Mid, false),
                GraphicsPreset.Low => (TextureQuality.Low, ShaderQuality.Low, ShadowQuality.Low,
                    AntiAliasingQuality.Off, AntiAliasingQuality.Off, AiScalingMode.FSR3, 0.50f,
                    PostEffectQuality.Low, PostEffectQuality.Off, false),
                _ => throw new ArgumentOutOfRangeException(nameof(preset))
            };
    }

    internal sealed class EngineSettingsData
    {
        public GraphicsPreset GraphicsPreset { get; set; } = GraphicsPreset.Custom;
        public TextureQuality TextureQuality { get; set; } = TextureQuality.Ultra;
        public ShaderQuality ShaderQuality { get; set; } = ShaderQuality.High;
        public ShadowQuality ShadowQuality { get; set; } = ShadowQuality.Ultra;
        public AntiAliasingQuality SceneAntiAliasing { get; set; } = AntiAliasingQuality.Off;
        public AntiAliasingQuality GuiAntiAliasing { get; set; } = AntiAliasingQuality.Off;
        public AiScalingMode AiScaling { get; set; } = AiScalingMode.None;
        public float RenderScale { get; set; } = 0.67f;
        public PostEffectQuality BloomQuality { get; set; } = PostEffectQuality.Mid;
        public PostEffectQuality LensFlareQuality { get; set; } = PostEffectQuality.Mid;
        public bool VolumetricLighting { get; set; }
        public int ResolutionWidth { get; set; } = 1920;
        public int ResolutionHeight { get; set; } = 1080;
        public bool Fullscreen { get; set; } = true;
        public bool MultiThreadedGraphUpdate { get; set; }
        public bool MultiThreadedRender { get; set; }

        public static EngineSettingsData CreateDefault() => new();
    }

    internal enum TextureQuality { Ultra = 0, High = 1, Mid = 2, Low = 3 }
    internal enum ShaderQuality { High = 0, Mid = 1, Low = 2 }
    internal enum ShadowQuality { Ultra = 0, High = 1, Mid = 2, Low = 3 }
    internal enum AntiAliasingQuality { Off = 0, X2 = 2, X4 = 4, X8 = 8 }
    internal enum AiScalingMode { None = 0, FSR3 = 1, TSR = 2 }
    internal enum PostEffectQuality { Off = 0, High = 1, Mid = 2, Low = 3 }
    internal enum GraphicsPreset { Ultra = 0, High = 1, Mid = 2, Low = 3, Custom = 4 }
}
