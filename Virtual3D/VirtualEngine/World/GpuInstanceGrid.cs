using System;
using OpenTK.Mathematics;
using Virtual3D.Core;

namespace Virtual3D.World
{
    /// <summary>
    /// Expands one ECS renderable into a square XZ grid of GPU instances
    /// (Benchmark Bench6 — avoids MaxEntities blow-up).
    /// </summary>
    public static class GpuInstanceGrid
    {
        public static int Cols(int count) => Math.Max(1, (int)MathF.Ceiling(MathF.Sqrt(Math.Max(1, count))));

        public static int Rows(int count)
        {
            int cols = Cols(count);
            return (int)Math.Ceiling(count / (double)cols);
        }

        /// <summary>World matrix for grid slot <paramref name="index"/> (row-major XZ).</summary>
        public static Matrix4 WorldMatrix(in Matrix4 baseWorld, int index, int count, float spacing)
        {
            if (count <= 1)
                return baseWorld;

            int cols = Cols(count);
            int rows = Rows(count);
            int col = index % cols;
            int row = index / cols;
            float ox = -0.5f * (cols - 1) * spacing;
            float oz = -0.5f * (rows - 1) * spacing;
            var offset = new Vector3(ox + col * spacing, 0f, oz + row * spacing);
            return Matrix4.CreateTranslation(offset) * baseWorld;
        }

        /// <summary>World AABB covering every instance of a local mesh AABB.</summary>
        public static BoundingBox ExpandWorldAabb(in BoundingBox localMeshAabb, in Matrix4 baseWorld, int count, float spacing)
        {
            if (count <= 1)
                return localMeshAabb.Transform(baseWorld);

            var first = localMeshAabb.Transform(WorldMatrix(baseWorld, 0, count, spacing));
            Vector3 min = first.Min;
            Vector3 max = first.Max;
            int last = count - 1;
            // Corners of the grid are enough (axis-aligned XZ placement).
            int cols = Cols(count);
            int rows = Rows(count);
            Span<int> corners = stackalloc int[]
            {
                0,
                cols - 1,
                (rows - 1) * cols,
                Math.Min(last, (rows - 1) * cols + (cols - 1))
            };
            for (int i = 0; i < corners.Length; i++)
            {
                int idx = corners[i];
                if (idx < 0 || idx >= count)
                    continue;
                var box = localMeshAabb.Transform(WorldMatrix(baseWorld, idx, count, spacing));
                min = Vector3.ComponentMin(min, box.Min);
                max = Vector3.ComponentMax(max, box.Max);
            }
            return new BoundingBox(min, max);
        }
    }
}
