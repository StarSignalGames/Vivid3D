using System;

namespace Virtual3D.Draw
{
    public enum AtlasSize
    {
        Medium = 2048,
        High = 4096,
        /// <summary>
        /// Fits Ultra point quality (2048 virt/face = 1536 pages). 16384² D32 is ~1GB and
        /// is unnecessary; 8192² holds 4096 tiles with headroom for multiple lights.
        /// </summary>
        Ultra = 8192
    }

    public enum VSMQuality
    {
        Low = 256,
        Medium = 512,
        High = 1024,
        Ultra = 2048
    }

    /// <summary>Runtime-tunable VSM configuration. Atlas and page table grow with scene demand.</summary>
    public static class VsmSettings
    {
        public const uint TileSize = 128;
        public const uint MaxLights = 64;
        public const uint PointFaceCount = 6;

        /// <summary>Physical depth atlas edge length in texels (recreated when changed).</summary>
        public static uint PhysicalAtlasRes { get; set; } = 4096;
        public static bool EnableAutoAtlas { get; set; } = true;

        public static uint VirtualResDirectional { get; set; } = 2048;
        public static uint VirtualResSpot { get; set; } = 1024;
        /// <summary>
        /// Point-light virtual shadow resolution per cubemap face (UE-style sparse VSM).
        /// Must be a power-of-two multiple of <see cref="TileSize"/>; 128 = 1 page/face, 512 = 4×4, 1024 = 8×8.
        /// </summary>
        public static uint VirtualResPointFace { get; set; } = DefaultVirtualResPointFace;

        public const uint DefaultVirtualResPointFace = 512;
        public const uint MaxVirtualResPointFace = 16384;
        public const uint MinVirtualResPointFace = 128;

        public static uint PhysicalTilesXY => PhysicalAtlasRes / TileSize;

        public static uint VirtualTilesXY(uint virtualRes) => virtualRes / TileSize;

        public static uint PagesPer2DLight(uint virtualRes) =>
            VirtualTilesXY(virtualRes) * VirtualTilesXY(virtualRes);

        public static uint PagesPerPointLight() =>
            PointFaceCount * PagesPer2DLight(VirtualResPointFace);

        /// <summary>Fixed page-table span per shadow slot (largest light footprint).</summary>
        public static uint PagesPerSlotAllocation =>
            Math.Max(PagesPerPointLight(), PagesPer2DLight(VirtualResDirectional));

        public static uint MaxPageTableEntries => MaxLights * PagesPerSlotAllocation;

        public static uint VirtualResForLightType(Virtual3D.World.Light3DType type) => type switch
        {
            Virtual3D.World.Light3DType.Directional => VirtualResDirectional,
            Virtual3D.World.Light3DType.Spot => VirtualResSpot,
            Virtual3D.World.Light3DType.Point => VirtualResPointFace,
            _ => VirtualResSpot
        };

        /// <summary>Page count reserved in the global page table for one shadow-casting light.</summary>
        public static uint PageCountForLight(Virtual3D.World.Light3DType type) => type switch
        {
            Virtual3D.World.Light3DType.Point => PagesPerPointLight(),
            _ => PagesPer2DLight(VirtualResForLightType(type))
        };

        /// <summary>Pick atlas size from viewport — 2× render edge, clamped to GPU-friendly powers of two.</summary>
        public static uint SuggestAtlasRes(int renderWidth, int renderHeight)
        {
            uint edge = (uint)Math.Max(renderWidth, renderHeight);
            uint target = NextPow2(Math.Max(edge, 2048));
            return Math.Clamp(target, 2048u, 16384u);
        }

        /// <summary>
        /// Size the physical atlas to fit viewport and resident page demand.
        /// At 1024 virt/face a point light needs 384 physical tiles; 512 needs 96; 128 needs 6.
        /// </summary>
        public static void AutoConfigureAtlas(int renderWidth, int renderHeight, int shadowLightCount, uint pagesPerLight)
        {
            if (!EnableAutoAtlas) return;
            uint viewportAtlas = SuggestAtlasRes(renderWidth, renderHeight);
            uint pagesNeeded = (uint)Math.Max(1, shadowLightCount) * Math.Max(pagesPerLight, 1u);
            uint tilesPerSide = (uint)Math.Ceiling(Math.Sqrt(pagesNeeded));
            uint demandAtlas = NextPow2(tilesPerSide * TileSize);
            uint minForPoint = pagesPerLight >= PagesPerPointLight() ? 4096u : 2048u;
            PhysicalAtlasRes = Math.Clamp(Math.Max(Math.Max(viewportAtlas, demandAtlas), minForPoint), 2048u, 16384u);
        }

        public static void AutoConfigureAtlas(int renderWidth, int renderHeight) =>
            AutoConfigureAtlas(renderWidth, renderHeight, 1, PagesPerPointLight());

        private static uint NextPow2(uint v)
        {
            v--;
            v |= v >> 1;
            v |= v >> 2;
            v |= v >> 4;
            v |= v >> 8;
            v |= v >> 16;
            return v + 1;
        }

        /// <summary>Snap to a valid point-face virtual resolution (power-of-two × tile size).</summary>
        public static uint SnapPointFaceVirtualRes(uint value)
        {
            value = Math.Clamp(value, MinVirtualResPointFace, MaxVirtualResPointFace);
            uint snapped = NextPow2(Math.Max(value, TileSize));
            if (snapped > MaxVirtualResPointFace)
                snapped = MaxVirtualResPointFace;
            if (snapped < TileSize)
                snapped = TileSize;
            return snapped;
        }
    }
}
