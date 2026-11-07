using Virtual3D.Draw;
using Virtual3D.Draw.Particles;
using Virtual3D.ECS;

namespace EngineTests.Facets;

/// <summary>Benchmarks for sections not measured elsewhere: mesh generation, lights in the ECS, and particle templates.</summary>
public static class SectionBenchmarks
{
    private const string Area = "Bench.Sections";

    public static void Register(List<TestCase> compliance, List<TestCase> integrity, List<TestCase> benchmarks)
    {
        Catalog.Add(benchmarks, Area, "Mesh generation: UV sphere, 32 x 16", () =>
        {
            Bench.Measure("Draw.Mesh.CreateUvSphere.32x16", 20, () => Mesh.CreateUvSphere(0.5f, 32, 16), batches: 9);
        });

        Catalog.Add(benchmarks, Area, "Mesh generation: icosphere, subdivision 3", () =>
        {
            Bench.Measure("Draw.Mesh.CreateIcoSphere.3", 5, () => Mesh.CreateIcoSphere(3), batches: 9);
        });

        Catalog.Add(benchmarks, Area, "Mesh generation: grid, 64 x 64", () =>
        {
            Bench.Measure("Draw.Mesh.CreateGrid.64x64", 20, () => Mesh.CreateGrid(64, 64, 10f, 10f), batches: 9);
        });

        Catalog.Add(benchmarks, Area, "Lights: register 1,000 point lights in the ECS", () =>
        {
            Bench.Measure("ECS.AddLight.1000", 5, () =>
            {
                var reg = new ECSRegistry();
                for (int i = 0; i < 1000; i++)
                {
                    int e = reg.CreateEntity();
                    reg.AddLight(e, new Vector3(1f, 0.8f, 0.6f), 2f, 10f);
                }
            }, batches: 9);
        });

        Catalog.Add(benchmarks, Area, "Particles: build a 8-layer template", () =>
        {
            Bench.Measure("Particles.ParticleTemplate.Build8", 500, () =>
            {
                var t = new ParticleTemplate { Name = "bench", Category = "Test" };
                for (int i = 0; i < 8; i++)
                    t.Layers.Add(new ParticleTemplate { Name = $"layer{i}" });
                GC.KeepAlive(t);
            }, batches: 9);
        });
    }
}
