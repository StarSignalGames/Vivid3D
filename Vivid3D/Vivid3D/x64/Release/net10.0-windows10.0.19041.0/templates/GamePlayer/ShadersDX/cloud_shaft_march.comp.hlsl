// Ported from ShadersVK/cloud_shaft_march.comp
//
// True volumetric light shafts: per-pixel forward raymarch through open air,
// sampling the EXISTING cloud shadow cookie (cloud_shadow_project.comp.hlsl) at each
// 3D sample point. The cookie is a real light-space transmittance map baked by
// marching the actual cloud density volume toward the sun - so this always
// aligns with the clouds you actually see, with no separate screen-space proxy
// and no temporal accumulation to ghost.

RWTexture2D<float4> oShaft : register(u0);
Texture2D uDepth : register(t1);
SamplerState sDepth : register(s1);

// Dedicated cloud-shadow-cookie set (space1) - private to the light-shaft pass.
Texture2D uCloudShadow : register(t0, space1);
SamplerState sCloudShadow : register(s0, space1);
cbuffer CloudShadowParams : register(b1, space1)
{
    float3 cloudShadowCenter;      float cloudShadowStrength;
    float3 cloudShadowHalfExtents; float cloudShadowPad0;
    float3 cloudShadowSunDir;      float cloudShadowPad1;
};

#include "Common/cloud_shadow_cookie.hlsli"

cbuffer PushConstants : register(b0)
{
    column_major float4x4 invView;
    column_major float4x4 invProj;
    float3 camPos;    float nearPlane;
    float3 sunDirFar; float maxMarchDistance;
    float3 sunColor;  float intensity;
    float cookieContrast; float phaseG; float hazeSigma; float paramsPad;
};

static const int STEPS = 20;

float phaseHG(float cosTheta, float g)
{
    float g2 = g * g;
    float denom = 1.0 + g2 - 2.0 * g * cosTheta;
    return (1.0 - g2) / (4.0 * 3.14159265 * pow(max(denom, 1e-4), 1.5));
}

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    int2 coord = int2(id.xy);
    uint sw, sh;
    oShaft.GetDimensions(sw, sh);
    if (coord.x >= (int)sw || coord.y >= (int)sh)
        return;

    float2 uv = (float2(coord) + 0.5) / float2(sw, sh);
    float depth = uDepth.SampleLevel(sDepth, uv, 0.0).r;

    if (depth <= nearPlane * 1.05) {
        oShaft[coord] = float4(0.0, 0.0, 0.0, depth);
        return;
    }

    float2 ndc = float2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0);
    float4 viewRay = mul(invProj, float4(ndc, 1.0, 1.0));
    float3 rdView = viewRay.xyz / viewRay.w;
    float3 rd = normalize(mul(invView, float4(rdView, 0.0)).xyz);
    float3 camPosL = camPos;

    float maxDist = max(maxMarchDistance, 1.0);
    float farLimit = min(depth, maxDist);
    float startT = max(nearPlane, 1.0);
    if (farLimit - startT < 2.0) {
        oShaft[coord] = float4(0.0, 0.0, 0.0, depth);
        return;
    }

    float3 sunDirToward = normalize(sunDirFar);
    float contrast = max(cookieContrast, 1.0);
    float g = clamp(phaseG, 0.0, 0.95);
    float hazeSigmaL = max(hazeSigma, 0.0);

    float stepLen = (farLimit - startT) / float(STEPS);
    float cosTheta = dot(rd, sunDirToward);
    float phase = phaseHG(cosTheta, g);

    float3 sum = float3(0.0, 0.0, 0.0);
    float trans = 1.0;
    for (int i = 0; i < STEPS; i++) {
        float t = startT + (float(i) + 0.5) * stepLen;
        float3 worldPos = camPosL + rd * t;
        float T = SampleCloudShadowCookieShaft(worldPos, contrast);
        float scatter = hazeSigmaL * stepLen;
        sum += sunColor * intensity * T * phase * scatter * trans;
        trans *= exp(-hazeSigmaL * stepLen);
    }

    oShaft[coord] = float4(sum, depth);
}
