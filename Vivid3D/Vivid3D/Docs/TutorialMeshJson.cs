using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace VirtualEditor.Docs
{
    public sealed class TutorialMeshCatalog
    {
        [JsonPropertyName("meshes")]
        public List<TutorialMeshDef> Meshes { get; set; } = new();
    }

    public sealed class TutorialMeshDef
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = "";

        [JsonPropertyName("file")]
        public string File { get; set; } = "";

        [JsonPropertyName("material")]
        public TutorialMaterialDef Material { get; set; } = new();

        [JsonPropertyName("primitive")]
        public string Primitive { get; set; } = "box";

        [JsonPropertyName("params")]
        public Dictionary<string, float> Params { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class TutorialMaterialDef
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = "Default";

        [JsonPropertyName("rgba")]
        public float[] Rgba { get; set; } = { 1, 1, 1, 1 };

        [JsonPropertyName("metallic")]
        public float Metallic { get; set; }

        [JsonPropertyName("roughness")]
        public float Roughness { get; set; } = 0.5f;
    }

    public sealed class TutorialShotCatalog
    {
        [JsonPropertyName("shots")]
        public List<TutorialShotDef> Shots { get; set; } = new();
    }

    public sealed class TutorialShotDef
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = "";

        [JsonPropertyName("out")]
        public string Out { get; set; } = "";

        /// <summary>scene-view | overview | properties | scene-graph | content</summary>
        [JsonPropertyName("capture")]
        public string Capture { get; set; } = "scene-view";

        [JsonPropertyName("select")]
        public string? Select { get; set; }

        [JsonPropertyName("camera")]
        public TutorialCameraDef Camera { get; set; } = new();

        [JsonPropertyName("nodes")]
        public List<TutorialNodeDef> Nodes { get; set; } = new();
    }

    public sealed class TutorialCameraDef
    {
        [JsonPropertyName("eye")]
        public float[] Eye { get; set; } = { 5, 3, 5 };

        [JsonPropertyName("target")]
        public float[] Target { get; set; } = { 0, 0.5f, 0 };
    }

    public sealed class TutorialNodeDef
    {
        /// <summary>plane | cube | sphere | light | v3d | marker</summary>
        [JsonPropertyName("kind")]
        public string Kind { get; set; } = "cube";

        [JsonPropertyName("name")]
        public string Name { get; set; } = "Node";

        [JsonPropertyName("path")]
        public string? Path { get; set; }

        [JsonPropertyName("parent")]
        public string? Parent { get; set; }

        [JsonPropertyName("pos")]
        public float[]? Pos { get; set; }

        [JsonPropertyName("localPos")]
        public float[]? LocalPos { get; set; }

        [JsonPropertyName("scale")]
        public float[]? Scale { get; set; }

        [JsonPropertyName("tags")]
        public List<string>? Tags { get; set; }

        [JsonPropertyName("lookAt")]
        public float[]? LookAt { get; set; }
    }
}
