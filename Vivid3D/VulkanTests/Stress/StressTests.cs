namespace VulkanTests;

/// <summary>
/// Mass use of each feature. Every run performs many operations, so per-operation costs, leaks and
/// slow paths that a single call hides show up as large totals. Run with <c>--stress</c>.
/// </summary>
public static class StressTests
{
    private static HiddenWindowHost? _window;

    // Present mode follows the engine setting (Engine settings -> Graphics -> Uncapped present, default off).
    private static HiddenWindowHost Window => _window ??= new HiddenWindowHost(640, 360);

    public static void Register(List<TestCase> tests)
    {
        tests.Add(new TestCase
        {
            Area = "Stress",
            Name = "1000 one-time transfer commands",
            Run = () =>
            {
                var transfer = HeadlessVulkan.Transfer;
                for (int i = 0; i < 1000; i++)
                {
                    if (!transfer.ExecuteOneTimeCommand(cmd => { }))
                        throw new TestFailure($"one-time command {i} failed");
                }
            }
        });

        tests.Add(new TestCase
        {
            Area = "Stress",
            Name = "300 texture create + destroy (64x64 upload)",
            Run = () =>
            {
                var ctx = HeadlessVulkan.Context;
                var px = TextureTests.Pattern(64, 64);
                for (int i = 0; i < 300; i++)
                {
                    using var tex = VulkanTestSupport.UploadRgba(ctx, HeadlessVulkan.Transfer, 64, 64, px);
                }
            }
        });

        tests.Add(new TestCase
        {
            Area = "Stress",
            Name = "200 colour targets create + destroy (256x256)",
            Run = () =>
            {
                var ctx = HeadlessVulkan.Context;
                for (int i = 0; i < 200; i++)
                {
                    using var target = VulkanTestSupport.CreateColorTarget(ctx, 256, 256);
                }
            }
        });

        tests.Add(new TestCase
        {
            Area = "Stress",
            Name = "100 readbacks of a 256x256 texture",
            Run = () =>
            {
                var ctx = HeadlessVulkan.Context;
                using var tex = VulkanTestSupport.UploadRgba(ctx, HeadlessVulkan.Transfer, 256, 256, TextureTests.Pattern(256, 256));
                for (int i = 0; i < 100; i++)
                    VulkanReadback.ReadTexels(ctx, HeadlessVulkan.Transfer, tex);
            }
        });

        tests.Add(new TestCase
        {
            Area = "Stress",
            Name = "300 frames on a hidden window",
            Run = () =>
            {
                var api = Window.Api;
                for (int i = 0; i < 300; i++)
                {
                    if (!api.BeginFrame())
                        throw new TestFailure($"BeginFrame failed on frame {i}");
                    api.EndFrame();
                }
            }
        });

        tests.Add(new TestCase
        {
            Area = "Stress",
            Name = "20 swapchain resizes on a hidden window",
            Run = () =>
            {
                var api = Window.Api;
                for (int i = 0; i < 20; i++)
                {
                    uint w = (uint)(i % 2 == 0 ? 800 : 640);
                    uint h = (uint)(i % 2 == 0 ? 450 : 360);
                    api.ResizeSwapchain(w, h);
                }
            }
        });
    }
}
