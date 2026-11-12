using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using ResonanceLang;
using ResonanceLang.Runtime;
using VirtualEngine.Resonance;

namespace ResonanceLsp;

/// <summary>Holds the shared ResonanceRT, open buffers, and workspace roots.</summary>
public sealed class WorkspaceService
{
    readonly ILogger<WorkspaceService> _log;
    readonly object _rtLock = new();
    ResonanceRT? _rt;
    readonly ConcurrentDictionary<string, string> _docs = new(StringComparer.OrdinalIgnoreCase);
    readonly List<string> _workspaceFolders = new();
    readonly List<string> _extraMods = new();

    public WorkspaceService(ILogger<WorkspaceService> log) => _log = log;

    public IReadOnlyList<string> WorkspaceFolders => _workspaceFolders;

    public void Configure(IEnumerable<string>? folders, IEnumerable<string>? extraMods)
    {
        _workspaceFolders.Clear();
        if (folders != null)
            _workspaceFolders.AddRange(folders.Where(Directory.Exists));

        _extraMods.Clear();
        if (extraMods != null)
            _extraMods.AddRange(extraMods.Where(Directory.Exists));

        RebuildRuntime();
    }

    public void SetDocument(string uriPath, string text) => _docs[Normalize(uriPath)] = text;

    public void RemoveDocument(string uriPath) => _docs.TryRemove(Normalize(uriPath), out _);

    public bool TryGetDocument(string uriPath, out string text) =>
        _docs.TryGetValue(Normalize(uriPath), out text!);

    public ResonanceRT GetRuntime()
    {
        lock (_rtLock)
        {
            if (_rt == null)
                RebuildRuntime();
            return _rt!;
        }
    }

    public void SoftLoadBuffer(string path, string source)
    {
        try
        {
            var rt = GetRuntime();
            lock (_rtLock)
            {
                rt.LoadSource(source, string.IsNullOrWhiteSpace(path) ? "__buffer__.rl" : path);
            }
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "Soft-load failed for {Path}", path);
        }
    }

    public void RebuildRuntime()
    {
        lock (_rtLock)
        {
            try
            {
                var mods = CollectModsRoots().ToArray();
                _log.LogInformation("Creating ResonanceRT with mods: {Mods}", string.Join("; ", mods));
                var rt = mods.Length > 0
                    ? ResonanceEngine.CreateRuntime(mods)
                    : ResonanceEngine.CreateRuntime();
                rt.HostBridge = CsReflectBridge.ForScene(rt);
                rt.ClrTypes = new ResonanceClrTypeResolver();
                SoftLoadProjectScripts(rt);
                _rt = rt;
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Failed to create ResonanceRT — falling back to empty runtime");
                try
                {
                    var rt = new ResonanceRT();
                    rt.HostBridge = CsReflectBridge.ForScene(rt);
                    rt.ClrTypes = new ResonanceClrTypeResolver();
                    _rt = rt;
                }
                catch (Exception ex2)
                {
                    _log.LogError(ex2, "Empty ResonanceRT also failed");
                    _rt = null;
                }
            }
        }
    }

    IEnumerable<string> CollectModsRoots()
    {
        foreach (var m in _extraMods)
            yield return m;

        foreach (var root in _workspaceFolders)
        {
            var direct = Path.Combine(root, "mods");
            if (Directory.Exists(direct))
                yield return direct;

            // Common layouts: GameProjects/NegativePlus/mods, Virtual3D/ResonanceTests/mods
            foreach (var sub in Directory.EnumerateDirectories(root, "mods", SearchOption.AllDirectories)
                         .Take(8))
            {
                if (!string.Equals(sub, direct, StringComparison.OrdinalIgnoreCase))
                    yield return sub;
            }
        }
    }

    void SoftLoadProjectScripts(ResonanceRT rt)
    {
        foreach (var root in _workspaceFolders)
        {
            foreach (var pattern in new[] { "*.rl", "*.mod", "*.editormod" })
            {
                IEnumerable<string> files;
                try
                {
                    files = Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories);
                }
                catch
                {
                    continue;
                }

                foreach (var file in files.Take(400))
                {
                    // Skip huge / bin / obj trees
                    if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
                        file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
                        file.Contains($"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                        continue;
                    try
                    {
                        rt.LoadSource(File.ReadAllText(file), file);
                    }
                    catch
                    {
                        // Best-effort catalog fill
                    }
                }
            }
        }
    }

    static string Normalize(string path)
    {
        if (path.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            var uri = new Uri(path);
            path = Uri.UnescapeDataString(uri.LocalPath);
            if (OperatingSystem.IsWindows() && path.StartsWith('/'))
                path = path.TrimStart('/');
        }
        return Path.GetFullPath(path);
    }

    public static string UriToPath(string uri) => Normalize(uri);
}
