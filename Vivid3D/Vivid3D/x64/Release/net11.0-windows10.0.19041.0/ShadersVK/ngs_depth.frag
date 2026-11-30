#version 450
#extension GL_EXT_nonuniform_qualifier : require
#extension GL_EXT_shader_explicit_arithmetic_types_int64 : require

// NGS caster depth pass: alpha-tested coverage only. No depth write from the shader.

layout(location = 0) in vec2 vUV;

layout(push_constant) uniform Constants {
    mat4 model;
    mat4 view;
    mat4 proj;
    vec3 lightPos;
    float farPlane;
    uint64_t vertexAddress;
    int albedoMapIdx;
    int lightType;
    vec4 albedoColor;
    int vsmTilePass;
    uint vsmVirtTileXY;
    uint vsmVirtualParams;
    int translucentCaster;
} push;

layout(set = 0, binding = 0) uniform sampler2D uTextures[];

void main() {
    float alpha = push.albedoColor.a;
    if (push.albedoMapIdx >= 0)
        alpha *= texture(uTextures[nonuniformEXT(push.albedoMapIdx)], vUV).a;
    // Masked foliage / fences cast their visible coverage only.
    if (alpha < 0.1)
        discard;
}
