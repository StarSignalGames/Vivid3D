using System.Runtime.InteropServices;
using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Flat GPU BVH node (32 bytes). Matches <c>GpuBvhNode</c> in <c>bvh_frustum_cull.comp</c>
    /// (scalar floats — not vec3 — so std430 stays 32 bytes).
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct GpuBvhNode
    {
        public const uint LeafMarker = 0xFFFFFFFFu;

        public Vector3 BoundsMin;
        public uint Left;
        public Vector3 BoundsMax;
        public uint RightOrLeaf;

        public bool IsLeaf => Left == LeafMarker;
    }

    /// <summary>
    /// World-space normal cone parallel to each <see cref="GpuBvhNode"/> (16 bytes).
    /// <see cref="CosAngle"/> &lt; -0.999 disables cone cull (full sphere).
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct GpuBvhNormalCone
    {
        public Vector3 Axis;
        public float CosAngle;

        public static GpuBvhNormalCone Disabled => new()
        {
            Axis = Vector3.UnitY,
            CosAngle = -1f
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct GpuBvhLeafDraw
    {
        public uint IndexCount;
        public uint FirstIndex;
        public int VertexOffset;
        public uint SourceInstance;
    }

    /// <summary>
    /// Push: planes (96) + 5 uints + cam xyz (12) = 128 bytes.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct GpuBvhCullPushConstants
    {
        public fixed float Planes[24];
        public uint MaxCommands;
        public uint NodeCount;
        public uint LeafCount;
        public uint SrcCount;
        public uint SeedCount;
        public float CamX;
        public float CamY;
        public float CamZ;
    }

    /// <summary>Phase 2: main camera + 4 directional CSM cascades.</summary>
    public static class GpuBvhCullViews
    {
        public const int Max = 5;
    }

    /// <summary>Cull extras (SSBO binding 8). Matches <c>BvhCullParams</c> in GLSL (std430).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct GpuBvhCullParams
    {
        public Matrix4 PrevViewProj;
        public Vector2 ScreenSize;
        public float MaxMip;
        public float OcclBias;
        public float FocalPx;
        public float ScreenH;
        /// <summary>bit0 = subpixel, bit1 = HZB occlusion.</summary>
        public uint Flags;
        public uint BypassHzb;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct GpuBvhMaterialSortPush
    {
        public uint Digit;
        public uint MaxCmds;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct GpuBvhMergePush
    {
        public uint MaxCmds;
    }
}
