#version 450
#extension GL_EXT_buffer_reference : require
#extension GL_EXT_scalar_block_layout : require
#extension GL_EXT_nonuniform_qualifier : require
#extension GL_EXT_shader_explicit_arithmetic_types_int64 : require

layout(location = 0) out uvec2 outVisibility;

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

struct MaterialData {
    vec4 albedoColor;
    vec3 emissiveColor;
    float metallic;
    float roughness;
    float ao;
    float heightScale;
    int albedoMapIdx;
    int normalMapIdx;
    int metallicMapIdx;
    int roughnessMapIdx;
    int aoMapIdx;
    int flags;
    int emissiveMapIdx;
    int heightMapIdx;
    int lightmapMapIdx;
};

struct IndexedDraw {
    uint indexCount;
    uint instanceCount;
    uint firstIndex;
    int vertexOffset;
    uint firstInstance;
};

struct HwIndirect {
    uint vertexCount;
    uint instanceCount;
    uint firstVertex;
    uint firstInstance;
    uint dispatchX;
    uint dispatchY;
    uint dispatchZ;
    uint clusterCount;
    uint expandCursor;
    uint drawCount;
    uint fluxWins;
    uint jobCount;
    uint jobTris[256];
    uint jobBase[256];
    uint jobCursor[256];
    IndexedDraw draws[256];
    uint jobOfInst[4096];
};

layout(std430, set = 0, binding = 3) readonly buffer InstanceDataBuffer { InstanceData instances[]; };
layout(std430, set = 0, binding = 4) readonly buffer MaterialBuffer { MaterialData materials[]; };
layout(set = 1, binding = 0) uniform sampler2D uTextures[1024];

layout(std430, set = 2, binding = 8) readonly buffer Indices { uint indices[]; };
layout(std430, set = 2, binding = 9) readonly buffer Hw { HwIndirect hw; };

layout(location = 0) flat in uint vInstanceID;
layout(location = 1) in vec2 vUV;
layout(location = 8) in float vPlaneClip;

const uint VisBase = 6000000u;

void main() {
    if (vPlaneClip < 0.0)
        discard;

    uint instIdx = vInstanceID & 0xFFFFFu;
    InstanceData instance = instances[instIdx];
    MaterialData mat = materials[instance.materialIndex];

    float alpha = mat.albedoColor.a;
    if (mat.albedoMapIdx >= 0) {
        alpha *= texture(uTextures[nonuniformEXT(mat.albedoMapIdx)], vUV).a;
        ivec2 texSize = textureSize(uTextures[nonuniformEXT(mat.albedoMapIdx)], 0);
        vec2 dx = dFdx(vUV) * vec2(texSize);
        vec2 dy = dFdy(vUV) * vec2(texSize);
        float maxD = max(dot(dx, dx), dot(dy, dy));
        float lod = max(0.0, 0.5 * log2(maxD));
        alpha = clamp(alpha * (1.0 + lod * 0.75), 0.0, 1.0);
    }

    bool isSkeletal = (instance.flags & 1u) != 0u;
    if (!isSkeletal && alpha < 0.5) discard;

    uint job = hw.jobOfInst[instIdx];
    uint packed = indices[VisBase + hw.jobBase[job] + uint(gl_PrimitiveID)];
    uint clusterTag = vInstanceID & 0x40000000u;
    outVisibility = uvec2(clusterTag | (instIdx + 1u), packed);
}
