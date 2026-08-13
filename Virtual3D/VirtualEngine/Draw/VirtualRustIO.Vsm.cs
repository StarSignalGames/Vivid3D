using System;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    public static partial class VirtualRustIO
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RustVsmDirtyTile
        {
            public int LightSlot;
            public uint PhysTileX;
            public uint PhysTileY;
            public uint VirtTileX;
            public uint VirtTileY;
            public uint VirtualRes;
            public uint VirtualTilesXY;
            public Matrix4 ShadowView;
            public Matrix4 TileProj;
            public Vector3 LightPos;
            public float FarPlane;
            public int LightType;
            public int CubeFace;
            public uint ClearDepth;
        }

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vr_vsm_cull_casters")]
        public static unsafe extern int vr_vsm_cull_casters(
            Vector3* castersMin,
            Vector3* castersMax,
            int casterCount,
            RustVsmDirtyTile* dirtyTiles,
            int dirtyTileCount,
            int* outIndices,
            int* outCounts,
            int* outOffsets,
            int maxOutputSize
        );
    }
}
