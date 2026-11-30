// Depth-only PS for DX12 VSM tiles. Point lights store radial depth (matches ShadowVsm).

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

struct PSInput
{
    float4 Position : SV_Position;
    float3 WorldPos : TEXCOORD0;
};

float main(PSInput input) : SV_Depth
{
    if (lightType == 0)
    {
        float distance = length(input.WorldPos - lightPos);
        return min(distance / max(farPlane, 0.01), 1.0);
    }

    return input.Position.z;
}
