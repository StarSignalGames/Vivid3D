using System.Reflection;
using ResonanceLang;

namespace VirtualEngine.Resonance;

/// <summary>
/// Host entry for Resonance inside VirtualEngine / Virtual3D editor.
/// Engine library packs live under <c>mods/</c> next to the engine assembly
/// (e.g. <c>mods/Maths/*.mod</c>) and are preloaded into every runtime.
/// </summary>
public static class ResonanceEngine
{
    /// <summary>Directory containing engine module packages (<c>Maths</c>, …).</summary>
    public static string GetModsDirectory()
    {
        var besideAsm = Path.Combine(AppContext.BaseDirectory, "mods");
        if (Directory.Exists(besideAsm))
            return Path.GetFullPath(besideAsm);

        var asmDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        if (!string.IsNullOrEmpty(asmDir))
        {
            var beside = Path.Combine(asmDir, "mods");
            if (Directory.Exists(beside))
                return Path.GetFullPath(beside);
        }

        // Dev fallback: VirtualEngine/mods relative to this source tree
        var dev = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "mods"));
        if (Directory.Exists(dev))
            return dev;

        return Path.GetFullPath(besideAsm);
    }

    /// <summary>
    /// Create a <see cref="ResonanceRT"/> with engine mods preloaded, plus any extra project mod roots.
    /// </summary>
    public static ResonanceRT CreateRuntime(params string[] additionalModsDirectories)
    {
        var roots = new List<string?> { GetModsDirectory() };
        roots.AddRange(additionalModsDirectories);
        return new ResonanceRT(roots.ToArray());
    }
}
