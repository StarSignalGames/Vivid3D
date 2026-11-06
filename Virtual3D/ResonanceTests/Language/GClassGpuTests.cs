using ResonanceLang.Gpu;
using VirtualEngine.Resonance;

namespace ResonanceTests.Language;

/// <summary>GClass tests that run every Process on the GPU through a headless Vulkan device. No CPU fallback.</summary>
public static class GClassGpuTests
{
    public static void Run()
    {
        RlGpuRuntime.ForceCpu = false;
        RlGpuRuntime.CpuFallbackEnabled = false;

        if (!RlGpuVulkanDispatch.InstallHeadless(out string error))
            throw new Exception("GPU tests need a Vulkan device, and none could be created: " + error);

        bool priorUnpack = RlGpuRuntime.UnpackWritesToScript;
        RlGpuRuntime.UnpackWritesToScript = true;   // GPU writes come back into the script lists
        try
        {
            GClassCases.Wave(gpu: true);
            GClassCases.Struct(gpu: true);
        }
        finally
        {
            RlGpuRuntime.UnpackWritesToScript = priorUnpack;
            RlGpuRuntime.VulkanDispatch = null;
        }

        Console.WriteLine("GClassGpu OK");
    }
}
