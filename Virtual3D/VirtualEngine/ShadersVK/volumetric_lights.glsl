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

float Shadow2DVolumetric(vec3 worldPos, vec3 L_world, RTLight light) {
    if (light.ShadowMapIdx < 0 || light.ShadowMapIdx >= 16) return 1.0;

    vec3 toLight = normalize(L_world);
    const float biasWorld = 0.05;
    vec3 biasedPos = worldPos + toLight * biasWorld;

    vec4 lightSpace = light.ShadowProj * light.ShadowView * vec4(biasedPos, 1.0);
    vec3 projCoords = lightSpace.xyz / max(lightSpace.w, 0.00001);
    projCoords.xy = projCoords.xy * 0.5 + 0.5;
    projCoords.z = clamp(projCoords.z, 0.0, 1.0);
    if (projCoords.x < 0.0 || projCoords.x > 1.0 || projCoords.y < 0.0 || projCoords.y > 1.0)
        return 1.0;

    float bias = 0.0005;
    float shadow = 0.0;
    vec2 texelSize = 1.0 / vec2(textureSize(uShadowMaps2D[light.ShadowMapIdx], 0));
    for (int x = -1; x <= 1; ++x) {
        for (int y = -1; y <= 1; ++y) {
            float pcfDepth = texture(uShadowMaps2D[light.ShadowMapIdx], projCoords.xy + vec2(x, y) * texelSize).r;
            shadow += (projCoords.z - bias > pcfDepth) ? 1.0 : 0.0;
        }
    }
    return 1.0 - (shadow / 9.0);
}

float volumetricShadowAt(vec3 worldPos, RTLight light) {
    if (light.Type == 2) {
        vec3 lightVec = light.Position - worldPos;
        float dist = length(lightVec);
        if (dist < 1e-4) return 1.0;
        return Shadow2DVolumetric(worldPos, lightVec / dist, light);
    }
    if (light.Type == 0) {
        return ShadowPointVolumetric(worldPos, light);
    }
    if (light.Type == 1) {
        // Sun shafts handled by epipolar pass — do not cookie-modulate froxel integrate.
        return 1.0;
    }
    return 1.0;
}

float volumetricOcclusionAt(vec3 worldPos, vec3 camPos, int lightCount, float volFar) {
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

        float sh = volumetricShadowAt(worldPos, light);
        unshadowedLuma += luma;
        shadowedLuma += luma * sh;

        if (light.Type == 1) {
            anyDirectional = true;
            dirCookie = min(dirCookie, sh);
        }
    }
    if (unshadowedLuma < 1e-6) return 1.0;

    float occ = clamp(shadowedLuma / unshadowedLuma, 0.0, 1.0);
    // Cookie must win over other volumetric lights so shafts stay visible.
    if (anyDirectional)
        occ = min(occ, dirCookie);
    return occ;
}
