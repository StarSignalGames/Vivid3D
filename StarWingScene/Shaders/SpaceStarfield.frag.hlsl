#include "forward_contract.hlsli"

struct PSInput
{
    float4 position : SV_Position;
    float4 color : COLOR0;
    float fade : TEXCOORD0;
};

float4 main(PSInput input) : SV_Target0
{
    if (input.fade < 0.02)
        discard;

    float brightness = max(uParams[0].w, 0.0);
    float3 rgb = uParams[0].rgb * input.color.rgb * brightness * input.color.a * input.fade;
    return float4(rgb, 1.0);
}
