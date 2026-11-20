using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using OpenTK.Mathematics;
using Vivid3D.Core;
using Vivid3D.Draw;
using Vivid3D.Draw.Particles;
using Vivid3D.UI;
using Vivid3D.World;

namespace VirtualEditor.Mcp
{
    /// <summary>One JSON asset format the editor reads/writes: file extension(s), the C# model class that IS the schema, and the serializer options the loader uses.</summary>
    internal sealed class AssetFormat
    {
        public required string Id { get; init; }
        public required string[] Extensions { get; init; }
        public required Type Root { get; init; }
        public required Func<JsonSerializerOptions> Options { get; init; }
        public required string Description { get; init; }
        public required string UsedBy { get; init; }
        public string Notes { get; init; } = "";

        public JsonSerializerOptions BuildOptions() => Options();
        public bool CaseInsensitive => Options().PropertyNameCaseInsensitive;
        public bool EnumsAsStrings => Options().Converters.Any(c => c is JsonStringEnumConverter);
    }

    internal sealed record AssetIssue(string Severity, string Path, string Message);

    internal static class AssetModels
    {
        private static JsonSerializerOptions Vec(JsonSerializerOptions o)
        {
            o.Converters.Add(new Vector2Converter());
            o.Converters.Add(new Vector3Converter());
            o.Converters.Add(new Vector4Converter());
            return o;
        }

        public static readonly List<AssetFormat> Formats = new()
        {
            new AssetFormat
            {
                Id = "cine", Extensions = new[] { ".cine" }, Root = typeof(GameCine),
                Options = () => GameCine.CreateJsonOptions(false),
                Description = "Cinematic: a timeline of tracks (camera, node3d, audio, text, events, post-process, ...). Tracks are polymorphic via \"$type\".",
                UsedBy = "Event action PlayCinematic (CinematicPath), nested 'cinematic' tracks, the Cinematic editor window.",
                Notes = "Enums are NUMBERS. Editor-written files carry lots of GameObject noise (StableId, WorldPosition, ...) that you can omit when hand-writing."
            },
            new AssetFormat
            {
                Id = "event", Extensions = new[] { ".event" }, Root = typeof(GameEvent),
                Options = () => Vec(new JsonSerializerOptions()),
                Description = "Event: an ordered list of actions (play cinematic, show UI, start conversation, set registers, branch, ...).",
                UsedBy = "NodeInteractionEvent.EventPath, scene StartEvent, conversation Pre/PostEvent, StartEvent action, EventRunner.Start.",
                Notes = "Property names are CASE-SENSITIVE. GameAction.Type is the enum's NUMBER (see asset_schema enums, e.g. PlayCinematic = 16)."
            },
            new AssetFormat
            {
                Id = "conv", Extensions = new[] { ".conv" }, Root = typeof(Conversation),
                Options = () => new JsonSerializerOptions(),
                Description = "Conversation: a tree of dialogue nodes (RootNode.Choices[] ...) with speaker text, audio, portrait, optional pre/post events.",
                UsedBy = "Event action StartConversation (ConversationPath); shown through the scene's ConversationUI (.ui).",
                Notes = "Property names are CASE-SENSITIVE."
            },
            new AssetFormat
            {
                Id = "blendspace", Extensions = new[] { ".blendspace.json" }, Root = typeof(BlendSpaceSerializer.BlendSpaceData),
                Options = () => new JsonSerializerOptions { PropertyNameCaseInsensitive = true },
                Description = "Blend space: animation clips and 2D blend points for a skeletal mesh.",
                UsedBy = "GameNode.SetBlendSpace(path), BlendSpaceComponent."
            },
            new AssetFormat
            {
                Id = "particlefx", Extensions = new[] { ".particlefx.json" }, Root = typeof(ParticleFxDocumentSerializer.ParticleFxDocumentData),
                Options = () =>
                {
                    var o = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                    o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
                    return Vec(o);
                },
                Description = "3D particle FX document: a tree of emitter nodes, each with layers (ParticleTemplate).",
                UsedBy = "ParticleFXNode (FxAssetPath), CurrentScene.PlayFX, events BeginParticleFX.",
                Notes = "Enums are camelCase STRINGS here."
            },
            new AssetFormat
            {
                Id = "ui", Extensions = new[] { ".ui" }, Root = typeof(UISerializer.UIData),
                Options = () => new JsonSerializerOptions(),
                Description = "UI layout: Roots[] of controls, each {Type, Name, Properties{...}, Children[]}. Control Type is a UIControl class name; Properties are the control's public simple properties.",
                UsedBy = "GUI Designer, scene settings SceneHud / ConversationUI, event actions ShowUI/HideUI, UISerializer.Load.",
                Notes = "Enum properties are written as STRINGS (\"Bottom\"), Vector values as arrays. A misspelled property or unknown Type is silently skipped by the loader: always run asset_validate."
            }
        };

        public static AssetFormat? ById(string id) => Formats.FirstOrDefault(f => string.Equals(f.Id, id, StringComparison.OrdinalIgnoreCase));

        public static AssetFormat? ForPath(string path)
        {
            string lower = path.ToLowerInvariant();
            return Formats.OrderByDescending(f => f.Extensions.Max(e => e.Length)).FirstOrDefault(f => f.Extensions.Any(e => lower.EndsWith(e)));
        }

        // ------------------------------------------------------------------ structural validation

        public static void Validate(JsonElement el, Type t, AssetFormat fmt, string path, List<AssetIssue> issues, int depth = 0)
        {
            if (depth > 40) return;
            Type under = Nullable.GetUnderlyingType(t) ?? t;
            bool nullable = !t.IsValueType || Nullable.GetUnderlyingType(t) != null;

            if (el.ValueKind == JsonValueKind.Null)
            {
                if (!nullable) issues.Add(new("error", path, $"null is not allowed for {Friendly(under)}."));
                return;
            }

            if (under == typeof(object)) return;
            if (HasCustomConverter(under, fmt)) return;

            if (IsVector(under, out int n))
            {
                if (el.ValueKind != JsonValueKind.Array || el.GetArrayLength() != n || el.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.Number))
                    issues.Add(new("error", path, $"expected an array of {n} numbers (e.g. {(n == 2 ? "[0,0]" : n == 3 ? "[0,0,0]" : "[0,0,0,0]")})."));
                return;
            }

            if (under == typeof(string) || under == typeof(Guid) || under == typeof(DateTime))
            {
                if (el.ValueKind != JsonValueKind.String) issues.Add(new("error", path, $"expected a string, found {Kind(el)}."));
                return;
            }

            if (under == typeof(bool))
            {
                if (el.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) issues.Add(new("error", path, $"expected true/false, found {Kind(el)}."));
                return;
            }

            if (under.IsEnum)
            {
                ValidateEnum(el, under, fmt, path, issues);
                return;
            }

            if (under.IsPrimitive || under == typeof(decimal))
            {
                if (el.ValueKind != JsonValueKind.Number) { issues.Add(new("error", path, $"expected a number, found {Kind(el)}.")); return; }
                bool integral = under != typeof(float) && under != typeof(double) && under != typeof(decimal);
                if (integral && !el.TryGetInt64(out _)) issues.Add(new("error", path, $"expected an integer ({Friendly(under)}), found {el.GetRawText()}."));
                return;
            }

            // dictionaries
            Type? dictIface = under.GetInterfaces().Concat(new[] { under }).FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IDictionary<,>));
            if (dictIface != null)
            {
                if (el.ValueKind != JsonValueKind.Object) { issues.Add(new("error", path, $"expected an object (dictionary), found {Kind(el)}.")); return; }
                Type vt = dictIface.GetGenericArguments()[1];
                foreach (var p in el.EnumerateObject()) Validate(p.Value, vt, fmt, $"{path}.{p.Name}", issues, depth + 1);
                return;
            }

            // lists / arrays
            if (under != typeof(string) && typeof(IEnumerable).IsAssignableFrom(under))
            {
                Type? elem = under.IsArray ? under.GetElementType()
                    : under.GetInterfaces().Concat(new[] { under }).Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>)).Select(i => i.GetGenericArguments()[0]).FirstOrDefault();
                if (el.ValueKind != JsonValueKind.Array) { issues.Add(new("error", path, $"expected an array, found {Kind(el)}.")); return; }
                if (elem == null) return;
                int i = 0;
                foreach (var item in el.EnumerateArray()) Validate(item, elem, fmt, $"{path}[{i++}]", issues, depth + 1);
                return;
            }

            // objects (incl. polymorphic)
            if (el.ValueKind != JsonValueKind.Object) { issues.Add(new("error", path, $"expected an object ({Friendly(under)}), found {Kind(el)}.")); return; }

            Type target = under;
            var derived = under.GetCustomAttributes<JsonDerivedTypeAttribute>().ToList();
            string disc = under.GetCustomAttribute<JsonPolymorphicAttribute>()?.TypeDiscriminatorPropertyName ?? "$type";
            if (derived.Count > 0)
            {
                string? tag = null;
                foreach (var p in el.EnumerateObject())
                    if (p.NameEquals(disc) && p.Value.ValueKind == JsonValueKind.String) tag = p.Value.GetString();
                if (tag == null)
                {
                    issues.Add(new("error", path, $"missing \"{disc}\" discriminator for {Friendly(under)}. Valid: {string.Join(", ", derived.Select(d => d.TypeDiscriminator))}."));
                    return;
                }

                var hit = derived.FirstOrDefault(d => string.Equals(d.TypeDiscriminator?.ToString(), tag, StringComparison.Ordinal));
                if (hit == null)
                {
                    issues.Add(new("error", path, $"unknown {disc} '{tag}'. Valid: {string.Join(", ", derived.Select(d => d.TypeDiscriminator))}."));
                    return;
                }

                target = hit.DerivedType;
            }

            var known = Properties(target, fmt);
            foreach (var p in el.EnumerateObject())
            {
                if (derived.Count > 0 && p.NameEquals(disc)) continue;
                if (known.TryGetValue(p.Name, out PropertyInfo? pi))
                {
                    Validate(p.Value, pi.PropertyType, fmt, $"{path}.{p.Name}", issues, depth + 1);
                    continue;
                }

                // Computed/read-only members the editor writes out but the loader ignores (e.g. KeyframeCount, Duration): not a mistake.
                if (ReadOnly(target).Contains(p.Name)) continue;

                string? ci = known.Keys.FirstOrDefault(k => string.Equals(k, p.Name, StringComparison.OrdinalIgnoreCase));
                if (ci != null)
                    issues.Add(new("error", $"{path}.{p.Name}", $"wrong case: this format's loader is case-sensitive; use '{ci}'. As written it is ignored."));
                else
                    issues.Add(new("warning", $"{path}.{p.Name}", $"unknown property for {Friendly(target)} (ignored by the engine).{Suggest(p.Name, known.Keys)}"));
            }
        }

        private static void ValidateEnum(JsonElement el, Type enumType, AssetFormat fmt, string path, List<AssetIssue> issues)
        {
            string options = string.Join(", ", Enum.GetNames(enumType).Select(n => $"{n}={Convert.ToInt64(Enum.Parse(enumType, n))}"));
            if (el.ValueKind == JsonValueKind.Number)
            {
                if (!el.TryGetInt64(out long v) || !Enum.IsDefined(enumType, Enum.ToObject(enumType, v)))
                    issues.Add(new("warning", path, $"{el.GetRawText()} is not a defined {enumType.Name} value. Options: {options}"));
                return;
            }

            if (el.ValueKind == JsonValueKind.String)
            {
                if (!fmt.EnumsAsStrings && fmt.Id != "ui")
                    issues.Add(new("error", path, $"this format stores {enumType.Name} as a NUMBER, not a string. Options: {options}"));
                else if (!Enum.TryParse(enumType, el.GetString(), true, out _))
                    issues.Add(new("error", path, $"'{el.GetString()}' is not a {enumType.Name}. Options: {options}"));
                return;
            }

            issues.Add(new("error", path, $"expected a {enumType.Name} value, found {Kind(el)}."));
        }

        internal static Dictionary<string, PropertyInfo> Properties(Type t, AssetFormat fmt)
        {
            var d = new Dictionary<string, PropertyInfo>(fmt.CaseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            foreach (PropertyInfo p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (p.GetIndexParameters().Length > 0 || !p.CanRead) continue;
                if (p.GetCustomAttribute<JsonIgnoreAttribute>() is { Condition: JsonIgnoreCondition.Always }) continue;
                if (!(p.SetMethod?.IsPublic ?? false)) continue;
                string name = p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? p.Name;
                d[name] = p;
            }

            return d;
        }

        private static HashSet<string> ReadOnly(Type t) =>
            t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanRead && !(p.SetMethod?.IsPublic ?? false) && p.GetIndexParameters().Length == 0)
                .Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        private static bool HasCustomConverter(Type t, AssetFormat fmt)
        {
            if (t.GetCustomAttribute<JsonConverterAttribute>() != null) return true;
            foreach (var c in fmt.BuildOptions().Converters)
            {
                if (c is Vector2Converter or Vector3Converter or Vector4Converter or JsonStringEnumConverter) continue;
                if (c.CanConvert(t)) return true;
            }

            return false;
        }

        private static bool IsVector(Type t, out int n)
        {
            n = t == typeof(Vector2) ? 2 : t == typeof(Vector3) ? 3 : t == typeof(Vector4) ? 4 : 0;
            return n > 0;
        }

        private static string Kind(JsonElement e) => e.ValueKind switch
        {
            JsonValueKind.Object => "an object",
            JsonValueKind.Array => "an array",
            JsonValueKind.String => $"the string \"{e.GetString()}\"",
            JsonValueKind.Number => $"the number {e.GetRawText()}",
            JsonValueKind.True or JsonValueKind.False => "a boolean",
            _ => "null"
        };

        public static string Friendly(Type t)
        {
            Type u = Nullable.GetUnderlyingType(t) ?? t;
            if (u == typeof(int)) return "int";
            if (u == typeof(float)) return "float";
            if (u == typeof(double)) return "double";
            if (u == typeof(bool)) return "bool";
            if (u == typeof(string)) return "string";
            if (u == typeof(long)) return "long";
            if (u == typeof(object)) return "any";
            if (u == typeof(Vector2)) return "Vector2[x,y]";
            if (u == typeof(Vector3)) return "Vector3[x,y,z]";
            if (u == typeof(Vector4)) return "Vector4[x,y,z,w]";
            if (u.IsArray) return Friendly(u.GetElementType()!) + "[]";
            if (u.IsGenericType)
                return u.Name.Substring(0, u.Name.IndexOf('`')) + "<" + string.Join(",", u.GetGenericArguments().Select(Friendly)) + ">";
            return u.Name;
        }

        private static string Suggest(string name, IEnumerable<string> known)
        {
            string? best = null;
            int bestD = 3;
            foreach (string k in known)
            {
                int d = Distance(name.ToLowerInvariant(), k.ToLowerInvariant());
                if (d < bestD) { bestD = d; best = k; }
            }

            return best == null ? "" : $" Did you mean '{best}'?";
        }

        private static int Distance(string a, string b)
        {
            var dp = new int[a.Length + 1, b.Length + 1];
            for (int i = 0; i <= a.Length; i++) dp[i, 0] = i;
            for (int j = 0; j <= b.Length; j++) dp[0, j] = j;
            for (int i = 1; i <= a.Length; i++)
                for (int j = 1; j <= b.Length; j++)
                    dp[i, j] = Math.Min(Math.Min(dp[i - 1, j] + 1, dp[i, j - 1] + 1), dp[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            return dp[a.Length, b.Length];
        }

        // ------------------------------------------------------------------ schema description

        /// <summary>Flat type table: every class reachable from <paramref name="root"/> (capped) with property names, type references, defaults and enum values.</summary>
        public static JsonObject Describe(AssetFormat fmt, IReadOnlyCollection<string>? expandOnly, bool all)
        {
            var typeTable = new Dictionary<Type, JsonObject>();
            var enums = new Dictionary<Type, string>();
            var poly = new JsonObject();
            var queue = new Queue<Type>();
            var seen = new HashSet<Type>();

            void Enqueue(Type t)
            {
                Type u = Nullable.GetUnderlyingType(t) ?? t;
                if (u.IsArray) { Enqueue(u.GetElementType()!); return; }
                if (u.IsGenericType)
                {
                    foreach (Type a in u.GetGenericArguments()) Enqueue(a);
                    // Collections (List<T>, Dictionary<,>, ...) are described through their element types; a closed generic CLASS
                    // such as CineKeyframe<Cine3DNodePose> is a real type with its own properties (Time, Easing, Value): describe it too.
                    if (typeof(IEnumerable).IsAssignableFrom(u) || u.IsPrimitive || u.IsEnum) return;
                }
                if (u.IsEnum) { enums[u] = string.Join(", ", Enum.GetNames(u).Select(n => $"{n}={Convert.ToInt64(Enum.Parse(u, n))}")); return; }
                if (u.IsPrimitive || u == typeof(string) || u == typeof(object) || IsVector(u, out _) || u == typeof(decimal) || u == typeof(Guid)) return;
                if (seen.Add(u)) queue.Enqueue(u);
            }

            Enqueue(fmt.Root);
            while (queue.Count > 0 && typeTable.Count < 90)
            {
                Type t = queue.Dequeue();
                var derived = t.GetCustomAttributes<JsonDerivedTypeAttribute>().ToList();
                if (derived.Count > 0)
                {
                    string disc = t.GetCustomAttribute<JsonPolymorphicAttribute>()?.TypeDiscriminatorPropertyName ?? "$type";
                    var variants = new JsonObject();
                    foreach (var d in derived) variants[d.TypeDiscriminator?.ToString() ?? d.DerivedType.Name] = d.DerivedType.Name;
                    poly[Friendly(t)] = new JsonObject { ["discriminator"] = disc, ["variants"] = variants };
                    // Expand every variant when asked for the base, or just the named variants when only they are requested.
                    foreach (var d in derived)
                        if (all || (expandOnly?.Contains(t.Name) ?? false) || (expandOnly?.Contains(d.DerivedType.Name) ?? false)) Enqueue(d.DerivedType);
                    // the (usually abstract) base still lists its own shared properties
                }

                bool expand = t == fmt.Root || all || (expandOnly?.Contains(t.Name) ?? false) || (expandOnly?.Contains(Friendly(t)) ?? false) || expandOnly == null && typeTable.Count < 12;
                var props = new JsonObject();
                object? inst = null;
                if (!t.IsAbstract && t.GetConstructor(Type.EmptyTypes) != null)
                {
                    try { inst = Activator.CreateInstance(t); } catch { /* no defaults */ }
                }

                foreach (var (name, pi) in Properties(t, fmt))
                {
                    string desc = Friendly(pi.PropertyType);
                    Type under = Nullable.GetUnderlyingType(pi.PropertyType) ?? pi.PropertyType;
                    if (under.IsEnum) desc = $"{under.Name} (enum)";
                    if (inst != null)
                    {
                        try
                        {
                            object? v = pi.GetValue(inst);
                            if (v is string s) desc += s.Length > 0 ? $" = \"{s}\"" : " = \"\"";
                            else if (v != null && (under.IsPrimitive || under.IsEnum)) desc += $" = {(under.IsEnum ? Convert.ToInt64(v).ToString() : v is bool b ? (b ? "true" : "false") : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture))}";
                        }
                        catch { /* skip default */ }
                    }

                    props[name] = desc;
                    if (expand) Enqueue(pi.PropertyType);
                }

                typeTable[t] = props;
                if (t != fmt.Root && !expand) { /* listed by name only */ }
            }

            var typesJson = new JsonObject();
            foreach (var (t, props) in typeTable)
            {
                string key = Friendly(t);   // e.g. CineKeyframe<Cine3DNodePose>
                if (typesJson.ContainsKey(key)) key = t.FullName ?? key;
                typesJson[key] = props;
            }

            var enumsJson = new JsonObject();
            foreach (var (t, vals) in enums) enumsJson[t.Name] = vals;

            return new JsonObject
            {
                ["format"] = fmt.Id,
                ["extensions"] = new JsonArray(fmt.Extensions.Select(e => (JsonNode)e).ToArray()),
                ["root"] = fmt.Root.Name,
                ["enumsAre"] = fmt.EnumsAsStrings ? "strings (names)" : "numbers (value in the enums table)",
                ["propertyNames"] = fmt.CaseInsensitive ? "case-insensitive" : "case-SENSITIVE",
                ["types"] = typesJson,
                ["enums"] = enumsJson,
                ["polymorphic"] = poly,
                ["notes"] = fmt.Notes
            };
        }

        // ------------------------------------------------------------------ templates

        /// <summary>Default instance serialized with the format's own options; null-valued properties are dropped (the loader treats them as defaults anyway).</summary>
        public static string SerializeDefault(AssetFormat fmt, object instance, Type? asType = null)
        {
            var opts = fmt.BuildOptions();
            opts.WriteIndented = true;
            string json = JsonSerializer.Serialize(instance, asType ?? instance.GetType(), opts);
            JsonNode? node = JsonNode.Parse(json);
            if (node == null) return json;
            Prune(node);
            return node.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }

        private static void Prune(JsonNode node)
        {
            if (node is JsonObject o)
            {
                foreach (string k in o.Where(kv => kv.Value == null).Select(kv => kv.Key).ToList()) o.Remove(k);
                foreach (var kv in o) if (kv.Value != null) Prune(kv.Value);
            }
            else if (node is JsonArray a)
            {
                foreach (JsonNode? n in a) if (n != null) Prune(n);
            }
        }
    }
}
