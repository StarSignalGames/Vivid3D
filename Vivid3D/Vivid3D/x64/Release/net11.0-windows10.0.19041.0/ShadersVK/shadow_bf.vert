#version 450
#extension GL_EXT_buffer_reference : require
#extension GL_EXT_buffer_reference2 : require
#extension GL_EXT_scalar_block_layout : require
#extension GL_EXT_shader_explicit_arithmetic_types_int64 : require
#extension GL_GOOGLE_include_directive : require
#include "vsm_coords.glsl"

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
    int vsmTilePass;
    uint vsmVirtTileXY;
    uint vsmVirtualParams;
    int translucentCaster;
} push;

void main() {
    VertexBuffer vBuf = VertexBuffer(push.vertexAddress);
    vec3 pos = vBuf[gl_VertexIndex].pos;
    vUV = vBuf[gl_VertexIndex].uv;

    vec4 worldPos = push.model * vec4(pos, 1.0);
    vWorldPos = worldPos.xyz;

    // Never move point-shadow vertices onto the near plane. Altering vertices
    // independently changes the projected triangle while vWorldPos remains on
    // the original triangle, creating large phantom cube-face occluders when a
    // light is close to a floor or wall. Let homogeneous clipping handle it.
    vec4 clip = push.proj * push.view * worldPos;
    if (push.vsmTilePass != 0 && (push.vsmVirtualParams >> 16u) > 1u) {
        uvec2 virtTile = uvec2(push.vsmVirtTileXY & 0xFFFFu, push.vsmVirtTileXY >> 16u);
        uint virtualRes = push.vsmVirtualParams & 0xFFFFu;
        uint tilesXY = push.vsmVirtualParams >> 16u;
        uint tileSize = max(virtualRes / max(tilesXY, 1u), 1u);
        mat4 bias = vsmTileBiasMat(virtTile, virtualRes, tileSize, VSM_TILE_GUARD_TEXELS);
        gl_Position = bias * clip;
    } else {
        gl_Position = clip;
    }
}
