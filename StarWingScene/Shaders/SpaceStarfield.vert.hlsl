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
    float4 color : COLOR0;
    float fade : TEXCOORD0;
};

float4 UnpackColor(uint packed)
{
    return float4(
        (packed & 255u) / 255.0,
        ((packed >> 8) & 255u) / 255.0,
        ((packed >> 16) & 255u) / 255.0,
        ((packed >> 24) & 255u) / 255.0);
}

VSOutput main(VSInput input)
{
    VSOutput output;
    float4 tint = UnpackColor(input.packedColor);
    float3 worldCenter = mul(VE_FORWARD_MODEL, float4(input.position, 1.0)).xyz;
    float3 toCamera = VE_FORWARD_CAMERA_POSITION - worldCenter;
    float dist = length(toCamera);
    float3 forward = dist > 1e-4 ? (toCamera / dist) : float3(0.0, 0.0, 1.0);

    float3 worldUp = abs(forward.y) > 0.95 ? float3(1.0, 0.0, 0.0) : float3(0.0, 1.0, 0.0);
    float3 camRight = normalize(cross(worldUp, forward));
    float3 camUp = cross(forward, camRight);

    bool isNear = tint.a >= 0.5;
    float bri = isNear ? (tint.a - 0.5) * 2.0 : tint.a * 2.0;
    bri = clamp(bri, 0.15, 1.0);

    float worldHalf = max(isNear ? uParams[2].x : uParams[1].x, 0.01) * bri;
    float angular = max(uParams[1].w, 0.0);
    float halfSize = max(worldHalf, dist * angular);
    if (isNear)
        halfSize = max(worldHalf, dist * angular * 0.35);

    float maxHalf = max(uParams[2].y, worldHalf);
    halfSize = min(halfSize, maxHalf);

    float3 worldPos = worldCenter
        + camRight * (input.uv.x * halfSize)
        + camUp * (input.uv.y * halfSize);

    float fadeNear = uParams[1].y;
    float fadeFar = max(uParams[1].z, fadeNear + 0.001);
    float fade = isNear ? 1.0 : saturate((fadeFar - dist) / (fadeFar - fadeNear));
    fade = fade * fade * (3.0 - 2.0 * fade);

    output.fade = fade;
    output.color = float4(tint.rgb, bri);
    output.position = mul(VE_FORWARD_PROJECTION, mul(VE_FORWARD_VIEW, float4(worldPos, 1.0)));
    return output;
}
