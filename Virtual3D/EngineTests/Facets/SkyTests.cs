using Virtual3D.Draw;

namespace EngineTests.Facets;

/// <summary>Rendering: physically based sky astronomy (sun and moon positions, lighting).</summary>
public static class SkyTests
{
    private const string Area = "Rendering.Sky";

    public static void Register(List<TestCase> compliance, List<TestCase> integrity, List<TestCase> benchmarks)
    {
        Catalog.Add(compliance, Area, "Sun is above the horizon at midday", () =>
        {
            var s = PbrSkyAstronomy.Evaluate(12f, 172, 51.5f, 0f, 2024);
            Check.That(s.SunElevation > 0f, $"midday sun elevation {s.SunElevation}");
        });

        Catalog.Add(compliance, Area, "Sun is below the horizon at midnight", () =>
        {
            var s = PbrSkyAstronomy.Evaluate(0f, 80, 51.5f, 0f, 2024);
            Check.That(s.SunElevation < 0f, $"midnight sun elevation {s.SunElevation}");
        });

        Catalog.Add(compliance, Area, "Sun direction is a unit vector", () =>
        {
            var s = PbrSkyAstronomy.Evaluate(9f, 100, 40f, 0f, 2024);
            Check.That(Math.Abs(s.SunDir.Length - 1f) < 1e-3f, $"sun direction length {s.SunDir.Length}");
        });

        Catalog.Add(compliance, Area, "Night factor and moon fraction stay in [0, 1]", () =>
        {
            for (int h = 0; h < 24; h++)
            {
                var s = PbrSkyAstronomy.Evaluate(h, 200, 35f, 0f, 2024);
                Check.That(s.NightFactor >= 0f && s.NightFactor <= 1f, $"night factor at {h}h = {s.NightFactor}");
                Check.That(s.MoonFraction >= 0f && s.MoonFraction <= 1f, $"moon fraction at {h}h = {s.MoonFraction}");
            }
        });

        Catalog.Add(integrity, Area, "Sky evaluation is deterministic", () =>
        {
            var a = PbrSkyAstronomy.Evaluate(15.5f, 42, 48f, 2f, 2025);
            var b = PbrSkyAstronomy.Evaluate(15.5f, 42, 48f, 2f, 2025);
            Check.Equal(a.SunDir, b.SunDir, "sun direction");
            Check.Equal(a.SunElevation, b.SunElevation, "sun elevation");
        });

        Catalog.Add(integrity, Area, "Sun elevation rises then falls across the day", () =>
        {
            float prev = PbrSkyAstronomy.Evaluate(0f, 120, 45f, 0f, 2024).SunElevation;
            bool rising = true;
            int turns = 0;
            for (int i = 1; i <= 96; i++)
            {
                float e = PbrSkyAstronomy.Evaluate(i * 0.25f, 120, 45f, 0f, 2024).SunElevation;
                bool up = e >= prev;
                if (up != rising)
                {
                    turns++;
                    rising = up;
                }
                prev = e;
            }
            Check.That(turns <= 2, $"sun elevation changed direction {turns} times over 24 h");
        });

        Catalog.Add(integrity, Area, "Environment time setters reach the sky", () =>
        {
            float saved = PbrSkySettings.TimeOfDayHours;
            try
            {
                PbrSkySettings.TimeOfDayHours = 6f;
                Check.Equal(6f, PbrSkySettings.TimeOfDayHours, "time of day set");
            }
            finally
            {
                PbrSkySettings.TimeOfDayHours = saved;
            }
        });

        Catalog.Add(benchmarks, Area, "Sky evaluation", () =>
        {
            float sink = 0f;
            Bench.Measure("Rendering.PbrSky.Evaluate", 100_000, () => sink += PbrSkyAstronomy.Evaluate(13.25f, 170, 51.5f, 0f, 2024).SunElevation);
            GC.KeepAlive(sink);
        });
    }
}
