#include "forward_contract.hlsli"

struct VSInput
{
    float3 position : POSITION;
};

struct VSOutput
{
    float4 position : SV_Position;
    // Camera-relative world position — keeps interpolation precise on a huge follow-plane.
    float3 worldPosCamRel : TEXCOORD0;
};

VSOutput main(VSInput input)
{
    VSOutput output;
    float4 worldPosition = mul(VE_FORWARD_MODEL, float4(input.position, 1.0));
    output.worldPosCamRel = worldPosition.xyz - VE_FORWARD_CAMERA_POSITION;
    output.position = mul(
        VE_FORWARD_PROJECTION,
        mul(VE_FORWARD_VIEW, worldPosition));
    return output;
}
