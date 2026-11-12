using Virtual3D.ECS;

namespace EngineTests.Facets;

/// <summary>ECS: entity creation, component masks, cloning and comparison.</summary>
public static class EcsTests
{
    private const string Area = "ECS";
    private const byte MaskLight = 4; // ECSRegistry component bits: 1 transform, 2 renderable, 4 light

    public static void Register(List<TestCase> compliance, List<TestCase> integrity, List<TestCase> benchmarks)
    {
        Catalog.Add(compliance, Area, "CreateEntity counts and activates entities", () =>
        {
            var reg = new ECSRegistry();
            int e0 = reg.CreateEntity();
            int e1 = reg.CreateEntity();
            Check.Equal(2, reg.EntityCount, "entity count");
            Check.That(reg.IsEntityActive(e0) && reg.IsEntityActive(e1), "new entities are active");
            Check.That(e1 != e0, "entity ids are distinct");
        });

        Catalog.Add(compliance, Area, "AddTransform sets the transform bit and stores the matrix", () =>
        {
            var reg = new ECSRegistry();
            int e = reg.CreateEntity();
            var m = Matrix4.CreateTranslation(1, 2, 3);
            reg.AddTransform(e, m);
            Check.That((reg.GetComponentMask(e) & ECSRegistry.MaskTransform) != 0, "transform bit set");
            Check.Equal(m, reg.Transforms[e].WorldMatrix, "stored world matrix");
        });

        Catalog.Add(compliance, Area, "AddLight and RemoveLight toggle the light bit", () =>
        {
            var reg = new ECSRegistry();
            int e = reg.CreateEntity();
            reg.AddLight(e, new Vector3(1, 0.5f, 0.25f), 2f, 10f);
            Check.That((reg.GetComponentMask(e) & MaskLight) != 0, "light bit set after AddLight");
            Check.Equal(2f, reg.Lights[e].Intensity, "stored intensity");
            Check.Equal(10f, reg.Lights[e].Range, "stored range");
            reg.RemoveLight(e);
            Check.That((reg.GetComponentMask(e) & MaskLight) == 0, "light bit cleared after RemoveLight");
        });

        Catalog.Add(compliance, Area, "Clear empties the registry", () =>
        {
            var reg = new ECSRegistry();
            reg.CreateEntity();
            reg.CreateEntity();
            reg.Clear();
            Check.Equal(0, reg.EntityCount, "entity count after Clear");
        });

        Catalog.Add(integrity, Area, "Clone matches the source until one of them changes", () =>
        {
            var reg = new ECSRegistry();
            int e = reg.CreateEntity();
            reg.AddTransform(e, Matrix4.CreateScale(2f));
            var copy = reg.Clone();
            Check.That(copy.Matches(reg), "clone matches original");
            Check.That(copy.StructureMatches(reg), "clone structure matches original");
            reg.AddLight(e, Vector3.One, 1f, 5f);
            Check.That(!copy.Matches(reg), "clone no longer matches after the original changed");
        });

        Catalog.Add(integrity, Area, "CopyFrom makes the destination match the source", () =>
        {
            var source = new ECSRegistry();
            int e = source.CreateEntity();
            source.AddTransform(e, Matrix4.CreateTranslation(4, 5, 6));
            var dest = new ECSRegistry();
            dest.CopyFrom(source);
            Check.Equal(source.EntityCount, dest.EntityCount, "entity count after CopyFrom");
            Check.That(dest.Matches(source), "destination matches source");
        });

        Catalog.Add(integrity, Area, "Entities beyond the count are inactive", () =>
        {
            var reg = new ECSRegistry();
            for (int i = 0; i < 3; i++)
                reg.CreateEntity();
            for (int i = 0; i < 3; i++)
                Check.That(reg.IsEntityActive(i), $"entity {i} active");
            Check.That(!reg.IsEntityActive(3), "entity 3 inactive");
        });

        Catalog.Add(benchmarks, Area, "CreateEntity and AddTransform", () =>
        {
            var reg = new ECSRegistry();
            var m = Matrix4.CreateTranslation(1, 0, 0);
            Bench.Measure("ECS.CreateEntity+AddTransform", 5000, () =>
            {
                if (reg.EntityCount >= ECSRegistry.MaxEntities - 1)
                    reg.Clear();
                int e = reg.CreateEntity();
                reg.AddTransform(e, m);
            });
        });
    }
}
