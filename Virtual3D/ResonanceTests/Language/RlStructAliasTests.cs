using ResonanceLang;
using ResonanceLang.Runtime;
using VirtualEngine.Resonance;

namespace ResonanceTests.Language;

/// <summary>
/// Value semantics of numeric structs: a copy must not change when the original is written, and a write to a
/// copy must not change the original. Run with <c>ResonanceTests.exe --alias</c>.
/// </summary>
public static class RlStructAliasTests
{
    const string Src = """
        module Alias
        struct Pt
            float mut x = 0.0
            float mut y = 0.0
        end
        class Holder
            mut kept = null
            func Bump(p)
                p.x = 100.0
                return p.x
            end
            func AssignCopy()
                mut a = new Pt()
                a.x = 1.0
                mut b = a
                b.x = 5.0
                return a.x
            end
            func WriteOriginal()
                mut a = new Pt()
                a.x = 1.0
                mut b = a
                a.x = 7.0
                return b.x
            end
            func PassToFunction()
                mut a = new Pt()
                a.x = 2.0
                Bump(a)
                return a.x
            end
            func StoreInField()
                mut a = new Pt()
                a.x = 3.0
                this.kept = a
                a.x = 9.0
                return this.kept.x
            end
            func Mutate()
                this.kept.x = 42.0
            end
            func Peek(p)
                this.Mutate()
                return p.x
            end
            func PeekViaField()
                mut a = new Pt()
                a.x = 1.0
                this.kept = a
                return this.Peek(this.kept)
            end
            func Keep(p)
                this.kept = p
            end
            func StoreParamThenWrite()
                mut a = new Pt()
                a.x = 4.0
                this.Keep(a)
                a.x = 8.0
                return this.kept.x
            end
            func ReadOnlyParam()
                mut a = new Pt()
                a.x = 6.0
                return this.ReadX(a)
            end
            func ReadX(p)
                return p.x
            end
            func SharedThenWriteCopy()
                mut a = new Pt()
                a.x = 1.0
                mut b = a
                b.x = 2.0
                mut c = b
                a.x = 3.0
                return c.x * 10.0 + b.x
            end
            func NestedListElement()
                mut arr = new List()
                mut a = new Pt()
                a.x = 1.0
                arr.Add(a)
                a.x = 2.0
                arr[0].x = 5.0
                return arr[0].x * 10.0 + a.x
            end
            func NestedFieldElement()
                mut a = new Pt()
                a.x = 3.0
                this.kept = a
                mut b = this.kept
                this.kept.x = 7.0
                return b.x * 10.0 + this.kept.x
            end
            func SharedFieldHolder()
                mut a = new Pt()
                a.x = 4.0
                this.kept = a
                mut b = a
                a.x = 5.0
                return this.kept.x * 10.0 + b.x
            end
        end
        """;

    public static int Run()
    {
        var rt = ResonanceEngine.CreateRuntime();
        rt.HostBridge = CsReflectBridge.ForScene(rt);
        rt.ClrTypes = new ResonanceClrTypeResolver();
        var load = rt.RunSource(Src, "rl_struct_alias.rl");
        if (!load.Success)
        {
            Console.WriteLine("ALIAS load failed: " + (load.Message ?? ""));
            return 1;
        }
        if (!rt.TryNew("Holder", out var holder))
        {
            Console.WriteLine("ALIAS new Holder failed");
            return 1;
        }

        foreach (var err in rt.LastAotErrors)
            Console.WriteLine("ALIAS AOT: " + err);
        int failures = 0;
        failures += Check(rt, holder, "AssignCopy", 1.0, "copy written, original unchanged");
        failures += Check(rt, holder, "WriteOriginal", 1.0, "original written, copy unchanged");
        failures += Check(rt, holder, "PassToFunction", 2.0, "callee write does not reach caller");
        failures += Check(rt, holder, "StoreInField", 3.0, "field keeps the value at store time");
        failures += Check(rt, holder, "PeekViaField", 1.0, "callee reads its copy after a call changed the caller's field");
        failures += Check(rt, holder, "StoreParamThenWrite", 4.0, "stored parameter is independent of the caller's later writes");
        failures += Check(rt, holder, "ReadOnlyParam", 6.0, "read-only parameter gives the right value");
        // c = 2 (b's value when c was taken), b = 2 => 2*10 + 2 = 22
        failures += Check(rt, holder, "SharedThenWriteCopy", 22.0, "shared locals clone on write; each keeps its own value");
        // element = 5 (written), local a = 2 => 52; list keeps its own copy
        failures += Check(rt, holder, "NestedListElement", 52.0, "list element copy is independent of the local; element writes stick");
        // b = 3 (copy taken before the write), field = 7 => 37
        failures += Check(rt, holder, "NestedFieldElement", 37.0, "field-held struct: write through the field, binding keeps old value");
        // kept = 4, b = 4 => 4*10 + 4 = 44
        failures += Check(rt, holder, "SharedFieldHolder", 44.0, "field store and local binding stay independent");
        Console.WriteLine(failures == 0 ? "ALIAS all struct copy checks passed" : $"ALIAS {failures} struct copy check(s) failed");
        return failures;
    }

    static int Check(ResonanceRT rt, RlObject holder, string method, double expected, string what)
    {
        if (!rt.TryCallMethod(holder, method, out var result))
        {
            Console.WriteLine($"ALIAS FAIL {method}: call failed");
            return 1;
        }
        double got = result.Kind == RlValueKind.Number ? result.AsNumber() : double.NaN;
        if (Math.Abs(got - expected) < 1e-9)
        {
            Console.WriteLine($"ALIAS PASS {method}: {what}");
            return 0;
        }
        Console.WriteLine($"ALIAS FAIL {method}: expected {expected}, got {got} ({what})");
        return 1;
    }
}
