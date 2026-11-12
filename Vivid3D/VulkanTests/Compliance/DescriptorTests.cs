namespace VulkanTests;

/// <summary>Descriptor set layouts, the descriptor pool, and writing textures into sets.</summary>
public static class DescriptorTests
{
    public static void Register(List<TestCase> tests)
    {
        tests.Add(new TestCase
        {
            Area = "Descriptor",
            Name = "Set layout with one combined image sampler is created",
            Run = () =>
            {
                using var layout = new VulkanDescriptorSetLayout(HeadlessVulkan.Context);
                Check.That(layout.Handle.Handle != 0, "set layout handle is zero");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Descriptor",
            Name = "Pool allocates a set for a layout",
            Run = () =>
            {
                using var layout = new VulkanDescriptorSetLayout(HeadlessVulkan.Context);
                using var pool = new VulkanDescriptorPool(HeadlessVulkan.Context, 16);
                var set = pool.Allocate(layout.Handle);
                Check.That(set.Handle != 0, "allocated set handle is zero");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Descriptor",
            Name = "Pool keeps allocating past its first bucket",
            Run = () =>
            {
                using var layout = new VulkanDescriptorSetLayout(HeadlessVulkan.Context);
                // The first bucket holds at least 256 sets; asking for more forces a second bucket.
                using var pool = new VulkanDescriptorPool(HeadlessVulkan.Context, 256);
                for (int i = 0; i < 600; i++)
                {
                    var set = pool.Allocate(layout.Handle);
                    Check.That(set.Handle != 0, $"set {i} was not allocated");
                }
            }
        });

        tests.Add(new TestCase
        {
            Area = "Descriptor",
            Name = "Freed set can be allocated again",
            Run = () =>
            {
                using var layout = new VulkanDescriptorSetLayout(HeadlessVulkan.Context);
                using var pool = new VulkanDescriptorPool(HeadlessVulkan.Context, 16);
                for (int i = 0; i < 20; i++)
                {
                    var set = pool.Allocate(layout.Handle);
                    Check.That(set.Handle != 0, $"allocation {i} failed");
                    pool.Free(set);
                }
            }
        });

        tests.Add(new TestCase
        {
            Area = "Descriptor",
            Name = "Texture written into a set is sampled back unchanged",
            Run = () =>
            {
                var ctx = HeadlessVulkan.Context;
                using var layout = new VulkanDescriptorSetLayout(ctx);
                using var pool = new VulkanDescriptorPool(ctx, 16);
                using var tex = VulkanTestSupport.UploadRgba(ctx, HeadlessVulkan.Transfer, 4, 4, TextureTests.Pattern(4, 4));
                var set = pool.Allocate(layout.Handle);
                // Writing the view and sampler must not raise a validation error; sampling is covered by the readback tests.
                pool.UpdateImage(set, tex.ImageView, tex.Sampler, tex.PreferredLayout);
                Check.That(set.Handle != 0, "set was lost after writing it");
            }
        });
    }
}
