using ResonanceLang;
using ResonanceLang.Gpu;
using ResonanceLang.Runtime;

namespace ResonanceTests.Language;

/// <summary>GClass tests that run every Process on the CPU, and the no-fallback guarantee.</summary>
public static class GClassCpuTests
{
    public static void Run()
    {
        // CPU cases: forced CPU, no GPU dispatch installed.
        RlGpuRuntime.VulkanDispatch = null;
        RlGpuRuntime.CpuFallbackEnabled = false;
        RlGpuRuntime.ForceCpu = true;
        try
        {
            GClassCases.Wave(gpu: false);
            GClassCases.Struct(gpu: false);
        }
        finally
        {
            RlGpuRuntime.ForceCpu = false;
        }

        // With no GPU and fallback disabled, Process must fail with the reason, not run on the CPU.
        RlGpuRuntime.VulkanDispatch = null;
        RlGpuRuntime.ForceCpu = false;
        RlGpuRuntime.CpuFallbackEnabled = false;
        AssertProcessFails();

        Console.WriteLine("GClassCpu OK");
    }

    static void AssertProcessFails()
    {
        var rt = new ResonanceRT();
        var result = rt.RunSource("""
            module Test
            GClass Probe
                List float Vals Read
                List float Out Write
                GProcess(int n)
                    Out[index] = Vals[index]
                end
            end
            """, "gclass_no_fallback.rl");
        if (!result.Success)
            throw new Exception("no-fallback probe failed to load: " + (result.Message ?? ""));
        if (!rt.TryNew("Probe", out var probe))
            throw new Exception("new Probe failed");
        try
        {
            rt.TryCallMethod(probe, "Process", out _, RlValue.FromNumber(1));
        }
        catch (RlRuntimeException ex) when (ex.Message.Contains("CPU fallback is disabled", StringComparison.Ordinal))
        {
            return;
        }
        throw new Exception("Process ran without a GPU and without the CPU fallback being enabled");
    }
}
