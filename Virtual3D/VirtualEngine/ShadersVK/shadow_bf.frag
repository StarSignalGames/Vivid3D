#version 450
#extension GL_EXT_nonuniform_qualifier : require
#extension GL_EXT_shader_explicit_arithmetic_types_int64 : require

layout(location = 0) in vec3 vWorldPos;
layout(location = 1) in vec2 vUV;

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
    if (push.albedoMapIdx >= 0) {
        alpha *= texture(uTextures[nonuniformEXT(push.albedoMapIdx)], vUV).a;
    }

    // Skeletal shadow casters often fail alpha cutout (bad/placeholder albedo alpha).
    // Depth-only pass — skip cutout so animated meshes cast shadows.
    // if (alpha < 0.1) discard;

    if (push.lightType == 0) {
        float distance = length(vWorldPos - push.lightPos);
        float normalized = distance / push.farPlane;
        gl_FragDepth = min(normalized, 1.0);
    } else {
        vec4 clip = push.proj * push.view * vec4(vWorldPos, 1.0);
        float depth = clip.z / max(clip.w, 0.00001);
        float slope = max(abs(dFdx(depth)), abs(dFdy(depth)));
        gl_FragDepth = min(depth + slope + 2e-5, 1.0);
    }
}
