// Shared cloud-shadow cookie sample (bindings declared by the including shader).
// Expects: sampler2D uCloudShadow + std140 CloudShadowParams cloudShadow
// Do NOT put #version here — this file is #include'd.
//
// Cookie R = transmittance (1 = gap / open, 0 = under cloud).
// uCloudShadowStrength          — froxel sun shafts (inject/integrate)
// uCloudShadowDeferredStrength  — deferred surface sun (0 keeps CSM contrast)

float SampleCloudShadowCookieStrength(vec3 worldPos, float strength)
{
    if (strength < 1e-4)
        return 1.0;

    vec3 toSun = cloudShadow.uCloudShadowSunDir;
    float sunLen2 = dot(toSun, toSun);
    toSun = sunLen2 > 1e-8 ? normalize(toSun) : vec3(0.0, 1.0, 0.0);

    // Match cloud_shadow_project.comp: map UV is XZ of the ray origin on the
    // bottom plane (center.y - halfY - 80). HalfExtents.y is the volume half-height
    // (not XZ-expanded); HalfExtents.xz are already map-expanded on the CPU.
    float mapY = cloudShadow.uCloudShadowCenter.y
        - max(cloudShadow.uCloudShadowHalfExtents.y, 1.0) - 80.0;
    float denom = max(toSun.y, 0.05);
    float t = (mapY - worldPos.y) / denom;
    vec3 origin = worldPos + toSun * t;

    vec2 he = max(cloudShadow.uCloudShadowHalfExtents.xz, vec2(1.0));
    vec2 uv = (origin.xz - cloudShadow.uCloudShadowCenter.xz) / (he * 2.0) + 0.5;

    float edge = min(min(uv.x, 1.0 - uv.x), min(uv.y, 1.0 - uv.y));
    float edgeW = smoothstep(0.0, 0.03, edge);
    if (edgeW <= 1e-4)
        return 1.0;

    float T = textureLod(uCloudShadow, clamp(uv, vec2(0.0), vec2(1.0)), 0.0).r;
    // Keep Beer-Lambert mid-tones (thin clouds let light through); strength only
    // blends toward clear sky — do not crush with pow/smoothstep.
    T = clamp(T, 0.0, 1.0);
    return mix(1.0, T, clamp(strength, 0.0, 1.0) * edgeW);
}

float SampleCloudShadowCookie(vec3 worldPos)
{
    return SampleCloudShadowCookieStrength(worldPos, cloudShadow.uCloudShadowStrength);
}

float SampleCloudShadowCookieDeferred(vec3 worldPos)
{
    return SampleCloudShadowCookieStrength(worldPos, cloudShadow.uCloudShadowDeferredStrength);
}

/// Shaft-only contrast: gaps stay bright, thick cloud goes darker. Does not affect deferred/ground.
float SampleCloudShadowCookieShaft(vec3 worldPos, float contrast)
{
    float T = SampleCloudShadowCookie(worldPos);
    float k = max(contrast, 1.0);
    return pow(clamp(T, 0.0, 1.0), k);
}

