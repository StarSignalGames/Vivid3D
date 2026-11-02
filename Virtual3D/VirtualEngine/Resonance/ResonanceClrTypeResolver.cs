using System.Collections.Concurrent;
using System.Reflection;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using ResonanceLang.Runtime;
using Virtual3D.Core;
using Virtual3D.Input;
using Virtual3D.World;

namespace VirtualEngine.Resonance;

/// <summary>
/// Global CLR type catalog for bare-name static access (<c>PlayerBag.Tick</c>, <c>GameInput…</c>).
/// Shared process-wide O(1) simple-name dictionary — same cost as an RL class lookup after first build.
/// <c>C[Type]</c> inheritance also uses this resolver. New assemblies are indexed incrementally.
/// </summary>
public sealed class ResonanceClrTypeResolver : IRlClrTypeResolver
{
    static readonly object Gate = new();
    static readonly ConcurrentDictionary<string, Type> BySimpleName =
        new(StringComparer.Ordinal);
    static readonly ConcurrentDictionary<string, Type> ByFullName =
        new(StringComparer.Ordinal);
    static readonly ConcurrentDictionary<string, byte> IndexedAssemblies =
        new(StringComparer.Ordinal);
    static volatile bool Built;
    static bool Hooked;

    static readonly (string Name, Type Type)[] Seed =
    {
        ("FPSController", typeof(FPSController)),
        ("GameNode", typeof(GameNode)),
        ("GraphNode", typeof(GraphNode)),
        ("GameComponent", typeof(GameComponent)),
        ("NodeComponent", typeof(NodeComponent)),
        ("NodeInteraction", typeof(NodeInteraction)),
        ("GameGraph", typeof(GameGraph)),
        ("GameInput", typeof(GameInput)),
        ("GameManager", typeof(GameManager)),
        ("CurrentScene", typeof(CurrentScene)),
        ("NodeInteractionSystem", typeof(NodeInteractionSystem)),
        ("MouseMode", typeof(MouseMode)),
        ("Keys", typeof(Keys)),
        ("MouseButton", typeof(MouseButton)),
        ("Vector2", typeof(Vector2)),
        ("Vector3", typeof(Vector3)),
        ("Vector4", typeof(Vector4)),
        ("Matrix3", typeof(Matrix3)),
        ("Matrix4", typeof(Matrix4)),
        ("Quaternion", typeof(Quaternion)),
        ("PhysicsType", typeof(PhysicsType)),
        ("MathF", typeof(MathF)),
    };

    public ResonanceClrTypeResolver()
    {
        EnsureBuilt();
        lock (Gate)
        {
            if (Hooked)
                return;
            AppDomain.CurrentDomain.AssemblyLoad += (_, e) => IndexAssembly(e.LoadedAssembly);
            Hooked = true;
        }
    }

    /// <summary>Full rescan of loaded assemblies (rare; preferred path is incremental <see cref="IndexAssembly"/>).</summary>
    public void Rebuild()
    {
        lock (Gate)
        {
            BySimpleName.Clear();
            ByFullName.Clear();
            IndexedAssemblies.Clear();

            foreach (var (name, type) in Seed)
                Prefer(name, type);

            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                IndexAssemblyUnlocked(asm);

            Built = true;
        }
    }

    void EnsureBuilt()
    {
        if (Built)
            return;
        Rebuild();
    }

    static void IndexAssembly(Assembly? asm)
    {
        if (asm == null)
            return;
        lock (Gate)
        {
            if (!Built)
            {
                // First build will include this assembly.
                return;
            }
            IndexAssemblyUnlocked(asm);
        }
    }

    static void IndexAssemblyUnlocked(Assembly asm)
    {
        if (!ShouldIndexAssembly(asm))
            return;

        var key = asm.FullName ?? asm.GetName().Name ?? asm.GetHashCode().ToString();
        if (!IndexedAssemblies.TryAdd(key, 0))
            return;

        Type[] types;
        try { types = asm.GetTypes(); }
        catch (ReflectionTypeLoadException ex)
        {
            types = ex.Types.Where(t => t != null).Cast<Type>().ToArray();
        }
        catch
        {
            return;
        }

        foreach (var t in types)
        {
            if (t == null || !t.IsPublic || t.IsNested)
                continue;
            if (t.Name.Length == 0 || t.Name[0] == '<')
                continue;

            if (t.FullName != null)
                ByFullName[t.FullName] = t;

            Prefer(t.Name, t);
        }
    }

    static void Prefer(string simpleName, Type candidate)
    {
        if (candidate.FullName != null)
            ByFullName[candidate.FullName] = candidate;

        if (!BySimpleName.TryGetValue(simpleName, out var existing))
        {
            BySimpleName[simpleName] = candidate;
            return;
        }

        if (ScoreAssembly(candidate.Assembly) > ScoreAssembly(existing.Assembly))
            BySimpleName[simpleName] = candidate;
    }

    public bool TryResolve(string typeName, out Type type)
    {
        type = null!;
        if (string.IsNullOrWhiteSpace(typeName))
            return false;

        EnsureBuilt();

        if (ByFullName.TryGetValue(typeName, out var full))
        {
            type = full;
            return true;
        }

        var simple = typeName.Contains('.') ? typeName.Split('.').Last() : typeName;
        if (BySimpleName.TryGetValue(simple, out var bySimple))
        {
            type = bySimple;
            return true;
        }

        return false;
    }

    static bool ShouldIndexAssembly(Assembly asm)
    {
        var name = asm.GetName().Name ?? "";
        if (name.StartsWith("System.", StringComparison.Ordinal) ||
            name.StartsWith("Microsoft.", StringComparison.Ordinal) ||
            name is "System" or "mscorlib" or "netstandard" or "WindowsBase")
            return false;
        if (asm.IsDynamic)
            return false;
        return true;
    }

    static int ScoreAssembly(Assembly asm)
    {
        var name = asm.GetName().Name ?? "";
        if (name.Contains("VirtualEngine", StringComparison.OrdinalIgnoreCase)) return 100;
        if (name.Contains("Virtual3D", StringComparison.OrdinalIgnoreCase)) return 90;
        if (name.Contains("Negative", StringComparison.OrdinalIgnoreCase)) return 85;
        if (string.IsNullOrEmpty(name) || name.StartsWith("Script", StringComparison.OrdinalIgnoreCase)) return 80;
        if (name.Contains("OpenTK", StringComparison.OrdinalIgnoreCase)) return 50;
        if (name.Contains("Jolt", StringComparison.OrdinalIgnoreCase)) return 40;
        return 10;
    }
}
