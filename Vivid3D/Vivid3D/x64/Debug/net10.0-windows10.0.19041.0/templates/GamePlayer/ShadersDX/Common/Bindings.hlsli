// Bindings.hlsli
//
// Shared struct layouts + bindless vertex-pulling helper for the deferred/vis-buffer
// pipeline (ported from the `InstanceData` / `MaterialData` / `MeshData` / buffer_reference
// `VertexBuffer` declarations repeated across vis_buffer.vert, vis_buffer.frag,
// vis_resolve.frag, instance_cull.comp in ShadersVK). Field order matches the GLSL source
// exactly in every struct below - see Common/PortingNotes.hlsli for the full conversion
// rationale (register/space mapping, bindless vertex addressing, matrix convention, etc).
//
// Register convention quick reference (full detail in PortingNotes.hlsli):
//   space S      <- Vulkan `set = S` (space0 omitted when S == 0)
//   tN / uN / sN <- Vulkan `binding = N` (SRV / UAV / sampler respectively)
//   b0           <- push constants (always, no Vulkan set/binding)

#ifndef VE_BINDINGS_HLSLI
#define VE_BINDINGS_HLSLI

// Matches the GLSL `buffer_reference` VertexBuffer struct (vis_buffer.vert / vis_resolve.frag
// / shadow_bf.vert / shadow_bf_2d.vert). Field order preserved exactly.
struct VertexData
{
    float3 pos;
    uint   packedNormal;
    float2 uv;
    uint   packedTangent;
    uint   packedColor;
    int4   boneIndices;
    float4 boneWeights;
};

// Replaces the Vulkan GPU-virtual-address `buffer_reference` dereference
// (`VertexBuffer(instance.vertexAddress)[index]`) with SM6.6 bindless descriptor-heap
// indexing. Compile shaders that call this as vs/ps/cs_6_6 (or higher). The CPU side
// writes the vertex StructuredBuffer's descriptor heap index into the low 32 bits of
// the same 64-bit field used for the Vulkan GPU VA (see Common/PortingNotes.hlsli).
StructuredBuffer<VertexData> LoadVertexBuffer(uint64_t vertexAddress)
{
    uint heapIndex = (uint)vertexAddress;
    return ResourceDescriptorHeap[NonUniformResourceIndex(heapIndex)];
}

// Matches GLSL InstanceData (vis_buffer.vert/.frag, vis_resolve.frag). instance_cull.comp
// declares the same 96-byte layout but names the trailing uint64 field `padding0` since it
// never reads it there - the byte layout is identical either way.
struct InstanceData
{
    float4x4 model;
    float4x4 normalMatrix;
    float4x4 prevModel;
    uint     meshIndex;
    uint     materialIndex;
    uint64_t vertexAddress;
    uint64_t prevVertexAddress;
    uint64_t flags;
};

// Matches GLSL MaterialData (vis_buffer.frag, vis_resolve.frag). Byte offsets from the
// source are kept as trailing comments for reference; field order is unchanged.
struct MaterialData
{
    float4 albedoColor;    // 0
    float3 emissiveColor;  // 16
    float  metallic;       // 28
    float  roughness;      // 32
    float  ao;              // 36
    float  heightScale;     // 40
    int    albedoMapIdx;    // 44
    int    normalMapIdx;    // 48
    int    metallicMapIdx;  // 52
    int    roughnessMapIdx; // 56
    int    aoMapIdx;         // 60
    int    flags;            // 64
    int    emissiveMapIdx;   // 68
    int    heightMapIdx;     // 72
    int    lightmapMapIdx;   // 76
};

// Matches GLSL MeshData (vis_resolve.frag).
struct MeshData
{
    uint vertexOffset;
    uint indexOffset;
    uint padding1;
    uint padding2;
};

#endif // VE_BINDINGS_HLSLI
