#version 450
#extension GL_EXT_buffer_reference : require
#extension GL_EXT_buffer_reference2 : require
#extension GL_EXT_scalar_block_layout : require
#extension GL_EXT_shader_explicit_arithmetic_types_int64 : require
#extension GL_ARB_shader_draw_parameters : require

layout(location = 0) out vec3 vWorldPos;
layout(location = 1) out vec2 vUV;

layout(buffer_reference, scalar) readonly buffer VertexBuffer {
    vec3 pos;
    uint packedNormal;
    vec2 uv;
    uint packedTangent;
    uint packedColor;
    ivec4 boneIndices;
    vec4 boneWeights;
};

struct ShadowInstance {
    mat4 model;
    uint64_t vertexAddress;
    int albedoMapIdx;
    int pad;
};

layout(std430, set = 0, binding = 0) readonly buffer ShadowInstances {
    ShadowInstance instances[];
};

layout(push_constant) uniform Constants {
    mat4 view;
    mat4 proj;
    vec3 lightPos;
    float farPlane;
    int lightType;
    float faceX;
    float faceY;
    float faceZ;
} push;

void main() {
    // Draw index, not gl_InstanceIndex. Each indirect command is one caster;
    // gl_InstanceIndex follows firstInstance and was sampling the wrong mesh,
    // so spot maps went noisy and a small camera move reshuffled the pools.
    ShadowInstance inst = instances[gl_DrawIDARB];
    VertexBuffer vBuf = VertexBuffer(inst.vertexAddress);
    vec3 pos = vBuf[gl_VertexIndex].pos;
    vUV = vBuf[gl_VertexIndex].uv;

    vec4 worldPos = inst.model * vec4(pos, 1.0);
    vWorldPos = worldPos.xyz;

    // Preserve the original triangle and let the GPU clip it at the point-face
    // near plane. Per-vertex near-plane projection produced raster coverage
    // that no longer matched vWorldPos, causing giant false shadow wedges.
    gl_Position = push.proj * push.view * worldPos;
}
