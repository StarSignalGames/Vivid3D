// Shadow sampling for volumetric integrate (include after shadow samplers + LightBuffer).

#include "volumetric_scatter.glsl"

// Cloud→ground cookie (shadow descriptor set bindings 8–9; set 0 in integrate).
layout(set = 0, binding = 8) uniform sampler2D uCloudShadow;
layout(std140, set = 0, binding = 9) uniform CloudShadowParams {
    vec3 uCloudShadowCenter;
    float uCloudShadowStrength;
    vec3 uCloudShadowHalfExtents;
    float uCloudShadowDeferredStrength;
    vec3 uCloudShadowSunDir;
    float uCloudShadowPad1;
} cloudShadow;

#include "cloud_shadow_cookie.glsl"

float interleavedGradientNoise(vec2 p) {
    return fract(52.9829189 * fract(dot(p, vec2(0.06711056, 0.00583715))));
}

// Prefer blue-noise when a sampler is provided by the include site.
float volumetricBlueNoise(ivec2 coord, int frame, int sliceZ) {
#if defined(VOLUMETRIC_HAS_BLUE_NOISE)
    ivec2 bn = (coord + ivec2(sliceZ * 17, frame * 23)) & 63;
    return texelFetch(uBlueNoise, bn, 0).r;
#else
    return interleavedGradientNoise(vec2(coord) + vec2(sliceZ, frame) * 0.37);
#endif
}

float ShadowPointVolumetric(vec3 worldPos, RTLight light) {
    if (light.ShadowMapIdx < 0 || light.ShadowMapIdx >= 16) return 1.0;

    float lightFar = max(light.Range, 0.11);
    vec3 toLight = normalize(light.Position - worldPos);

    const float biasWorld = 0.05;
    vec3 biasedPos = worldPos + toLight * biasWorld;

    vec3 fragToLight = biasedPos - light.Position;
    float currentDepth = length(fragToLight) / lightFar;
    vec3 dir = normalize(fragToLight);
    float closestDepth = texture(uShadowMaps[light.ShadowMapIdx], dir).r;

    float bias = max(biasWorld / lightFar, 0.0002);
    return (currentDepth - bias > closestDepth) ? 0.0 : 1.0;
}

// soft 0 = 1-tap hard, soft 1 = wide Vogel PCF + depth soft-compare.
// Soft penumbra pushes shadow edges above froxel Nyquist (Unity VolumetricLighting / Hillaire).
float Shadow2DVolumetric(vec3 worldPos, vec3 L_world, RTLight light, vec2 dither, float soft) {
    if (light.ShadowMapIdx < 0 || light.ShadowMapIdx >= 16) return 1.0;

    vec3 toLight = normalize(L_world);
    const float biasWorld = 0.035;
    vec3 biasedPos = worldPos + toLight * biasWorld;

    vec4 lightSpace = light.ShadowProj * light.ShadowView * vec4(biasedPos, 1.0);
    vec3 projCoords = lightSpace.xyz / max(lightSpace.w, 0.00001);
    projCoords.xy = projCoords.xy * 0.5 + 0.5;
    projCoords.z = clamp(projCoords.z, 0.0, 1.0);
    if (projCoords.x < 0.0 || projCoords.x > 1.0 || projCoords.y < 0.0 || projCoords.y > 1.0)
        return 1.0;

    const float spotNear = 0.1;
    float viewDepth = max(abs(lightSpace.w), spotNear);
    float bias = max(0.003 * spotNear / (viewDepth * viewDepth), 1e-6);

    vec2 texel = 1.0 / vec2(textureSize(uShadowMaps2D[light.ShadowMapIdx], 0));
    soft = clamp(soft, 0.0, 1.0);

    // Depth soft-compare: converts binary shadow edges into a gradient (anti-banding).
    float penumbraZ = mix(1e-5, mix(0.0015, 0.012, soft), soft) * (1.0 + viewDepth * 0.015);

    // Vogel/golden-angle disk — irregular pattern avoids grid-aligned banding.
    float ang = dither.x * 6.2831853;
    float radius = mix(0.4, 3.0, soft) * (1.0 + soft * dither.y * 0.4);

    int taps = soft < 0.08 ? 1 : (soft < 0.35 ? 4 : 8);
    float shadow = 0.0;
    for (int i = 0; i < taps; i++) {
        float fi = float(i) + 0.5;
        float r = sqrt(fi / float(taps));
        float theta = fi * 2.39996323 + ang; // golden angle
        vec2 rot = vec2(cos(theta), sin(theta)) * r;
        vec2 uv = projCoords.xy + rot * texel * radius;
        float closest = texture(uShadowMaps2D[light.ShadowMapIdx], uv).r;
        float z = projCoords.z - bias;
        // Soft comparison instead of hard step — key for solid shafts in froxels.
        shadow += 1.0 - smoothstep(closest, closest + penumbraZ, z);
    }
    return shadow / float(taps);
}

float volumetricShadowAt(vec3 worldPos, RTLight light, vec2 dither, float soft) {
    if (light.Type == 2) {
        vec3 lightVec = light.Position - worldPos;
        float dist = length(lightVec);
        if (dist < 1e-4) return 1.0;
        return Shadow2DVolumetric(worldPos, lightVec / dist, light, dither, soft);
    }
    if (light.Type == 0) {
        return ShadowPointVolumetric(worldPos, light);
    }
    if (light.Type == 1) {
        return 1.0;
    }
    return 1.0;
}

float applyVolumetricShadowContrast(float occ, float contrast, float floorOcc) {
    occ = clamp(occ, 0.0, 1.0);
    // Contrast must affect hard (near-binary) occlusion too — pow() alone is a no-op on 0/1.
    // Map artist [0.5..4] → shaft darkness in full shadow + midtone curve for soft edges.
    float t = clamp((contrast - 0.5) / 3.5, 0.0, 1.0);
    float dark = mix(max(floorOcc, 0.42), min(floorOcc, 0.02), t);
    float p = mix(1.0, 3.5, t);
    return mix(dark, 1.0, pow(occ, p));
}

float volumetricOcclusionAt(
    vec3 worldPos,
    vec3 camPos,
    int lightCount,
    float volFar,
    vec2 dither,
    float soft,
    float contrast,
    float floorOcc)
{
    float unshadowedLuma = 0.0;
    float shadowedLuma = 0.0;
    bool anyDirectional = false;
    float dirCookie = 1.0;

    for (int i = 0; i < lightCount; i++) {
        RTLight light = lights[i];
        if (light.IsVolumetric == 0) continue;

        vec3 contrib = evalVolumetricScatter(worldPos, camPos, lightCount, volFar, i);
        float luma = volumetricScatterLuma(contrib);
        if (luma <= 0.0) continue;

        float sh = volumetricShadowAt(worldPos, light, dither, soft);
        unshadowedLuma += luma;
        shadowedLuma += luma * sh;

        if (light.Type == 1) {
            anyDirectional = true;
            dirCookie = min(dirCookie, sh);
        }
    }
    if (unshadowedLuma < 1e-6) return 1.0;

    float occ = clamp(shadowedLuma / unshadowedLuma, 0.0, 1.0);
    if (anyDirectional)
        occ = min(occ, dirCookie);
    return applyVolumetricShadowContrast(occ, contrast, floorOcc);
}
