using System;
using OpenTK.Mathematics;
using Virtual3D.Core;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Modern stable CSM fit (rotation-invariant bounding sphere + texel snapping).
    ///
    /// Research basis (2024-2026 practice: bgfx stabilize, awsm/gizmo stable-fit, openQ4
    /// ladder quantization, MS CSM blend bands):
    /// - XY extent comes ONLY from a bounding sphere of the cascade slice frustum corners.
    ///   A sphere radius is rotation-invariant, so camera rotation cannot resize the ortho
    ///   ("swimming"). Casters must never expand XY — that was blowing tiles up to map
    ///   scale and erasing thin shadows.
    /// - Radius is quantized to a 1.25x geometric ladder so the texel grid changes only
    ///   across ladder steps instead of breathing every frame.
    /// - The XY center is snapped to the cascade's own texel grid so translation moves
    ///   the crop by whole texels.
    /// - Radius is extended ~8% + 2 texels so the shader blend band / PCF kernel never
    ///   samples outside the tile.
    /// - Depth (Z) range still extends to scene casters so tall occluders stay in range.
    /// </summary>
    internal static class ShadowCascadeFit
    {
        /// <summary>
        /// Clip a caster AABB to the cascade camera frustum (padded). Huge meshes
        /// contribute only the overlapping patch, so depth bounds stay sane.
        /// (XY is ignored by the stable fit — this only feeds the depth range.)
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
        /// Fit cascade ortho: XY from the texel-snapped, ladder-quantized bounding sphere
        /// of the slice frustum (first 8 bound points); Z from frustum + casters.
        /// </summary>
        /// <param name="radiusPadFraction">Extra radius as a fraction of the sphere (PCF / blend margin).</param>
        /// <param name="radiusPadTexels">Extra radius in cascade texels (PCF / blend margin).</param>
        public static void FitCascadeOrtho(
            ReadOnlySpan<Vector3> boundPoints,
            Vector3 lightDir,
            Vector3 lightRight,
            Vector3 lightUp,
            uint cascadeTexelRes,
            out float centerR,
            out float centerU,
            out float half,
            out float minD,
            out float maxD,
            float radiusPadFraction = 0.08f,
            float radiusPadTexels = 2f)
        {
            centerR = 0f;
            centerU = 0f;
            half = 1f;
            minD = 0f;
            maxD = 1f;

            if (boundPoints.Length == 0)
                return;

            int frustumCount = Math.Min(8, boundPoints.Length);
            uint res = Math.Max(cascadeTexelRes, 64u);

            // Bounding sphere of the slice frustum — rotation invariant.
            Vector3 centroid = Vector3.Zero;
            for (int i = 0; i < frustumCount; i++)
                centroid += boundPoints[i];
            centroid /= Math.Max(frustumCount, 1);

            float radius = 0f;
            for (int i = 0; i < frustumCount; i++)
                radius = Math.Max(radius, (boundPoints[i] - centroid).Length);
            radius = Math.Max(radius, 4f);

            // Quantize to a 1.25x geometric ladder so the texel grid only changes
            // across ladder steps (no per-frame breathing / shimmer).
            const float ladderBase = 4f;
            const float ladderStep = 1.25f;
            double steps = Math.Ceiling(Math.Log(radius / ladderBase) / Math.Log(ladderStep));
            steps = Math.Max(steps, 0.0);
            radius = (float)(ladderBase * Math.Pow(ladderStep, steps));

            // Extend across the shader blend band + PCF kernel so sampling never
            // falls outside the tile. Ultra uses a tighter pad for denser texels/meter.
            float padFrac = Math.Clamp(radiusPadFraction, 0.02f, 0.20f);
            float padTexels = Math.Clamp(radiusPadTexels, 0.5f, 6f);
            float texel = 2f * radius / res;
            radius += radius * padFrac + texel * padTexels;
            texel = 2f * radius / res;
            if (texel < 1e-6f)
                texel = 1e-6f;

            // Snap the sphere center to this cascade's own texel grid — camera
            // translation then moves the crop by whole texels (no crawling).
            float cR = Vector3.Dot(centroid, lightRight);
            float cU = Vector3.Dot(centroid, lightUp);
            centerR = MathF.Round(cR / texel) * texel;
            centerU = MathF.Round(cU / texel) * texel;
            half = Math.Max(radius, 1f);

            // Depth range: frustum slice + any caster points (tall occluders).
            minD = float.MaxValue;
            maxD = float.MinValue;
            for (int i = 0; i < boundPoints.Length; i++)
            {
                float d = Vector3.Dot(boundPoints[i], lightDir);
                minD = Math.Min(minD, d);
                maxD = Math.Max(maxD, d);
            }
            if (minD > maxD)
            {
                float cD = Vector3.Dot(centroid, lightDir);
                minD = cD - half;
                maxD = cD + half;
            }

            // Small margin so boundary casters are not clipped.
            float depthMargin = Math.Max((maxD - minD) * 0.02f, 2f);
            minD -= depthMargin;
            maxD += depthMargin;
        }

        public static float ViewDepth(Matrix4 view, Vector3 worldPos)
        {
            var v = view * new Vector4(worldPos, 1f);
            return -v.Z / Math.Max(v.W, 1e-6f);
        }
    }
}
