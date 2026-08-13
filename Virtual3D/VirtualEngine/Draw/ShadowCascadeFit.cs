using System;
using OpenTK.Mathematics;
using Virtual3D.Core;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Fits directional CSM ortho frustums without letting a single huge AABB
    /// (terrain / ground plane) inflate every cascade to map scale.
    /// </summary>
    internal static class ShadowCascadeFit
    {
        /// <summary>
        /// Clip a caster AABB to the cascade camera frustum (padded). Huge meshes
        /// contribute only the overlapping patch, so texel density stays tied to
        /// the cascade — not the whole terrain.
        /// </summary>
        public static bool TryGetCascadeCasterCorners(
            in BoundingBox worldAabb,
            ReadOnlySpan<Vector3> frustumCorners,
            Span<Vector3> cornersOut,
            out int cornerCount)
        {
            cornerCount = 0;
            if (frustumCorners.Length < 8 || cornersOut.Length < 8)
                return false;

            Vector3 fMin = frustumCorners[0];
            Vector3 fMax = frustumCorners[0];
            for (int i = 1; i < frustumCorners.Length; i++)
            {
                fMin = Vector3.ComponentMin(fMin, frustumCorners[i]);
                fMax = Vector3.ComponentMax(fMax, frustumCorners[i]);
            }

            Vector3 fSize = fMax - fMin;
            float frustumExtent = Math.Max(fSize.X, Math.Max(fSize.Y, fSize.Z));
            float pad = Math.Max(frustumExtent * 0.35f, 8f);
            fMin -= new Vector3(pad);
            fMax += new Vector3(pad);

            Vector3 aMin = worldAabb.Min;
            Vector3 aMax = worldAabb.Max;
            Vector3 aSize = aMax - aMin;
            float aabbExtent = Math.Max(aSize.X, Math.Max(aSize.Y, aSize.Z));

            // Only clip truly map-scale AABBs (terrain). Large props must keep full corners
            // so directional cascades expand to cover their shadows.
            if (aabbExtent > frustumExtent * 4f)
            {
                aMin = Vector3.ComponentMax(aMin, fMin);
                aMax = Vector3.ComponentMin(aMax, fMax);
                if (aMin.X >= aMax.X || aMin.Y >= aMax.Y || aMin.Z >= aMax.Z)
                    return false;
            }

            int iCorner = 0;
            for (int z = 0; z < 2; z++)
            {
                float pz = z == 0 ? aMin.Z : aMax.Z;
                for (int y = 0; y < 2; y++)
                {
                    float py = y == 0 ? aMin.Y : aMax.Y;
                    for (int x = 0; x < 2; x++)
                    {
                        float px = x == 0 ? aMin.X : aMax.X;
                        cornersOut[iCorner++] = new Vector3(px, py, pz);
                    }
                }
            }

            cornerCount = 8;
            return true;
        }

        /// <summary>
        /// Soft-cap light-space ortho half-extent so a leftover terrain-sized point
        /// cannot flatten cascade 0. Uses the camera frustum (first 8 bound points)
        /// as a baseline, but allows generous expansion for out-of-view blockers.
        /// </summary>
        public static float ClampOrthoHalfExtent(float half, ReadOnlySpan<Vector3> boundPoints, Vector3 lightRight, Vector3 lightUp)
        {
            if (boundPoints.Length < 8)
                return half;

            float minR = float.MaxValue, maxR = float.MinValue;
            float minU = float.MaxValue, maxU = float.MinValue;
            // First 8 points are always the cascade camera frustum corners.
            int n = Math.Min(8, boundPoints.Length);
            for (int i = 0; i < n; i++)
            {
                float r = Vector3.Dot(boundPoints[i], lightRight);
                float u = Vector3.Dot(boundPoints[i], lightUp);
                minR = Math.Min(minR, r); maxR = Math.Max(maxR, r);
                minU = Math.Min(minU, u); maxU = Math.Max(maxU, u);
            }

            float frustumHalf = Math.Max((maxR - minR) * 0.5f, (maxU - minU) * 0.5f);
            if (frustumHalf < 1f)
                return half;

            // Allow casters well outside the view frustum (was 2.4 — truncated craft/tower shadows).
            const float maxExpand = 8f;
            float cap = frustumHalf * maxExpand;
            // Absolute floor so tiny near cascades still accept nearby large props.
            cap = Math.Max(cap, frustumHalf + 40f);
            return Math.Min(half, cap);
        }

        public static float ViewDepth(Matrix4 view, Vector3 worldPos)
        {
            var v = view * new Vector4(worldPos, 1f);
            return -v.Z / Math.Max(v.W, 1e-6f);
        }
    }
}
