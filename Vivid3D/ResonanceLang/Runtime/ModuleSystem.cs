using ResonanceLang.Ast;
using ResonanceLang.Syntax;

namespace ResonanceLang.Runtime;

/// <summary>
/// Package layout (one or more roots):
/// <code>
/// mods/
///   Maths/
///     vec3.mod
///     matrix4.mod
/// </code>
/// </summary>
public sealed class ModuleSystem
{
    readonly Interpreter _interpreter;
    readonly List<string> _roots = new();
    readonly HashSet<string> _loading = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, RlModulePackage> _packages = new(StringComparer.OrdinalIgnoreCase);
    readonly List<Diagnostic> _diagnostics = new();

    public ModuleSystem(Interpreter interpreter, IEnumerable<string?> modsDirectories)
    {
        _interpreter = interpreter;
        foreach (var dir in modsDirectories)
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            var full = Path.GetFullPath(dir);
            if (Directory.Exists(full) && !_roots.Contains(full, StringComparer.OrdinalIgnoreCase))
                _roots.Add(full);
        }
    }

    public IReadOnlyList<string> ModsDirectories => _roots;
    public IReadOnlyList<Diagnostic> Diagnostics => _diagnostics;
    public IReadOnlyDictionary<string, RlModulePackage> Packages => _packages;

    public void LoadAllPackages()
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in _roots)
        {
            if (!Directory.Exists(root)) continue;
            foreach (var dir in Directory.GetDirectories(root))
            {
                var name = Path.GetFileName(dir);
                if (string.IsNullOrEmpty(name)) continue;
                if (!Directory.EnumerateFiles(dir, "*.mod", SearchOption.TopDirectoryOnly).Any())
                    continue;
                names.Add(name);
            }
        }

        foreach (var name in names)
            EnsurePackage(name);
    }

    public void LoadEntry(ModuleSyntax entry)
    {
        foreach (var import in entry.Imports)
            ApplyImport(import);

        _interpreter.LoadDeclarations(entry);
    }

    public RlModulePackage EnsurePackage(string packageName)
    {
        if (_packages.TryGetValue(packageName, out var existing))
            return existing;

        if (_roots.Count == 0)
            throw new RlRuntimeException(
                $"Cannot load module '{packageName}': no mods directories configured.");

        string? folder = null;
        foreach (var root in _roots)
        {
            var candidate = Path.Combine(root, packageName);
            if (Directory.Exists(candidate) &&
                Directory.EnumerateFiles(candidate, "*.mod", SearchOption.TopDirectoryOnly).Any())
            {
                folder = candidate;
                break;
            }
        }

        if (folder == null)
            throw new RlRuntimeException(
                $"Module package folder not found: mods/{packageName}/ (searched: {string.Join(", ", _roots)})");

        var modFiles = Directory.GetFiles(folder, "*.mod", SearchOption.TopDirectoryOnly)
            .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (!_loading.Add(packageName))
            throw new RlRuntimeException($"Circular module import involving '{packageName}'");

        try
        {
            var package = new RlModulePackage(packageName);
            _packages[packageName] = package;

            foreach (var file in modFiles)
            {
                var source = File.ReadAllText(file);
                var parsed = Resonance.Parse(source, file);
                foreach (var d in parsed.Diagnostics)
                    _diagnostics.Add(d);

                if (!parsed.Success)
                    throw new RlRuntimeException($"Failed to parse module file '{file}'");

                foreach (var import in parsed.Module.Imports)
                    ApplyImport(import);

                _interpreter.LoadDeclarations(parsed.Module);
                CaptureExports(package, parsed.Module);
            }

            _interpreter.DefineGlobal(packageName, RlValue.FromModule(package), isMut: false);
            foreach (var (exportName, value) in package.Exports)
                _interpreter.DefineGlobal(exportName, value, isMut: false);

            return package;
        }
        finally
        {
            _loading.Remove(packageName);
        }
    }

    void ApplyImport(ImportDecl import)
    {
        if (import.Path.Count == 0)
            throw new RlRuntimeException("Empty import path");

        var packageName = import.Path[0];
        var package = EnsurePackage(packageName);

        if (import.Path.Count == 1)
        {
            var name = import.Alias ?? packageName;
            _interpreter.DefineGlobal(name, RlValue.FromModule(package), isMut: false);
            return;
        }

        var symbol = import.Path[^1];
        if (!package.Exports.TryGetValue(symbol, out var export))
        {
            throw new RlRuntimeException(
                $"Module '{packageName}' has no export '{symbol}'. Exports: {string.Join(", ", package.Exports.Keys)}");
        }

        var bindName = import.Alias ?? symbol;
        _interpreter.DefineGlobal(bindName, export, isMut: false);
    }

    void CaptureExports(RlModulePackage package, ModuleSyntax mod)
    {
        foreach (var decl in mod.Declarations)
        {
            switch (decl)
            {
                case EnumDecl e:
                    if (_interpreter.TryGetGlobal(e.Name, out var ev))
                        package.Exports[e.Name] = ev;
                    break;
                case ClassDecl c:
                    if (_interpreter.TryGetGlobal(c.Name, out var cv))
                        package.Exports[c.Name] = cv;
                    break;
                case FuncDecl f:
                    if (_interpreter.TryGetFunctionValue(f.Name, out var fv))
                        package.Exports[f.Name] = fv;
                    break;
            }
        }
    }

    public static string? ResolveModsDirectory(string? explicitPath, string? scriptPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            var full = Path.GetFullPath(explicitPath);
            if (Directory.Exists(full))
                return full;
        }

        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(scriptPath))
        {
            var scriptDir = Path.GetDirectoryName(Path.GetFullPath(scriptPath))!;
            candidates.Add(Path.Combine(scriptDir, "mods"));
            candidates.Add(Path.GetFullPath(Path.Combine(scriptDir, "..", "mods")));
            candidates.Add(Path.GetFullPath(Path.Combine(scriptDir, "..", "..", "mods")));
            candidates.Add(Path.GetFullPath(Path.Combine(scriptDir, "..", "..", "..", "mods")));
        }

        candidates.Add(Path.Combine(AppContext.BaseDirectory, "mods"));
        candidates.Add(Path.Combine(Directory.GetCurrentDirectory(), "mods"));

        foreach (var c in candidates)
        {
            if (Directory.Exists(c))
                return Path.GetFullPath(c);
        }

        return !string.IsNullOrWhiteSpace(explicitPath) ? Path.GetFullPath(explicitPath) : null;
    }
}

public sealed class RlModulePackage
{
    public RlModulePackage(string name) => Name = name;

    public string Name { get; }
    public Dictionary<string, RlValue> Exports { get; } = new(StringComparer.Ordinal);

    public override string ToString() => $"<module {Name}>";
}
