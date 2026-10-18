#version 450
#extension GL_EXT_buffer_reference : require
#extension GL_EXT_buffer_reference2 : require
#extension GL_EXT_scalar_block_layout : require
#extension GL_EXT_nonuniform_qualifier : require
#extension GL_EXT_shader_explicit_arithmetic_types_int64 : require

layout(location = 0) out uvec2 outVisibility;
layout(location = 1) out vec2 outAttrUV;
layout(location = 2) out vec4 outAttrNormal;
layout(location = 3) out vec4 outAttrTangent;
layout(location = 4) out float outAttrLinearDepth;
layout(location = 5) out vec2 outAttrVelocity;
layout(location = 6) out vec2 outAttrLightmapUV;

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
layout(location = 2) in vec3 vViewNormal;
layout(location = 3) in vec3 vViewTangent;
layout(location = 4) in vec3 vViewPos;
layout(location = 5) in vec4 vCurrClip;
layout(location = 6) in vec4 vPrevClip;
layout(location = 7) in vec2 vLightmapUV;

void main() {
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

    outVisibility = uvec2(instIdx + 1u, uint(gl_PrimitiveID));
    outAttrUV = vUV;
    outAttrNormal = vec4(vViewNormal * 0.5 + 0.5, 1.0);
    outAttrTangent = vec4(vViewTangent * 0.5 + 0.5, 1.0);
    outAttrLinearDepth = abs(vViewPos.z);
    outAttrLightmapUV = vLightmapUV;

    // FSR/AMD: MV = prevUV − currUV (same as vis_resolve).
    vec2 vel = vec2(0.0);
    if (vPrevClip.w > 0.0001 && vCurrClip.w > 0.0001) {
        vel = (vPrevClip.xy / vPrevClip.w - vCurrClip.xy / vCurrClip.w) * 0.5;
        vel.y = -vel.y;
    }
    outAttrVelocity = vel;
}
