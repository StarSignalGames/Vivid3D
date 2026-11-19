using System.Collections.Concurrent;
using System.Reflection;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using ResonanceLang.Runtime;
using Vivid3D.Core;
using Vivid3D.Draw;
using Vivid3D.Input;
using Vivid3D.UI;
using Vivid3D.States;
using Vivid3D.World;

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

    /// <summary>Register a game type (e.g. PlayerBag) into the global catalog after script compile.</summary>
    public static void RegisterType(Type type)
    {
        if (type == null) return;
        lock (Gate)
        {
            if (!Built)
                _ = new ResonanceClrTypeResolver();
            Prefer(type.Name, type);
        }
    }

    static readonly (string Name, Type Type)[] Seed =
    {
        ("FPSController", typeof(FPSController)),
        ("GameNode", typeof(GameNode)),
        ("GraphNode", typeof(GraphNode)),
        ("GameComponent", typeof(GameComponent)),
        ("NodeComponent", typeof(NodeComponent)),
        ("NodeInteraction", typeof(NodeInteraction)),
        ("HudBase", typeof(HudBase)),
        ("UIControl", typeof(UIControl)),
        ("InGameUI", typeof(InGameUI)),
        ("GameGlobal", typeof(GameGlobal)),
        ("CustomEvent", typeof(CustomEvent)),
        ("RlUIControl", typeof(RlUIControl)),
        ("RlInGameUI", typeof(RlInGameUI)),
        ("RlHudBase", typeof(RlHudBase)),
        ("RlState", typeof(RlState)),
        ("RlGameState", typeof(RlGameState)),
        ("State", typeof(State)),
        ("GameState", typeof(GameState)),
        ("Draw2D", typeof(Draw2D)),
        ("UILayout", typeof(UILayout)),
        ("GameGraph", typeof(GameGraph)),
        ("GameInput", typeof(GameInput)),
        ("CurrentInput", typeof(CurrentInput)),
        ("GameManager", typeof(GameManager)),
        ("CurrentScene", typeof(CurrentScene)),
        ("SecurityKeypadRuntime", typeof(SecurityKeypadRuntime)),
        ("SecurityKeypadBindOptions", typeof(SecurityKeypadBindOptions)),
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
        ("VehicleAxles", typeof(VehicleAxles)),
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

    /// <summary>Index a script / plugin assembly after Roslyn <c>Assembly.Load</c> (also hooked via <see cref="AppDomain.AssemblyLoad"/>).</summary>
    public void IndexAssemblyPublic(Assembly? asm) => IndexAssembly(asm);

    /// <summary>Force re-index of an assembly even if previously seen (script hot-reload).</summary>
    public void ReindexAssembly(Assembly? asm)
    {
        if (asm == null)
            return;
        lock (Gate)
        {
            EnsureBuilt();
            var key = asm.FullName ?? asm.GetName().Name ?? asm.GetHashCode().ToString();
            IndexedAssemblies.TryRemove(key, out _);
            IndexAssemblyUnlocked(asm);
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

        int scoreNew = ScoreAssembly(candidate.Assembly);
        int scoreOld = ScoreAssembly(existing.Assembly);
        // Script assemblies share score 80 — always take the newest so PlayerBag.Tick etc. bind after recompile.
        if (scoreNew > scoreOld || (scoreNew == scoreOld && IsScriptAssembly(candidate.Assembly)))
            BySimpleName[simpleName] = candidate;
    }

    static bool IsScriptAssembly(Assembly asm)
    {
        var name = asm.GetName().Name ?? "";
        return string.IsNullOrEmpty(asm.Location) ||
               name.StartsWith("Virtual3DScripts", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("Script", StringComparison.OrdinalIgnoreCase);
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

        // Script assemblies often load after the first catalog build; find + Prefer on demand
        // (PlayerBag.Tick / Inventory / … from Roslyn Virtual3DScripts_*).
        if (TryFindUnindexedBySimpleName(simple, out type))
            return true;

        return false;
    }

    static bool TryFindUnindexedBySimpleName(string simpleName, out Type type)
    {
        type = null!;
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (!ShouldIndexAssembly(asm))
                continue;
            try
            {
                Type? found = asm.GetType(simpleName);
                if (found == null)
                {
                    foreach (var t in asm.GetTypes())
                    {
                        if (t != null && t.IsPublic && !t.IsNested &&
                            string.Equals(t.Name, simpleName, StringComparison.Ordinal))
                        {
                            found = t;
                            break;
                        }
                    }
                }
                if (found == null || !found.IsPublic || found.IsNested)
                    continue;

                Prefer(simpleName, found);
                // Ensure future Prefer/Index sees this assembly.
                var key = asm.FullName ?? asm.GetName().Name ?? asm.GetHashCode().ToString();
                IndexedAssemblies.TryAdd(key, 0);
                type = found;
                return true;
            }
            catch (ReflectionTypeLoadException ex)
            {
                foreach (var t in ex.Types)
                {
                    if (t == null || !t.IsPublic || t.IsNested) continue;
                    if (!string.Equals(t.Name, simpleName, StringComparison.Ordinal)) continue;
                    Prefer(simpleName, t);
                    type = t;
                    return true;
                }
            }
            catch
            {
                // ignore unloadable assemblies
            }
        }
        return false;
    }

    /// <summary>Static entry for ScriptManager — no ResonanceSession required.</summary>
    public static void ReindexScriptAssembly(Assembly? asm)
    {
        if (asm == null) return;
        lock (Gate)
        {
            if (!Built)
            {
                // Seed + index everything including this asm.
                var tmp = new ResonanceClrTypeResolver();
                _ = tmp;
            }
            var key = asm.FullName ?? asm.GetName().Name ?? asm.GetHashCode().ToString();
            IndexedAssemblies.TryRemove(key, out _);
            // Inline index without ShouldIndex early-outs for true dynamic builders.
            try
            {
                foreach (var t in asm.GetTypes())
                {
                    if (t == null || !t.IsPublic || t.IsNested) continue;
                    if (t.Name.Length == 0 || t.Name[0] == '<') continue;
                    Prefer(t.Name, t);
                }
                IndexedAssemblies.TryAdd(key, 0);
            }
            catch (ReflectionTypeLoadException ex)
            {
                foreach (var t in ex.Types)
                {
                    if (t == null || !t.IsPublic || t.IsNested) continue;
                    Prefer(t.Name, t);
                }
            }
            catch
            {
                // ignore
            }
        }
        ResonanceGameplayNatives.InvalidatePlayerBagTypeCache();
    }

    static bool ShouldIndexAssembly(Assembly asm)
    {
        var name = asm.GetName().Name ?? "";
        if (name.StartsWith("System.", StringComparison.Ordinal) ||
            name.StartsWith("Microsoft.", StringComparison.Ordinal) ||
            name is "System" or "mscorlib" or "netstandard" or "WindowsBase")
            return false;
        // Roslyn script assemblies from Assembly.Load(byte[]) are not IsDynamic but have empty Location.
        // AssemblyBuilder (true dynamic) still skipped.
        if (asm.IsDynamic && !IsScriptAssembly(asm))
            return false;
        return true;
    }

    static int ScoreAssembly(Assembly asm)
    {
        var name = asm.GetName().Name ?? "";
        if (name.Contains("VirtualEngine", StringComparison.OrdinalIgnoreCase)) return 100;
        if (name.Contains("Vivid3D", StringComparison.OrdinalIgnoreCase)) return 90;
        if (name.Contains("Negative", StringComparison.OrdinalIgnoreCase)) return 85;
        if (string.IsNullOrEmpty(name) || name.StartsWith("Script", StringComparison.OrdinalIgnoreCase)) return 80;
        if (name.Contains("OpenTK", StringComparison.OrdinalIgnoreCase)) return 50;
        if (name.Contains("Jolt", StringComparison.OrdinalIgnoreCase)) return 40;
        return 10;
    }
}
