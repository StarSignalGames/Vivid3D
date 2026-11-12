using Virtual3D.Vulkan;

namespace VulkanTests;

/// <summary>Device lifetime and the transfer helper, through the engine's headless context.</summary>
public static class DeviceTests
{
    public static void Register(List<TestCase> tests)
    {
        tests.Add(new TestCase
        {
            Area = "Device",
            Name = "Headless device and graphics queue are created",
            Run = () =>
            {
                Check.That(VulkanTestSupport.IsDeviceAlive(HeadlessVulkan.Context),
                    "device or graphics queue handle is zero");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Device",
            Name = "Transfer helper records and runs a one-time command",
            Run = () =>
            {
                using var transfer = new VulkanTransfer(HeadlessVulkan.Context);
                bool ran = false;
                bool ok = transfer.ExecuteOneTimeCommand(cmd => { ran = true; });
                Check.That(ok, "one-time command reported failure");
                Check.That(ran, "one-time command body was not invoked");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Device",
            Name = "Transfer helper survives repeated one-time commands",
            Run = () =>
            {
                using var transfer = new VulkanTransfer(HeadlessVulkan.Context);
                for (int i = 0; i < 64; i++)
                {
                    bool ok = transfer.ExecuteOneTimeCommand(cmd => { });
                    Check.That(ok, $"one-time command {i} failed");
                }
            }
        });
    }
}
