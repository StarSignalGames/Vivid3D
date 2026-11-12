#version 450
#extension GL_EXT_buffer_reference : require
#extension GL_EXT_buffer_reference2 : require
#extension GL_EXT_scalar_block_layout : require
#extension GL_EXT_shader_explicit_arithmetic_types_int64 : require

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
} push;

void main() {
    VertexBuffer vBuf = VertexBuffer(push.vertexAddress);
    vec3 pos = vBuf[gl_VertexIndex].pos;
    vUV = vBuf[gl_VertexIndex].uv;

    vec4 worldPos = push.model * vec4(pos, 1.0);
    vWorldPos = worldPos.xyz;
    // OpenTK uploads view/proj separately — use proj * view (same as shadow_bf.vert / point cubemaps)
    gl_Position = push.proj * push.view * worldPos;
}
