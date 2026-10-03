using OpenTK.Mathematics;
using System;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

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
            // Transform the 8 corners without allocating GetCorners().
            // Same result as the prior Vector3.TransformPosition path.
            float m11 = matrix.M11, m12 = matrix.M12, m13 = matrix.M13;
            float m21 = matrix.M21, m22 = matrix.M22, m23 = matrix.M23;
            float m31 = matrix.M31, m32 = matrix.M32, m33 = matrix.M33;
            float m41 = matrix.M41, m42 = matrix.M42, m43 = matrix.M43;

            if (Sse.IsSupported)
                return TransformSimd(m11, m12, m13, m21, m22, m23, m31, m32, m33, m41, m42, m43);

            float minX = float.PositiveInfinity, minY = float.PositiveInfinity, minZ = float.PositiveInfinity;
            float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity, maxZ = float.NegativeInfinity;

            for (int i = 0; i < 8; i++)
            {
                float x = (i & 1) == 0 ? Min.X : Max.X;
                float y = (i & 2) == 0 ? Min.Y : Max.Y;
                float z = (i & 4) == 0 ? Min.Z : Max.Z;

                float px = x * m11 + y * m21 + z * m31 + m41;
                float py = x * m12 + y * m22 + z * m32 + m42;
                float pz = x * m13 + y * m23 + z * m33 + m43;

                if (px < minX) minX = px; if (px > maxX) maxX = px;
                if (py < minY) minY = py; if (py > maxY) maxY = py;
                if (pz < minZ) minZ = pz; if (pz > maxZ) maxZ = pz;
            }

            return new BoundingBox(new Vector3(minX, minY, minZ), new Vector3(maxX, maxY, maxZ));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private BoundingBox TransformSimd(
            float m11, float m12, float m13,
            float m21, float m22, float m23,
            float m31, float m32, float m33,
            float m41, float m42, float m43)
        {
            Vector128<float> col0 = Vector128.Create(m11, m12, m13, 0f);
            Vector128<float> col1 = Vector128.Create(m21, m22, m23, 0f);
            Vector128<float> col2 = Vector128.Create(m31, m32, m33, 0f);
            Vector128<float> col3 = Vector128.Create(m41, m42, m43, 0f);

            Vector128<float> minV = Vector128.Create(float.PositiveInfinity);
            Vector128<float> maxV = Vector128.Create(float.NegativeInfinity);

            for (int i = 0; i < 8; i++)
            {
                float x = (i & 1) == 0 ? Min.X : Max.X;
                float y = (i & 2) == 0 ? Min.Y : Max.Y;
                float z = (i & 4) == 0 ? Min.Z : Max.Z;

                Vector128<float> p = col3;
                p = Sse.Add(p, Sse.Multiply(col0, Vector128.Create(x)));
                p = Sse.Add(p, Sse.Multiply(col1, Vector128.Create(y)));
                p = Sse.Add(p, Sse.Multiply(col2, Vector128.Create(z)));

                minV = Sse.Min(minV, p);
                maxV = Sse.Max(maxV, p);
            }

            return new BoundingBox(
                new Vector3(minV.GetElement(0), minV.GetElement(1), minV.GetElement(2)),
                new Vector3(maxV.GetElement(0), maxV.GetElement(1), maxV.GetElement(2)));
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
