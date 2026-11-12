using EngineTests.Render;
using Virtual3D.World;

namespace EngineTests.Facets;

/// <summary>
/// Render output: invariants on frames produced by the engine's real 3D renderer, for the generated test scene. The
/// checks are properties every correct frame must have (finite values, visible geometry, occlusion, light response,
/// determinism), not comparisons against stored images.
/// </summary>
public static class RenderOutputTests
{
    private const string Area = "RenderOutput";
    private const int Size = 128;

    /// <summary>Loads the test scene, applies the edits, and renders it in the shared engine window.</summary>
    private static RenderHarness.Result RenderTest(Action<GameGraph>? edit = null,
        Action<List<Virtual3D.World.PostProcess>>? post = null)
    {
        RenderHarness.SharedHost(Size, Size);
        var (graph, camera) = RenderHarness.LoadTestScene();
        edit?.Invoke(graph);
        return RenderHarness.Render(Size, Size, graph, camera, post);
    }

    private static T Effect<T>(List<Virtual3D.World.PostProcess> list) where T : Virtual3D.World.PostProcess =>
        list.OfType<T>().First();

    /// <summary>Sum of absolute horizontal and vertical luminance steps inside a rectangle. High where detail is sharp.</summary>
    private static double EdgeEnergy(float[] rgba, int x0, int y0, int x1, int y1)
    {
        double sum = 0;
        float Lum(int x, int y) { int i = (y * Size + x) * 4; return (rgba[i] + rgba[i + 1] + rgba[i + 2]) / 3f; }
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                if (x + 1 < x1) sum += MathF.Abs(Lum(x + 1, y) - Lum(x, y));
                if (y + 1 < y1) sum += MathF.Abs(Lum(x, y + 1) - Lum(x, y));
            }
        return sum;
    }

    /// <summary>Depth of field effect with the given focus point, enabled for this render.</summary>
    private static Action<List<Virtual3D.World.PostProcess>> Dof(float focusPoint, float focusRange) => list =>
    {
        var dof = list.OfType<Virtual3D.World.DepthOfFieldPostProcess>().FirstOrDefault();
        if (dof == null)
        {
            dof = new Virtual3D.World.DepthOfFieldPostProcess();
            list.Add(dof);
        }
        dof.Enabled = true;
        dof.FocusPoint = focusPoint;
        dof.FocusRange = focusRange;
        dof.BlurAmount = 25f;
    };

    private static int ChangedPixels(float[] a, float[] b, float threshold)
    {
        int n = 0;
        for (int i = 0; i < a.Length; i += 4)
            if (MathF.Abs(a[i] - b[i]) + MathF.Abs(a[i + 1] - b[i + 1]) + MathF.Abs(a[i + 2] - b[i + 2]) > threshold)
                n++;
        return n;
    }

    private static double MeanLuminance(float[] rgba)
    {
        double sum = 0;
        int n = rgba.Length / 4;
        for (int i = 0; i < rgba.Length; i += 4)
            sum += (rgba[i] + rgba[i + 1] + rgba[i + 2]) / 3.0;
        return sum / n;
    }

    private static GameNode Node(GameGraph graph, string name) =>
        graph.Roots.OfType<GameNode>().First(n => n.Name == name);

    public static void Register(List<TestCase> compliance, List<TestCase> integrity, List<TestCase> benchmarks)
    {
        Catalog.Add(compliance, Area, "Frame values are finite and non-negative", () =>
        {
            var frame = RenderTest();
            int bad = 0;
            float lowest = 0f;
            foreach (float v in frame.Rgba)
            {
                if (!float.IsFinite(v)) bad++;
                else if (v < lowest) lowest = v;
            }
            Check.Equal(0, bad, "non-finite values in the frame");
            Check.That(lowest > -1e-3f, $"most negative value {lowest}");
        });

        Catalog.Add(compliance, Area, "Frame shows visible geometry", () =>
        {
            var frame = RenderTest();
            int lit = 0;
            for (int i = 0; i < frame.Rgba.Length; i += 4)
                if (frame.Rgba[i] + frame.Rgba[i + 1] + frame.Rgba[i + 2] > 0.05f)
                    lit++;
            double share = lit / (double)(Size * Size);
            Check.That(share > 0.05, $"lit share {share:P1} is below 5%");
        });

        Catalog.Add(integrity, Area, "Switching the point light off darkens the frame", () =>
        {
            var on = RenderTest();
            var off = RenderTest(graph =>
            {
                Node(graph, "PointLight").GetComponent<GameLight3D>()!.Intensity = 0f;
            });
            // Both frames come from the same scene and camera, so only the light changed.
            double meanOn = MeanLuminance(on.Rgba), meanOff = MeanLuminance(off.Rgba);
            Check.That(meanOn > meanOff, $"mean luminance on {meanOn:F4} vs off {meanOff:F4}");
        });

        Catalog.Add(integrity, Area, "The cube casts shadow on the ground", () =>
        {
            var with = RenderTest();
            var without = RenderTest(graph => graph.Roots.Remove(Node(graph, "Cube")));
            // Pixels that are brighter without the cube are where the cube blocks light: its shadow and the cube itself.
            int darkened = 0;
            for (int i = 0; i < with.Rgba.Length; i += 4)
            {
                float a = with.Rgba[i] + with.Rgba[i + 1] + with.Rgba[i + 2];
                float b = without.Rgba[i] + without.Rgba[i + 1] + without.Rgba[i + 2];
                if (b - a > 0.02f)
                    darkened++;
            }
            Check.That(darkened > 0, "removing the cube brightens no pixels, so nothing is shadowed or occluded");
        });

        Catalog.Add(integrity, Area, "Bloom adds light around bright areas", () =>
        {
            var off = RenderTest();
            var on = RenderTest(null, list =>
            {
                var bloom = Effect<Virtual3D.World.BloomPostProcess>(list);
                bloom.Enabled = true;
                bloom.Threshold = 0.3f; // low threshold so the lit surfaces in this scene pass the bright-pass
                bloom.Intensity = 1f;
            });
            double meanOn = MeanLuminance(on.Rgba), meanOff = MeanLuminance(off.Rgba);
            Check.That(meanOn >= meanOff, $"bloom darkened the frame: on {meanOn:F4} vs off {meanOff:F4}");
            int changed = ChangedPixels(off.Rgba, on.Rgba, 0.01f);
            Check.That(changed > 0, "bloom changed no pixels");
        });

        Catalog.Add(integrity, Area, "ACES tonemapping compresses highlights and stays in range", () =>
        {
            var linear = RenderTest();
            var aces = RenderTest(null, list =>
            {
                Effect<Virtual3D.World.AcesTonemapPostProcess>(list).Enabled = true;
            });
            int changed = ChangedPixels(linear.Rgba, aces.Rgba, 0.01f);
            Check.That(changed > 0, "ACES changed no pixels");
            Check.That(aces.Rgba.All(v => v >= 0f && v <= 1f), "ACES output left the displayable range");
        });

        Catalog.Add(compliance, Area, "Depth of field has a Vulkan implementation", () =>
        {
            // The Vulkan path is ApplyVulkan. Without it, an enabled effect has nothing to draw on the Vulkan frame.
            bool hasVulkanPath = typeof(Virtual3D.World.DepthOfFieldPostProcess)
                .GetMethod(nameof(Virtual3D.World.PostProcess.ApplyVulkan))?.DeclaringType == typeof(Virtual3D.World.DepthOfFieldPostProcess);
            Check.That(hasVulkanPath, "DepthOfFieldPostProcess only implements the OpenGL-style Apply; enabling it blanks the Vulkan frame");
        });

        Catalog.Add(integrity, Area, "Enabled depth of field keeps the frame lit", () =>
        {
            var blurred = RenderTest(null, Dof(focusPoint: 1f, focusRange: 0.5f));
            double mean = MeanLuminance(blurred.Rgba);
            Check.That(mean > 0.01, $"mean luminance with depth of field on is {mean:F4}");
        });

        Catalog.Add(integrity, Area, "Depth of field defocuses the whole frame when focus is far from it", () =>
        {
            var sharp = RenderTest();
            // Focus 1 unit from the camera with a narrow range: the cube (about 6 units away) and the ground are defocused.
            var blurred = RenderTest(null, Dof(focusPoint: 1f, focusRange: 0.5f));
            // A black frame has no edges, so it must not pass as "defocused". Check it is lit first.
            Check.That(MeanLuminance(blurred.Rgba) > 0.01, "the defocused frame is black, so it cannot be compared");
            double before = EdgeEnergy(sharp.Rgba, 0, 0, Size, Size);
            double after = EdgeEnergy(blurred.Rgba, 0, 0, Size, Size);
            Check.That(after < before * 0.9, $"edge energy {before:F2} -> {after:F2}; defocus should lower it by 10% or more");
        });

        Catalog.Add(integrity, Area, "Depth of field keeps the focused cube sharper than the defocused one", () =>
        {
            var sharp = RenderTest();
            var focused = RenderTest(null, Dof(focusPoint: 6f, focusRange: 2f));
            var defocused = RenderTest(null, Dof(focusPoint: 1f, focusRange: 0.5f));
            // Measure where the sharp frame has the most detail (silhouettes and edges), not a fixed spot.
            const int w = 48, step = 8;
            int bestX = 0, bestY = 0;
            double best = -1;
            for (int y = 0; y + w <= Size; y += step)
                for (int x = 0; x + w <= Size; x += step)
                {
                    double e = EdgeEnergy(sharp.Rgba, x, y, x + w, y + w);
                    if (e > best) { best = e; bestX = x; bestY = y; }
                }
            Check.That(MeanLuminance(focused.Rgba) > 0.01, "the focused frame is black, so it cannot be compared");
            Check.That(best > 0, "the sharp frame has no detail to measure");
            double inFocus = EdgeEnergy(focused.Rgba, bestX, bestY, bestX + w, bestY + w);
            double outOfFocus = EdgeEnergy(defocused.Rgba, bestX, bestY, bestX + w, bestY + w);
            Check.That(inFocus > outOfFocus, $"detail at ({bestX},{bestY}) in focus {inFocus:F2} vs defocused {outOfFocus:F2}");
        });

        Catalog.Add(integrity, Area, "Rendering the same scene twice gives the same frame", () =>
        {
            var a = RenderTest();
            var b = RenderTest();
            float worst = 0f;
            for (int i = 0; i < a.Rgba.Length; i++)
                worst = MathF.Max(worst, MathF.Abs(a.Rgba[i] - b.Rgba[i]));
            Check.That(worst < 1e-3f, $"largest difference between two renders {worst}");
        });
    }
}
