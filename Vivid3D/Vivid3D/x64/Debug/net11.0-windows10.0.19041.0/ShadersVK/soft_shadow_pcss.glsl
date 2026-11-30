#ifndef SOFT_SHADOW_PCSS_GLSL
#define SOFT_SHADOW_PCSS_GLSL

#include "point_shadow_sample.glsl"

// Shadow sampling rewrite (point cube + spot 2D PCSS).
//
// Conventions (must match the shadow-map writers):
//   Point cube texel  = radial distance from light / SoftShadowPointCubeFar(range)
//   Spot 2D texel     = projected depth in [0,1] (same convention as before)
//
// Method (Fernando 2005 PCSS, with a Vogel disk and per-pixel IGN rotation):
//   1. Normal-offset the lookup point along the light-facing normal, scaled by the
//      world size of one shadow texel at that distance. Stops acne without a big
//      constant bias.
//   2. Slope-scaled depth bias in world units, also in texel units.
//   3. Blocker search over a disk sized by the light radius.
//   4. Penumbra = (dReceiver - dBlocker) * lightRadius / dBlocker   (similar triangles)
//   5. PCF over a Vogel disk of that angular/tangent radius, rotated per pixel.
//
// Radial storage means the receiver depth is the same for every tap, so there is no
// plane projection and no per-tap depth error.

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

// Interleaved gradient noise (Jimenez 2014). Must use SCREEN pixel coords.
float SoftShadowIgn(vec2 p)
{
    return fract(52.9829189 * fract(dot(p, vec2(0.06711056, 0.00583715))));
}

void SoftShadowTierParams(float softTier, out int taps, out float radiusTexels)
{
    if (softTier < 0.5) {
        taps = 1;
        radiusTexels = 0.0;
    } else if (softTier < 1.5) {
        taps = 8;
        radiusTexels = 1.5;
    } else if (softTier < 2.5) {
        taps = 12;
        radiusTexels = 1.5;
    } else {
        taps = 20;
        radiusTexels = 1.5;
    }
}

// Orthonormal tangent frame around a unit direction.
void SoftShadowBasis(vec3 d, out vec3 t, out vec3 b)
{
    vec3 h = abs(d.y) < 0.99 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0);
    t = normalize(cross(h, d));
    b = cross(d, t);
}

// Stored cube depth (normalized radial distance). Empty texels read as far.
float SoftShadowCubeDepth(samplerCube shadowMap, samplerCube shadowMapStatic, bool useStatic, vec3 dir)
{
    float d = textureLod(shadowMap, dir, 0.0).r;
    if (useStatic)
        d = min(d, textureLod(shadowMapStatic, dir, 0.0).r);
    return d <= 0.0 ? 1.0 : d;
}

float SoftShadowFetchCubeDepth(samplerCube shadowMap, samplerCube shadowMapStatic, bool useStatic, vec3 dir)
{
    return SoftShadowCubeDepth(shadowMap, shadowMapStatic, useStatic, dir);
}

float SoftShadowCompareCube(samplerCube shadowMap, samplerCube shadowMapStatic, bool useStatic, vec3 dir, float zReceiver)
{
    return zReceiver <= SoftShadowCubeDepth(shadowMap, shadowMapStatic, useStatic, dir) ? 1.0 : 0.0;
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
    float shadowFar = SoftShadowPointCubeFar(range);
    float dist = length(fromLight);
    if (dist <= 1e-5 || dist >= shadowFar)
        return 1.0;

    float res = max(invResolution, 1.0 / 8192.0);     // 1 / cube face size
    // A cube face spans 90 deg, so one texel is about 2/res in tangent units.
    float texelWorld = dist * res * 2.0;

    vec3 dir = fromLight / dist;

    // Normal offset toward the light, scaled by the texel size (not the camera).
    vec3 nLight = vec3(0.0, 0.0, 0.0);
    float nLen2 = dot(receiverNormal, receiverNormal);
    if (nLen2 > 1e-6) {
        nLight = receiverNormal * inversesqrt(nLen2);
        if (dot(nLight, dir) > 0.0)
            nLight = -nLight;               // face the light
    }
    float cosTheta = clamp(-dot(nLight, dir), 0.0, 1.0);
    vec3 pos = fromLight + nLight * texelWorld * 1.0;

    float dist2 = length(pos);
    if (dist2 <= 1e-5 || dist2 >= shadowFar)
        return 1.0;
    vec3 dir2 = pos / dist2;

    // Slope-scaled world bias, clamped so grazing angles don't blow up.
    float tanTheta = sqrt(max(1.0 - cosTheta * cosTheta, 0.0)) / max(cosTheta, 0.2);
    float biasWorld = texelWorld * (0.5 + min(tanTheta, 3.0) * 0.5);
    biasWorld = max(biasWorld, userBiasWorld);
    biasWorld = min(biasWorld, 0.05);

    float zRecv = max(dist2 - biasWorld, 0.0) / shadowFar;

    int taps;
    float radiusTexels;
    SoftShadowTierParams(softTier, taps, radiusTexels);

    // Hard path: one lookup.
    if (taps <= 1) {
        return SoftShadowCompareCube(shadowMap, shadowMapStatic, useStatic, dir2, zRecv);
    }

    vec3 t, b;
    SoftShadowBasis(dir2, t, b);

    float phi = SoftShadowIgn(gl_FragCoord.xy) * 6.28318530718;

    // Tangent-space size of the light source, as seen from the receiver.
    float lightAng = lightRadiusWorld / max(dist2, 0.05);

    // ---- 1. Blocker search ----
    float searchAng = max(lightAng * 2.0, texelWorld / dist2 * radiusTexels);
    float blockerSum = 0.0;
    float blockerCount = 0.0;
    for (int i = 0; i < 8; i++) {
        vec2 o = SoftShadowVogel(i, 8, phi) * searchAng;
        vec3 tapDir = normalize(dir2 + t * o.x + b * o.y);
        float dBlock = SoftShadowCubeDepth(shadowMap, shadowMapStatic, useStatic, tapDir) * shadowFar;
        if (dBlock < dist2 - biasWorld) {
            blockerSum += dBlock;
            blockerCount += 1.0;
        }
    }
    if (blockerCount < 0.5)
        return 1.0;                           // nothing in front: fully lit
    float dBlocker = blockerSum / blockerCount;

    // ---- 2. Penumbra (similar triangles) ----
    float penumbraWorld = (dist2 - dBlocker) * lightRadiusWorld / max(dBlocker, 0.05);
    float filterAng = max(penumbraWorld / dist2, texelWorld / dist2 * radiusTexels);
    filterAng = min(filterAng, searchAng * 2.0);

    // ---- 3. PCF over the penumbra ----
    float lit = 0.0;
    for (int i = 0; i < taps; i++) {
        vec2 o = SoftShadowVogel(i, taps, phi) * filterAng;
        vec3 tapDir = normalize(dir2 + t * o.x + b * o.y);
        lit += SoftShadowCompareCube(shadowMap, shadowMapStatic, useStatic, tapDir, zRecv);
    }
    return lit / float(taps);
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
        softTier, shadowMapStatic, useStatic, userBiasWorld, /*receiverNormal*/ vec3(0.0));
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
        softTier, shadowMapStatic, useStatic, /*userBiasWorld*/ 0.0, vec3(0.0));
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
        /*softTier*/ 2.0, shadowMap, false, 0.0, vec3(0.0));
}

// ---- Spot / 2D shadow maps -------------------------------------------------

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

    float zRecv = projCoords.z - bias;

    if (taps <= 1) {
        float d = texture(shadowMap, projCoords.xy).r;
        return zRecv > d ? 0.0 : 1.0;
    }

    float phi = SoftShadowIgn(gl_FragCoord.xy) * 6.28318530718;

    // Blocker search (texel units).
    float searchRadius = max(radiusTexels * 2.0, 2.0);
    float blockerSum = 0.0;
    float blockerCount = 0.0;
    for (int i = 0; i < 8; i++) {
        vec2 o = SoftShadowVogel(i, 8, phi) * searchRadius * texelSize;
        float d = texture(shadowMap, projCoords.xy + o).r;
        if (d < zRecv) {
            blockerSum += d;
            blockerCount += 1.0;
        }
    }
    if (blockerCount < 0.5)
        return 1.0;
    float zBlocker = blockerSum / blockerCount;

    // Penumbra in depth space; light size maps through the receiver view depth.
    float penumbra = (zRecv - zBlocker) / max(zBlocker, 1e-4);
    float radius = clamp(penumbra * max(lightRadiusWorld, 0.0) / max(receiverViewDepth, 0.1) * 40.0,
                         radiusTexels, 12.0);

    float lit = 0.0;
    for (int i = 0; i < taps; i++) {
        vec2 o = SoftShadowVogel(i, taps, phi) * radius * texelSize;
        float d = texture(shadowMap, projCoords.xy + o).r;
        lit += (zRecv > d) ? 0.0 : 1.0;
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
