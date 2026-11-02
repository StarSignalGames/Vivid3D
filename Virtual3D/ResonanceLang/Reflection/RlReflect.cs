using ResonanceLang.Ast;
using ResonanceLang.Runtime;
using ResonanceLang.Syntax;

namespace ResonanceLang.Reflection;

/// <summary>
/// Full reflection surface for the Resonance script editor: type/member catalogs,
/// completions (RL + HostBridge), and analyze/diagnostics with source spans.
/// </summary>
public sealed class RlReflect
{
    static readonly string[] Keywords =
    {
        "module", "import", "as", "class", "enum", "func", "end", "mut", "virtual", "override",
        "if", "else", "elif", "foreach", "match", "when", "return", "throw", "try", "catch", "finally",
        "await", "get", "set", "property", "new", "self", "this", "base", "and", "or", "not",
        "is", "in", "of", "operator", "ui", "true", "false", "null", "print", "List", "Array"
    };

    readonly ResonanceRT _rt;
    readonly Interpreter _interp;

    public RlReflect(ResonanceRT rt)
    {
        _rt = rt ?? throw new ArgumentNullException(nameof(rt));
        _interp = rt.Interpreter;
    }

    public ResonanceRT Runtime => _rt;
    public IRlHostBridge? HostBridge => _rt.HostBridge;

    public IReadOnlyList<string> ClassNames => _interp.ClassNames.OrderBy(n => n, StringComparer.Ordinal).ToList();
    public IReadOnlyList<string> EnumNames => _interp.EnumNames.OrderBy(n => n, StringComparer.Ordinal).ToList();
    public IReadOnlyCollection<string> LoadedPackages => _rt.LoadedPackages;

    public bool TryGetClass(string name, out RlClassType type) => _interp.TryGetClass(name, out type);
    public bool TryGetEnum(string name, out RlEnumType type) => _interp.TryGetEnum(name, out type);

    /// <summary>Walk RL / C[Type] inheritance until a known host kind (or null).</summary>
    public static string? ResolveRlHostKind(RlClassType? type)
    {
        for (var t = type; t != null; t = t.BaseType)
        {
            if (!string.IsNullOrEmpty(t.ClrBaseName))
            {
                var simple = t.ClrBaseName!.Split('.').Last();
                if (simple is "FPSController" or "GameNode" or "GraphNode" or "GameComponent"
                    or "NodeComponent" or "NodeInteraction")
                    return simple is "GraphNode" ? "GameNode"
                        : simple is "NodeComponent" ? "GameComponent"
                        : simple;
            }
            if (t.Name is "FPSController" or "GameNode" or "GameComponent" or "NodeInteraction")
                return t.Name;
        }
        return null;
    }

    public string? ResolveRlHostKind(string className) =>
        TryGetClass(className, out var t) ? ResolveRlHostKind(t) : null;

    /// <summary>Merged RL + host members for a class (inherited included).</summary>
    public IReadOnlyList<RlSymbolInfo> GetMembers(
        string typeName,
        bool includeHost = true,
        bool includeInherited = true)
    {
        var bag = new Dictionary<string, RlSymbolInfo>(StringComparer.Ordinal);
        if (!TryGetClass(typeName, out var type))
            return Array.Empty<RlSymbolInfo>();

        for (var t = type; t != null; t = includeInherited ? t.BaseType : null)
        {
            foreach (var f in t.Fields)
            {
                if (bag.ContainsKey(f.Name)) continue;
                bag[f.Name] = new RlSymbolInfo(
                    f.Name, RlSymbolKind.Field, RlSymbolSource.Package,
                    typeName: f.TypeName, declaringType: t.Name, isMut: f.IsMut,
                    canRead: true, canWrite: f.IsMut, span: f.Span);
            }

            foreach (var (pname, p) in t.Properties)
            {
                if (bag.ContainsKey(pname)) continue;
                bag[pname] = new RlSymbolInfo(
                    pname, RlSymbolKind.Property, RlSymbolSource.Package,
                    typeName: p.TypeName, declaringType: t.Name,
                    canRead: p.Getter != null, canWrite: p.Setter != null, span: p.Span);
            }

            foreach (var (mname, overloads) in t.Methods)
            {
                if (bag.ContainsKey(mname)) continue;
                var m = overloads[0];
                bag[mname] = new RlSymbolInfo(
                    mname, RlSymbolKind.Method, RlSymbolSource.Package,
                    declaringType: t.Name,
                    parameterTypes: m.Parameters.Select(x => x.TypeName ?? "?").ToList(),
                    requiredParameterCount: m.Parameters.Count(x => x.DefaultValue == null),
                    detail: FormatParams(m.Parameters),
                    span: m.Span);
            }

            if (!includeInherited) break;
        }

        if (includeHost)
            MergeHostMembers(bag, ResolveRlHostKind(type), clrType: null);

        return bag.Values.OrderBy(s => s.Name, StringComparer.Ordinal).ToList();
    }

    void MergeHostMembers(Dictionary<string, RlSymbolInfo> bag, string? rlHostKind, Type? clrType)
    {
        if (HostBridge == null) return;
        if (!HostBridge.TryListMembers(rlHostKind, clrType, out var hostMembers) || hostMembers.Count == 0)
            return;

        foreach (var h in hostMembers)
        {
            if (bag.ContainsKey(h.Name)) continue; // RL wins
            bag[h.Name] = h.Kind == RlHostMemberKind.Method
                ? new RlSymbolInfo(
                    h.Name, RlSymbolKind.HostMethod, RlSymbolSource.Host,
                    typeName: string.IsNullOrEmpty(h.TypeName) ? "void" : h.TypeName,
                    declaringType: h.DeclaringTypeName,
                    canRead: false, canWrite: false,
                    parameterTypes: h.ParameterTypeNames,
                    requiredParameterCount: h.RequiredParameterCount,
                    detail: h.ToString())
                : new RlSymbolInfo(
                    h.Name, RlSymbolKind.HostProperty, RlSymbolSource.Host,
                    typeName: h.TypeName, declaringType: h.DeclaringTypeName,
                    canRead: h.CanRead, canWrite: h.CanWrite,
                    detail: h.ToString());
        }
    }

    /// <summary>Members available on <c>self</c>/<c>this</c> inside <paramref name="enclosingClass"/>.</summary>
    public IReadOnlyList<RlSymbolInfo> GetInstanceMembers(string? enclosingClass, Type? hostClrType = null)
    {
        var bag = new Dictionary<string, RlSymbolInfo>(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(enclosingClass) && TryGetClass(enclosingClass, out var type))
        {
            foreach (var m in GetMembers(enclosingClass, includeHost: false, includeInherited: true))
                bag[m.Name] = m;
            MergeHostMembers(bag, ResolveRlHostKind(type), hostClrType);
        }
        else if (hostClrType != null || HostBridge != null)
        {
            MergeHostMembers(bag, rlHostKind: null, hostClrType);
        }

        return bag.Values.OrderBy(s => s.Name, StringComparer.Ordinal).ToList();
    }

    public IReadOnlyList<RlSymbolInfo> GetKeywords(string? prefix = null)
    {
        IEnumerable<string> q = Keywords;
        if (!string.IsNullOrEmpty(prefix))
            q = q.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        return q.Select(k => new RlSymbolInfo(k, RlSymbolKind.Keyword, RlSymbolSource.Language)).ToList();
    }

    /// <summary>
    /// Walk <paramref name="memberChain"/> (e.g. <c>myNode</c>, <c>myOtherNode</c>) starting from
    /// <paramref name="enclosingClass"/> / locals and return the receiver type for the next dot.
    /// Supports RL fields/properties and host members exposed via HostBridge.
    /// </summary>
    public bool TryResolveMemberChain(
        string? enclosingClass,
        IReadOnlyList<string> memberChain,
        IReadOnlyDictionary<string, string>? locals,
        out string? typeName,
        out Type? hostClrType)
    {
        typeName = enclosingClass;
        hostClrType = null;

        if (memberChain == null || memberChain.Count == 0)
            return !string.IsNullOrEmpty(typeName);

        for (int i = 0; i < memberChain.Count; i++)
        {
            string segment = memberChain[i];
            if (string.IsNullOrEmpty(segment))
            {
                typeName = null;
                hostClrType = null;
                return false;
            }

            if (segment is "this" or "self")
            {
                typeName = enclosingClass;
                hostClrType = null;
                continue;
            }

            if (segment == "base")
            {
                if (!string.IsNullOrEmpty(typeName) && TryGetClass(typeName, out var cur) && cur.BaseType != null)
                    typeName = cur.BaseType.Name;
                hostClrType = null;
                continue;
            }

            // First segment may be a local / parameter typed in the current method.
            if (i == 0 && locals != null && locals.TryGetValue(segment, out var localType)
                && !string.IsNullOrWhiteSpace(localType))
            {
                typeName = localType.Trim();
                hostClrType = ResolveKnownHostClr(typeName);
                continue;
            }

            var members = GetInstanceMembers(typeName, hostClrType);
            var hit = members.FirstOrDefault(m =>
                string.Equals(m.Name, segment, StringComparison.OrdinalIgnoreCase));
            if (hit == null || string.IsNullOrWhiteSpace(hit.TypeName))
            {
                typeName = null;
                hostClrType = null;
                return false;
            }

            typeName = hit.TypeName.Trim();
            // Strip generic/array noise: List&lt;Foo&gt; → keep Foo when possible is out of scope; use raw.
            if (typeName.EndsWith("?", StringComparison.Ordinal))
                typeName = typeName[..^1];
            hostClrType = ResolveKnownHostClr(typeName);
        }

        return !string.IsNullOrEmpty(typeName) || hostClrType != null;
    }

    static readonly Dictionary<string, Type?> HostClrCache = new(StringComparer.Ordinal);

    /// <summary>Well-known Virtual3D host types (assembly name is Virtual3D).</summary>
    static Type? ResolveKnownHostClr(string? typeName)
    {
        if (string.IsNullOrEmpty(typeName)) return null;
        if (HostClrCache.TryGetValue(typeName, out var cached)) return cached;

        string[] candidates = typeName switch
        {
            "GameNode" => new[]
            {
                "Virtual3D.World.GameNode, Virtual3D",
                "Virtual3D.World.GameNode, VirtualEngine"
            },
            "GameComponent" => new[]
            {
                "Virtual3D.World.GameComponent, Virtual3D",
                "Virtual3D.World.GameComponent, VirtualEngine"
            },
            "NodeInteraction" => new[]
            {
                "Virtual3D.World.NodeInteraction, Virtual3D",
                "Virtual3D.World.NodeInteraction, VirtualEngine"
            },
            "GraphNode" => new[]
            {
                "Virtual3D.World.GraphNode, Virtual3D",
                "Virtual3D.World.GraphNode, VirtualEngine"
            },
            "GameObject" => new[]
            {
                "Virtual3D.World.GameObject, Virtual3D",
                "Virtual3D.World.GameObject, VirtualEngine"
            },
            _ => Array.Empty<string>()
        };

        Type? found = null;
        foreach (var aqn in candidates)
        {
            found = Type.GetType(aqn, throwOnError: false);
            if (found != null) break;
        }

        HostClrCache[typeName] = found;
        return found;
    }

    /// <summary>
    /// Completions for the script editor. Pass the enclosing class when the caret is
    /// inside a method; set <paramref name="afterDot"/> when completing <c>this.</c>/<c>expr.</c>.
    /// </summary>
    public IReadOnlyList<RlSymbolInfo> GetCompletions(
        string? enclosingClass,
        string? prefix = null,
        bool afterDot = false,
        string? receiverTypeHint = null,
        Type? hostClrType = null)
    {
        var list = new List<RlSymbolInfo>();
        bool Match(string name) =>
            string.IsNullOrEmpty(prefix) ||
            name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

        if (afterDot)
        {
            var typeName = receiverTypeHint ?? enclosingClass;
            var clr = hostClrType ?? ResolveKnownHostClr(typeName);
            foreach (var m in GetInstanceMembers(typeName, clr))
            {
                if (Match(m.Name)) list.Add(m);
            }
            return list;
        }

        list.AddRange(GetKeywords(prefix));

        foreach (var name in ClassNames)
            if (Match(name))
                list.Add(new RlSymbolInfo(name, RlSymbolKind.Type, RlSymbolSource.Package));

        foreach (var name in EnumNames)
            if (Match(name) && TryGetEnum(name, out var et))
            {
                list.Add(new RlSymbolInfo(name, RlSymbolKind.Enum, RlSymbolSource.Package));
                foreach (var em in et.Members.Keys)
                    if (Match(em))
                        list.Add(new RlSymbolInfo(em, RlSymbolKind.EnumMember, RlSymbolSource.Package,
                            declaringType: name, detail: $"{name}.{em}"));
            }

        foreach (var pkg in LoadedPackages)
            if (Match(pkg))
                list.Add(new RlSymbolInfo(pkg, RlSymbolKind.Module, RlSymbolSource.Package));

        if (!string.IsNullOrEmpty(enclosingClass))
        {
            foreach (var m in GetInstanceMembers(enclosingClass, hostClrType))
                if (Match(m.Name))
                    list.Add(m);
        }

        return list
            .GroupBy(s => s.Name, StringComparer.Ordinal)
            .Select(g => g.First())
            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Parse + semantic diagnostics for a buffer (does not execute).</summary>
    public RlAnalysisResult Analyze(
        string source,
        string? filePath = null,
        string? preferredClass = null,
        Type? hostClrType = null)
    {
        var parse = Resonance.Parse(source, filePath);
        var diagnostics = parse.Diagnostics.ToList();

        // Soft-load declarations into a side interpreter snapshot is heavy; analyze AST
        // against the already-loaded runtime types (engine packs + previously loaded scripts).
        var semantic = new RlSemanticAnalyzer(this, hostClrType);
        diagnostics.AddRange(semantic.Analyze(parse.Module, preferredClass));

        var symbols = OutlineSymbols(parse.Module);
        return new RlAnalysisResult(parse, diagnostics, symbols);
    }

    public IReadOnlyList<RlSymbolInfo> OutlineSymbols(ModuleSyntax? module)
    {
        if (module == null) return Array.Empty<RlSymbolInfo>();
        var list = new List<RlSymbolInfo>();
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case ClassDecl c:
                    list.Add(new RlSymbolInfo(c.Name, RlSymbolKind.Type, RlSymbolSource.Script,
                        declaringType: c.BaseName, span: c.Span,
                        detail: c.BaseName != null ? $"class {c.Name} < {c.BaseName}" : $"class {c.Name}"));
                    foreach (var m in c.Members)
                    {
                        switch (m)
                        {
                            case FieldDecl f:
                                list.Add(new RlSymbolInfo(f.Name, RlSymbolKind.Field, RlSymbolSource.Script,
                                    typeName: f.TypeName, declaringType: c.Name, isMut: f.IsMut,
                                    canWrite: f.IsMut, span: f.Span));
                                break;
                            case PropertyDecl p:
                                list.Add(new RlSymbolInfo(p.Name, RlSymbolKind.Property, RlSymbolSource.Script,
                                    typeName: p.TypeName, declaringType: c.Name, span: p.Span));
                                break;
                            case FuncDecl fn:
                                list.Add(new RlSymbolInfo(fn.Name, RlSymbolKind.Method, RlSymbolSource.Script,
                                    declaringType: c.Name,
                                    parameterTypes: fn.Parameters.Select(x => x.TypeName ?? "?").ToList(),
                                    requiredParameterCount: fn.Parameters.Count(x => x.DefaultValue == null),
                                    detail: FormatParams(fn.Parameters), span: fn.Span));
                                break;
                        }
                    }
                    break;
                case EnumDecl e:
                    list.Add(new RlSymbolInfo(e.Name, RlSymbolKind.Enum, RlSymbolSource.Script, span: e.Span));
                    foreach (var (n, sp) in e.Members)
                        list.Add(new RlSymbolInfo(n, RlSymbolKind.EnumMember, RlSymbolSource.Script,
                            declaringType: e.Name, span: sp));
                    break;
                case FuncDecl fn:
                    list.Add(new RlSymbolInfo(fn.Name, RlSymbolKind.Function, RlSymbolSource.Script,
                        parameterTypes: fn.Parameters.Select(x => x.TypeName ?? "?").ToList(),
                        requiredParameterCount: fn.Parameters.Count(x => x.DefaultValue == null),
                        detail: FormatParams(fn.Parameters), span: fn.Span));
                    break;
            }
        }
        return list;
    }

    static string FormatParams(IReadOnlyList<ParameterSyntax> ps) =>
        "(" + string.Join(", ", ps.Select(p =>
            (p.TypeName != null ? p.TypeName + " " : "") + (p.IsMut ? "mut " : "") + p.Name)) + ")";
}

public sealed class RlAnalysisResult
{
    public RlAnalysisResult(
        ParseResult parse,
        IReadOnlyList<Diagnostic> diagnostics,
        IReadOnlyList<RlSymbolInfo> symbols)
    {
        Parse = parse;
        Diagnostics = diagnostics;
        Symbols = symbols;
    }

    public ParseResult Parse { get; }
    public IReadOnlyList<Diagnostic> Diagnostics { get; }
    public IReadOnlyList<RlSymbolInfo> Symbols { get; }
    public bool Success => Diagnostics.All(d => d.Severity != DiagnosticSeverity.Error);
    public IEnumerable<Diagnostic> Errors => Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error);
    public IEnumerable<Diagnostic> Warnings => Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Warning);
}
