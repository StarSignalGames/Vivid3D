#version 450
#extension GL_EXT_buffer_reference : require
#extension GL_EXT_buffer_reference2 : require
#extension GL_EXT_scalar_block_layout : require
#extension GL_EXT_nonuniform_qualifier : require
#extension GL_EXT_shader_explicit_arithmetic_types_int64 : require

layout(location = 0) out uvec2 outVisibility;

struct OdoVisibleClusterInstance {
    mat4 model;
    uint taggedInstanceId;
    float morphFactor;
    uint materialIndex;
    uint clusterIndex;
    mat4 normalMatrix;
    mat4 prevModel;
    uint flags;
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

layout(std430, scalar, set = 0, binding = 0) readonly buffer OdoVisibleClusterBuffer {
    OdoVisibleClusterInstance visibleClusters[];
};
layout(std430, scalar, set = 0, binding = 4) readonly buffer MaterialBuffer { MaterialData materials[]; };

layout(set = 1, binding = 0) uniform sampler2D uTextures[1024];

layout(location = 0) flat in uint vInstanceID;
layout(location = 1) in vec2 vUV;

void main() {
    uint visibleClusterIdx = (vInstanceID & 0x7fffffffu) - 1u;
    OdoVisibleClusterInstance instance = visibleClusters[visibleClusterIdx];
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

    if (alpha < 0.5)
        discard;

    outVisibility = uvec2(vInstanceID, uint(gl_PrimitiveID));
}
