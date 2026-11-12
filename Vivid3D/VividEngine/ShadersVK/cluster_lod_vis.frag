#version 450
#extension GL_EXT_buffer_reference : require
#extension GL_EXT_buffer_reference2 : require
#extension GL_EXT_scalar_block_layout : require
#extension GL_EXT_nonuniform_qualifier : require
#extension GL_EXT_shader_explicit_arithmetic_types_int64 : require

// Mesh-shader vis only. The hardware vis shader cannot take this extra input.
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

layout(std430, set = 0, binding = 3) readonly buffer InstanceDataBuffer { InstanceData instances[]; };
layout(std430, set = 0, binding = 4) readonly buffer MaterialBuffer { MaterialData materials[]; };

layout(set = 1, binding = 0) uniform sampler2D uTextures[1024];

layout(location = 0) flat in uint vInstanceID;
layout(location = 1) in vec2 vUV;
layout(location = 2) flat in uint vClusterIndex;
layout(location = 8) in float vPlaneClip;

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

    uint clusterTag = vInstanceID & 0x40000000u;
    uint localTri = uint(gl_PrimitiveID) & 255u;
    outVisibility = uvec2(clusterTag | (instIdx + 1u), (vClusterIndex << 8u) | localTri);
}
