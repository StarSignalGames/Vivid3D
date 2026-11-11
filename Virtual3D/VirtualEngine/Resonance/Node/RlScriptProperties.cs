using System.Globalization;
using System.Text.Json;
using OpenTK.Mathematics;
using ResonanceLang.Runtime;
using Virtual3D.Core;
using Virtual3D.World;

namespace VirtualEngine.Resonance;

public enum RlExposedKind
{
    Float,
    Bool,
    String,
    Vec2,
    Vec3,
    Vec4,
    NodeRef,
}

public sealed class RlExposedField
{
    public required string Name { get; init; }
    public required RlExposedKind Kind { get; init; }
    /// <summary>For <see cref="RlExposedKind.NodeRef"/> — RL class name filter (subclasses OK).</summary>
    public string? NodeClassFilter { get; init; }
    public bool IsMut { get; init; } = true;
}

/// <summary>
/// Mirrors RL instance fields into editor-friendly values (float / Vec / GraphNode refs)
/// and syncs both ways around RL calls.
/// </summary>
public sealed class RlScriptProperties
{
    static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = false };

    readonly List<RlExposedField> _schema = new();
    readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> _nodeRefIds = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Caps hot-path StableId DFS when a ref id never resolves (missing node).</summary>
    int _nodeRefResolveAttempts;

    public IReadOnlyList<RlExposedField> Schema => _schema;

    public string ToJson()
    {
        var bag = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var field in _schema)
        {
            if (!_values.TryGetValue(field.Name, out var val) || val == null)
            {
                if (field.Kind == RlExposedKind.NodeRef &&
                    _nodeRefIds.TryGetValue(field.Name, out var id) &&
                    !string.IsNullOrEmpty(id))
                {
                    bag[field.Name] = "ref_node:id:" + id;
                }
                continue;
            }

            bag[field.Name] = field.Kind switch
            {
                RlExposedKind.Float => Convert.ToSingle(val, CultureInfo.InvariantCulture),
                RlExposedKind.Bool => Convert.ToBoolean(val, CultureInfo.InvariantCulture),
                RlExposedKind.String => val.ToString(),
                RlExposedKind.Vec2 when val is Vector2 v2 => new { v2.X, v2.Y },
                RlExposedKind.Vec3 when val is Vector3 v3 => new { v3.X, v3.Y, v3.Z },
                RlExposedKind.Vec4 when val is Vector4 v4 => new { v4.X, v4.Y, v4.Z, v4.W },
                RlExposedKind.NodeRef when val is GraphNode gn =>
                    "ref_node:id:" + (string.IsNullOrEmpty(gn.StableId) ? "" : gn.StableId),
                _ => val.ToString()
            };
        }

        return JsonSerializer.Serialize(bag, JsonOpts);
    }

    public void LoadJson(string? json)
    {
        _nodeRefIds.Clear();
        if (string.IsNullOrWhiteSpace(json) || json == "{}")
            return;

        try
        {
            using var doc = JsonDocument.Parse(json);
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                var field = _schema.FirstOrDefault(f => f.Name == prop.Name);
                if (field == null) continue;
                ApplyJsonValue(field, prop.Value);
            }
        }
        catch (Exception ex)
        {
            EngineDiagnostics.PrintError($"[RL props] Failed to parse ScriptPropsJson: {ex.Message}");
        }
    }

    void ApplyJsonValue(RlExposedField field, JsonElement el)
    {
        switch (field.Kind)
        {
            case RlExposedKind.Float:
                if (TryReadFloat(el, out var f)) _values[field.Name] = f;
                break;
            case RlExposedKind.Bool:
                if (TryReadBool(el, out var b)) _values[field.Name] = b;
                break;
            case RlExposedKind.String:
                _values[field.Name] = el.ValueKind switch
                {
                    JsonValueKind.String => el.GetString() ?? "",
                    JsonValueKind.Null => "",
                    _ => el.ToString()
                };
                break;
            case RlExposedKind.Vec2:
                _values[field.Name] = ReadVec2(el);
                break;
            case RlExposedKind.Vec3:
                _values[field.Name] = ReadVec3(el);
                break;
            case RlExposedKind.Vec4:
                _values[field.Name] = ReadVec4(el);
                break;
            case RlExposedKind.NodeRef:
                if (el.ValueKind == JsonValueKind.String)
                {
                    var s = el.GetString() ?? "";
                    if (s.StartsWith("ref_node:id:", StringComparison.Ordinal))
                        _nodeRefIds[field.Name] = s["ref_node:id:".Length..];
                    else if (s.StartsWith("ref_node:", StringComparison.Ordinal))
                        _nodeRefIds[field.Name] = s["ref_node:".Length..];
                    else if (!string.IsNullOrEmpty(s))
                        _nodeRefIds[field.Name] = s;
                }
                break;
        }
    }

    /// <summary>Scene bags often store numbers as strings; accept Number or parseable String.</summary>
    static bool TryReadFloat(JsonElement el, out float value)
    {
        value = 0;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var d))
        {
            value = (float)d;
            return true;
        }
        if (el.ValueKind == JsonValueKind.String)
        {
            var s = el.GetString();
            if (!string.IsNullOrWhiteSpace(s) &&
                float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                return true;
        }
        return false;
    }

    static bool TryReadBool(JsonElement el, out bool value)
    {
        value = false;
        if (el.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            value = el.GetBoolean();
            return true;
        }
        if (el.ValueKind == JsonValueKind.String)
        {
            var s = el.GetString();
            if (bool.TryParse(s, out value)) return true;
            if (string.Equals(s, "1", StringComparison.Ordinal)) { value = true; return true; }
            if (string.Equals(s, "0", StringComparison.Ordinal)) { value = false; return true; }
        }
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var d))
        {
            value = d != 0;
            return true;
        }
        return false;
    }

    static float ReadFloatProp(JsonElement el, string name, float fallback = 0)
    {
        if (!el.TryGetProperty(name, out var pe) &&
            !el.TryGetProperty(char.ToLowerInvariant(name[0]) + name[1..], out pe))
            return fallback;
        return TryReadFloat(pe, out var f) ? f : fallback;
    }

    static Vector2 ReadVec2(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.String)
        {
            // "x,y" fallback
            var parts = (el.GetString() ?? "").Split(',', StringSplitOptions.TrimEntries);
            float x = parts.Length > 0 && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var px) ? px : 0;
            float y = parts.Length > 1 && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var py) ? py : 0;
            return new Vector2(x, y);
        }
        return new Vector2(ReadFloatProp(el, "X"), ReadFloatProp(el, "Y"));
    }

    static Vector3 ReadVec3(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.String)
        {
            var parts = (el.GetString() ?? "").Split(',', StringSplitOptions.TrimEntries);
            float x = parts.Length > 0 && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var px) ? px : 0;
            float y = parts.Length > 1 && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var py) ? py : 0;
            float z = parts.Length > 2 && float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var pz) ? pz : 0;
            return new Vector3(x, y, z);
        }
        return new Vector3(ReadFloatProp(el, "X"), ReadFloatProp(el, "Y"), ReadFloatProp(el, "Z"));
    }

    static Vector4 ReadVec4(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.String)
        {
            var parts = (el.GetString() ?? "").Split(',', StringSplitOptions.TrimEntries);
            float x = parts.Length > 0 && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var px) ? px : 0;
            float y = parts.Length > 1 && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var py) ? py : 0;
            float z = parts.Length > 2 && float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var pz) ? pz : 0;
            float w = parts.Length > 3 && float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var pw) ? pw : 1;
            return new Vector4(x, y, z, w);
        }
        return new Vector4(
            ReadFloatProp(el, "X"),
            ReadFloatProp(el, "Y"),
            ReadFloatProp(el, "Z"),
            ReadFloatProp(el, "W", 1));
    }

    public void RebuildSchemaFrom(RlClassType type)
    {
        _schema.Clear();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var t = type; t != null; t = t.BaseType)
        {
            // Skip engine Node base stubs — only user fields
            if (t.Name is "GameNode" or "GameComponent" or "NodeInteraction")
                continue;

            foreach (var field in t.Fields)
            {
                if (string.IsNullOrEmpty(field.Name) || field.Name.StartsWith('_'))
                    continue;
                if (!seen.Add(field.Name))
                    continue;

                var exposed = Classify(field.TypeName, field.Name, field.IsMut);
                if (exposed != null)
                {
                    _schema.Add(exposed);
                    if (!_values.ContainsKey(field.Name))
                        _values[field.Name] = DefaultValue(exposed);
                }
            }
        }
    }

    static RlExposedField? Classify(string? typeName, string name, bool isMut)
    {
        var t = (typeName ?? "").Trim();
        var simple = t.Contains('.') ? t[(t.LastIndexOf('.') + 1)..] : t;

        if (string.IsNullOrEmpty(simple) ||
            simple is "float" or "double" or "int" or "number")
        {
            // Untyped `mut TopNode = null` must not become Float — scene bags store ref_node ids.
            if (string.IsNullOrEmpty(simple) && LooksLikeNodeRefName(name))
            {
                // GraphNode filter — lids/markers are often TransformNode, not GameNode.
                return new RlExposedField
                {
                    Name = name, Kind = RlExposedKind.NodeRef, NodeClassFilter = "GraphNode", IsMut = isMut
                };
            }
            // Untyped mut fields otherwise default to float (spinSpeed, Amount, …).
            return new RlExposedField { Name = name, Kind = RlExposedKind.Float, IsMut = isMut };
        }

        return simple switch
        {
            "bool" => new RlExposedField { Name = name, Kind = RlExposedKind.Bool, IsMut = isMut },
            "string" => new RlExposedField { Name = name, Kind = RlExposedKind.String, IsMut = isMut },
            "Vec2" => new RlExposedField { Name = name, Kind = RlExposedKind.Vec2, IsMut = isMut },
            "Vec3" => new RlExposedField { Name = name, Kind = RlExposedKind.Vec3, IsMut = isMut },
            "Vec4" => new RlExposedField { Name = name, Kind = RlExposedKind.Vec4, IsMut = isMut },
            "GameComponent" or "NodeInteraction" => null,
            "GameNode" => new RlExposedField
            {
                Name = name, Kind = RlExposedKind.NodeRef, NodeClassFilter = "GameNode", IsMut = isMut
            },
            _ => IsLikelyNodeType(simple)
                ? new RlExposedField
                {
                    Name = name, Kind = RlExposedKind.NodeRef, NodeClassFilter = simple, IsMut = isMut
                }
                : new RlExposedField { Name = name, Kind = RlExposedKind.Float, IsMut = isMut }
        };
    }

    /// <summary>Heuristic: user GameNode subclasses are PascalCase and not Maths vectors.</summary>
    static bool IsLikelyNodeType(string simple) =>
        simple.Length > 0
        && char.IsUpper(simple[0])
        && simple is not ("Vec2" or "Vec3" or "Vec4" or "Matrix3" or "Matrix4");

    /// <summary>Untyped fields that are almost always GraphNode refs in scene props.</summary>
    static bool LooksLikeNodeRefName(string name) =>
        name.EndsWith("Node", StringComparison.Ordinal)
        || name.EndsWith("Ref", StringComparison.Ordinal)
        || name is "Owner" or "Target" or "Area" or "Speaker" or "Recipient" or "Item";

    static object? DefaultValue(RlExposedField f) => f.Kind switch
    {
        RlExposedKind.Float => 0f,
        RlExposedKind.Bool => false,
        RlExposedKind.String => "",
        RlExposedKind.Vec2 => null,
        RlExposedKind.Vec3 => null,
        RlExposedKind.Vec4 => null,
        RlExposedKind.NodeRef => null,
        _ => null
    };

    public object? Get(string name) =>
        _values.TryGetValue(name, out var v) ? v : null;

    public void Set(string name, object? value)
    {
        _values[name] = value;
        if (value is GraphNode gn)
        {
            gn.EnsureStableId();
            _nodeRefIds[name] = gn.StableId;
        }
        else if (value == null)
            _nodeRefIds.Remove(name);
    }

    /// <summary>
    /// True when a NodeRef still has a stable-id but no live <see cref="GraphNode"/> in
    /// <see cref="_values"/> — CallRl must Resolve before Push. Once resolved, hot
    /// UpdateInteraction can skip the DFS FindNodeByStableId every frame.
    /// </summary>
    public bool NeedsNodeRefResolve
    {
        get
        {
            if (_nodeRefResolveAttempts >= 90)
                return false;
            for (int i = 0; i < _schema.Count; i++)
            {
                var exposed = _schema[i];
                if (exposed.Kind != RlExposedKind.NodeRef)
                    continue;
                if (_values.TryGetValue(exposed.Name, out var existing) && existing is GraphNode)
                    continue;
                if (_nodeRefIds.TryGetValue(exposed.Name, out var id) && !string.IsNullOrEmpty(id))
                    return true;
            }
            return false;
        }
    }

    public void ResolveNodeRefs(GameGraph? graph)
    {
        if (graph == null) return;
        bool pending = false;
        foreach (var field in _schema)
        {
            if (field.Kind != RlExposedKind.NodeRef) continue;
            if (_values.TryGetValue(field.Name, out var existing) && existing is GraphNode)
                continue;
            if (!_nodeRefIds.TryGetValue(field.Name, out var id) || string.IsNullOrEmpty(id))
                continue;
            var node = SceneSerializer.FindNodeByStableId(graph, id);
            if (node != null)
                _values[field.Name] = node;
            else
                pending = true;
        }
        if (pending)
            _nodeRefResolveAttempts++;
        else
            _nodeRefResolveAttempts = 0;
    }

    public static bool IsRlClassOrSubclass(GraphNode? node, string? classFilter)
    {
        if (node == null || string.IsNullOrEmpty(classFilter))
            return false;
        if (string.Equals(classFilter, "GraphNode", StringComparison.Ordinal))
            return true;
        if (string.Equals(classFilter, "GameNode", StringComparison.Ordinal))
            return node is GameNode;
        if (string.Equals(classFilter, "FPSController", StringComparison.Ordinal))
            return node is FPSController;
        if (string.Equals(classFilter, "TransformNode", StringComparison.Ordinal))
            return node is TransformNode;

        string? className = null;
        if (node is RlFpsController rlFps)
            className = rlFps.ClassName;
        else if (node is RlGameNode rl)
            className = rl.ClassName;
        else
            return false;

        if (string.Equals(className, classFilter, StringComparison.Ordinal))
            return true;

        // Walk RL inheritance if bound
        if (!string.IsNullOrEmpty(className) &&
            ResonanceSession.Current.Runtime.TryGetClass(className, out var type))
        {
            for (var t = type; t != null; t = t.BaseType)
            {
                if (string.Equals(t.Name, classFilter, StringComparison.Ordinal))
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A saved "" is the schema default, not an authored clear, when the script
    /// field was declared with a string. Put that initializer back so the next save keeps it.
    /// </summary>
    public bool RestoreBlankStringsFromInstance(RlObject? instance)
    {
        if (instance == null) return false;
        bool restored = false;
        foreach (var field in _schema)
        {
            if (field.Kind != RlExposedKind.String)
                continue;
            var saved = _values.TryGetValue(field.Name, out var val) ? val?.ToString() ?? "" : "";
            if (!string.IsNullOrEmpty(saved))
                continue;
            if (!instance.Fields.TryGetValue(field.Name, out var rv) || rv.Kind != RlValueKind.String)
                continue;
            var live = rv.AsString();
            if (string.IsNullOrEmpty(live))
                continue;
            _values[field.Name] = live;
            restored = true;
        }
        return restored;
    }

    /// <summary>Push mirrored editor values into the live RL instance (and wire node-ref proxies).</summary>
    public void PushToInstance(RlObject? instance, GameGraph? graph)
    {
        if (instance == null) return;
        ResolveNodeRefs(graph);
        foreach (var field in _schema)
        {
            if (!_values.TryGetValue(field.Name, out var val))
                continue;

            switch (field.Kind)
            {
                case RlExposedKind.Float:
                    instance.Fields[field.Name] = RlValue.FromNumber(Convert.ToDouble(val ?? 0f));
                    break;
                case RlExposedKind.Bool:
                    instance.Fields[field.Name] = RlValue.FromBool(Convert.ToBoolean(val ?? false));
                    break;
                case RlExposedKind.String:
                    instance.Fields[field.Name] = RlValue.FromString(val?.ToString() ?? "");
                    break;
                case RlExposedKind.Vec2:
                    // Null host value must not wipe RL field initializers (e.g. OpenEulerDegrees).
                    if (val is Vector2 v2)
                        instance.Fields[field.Name] = MakeVec("Vec2", v2.X, v2.Y);
                    break;
                case RlExposedKind.Vec3:
                    if (val is Vector3 v3)
                        instance.Fields[field.Name] = MakeVec("Vec3", v3.X, v3.Y, v3.Z);
                    break;
                case RlExposedKind.Vec4:
                    if (val is Vector4 v4)
                        instance.Fields[field.Name] = MakeVec("Vec4", v4.X, v4.Y, v4.Z, v4.W);
                    break;
                case RlExposedKind.NodeRef:
                    if (val is RlFpsController otherFps && otherFps.EnsureBound() && otherFps.TryGetInstance(out var fpsInst))
                    {
                        fpsInst.Host = otherFps;
                        otherFps.ScriptProperties.PushToInstance(fpsInst, otherFps.Graph);
                        instance.Fields[field.Name] = RlValue.FromObject(fpsInst);
                    }
                    else if (val is RlGameNode otherRl && otherRl.EnsureBound() && otherRl.TryGetInstance(out var otherInst))
                    {
                        otherInst.Host = otherRl;
                        otherRl.ScriptProperties.PushToInstance(otherInst, otherRl.Graph);
                        instance.Fields[field.Name] = RlValue.FromObject(otherInst);
                    }
                    else if (val is GraphNode gn)
                    {
                        // Reuse proxy when Host already matches — avoids per-frame RlObject alloc.
                        if (instance.Fields.TryGetValue(field.Name, out var existingProxy)
                            && existingProxy.Kind == RlValueKind.Object
                            && ReferenceEquals(existingProxy.AsObject()?.Host, gn))
                            break;
                        instance.Fields[field.Name] = MakeNodeProxy(gn);
                    }
                    else
                    {
                        // Do not wipe a live EnsureLidRef / EnsureClimbRefs assignment.
                        if (instance.Fields.TryGetValue(field.Name, out var keep)
                            && keep.Kind == RlValueKind.Object
                            && keep.AsObject()?.Host is GraphNode)
                            break;
                        instance.Fields[field.Name] = RlValue.Null;
                    }
                    break;
            }
        }
    }

    /// <summary>
    /// Pull mirrored fields back from RL after a call. NodeRefs are taken from proxy Host
    /// so EnsureLidRef / EnsureClimbRefs persist across the next PushToInstance.
    /// </summary>
    public void PullFromInstance(RlObject? instance)
    {
        if (instance == null) return;
        foreach (var field in _schema)
        {
            if (!instance.Fields.TryGetValue(field.Name, out var rv)) continue;

            switch (field.Kind)
            {
                case RlExposedKind.Float:
                    try { _values[field.Name] = (float)rv.AsNumber(); } catch { }
                    break;
                case RlExposedKind.Bool:
                    _values[field.Name] = rv.AsBool();
                    break;
                case RlExposedKind.String:
                    _values[field.Name] = rv.AsString();
                    break;
                case RlExposedKind.Vec2 when rv.Kind == RlValueKind.Object:
                    _values[field.Name] = ReadRlVec2(rv.AsObject());
                    break;
                case RlExposedKind.Vec3 when rv.Kind == RlValueKind.Object:
                    _values[field.Name] = ReadRlVec3(rv.AsObject());
                    break;
                case RlExposedKind.Vec4 when rv.Kind == RlValueKind.Object:
                    _values[field.Name] = ReadRlVec4(rv.AsObject());
                    break;
                case RlExposedKind.NodeRef:
                    if (rv.Kind == RlValueKind.Object
                        && rv.AsObject()?.Host is GraphNode gn)
                    {
                        gn.EnsureStableId();
                        _values[field.Name] = gn;
                        _nodeRefIds[field.Name] = gn.StableId;
                    }
                    else if (rv.Kind == RlValueKind.Null)
                    {
                        _values[field.Name] = null;
                        _nodeRefIds.Remove(field.Name);
                    }
                    break;
            }
        }
    }

    static Vector2 ReadRlVec2(RlObject o) =>
        new(FieldF(o, "x"), FieldF(o, "y"));

    static Vector3 ReadRlVec3(RlObject o) =>
        new(FieldF(o, "x"), FieldF(o, "y"), FieldF(o, "z"));

    static Vector4 ReadRlVec4(RlObject o) =>
        new(FieldF(o, "x"), FieldF(o, "y"), FieldF(o, "z"), FieldF(o, "w"));

    static float FieldF(RlObject o, string n) =>
        o.Fields.TryGetValue(n, out var v) ? (float)v.AsNumber() : 0f;

    static RlValue MakeVec(string typeName, params float[] comps)
    {
        var rt = ResonanceSession.Current.Runtime;
        if (!rt.TryNew(typeName, out var obj))
            return RlValue.Null;

        if (comps.Length > 0) obj.Fields["x"] = RlValue.FromNumber(comps[0]);
        if (comps.Length > 1) obj.Fields["y"] = RlValue.FromNumber(comps[1]);
        if (comps.Length > 2) obj.Fields["z"] = RlValue.FromNumber(comps[2]);
        if (comps.Length > 3) obj.Fields["w"] = RlValue.FromNumber(comps[3]);
        return RlValue.FromObject(obj);
    }

    /// <summary>After an RL call, pull mirrored fields from any linked Rl* node refs.</summary>
    public void PullLinkedNodeRefs()
    {
        foreach (var field in _schema)
        {
            if (field.Kind != RlExposedKind.NodeRef) continue;
            if (_values.TryGetValue(field.Name, out var val) && val is RlFpsController otherFps &&
                otherFps.TryGetInstance(out var fpsInst))
            {
                otherFps.ScriptProperties.PullFromInstance(fpsInst);
            }
            else if (_values.TryGetValue(field.Name, out val) && val is RlGameNode other &&
                other.TryGetInstance(out var inst))
            {
                other.ScriptProperties.PullFromInstance(inst);
            }
        }
    }

    static RlValue MakeNodeProxy(GraphNode node)
    {
        // Host-backed proxy — C# properties/methods resolve via CsReflectBridge.
        var rt = ResonanceSession.Current.Runtime;
        if (rt.TryGetClass("GameNode", out var gnType))
        {
            var proxy = new RlObject(gnType) { Host = node };
            return RlValue.FromObject(proxy);
        }
        return RlValue.FromString(node.Name ?? "");
    }
}
