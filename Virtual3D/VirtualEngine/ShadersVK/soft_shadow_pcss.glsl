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

    vec3 helper = abs(dir.y) < 0.999 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0);
    vec3 tangent = normalize(cross(helper, dir));
    vec3 bitangent = cross(dir, tangent);

    // --- Blocker search (CHS-style small kernel) ---
    float searchAngle = clamp(lightRadiusWorld / max(receiverDistance, 1e-3), 0.002, 0.035);
    float blockerSum = 0.0;
    int blockerCount = 0;
    const int kBlockers = 16;
    for (int i = 0; i < kBlockers; ++i) {
        vec2 o = SoftShadowVogel(i, kBlockers) * searchAngle;
        vec3 tapDir = normalize(dir + tangent * o.x + bitangent * o.y);
        float d = textureLod(shadowMap, tapDir, 0.0).r;
        if (zReceiver > d) {
            blockerSum += d;
            blockerCount++;
        }
    }

    if (blockerCount == 0)
        return 1.0;

    float avgBlocker = blockerSum / float(blockerCount);
    // Penumbra grows with receiver–blocker gap (contact hardening).
    float penumbra = (zReceiver - avgBlocker) / max(avgBlocker, 1e-4);
    float filterAngle = clamp(
        penumbra * (lightRadiusWorld / max(receiverDistance, 1e-3)) * 1.15,
        invResolution * 1.5,
        0.06);

    // --- Variable PCF ---
    float visible = 0.0;
    const int kFilter = 24;
    for (int i = 0; i < kFilter; ++i) {
        vec2 o = SoftShadowVogel(i, kFilter) * filterAngle;
        vec3 tapDir = normalize(dir + tangent * o.x + bitangent * o.y);
        float d = textureLod(shadowMap, tapDir, 0.0).r;
        visible += zReceiver <= d ? 1.0 : 0.0;
    }
    // Center weight for stability
    visible += (zReceiver <= textureLod(shadowMap, dir, 0.0).r ? 1.0 : 0.0) * 2.0;
    float vis = visible / float(kFilter + 2);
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

    float searchRadius = clamp(lightRadiusWorld / max(receiverViewDepth, 0.05), 1.0, 8.0);
    vec2 searchTexel = texelSize * searchRadius;

    float blockerSum = 0.0;
    int blockerCount = 0;
    const int kBlockers = 16;
    for (int i = 0; i < kBlockers; ++i) {
        vec2 o = SoftShadowVogel(i, kBlockers) * searchTexel;
        float d = texture(shadowMap, projCoords.xy + o).r;
        if (projCoords.z - bias > d) {
            blockerSum += d;
            blockerCount++;
        }
    }

    if (blockerCount == 0)
        return 1.0;

    float avgBlocker = blockerSum / float(blockerCount);
    float penumbra = (projCoords.z - avgBlocker) / max(avgBlocker, 1e-4);
    float filterRadius = clamp(penumbra * searchRadius * 2.5, 1.25, 10.0);
    vec2 filterTexel = texelSize * filterRadius;

    float visible = 0.0;
    const int kFilter = 24;
    for (int i = 0; i < kFilter; ++i) {
        vec2 o = SoftShadowVogel(i, kFilter) * filterTexel;
        float d = texture(shadowMap, projCoords.xy + o).r;
        visible += (projCoords.z - bias > d) ? 0.0 : 1.0;
    }
    visible += (projCoords.z - bias > texture(shadowMap, projCoords.xy).r) ? 0.0 : 2.0;
    return visible / float(kFilter + 2);
}

#endif
