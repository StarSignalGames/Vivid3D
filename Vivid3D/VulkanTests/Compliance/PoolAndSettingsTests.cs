namespace VulkanTests;

/// <summary>Staging buffer reuse, odd-sized texture round trips, and the uncapped-present engine setting.</summary>
public static class PoolAndSettingsTests
{
    public static void Register(List<TestCase> tests)
    {
        tests.Add(new TestCase
        {
            Area = "Pool",
            Name = "Staging buffer is reused after it is returned",
            Run = () =>
            {
                var ctx = HeadlessVulkan.Context;
                var first = VulkanStagingPool.Rent(ctx, 1000);
                VulkanStagingPool.Return(ctx, first);
                var second = VulkanStagingPool.Rent(ctx, 1000);
                Check.That(ReferenceEquals(first, second), "a returned staging buffer was not handed out again");
                VulkanStagingPool.Return(ctx, second);
            }
        });

        tests.Add(new TestCase
        {
            Area = "Pool",
            Name = "Staging buffer is at least the requested size",
            Run = () =>
            {
                var ctx = HeadlessVulkan.Context;
                var buf = VulkanStagingPool.Rent(ctx, 300_000);
                Check.That(buf.Size >= 300_000, $"buffer size {buf.Size} is smaller than the request");
                VulkanStagingPool.Return(ctx, buf);
            }
        });

        tests.Add(new TestCase
        {
            Area = "Texture",
            Name = "1x1 texture round-trips exactly",
            Run = () =>
            {
                var ctx = HeadlessVulkan.Context;
                var px = new byte[] { 12, 200, 7, 255 };
                using var tex = VulkanTestSupport.UploadRgba(ctx, HeadlessVulkan.Transfer, 1, 1, px);
                var back = VulkanReadback.ReadTexels(ctx, HeadlessVulkan.Transfer, tex);
                Check.SequenceEqual(px, back, "1x1 round-trip differs");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Texture",
            Name = "Odd-sized texture (301x77) round-trips exactly",
            Run = () =>
            {
                var ctx = HeadlessVulkan.Context;
                var src = TextureTests.Pattern(301, 77);
                using var tex = VulkanTestSupport.UploadRgba(ctx, HeadlessVulkan.Transfer, 301, 77, src);
                var back = VulkanReadback.ReadTexels(ctx, HeadlessVulkan.Transfer, tex);
                Check.SequenceEqual(src, back, "301x77 round-trip differs");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Settings",
            Name = "Uncapped present is off by default",
            Run = () =>
            {
                Check.That(!Virtual3D.Core.EngineSettings.PresentUncappedEnabled, "uncapped present is on by default");
                Check.That(!Virtual3D.Vulkan.VulkanSwapchain.PreferUncappedPresent, "swapchain prefers uncapped present by default");
            }
        });
    }
}
