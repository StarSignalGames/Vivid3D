#version 450
#extension GL_EXT_buffer_reference : require
#extension GL_EXT_buffer_reference2 : require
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
    vec4 albedoColor;   // 0
    vec3 emissiveColor; // 16
    float metallic;     // 28
    float roughness;    // 32
    float ao;           // 36
    float heightScale;  // 40
    int albedoMapIdx;   // 44
    int normalMapIdx;   // 48
    int metallicMapIdx; // 52
    int roughnessMapIdx;// 56
    int aoMapIdx;       // 60
    int flags;          // 64
    int emissiveMapIdx; // 68
    int heightMapIdx;   // 72
    int lightmapMapIdx; // 76
};

layout(std430, set = 0, binding = 3) readonly buffer InstanceDataBuffer { InstanceData instances[]; };
layout(std430, set = 0, binding = 4) readonly buffer MaterialBuffer { MaterialData materials[]; };

layout(set = 1, binding = 0) uniform sampler2D uTextures[1024];

layout(location = 0) flat in uint vInstanceID;
layout(location = 1) in vec2 vUV;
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

    // Skip alpha cutout for skeletal meshes — skinned UVs/materials often fail the
    // visibility alpha test (e.g. placeholder 16x16 textures), which drops all geometry.
    bool isSkeletal = (instance.flags & 1u) != 0u;
    if (!isSkeletal && alpha < 0.5) discard;

    uint clusterTag = vInstanceID & 0x40000000u;
    outVisibility = uvec2(clusterTag | (instIdx + 1u), uint(gl_PrimitiveID));
}
