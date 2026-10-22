using System;
using System.Runtime.InteropServices;

namespace Virtual3D.Graphics
{
    // --- Formats & usages ---

    public enum GPUFormat : ushort
    {
        Undefined = 0,
        R8G8B8A8Unorm,
        B8G8R8A8Unorm,
        R16G16B16A16Sfloat,
        R32G32B32A32Sfloat,
        R32G32B32Sfloat,
        R32G32Sfloat,
        R32G32Uint,
        R32Uint,
        R32Sfloat,
        R16Sfloat,
        R16G16Sfloat,
        R8Uint,
        R8Unorm,
        A2B10G10R10UnormPack32,
        R32G32B32A32Sint,
        D32Sfloat,
        D24UnormS8Uint,
    }

    [Flags]
    public enum GPUBufferUsageFlags : uint
    {
        None = 0,
        Vertex = 1 << 0,
        Index = 1 << 1,
        Uniform = 1 << 2,
        Storage = 1 << 3,
        Indirect = 1 << 4,
        TransferSrc = 1 << 5,
        TransferDst = 1 << 6,
        ShaderDeviceAddress = 1 << 7,
        Staging = TransferSrc | TransferDst,
    }

    [Flags]
    public enum TextureUsage : uint
    {
        None = 0,
        Sampled = 1 << 0,
        Storage = 1 << 1,
        ColorAttachment = 1 << 2,
        DepthStencil = 1 << 3,
        TransferSrc = 1 << 4,
        TransferDst = 1 << 5,
        FragmentShadingRate = 1 << 6,
    }

    public enum TextureDimension : byte
    {
        Tex2D = 0,
        Tex3D = 1,
        Cube = 2,
    }

    public enum QueueKind : byte
    {
        Graphics = 0,
        Compute = 1,
    }

    [Flags]
    public enum ShaderStage : uint
    {
        None = 0,
        Vertex = 1 << 0,
        Fragment = 1 << 1,
        Compute = 1 << 2,
        Task = 1 << 3,
        Mesh = 1 << 4,
        AllGraphics = Vertex | Fragment | Task | Mesh,
        All = Vertex | Fragment | Compute | Task | Mesh,
    }

    public enum ResourceState : byte
    {
        Undefined = 0,
        General,
        ShaderRead,
        ShaderWrite,
        ColorAttachment,
        DepthAttachment,
        TransferSrc,
        TransferDst,
        Present,
        DepthRead,
    }

    [Flags]
    public enum PipelineStageMask : uint
    {
        None = 0,
        TopOfPipe = 1 << 0,
        DrawIndirect = 1 << 1,
        VertexInput = 1 << 2,
        VertexShader = 1 << 3,
        FragmentShader = 1 << 4,
        ColorAttachmentOutput = 1 << 5,
        ComputeShader = 1 << 6,
        Transfer = 1 << 7,
        EarlyFragmentTests = 1 << 8,
        LateFragmentTests = 1 << 9,
        AllGraphics = 1 << 10,
        AllCommands = 1 << 11,
    }

    public enum LoadOp : byte { Load = 0, Clear = 1, DontCare = 2 }
    public enum StoreOp : byte { Store = 0, DontCare = 1 }

    public enum IndexType : byte { UInt16 = 0, UInt32 = 1 }

    public enum CullMode : byte { None = 0, Front = 1, Back = 2, FrontAndBack = 3 }

    public enum PrimitiveTopology : byte
    {
        TriangleList = 0,
        TriangleStrip = 1,
        LineList = 2,
        PointList = 3,
    }

    public enum PipelineBindPoint : byte { Graphics = 0, Compute = 1 }

    public enum DescriptorType : byte
    {
        UniformBuffer = 0,
        StorageBuffer = 1,
        SampledImage = 2,
        StorageImage = 3,
        Sampler = 4,
        CombinedImageSampler = 5,
    }

    public enum FilterMode : byte { Nearest = 0, Linear = 1 }
    public enum AddressMode : byte { Repeat = 0, ClampToEdge = 1, ClampToBorder = 2, MirroredRepeat = 3 }
    public enum CompareOp : byte { Never = 0, Less = 1, Equal = 2, LessOrEqual = 3, Greater = 4, Always = 7 }

    [Flags]
    public enum DynamicStateFlags : uint
    {
        None = 0,
        Viewport = 1 << 0,
        Scissor = 1 << 1,
        DepthTest = 1 << 2,
        DepthWrite = 1 << 3,
        CullMode = 1 << 4,
    }

    // --- Descriptors / resource descs ---

    [StructLayout(LayoutKind.Sequential)]
    public struct BufferDesc
    {
        public ulong SizeBytes;
        public GPUBufferUsageFlags Usage;
        public GPUMemoryUsage Memory;
        /// <summary>Optional trace / debug label (not a Vulkan object name). Managed string — not blittable.</summary>
        public string? DebugName;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct TextureDesc
    {
        public uint Width;
        public uint Height;
        public uint Depth;
        public uint MipLevels;
        public uint ArrayLayers;
        public GPUFormat Format;
        public TextureUsage Usage;
        public TextureDimension Dimension;
        /// <summary>Rasterization / image sample count (1 = no MSAA). Vulkan GUI MSAA targets use 2/4/8.</summary>
        public int SampleCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct TextureViewDesc
    {
        public GPUFormat Format;
        public uint BaseMipLevel;
        public uint MipCount;
        public uint BaseArrayLayer;
        public uint LayerCount;
        public bool DepthAspect;
        /// <summary>When true, create a UAV (storage image) instead of an SRV.</summary>
        public bool AsStorage;
        /// <summary>
        /// When true on a Cube resource, create a TEXTURE2DARRAY SRV (6 faces × mips)
        /// instead of TEXTURECUBE. Needed for reliable SampleLevel LOD on DX12 (cube
        /// SampleLevel often sticks at mip0).
        /// </summary>
        public bool AsTexture2DArray;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SamplerDesc
    {
        public FilterMode MagFilter;
        public FilterMode MinFilter;
        public FilterMode MipFilter;
        public AddressMode AddressU;
        public AddressMode AddressV;
        public AddressMode AddressW;
        public float MaxAnisotropy;
        public bool CompareEnable;
        public CompareOp CompareOp;
        public float MinLod;
        public float MaxLod;

        public static SamplerDesc LinearRepeat => new SamplerDesc
        {
            MagFilter = FilterMode.Linear,
            MinFilter = FilterMode.Linear,
            MipFilter = FilterMode.Linear,
            AddressU = AddressMode.Repeat,
            AddressV = AddressMode.Repeat,
            AddressW = AddressMode.Repeat,
            MaxAnisotropy = 1f,
            MaxLod = 16f,
        };

        public static SamplerDesc LinearClamp => new SamplerDesc
        {
            MagFilter = FilterMode.Linear,
            MinFilter = FilterMode.Linear,
            MipFilter = FilterMode.Linear,
            AddressU = AddressMode.ClampToEdge,
            AddressV = AddressMode.ClampToEdge,
            AddressW = AddressMode.ClampToEdge,
            MaxAnisotropy = 1f,
            MaxLod = 16f,
        };

        public static SamplerDesc NearestClamp => new SamplerDesc
        {
            MagFilter = FilterMode.Nearest,
            MinFilter = FilterMode.Nearest,
            MipFilter = FilterMode.Nearest,
            AddressU = AddressMode.ClampToEdge,
            AddressV = AddressMode.ClampToEdge,
            AddressW = AddressMode.ClampToEdge,
            MaxAnisotropy = 1f,
            MaxLod = 16f,
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FenceDesc
    {
        public bool Signaled;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ClearValue
    {
        public float R, G, B, A;
        public float Depth;
        public uint Stencil;

        public static ClearValue Color(float r, float g, float b, float a)
            => new ClearValue { R = r, G = g, B = b, A = a };

        public static ClearValue DepthStencil(float depth, uint stencil = 0)
            => new ClearValue { Depth = depth, Stencil = stencil };
    }

    public struct RenderAttachment
    {
        public TextureView? View;
        /// <summary>Transitional non-owning native view handle when no HAL TextureView exists yet.</summary>
        public nint ViewHandle;
        public ResourceState State;
        public LoadOp Load;
        public StoreOp Store;
        public ClearValue Clear;
    }

    public struct RenderPassDesc
    {
        public RenderAttachment[]? Colors;
        public RenderAttachment? Depth;
        public uint Width;
        public uint Height;
        public uint LayerCount;
        /// <summary>Optional fragment shading rate attachment (VRS). Zero when unused.</summary>
        public nint ShadingRateViewHandle;
        public ResourceState ShadingRateState;
        public uint ShadingRateTexelWidth;
        public uint ShadingRateTexelHeight;
    }

    public struct Barrier
    {
        public GPUBuffer? Buffer;
        public Texture? Texture;
        public ResourceState Before;
        public ResourceState After;
        public uint BaseMipLevel;
        public uint MipCount;
        public PipelineStageMask SrcStages;
        public PipelineStageMask DstStages;
    }

    public struct SubmitWait
    {
        public TimelineSemaphore? Timeline;
        public ulong Value;
        public PipelineStageMask WaitStages;
    }

    public struct SubmitSignal
    {
        public TimelineSemaphore? Timeline;
        public ulong Value;
    }

    public struct SubmitInfo
    {
        public CommandBuffer CommandBuffer;
        public QueueKind Queue;
        public Fence? CpuFence;
        public SubmitWait[]? Waits;
        public SubmitSignal[]? Signals;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PushConstantRangeDesc
    {
        public ShaderStage Stages;
        public uint Offset;
        public uint Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct VertexAttributeDesc
    {
        public uint Location;
        public uint Binding;
        public GPUFormat Format;
        public uint Offset;
        /// <summary>HLSL semantic name (e.g. POSITION, TEXCOORD). Null → ATTR{Location}.</summary>
        public string? SemanticName;
        /// <summary>HLSL semantic index (TEXCOORD1 → name TEXCOORD, index 1).</summary>
        public uint SemanticIndex;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct VertexBindingDesc
    {
        public uint Binding;
        public uint Stride;
        public bool PerInstance;
    }

    public struct VertexLayout
    {
        public VertexBindingDesc[]? Bindings;
        public VertexAttributeDesc[]? Attributes;
    }

    public enum BlendFactor : byte
    {
        Zero = 0,
        One = 1,
        SrcAlpha = 2,
        OneMinusSrcAlpha = 3,
        DstAlpha = 4,
        OneMinusDstAlpha = 5,
        SrcColor = 6,
        OneMinusSrcColor = 7,
        DstColor = 8,
        OneMinusDstColor = 9,
    }

    public enum BlendOp : byte { Add = 0, Subtract = 1, ReverseSubtract = 2, Min = 3, Max = 4 }

    public enum PolygonMode : byte { Fill = 0, Line = 1, Point = 2 }

    public enum FrontFace : byte { CounterClockwise = 0, Clockwise = 1 }

    public struct BlendState
    {
        public bool Enable;
        public bool WriteR, WriteG, WriteB, WriteA;
        public BlendFactor SrcColor;
        public BlendFactor DstColor;
        public BlendOp ColorOp;
        public BlendFactor SrcAlpha;
        public BlendFactor DstAlpha;
        public BlendOp AlphaOp;

        public static BlendState Opaque => new BlendState
        {
            Enable = false,
            WriteR = true, WriteG = true, WriteB = true, WriteA = true,
            SrcColor = BlendFactor.One, DstColor = BlendFactor.Zero, ColorOp = BlendOp.Add,
            SrcAlpha = BlendFactor.One, DstAlpha = BlendFactor.Zero, AlphaOp = BlendOp.Add
        };

        public static BlendState Alpha => new BlendState
        {
            Enable = true,
            WriteR = true, WriteG = true, WriteB = true, WriteA = true,
            SrcColor = BlendFactor.SrcAlpha, DstColor = BlendFactor.OneMinusSrcAlpha, ColorOp = BlendOp.Add,
            SrcAlpha = BlendFactor.One, DstAlpha = BlendFactor.OneMinusSrcAlpha, AlphaOp = BlendOp.Add
        };

        /// <summary>
        /// Premultiplied alpha: shader must output <c>rgb * a</c>. Prefer this for soft masks —
        /// avoids dark fringes if RGB is already scaled by alpha.
        /// </summary>
        public static BlendState PremultipliedAlpha => new BlendState
        {
            Enable = true,
            WriteR = true, WriteG = true, WriteB = true, WriteA = true,
            SrcColor = BlendFactor.One, DstColor = BlendFactor.OneMinusSrcAlpha, ColorOp = BlendOp.Add,
            SrcAlpha = BlendFactor.One, DstAlpha = BlendFactor.OneMinusSrcAlpha, AlphaOp = BlendOp.Add
        };

        public static BlendState Additive => new BlendState
        {
            Enable = true,
            WriteR = true, WriteG = true, WriteB = true, WriteA = true,
            SrcColor = BlendFactor.One, DstColor = BlendFactor.One, ColorOp = BlendOp.Add,
            SrcAlpha = BlendFactor.One, DstAlpha = BlendFactor.Zero, AlphaOp = BlendOp.Add
        };
    }

    public struct GraphicsPipelineDesc
    {
        public ShaderModule? VS;
        public ShaderModule? FS;
        /// <summary>Optional task shader (mesh pipeline). When set with <see cref="MS"/>, VS is unused.</summary>
        public ShaderModule? TS;
        /// <summary>Optional mesh shader. When set, VS/vertex input are unused.</summary>
        public ShaderModule? MS;
        public DescriptorSetLayout[]? SetLayouts;
        public PushConstantRangeDesc[]? PushConstants;
        public VertexLayout VertexLayout;
        public GPUFormat[]? ColorFormats;
        public GPUFormat DepthFormat;
        public bool HasDepth;
        /// <summary>Single blend applied to every color attachment when <see cref="ColorBlends"/> is null.</summary>
        public BlendState Blend;
        /// <summary>Optional per-attachment blend state (length should match ColorFormats).</summary>
        public BlendState[]? ColorBlends;
        public CullMode Cull;
        public CompareOp DepthCompare;
        public bool DepthTest;
        public bool DepthWrite;
        /// <summary>
        /// When true, disable viewport depth clipping (needed for skybox cubes that force z=w).
        /// </summary>
        public bool DisableDepthClip;
        public DynamicStateFlags Dynamic;
        public PrimitiveTopology Topology;
        public PolygonMode PolygonMode;
        public FrontFace FrontFace;
        public bool DepthBiasEnable;
        public float DepthBiasConstant;
        public float DepthBiasSlope;
        public float DepthBiasClamp;
        /// <summary>When true, root signature allows SM6.6 ResourceDescriptorHeap indexing.</summary>
        public bool BindlessHeapIndexing;
        /// <summary>
        /// When true with <see cref="BindlessHeapIndexing"/>, static samplers are Wrap+16× aniso
        /// (material vis-resolve). When false, bindless pipelines keep Clamp+linear — required for
        /// lighting so the BRDF LUT does not wrap at NdotV≈1 (Vulkan uses Clamp for the LUT).
        /// </summary>
        public bool BindlessWrapAnisoSamplers;
        /// <summary>Rasterization sample count (1 = no MSAA). Must match the bound attachments.</summary>
        public int SampleCount;
    }

    public struct ComputePipelineDesc
    {
        public ShaderModule? CS;
        public DescriptorSetLayout[]? SetLayouts;
        public PushConstantRangeDesc[]? PushConstants;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DescriptorBinding
    {
        public uint Binding;
        public DescriptorType Type;
        public uint Count;
        public ShaderStage Stages;
        /// <summary>
        /// When <see cref="Type"/> is <see cref="DescriptorType.StorageBuffer"/>, true maps to a
        /// DX12 UAV (RWStructuredBuffer / uN). False maps to a structured SRV (tN).
        /// Ignored on Vulkan (storage buffers are unified).
        /// </summary>
        public bool Writable;
    }

    public struct DescriptorSetLayoutDesc
    {
        public DescriptorBinding[]? Bindings;
        public bool UpdateAfterBind;
    }

    public struct DescriptorWrite
    {
        public uint Binding;
        public uint ArrayElement;
        public DescriptorType Type;
        public GPUBuffer? Buffer;
        public ulong BufferOffset;
        public ulong BufferRange;
        /// <summary>Structured buffer element stride in bytes (0 = raw byte-address view).</summary>
        public uint StructureStride;
        /// <summary>When true with StorageBuffer, create a UAV instead of an SRV.</summary>
        public bool Writable;
        /// <summary>Backend-native buffer for legacy resources awaiting HAL ownership.</summary>
        public nint BufferHandle;
        public TextureView? ImageView;
        public Sampler? Sampler;
        /// <summary>Backend-native image view for legacy resources awaiting HAL ownership.</summary>
        public nint ImageViewHandle;
        /// <summary>Backend-native sampler for legacy resources awaiting HAL ownership.</summary>
        public nint SamplerHandle;
        public ResourceState ImageState;
    }

    public struct DescriptorPoolSize
    {
        public DescriptorType Type;
        public uint Count;
    }

    public struct DescriptorPoolDesc
    {
        public uint MaxSets;
        public DescriptorPoolSize[]? PoolSizes;
        public bool FreeIndividualSets;
        public bool UpdateAfterBind;
    }

    public struct GraphicsDeviceCaps
    {
        public bool AsyncCompute;
        public bool RayTracing;
        public bool MeshShaders;
        public bool ExtendedDynamicState;
        public bool VariableRateShading;
        public bool TimelineSemaphores;
        public bool PushDescriptors;
        public bool ShaderDeviceAddress;
    }
}
