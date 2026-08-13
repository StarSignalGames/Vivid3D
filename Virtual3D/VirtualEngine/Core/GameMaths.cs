using OpenTK.Mathematics;
using System;

namespace Virtual3D.Core
{
    public static class GameMaths
    {
        public static float DistanceToLineSegment(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            Vector2 ap = p - a;
            float l2 = ab.LengthSquared;
            if (l2 == 0) return Vector2.Distance(p, a);
            float t = Math.Clamp(Vector2.Dot(ap, ab) / l2, 0, 1);
            Vector2 projection = a + t * ab;
            return Vector2.Distance(p, projection);
        }

        public static bool PointInRotatedRect(Vector2 p, Vector2 rectCenter, Vector2 rectSize, float rectRotation)
        {
            // Transform point into local space of the rectangle
            Vector2 relP = p - rectCenter;
            Vector2 localP = RotateVec2(relP, -rectRotation);
            
            float halfX = rectSize.X * 0.5f;
            float halfY = rectSize.Y * 0.5f;
            
            return localP.X >= -halfX && localP.X <= halfX && localP.Y >= -halfY && localP.Y <= halfY;
        }

        public static Vector2 RotateVec2(Vector2 vec, float rotation)
        {
            float cos = (float)Math.Cos(rotation);
            float sin = (float)Math.Sin(rotation);

            return new Vector2(
                vec.X * cos - vec.Y * sin,
                vec.X * sin + vec.Y * cos
            );
        }

        public static bool RayTriangleIntersect(Vector3 orig, Vector3 dir, Vector3 v0, Vector3 v1, Vector3 v2, out float t)
        {
            t = 0;
            const float epsilon = 0.0000001f;
            Vector3 edge1 = v1 - v0;
            Vector3 edge2 = v2 - v0;
            Vector3 h = Vector3.Cross(dir, edge2);
            float a = Vector3.Dot(edge1, h);

            if (a > -epsilon && a < epsilon) return false;

            float f = 1.0f / a;
            Vector3 s = orig - v0;
            float u = f * Vector3.Dot(s, h);

            if (u < 0.0f || u > 1.0f) return false;

            Vector3 q = Vector3.Cross(s, edge1);
            float v = f * Vector3.Dot(dir, q);

            if (v < 0.0f || u + v > 1.0f) return false;

            t = f * Vector3.Dot(edge2, q);
            return t > epsilon;
        }

        /// <summary>Hits both triangle faces — matches CullMode.None rendering used by skeletal meshes.</summary>
        public static bool RayTriangleIntersectDoubleSided(Vector3 orig, Vector3 dir, Vector3 v0, Vector3 v1, Vector3 v2, out float t)
        {
            t = 0;
            const float epsilon = 0.0000001f;
            Vector3 edge1 = v1 - v0;
            Vector3 edge2 = v2 - v0;
            Vector3 h = Vector3.Cross(dir, edge2);
            float a = Vector3.Dot(edge1, h);

            if (Math.Abs(a) < epsilon)
                return false;

            float f = 1.0f / a;
            Vector3 s = orig - v0;
            float u = f * Vector3.Dot(s, h);

            if (u < 0.0f || u > 1.0f)
                return false;

            Vector3 q = Vector3.Cross(s, edge1);
            float v = f * Vector3.Dot(dir, q);

            if (v < 0.0f || u + v > 1.0f)
                return false;

            t = f * Vector3.Dot(edge2, q);
            return t > epsilon;
        }

        public static bool RayAABBIntersect(Vector3 orig, Vector3 dir, BoundingBox aabb, out float tMin)
        {
            tMin = 0.0f;
            float tMax = float.MaxValue;

            // X-axis
            if (Math.Abs(dir.X) < 1e-9f)
            {
                if (orig.X < aabb.Min.X || orig.X > aabb.Max.X) return false;
            }
            else
            {
                float invDir = 1.0f / dir.X;
                float t1 = (aabb.Min.X - orig.X) * invDir;
                float t2 = (aabb.Max.X - orig.X) * invDir;
                if (t1 > t2) { float tmp = t1; t1 = t2; t2 = tmp; }
                tMin = Math.Max(tMin, t1);
                tMax = Math.Min(tMax, t2);
                if (tMin > tMax) return false;
            }

            // Y-axis
            if (Math.Abs(dir.Y) < 1e-9f)
            {
                if (orig.Y < aabb.Min.Y || orig.Y > aabb.Max.Y) return false;
            }
            else
            {
                float invDir = 1.0f / dir.Y;
                float t1 = (aabb.Min.Y - orig.Y) * invDir;
                float t2 = (aabb.Max.Y - orig.Y) * invDir;
                if (t1 > t2) { float tmp = t1; t1 = t2; t2 = tmp; }
                tMin = Math.Max(tMin, t1);
                tMax = Math.Min(tMax, t2);
                if (tMin > tMax) return false;
            }

            // Z-axis
            if (Math.Abs(dir.Z) < 1e-9f)
            {
                if (orig.Z < aabb.Min.Z || orig.Z > aabb.Max.Z) return false;
            }
            else
            {
                float invDir = 1.0f / dir.Z;
                float t1 = (aabb.Min.Z - orig.Z) * invDir;
                float t2 = (aabb.Max.Z - orig.Z) * invDir;
                if (t1 > t2) { float tmp = t1; t1 = t2; t2 = tmp; }
                tMin = Math.Max(tMin, t1);
                tMax = Math.Min(tMax, t2);
                if (tMin > tMax) return false;
            }

            return tMax >= 0;
        }

        // --- Gameplay math ----------------------------------------------------

        public static float Remap(float value, float inMin, float inMax, float outMin, float outMax)
        {
            float t = inMax - inMin;
            if (MathF.Abs(t) < 1e-8f) return outMin;
            return outMin + (value - inMin) / t * (outMax - outMin);
        }

        public static float RemapClamped(float value, float inMin, float inMax, float outMin, float outMax) =>
            Remap(Math.Clamp(value, Math.Min(inMin, inMax), Math.Max(inMin, inMax)), inMin, inMax, outMin, outMax);

        public static float SmoothStep(float edge0, float edge1, float x)
        {
            float t = Math.Clamp((x - edge0) / Math.Max(1e-8f, edge1 - edge0), 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        public static float Damp(float current, float target, float smoothing, float dt) =>
            target + (current - target) * MathF.Exp(-MathF.Max(0f, smoothing) * MathF.Max(0f, dt));

        public static Vector3 Damp(Vector3 current, Vector3 target, float smoothing, float dt) =>
            new(
                Damp(current.X, target.X, smoothing, dt),
                Damp(current.Y, target.Y, smoothing, dt),
                Damp(current.Z, target.Z, smoothing, dt));

        public static float LerpAngle(float fromRadians, float toRadians, float t)
        {
            float delta = DeltaAngle(fromRadians, toRadians);
            return fromRadians + delta * Math.Clamp(t, 0f, 1f);
        }

        /// <summary>Shortest signed delta from → to in radians, in (−π, π].</summary>
        public static float DeltaAngle(float fromRadians, float toRadians)
        {
            float d = (toRadians - fromRadians) % MathF.Tau;
            if (d > MathF.PI) d -= MathF.Tau;
            if (d <= -MathF.PI) d += MathF.Tau;
            return d;
        }

        public static float AngleBetween(Vector3 a, Vector3 b)
        {
            float la = a.LengthSquared;
            float lb = b.LengthSquared;
            if (la < 1e-12f || lb < 1e-12f) return 0f;
            float cos = Math.Clamp(Vector3.Dot(a, b) / MathF.Sqrt(la * lb), -1f, 1f);
            return MathF.Acos(cos);
        }

        public static float SignedAngle(Vector3 from, Vector3 to, Vector3 axis)
        {
            float unsigned = AngleBetween(from, to);
            Vector3 cross = Vector3.Cross(from, to);
            float sign = MathF.Sign(Vector3.Dot(axis, cross));
            return unsigned * (sign >= 0f ? 1f : -1f);
        }

        public static Vector3 ClosestPointOnAABB(Vector3 point, BoundingBox aabb) =>
            new(
                Math.Clamp(point.X, aabb.Min.X, aabb.Max.X),
                Math.Clamp(point.Y, aabb.Min.Y, aabb.Max.Y),
                Math.Clamp(point.Z, aabb.Min.Z, aabb.Max.Z));

        public static float DistanceToAABB(Vector3 point, BoundingBox aabb) =>
            (point - ClosestPointOnAABB(point, aabb)).Length;

        public static bool SphereOverlapsAABB(Vector3 center, float radius, BoundingBox aabb) =>
            DistanceToAABB(center, aabb) <= radius;
    }
}
