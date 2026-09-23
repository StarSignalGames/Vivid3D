#version 450
#extension GL_EXT_buffer_reference : require
#extension GL_EXT_buffer_reference2 : require
#extension GL_EXT_scalar_block_layout : require
#extension GL_EXT_shader_explicit_arithmetic_types_int64 : require

// Hardware Instancing Attributes (Binding 1)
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
    uint64_t flags; 
};

layout(std430, set = 0, binding = 3) readonly buffer InstanceDataBuffer { InstanceData instances[]; };

layout(push_constant) uniform Constants {
    mat4 uViewProj;
    mat4 uView;
    mat4 uPrevViewProj;
    vec4 uClipPlane; // xyz=0 disables
} push;

layout(location = 0) flat out uint vInstanceID;
layout(location = 1) out vec2 vUV;
layout(location = 2) out vec3 vViewNormal;
layout(location = 3) out vec3 vViewTangent;
layout(location = 4) out vec3 vViewPos;
layout(location = 5) out vec4 vCurrClip;
layout(location = 6) out vec4 vPrevClip;
layout(location = 7) out vec2 vLightmapUV;
layout(location = 8) out float vPlaneClip;

vec3 DecodePackedVec(uint packed) {
    return vec3(float(packed & 1023u), float((packed >> 10u) & 1023u), float((packed >> 20u) & 1023u)) / 1023.0 * 2.0 - 1.0;
}

void main() {
    vInstanceID = aInstanceID;
    
    uint instIdx = aInstanceID & 0xFFFFFu;
    InstanceData instance = instances[instIdx];
    
    VertexBuffer vBuf = VertexBuffer(instance.vertexAddress);
    vec3 pos = vBuf[gl_VertexIndex].pos;
    vUV = vBuf[gl_VertexIndex].uv;
    vLightmapUV = vBuf[gl_VertexIndex].boneWeights.xy;

    vec4 worldPos = instance.model * vec4(pos, 1.0);
    gl_Position = push.uViewProj * worldPos;
    vViewPos = (push.uView * worldPos).xyz;
    vCurrClip = push.uViewProj * worldPos;
    vPrevClip = push.uPrevViewProj * (instance.prevModel * vec4(pos, 1.0));
    vPlaneClip = dot(push.uClipPlane.xyz, push.uClipPlane.xyz) > 1e-8
        ? dot(worldPos, push.uClipPlane)
        : 1.0;

    vec3 modelNormal = DecodePackedVec(vBuf[gl_VertexIndex].packedNormal);
    vec3 modelTangent = DecodePackedVec(vBuf[gl_VertexIndex].packedTangent);
    mat3 normalMat = mat3(push.uView) * mat3(instance.normalMatrix);
    vViewNormal = normalize(normalMat * modelNormal);
    vViewTangent = normalize(normalMat * modelTangent);
}
