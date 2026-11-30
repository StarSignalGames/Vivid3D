#version 450
#extension GL_EXT_buffer_reference : require
#extension GL_EXT_buffer_reference2 : require
#extension GL_EXT_scalar_block_layout : require
#extension GL_EXT_shader_explicit_arithmetic_types_int64 : require

layout(location = 1) in mat4 aModel;
layout(location = 5) in uint aInstanceID;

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

struct OdoClusterData {
    uint firstIndex;
    uint indexCount;
    uint vertexStart;
    uint vertexCount;
    int groupIndex;
    int refinedGroupIndex;
    float padding0;
    float padding1;
    vec4 localSphere;
};

struct OdoClusterVertexData {
    uint sourceVertexIndex;
    vec3 position;
    vec3 morphTargetPosition;
    uint packedNormal;
    vec2 uv;
    uint packedTangent;
    uint packedColor;
    vec2 lightmapUV;
};

layout(std430, scalar, set = 0, binding = 0) readonly buffer OdoVisibleClusterBuffer {
    OdoVisibleClusterInstance visibleClusters[];
};
layout(std430, scalar, set = 0, binding = 5) readonly buffer OdoClusterBuffer {
    OdoClusterData clusters[];
};
layout(std430, scalar, set = 0, binding = 8) readonly buffer OdoClusterVertexBuffer {
    OdoClusterVertexData clusterVertices[];
};

layout(push_constant) uniform Constants {
    mat4 uViewProj;
    mat4 uView;
    mat4 uPrevViewProj;
} push;

layout(location = 0) flat out uint vInstanceID;
layout(location = 1) out vec2 vUV;
layout(location = 2) out vec3 vViewNormal;
layout(location = 3) out vec3 vViewTangent;
layout(location = 4) out vec3 vViewPos;
layout(location = 5) out vec4 vCurrClip;
layout(location = 6) out vec4 vPrevClip;
layout(location = 7) out vec2 vLightmapUV;

vec3 DecodePackedVec(uint packed) {
    return vec3(float(packed & 1023u), float((packed >> 10u) & 1023u), float((packed >> 20u) & 1023u)) / 1023.0 * 2.0 - 1.0;
}

void main() {
    vInstanceID = aInstanceID;

    uint visibleClusterIdx = (aInstanceID & 0x7fffffffu) - 1u;
    OdoVisibleClusterInstance clusterInstance = visibleClusters[visibleClusterIdx];
    OdoClusterData cluster = clusters[clusterInstance.clusterIndex];
    OdoClusterVertexData clusterVertex = clusterVertices[cluster.vertexStart + gl_VertexIndex];

    vec3 pos = mix(clusterVertex.position, clusterVertex.morphTargetPosition, clusterInstance.morphFactor);
    vUV = clusterVertex.uv;
    vLightmapUV = clusterVertex.lightmapUV;

    vec4 worldPos = aModel * vec4(pos, 1.0);
    gl_Position = push.uViewProj * worldPos;
    vViewPos = (push.uView * worldPos).xyz;
    vCurrClip = push.uViewProj * worldPos;
    vPrevClip = push.uPrevViewProj * (clusterInstance.prevModel * vec4(pos, 1.0));

    vec3 modelNormal = DecodePackedVec(clusterVertex.packedNormal);
    vec3 modelTangent = DecodePackedVec(clusterVertex.packedTangent);
    mat3 normalMat = mat3(push.uView) * mat3(clusterInstance.normalMatrix);
    vViewNormal = normalize(normalMat * modelNormal);
    vViewTangent = normalize(normalMat * modelTangent);
}
