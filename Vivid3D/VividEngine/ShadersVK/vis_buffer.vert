#version 450
#extension GL_EXT_buffer_reference : require
#extension GL_EXT_buffer_reference2 : require
#extension GL_EXT_scalar_block_layout : require
#extension GL_EXT_shader_explicit_arithmetic_types_int64 : require

// Play visibility path: frag only needs instance ID, UV, and optional clip plane.
// Attribute/debug paths that need full varyings use a separate VS if reintroduced.

// Hardware Instancing Attributes (Binding 1)
layout(location = 1) in mat4 aModel;
layout(location = 5) in uint aInstanceID;

layout(buffer_reference, scalar) readonly buffer VertexBuffer {
    vec3 pos;
    uint packedNormal;
    vec2 uv;
    uint packedTangent;
    uint packedColor;
    ivec4 boneIndices;
    vec4 boneWeights;
};

struct InstanceData {
    mat4 model;
    mat4 normalMatrix;
    mat4 prevModel;
    uint meshIndex;
    uint materialIndex;
    uint64_t vertexAddress;
    uint64_t prevVertexAddress;
    uint64_t flags; 
};

layout(std430, set = 0, binding = 3) readonly buffer InstanceDataBuffer { InstanceData instances[]; };

layout(push_constant) uniform Constants {
    mat4 uViewProj;
    mat4 uView;
    mat4 uPrevViewProj;
    vec4 uClipPlane; // xyz=0 disables
} push;

layout(location = 0) flat out uint vInstanceID;
layout(location = 1) out vec2 vUV;
layout(location = 2) flat out uint vMaterialIndex;
layout(location = 3) flat out uint vSkeletal;
layout(location = 8) out float vPlaneClip;

void main() {
    vInstanceID = aInstanceID;

    uint instIdx = aInstanceID & 0xFFFFFu;
    InstanceData instance = instances[instIdx];
    // Per-instance values the fragment stage needs. Passing them here means the per-pixel stage does not read the
    // whole instance record again (the record is ~224 bytes; per-pixel reads are the expensive part).
    vMaterialIndex = instance.materialIndex;
    vSkeletal = uint(instance.flags & 1ul);

    VertexBuffer vBuf = VertexBuffer(instance.vertexAddress);
    vec3 pos = vBuf[gl_VertexIndex].pos;
    vUV = vBuf[gl_VertexIndex].uv;

    // aModel is the world model matrix (CulledInstanceData.ModelView = Model on every vis draw path), bound per instance.
    // Using it avoids a 64-byte SSBO matrix read per vertex.
    vec4 worldPos = aModel * vec4(pos, 1.0);
    gl_Position = push.uViewProj * worldPos;
    vPlaneClip = dot(push.uClipPlane.xyz, push.uClipPlane.xyz) > 1e-8
        ? dot(worldPos, push.uClipPlane)
        : 1.0;
}
