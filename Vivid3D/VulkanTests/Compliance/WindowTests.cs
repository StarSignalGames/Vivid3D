namespace VulkanTests;

/// <summary>Hidden window hosting: a graphics API on a window that is never shown.</summary>
public static class WindowTests
{
    public static void Register(List<TestCase> tests)
    {
        tests.Add(new TestCase
        {
            Area = "Window",
            Name = "Hidden window creates a graphics API and runs frames",
            Run = () =>
            {
                using var host = new HiddenWindowHost(640, 360);
                Check.That(host.Api != null, "graphics API was not created");
                for (int i = 0; i < 3; i++)
                {
                    bool begun = host.Api.BeginFrame();
                    Check.That(begun, $"BeginFrame failed on frame {i}");
                    host.Api.EndFrame();
                }
            }
        });

        tests.Add(new TestCase
        {
            Area = "Window",
            Name = "Hidden window survives a swapchain resize",
            Run = () =>
            {
                using var host = new HiddenWindowHost(320, 200);
                host.Api.ResizeSwapchain(480, 270);
                bool begun = host.Api.BeginFrame();
                Check.That(begun, "BeginFrame failed after resize");
                host.Api.EndFrame();
            }
        });
    }
}
