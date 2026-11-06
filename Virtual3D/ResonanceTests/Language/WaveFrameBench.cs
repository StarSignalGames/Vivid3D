using System.Diagnostics;
using ResonanceLang;
using ResonanceLang.Gpu;
using ResonanceLang.Runtime;
using VirtualEngine.Resonance;

namespace ResonanceTests.Language;

/// <summary>
/// Per-frame cost of the wave demo's GPU path, split into phases: GClass Process (pack, dispatch,
/// unpack) and the conversion of the output list to mesh positions. Headless GPU, 256 vertices.
/// </summary>
public static class WaveFrameBench
{
    const int Verts = 100_000;
    const int Frames = 200;

    const string Src = """
        module Bench
        struct TestVertex
            float mut x = 0.0
            float mut y = 0.0
            float mut z = 0.0
            float mut w = 1.0
        end

        GClass WaveBench
            List TestVertex Positions Read
            List TestVertex OutPositions Write

            func waveY(float x, float z, float t)
                return sin(x * 0.55 + t) * cos(z * 0.55 + t * 0.85)
            end

            GProcess(int n, float time, float amp)
                TestVertex mut p = Positions[index]
                p.y = p.y + waveY(p.x, p.z, time) * amp
                OutPositions[index] = p
            end
        end
        """;

    /// <summary>The list-to-mesh conversion the mesh call performs: one Vector3 per element.</summary>
    static void Convert(RlList outs)
    {
        var arr = new OpenTK.Mathematics.Vector3[outs.Count];
        for (int i = 0; i < outs.Count; i++)
        {
            if (!RlMathInterop.TryReadVector3(outs[i], out arr[i]))
                throw new Exception($"conversion failed at {i}: type={outs[i].AsObject().Type.Name}");
        }
    }

    public static void Run()
    {
        RlGpuRuntime.ForceCpu = false;
        RlGpuRuntime.CpuFallbackEnabled = false;
        if (!RlGpuVulkanDispatch.InstallHeadless(out string error))
            throw new Exception("bench needs a Vulkan device: " + error);
        bool priorUnpack = RlGpuRuntime.UnpackWritesToScript;
        RlGpuRuntime.UnpackWritesToScript = true;
        try
        {
            var rt = new ResonanceRT();
            rt.PrintSink = Console.WriteLine;   // GClass phase profile lines go to the console
            var result = rt.RunSource(Src, "wave_frame_bench.rl");
            if (!result.Success)
                throw new Exception("bench load failed: " + (result.Message ?? ""));
            if (!rt.TryNew("WaveBench", out var wave))
                throw new Exception("new WaveBench failed");

            var positions = new RlList();
            for (int i = 0; i < Verts; i++)
            {
                if (!rt.TryNew("TestVertex", out var v))
                    throw new Exception("new TestVertex failed");
                v.SetField("x", RlValue.FromNumber(i * 0.01));
                positions.Add(RlValue.FromObject(v));
            }
            wave.Fields["Positions"] = RlValue.FromList(positions);

            // Warm-up compiles the shader and creates the GPU buffers.
            for (int i = 0; i < 10; i++)
                rt.TryCallMethod(wave, "Process", out _, RlValue.FromNumber(Verts), RlValue.FromNumber(0.1), RlValue.FromNumber(0.5));

            double processMs = 0, convertMs = 0;
            var sw = new Stopwatch();
            // Warm-up for the conversion too, so one-time JIT does not land in the averages.
            Convert((RlList)wave.Fields["OutPositions"].Raw!);
            for (int f = 0; f < Frames; f++)
            {
                sw.Restart();
                rt.TryCallMethod(wave, "Process", out _, RlValue.FromNumber(Verts), RlValue.FromNumber(f * 0.016), RlValue.FromNumber(0.5));
                processMs += sw.Elapsed.TotalMilliseconds;

                var outs = (RlList)wave.Fields["OutPositions"].Raw!;
                sw.Restart();
                Convert(outs);
                convertMs += sw.Elapsed.TotalMilliseconds;
            }

            Console.WriteLine(
                $"BENCH wave-frame  verts={Verts}  process={processMs / Frames * 1000:F1} us/frame  " +
                $"list->vector3={convertMs / Frames * 1000:F1} us/frame");
        }
        finally
        {
            RlGpuRuntime.UnpackWritesToScript = priorUnpack;
            RlGpuRuntime.VulkanDispatch = null;
        }
    }
}
