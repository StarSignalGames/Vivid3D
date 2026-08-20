#include "forward_contract.hlsli"

struct PSInput
{
    float4 position : SV_Position;
    float4 color : COLOR0;
    float fade : TEXCOORD0;
    float2 uv : TEXCOORD1;
    float trail : TEXCOORD2;
};

float3 WarpSegmentColor(float t, float seed)
{
    float u = frac(t * 3.15 + seed * 2.7);
    float3 cWhite = float3(0.92, 0.95, 1.00);
    float3 cBlue = float3(0.06, 0.28, 1.00);
    float3 cRed = float3(1.00, 0.07, 0.05);
    float3 cOrange = float3(1.00, 0.48, 0.08);
    float3 c0 = u < 0.25 ? cWhite : (u < 0.50 ? cBlue : (u < 0.75 ? cRed : cOrange));
    float3 c1 = u < 0.25 ? cBlue : (u < 0.50 ? cRed : (u < 0.75 ? cOrange : cWhite));
    float edge = abs(frac(u * 4.0) - 0.5) * 2.0;
    float blend = smoothstep(0.78, 1.0, edge);
    return lerp(c0, c1, blend * 0.35);
}

float4 main(PSInput input) : SV_Target0
{
    if (input.fade < 0.02)
        discard;

    float brightness = max(uParams[0].w, 0.0);
    float distBri = input.color.a * input.fade;

    float r2 = dot(input.uv, input.uv);
    float dotMask = exp(-r2 * 5.2);
    float core = exp(-r2 * 14.0);
    float3 stillCol = lerp(input.color.rgb, float3(0.88, 0.93, 1.0), 0.22);
    float3 stillRgb = stillCol * (dotMask * 0.7 + core * 0.85) * brightness * distBri * 0.65;

    float t = saturate(input.uv.x * 0.5 + 0.5);
    float across = abs(input.uv.y);
    float shaft = 1.0 - smoothstep(0.16, 0.62, across);
    float ends = smoothstep(0.0, 0.03, t) * smoothstep(1.0, 0.97, t);
    float trailMask = shaft * ends;
    float3 trailCol = WarpSegmentColor(t, input.color.a);
    float3 trailRgb = trailCol * trailMask * 0.95;

    if (input.trail < 0.05)
    {
        if (r2 > 1.0)
            discard;
        return float4(stillRgb, 1.0);
    }

    if (trailMask < 0.02 && r2 > 1.0)
        discard;

    float3 rgb = lerp(stillRgb, trailRgb, saturate(input.trail));
    return float4(rgb, 1.0);
}
