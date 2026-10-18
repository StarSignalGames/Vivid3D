using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Core;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Splits a static mesh into spatial BLAS chunks so TLAS distance cull can drop
    /// far blocks of large merges (cities) without discarding the whole mesh.
    /// Dense high-occupancy meshes are split by AABB grid when large enough;
    /// sparse meshes still use the fine occupancy grid.
    /// </summary>
    public static class MeshBlasSplitter
    {
        public const int MinTriangles = 8000;
        /// <summary>Local-space max AABB axis (meters) before a dense mesh is split.</summary>
        public const float MinSplitExtent = 40f;
        public const int MaxChunks = 8;
        const int Fine = 4;
        const int FineCells = Fine * Fine * Fine;
        const float MaxOccupancy = 0.35f;

        /// <summary>Index buffers for each chunk, or null when the mesh should stay one BLAS.</summary>
        public static uint[][]? TrySplit(Mesh mesh)
        {
            uint[] idx = mesh.Indices;
            Vertex[] verts = mesh.Vertices;
            if (idx == null || verts == null || verts.Length == 0)
                return null;
            int triCount = idx.Length / 3;
            if (triCount < MinTriangles)
                return null;

            Vector3 bmin = new Vector3(float.MaxValue);
            Vector3 bmax = new Vector3(float.MinValue);
            for (int i = 0; i < verts.Length; i++)
            {
                Vector3 p = verts[i].Position;
                bmin = Vector3.ComponentMin(bmin, p);
                bmax = Vector3.ComponentMax(bmax, p);
            }
            Vector3 ext = bmax - bmin;
            if (ext.LengthSquared < 1e-8f)
                return null;

            float maxExt = Math.Max(ext.X, Math.Max(ext.Y, ext.Z));
            int[] counts = new int[FineCells];
            int[] cellOf = new int[triCount];
            int occupied = 0;
            for (int t = 0; t < triCount; t++)
            {
                int i0 = (int)idx[t * 3];
                int i1 = (int)idx[t * 3 + 1];
                int i2 = (int)idx[t * 3 + 2];
                if ((uint)i0 >= (uint)verts.Length || (uint)i1 >= (uint)verts.Length || (uint)i2 >= (uint)verts.Length)
                {
                    cellOf[t] = 0;
                    continue;
                }
                Vector3 c = (verts[i0].Position + verts[i1].Position + verts[i2].Position) * (1f / 3f);
                int ix = Bin(c.X, bmin.X, ext.X);
                int iy = Bin(c.Y, bmin.Y, ext.Y);
                int iz = Bin(c.Z, bmin.Z, ext.Z);
                int cell = ix + iy * Fine + iz * Fine * Fine;
                cellOf[t] = cell;
                if (counts[cell]++ == 0)
                    occupied++;
            }

            bool sparse = occupied > 1 && occupied < (int)(FineCells * MaxOccupancy);
            bool largeDense = maxExt >= MinSplitExtent;
            if (!sparse && !largeDense)
                return null;

            int gridX, gridY, gridZ;
            if (sparse)
            {
                int g = occupied > 8 ? Fine : 2;
                gridX = gridY = gridZ = g;
            }
            else
            {
                // Prefer XZ splits for city blocks (Y is height). Cap at MaxChunks.
                ChooseDenseGrid(ext, triCount, out gridX, out gridY, out gridZ);
            }

            int buckets = gridX * gridY * gridZ;
            var lists = new List<uint>[buckets];
            for (int t = 0; t < triCount; t++)
            {
                int cell = cellOf[t];
                int ix = cell % Fine;
                int iy = (cell / Fine) % Fine;
                int iz = cell / (Fine * Fine);
                int bx = MapBin(ix, Fine, gridX);
                int by = MapBin(iy, Fine, gridY);
                int bz = MapBin(iz, Fine, gridZ);
                int bucket = bx + by * gridX + bz * gridX * gridY;
                lists[bucket] ??= new List<uint>(Math.Max(64, counts[cell] * 3));
                int baseI = t * 3;
                lists[bucket].Add(idx[baseI]);
                lists[bucket].Add(idx[baseI + 1]);
                lists[bucket].Add(idx[baseI + 2]);
            }

            int nonempty = 0;
            for (int i = 0; i < lists.Length; i++)
            {
                if (lists[i] != null && lists[i].Count >= 3)
                    nonempty++;
            }
            if (nonempty < 2)
                return null;

            // Merge tiniest buckets into the largest neighbor until ≤ MaxChunks.
            if (nonempty > MaxChunks)
                MergeSmallest(lists, ref nonempty, MaxChunks);

            var parts = new uint[nonempty][];
            int w = 0;
            for (int i = 0; i < lists.Length; i++)
            {
                if (lists[i] == null || lists[i].Count < 3)
                    continue;
                parts[w++] = lists[i].ToArray();
            }
            if (w < 2)
                return null;
            if (w != nonempty)
            {
                Array.Resize(ref parts, w);
            }
            return parts;
        }

        /// <summary>Local AABB covering the triangles referenced by <paramref name="indices"/>.</summary>
        public static BoundingBox ComputeIndexAabb(Mesh mesh, uint[] indices)
        {
            Vector3 bmin = new Vector3(float.MaxValue);
            Vector3 bmax = new Vector3(float.MinValue);
            var verts = mesh.Vertices;
            for (int i = 0; i < indices.Length; i++)
            {
                uint vi = indices[i];
                if (vi >= (uint)verts.Length)
                    continue;
                Vector3 p = verts[vi].Position;
                bmin = Vector3.ComponentMin(bmin, p);
                bmax = Vector3.ComponentMax(bmax, p);
            }
            if (bmin.X > bmax.X)
                return mesh.LocalAABB;
            return new BoundingBox(bmin, bmax);
        }

        static void ChooseDenseGrid(Vector3 ext, int triCount, out int gx, out int gy, out int gz)
        {
            // Start from extent ratios; keep product ≤ MaxChunks.
            gx = ext.X >= MinSplitExtent * 0.5f ? 2 : 1;
            gy = ext.Y >= MinSplitExtent * 0.75f ? 2 : 1;
            gz = ext.Z >= MinSplitExtent * 0.5f ? 2 : 1;
            if (gx * gy * gz < 2)
            {
                // Force at least a split on the longest axis.
                if (ext.X >= ext.Z && ext.X >= ext.Y) gx = 2;
                else if (ext.Z >= ext.Y) gz = 2;
                else gy = 2;
            }
            // Very large / heavy merges: up to 2×2×2.
            if (triCount >= 80_000 || Math.Max(ext.X, Math.Max(ext.Y, ext.Z)) >= 200f)
            {
                gx = Math.Max(gx, 2);
                gz = Math.Max(gz, 2);
                if (ext.Y >= 80f)
                    gy = Math.Max(gy, 2);
            }
            while (gx * gy * gz > MaxChunks)
            {
                if (gy >= gx && gy >= gz && gy > 1) gy--;
                else if (gx >= gz && gx > 1) gx--;
                else if (gz > 1) gz--;
                else break;
            }
        }

        static int MapBin(int fineBin, int fine, int grid)
        {
            if (grid <= 1) return 0;
            if (grid >= fine) return Math.Clamp(fineBin, 0, fine - 1);
            return Math.Clamp(fineBin * grid / fine, 0, grid - 1);
        }

        static void MergeSmallest(List<uint>?[] lists, ref int nonempty, int maxChunks)
        {
            while (nonempty > maxChunks)
            {
                int smallest = -1;
                int smallestCount = int.MaxValue;
                int largest = -1;
                int largestCount = -1;
                for (int i = 0; i < lists.Length; i++)
                {
                    if (lists[i] == null || lists[i]!.Count < 3)
                        continue;
                    int c = lists[i]!.Count;
                    if (c < smallestCount)
                    {
                        smallestCount = c;
                        smallest = i;
                    }
                    if (c > largestCount)
                    {
                        largestCount = c;
                        largest = i;
                    }
                }
                if (smallest < 0 || largest < 0 || smallest == largest)
                    break;
                lists[largest]!.AddRange(lists[smallest]!);
                lists[smallest] = null;
                nonempty--;
            }
        }

        static int Bin(float v, float min, float extent)
        {
            if (extent < 1e-6f)
                return 0;
            int b = (int)((v - min) / extent * Fine);
            if (b < 0) return 0;
            if (b > Fine - 1) return Fine - 1;
            return b;
        }
    }
}
