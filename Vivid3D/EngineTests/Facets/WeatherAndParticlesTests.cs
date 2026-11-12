using Virtual3D.Draw;
using Virtual3D.Draw.Particles;

namespace EngineTests.Facets;

/// <summary>Rendering: rain weather settings and particle template defaults.</summary>
public static class WeatherAndParticlesTests
{
    private const string Area = "Rendering.Weather";
    private const string ParticleArea = "Rendering.Particles";

    public static void Register(List<TestCase> compliance, List<TestCase> integrity, List<TestCase> benchmarks)
    {
        Catalog.Add(compliance, Area, "Rain intensity and puddle amount stay in [0, 1]", () =>
        {
            Check.That(RainWeatherSettings.Intensity >= 0f && RainWeatherSettings.Intensity <= 1f, "intensity");
            Check.That(RainWeatherSettings.PuddleAmount >= 0f && RainWeatherSettings.PuddleAmount <= 1f, "puddle amount");
        });

        Catalog.Add(compliance, Area, "Rain puddle fade time and radius are positive", () =>
        {
            Check.That(RainWeatherSettings.PuddleFadeSeconds > 0f, "fade time");
            Check.That(RainWeatherSettings.PuddleRadius > 0f, "puddle radius");
        });

        Catalog.Add(integrity, Area, "Rain wetness stays in [0, 1]", () =>
        {
            float w = RainWeatherSettings.Wetness;
            Check.That(w >= 0f && w <= 1f, $"wetness {w}");
        });

        Catalog.Add(compliance, ParticleArea, "A new particle template is empty and not composite", () =>
        {
            var t = new ParticleTemplate();
            Check.That(t.Layers.Count == 0, "no layers");
            Check.That(!t.IsComposite, "not composite");
            Check.That(t.SpawnMode == ParticleSpawnMode3D.Constant, "constant spawn");
        });

        Catalog.Add(compliance, ParticleArea, "Template categories default to Misc", () =>
        {
            Check.Equal("Misc", new ParticleTemplate().Category, "default category");
        });

        Catalog.Add(integrity, ParticleArea, "Template layers keep their order", () =>
        {
            var t = new ParticleTemplate();
            t.Layers.Add(new ParticleTemplate { Name = "first" });
            t.Layers.Add(new ParticleTemplate { Name = "second" });
            Check.Equal("first", t.Layers[0].Name, "first layer");
            Check.Equal("second", t.Layers[1].Name, "second layer");
        });
    }
}
