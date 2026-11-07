using Virtual3D.Graphics;

namespace EngineTests.Facets;

/// <summary>
/// Graphics: enum and flag contracts shared by the renderers. Device behaviour (buffers, pipelines, sync) is
/// covered by VulkanTests, which owns the GPU paths.
/// </summary>
public static class GraphicsTests
{
    private const string Area = "Graphics";

    public static void Register(List<TestCase> compliance, List<TestCase> integrity, List<TestCase> benchmarks)
    {
        Catalog.Add(compliance, Area, "Backend enum has distinct values", () =>
        {
            var values = Enum.GetValues<GraphicsBackend>();
            Check.That(values.Length > 0, "at least one backend");
            Check.Equal(values.Length, values.Distinct().Count(), "distinct backend values");
        });

        Catalog.Add(compliance, Area, "Buffer usage flags are distinct and None is zero", () =>
        {
            var all = Enum.GetValues<GPUBufferUsageFlags>();
            Check.Equal(all.Length, all.Distinct().Count(), "distinct buffer usage values");
            Check.Equal(0u, (uint)GPUBufferUsageFlags.None, "None is zero");
        });

        Catalog.Add(integrity, Area, "Buffer usage flags combine to a non-zero mask", () =>
        {
            // Some flags are combinations of others (for example Staging), so only the total is checked.
            uint combined = 0;
            foreach (var flag in Enum.GetValues<GPUBufferUsageFlags>())
                combined |= (uint)flag;
            Check.That(combined != 0, "flags combine to a non-zero mask");
        });
    }
}
