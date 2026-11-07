namespace VulkanTests;

/// <summary>
/// Frame timing on a hidden window. The window is created once and shared by every benchmark sample,
/// so the numbers measure the frame itself, not window creation.
/// </summary>
public static class WindowBenchmarks
{
    private static HiddenWindowHost? _host;

    private static HiddenWindowHost Host => _host ??= new HiddenWindowHost(640, 360);

    public static void Register(List<TestCase> tests)
    {
        tests.Add(new TestCase
        {
            Area = "Window",
            Name = "Empty frame (BeginFrame + EndFrame) on a 640x360 hidden window",
            Run = () =>
            {
                var api = Host.Api;
                if (!api.BeginFrame())
                    throw new TestFailure("BeginFrame failed during benchmark");
                api.EndFrame();
            }
        });

        tests.Add(new TestCase
        {
            Area = "Window",
            Name = "Swapchain resize (640x360 to 800x450 and back)",
            Run = () =>
            {
                var api = Host.Api;
                api.ResizeSwapchain(800, 450);
                api.ResizeSwapchain(640, 360);
            }
        });
    }
}
