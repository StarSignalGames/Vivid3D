// DX12 VSM tile raster — traditional VB + shadow_bf-style tile bias (no MVP bake).
// Bias is applied in-shader via vsmTileBiasMat so multi-tile point faces match sampling.

#include "Common/vsm_coords.hlsli"

cbuffer PushConstants : register(b0)
{
    column_major float4x4 model             : packoffset(c0);
    column_major float4x4 view               : packoffset(c4);
    column_major float4x4 proj                : packoffset(c8);
    float3   lightPos                          : packoffset(c12.x);
    float    farPlane                            : packoffset(c12.w);
    uint64_t _vertexAddressPad                      : packoffset(c13.x);
    int      albedoMapIdx                          : packoffset(c13.z);
    int      lightType                               : packoffset(c13.w);
    float4   albedoColor                              : packoffset(c14);
    int      vsmTilePass                                : packoffset(c15.x);
    uint     vsmVirtTileXY                                : packoffset(c15.y);
    uint     vsmVirtualParams                              : packoffset(c15.z);
};

struct VSInput
{
    float3 Position : POSITION;
    uint   PackedNormal : NORMAL;
    float2 UV : TEXCOORD0;
    uint   PackedTangent : TANGENT;
    uint   PackedColor : COLOR;
    int4   BoneIndices : BLENDINDICES;
    float4 BoneWeights : BLENDWEIGHT;
};

struct VSOutput
{
    float4 Position : SV_Position;
    float3 WorldPos : TEXCOORD0;
};

VSOutput main(VSInput input)
{
    VSOutput o;
    float4 worldPos = mul(model, float4(input.Position, 1.0));
    o.WorldPos = worldPos.xyz;

    float4 clip = mul(proj, mul(view, worldPos));
    if (vsmTilePass != 0 && (vsmVirtualParams >> 16u) > 1u)
    {
        uint2 virtTile = uint2(vsmVirtTileXY & 0xFFFFu, vsmVirtTileXY >> 16u);
        uint virtualRes = vsmVirtualParams & 0xFFFFu;
        uint tilesXY = vsmVirtualParams >> 16u;
        uint tileSize = max(virtualRes / max(tilesXY, 1u), 1u);
        float4x4 bias = vsmTileBiasMat(virtTile, virtualRes, tileSize, VSM_TILE_GUARD_TEXELS);
        o.Position = mul(bias, clip);
    }
    else
    {
        o.Position = clip;
    }
    return o;
}
