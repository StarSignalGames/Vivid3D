using System;
using System.Collections.Generic;
using OpenTK.Mathematics;

namespace Virtual3D.Core
{
    /// <summary>Shared random helpers for gameplay scripts.</summary>
    public static class GameRandom
    {
        private static readonly Random Rng = Random.Shared;

        public static float Value => Rng.NextSingle();

        public static float Range(float minInclusive, float maxInclusive)
        {
            if (maxInclusive < minInclusive)
                (minInclusive, maxInclusive) = (maxInclusive, minInclusive);
            return minInclusive + (maxInclusive - minInclusive) * Rng.NextSingle();
        }

        public static int Range(int minInclusive, int maxExclusive) =>
            Rng.Next(minInclusive, maxExclusive);

        public static bool Chance(float probability01) =>
            Rng.NextSingle() < Math.Clamp(probability01, 0f, 1f);

        public static Vector3 InsideUnitSphere()
        {
            // Marsaglia method
            float u, v, s;
            do
            {
                u = Range(-1f, 1f);
                v = Range(-1f, 1f);
                s = u * u + v * v;
            } while (s is >= 1f or < 1e-8f);

            float scale = 2f * MathF.Sqrt(1f - s);
            return new Vector3(u * scale, v * scale, 1f - 2f * s);
        }

        public static Vector3 OnUnitSphere() => InsideUnitSphere().Normalized();

        public static Vector2 InsideUnitCircle()
        {
            float angle = Range(0f, MathF.Tau);
            float r = MathF.Sqrt(Value);
            return new Vector2(MathF.Cos(angle) * r, MathF.Sin(angle) * r);
        }

        public static Vector3 InsideBox(Vector3 halfExtents) =>
            new(
                Range(-halfExtents.X, halfExtents.X),
                Range(-halfExtents.Y, halfExtents.Y),
                Range(-halfExtents.Z, halfExtents.Z));

        public static Vector3 DirectionInCone(Vector3 axis, float halfAngleRadians)
        {
            Vector3 a = axis.LengthSquared > 1e-8f ? axis.Normalized() : Vector3.UnitY;
            float cosMin = MathF.Cos(Math.Clamp(halfAngleRadians, 0f, MathF.PI));
            float z = Range(cosMin, 1f);
            float phi = Range(0f, MathF.Tau);
            float s = MathF.Sqrt(MathF.Max(0f, 1f - z * z));
            Vector3 local = new(s * MathF.Cos(phi), s * MathF.Sin(phi), z);

            // Rotate +Z onto axis
            Vector3 from = Vector3.UnitZ;
            float dot = Math.Clamp(Vector3.Dot(from, a), -1f, 1f);
            if (dot > 0.9999f) return local;
            if (dot < -0.9999f) return -local;
            Vector3 rotAxis = Vector3.Cross(from, a).Normalized();
            float angle = MathF.Acos(dot);
            return Vector3.Transform(local, Quaternion.FromAxisAngle(rotAxis, angle));
        }

        public static void Shuffle<T>(IList<T> list)
        {
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = Rng.Next(i + 1);
                (list[i], list[j]) = (list[j], list[i]);
            }
        }
    }
}
