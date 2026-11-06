#ifndef SOFT_SHADOW_PCSS_GLSL
#define SOFT_SHADOW_PCSS_GLSL

#include "point_shadow_sample.glsl"

// Sharp umbra + soft edge. softTier: 0 hard, 1 Low (softer), 2 Mid, 3 High (sharpest soft).
// userBiasWorld: authored ShadowBias (0 = use automatic PointShadowBias).

float SoftShadowEffectiveLightRadius(float sourceRadius, float range)
{
    if (sourceRadius > 1e-5)
        return clamp(sourceRadius, 0.0, 0.5);
    return 0.0;
}

float SoftShadowEffectiveLightRadiusLm(float sourceRadius, float range)
{
    if (sourceRadius > 1e-5)
        return clamp(sourceRadius, 0.0, 0.5);
    return clamp(max(range, 1.0) * 0.02, 0.05, 0.25);
}

vec2 SoftShadowVogel(int i, int n, float phi)
{
    const float golden = 2.399963229728653;
    float r = sqrt((float(i) + 0.5) / float(n));
    float theta = float(i) * golden + phi;
    return vec2(cos(theta), sin(theta)) * r;
}

float SoftShadowIgn(vec2 p)
{
    return fract(52.9829189 * fract(dot(p, vec2(0.06711056, 0.00583715))));
}

void SoftShadowTierParams(float softTier, out int taps, out float radiusTexels)
{
    // High = more taps, thinner edge. Low = wider rim (kept modest — wide
    // disks cross cube-face seams and falsely darken the whole lit volume).
    if (softTier < 0.5) {
        taps = 1;
        radiusTexels = 0.0;
    } else if (softTier < 1.5) {
        taps = 8;
        radiusTexels = 2.75;  // Low — softer
    } else if (softTier < 2.5) {
        taps = 12;
        radiusTexels = 1.85;  // Mid
    } else {
        taps = 20;
        radiusTexels = 1.25;  // High — sharp soft edge
    }
}

/// Major cubemap axis (0=X, 1=Y, 2=Z). Taps that leave this face read wrong depths.
int SoftShadowCubeFaceAxis(vec3 d)
{
    vec3 a = abs(d);
    if (a.y >= a.x && a.y >= a.z) return 1;
    if (a.z >= a.x && a.z >= a.y) return 2;
    return 0;
}

float SoftShadowCompareCube(
    samplerCube shadowMap,
    samplerCube shadowMapStatic,
    bool useStatic,
    vec3 tapDir,
    float zReceiver)
{
    float d = textureLod(shadowMap, tapDir, 0.0).r;
    if (useStatic)
        d = min(d, textureLod(shadowMapStatic, tapDir, 0.0).r);
    if (d <= 0.0)
        d = 1.0;
    return zReceiver <= d ? 1.0 : 0.0;
}

float SoftShadowFetchCubeDepth(
    samplerCube shadowMap,
    samplerCube shadowMapStatic,
    bool useStatic,
    vec3 tapDir)
{
    float d = textureLod(shadowMap, tapDir, 0.0).r;
    if (useStatic)
        d = min(d, textureLod(shadowMapStatic, tapDir, 0.0).r);
    if (d <= 0.0)
        d = 1.0;
    return d;
}

float SoftShadowPointCubePcss(
    samplerCube shadowMap,
    vec3 fromLight,
    float range,
    float invResolution,
    float lightRadiusWorld,
    float softTier,
    samplerCube shadowMapStatic,
    bool useStatic,
    float userBiasWorld,
    vec3 receiverNormal)
{
    float receiverDistance = length(fromLight);
    float shadowFar = SoftShadowPointCubeFar(range);
    if (receiverDistance <= 1e-5 || receiverDistance >= shadowFar)
        return 1.0;

    vec3 toReceiver = fromLight / receiverDistance;
    vec3 dir = PointShadowFaceDir(toReceiver, invResolution);
    float biasWorld = PointShadowBias(fromLight, receiverDistance, invResolution, userBiasWorld);

    int taps;
    float radiusTexels;
    SoftShadowTierParams(softTier, taps, radiusTexels);

    float edgeStart = shadowFar * 0.82;
    float edgeFade = 1.0 - smoothstep(edgeStart, shadowFar, receiverDistance);

    // Light-facing receiver plane (stable). Shading normals are view-quantized and
    // made far-wall soft PCF flicker in/out as the camera moved.
    vec3 planeN = toReceiver;
    float nLen2 = dot(receiverNormal, receiverNormal);
    if (nLen2 > 1e-6) {
        vec3 geoN = receiverNormal * inversesqrt(nLen2);
        // Only trust geo normal when it clearly faces the light (N·L high).
        if (dot(geoN, -toReceiver) > 0.45) {
            if (dot(geoN, toReceiver) < 0.0)
                geoN = -geoN;
            planeN = geoN;
        }
    }
    float planeOffset = dot(fromLight, planeN);
    float zReceiverCenter = max(planeOffset / max(dot(dir, planeN), 0.35) - biasWorld, 0.0)
        / shadowFar;

    if (taps <= 1) {
        float vis = SoftShadowCompareCube(shadowMap, shadowMapStatic, useStatic, dir, zReceiverCenter);
        return mix(1.0, vis, edgeFade);
    }

    vec3 helper = abs(dir.y) < 0.999 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0);
    vec3 tangent = normalize(cross(helper, dir));
    vec3 bitangent = cross(dir, tangent);

    float texelAng = max(invResolution, 1.0 / 8192.0);
    float angularRadius = texelAng * radiusTexels;

    // SourceRadius widens the rim (capped so Low+radius can't flood the face).
    if (lightRadiusWorld > 1e-5) {
        angularRadius += lightRadiusWorld * 0.55 / max(receiverDistance, 0.5);

        float dCenter = SoftShadowFetchCubeDepth(shadowMap, shadowMapStatic, useStatic, dir);
        float blockerWorld = dCenter * shadowFar;
        if (blockerWorld + biasWorld < receiverDistance) {
            float penumbra = (receiverDistance - blockerWorld) / max(blockerWorld, 0.15)
                * lightRadiusWorld;
            angularRadius += penumbra / max(receiverDistance, 0.5);
        }
        angularRadius = min(angularRadius, texelAng * (radiusTexels + 2.5));
    }

    // Filter-width bias: open walls at range need headroom past the Vogel disk.
    biasWorld += receiverDistance * angularRadius * 0.75;
    zReceiverCenter = max(planeOffset / max(dot(dir, planeN), 0.35) - biasWorld, 0.0)
        / shadowFar;

    int centerFace = SoftShadowCubeFaceAxis(dir);
    // Taps that cross onto another cube face cannot be compared against this face's depth.
    // Counting them as lit left a bright seam along shadow edges that touch a face boundary.
    // They take the center point's visibility instead: no false umbra, no false light.
    float centerVis = SoftShadowCompareCube(shadowMap, shadowMapStatic, useStatic, dir, zReceiverCenter);
    float phi = SoftShadowIgn(gl_FragCoord.xy) * 6.28318530718;
    float lit = 0.0;
    float weight = 0.0;
    for (int i = 0; i < taps; i++) {
        vec2 o = SoftShadowVogel(i, taps, phi) * angularRadius;
        vec3 tapDir = normalize(dir + tangent * o.x + bitangent * o.y);
        if (SoftShadowCubeFaceAxis(tapDir) != centerFace) {
            lit += centerVis;
            weight += 1.0;
            continue;
        }
        tapDir = PointShadowFaceDir(tapDir, invResolution);
        float denom = dot(tapDir, planeN);
        float zTap = denom > 0.2
            ? max(planeOffset / denom - biasWorld, 0.0) / shadowFar
            : zReceiverCenter;
        lit += SoftShadowCompareCube(shadowMap, shadowMapStatic, useStatic, tapDir, zTap);
        weight += 1.0;
    }
    float vis = weight > 0.0 ? lit / weight : 1.0;
    return mix(1.0, vis, edgeFade);
}

float SoftShadowPointCubePcss(
    samplerCube shadowMap,
    vec3 fromLight,
    float range,
    float invResolution,
    float lightRadiusWorld,
    float softTier,
    samplerCube shadowMapStatic,
    bool useStatic,
    float userBiasWorld)
{
    return SoftShadowPointCubePcss(
        shadowMap, fromLight, range, invResolution, lightRadiusWorld,
        softTier, shadowMapStatic, useStatic, userBiasWorld, /*receiverNormal*/ fromLight);
}

float SoftShadowPointCubePcss(
    samplerCube shadowMap,
    vec3 fromLight,
    float range,
    float invResolution,
    float lightRadiusWorld,
    float softTier,
    samplerCube shadowMapStatic,
    bool useStatic)
{
    return SoftShadowPointCubePcss(
        shadowMap, fromLight, range, invResolution, lightRadiusWorld,
        softTier, shadowMapStatic, useStatic, /*userBiasWorld*/ 0.0, fromLight);
}

float SoftShadowPointCubePcss(
    samplerCube shadowMap,
    vec3 fromLight,
    float range,
    float invResolution,
    float lightRadiusWorld)
{
    return SoftShadowPointCubePcss(
        shadowMap, fromLight, range, invResolution, lightRadiusWorld,
        /*softTier*/ 2.0, shadowMap, false, 0.0, fromLight);
}

float SoftShadowMap2DPcss(
    sampler2D shadowMap,
    vec3 projCoords,
    float bias,
    vec2 texelSize,
    float lightRadiusWorld,
    float receiverViewDepth,
    float softTier)
{
    if (any(lessThan(projCoords.xy, vec2(0.0))) || any(greaterThan(projCoords.xy, vec2(1.0))))
        return 1.0;

    int taps;
    float radiusTexels;
    SoftShadowTierParams(softTier, taps, radiusTexels);

    if (taps <= 1) {
        float d = texture(shadowMap, projCoords.xy).r;
        return (projCoords.z - bias > d) ? 0.0 : 1.0;
    }

    float phi = SoftShadowIgn(gl_FragCoord.xy) * 6.28318530718;
    float radius = radiusTexels;
    if (lightRadiusWorld > 1e-5)
        radius += min(lightRadiusWorld * 4.0 / max(receiverViewDepth, 0.1), 6.0);
    float lit = 0.0;
    for (int i = 0; i < taps; i++) {
        vec2 o = SoftShadowVogel(i, taps, phi) * radius * texelSize;
        float d = texture(shadowMap, projCoords.xy + o).r;
        lit += (projCoords.z - bias > d) ? 0.0 : 1.0;
    }
    return lit / float(taps);
}

float SoftShadowMap2DPcss(
    sampler2D shadowMap,
    vec3 projCoords,
    float bias,
    vec2 texelSize,
    float lightRadiusWorld,
    float receiverViewDepth)
{
    return SoftShadowMap2DPcss(
        shadowMap, projCoords, bias, texelSize, lightRadiusWorld, receiverViewDepth, /*softTier*/ 2.0);
}

#endif
