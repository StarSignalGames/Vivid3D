#include "forward_contract.hlsli"

struct VSInput
{
    float3 position : POSITION;
    uint packedNormal : NORMAL;
    float2 uv : TEXCOORD0;
    uint packedTangent : TANGENT;
    uint packedColor : COLOR;
};

struct VSOutput
{
    float4 position : SV_Position;
    float2 uv : TEXCOORD0;
};

VSOutput main(VSInput input)
{
    VSOutput output;
    float4 world = mul(VE_FORWARD_MODEL, float4(input.position, 1.0));
    output.uv = input.uv;
    output.position = mul(VE_FORWARD_PROJECTION, mul(VE_FORWARD_VIEW, world));
    return output;
}
