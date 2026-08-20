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
    float2 uv : TEXCOORD1;
    float trail : TEXCOORD2;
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
    float3 cam = VE_FORWARD_CAMERA_POSITION;
    float dist = max(length(cam - worldCenter), 0.001);

    float bri = clamp(tint.a, 0.2, 1.0);
    float angular = max(uParams[1].w, 0.0012);
    float maxHalf = max(uParams[2].y, 4.0);
    float halfSize = min(dist * angular, maxHalf);

    float3 towardCam = (cam - worldCenter) / dist;
    float3 worldUp = abs(towardCam.y) > 0.95 ? float3(1.0, 0.0, 0.0) : float3(0.0, 1.0, 0.0);
    float3 camRight = normalize(cross(worldUp, towardCam));
    float3 camUp = cross(towardCam, camRight);

    float speed01 = clamp(uParams[2].z, 0.0, 1.25);
    float thresh = max(uParams[2].w, 0.0);
    float wantStreak = smoothstep(0.40, 0.72, bri);
    float trail = smoothstep(thresh, thresh + 0.22, speed01) * wantStreak;

    float4 clipCurr = mul(VE_FORWARD_PROJECTION, mul(VE_FORWARD_VIEW, float4(worldCenter, 1.0)));
    float4 clipPrev = mul(VE_FORWARD_PROJECTION, mul(VE_FORWARD_PREV_VIEW, float4(worldCenter, 1.0)));

    float3 worldPos = worldCenter
        + camRight * (input.uv.x * halfSize)
        + camUp * (input.uv.y * halfSize);
    float4 clip = mul(VE_FORWARD_PROJECTION, mul(VE_FORWARD_VIEW, float4(worldPos, 1.0)));

    float dt = max(uParams[3].x, 1.0 / 1000.0);
    float shutter = max(uParams[2].x, 0.008);

    if (trail > 0.04 && clipCurr.w > 1e-4 && clipPrev.w > 1e-4)
    {
        float2 ndcCurr = clipCurr.xy / clipCurr.w;
        float2 ndcPrev = clipPrev.xy / clipPrev.w;
        float2 delta = ndcCurr - ndcPrev;
        float dlen = length(delta);
        float2 vel = delta / dt;
        float speedNdc = length(vel);
        if (dlen < 0.45 && speedNdc > 0.04)
        {
            float2 dir = vel / speedNdc;
            float2 perp = float2(-dir.y, dir.x);
            float mag = clamp(speedNdc * shutter * lerp(0.45, 1.0, bri), 0.0, 0.11);
            float u = input.uv.x * 0.5 + 0.5;
            float2 ndc = lerp(ndcCurr - dir * mag, ndcCurr, u) + perp * (input.uv.y * 0.00165);
            clip = float4(ndc * clipCurr.w, clipCurr.z, clipCurr.w);
        }
        else
        {
            trail = 0.0;
        }
    }

    float bubble = max(uParams[1].z, 1.0);
    float wrapStart = max(uParams[1].y, bubble * 0.88);
    float wrapFade = saturate((bubble - dist) / max(bubble - wrapStart, 0.001));
    wrapFade = wrapFade * wrapFade * (3.0 - 2.0 * wrapFade);
    float proxBri = lerp(0.4, 1.2, pow(saturate(1.0 - dist / bubble), 0.5));

    output.fade = wrapFade * proxBri;
    output.color = float4(tint.rgb, bri);
    output.uv = input.uv;
    output.trail = trail;

    if (clip.w > 0.0)
    {
        float ndcZ = clip.z / clip.w;
        if (ndcZ > 0.998)
            clip.z = clip.w * 0.998;
    }
    output.position = clip;
    return output;
}
