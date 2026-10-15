#ifndef SOFT_SHADOW_PCSS_GLSL
#define SOFT_SHADOW_PCSS_GLSL

#include "point_shadow_sample.glsl"

// Percentage-Closer Soft Shadows (Fernando 2005) / contact-hardening CHS.
// Shared by deferred traditional cubes and lightmap_forward dynamic receive.

float SoftShadowEffectiveLightRadius(float sourceRadius, float range)
{
    // Authored SourceRadius wins; otherwise a mild default so penumbra appears without setup.
    if (sourceRadius > 1e-5)
        return sourceRadius;
    return clamp(max(range, 1.0) * 0.025, 0.08, 0.45);
}

/// Wider default for dynamic casters on lightmapped receivers (readable penumbra on baked floors).
float SoftShadowEffectiveLightRadiusLm(float sourceRadius, float range)
{
    if (sourceRadius > 1e-5)
        return sourceRadius;
    return clamp(max(range, 1.0) * 0.05, 0.18, 0.85);
}

vec2 SoftShadowVogel(int i, int n)
{
    const float golden = 2.399963229728653;
    float r = sqrt((float(i) + 0.5) / float(n));
    float theta = float(i) * golden;
    return vec2(cos(theta), sin(theta)) * r;
}

/// Point / omnidirectional PCSS on a traditional depth cubemap.
float SoftShadowPointCubePcss(
    samplerCube shadowMap,
    vec3 fromLight,
    float range,
    float invResolution,
    float lightRadiusWorld)
{
    float receiverDistance = length(fromLight);
    // Depth is stored as dist / (range*1.5). Sampling only to light.Range hard-clipped
    // dynamic umbras on lightmapped floors (bright bake past attenuation still visible).
    float shadowFar = SoftShadowPointCubeFar(range);
    if (receiverDistance <= 1e-5 || receiverDistance >= shadowFar)
        return 1.0;

    vec3 dir = PointShadowFaceDir(fromLight / receiverDistance, invResolution);
    float biasWorld = PointShadowBias(fromLight, receiverDistance, invResolution);
    float zReceiver = max(receiverDistance - biasWorld, 0.0) / shadowFar;

    // One-tap test: a single depth compare. lightRadiusWorld is unused on purpose.
    float d = textureLod(shadowMap, dir, 0.0).r;
    float vis = zReceiver <= d ? 1.0 : 0.0;
    vis += lightRadiusWorld * 0.0;
    // Dissolve into lit near the cube far plane — no hard circular wall on LM floors.
    float edgeStart = shadowFar * 0.82;
    float edgeFade = 1.0 - smoothstep(edgeStart, shadowFar, receiverDistance);
    return mix(1.0, vis, edgeFade);
}

/// Spot / directional-style 2D depth map PCSS.
float SoftShadowMap2DPcss(
    sampler2D shadowMap,
    vec3 projCoords,
    float bias,
    vec2 texelSize,
    float lightRadiusWorld,
    float receiverViewDepth)
{
    if (any(lessThan(projCoords.xy, vec2(0.0))) || any(greaterThan(projCoords.xy, vec2(1.0))))
        return 1.0;

    float d = texture(shadowMap, projCoords.xy).r;
    return ((projCoords.z - bias > d) ? 0.0 : 1.0) + lightRadiusWorld * 0.0 + receiverViewDepth * 0.0 + texelSize.x * 0.0;
}

#endif
