using Virtual3D.Core;

namespace EngineTests.Facets;

/// <summary>Core: bounding volumes, job system and parallel loops.</summary>
public static class CoreTests
{
    private const string Area = "Core";

    public static void Register(List<TestCase> compliance, List<TestCase> integrity, List<TestCase> benchmarks)
    {
        Catalog.Add(compliance, Area, "BoundingBox.FromPoints spans all points", () =>
        {
            var box = BoundingBox.FromPoints(new[] { new Vector3(-1, 2, 0), new Vector3(3, -4, 5), new Vector3(0, 0, -2) });
            Check.Equal(new Vector3(-1, -4, -2), box.Min, "min");
            Check.Equal(new Vector3(3, 2, 5), box.Max, "max");
        });

        Catalog.Add(compliance, Area, "BoundingBox.Contains and Intersects", () =>
        {
            var a = new BoundingBox(Vector3.Zero, Vector3.One);
            var b = new BoundingBox(new Vector3(0.5f, 0.5f, 0.5f), new Vector3(2, 2, 2));
            var far = new BoundingBox(new Vector3(5, 5, 5), new Vector3(6, 6, 6));
            Check.That(a.Contains(new Vector3(0.5f, 0.5f, 0.5f)), "interior point");
            Check.That(!a.Contains(new Vector3(1.5f, 0, 0)), "exterior point");
            Check.That(a.Intersects(b), "overlapping boxes intersect");
            Check.That(!a.Intersects(far), "distant boxes do not intersect");
        });

        Catalog.Add(compliance, Area, "BoundingBox.Union covers both inputs", () =>
        {
            var a = new BoundingBox(Vector3.Zero, Vector3.One);
            var b = new BoundingBox(new Vector3(-2, 0, 0), new Vector3(0, 3, 1));
            var u = BoundingBox.Union(a, b);
            Check.Equal(new Vector3(-2, 0, 0), u.Min, "union min");
            Check.Equal(new Vector3(1, 3, 1), u.Max, "union max");
        });

        Catalog.Add(compliance, Area, "BoundingBox.DistanceSquared is zero inside", () =>
        {
            var box = new BoundingBox(Vector3.Zero, Vector3.One);
            Check.Equal(0f, box.DistanceSquared(new Vector3(0.5f, 0.5f, 0.5f)), "inside distance");
            Check.Equal(1f, box.DistanceSquared(new Vector3(2f, 0.5f, 0.5f)), "one unit outside on X");
        });

        Catalog.Add(compliance, Area, "EngineJobSystem.Schedule runs work and completes", () =>
        {
            int value = 0;
            var handle = EngineJobSystem.Schedule(() => Interlocked.Exchange(ref value, 42));
            handle.Complete();
            Check.That(handle.Succeeded, "job should succeed");
            Check.Equal(42, Volatile.Read(ref value), "job result");
        });

        Catalog.Add(compliance, Area, "EngineJobSystem.ParallelFor visits every index once", () =>
        {
            const int count = 5000;
            var hits = new int[count];
            EngineJobSystem.ParallelFor(count, i => Interlocked.Increment(ref hits[i]));
            for (int i = 0; i < count; i++)
                Check.Equal(1, hits[i], $"index {i} visit count");
        });

        Catalog.Add(compliance, Area, "CpuParallel.For matches a sequential loop", () =>
        {
            const int count = 4096;
            var parallel = new long[count];
            var serial = new long[count];
            CpuParallel.For(count, i => parallel[i] = (long)i * i);
            for (int i = 0; i < count; i++)
                serial[i] = (long)i * i;
            Check.SequenceEqual(
                System.Runtime.InteropServices.MemoryMarshal.AsBytes<long>(serial).ToArray(),
                System.Runtime.InteropServices.MemoryMarshal.AsBytes<long>(parallel).ToArray(),
                "parallel vs serial");
        });

        Catalog.Add(integrity, Area, "BoundingBox corners round-trip to the same box", () =>
        {
            var box = new BoundingBox(new Vector3(-3, -1, 2), new Vector3(4, 5, 6));
            var corners = box.GetCorners();
            Check.Equal(8, corners.Length, "corner count");
            var back = BoundingBox.FromPoints(corners);
            Check.Equal(box.Min, back.Min, "min after round trip");
            Check.Equal(box.Max, back.Max, "max after round trip");
        });

        Catalog.Add(integrity, Area, "BoundingBox.Transform by translation moves both corners", () =>
        {
            var box = new BoundingBox(Vector3.Zero, Vector3.One);
            var moved = box.Transform(Matrix4.CreateTranslation(10, -2, 3));
            Check.Equal(new Vector3(10, -2, 3), moved.Min, "moved min");
            Check.Equal(new Vector3(11, -1, 4), moved.Max, "moved max");
        });

        Catalog.Add(integrity, Area, "ParallelFor sums to the closed-form total", () =>
        {
            const int count = 100_000;
            long sum = 0;
            object gate = new();
            EngineJobSystem.ParallelFor(count, i =>
            {
                lock (gate) sum += i;
            });
            long expected = (long)count * (count - 1) / 2;
            Check.Equal(expected, sum, "sum of indices");
        });

        Catalog.Add(benchmarks, Area, "BoundingBox.Intersects", () =>
        {
            var a = new BoundingBox(Vector3.Zero, Vector3.One);
            var b = new BoundingBox(new Vector3(0.5f), new Vector3(2));
            bool sink = false;
            Bench.Measure("Core.BoundingBox.Intersects", 1_000_000, () => sink ^= a.Intersects(b));
            GC.KeepAlive(sink);
        });

        Catalog.Add(benchmarks, Area, "EngineJobSystem.ParallelFor over 100k items", () =>
        {
            var data = new float[100_000];
            Bench.Measure("Core.ParallelFor.100k", 20, () => EngineJobSystem.ParallelFor(data.Length, i => data[i] = i * 0.5f), batches: 7);
        });
    }
}
