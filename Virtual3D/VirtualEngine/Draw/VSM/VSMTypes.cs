using System;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Virtual3D.World;

namespace Virtual3D.Draw.VSM
{
    public static class VSMLimits
    {
        public const int PageResolution = 128;
        public const int AtlasPagesX = 32;
        public const int AtlasPagesY = 32;
        public const int PhysicalPages = AtlasPagesX * AtlasPagesY;
        public const int Levels = 4;
        public const int VirtualPerAxis = 8;
        public const int PagesPerLevel = VirtualPerAxis * VirtualPerAxis;
        public const int PagesPerLight = Levels * PagesPerLevel;
        /// <summary>Caster list. Bench6 is 10k; headroom is for denser scenes than one fixed grid.</summary>
        public const int MaxInstances = 65536;
        /// <summary>
        /// One draw is one caster in one page. A caster is recorded only in the finest
        /// clipmap level that covers it, so this stays ahead of a full-window rebuild.
        /// </summary>
        public const int MaxCommands = 262144;
        public const int Frames = 3;
        /// <summary>Legacy trickle budget; scroll/dir/depth always use <see cref="PagesPerLight"/>.</summary>
        public const int PageBudget = 2;
        public const float Level0Half = 32f;
        /// <summary>Bump when clipmap page sizing / coverage rules change so lights rebuild.</summary>
        public const int ClipmapLayoutVersion = 16;
        /// <summary>Counters: 4 header uints, 256 overlap, 256 drawn, then the page-texel draw counts.</summary>
        public const uint CounterBytes = 16u + 256u * 8u + 16u;
        public const uint LodStaticCountOffset = 16u + 256u * 8u;
        public const uint LodDynamicCountOffset = LodStaticCountOffset + 4u;

        public const uint StateEmpty = 0;
        public const uint StateStaticCached = 1;
        public const uint StateDynamicNeedsUpdate = 2;
        public const uint PhysicalNone = 0xFFFFFFFFu;

        /// <summary>
        /// Near clipmap half-extent from the light's Shadow Quality.
        /// Smaller = denser texels. Page resolution stays 128.
        /// High is the sharpest window. A tighter Ultra window dropped casters, so that tier is gone.
        /// </summary>
        public static float Level0HalfFor(LightShadowQuality quality) => quality switch
        {
            LightShadowQuality.High => 20f,
            LightShadowQuality.Mid => 32f,
            LightShadowQuality.Low => 48f,
            LightShadowQuality.Retro => 72f,
            _ => Level0Half
        };

        /// <summary>
        /// Page world size for a clipmap level. Each ring is twice the one inside
        /// it, from this light's own near half-extent. Jumping High's second ring
        /// out to the Mid half-extent made 16 m pages, and short shadows stopped
        /// just past the near window.
        /// </summary>
        public static float PageWorldSize(int level, float level0Half = Level0Half)
        {
            int step = 1 << Math.Clamp(level, 0, 8);
            return (2f * level0Half * step) / VirtualPerAxis;
        }
    }

    public struct DirectionalLightData
    {
        public int LightId;
        /// <summary>World-space orientation -L. Rays travel along this vector.</summary>
        public Vector3 Orientation;
        public LightShadowQuality Quality;
        public bool Smooth;
        public SoftShadowsQuality SoftQuality;
        /// <summary>Receiver bias in world units (default 0.005). Packed into Level0.w for the lighting shader.</summary>
        public float ShadowBias;
        /// <summary>Flux pixel error divided by focal pixels. 0 when Flux is off. Packed into Level1.w.</summary>
        public float FluxErrorPerMeter;
    }

    public struct VSMSceneObject
    {
        public Matrix4 Model;
        public Vector3 BoundsMin;
        public Vector3 BoundsMax;
        public bool IsStatic;
        public bool IsDynamic;
        public ulong VertexAddress;
        public uint IndexCount;
        public uint FirstIndex;
        public Mesh? SourceMesh;
        /// <summary>1 when the view draws this mesh through Flux. Shadows use that cut.</summary>
        public uint FluxCaster;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct VSMInstanceGpu
    {
        public Vector4 BoundsMin;
        public Vector4 BoundsMax;
        public Matrix4 Model;
        public ulong VertexAddress;
        public uint IndexCount;
        public uint FirstIndex;
        public uint Pad0;
        public uint Pad1;
        public uint Pad2;
        public uint Pad3;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct VSMPageGpu
    {
        public uint Physical;
        public uint State;
        public int WorldX;
        public int WorldY;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct VSMPageRequest
    {
        public int WorldX;
        public int WorldY;
        public float CenterR;
        public float CenterU;
        public float Half;
        public float PageWorld;
        public uint Level;
        public uint Pad;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct VSMDrawCmd
    {
        public uint IndexCount;
        public uint InstanceCount;
        public uint FirstIndex;
        public int VertexOffset;
        public uint FirstInstance;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct VSMDrawRef
    {
        public uint PageIndex;
        public uint InstanceSlot;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct VSMLightGpu
    {
        public Vector4 Orientation;
        public Vector4 Right;
        public Vector4 Up;
        public Vector4 Depth;
        public Vector4 Level0;
        public Vector4 Level1;
        public Vector4 Level2;
        public Vector4 Level3;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct VSMCounters
    {
        public int FreeCount;
        public uint StaticPageCount;
        public uint DynamicPageCount;
        public uint StaticCmdCount;
        public uint DynamicCmdCount;
        public uint Pad0;
        public uint Pad1;
        public uint Pad2;
    }
}
