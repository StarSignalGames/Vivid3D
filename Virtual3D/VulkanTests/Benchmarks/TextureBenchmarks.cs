using Virtual3D.Vulkan;

namespace VulkanTests;

/// <summary>Timed texture operations, used to find where the Vulkan layer spends its time.</summary>
public static class TextureBenchmarks
{
    public static void Register(List<TestCase> tests)
    {
        byte[] big = TextureTests.Pattern(1024, 1024);

        // Readback alone: the texture is uploaded once, outside the timed run.
        VulkanTexture? preloaded = null;
        // Same readback, writing into one reused destination array (no allocation per read).
        byte[]? reusedDestination = null;
        tests.Add(new TestCase
        {
            Area = "Texture",
            Name = "Readback 1024x1024 into a reused buffer",
            Run = () =>
            {
                preloaded ??= VulkanTestSupport.UploadRgba(HeadlessVulkan.Context, HeadlessVulkan.Transfer, 1024, 1024, big);
                reusedDestination ??= new byte[1024 * 1024 * 4];
                VulkanReadback.ReadTexels(HeadlessVulkan.Context, HeadlessVulkan.Transfer, preloaded, reusedDestination);
            }
        });
        tests.Add(new TestCase
        {
            Area = "Texture",
            Name = "Readback only, 1024x1024 (texture already on the GPU)",
            Run = () =>
            {
                preloaded ??= VulkanTestSupport.UploadRgba(HeadlessVulkan.Context, HeadlessVulkan.Transfer, 1024, 1024, big);
                VulkanReadback.ReadTexels(HeadlessVulkan.Context, HeadlessVulkan.Transfer, preloaded);
            }
        });
        tests.Add(new TestCase
        {
            Area = "Texture",
            Name = "Upload 1024x1024 RGBA",
            Run = () =>
            {
                using var tex = VulkanTestSupport.UploadRgba(HeadlessVulkan.Context, HeadlessVulkan.Transfer, 1024, 1024, big);
            }
        });

        tests.Add(new TestCase
        {
            Area = "Texture",
            Name = "Upload + readback 1024x1024 RGBA (readback cost = this minus Upload)",
            Run = () =>
            {
                using var tex = VulkanTestSupport.UploadRgba(HeadlessVulkan.Context, HeadlessVulkan.Transfer, 1024, 1024, big);
                VulkanReadback.ReadTexels(HeadlessVulkan.Context, HeadlessVulkan.Transfer, tex);
            }
        });

        tests.Add(new TestCase
        {
            Area = "Texture",
            Name = "Create and destroy 512x512 colour target",
            Run = () =>
            {
                using var target = VulkanTestSupport.CreateColorTarget(HeadlessVulkan.Context, 512, 512);
            }
        });
    }
}
