using System;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;

namespace Virtual3D.Draw.Particles
{
    /// <summary>Identifies how a particle is simulated and rendered from the unified global pool.</summary>
    [Flags]
    public enum ParticleTypeFlags : uint
    {
        None       = 0,
        Quad       = 1u << 0,
        Ribbon     = 1u << 1,
        Lightning  = 1u << 2,
        Alive      = 1u << 3,
        Dead       = 1u << 4,
        ForceField = 1u << 5,
        Afterburner = 1u << 6,
        /// <summary>Spawn in the emitter WorldTransform box (local [-1,1]^3) instead of a sphere.</summary>
        SpawnBox = 1u << 10,
        /// <summary>Camera-box rain streak: wrap, wind, height-map recycle.</summary>
        WeatherRain = 1u << 11,
        /// <summary>Ground splash snapped to the rain height map.</summary>
        WeatherSplash = 1u << 12,
        /// <summary>Elongate the billboard along velocity (rain streaks).</summary>
        VelocityStretch = 1u << 13,
        /// <summary>Low ground-hugging spray mist snapped to the rain height map.</summary>
        WeatherMist = 1u << 14,
    }

    /// <summary>Fixed topology constants used by indirect draw commands (vertex-buffer-less paths).</summary>
    public static class ParticleTopologyConstants
    {
        /// <summary>Camera-facing quad corners generated in the vertex shader via <c>gl_VertexIndex</c>.</summary>
        public const uint QuadVertexCount = 4;

        /// <summary>Maximum spine nodes per ribbon strip (shader may clamp). Packed in SegmentIndex high 8 bits.</summary>
        public const uint RibbonMaxNodes = 100;

        /// <summary>
        /// Ribbon history rows (particle index modulo this). Must match RIBBON_HISTORY_SLOTS in
        /// particle_spawn.comp / particle_simulate.comp / particle_ribbon.vert.
        /// </summary>
        public const uint RibbonHistorySlots = 8192;

        /// <summary>Maximum segments per lightning arc branch.</summary>
        public const uint LightningMaxSegments = 32;

        /// <summary>Maximum fork branches rendered per lightning particle (multi-strip in vert).</summary>
        public const uint LightningMaxBranches = 16;

        /// <summary>Longitudinal segments for UV-sphere force fields (triangle list: 6 verts / quad).</summary>
        public const uint ForceFieldSegU = 48;

        /// <summary>Latitudinal segments for UV-sphere force fields.</summary>
        public const uint ForceFieldSegV = 24;

        /// <summary>Vertex count for one force-field sphere instance (non-indexed triangle list).</summary>
        public const uint ForceFieldVertexCount = ForceFieldSegU * ForceFieldSegV * 6u;

        /// <summary>Circumferential segments for afterburner tapered tube shells.</summary>
        public const uint AfterburnerSegAround = 32;

        /// <summary>Longitudinal segments along the exhaust axis.</summary>
        public const uint AfterburnerSegAlong = 24;

        /// <summary>Soft cross-section discs (face camera when head-on; fade when side-on).</summary>
        public const uint AfterburnerDiscCount = 8;

        /// <summary>
        /// Dual shells: open tapered tubes + soft axial discs for head-on body fill.
        /// Per shell: tube quads + DiscCount triangle fans.
        /// </summary>
        public const uint AfterburnerVertexCount =
            2u * (AfterburnerSegAround * AfterburnerSegAlong * 6u
                + AfterburnerDiscCount * AfterburnerSegAround * 3u);
    }

    /// <summary>
    /// std430-compatible unified particle record shared by billboards, ribbon nodes, and lightning segments.
    /// Layout mirrors GLSL:
    /// <code>
    /// struct Particle {
    ///     vec4  position;      // xyz + size scale in w (optional)
    ///     vec4  velocity;      // xyz linear velocity, w angular/spin
    ///     vec4  color;         // rgba
    ///     float age;
    ///     float maxAge;
    ///     float size;
    ///     uint  typeFlags;
    ///     uint  parentIndex;   // ribbon/lightning spine lookup
    ///     uint  segmentIndex;  // order along strip/branch
    ///     uint  emitterId;
    ///     uint  textureIndex;  // global texture-array slot baked at spawn (quad/ribbon)
    /// };
    /// </code>
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct GpuParticle
    {
        public Vector4 Position;
        public Vector4 Velocity;
        public Vector4 Color;
        public float Age;
        public float MaxAge;
        public float Size;
        public ParticleTypeFlags TypeFlags;
        public uint ParentIndex;
        public uint SegmentIndex;
        public uint EmitterId;
        /// <summary>Global bindless texture index sampled by billboard/ribbon frags (baked at spawn).</summary>
        public uint TextureIndex;
        /// <summary>Generic per-type extra slot. ForceField: xyz = internal hex color, w = internal hex strength.</summary>
        public Vector4 Extra;

        public const int SizeInBytes = 96;
    }

    /// <summary>
    /// Mirrors <see cref="DrawIndirectCommand"/> / <c>VkDrawIndirectCommand</c>.
    /// Used for vertex-buffer-less instanced draws where each instance is one particle (or one ribbon chain).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct GpuDrawIndirectCommand
    {
        public uint VertexCount;
        public uint InstanceCount;
        public uint FirstVertex;
        public uint FirstInstance;

        public const int SizeInBytes = 16;

        public static GpuDrawIndirectCommand ForQuadBillboard(uint instanceCount, uint firstInstance = 0) => new()
        {
            VertexCount = ParticleTopologyConstants.QuadVertexCount,
            InstanceCount = instanceCount,
            FirstVertex = 0,
            FirstInstance = firstInstance,
        };

        public static GpuDrawIndirectCommand ForRibbonStrip(uint nodeCount, uint instanceCount, uint firstInstance = 0) => new()
        {
            // Triangle strip: 2 verts (left/right) per spine node — same pattern as lightning.
            VertexCount = nodeCount * 2u,
            InstanceCount = instanceCount,
            FirstVertex = 0,
            FirstInstance = firstInstance,
        };

        public static GpuDrawIndirectCommand ForLightningArc(uint segmentCount, uint instanceCount, uint firstInstance = 0) => new()
        {
            // Triangle strip bolt: 2 verts per node (one strip per branch instance).
            VertexCount = segmentCount * 2u,
            InstanceCount = instanceCount,
            FirstVertex = 0,
            FirstInstance = firstInstance,
        };

        public static GpuDrawIndirectCommand ForForceFieldSphere(uint instanceCount, uint firstInstance = 0) => new()
        {
            VertexCount = ParticleTopologyConstants.ForceFieldVertexCount,
            InstanceCount = instanceCount,
            FirstVertex = 0,
            FirstInstance = firstInstance,
        };

        public static GpuDrawIndirectCommand ForAfterburnerTube(uint instanceCount, uint firstInstance = 0) => new()
        {
            VertexCount = ParticleTopologyConstants.AfterburnerVertexCount,
            InstanceCount = instanceCount,
            FirstVertex = 0,
            FirstInstance = firstInstance,
        };

        public static implicit operator DrawIndirectCommand(GpuDrawIndirectCommand cmd) => new()
        {
            VertexCount = cmd.VertexCount,
            InstanceCount = cmd.InstanceCount,
            FirstVertex = cmd.FirstVertex,
            FirstInstance = cmd.FirstInstance,
        };
    }

    /// <summary>
    /// Offsets into the unified indirect draw buffer. Compute fills instance counts per type;
    /// graphics issues five indirect draws at these byte offsets.
    /// </summary>
    public static class ParticleIndirectOffsets
    {
        public const uint QuadCommandByteOffset = 0;
        public const uint RibbonCommandByteOffset = (uint)GpuDrawIndirectCommand.SizeInBytes;
        public const uint LightningCommandByteOffset = 2u * (uint)GpuDrawIndirectCommand.SizeInBytes;
        public const uint ForceFieldCommandByteOffset = 3u * (uint)GpuDrawIndirectCommand.SizeInBytes;
        public const uint AfterburnerCommandByteOffset = 4u * (uint)GpuDrawIndirectCommand.SizeInBytes;
        public const uint CommandStride = (uint)GpuDrawIndirectCommand.SizeInBytes;
        public const uint CommandCount = 5;
        public const uint BufferSize = CommandCount * CommandStride;
    }

    /// <summary>
    /// Host-mapped pointers into the particle pool and last-frame quad alive list
    /// for CPU scene-collision bridging. Lifetime ends at the next compute frame.
    /// </summary>
    public unsafe struct ParticleCollisionSnapshot
    {
        public GpuParticle* Particles;
        public uint* AliveIndices;
        public int Count;
    }

    /// <summary>
    /// Atomic counters and free-list head for GPU compaction / dead-list recycling.
    /// Compute shaders atomically increment per-type alive counts and maintain a dead particle stack.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ParticleCounterBlock
    {
        public uint AliveQuadCount;
        public uint AliveRibbonCount;
        public uint AliveLightningCount;
        public uint AliveTotalCount;
        public uint PrevAliveQuadCount; // now: PrevAliveTotalCount (kept name for compatibility)
        public uint AllocCursor;
        public int DeadCount;
        /// <summary>Alive force-field spheres this frame (cleared each sim step with the other per-type counts).</summary>
        public uint AliveForceFieldCount;
        /// <summary>Alive afterburner tubes this frame (cleared each sim step).</summary>
        public uint AliveAfterburnerCount;

        public const int SizeInBytes = 36;
    }

    /// <summary>
    /// Per-frame spawn/sim constants pushed once before compute dispatch.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ParticleSimParams
    {
        public float DeltaTime;
        public float Time;
        public uint FrameIndex;
        public uint RandomSeed;

        /// <summary>xyz = gravity, w = drag.</summary>
        public Vector4 GravityDrag;

        public Vector4 CameraPosition;
        public Vector4 CameraRight;
        public Vector4 CameraUp;

        public Matrix4 ViewProj;
        public uint ActiveEmitterCount;
        public uint TotalParticleCapacity;
        public uint ParticleTextureIndex;
        /// <summary>Wall-clock frame dt (seconds). Used to ease tip-ribbon length; may differ from <see cref="DeltaTime"/> on 0-dt snap steps.</summary>
        public float FrameDelta;

        /// <summary>xyz = wind m/s, w = rain intensity 0–1.</summary>
        public Vector4 WindIntensity;

        /// <summary>xyz = rain box center, w = 1 when a rain height map is bound.</summary>
        public Vector4 RainBoxCenter;

        /// <summary>xyz = rain box half-extents, w = height-map world size (meters, XZ).</summary>
        public Vector4 RainBoxHalfExtents;

        /// <summary>xy = height-map world origin XZ, z = indoor flag, w = capture eye Y.</summary>
        public Vector4 RainMapOrigin;

        /// <summary>xyz = incoming light direction (photons), w = luminance 0–2 (Garg lighting index).</summary>
        public Vector4 RainLight;
    }

    /// <summary>
    /// Flat per-emitter spawn request uploaded by the CPU each frame.
    /// A single spawn compute dispatch consumes the entire array in parallel.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ParticleSpawnRequest
    {
        /// <summary>xyz = position, w = spawnRate.</summary>
        public Vector4 PositionSpawnRate;

        /// <summary>Quaternion xyzw.</summary>
        public Vector4 Rotation;

        /// <summary>x=emitterId, y=typeFlags, z=maxParticles, w=spawnCount.</summary>
        public Vector4i IdTypeMaxSpawn;

        /// <summary>x=randomSeed, yzw reserved.</summary>
        public Vector4i SeedPad;

        /// <summary>x=size, y=lifetime, z=accumulatorRemainder, w=deltaTime.</summary>
        public Vector4 SizeLifeAccDt;

        /// <summary>Type-specific parameters (ribbon width, lightning chaos, branch count, etc.).</summary>
        public Vector4 Params0;
        public Vector4 Params1;
        /// <summary>Further type-specific parameters. ForceField: xyz = internal hex color, w = internal hex strength.</summary>
        public Vector4 Params2;

        /// <summary>
        /// Owning FX node's world matrix (LocalSpawnOffset baked into translation).
        /// Same packing as mesh <c>InstanceData.Model</c> so attached cones use
        /// <c>WorldTransform * vec4(local, 1)</c> like <c>vis_buffer.vert</c>.
        /// </summary>
        public Matrix4 WorldTransform;

        public const int SizeInBytes = 192;
    }

    /// <summary>Pre-baked indirect command templates written once; compute only patches InstanceCount fields.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ParticleIndirectTemplates
    {
        public GpuDrawIndirectCommand Quad;
        public GpuDrawIndirectCommand Ribbon;
        public GpuDrawIndirectCommand Lightning;
        public GpuDrawIndirectCommand ForceField;
        public GpuDrawIndirectCommand Afterburner;

        public static ParticleIndirectTemplates CreateDefault() => new()
        {
            Quad = GpuDrawIndirectCommand.ForQuadBillboard(0),
            Ribbon = GpuDrawIndirectCommand.ForRibbonStrip(ParticleTopologyConstants.RibbonMaxNodes, 0),
            Lightning = GpuDrawIndirectCommand.ForLightningArc(ParticleTopologyConstants.LightningMaxSegments, 0),
            ForceField = GpuDrawIndirectCommand.ForForceFieldSphere(0),
            Afterburner = GpuDrawIndirectCommand.ForAfterburnerTube(0),
        };
    }

    /// <summary>Bytecode bundle for lazy pipeline creation (host-side only until GLSL is authored).</summary>
    public sealed class ParticleShaderBytecode
    {
        public byte[]? SpawnCompute { get; init; }
        public byte[]? SimulateCompute { get; init; }
        public byte[]? FinalizeCompute { get; init; }
        public byte[]? BillboardVert { get; init; }
        public byte[]? BillboardFrag { get; init; }
        public byte[]? RibbonVert { get; init; }
        public byte[]? RibbonFrag { get; init; }
        public byte[]? LightningVert { get; init; }
        public byte[]? LightningFrag { get; init; }
        public byte[]? ForceFieldVert { get; init; }
        public byte[]? ForceFieldFrag { get; init; }
        public byte[]? ForceFieldMeshVert { get; init; }
        public byte[]? AfterburnerVert { get; init; }
        public byte[]? AfterburnerFrag { get; init; }

        public bool HasCompute => SpawnCompute != null && SimulateCompute != null && FinalizeCompute != null;
        public bool HasGraphics =>
            BillboardVert != null && BillboardFrag != null &&
            RibbonVert != null && RibbonFrag != null &&
            LightningVert != null && LightningFrag != null &&
            ForceFieldVert != null && ForceFieldFrag != null &&
            ForceFieldMeshVert != null &&
            AfterburnerVert != null && AfterburnerFrag != null;
    }

    /// <summary>Interleaved position+normal for mesh force-field draws.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ForceFieldMeshVertex
    {
        public Vector3 Position;
        public Vector3 Normal;
        public const int SizeInBytes = 24;
    }

    /// <summary>
    /// Push constants for mesh force-field draws (128 bytes). Matches
    /// <c>particle_forcefield_mesh.vert</c>.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ForceFieldMeshPush
    {
        public Vector4 ModelRow0;
        public Vector4 ModelRow1;
        public Vector4 ModelRow2;
        public Vector4 ShellColor;
        public Vector4 RippleColorIntensity;
        public Vector4 Params;
        public Vector4 Internal;
        public Vector4 AgeIdleZMinZMax;

        public const int SizeInBytes = 128;

        public static ForceFieldMeshPush FromEmitter(ForceFieldParticleEmitter field)
        {
            // Model = translation * rotation (mesh already centered; authored scale).
            Matrix4 rot = Matrix4.CreateFromQuaternion(field.Rotation);
            Vector3 t = field.Position;
            float age01 = Math.Clamp(field.PlaybackAge / Math.Max(0.01f, field.Lifetime), 0f, 1f);

            return new ForceFieldMeshPush
            {
                ModelRow0 = new Vector4(rot.M11, rot.M12, rot.M13, t.X),
                ModelRow1 = new Vector4(rot.M21, rot.M22, rot.M23, t.Y),
                ModelRow2 = new Vector4(rot.M31, rot.M32, rot.M33, t.Z),
                ShellColor = field.ShellColor,
                RippleColorIntensity = new Vector4(
                    field.RippleColor.X, field.RippleColor.Y, field.RippleColor.Z,
                    Math.Clamp(field.ImpactIntensity, 0f, 2f)),
                Params = new Vector4(
                    Math.Clamp(field.HexSize, 0.08f, 1.75f),
                    Math.Clamp(field.LineWidth, 0.02f, 0.45f),
                    Math.Clamp(field.RippleWidth, 0.02f, 1f),
                    Math.Max(0.05f, field.RippleSpeed)),
                Internal = new Vector4(
                    field.InternalHexColor.X, field.InternalHexColor.Y, field.InternalHexColor.Z,
                    Math.Clamp(field.InternalHexStrength, 0f, 1f)),
                AgeIdleZMinZMax = new Vector4(
                    age01,
                    field.IdleShell ? 1f : 0f,
                    field.MeshZMin,
                    field.MeshZMax),
            };
        }
    }

    /// <summary>Descriptor binding indices shared by compute and graphics particle pipelines.</summary>
    public static class ParticleBindings
    {
        public const uint ParticleRead        = 0;
        public const uint ParticleWrite       = 1;
        public const uint SpawnRequests       = 2;
        public const uint IndirectCommands    = 3;
        public const uint CounterBlock        = 4;
        public const uint AliveIndicesQuad    = 5; // now: AliveAllCurr (kept name)
        public const uint AliveIndicesRibbon  = 6;
        public const uint AliveIndicesLightning = 7;
        public const uint SimParams           = 8;
        public const uint DeadIndices         = 9;
        public const uint AliveIndicesQuadPrev = 10; // now: AliveAllPrev (kept name)
        public const uint AliveIndicesQuadRender = 11;
        /// <summary>Ring-buffer of past positions for ribbon trails (vec4 * RibbonMaxNodes * capacity).</summary>
        public const uint RibbonHistory = 12;
        public const uint AliveIndicesForceField = 13;
        public const uint AliveIndicesAfterburner = 14;
        /// <summary>
        /// Combined-image-sampler of scene depth (MainDepth or linear depth) for soft particle fade.
        /// Graphics only; compute sets still bind a valid placeholder view.
        /// </summary>
        public const uint SceneDepth = 15;
        /// <summary>RGBA height/normal map around the camera (R = world Y, GBA = normal).</summary>
        public const uint RainHeight = 16;

        public const uint BindingCount = 17;
    }

    /// <summary>Blend mode for afterburner / emissive solid particle draws.</summary>
    public enum ParticleBlendMode : int
    {
        Additive = 0,
        Alpha = 1,
    }
}
