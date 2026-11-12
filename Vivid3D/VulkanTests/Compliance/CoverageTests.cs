namespace VulkanTests;

/// <summary>Gap coverage: buffers, command buffers, the bindless table, the shipped 2D pipeline and the swapchain.</summary>
public static class CoverageTests
{
    public static void Register(List<TestCase> tests)
    {
        tests.Add(new TestCase
        {
            Area = "Buffer",
            Name = "Host-visible buffer round-trips bytes exactly",
            Run = () =>
            {
                var data = new byte[5000];
                for (int i = 0; i < data.Length; i++)
                    data[i] = (byte)(i * 31 + 7);
                var back = VulkanCoverageSupport.HostBufferRoundTrip(HeadlessVulkan.Context, data);
                Check.SequenceEqual(data, back, "buffer round-trip differs");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Command",
            Name = "Command buffer records an empty begin/end pair",
            Run = () =>
            {
                Check.That(VulkanCoverageSupport.RecordEmptyCommandBuffer(HeadlessVulkan.Transfer),
                    "command buffer was not created");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Bindless",
            Name = "Bindless table is created with a layout and shared set",
            Run = () =>
            {
                using var table = new BindlessTableVK(HeadlessVulkan.Context);
                Check.That(table.IsCreated, "table did not create its layout, pool and set");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Bindless",
            Name = "Each texture gets its own slot, and a repeat gets the same slot",
            Run = () =>
            {
                var ctx = HeadlessVulkan.Context;
                using var table = new BindlessTableVK(ctx);
                using var a = VulkanTestSupport.UploadRgba(ctx, HeadlessVulkan.Transfer, 4, 4, TextureTests.Pattern(4, 4));
                using var b = VulkanTestSupport.UploadRgba(ctx, HeadlessVulkan.Transfer, 4, 4, TextureTests.Pattern(4, 4));

                uint slotA = table.GetOrAddSlot(a);
                uint slotB = table.GetOrAddSlot(b);
                Check.That(slotA != 0 && slotB != 0, "a texture was given the reserved slot 0");
                Check.That(slotA != slotB, "two textures share one slot");
                Check.Equal(slotA, table.GetOrAddSlot(a), "repeat lookup changed the slot");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Pipeline",
            Name = "Shipped bindless 2D pipeline builds from its SPIR-V",
            Run = () =>
            {
                Check.That(VulkanCoverageSupport.BuildBindless2DPipeline(HeadlessVulkan.Context),
                    "bindless 2D pipeline did not build");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Swapchain",
            Name = "Swapchain has at least two images with a view each",
            Run = () =>
            {
                using var host = new HiddenWindowHost(320, 180);
                var swapchain = VulkanEngine.Swapchain;
                Check.That(swapchain.Images.Length >= 2, $"only {swapchain.Images.Length} swapchain images");
                Check.Equal(swapchain.Images.Length, swapchain.ImageViews.Length, "image view count differs from image count");
                Check.Equal(320u, swapchain.Extent.Width, "swapchain width");
                Check.Equal(180u, swapchain.Extent.Height, "swapchain height");
            }
        });
    }
}
