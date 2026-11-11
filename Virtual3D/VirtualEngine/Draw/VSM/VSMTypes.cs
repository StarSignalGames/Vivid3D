using System;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Virtual3D.World;

namespace Virtual3D.Draw.VSM
{
    public static class VSMLimits
    {
        /// <summary>
        /// Texels per virtual page. Atlas is AtlasPagesX×PageResolution on a side.
        /// </summary>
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
        /// Indirect-buffer capacity. Draw records occupy the low half (one instanced
        /// draw per caster). Page ids for those instances occupy the high half.
        /// <see cref="PageIdBase"/> is also hardcoded in vsm_cull_indirect.comp and
        /// vsm_page_depth.vert.
        /// </summary>
        public const int MaxCommands = 262144;
        public const int PageIdBase = 65536;
        public const int Frames = 3;
        /// <summary>Legacy trickle budget. Full rebuilds use <see cref="PagesPerLight"/>; scroll remaps trickle.</summary>
        public const int PageBudget = 2;
        public const float Level0Half = 32f;
        /// <summary>Bump when clipmap page sizing / coverage rules change so lights rebuild.</summary>
        public const int ClipmapLayoutVersion = 31;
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
        /// Page world size for a clipmap level. Rings double like Unreal directional
        /// VSM, then coarse rings expand further so far receivers stay inside a ring
        /// while strafing (a 4× ladder from a 20 m near half left long views with a
        /// jagged missing strip at range).
        /// </summary>
        public static float PageWorldSize(int level, float level0Half = Level0Half)
        {
            int step = 1 << Math.Clamp(level, 0, 8);
            float ring = 2f * level0Half * step;
            // Level 2/3: extra coverage for building-scale / distant floor without
            // changing the sharp near ring (level 0/1).
            if (level >= 3) ring *= 4f;
            else if (level >= 2) ring *= 2f;
            return ring / VirtualPerAxis;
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
