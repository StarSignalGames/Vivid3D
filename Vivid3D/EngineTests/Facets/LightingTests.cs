using Virtual3D.World;

namespace EngineTests.Facets;

/// <summary>Rendering: light defaults, shadow map quality and camera defaults.</summary>
public static class LightingTests
{
    private const string Area = "Rendering.Lighting";

    public static void Register(List<TestCase> compliance, List<TestCase> integrity, List<TestCase> benchmarks)
    {
        Catalog.Add(compliance, Area, "Light defaults are a white point light", () =>
        {
            var light = new GameLight3D();
            Check.Equal(Light3DType.Point, light.Type, "type");
            Check.Equal(Vector3.One, light.Color, "color");
            Check.Equal(1f, light.Intensity, "intensity");
            Check.Equal(10f, light.Range, "range");
            Check.Equal(-1, light.ShadowMapIdx, "shadow map index is unassigned");
        });

        Catalog.Add(compliance, Area, "Every shadow quality maps to a positive map size", () =>
        {
            foreach (LightShadowQuality q in Enum.GetValues<LightShadowQuality>())
                Check.That(LightShadowQualityUtil.ToPixels(q) > 0, $"{q} has a positive size");
        });

        Catalog.Add(compliance, Area, "Shadow quality sizes decrease from High to Retro", () =>
        {
            int high = LightShadowQualityUtil.ToPixels(LightShadowQuality.High);
            int mid = LightShadowQualityUtil.ToPixels(LightShadowQuality.Mid);
            int low = LightShadowQualityUtil.ToPixels(LightShadowQuality.Low);
            int retro = LightShadowQualityUtil.ToPixels(LightShadowQuality.Retro);
            Check.That(high > mid && mid > low && low > retro, $"sizes {high}, {mid}, {low}, {retro}");
        });

        Catalog.Add(integrity, Area, "Shadow quality round-trips through pixel sizes", () =>
        {
            foreach (LightShadowQuality q in Enum.GetValues<LightShadowQuality>())
                Check.Equal(q, LightShadowQualityUtil.FromPixels(LightShadowQualityUtil.ToPixels(q)), $"{q} round trip");
        });

        Catalog.Add(integrity, Area, "Non-positive shadow sizes fall back to Mid", () =>
        {
            Check.Equal(LightShadowQuality.Mid, LightShadowQualityUtil.FromPixels(0), "zero");
            Check.Equal(LightShadowQuality.Mid, LightShadowQualityUtil.FromPixels(-5), "negative");
        });

        Catalog.Add(compliance, Area, "Camera defaults are a 60 degree lens with a sane depth range", () =>
        {
            var cam = new CameraComponent();
            Check.Equal(60f, cam.FieldOfView, "field of view");
            Check.That(cam.NearPlane > 0f && cam.FarPlane > cam.NearPlane, "near and far planes");
            Check.That(cam.AspectRatio > 0f, "aspect ratio");
            Check.That(!cam.EnableDepthOfField, "depth of field off by default");
        });

        Catalog.Add(integrity, Area, "Camera focus range is non-negative and blur size is positive", () =>
        {
            var cam = new CameraComponent();
            Check.That(cam.FocusRange >= 0f, "focus range");
            Check.That(cam.MaxBlurSize > 0f, "max blur size");
        });
    }
}
