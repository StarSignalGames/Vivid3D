#include "forward_contract.hlsli"

struct PSInput
{
    float4 position : SV_Position;
    float2 uv : TEXCOORD0;
};

float4 main(PSInput input) : SV_Target0
{
    float3 tint = max(uParams[0].rgb, 0.0.xxx);
    tint = lerp(float3(1.0, 0.04, 0.02), tint, 0.65);
    tint.g = min(tint.g, tint.r * 0.12);
    tint.b = min(tint.b, tint.r * 0.08);

    float brightness = max(uParams[0].w, 0.0);

    float along = 1.0 - abs(input.uv.y * 2.0 - 1.0);
    along = along * along;
    float radial = 1.0 - abs(input.uv.x * 2.0 - 1.0);
    radial = saturate(radial);
    radial = radial * radial;

    float core = 0.35 + 0.85 * along + 0.45 * radial;
    float3 rgb = tint * brightness * core;
    return float4(rgb, 1.0);
}
