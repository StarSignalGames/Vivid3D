#version 450
#extension GL_EXT_buffer_reference : require
#extension GL_EXT_buffer_reference2 : require
#extension GL_EXT_scalar_block_layout : require
#extension GL_EXT_shader_explicit_arithmetic_types_int64 : require

layout(location = 1) in mat4 aModel;
layout(location = 5) in uint aInstanceID;

layout(buffer_reference, scalar) readonly buffer VertexBuffer {
    vec3 pos;
    uint packedNormal;
    vec2 uv;
    uint packedTangent;
    uint packedColor;
    ivec4 boneIndices;
    vec4 boneWeights;
};

struct InstanceData {
    mat4 model;
    mat4 normalMatrix;
    mat4 prevModel;
    uint meshIndex;
    uint materialIndex;
    uint64_t vertexAddress;
    uint64_t prevVertexAddress;
    uint64_t padding0;
};

layout(std430, set = 0, binding = 3) readonly buffer InstanceDataBuffer { InstanceData instances[]; };

layout(push_constant) uniform Constants {
    mat4 uViewProj;
    mat4 uView;
} push;

layout(location = 0) flat out uint vInstanceID;
layout(location = 1) out vec2 vUV;
layout(location = 2) out float vViewDepth;

void main() {
    vInstanceID = aInstanceID;

    uint instIdx = aInstanceID & 0xFFFFFu;
    InstanceData instance = instances[instIdx];

    VertexBuffer vBuf = VertexBuffer(instance.vertexAddress);
    vec3 pos = vBuf[gl_VertexIndex].pos;
    vUV = vBuf[gl_VertexIndex].uv;

    vec4 worldPos = instance.model * vec4(pos, 1.0);
    vViewDepth = abs((push.uView * worldPos).z);
    gl_Position = push.uViewProj * worldPos;
}
