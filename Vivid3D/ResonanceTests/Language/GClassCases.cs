using ResonanceLang;
using ResonanceLang.Compile;
using ResonanceLang.Gpu;
using ResonanceLang.Runtime;

namespace ResonanceTests.Language;

/// <summary>
/// GClass cases shared by the GPU and CPU suites. Each case runs one script and checks the results.
/// The <c>gpu</c> flag says where the Process call must run: the GPU dispatch counter must move for
/// GPU, and must not move for CPU.
/// </summary>
public static class GClassCases
{
    const string WaveSrc = """
        module Test
        import Maths

        GClass WaveCase
            List Vec4 Positions Read
            List Vec4 OutPositions Write

            func waveY(float x, float z, float t)
                return sin(x + t)
            end

            GProcess(int n, float time, float amp)
                Vec4 mut p = Positions[index]
                p.y = p.y + waveY(p.x, p.z, time) * amp
                OutPositions[index] = p
            end
        end
        """;

    const string StructSrc = """
        module Test
        struct TestVertex
            float mut x = 0.0
            float mut y = 0.0
            float mut z = 0.0
            float mut w = 1.0
        end

        struct Pair
            float mut a = 0.0
            float mut b = 0.0
        end

        GClass Lift
            List TestVertex Positions Read
            List TestVertex OutPositions Write

            GProcess(int n, float lift)
                TestVertex mut p = Positions[index]
                p.y = p.y + lift
                OutPositions[index] = p
            end
        end
        """;

    /// <summary>Vec4 buffers through a sin() helper. Expected y after one step: sin(0.5) for x = 0.</summary>
    public static void Wave(bool gpu)
    {
        var rt = Load(WaveSrc, "gclass_wave_case.rl");
        if (!rt.TryNew("WaveCase", out var wave))
            throw new Exception("new WaveCase failed");

        var positions = new RlList();
        for (int i = 0; i < 8; i++)
        {
            if (!rt.TryNew("Vec4", out var v, RlValue.FromNumber(i), RlValue.FromNumber(0), RlValue.FromNumber(0), RlValue.FromNumber(1)))
                throw new Exception("new Vec4 failed");
            positions.Add(RlValue.FromObject(v));
        }
        wave.Fields["Positions"] = RlValue.FromList(positions);

        Process(rt, wave, gpu, RlValue.FromNumber(8), RlValue.FromNumber(0.5), RlValue.FromNumber(1.0));

        var outs = (RlList)wave.Fields["OutPositions"].Raw!;
        if (outs.Count < 8)
            throw new Exception($"Wave: OutPositions count {outs.Count}");
        double y0 = outs[0].AsObject().GetField("y").AsNumber();
        if (Math.Abs(y0 - Math.Sin(0.5)) > 1e-4)
            throw new Exception($"Wave ({Where(gpu)}): expected y0 = sin(0.5) = {Math.Sin(0.5)}, got {y0}");
    }

    /// <summary>User struct as the buffer element type. Each element gets +lift on y.</summary>
    public static void Struct(bool gpu)
    {
        var rt = Load(StructSrc, "gclass_struct_case.rl");

        // std430: two floats pack to 8 bytes, with the second at offset 4.
        var interp = RlAotServices.Interpreter ?? throw new Exception("interpreter not bound");
        if (!rt.TryGetClass("Pair", out var pairType))
            throw new Exception("Pair type missing");
        var pair = RlGpuRuntime.Std430StructOf(interp, pairType);
        if (pair.Size != 8 || pair.Align != 4 || pair.Offsets[1] != 4)
            throw new Exception($"Pair layout wrong: size={pair.Size} align={pair.Align} offsets={string.Join(",", pair.Offsets)}");

        if (!rt.TryNew("Lift", out var lift))
            throw new Exception("new Lift failed");

        var positions = new RlList();
        for (int i = 0; i < 3; i++)
        {
            if (!rt.TryNew("TestVertex", out var v))
                throw new Exception("new TestVertex failed");
            v.SetField("x", RlValue.FromNumber(i));
            v.SetField("y", RlValue.FromNumber(10 + i));
            positions.Add(RlValue.FromObject(v));
        }
        lift.Fields["Positions"] = RlValue.FromList(positions);

        Process(rt, lift, gpu, RlValue.FromNumber(3), RlValue.FromNumber(0.5));

        var outs = (RlList)lift.Fields["OutPositions"].Raw!;
        if (outs.Count < 3)
            throw new Exception($"Struct ({Where(gpu)}): OutPositions count {outs.Count}");
        for (int i = 0; i < 3; i++)
        {
            var o = outs[i].AsObject();
            double x = o.GetField("x").AsNumber();
            double y = o.GetField("y").AsNumber();
            if (Math.Abs(x - i) > 1e-6 || Math.Abs(y - (10 + i + 0.5)) > 1e-6)
                throw new Exception($"Struct ({Where(gpu)}) element {i}: x={x} y={y}");
        }
    }

    static ResonanceRT Load(string src, string name)
    {
        var rt = new ResonanceRT();
        var result = rt.RunSource(src, name);
        if (!result.Success)
            throw new Exception($"{name}: load failed: " + (result.Message ?? "") + " | " +
                string.Join("; ", result.Diagnostics.Select(d => d.ToString())));
        return rt;
    }

    static void Process(ResonanceRT rt, RlObject instance, bool gpu, params RlValue[] args)
    {
        int before = RlGpuRuntime.GpuDispatchCount;
        if (!rt.TryCallMethod(instance, "Process", out _, args))
            throw new Exception($"Process call failed ({Where(gpu)})");
        int ran = RlGpuRuntime.GpuDispatchCount - before;
        if (gpu && ran != 1)
            throw new Exception("Process did not run on the GPU");
        if (!gpu && ran != 0)
            throw new Exception("Process ran on the GPU during a CPU case");
    }

    static string Where(bool gpu) => gpu ? "GPU" : "CPU";
}
