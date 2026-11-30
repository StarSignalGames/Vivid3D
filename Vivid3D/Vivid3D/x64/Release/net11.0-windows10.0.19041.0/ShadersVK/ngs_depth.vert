#version 450
#extension GL_EXT_buffer_reference : require
#extension GL_EXT_buffer_reference2 : require
#extension GL_EXT_scalar_block_layout : require
#extension GL_EXT_shader_explicit_arithmetic_types_int64 : require

// NGS caster depth pass. Push layout == VulkanRasterManager.ShadowPushConstants.
// Depth is hardware depth (no gl_FragDepth) so early-Z stays on; bias comes from the
// pipeline's slope-scaled depth bias and the receiver-side normal offset.

layout(location = 0) out vec2 vUV;

layout(buffer_reference, scalar) readonly buffer VertexBuffer {
    vec3 pos;
    uint packedNormal;
    vec2 uv;
    uint packedTangent;
    uint packedColor;
    ivec4 boneIndices;
    vec4 boneWeights;
};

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

void main() {
    VertexBuffer vBuf = VertexBuffer(push.vertexAddress);
    vec3 pos = vBuf[gl_VertexIndex].pos;
    vUV = vBuf[gl_VertexIndex].uv;
    vec4 clip = push.proj * push.view * (push.model * vec4(pos, 1.0));
    // Directional (orthographic, w == 1): pancake casters that lie sunward of the near plane
    // onto it so they still occlude. Keeps the cascade depth range tight (precision) without
    // losing tall or high casters.
    if (push.lightType == 1)
        clip.z = max(clip.z, 0.0);
    gl_Position = clip;
}
