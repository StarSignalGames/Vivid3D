#version 450
#extension GL_EXT_nonuniform_qualifier : require
#extension GL_EXT_buffer_reference : require
#extension GL_EXT_buffer_reference2 : require
#extension GL_EXT_scalar_block_layout : require
#extension GL_EXT_shader_explicit_arithmetic_types_int64 : require

layout(location = 0) out vec3 vWorldPos;
layout(location = 1) out vec2 vUV;
layout(location = 2) out vec3 vNormal;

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
    vec4 camWater;     // xyz camera, w waterY
    vec4 albedo;       // rgb * tint, a unused
    uint64_t vertexAddress;
    int albedoMapIdx;
    int lightIndex;    // -1 = ambient pass
    int clipMode;      // 0 reflect keep above, 1 refract keep below
    int passMode;      // 0 ambient, 1 additive light
} push;

vec3 UnpackNormal(uint packed)
{
    float x = float(packed & 1023u) / 1023.0;
    float y = float((packed >> 10u) & 1023u) / 1023.0;
    float z = float((packed >> 20u) & 1023u) / 1023.0;
    return normalize(vec3(x, y, z) * 2.0 - 1.0);
}

void main() {
    VertexBuffer vBuf = VertexBuffer(push.vertexAddress);
    vec3 pos = vBuf[gl_VertexIndex].pos;
    vUV = vBuf[gl_VertexIndex].uv;
    vec4 worldPos = push.model * vec4(pos, 1.0);
    vWorldPos = worldPos.xyz;
    vec3 n = UnpackNormal(vBuf[gl_VertexIndex].packedNormal);
    vNormal = normalize(mat3(push.model) * n);
    gl_Position = push.proj * push.view * worldPos;
}
