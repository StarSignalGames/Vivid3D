namespace VulkanTests;

/// <summary>Compute dispatch, push descriptors, device capabilities, present modes, and bindless overflow.</summary>
public static class RemainingTests
{
    public static void Register(List<TestCase> tests)
    {
        tests.Add(new TestCase
        {
            Area = "Compute",
            Name = "Compute dispatch writes value + index for every element",
            Run = () =>
            {
                uint[] data = VulkanComputeSupport.ComputeFill(HeadlessVulkan.Context, HeadlessVulkan.Transfer, 300, 1000);
                Check.Equal(300, data.Length, "result length");
                for (int i = 0; i < data.Length; i++)
                    Check.Equal(1000u + (uint)i, data[i], $"element {i}");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Compute",
            Name = "Compute dispatch handles a single element",
            Run = () =>
            {
                uint[] data = VulkanComputeSupport.ComputeFill(HeadlessVulkan.Context, HeadlessVulkan.Transfer, 1, 7);
                Check.Equal(7u, data[0], "single element");
            }
        });

        tests.Add(new TestCase
        {
            Area = "PushDescriptor",
            Name = "Empty push is a no-op when the extension is enabled",
            Run = () =>
            {
                var ctx = HeadlessVulkan.Context;
                if (!VulkanComputeSupport.PushDescriptorAvailable(ctx))
                    throw new TestSkippedException("VK_KHR_push_descriptor is not enabled on this device");
                Check.That(VulkanComputeSupport.PushEmptyDescriptorWrites(ctx, HeadlessVulkan.Transfer),
                    "empty push did not return normally");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Device",
            Name = "Capability probe runs on this device",
            Run = () =>
            {
                Check.That(VulkanComputeSupport.CapabilityProbeRuns(HeadlessVulkan.Context),
                    "capability probe did not complete");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Present",
            Name = "Default present mode is FIFO (vsync)",
            Run = () =>
            {
                VulkanSwapchain.PreferUncappedPresent = false;
                using var host = new HiddenWindowHost(320, 180);
                host.Api.ResizeSwapchain(320, 180);
                Check.Equal("PresentModeFifoKhr", VulkanEngine.Swapchain.PresentMode.ToString(), "default present mode");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Present",
            Name = "Uncapped present picks a non-FIFO mode when the device offers one",
            Run = () =>
            {
                using var host = new HiddenWindowHost(320, 180);
                try
                {
                    VulkanSwapchain.PreferUncappedPresent = true;
                    host.Api.ResizeSwapchain(320, 180);
                    string mode = VulkanEngine.Swapchain.PresentMode.ToString();
                    if (mode == "PresentModeFifoKhr")
                        throw new TestSkippedException("this device offers only FIFO presentation");
                    Check.That(mode is "PresentModeImmediateKhr" or "PresentModeMailboxKhr" or "PresentModeFifoRelaxedKhr", $"unexpected uncapped mode {mode}");
                }
                finally
                {
                    VulkanSwapchain.PreferUncappedPresent = false;
                    host.Api.ResizeSwapchain(320, 180);
                }
            }
        });

        tests.Add(new TestCase
        {
            Area = "Bindless",
            Name = "Textures beyond the table capacity fall back to slot 0",
            Run = () =>
            {
                var ctx = HeadlessVulkan.Context;
                // Capacity 4: slot 0 is reserved, so three textures fit.
                using var table = new BindlessTableVK(ctx, 4);
                using var a = VulkanTestSupport.UploadRgba(ctx, HeadlessVulkan.Transfer, 2, 2, TextureTests.Pattern(2, 2));
                using var b = VulkanTestSupport.UploadRgba(ctx, HeadlessVulkan.Transfer, 2, 2, TextureTests.Pattern(2, 2));
                using var c = VulkanTestSupport.UploadRgba(ctx, HeadlessVulkan.Transfer, 2, 2, TextureTests.Pattern(2, 2));
                using var d = VulkanTestSupport.UploadRgba(ctx, HeadlessVulkan.Transfer, 2, 2, TextureTests.Pattern(2, 2));

                Check.Equal(1u, table.GetOrAddSlot(a), "first texture slot");
                Check.Equal(2u, table.GetOrAddSlot(b), "second texture slot");
                Check.Equal(3u, table.GetOrAddSlot(c), "third texture slot");
                Check.Equal(0u, table.GetOrAddSlot(d), "overflow texture slot");
                Check.Equal(1u, table.GetOrAddSlot(a), "existing texture slot changed after overflow");
            }
        });
    }
}
