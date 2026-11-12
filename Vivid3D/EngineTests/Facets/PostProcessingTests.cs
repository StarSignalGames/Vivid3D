using System.Reflection;
using Virtual3D.World;

namespace EngineTests.Facets;

/// <summary>
/// Post processing: every concrete post-process effect is discovered by reflection, so new effects are covered
/// automatically. Pixel output of each effect needs the GPU and is covered by the render-output suite.
/// </summary>
public static class PostProcessingTests
{
    private const string Area = "PostProcessing";

    private static List<Type> ConcreteEffects()
    {
        return typeof(PostProcess).Assembly.GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract && typeof(PostProcess).IsAssignableFrom(t))
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToList();
    }

    public static void Register(List<TestCase> compliance, List<TestCase> integrity, List<TestCase> benchmarks)
    {
        Catalog.Add(compliance, Area, "Every post-process effect constructs and names itself", () =>
        {
            var types = ConcreteEffects();
            Check.That(types.Count > 0, "at least one effect is discovered");
            var failures = new List<string>();
            foreach (var type in types)
            {
                // Effects that need constructor arguments (for example a graph) are checked by the code that owns them.
                if (type.GetConstructor(Type.EmptyTypes) == null)
                    continue;
                try
                {
                    using var instance = (PostProcess)Activator.CreateInstance(type)!;
                    if (string.IsNullOrWhiteSpace(instance.Name))
                        failures.Add($"{type.Name}: empty Name");
                }
                catch (Exception ex) when (ex is TargetInvocationException or MissingMethodException or MemberAccessException)
                {
                    failures.Add($"{type.Name}: {(ex.InnerException ?? ex).GetType().Name}");
                }
            }
            Check.That(failures.Count == 0, "effects that failed: " + string.Join("; ", failures));
        });

        Catalog.Add(compliance, Area, "Post-process display names are unique", () =>
        {
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var type in ConcreteEffects())
            {
                try
                {
                    using var instance = (PostProcess)Activator.CreateInstance(type)!;
                    string name = instance.Name;
                    if (names.TryGetValue(name, out string? other))
                        throw new TestFailure($"'{name}' is used by both {other} and {type.Name}");
                    names[name] = type.Name;
                }
                catch (TargetInvocationException) { /* reported by the construction test */ }
                catch (MissingMethodException) { /* no parameterless constructor: not constructible here */ }
            }
        });

        Catalog.Add(compliance, Area, "Bloom defaults are a soft, bounded bright-pass", () =>
        {
            var bloom = new BloomPostProcess();
            Check.That(bloom.Threshold > 0f && bloom.Threshold <= 1f, "threshold in (0, 1]");
            Check.That(bloom.SoftKnee >= 0f && bloom.SoftKnee <= 1f, "soft knee in [0, 1]");
            Check.That(bloom.Intensity > 0f, "intensity is positive");
            Check.That(bloom.ClampMax > 0f, "clamp is positive");
        });

        Catalog.Add(integrity, Area, "Bloom blur radius is an alias of scatter", () =>
        {
            var bloom = new BloomPostProcess { Scatter = 2.5f };
            Check.Equal(2.5f, bloom.BlurRadius, "BlurRadius reads Scatter");
            bloom.BlurRadius = 3.25f;
            Check.Equal(3.25f, bloom.Scatter, "Scatter follows BlurRadius");
        });

        Catalog.Add(integrity, Area, "Effect enabled flag reads back what was set", () =>
        {
            var bloom = new BloomPostProcess { Enabled = true };
            Check.That(bloom.Enabled, "enabled on");
            bloom.Enabled = false;
            Check.That(!bloom.Enabled, "enabled off");
        });
    }
}
