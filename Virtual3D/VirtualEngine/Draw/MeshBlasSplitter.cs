using System.Collections.Generic;
using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Splits a static mesh into BLAS chunks only when its triangles leave most of the
    /// AABB empty. Solid buildings stay one BLAS. A wide ground plane does not.
    /// </summary>
    public static class MeshBlasSplitter
    {
        public const int MinTriangles = 8000;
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

            if (occupied <= 1 || occupied >= (int)(FineCells * MaxOccupancy))
                return null;

            int grid = occupied <= 8 ? Fine : 2;
            int buckets = grid * grid * grid;
            var lists = new List<uint>[buckets];
            for (int t = 0; t < triCount; t++)
            {
                int cell = cellOf[t];
                int ix = cell % Fine;
                int iy = (cell / Fine) % Fine;
                int iz = cell / (Fine * Fine);
                int bucket = grid == Fine
                    ? cell
                    : (ix / 2) + (iy / 2) * 2 + (iz / 2) * 4;
                lists[bucket] ??= new List<uint>(counts[cell] * 3);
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

            var parts = new uint[nonempty][];
            int w = 0;
            for (int i = 0; i < lists.Length; i++)
            {
                if (lists[i] == null || lists[i].Count < 3)
                    continue;
                parts[w++] = lists[i].ToArray();
            }
            return parts;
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
