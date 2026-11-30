#version 450
#extension GL_EXT_buffer_reference : require
#extension GL_EXT_buffer_reference2 : require
#extension GL_EXT_scalar_block_layout : require
#extension GL_EXT_shader_explicit_arithmetic_types_int64 : require

// Play ODO visibility path: frag only needs instance ID + UV.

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

void main() {
    vInstanceID = aInstanceID;

    uint visibleClusterIdx = (aInstanceID & 0x7fffffffu) - 1u;
    OdoVisibleClusterInstance clusterInstance = visibleClusters[visibleClusterIdx];
    OdoClusterData cluster = clusters[clusterInstance.clusterIndex];
    OdoClusterVertexData clusterVertex = clusterVertices[cluster.vertexStart + gl_VertexIndex];

    vec3 pos = mix(clusterVertex.position, clusterVertex.morphTargetPosition, clusterInstance.morphFactor);
    vUV = clusterVertex.uv;

    vec4 worldPos = aModel * vec4(pos, 1.0);
    gl_Position = push.uViewProj * worldPos;
}
