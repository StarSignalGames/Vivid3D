using System;
using System.Threading.Tasks;
using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Shared VSM dirty-tile caster culling (replaces VirtualRust vr_vsm_cull_casters).
    /// Used by Vulkan VSM raster; DX12 can call the same entry when it grows a real VSM path.
    /// </summary>
    public static class VsmCasterCulling
    {
        /// <summary>
        /// For each dirty tile, collect caster indices whose world AABB intersects the tile frustum
        /// (and light range for non-directional lights). Writes packed indices + per-tile counts/offsets.
        /// Returns total number of visible caster indices written (or that would be written).
        /// </summary>
        public static int CullCasters(
            Vector3[] castersMin,
            Vector3[] castersMax,
            int casterCount,
            VsmDirtyTile[] dirtyTiles,
            int dirtyTileCount,
            int[] outIndices,
            int[] outCounts,
            int[] outOffsets,
            int maxOutputSize)
        {
            if (casterCount <= 0 || dirtyTileCount <= 0)
                return 0;

            var perTile = new int[dirtyTileCount][];

            Parallel.For(0, dirtyTileCount, tileIdx =>
            {
                ref readonly var tile = ref dirtyTiles[tileIdx];
                // Match Rust: shadow_view.multiply(tile_proj) with row-major layout.
                Matrix4 vp = tile.ShadowView * tile.TileProj;
                var planes = new Vector4[6];
                ExtractFrustumPlanesRust(in vp, planes);

                var visible = new System.Collections.Generic.List<int>(Math.Min(casterCount, 64));
                for (int c = 0; c < casterCount; c++)
                {
                    Vector3 min = castersMin[c];
                    Vector3 max = castersMax[c];

                    // Range check for point/spot (light_type != 1 == directional)
                    if (tile.LightType != 1)
                    {
                        float cullRange = tile.FarPlane * 1.5f;
                        float distSq = AabbDistanceSquared(min, max, tile.LightPos);
                        if (distSq > cullRange * cullRange)
                            continue;
                    }

                    if (IntersectsAabb(planes, min, max))
                        visible.Add(c);
                }

                perTile[tileIdx] = visible.ToArray();
            });

            int currentOffset = 0;
            for (int tileIdx = 0; tileIdx < dirtyTileCount; tileIdx++)
            {
                int[] visibleList = perTile[tileIdx] ?? Array.Empty<int>();
                int count = visibleList.Length;
                outCounts[tileIdx] = count;
                outOffsets[tileIdx] = currentOffset;

                if (currentOffset + count <= maxOutputSize)
                {
                    Array.Copy(visibleList, 0, outIndices, currentOffset, count);
                }

                currentOffset += count;
            }

            return currentOffset;
        }

        /// <summary>
        /// Frustum plane extraction matching rust/VirtualRust/src/vsm.rs Frustum::from_matrix
        /// (near plane is the Z column only — differs from Draw.Frustum.Extract).
        /// </summary>
        private static void ExtractFrustumPlanesRust(in Matrix4 vp, Vector4[] planes)
        {
            planes[0] = new Vector4(vp.M14 + vp.M11, vp.M24 + vp.M21, vp.M34 + vp.M31, vp.M44 + vp.M41);
            planes[1] = new Vector4(vp.M14 - vp.M11, vp.M24 - vp.M21, vp.M34 - vp.M31, vp.M44 - vp.M41);
            planes[2] = new Vector4(vp.M14 + vp.M12, vp.M24 + vp.M22, vp.M34 + vp.M32, vp.M44 + vp.M42);
            planes[3] = new Vector4(vp.M14 - vp.M12, vp.M24 - vp.M22, vp.M34 - vp.M32, vp.M44 - vp.M42);
            planes[4] = new Vector4(vp.M13, vp.M23, vp.M33, vp.M43);
            planes[5] = new Vector4(vp.M14 - vp.M13, vp.M24 - vp.M23, vp.M34 - vp.M33, vp.M44 - vp.M43);

            for (int i = 0; i < 6; i++)
            {
                float len = planes[i].Xyz.Length;
                if (len > 0f)
                    planes[i] /= len;
            }
        }

        private static bool IntersectsAabb(Vector4[] planes, Vector3 min, Vector3 max)
        {
            for (int i = 0; i < 6; i++)
            {
                Vector4 p = planes[i];
                float vx = p.X > 0f ? max.X : min.X;
                float vy = p.Y > 0f ? max.Y : min.Y;
                float vz = p.Z > 0f ? max.Z : min.Z;
                if (p.X * vx + p.Y * vy + p.Z * vz + p.W < 0f)
                    return false;
            }
            return true;
        }

        private static float AabbDistanceSquared(Vector3 min, Vector3 max, Vector3 point)
        {
            float dx = Math.Max(min.X - point.X, Math.Max(0f, point.X - max.X));
            float dy = Math.Max(min.Y - point.Y, Math.Max(0f, point.Y - max.Y));
            float dz = Math.Max(min.Z - point.Z, Math.Max(0f, point.Z - max.Z));
            return dx * dx + dy * dy + dz * dz;
        }
    }
}
