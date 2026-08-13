using OpenTK.Mathematics;
using System;

namespace Virtual3D.Core
{
    public struct BoundingBox
    {
        public Vector3 Min;
        public Vector3 Max;

        public BoundingBox(Vector3 min, Vector3 max)
        {
            Min = min;
            Max = max;
        }

        public static BoundingBox FromPoints(Vector3[] points)
        {
            if (points == null || points.Length == 0) return new BoundingBox(Vector3.Zero, Vector3.Zero);
            Vector3 min = points[0];
            Vector3 max = points[0];
            for (int i = 1; i < points.Length; i++)
            {
                min = Vector3.ComponentMin(min, points[i]);
                max = Vector3.ComponentMax(max, points[i]);
            }
            return new BoundingBox(min, max);
        }

        public BoundingBox Transform(Matrix4 matrix)
        {
            Vector3[] corners = GetCorners();
            Vector3 min = Vector3.TransformPosition(corners[0], matrix);
            Vector3 max = min;
            for (int i = 1; i < 8; i++)
            {
                Vector3 p = Vector3.TransformPosition(corners[i], matrix);
                min = Vector3.ComponentMin(min, p);
                max = Vector3.ComponentMax(max, p);
            }
            return new BoundingBox(min, max);
        }

        public void Merge(BoundingBox other)
        {
            Min = Vector3.ComponentMin(Min, other.Min);
            Max = Vector3.ComponentMax(Max, other.Max);
        }

        public static BoundingBox Union(BoundingBox a, BoundingBox b)
        {
            a.Merge(b);
            return a;
        }

        public bool Intersects(BoundingBox other) =>
            Min.X <= other.Max.X && Max.X >= other.Min.X &&
            Min.Y <= other.Max.Y && Max.Y >= other.Min.Y &&
            Min.Z <= other.Max.Z && Max.Z >= other.Min.Z;

        public bool Contains(Vector3 point) =>
            point.X >= Min.X && point.X <= Max.X &&
            point.Y >= Min.Y && point.Y <= Max.Y &&
            point.Z >= Min.Z && point.Z <= Max.Z;

        public float SurfaceArea
        {
            get
            {
                Vector3 d = Max - Min;
                return 2.0f * (d.X * d.Y + d.Y * d.Z + d.Z * d.X);
            }
        }

        public Vector3[] GetCorners()
        {
            return new Vector3[] {
                new Vector3(Min.X, Min.Y, Min.Z), new Vector3(Max.X, Min.Y, Min.Z),
                new Vector3(Min.X, Max.Y, Min.Z), new Vector3(Max.X, Max.Y, Min.Z),
                new Vector3(Min.X, Min.Y, Max.Z), new Vector3(Max.X, Min.Y, Max.Z),
                new Vector3(Min.X, Max.Y, Max.Z), new Vector3(Max.X, Max.Y, Max.Z)
            };
        }

        public float DistanceSquared(Vector3 point)
        {
            float dx = Math.Max(Min.X - point.X, Math.Max(0, point.X - Max.X));
            float dy = Math.Max(Min.Y - point.Y, Math.Max(0, point.Y - Max.Y));
            float dz = Math.Max(Min.Z - point.Z, Math.Max(0, point.Z - Max.Z));
            return dx * dx + dy * dy + dz * dz;
        }
    }
}
