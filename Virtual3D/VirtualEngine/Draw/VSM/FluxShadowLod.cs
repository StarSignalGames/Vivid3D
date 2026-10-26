using System;
using System.Collections.Generic;

namespace Virtual3D.Draw.VSM
{
    /// <summary>
    /// Four-to-six object-space cuts of a Flux mesh, packed as ordinary indices.
    /// A clipmap page picks the coarsest cut that still sits inside one of its texels.
    /// The cut is baked with the mesh, not with the camera, so a cached page is not redrawn
    /// when the view Flux quality changes.
    /// </summary>
    public static class FluxShadowLod
    {
        public const int Tiers = 6;
        public const int MaxSlots = 128;
        public static readonly float[] Targets = { 0.02f, 0.05f, 0.1f, 0.25f, 0.5f, 1f };

        static readonly Dictionary<global::Virtual3D.Draw.Mesh, int> Slots = new();
        static readonly List<uint> IndexList = new();
        static readonly uint[] RangeFirst = new uint[MaxSlots * Tiers];
        static readonly uint[] RangeCount = new uint[MaxSlots * Tiers];

        public static int Generation { get; private set; }
        public static int SlotCount => Slots.Count;
        public static IReadOnlyList<uint> Indices => IndexList;

        public static bool TrySlot(global::Virtual3D.Draw.Mesh? mesh, out int slot)
        {
            slot = 0;
            if (mesh == null)
                return false;
            return Slots.TryGetValue(mesh, out slot);
        }

        public static void CopyRanges(uint[] first, uint[] count)
        {
            Array.Copy(RangeFirst, first, Math.Min(first.Length, RangeFirst.Length));
            Array.Copy(RangeCount, count, Math.Min(count.Length, RangeCount.Length));
        }

        /// <summary>Call before the asset's vertex ids are cleared. Local cluster offsets.</summary>
        public static void Build(global::Virtual3D.Draw.Mesh mesh, global::Virtual3D.Draw.ClusterGpu[] clusters, uint[] vertexIds, uint[] packedTris)
        {
            if (mesh == null || clusters == null || clusters.Length == 0 || vertexIds == null || packedTris == null)
                return;
            if (!Slots.TryGetValue(mesh, out int slot))
            {
                if (Slots.Count >= MaxSlots)
                    return;
                slot = Slots.Count;
                Slots.Add(mesh, slot);
            }

            for (int tier = 0; tier < Tiers; tier++)
            {
                float target = Targets[tier];
                uint first = (uint)IndexList.Count;
                uint written = 0;
                for (int c = 0; c < clusters.Length; c++)
                {
                    var cluster = clusters[c];
                    if (!(cluster.ParentError > target && cluster.SelfError <= target))
                        continue;
                    uint triCount = cluster.TriCount;
                    uint vertBase = cluster.VertexOffset;
                    uint triBase = cluster.TriOffset;
                    for (uint t = 0; t < triCount; t++)
                    {
                        if (triBase + t >= (uint)packedTris.Length)
                            break;
                        uint packed = packedTris[triBase + t];
                        uint l0 = packed & 255u;
                        uint l1 = (packed >> 8) & 255u;
                        uint l2 = (packed >> 16) & 255u;
                        if (vertBase + l0 >= (uint)vertexIds.Length
                            || vertBase + l1 >= (uint)vertexIds.Length
                            || vertBase + l2 >= (uint)vertexIds.Length)
                            continue;
                        IndexList.Add(vertexIds[vertBase + l0]);
                        IndexList.Add(vertexIds[vertBase + l1]);
                        IndexList.Add(vertexIds[vertBase + l2]);
                        written += 3;
                    }
                }
                int range = slot * Tiers + tier;
                RangeFirst[range] = written > 0 ? first : 0;
                RangeCount[range] = written;
            }
            Generation++;
        }
    }
}
