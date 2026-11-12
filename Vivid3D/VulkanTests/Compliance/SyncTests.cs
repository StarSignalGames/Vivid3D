namespace VulkanTests;

/// <summary>Frame synchronisation (timeline semaphore and per-slot bookkeeping) and image layout transitions.</summary>
public static class SyncTests
{
    public static void Register(List<TestCase> tests)
    {
        tests.Add(new TestCase
        {
            Area = "Sync",
            Name = "Frame sync creates its timeline semaphore",
            Run = () =>
            {
                using var sync = VulkanCoverageSupport.CreateFrameSync(HeadlessVulkan.Context);
                Check.That(VulkanCoverageSupport.TimelineExists(sync), "timeline semaphore was not created");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Sync",
            Name = "Signal values from the frame sync increase",
            Run = () =>
            {
                using var sync = VulkanCoverageSupport.CreateFrameSync(HeadlessVulkan.Context);
                ulong a = sync.AllocateSignalValue();
                ulong b = sync.AllocateSignalValue();
                Check.That(b > a, $"signal values did not increase: {a} then {b}");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Sync",
            Name = "Host signal moves the timeline to the requested value",
            Run = () =>
            {
                var ctx = HeadlessVulkan.Context;
                using var sync = VulkanCoverageSupport.CreateFrameSync(ctx);
                sync.HostSignal(7);
                Check.Equal(7UL, VulkanCoverageSupport.ReadTimelineValue(ctx, sync), "timeline value after host signal");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Sync",
            Name = "Wait returns once the timeline has reached its value",
            Run = () =>
            {
                var ctx = HeadlessVulkan.Context;
                using var sync = VulkanCoverageSupport.CreateFrameSync(ctx);
                sync.HostSignal(9);
                Check.That(VulkanCoverageSupport.WaitTimeline(ctx, sync, 9, 1_000_000_000UL), "wait for a reached value timed out");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Sync",
            Name = "Wait times out for a value that is never signalled",
            Run = () =>
            {
                var ctx = HeadlessVulkan.Context;
                using var sync = VulkanCoverageSupport.CreateFrameSync(ctx);
                Check.That(!VulkanCoverageSupport.WaitTimeline(ctx, sync, 1000, 1_000_000UL),
                    "wait for an unsignalled value reported success");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Sync",
            Name = "Per-slot completion values are kept per slot",
            Run = () =>
            {
                using var sync = VulkanCoverageSupport.CreateFrameSync(HeadlessVulkan.Context);
                // The frame sync has two slots (0 and 1).
                sync.SetRasterComplete(0, 42);
                sync.SetRasterComplete(1, 43);
                Check.Equal(42UL, sync.RasterComplete(0), "slot 0 raster value");
                Check.Equal(43UL, sync.RasterComplete(1), "slot 1 raster value");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Sync",
            Name = "Presentation can be reserved once per slot",
            Run = () =>
            {
                using var sync = VulkanCoverageSupport.CreateFrameSync(HeadlessVulkan.Context);
                ulong value = sync.ReservePresentationReady(0);
                Check.That(value > 0, "reservation returned no value");
                Check.That(sync.IsPresentationReserved(0), "slot 0 is not marked reserved");
                Check.That(!sync.IsPresentationReserved(1), "slot 1 was reserved by slot 0");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Sync",
            Name = "Layout transition to shader-read succeeds on a fresh colour target",
            Run = () =>
            {
                var ctx = HeadlessVulkan.Context;
                using var target = VulkanTestSupport.CreateColorTarget(ctx, 8, 8);
                Check.That(VulkanCoverageSupport.TransitionToShaderRead(ctx, HeadlessVulkan.Transfer, target),
                    "layout transition command failed");
                var back = VulkanReadback.ReadTexels(ctx, HeadlessVulkan.Transfer, target);
                Check.Equal(8 * 8 * 4, back.Length, "readback length after transition");
            }
        });
    }
}
