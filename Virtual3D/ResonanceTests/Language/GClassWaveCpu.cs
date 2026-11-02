using ResonanceLang;
using ResonanceLang.Gpu;
using ResonanceLang.Runtime;

namespace ResonanceTests.Language;

/// <summary>GClass Wave Process on CPU fallback (no Vulkan required).</summary>
public static class GClassWaveCpu
{
    public static void Run()
    {
        RlGpuRuntime.VulkanDispatch = null; // force CPU
        var rt = new ResonanceRT();
        var src = """
            module Test
            import Maths

            GClass Wave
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
        var result = rt.RunSource(src, "gclass_wave.rl");
        if (!result.Success)
            throw new Exception("parse/load failed: " + (result.Message ?? "") + " | " +
                string.Join("; ", result.Diagnostics.Select(d => d.ToString())));

        if (!rt.TryNew("Wave", out var wave))
            throw new Exception("new Wave failed");

        var positions = new RlList();
        for (int i = 0; i < 8; i++)
        {
            if (!rt.TryNew("Vec4", out var v, RlValue.FromNumber(i), RlValue.FromNumber(0), RlValue.FromNumber(0), RlValue.FromNumber(1)))
                throw new Exception("new Vec4 failed");
            positions.Add(RlValue.FromObject(v));
        }
        wave.Fields["Positions"] = RlValue.FromList(positions);

        if (!rt.TryCallMethod(wave, "Process", out _,
                RlValue.FromNumber(8), RlValue.FromNumber(0.5), RlValue.FromNumber(1.0)))
            throw new Exception("Process call failed");

        var outs = (RlList)wave.Fields["OutPositions"].Raw!;
        if (outs.Count < 8)
            throw new Exception($"OutPositions count {outs.Count}");
        double y0 = outs[0].AsObject().Fields["y"].AsNumber();
        if (Math.Abs(y0 - Math.Sin(0.5)) > 1e-4)
            throw new Exception($"expected sin(0.5)≈{Math.Sin(0.5)}, got {y0}");

        // GLSL: helper params must stay bare (x/z/t), not rewritten to pc.x/pc.t.
        if (!rt.TryGetClass("Wave", out var waveType))
            throw new Exception("Wave type missing");
        var known = new Dictionary<string, RlClassType>(StringComparer.Ordinal);
        foreach (var n in rt.ClassNames)
            if (rt.TryGetClass(n, out var t)) known[n] = t;
        string glsl = RlGpuGlslEmitter.Emit(waveType, known);
        if (!glsl.Contains("waveY(float x, float z, float t)", StringComparison.Ordinal))
            throw new Exception("expected waveY signature in GLSL:\n" + glsl);
        // waveY body must use bare helper params, not push-constants (pc.x/pc.t were the SPIR-V break)
        int waveYAt = glsl.IndexOf("float waveY(", StringComparison.Ordinal);
        int mainAt = glsl.IndexOf("void main()", StringComparison.Ordinal);
        if (waveYAt < 0 || mainAt < 0 || mainAt <= waveYAt)
            throw new Exception("could not locate waveY/main in GLSL:\n" + glsl);
        string helperBody = glsl.Substring(waveYAt, mainAt - waveYAt);
        if (helperBody.Contains("pc.", StringComparison.Ordinal))
            throw new Exception("GLSL helper incorrectly referenced pc.*:\n" + helperBody);
        if (!helperBody.Contains("sin((x + t))", StringComparison.Ordinal) &&
            !helperBody.Contains("sin(x + t)", StringComparison.Ordinal))
            throw new Exception("expected bare x/t in waveY body:\n" + glsl);

        Console.WriteLine("GClassWaveCpu OK");
    }
}
