// Ported from ShadersVK/shadow_bf.vert
// Bindless per-vertex pull (see Common/Bindings.hlsli - LoadVertexBuffer()); VSM tile bias
// math from Common/vsm_coords.hlsli (vsmTileBiasMat / VSM_TILE_GUARD_TEXELS).
//
// Push constant field order/byte offsets preserved exactly via explicit packoffset - the
// `uint64_t vertexAddress` field shares a 16-byte register with the two trailing ints
// (albedoMapIdx/lightType) in the GLSL source, so packing must be pinned explicitly rather
// than relying on default HLSL cbuffer packing for this file.

#include "Common/Bindings.hlsli"
#include "Common/vsm_coords.hlsli"

cbuffer PushConstants : register(b0)
{
    column_major float4x4 model             : packoffset(c0);
    column_major float4x4 view               : packoffset(c4);
    column_major float4x4 proj                : packoffset(c8);
    float3   lightPos                          : packoffset(c12.x);
    float    farPlane                            : packoffset(c12.w);
    uint64_t vertexAddress                        : packoffset(c13.x);
    int      albedoMapIdx                          : packoffset(c13.z);
    int      lightType                               : packoffset(c13.w);
    float4   albedoColor                              : packoffset(c14);
    int      vsmTilePass                                : packoffset(c15.x);
    uint     vsmVirtTileXY                                : packoffset(c15.y);
    uint     vsmVirtualParams                              : packoffset(c15.z);
};

struct VSOutput
{
    float4 position   : SV_Position;
    float3 vWorldPos    : TEXCOORD0;
    float2 vUV            : TEXCOORD1;
};

VSOutput main(uint vertexID : SV_VertexID)
{
    VSOutput o;
    StructuredBuffer<VertexData> vBuf = LoadVertexBuffer(vertexAddress);
    float3 pos = vBuf[vertexID].pos;
    o.vUV = vBuf[vertexID].uv;

    float4 worldPos = mul(model, float4(pos, 1.0));
    o.vWorldPos = worldPos.xyz;

    float4 clip = mul(proj, mul(view, worldPos));
    if (vsmTilePass != 0 && (vsmVirtualParams >> 16u) > 1u)
    {
        uint2 virtTile = uint2(vsmVirtTileXY & 0xFFFFu, vsmVirtTileXY >> 16u);
        uint virtualRes = vsmVirtualParams & 0xFFFFu;
        uint tilesXY = vsmVirtualParams >> 16u;
        uint tileSize = max(virtualRes / max(tilesXY, 1u), 1u);
        float4x4 bias = vsmTileBiasMat(virtTile, virtualRes, tileSize, VSM_TILE_GUARD_TEXELS);
        o.position = mul(bias, clip);
    }
    else
    {
        o.position = clip;
    }
    return o;
}
