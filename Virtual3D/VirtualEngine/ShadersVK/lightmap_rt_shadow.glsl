#ifndef LIGHTMAP_RT_SHADOW_GLSL
#define LIGHTMAP_RT_SHADOW_GLSL

// Realtime shadow sampling for lightmapped forward (baked irradiance × dynamic shadow).
// Descriptor layout matches MaterialForward: set1 = RTLight SSBO, set2 = shadow maps / CSM / VSM.
#include "volumetric_common.glsl"
#include "directional_csm.glsl"
#include "point_shadow_sample.glsl"
#include "soft_shadow_pcss.glsl"
#include "vsm_shadow.glsl"

layout(std430, set = 1, binding = 0) readonly buffer LmLights { RTLight lmLights[]; };
layout(set = 2, binding = 0) uniform samplerCube lmShadowCubes[16];
layout(set = 2, binding = 1) uniform sampler2D lmShadowMaps2D[16];

// Keep baked GI / ambient in umbra when dynamic casters darken the LM.
const float kLmDynShadowAmbientFloor = 0.18;

float LmTraditionalShadow(vec3 worldPos, vec3 normal, vec3 lightDirection, RTLight light)
{
    // PCSS for dynamic→lightmap (traditional depth cubes / 2D maps).
    if (light.Pad2 != 0 || light.ShadowMapIdx < 0 || light.ShadowMapIdx >= 16)
        return 1.0;
    float ndl = clamp(dot(normal, lightDirection), 0.0, 1.0);
    if (light.Type == 0) {
        float invResolution = max(light.ShadowTexelSizeX, 1.0 / 8192.0);
        float range = max(light.Range, 0.01);
        vec3 fromLight = worldPos - light.Position;
        float lightRadius = SoftShadowEffectiveLightRadiusLm(light.SourceRadius, range);
        return SoftShadowPointCubePcss(
            lmShadowCubes[light.ShadowMapIdx], fromLight, range, invResolution, lightRadius);
    }
    vec4 clip = light.ShadowProj * light.ShadowView * vec4(worldPos, 1.0);
    vec3 p = clip.xyz / max(clip.w, 0.00001);
    p.xy = p.xy * 0.5 + 0.5;
    if (any(lessThan(p, vec3(0.0))) || any(greaterThan(p, vec3(1.0)))) return 1.0;
    float bias = max(0.002 * (1.0 - ndl), 0.0005);
    vec2 texel = vec2(light.ShadowTexelSizeX, light.ShadowTexelSizeY);
    float viewDepth = max(abs(clip.w), 0.1);
    float lightRadius = SoftShadowEffectiveLightRadiusLm(light.SourceRadius, max(light.Range, 1.0));
    return SoftShadowMap2DPcss(
        lmShadowMaps2D[light.ShadowMapIdx], p, bias, texel, lightRadius, viewDepth);
}

mat4 LmCsmMatrix(DirectionalCsmEntry entry, int cascade)
{
    if (cascade == 0) return entry.cascadeViewProj0;
    if (cascade == 1) return entry.cascadeViewProj1;
    if (cascade == 2) return entry.cascadeViewProj2;
    return entry.cascadeViewProj3;
}

vec4 LmCsmParams(DirectionalCsmEntry entry, int cascade)
{
    if (cascade == 0) return entry.cascadeParams0;
    if (cascade == 1) return entry.cascadeParams1;
    if (cascade == 2) return entry.cascadeParams2;
    return entry.cascadeParams3;
}

int LmCsmCascade(float viewDepth, DirectionalCsmEntry entry)
{
    int count = clamp(int(entry.info.z + 0.5), 1, 4);
    if (count <= 1 || viewDepth <= entry.splits.x) return 0;
    if (count <= 2 || viewDepth <= entry.splits.y) return 1;
    if (count <= 3 || viewDepth <= entry.splits.z) return 2;
    return 3;
}

vec2 LmCsmAtlasOffset(int cascade)
{
    return vec2(float(cascade % 2), float(cascade / 2)) * 0.5;
}

float LmDirectionalCsmShadow(vec3 worldPos, vec3 normal, vec3 lightDirection, RTLight light, mat4 view)
{
    if (light.ShadowMapIdx < 0 || light.ShadowMapIdx >= 16)
        return 1.0;

    DirectionalCsmEntry entry = directionalCsm[light.ShadowMapIdx];
    if (entry.info.w < 0.5)
        return 1.0;

    float cosTheta = clamp(dot(normal, lightDirection), 0.0, 1.0);
    float sinTheta = sqrt(max(1.0 - cosTheta * cosTheta, 0.0));
    float tanTheta = min(sinTheta / max(cosTheta, 0.001), 4.0);
    float viewDepth = -(view * vec4(worldPos, 1.0)).z;
    int cascade = LmCsmCascade(viewDepth, entry);
    vec4 params = LmCsmParams(entry, cascade);
    float worldTexel = max(params.x, 1e-4);
    float normalOffset = worldTexel * (1.25 + 1.25 * tanTheta);
    vec3 samplePos = worldPos + normal * normalOffset;
    vec4 lightSpace = LmCsmMatrix(entry, cascade) * vec4(samplePos, 1.0);
    vec3 projected = lightSpace.xyz / max(lightSpace.w, 0.00001);
    projected.xy = projected.xy * 0.5 + 0.5;

    vec2 tileMin = LmCsmAtlasOffset(cascade);
    vec2 tileMax = tileMin + entry.info.xy;
    vec2 atlasUv = projected.xy * entry.info.xy + tileMin;
    if (atlasUv.x < tileMin.x || atlasUv.x > tileMax.x
        || atlasUv.y < tileMin.y || atlasUv.y > tileMax.y
        || projected.z < 0.0 || projected.z > 1.0)
        return 1.0;

    vec2 cascadeTexel = vec2(light.ShadowTexelSizeX, light.ShadowTexelSizeY);
    float bias = max(
        worldTexel * (0.65 + 0.35 * tanTheta) * max(params.y, 1e-7),
        1e-6);
    // Soft Vogel PCF over the cascade tile (contact-hardening via light radius).
    float lightRadius = SoftShadowEffectiveLightRadiusLm(light.SourceRadius, max(light.Range, 10.0));
    float searchScale = clamp(lightRadius / max(viewDepth, 0.5), 1.5, 8.0);
    vec2 halfTexel = cascadeTexel * 0.5;
    float visible = 0.0;
    const int kTaps = 16;
    for (int i = 0; i < kTaps; ++i) {
        vec2 o = SoftShadowVogel(i, kTaps) * cascadeTexel * searchScale;
        vec2 sampleUv = clamp(atlasUv + o, tileMin + halfTexel, tileMax - halfTexel);
        float depth = texture(lmShadowMaps2D[light.ShadowMapIdx], sampleUv).r;
        visible += projected.z - bias > depth ? 0.0 : 1.0;
    }
    return visible / float(kTaps);
}

float LmShadowVisibilityOne(vec3 worldPos, vec3 normal, vec3 lightDirection, RTLight light, mat4 view)
{
    if (light.ShadowMapIdx < 0)
        return 1.0;
    if (light.Pad2 == 1)
        return ShadowVsm(worldPos, normal, lightDirection, light);
    if (light.Pad2 == 2)
        return LmDirectionalCsmShadow(worldPos, normal, lightDirection, light, view);
    if (light.Pad2 != 0)
        return 1.0;
    return LmTraditionalShadow(worldPos, normal, lightDirection, light);
}

/// Soft visibility for dynamic casters; never fully kills baked ambient/GI.
float LmCombinedShadowVisibility(vec3 worldPos, vec3 normal, mat4 view, int lightCount)
{
    float vis = 1.0;
    int n = clamp(lightCount, 0, 16);
    for (int i = 0; i < n; ++i) {
        RTLight light = lmLights[i];
        if (light.ShadowMapIdx < 0)
            continue;

        vec3 L;
        if (light.Type == 1) {
            L = normalize(-light.Direction);
        } else {
            vec3 toLight = light.Position - worldPos;
            float dist = length(toLight);
            if (dist < 1e-5)
                continue;
            // Match point-cube shadow far (range*1.5); LM bake can still be lit past Range.
            if (light.Range > 0.0 && dist > SoftShadowPointCubeFar(light.Range))
                continue;
            L = toLight / dist;
            if (light.Type == 2) {
                float cosOuter = light.OuterAngle;
                float cosInner = light.InnerAngle;
                float cosAngle = dot(-L, normalize(light.Direction));
                float cone = clamp((cosAngle - cosOuter) / max(cosInner - cosOuter, 0.001), 0.0, 1.0);
                if (cone <= 0.0)
                    continue;
            }
        }

        float s = LmShadowVisibilityOne(worldPos, normal, L, light, view);
        s = mix(kLmDynShadowAmbientFloor, 1.0, clamp(s, 0.0, 1.0));
        vis *= s;
        if (vis <= kLmDynShadowAmbientFloor + 0.001)
            return kLmDynShadowAmbientFloor;
    }
    return vis;
}

#endif
