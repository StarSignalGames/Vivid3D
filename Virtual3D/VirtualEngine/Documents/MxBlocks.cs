using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Virtual3D.Documents
{
    /// <summary>One inline run inside a paragraph (optional link / emphasis).</summary>
    public sealed class MxInline
    {
        public string Text { get; set; } = "";
        public bool Bold { get; set; }
        public bool Italic { get; set; }
        public bool Code { get; set; }
        public string? Link { get; set; }
        public string? Color { get; set; }
    }

    public sealed class MxListItem
    {
        public string Text { get; set; } = "";
        public string? Link { get; set; }
        public List<MxListItem> Children { get; set; } = new();
    }

    public abstract class MxBlock
    {
        public string Type { get; set; } = "paragraph";
        public string? Id { get; set; }
    }

    public sealed class MxHeadingBlock : MxBlock
    {
        public MxHeadingBlock() { Type = "heading"; }
        public int Level { get; set; } = 1;
        public string Text { get; set; } = "";
    }

    public sealed class MxParagraphBlock : MxBlock
    {
        public MxParagraphBlock() { Type = "paragraph"; }
        public string Text { get; set; } = "";
        public bool Bold { get; set; }
        public List<MxInline> Inlines { get; set; } = new();
    }

    public sealed class MxTableBlock : MxBlock
    {
        public MxTableBlock() { Type = "table"; }
        public List<string> Header { get; set; } = new();
        public List<List<string>> Rows { get; set; } = new();
    }

    public sealed class MxImageBlock : MxBlock
    {
        public MxImageBlock() { Type = "image"; }
        public string Media { get; set; } = "";
        public string? Alt { get; set; }
        public string? Caption { get; set; }
        public float MaxWidth { get; set; }
    }

    public sealed class MxLinkBlock : MxBlock
    {
        public MxLinkBlock() { Type = "link"; }
        public string Text { get; set; } = "";
        public string Href { get; set; } = "";
    }

    public sealed class MxListBlock : MxBlock
    {
        public MxListBlock() { Type = "list"; }
        public bool Ordered { get; set; }
        public List<MxListItem> Items { get; set; } = new();
    }

    public sealed class MxQuoteBlock : MxBlock
    {
        public MxQuoteBlock() { Type = "quote"; }
        public string Text { get; set; } = "";
    }

    public sealed class MxCalloutBlock : MxBlock
    {
        public MxCalloutBlock() { Type = "callout"; }
        public string Kind { get; set; } = "info";
        public string Text { get; set; } = "";
    }

    public sealed class MxCodeBlock : MxBlock
    {
        public MxCodeBlock() { Type = "code"; }
        public string Language { get; set; } = "";
        public string Text { get; set; } = "";
    }

    public sealed class MxRuleBlock : MxBlock
    {
        public MxRuleBlock() { Type = "rule"; }
    }

    public sealed class MxBlockListConverter : JsonConverter<List<MxBlock>>
    {
        public override List<MxBlock> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var list = new List<MxBlock>();
            using var doc = JsonDocument.ParseValue(ref reader);
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                string type = "paragraph";
                if (el.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String)
                    type = t.GetString() ?? type;

                MxBlock? block = type switch
                {
                    "heading" => el.Deserialize<MxHeadingBlock>(options),
                    "paragraph" => el.Deserialize<MxParagraphBlock>(options),
                    "table" => el.Deserialize<MxTableBlock>(options),
                    "image" => el.Deserialize<MxImageBlock>(options),
                    "link" => el.Deserialize<MxLinkBlock>(options),
                    "list" => el.Deserialize<MxListBlock>(options),
                    "quote" => el.Deserialize<MxQuoteBlock>(options),
                    "callout" => el.Deserialize<MxCalloutBlock>(options),
                    "code" => el.Deserialize<MxCodeBlock>(options),
                    "rule" => el.Deserialize<MxRuleBlock>(options),
                    _ => new MxParagraphBlock { Text = $"[Unsupported block '{type}']" }
                };
                if (block != null)
                    list.Add(block);
            }
            return list;
        }

        public override void Write(Utf8JsonWriter writer, List<MxBlock> value, JsonSerializerOptions options)
        {
            writer.WriteStartArray();
            foreach (var block in value)
                JsonSerializer.Serialize(writer, (object)block, block.GetType(), options);
            writer.WriteEndArray();
        }
    }
}
