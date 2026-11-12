// Ported from ShadersVK/cloud_shadow_cookie.glsl
// Shared cloud-shadow cookie sample. The including shader must declare, in its own
// register space, BEFORE this include:
//   Texture2D uCloudShadow;  SamplerState sCloudShadow;
//   cbuffer CloudShadowParams { float3 cloudShadowCenter; float cloudShadowStrength;
//                                float3 cloudShadowHalfExtents; float cloudShadowPad0;
//                                float3 cloudShadowSunDir; float cloudShadowPad1; };
//
// Cookie R = transmittance (1 = gap / open, 0 = under cloud).

#ifndef VE_CLOUD_SHADOW_COOKIE_HLSLI
#define VE_CLOUD_SHADOW_COOKIE_HLSLI

float SampleCloudShadowCookieStrength(float3 worldPos, float strength)
{
    if (strength < 1e-4) return 1.0;

    float3 toSun = cloudShadowSunDir;
    float sunLen2 = dot(toSun, toSun);
    toSun = sunLen2 > 1e-8 ? normalize(toSun) : float3(0.0, 1.0, 0.0);

    // Match cloud_shadow_project.comp.hlsl: map UV is XZ of the ray origin on the
    // bottom plane (center.y - halfY - 80). HalfExtents.y is the volume half-height
    // (not XZ-expanded); HalfExtents.xz are already map-expanded on the CPU.
    float mapY = cloudShadowCenter.y - max(cloudShadowHalfExtents.y, 1.0) - 80.0;
    float denom = max(toSun.y, 0.05);
    float t = (mapY - worldPos.y) / denom;
    float3 origin = worldPos + toSun * t;

    float2 he = max(cloudShadowHalfExtents.xz, float2(1.0, 1.0));
    float2 uv = (origin.xz - cloudShadowCenter.xz) / (he * 2.0) + 0.5;

    float edge = min(min(uv.x, 1.0 - uv.x), min(uv.y, 1.0 - uv.y));
    float edgeW = smoothstep(0.0, 0.03, edge);
    if (edgeW <= 1e-4) return 1.0;

    float T = uCloudShadow.SampleLevel(sCloudShadow, saturate(uv), 0.0).r;
    // Keep Beer-Lambert mid-tones (thin clouds let light through); strength only
    // blends toward clear sky - do not crush with pow/smoothstep.
    T = saturate(T);
    return lerp(1.0, T, saturate(strength) * edgeW);
}

float SampleCloudShadowCookie(float3 worldPos)
{
    return SampleCloudShadowCookieStrength(worldPos, cloudShadowStrength);
}

/// Shaft-only contrast: gaps stay bright, thick cloud goes darker. Does not affect deferred/ground.
float SampleCloudShadowCookieShaft(float3 worldPos, float contrast)
{
    float T = SampleCloudShadowCookie(worldPos);
    float k = max(contrast, 1.0);
    return pow(saturate(T), k);
}

#endif // VE_CLOUD_SHADOW_COOKIE_HLSLI
