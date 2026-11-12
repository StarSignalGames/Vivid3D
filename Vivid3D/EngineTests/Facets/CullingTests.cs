using Virtual3D.Core;
using Virtual3D.Draw;

namespace EngineTests.Facets;

/// <summary>Rendering: frustum extraction, shadow-caster BVH queries and cascade depth.</summary>
public static class CullingTests
{
    private const string Area = "Rendering.Culling";

    /// <summary>Camera at the origin looking down -Z, 90° vertical field of view.</summary>
    private static Matrix4 CameraViewProj()
    {
        var view = Matrix4.LookAt(Vector3.Zero, -Vector3.UnitZ, Vector3.UnitY);
        var proj = Matrix4.CreatePerspectiveFieldOfView(MathHelper.PiOver2, 1f, 0.1f, 100f);
        return view * proj;
    }

    private static (List<int> ids, List<BoundingBox> boxes) RandomBoxes(int count, int seed)
    {
        var rng = new Random(seed);
        var ids = new List<int>(count);
        var boxes = new List<BoundingBox>(count);
        for (int i = 0; i < count; i++)
        {
            var c = new Vector3((float)(rng.NextDouble() * 200 - 100), (float)(rng.NextDouble() * 200 - 100), (float)(rng.NextDouble() * 200 - 100));
            var h = new Vector3((float)(rng.NextDouble() * 3 + 0.2), (float)(rng.NextDouble() * 3 + 0.2), (float)(rng.NextDouble() * 3 + 0.2));
            ids.Add(i);
            boxes.Add(new BoundingBox(c - h, c + h));
        }
        return (ids, boxes);
    }

    public static void Register(List<TestCase> compliance, List<TestCase> integrity, List<TestCase> benchmarks)
    {
        Catalog.Add(compliance, Area, "Frustum keeps a point in front of the camera", () =>
        {
            var f = new Frustum();
            f.Extract(CameraViewProj());
            Check.That(f.ContainsSphere(new Vector3(0, 0, -10), 0.1f), "point 10 units ahead is inside");
        });

        Catalog.Add(compliance, Area, "Frustum rejects points behind and beside the camera", () =>
        {
            var f = new Frustum();
            f.Extract(CameraViewProj());
            Check.That(!f.ContainsSphere(new Vector3(0, 0, 10), 0.1f), "point behind is outside");
            Check.That(!f.ContainsSphere(new Vector3(500, 0, -10), 0.1f), "point far to the side is outside");
            Check.That(!f.ContainsSphere(new Vector3(0, 0, -500), 0.1f), "point beyond the far plane is outside");
        });

        Catalog.Add(compliance, Area, "Frustum exposes six planes", () =>
        {
            var f = new Frustum();
            f.Extract(CameraViewProj());
            Check.Equal(6, f.Planes.Length, "plane count");
        });

        Catalog.Add(integrity, Area, "A box centred inside the frustum intersects it", () =>
        {
            var f = new Frustum();
            f.Extract(CameraViewProj());
            var (_, boxes) = RandomBoxes(300, 11);
            int inside = 0;
            foreach (var b in boxes)
            {
                Vector3 c = (b.Min + b.Max) * 0.5f;
                if (f.ContainsSphere(c, 0f))
                {
                    inside++;
                    Check.That(f.Intersects(b), $"box centred at {c} is inside but reported outside");
                }
            }
            Check.That(inside > 0, "the sample has boxes inside the frustum to test");
        });

        Catalog.Add(integrity, Area, "Shadow BVH sphere query never misses an overlapping caster", () =>
        {
            var (ids, boxes) = RandomBoxes(800, 21);
            var bvh = new ShadowCasterBVH();
            bvh.Build(ids, boxes);
            var rng = new Random(5);
            for (int q = 0; q < 40; q++)
            {
                var center = new Vector3((float)(rng.NextDouble() * 200 - 100), (float)(rng.NextDouble() * 200 - 100), (float)(rng.NextDouble() * 200 - 100));
                float radius = (float)(rng.NextDouble() * 30 + 1);
                var found = new List<int>();
                bvh.GatherInSphere(center, radius, found);
                var set = new HashSet<int>(found);
                for (int i = 0; i < boxes.Count; i++)
                {
                    var b = boxes[i];
                    Vector3 closest = Vector3.Clamp(center, b.Min, b.Max);
                    if ((closest - center).LengthSquared <= radius * radius)
                        Check.That(set.Contains(i), $"query {q}: caster {i} overlaps the sphere but was not returned");
                }
            }
        });

        Catalog.Add(integrity, Area, "Shadow BVH frustum query never misses a visible caster", () =>
        {
            var (ids, boxes) = RandomBoxes(800, 31);
            var bvh = new ShadowCasterBVH();
            bvh.Build(ids, boxes);
            var f = new Frustum();
            f.Extract(CameraViewProj());
            var found = new List<int>();
            bvh.GatherInFrustum(f, found);
            var set = new HashSet<int>(found);
            for (int i = 0; i < boxes.Count; i++)
                if (f.Intersects(boxes[i]))
                    Check.That(set.Contains(i), $"caster {i} is inside the frustum but was not returned");
        });

        Catalog.Add(integrity, Area, "Empty and cleared shadow BVH return nothing", () =>
        {
            var bvh = new ShadowCasterBVH();
            Check.That(bvh.IsEmpty, "new BVH is empty");
            var found = new List<int>();
            bvh.GatherInSphere(Vector3.Zero, 1000f, found);
            Check.That(found.Count == 0, "empty BVH returns nothing");
            var (ids, boxes) = RandomBoxes(10, 2);
            bvh.Build(ids, boxes);
            bvh.Clear();
            Check.That(bvh.IsEmpty, "cleared BVH is empty");
        });

        Catalog.Add(benchmarks, Area, "Shadow BVH sphere query, 10k casters", () =>
        {
            var (ids, boxes) = RandomBoxes(10_000, 41);
            var bvh = new ShadowCasterBVH();
            bvh.Build(ids, boxes);
            var found = new List<int>(256);
            Bench.Measure("Rendering.ShadowCasterBVH.SphereQuery.10k", 2000, () =>
            {
                found.Clear();
                bvh.GatherInSphere(Vector3.Zero, 25f, found);
            });
            GC.KeepAlive(found.Count);
        });

        Catalog.Add(benchmarks, Area, "Frustum box test", () =>
        {
            var f = new Frustum();
            f.Extract(CameraViewProj());
            var b = new BoundingBox(new Vector3(-1, -1, -20), new Vector3(1, 1, -18));
            bool sink = false;
            Bench.Measure("Rendering.Frustum.Intersects", 1_000_000, () => sink ^= f.Intersects(b));
            GC.KeepAlive(sink);
        });
    }
}
