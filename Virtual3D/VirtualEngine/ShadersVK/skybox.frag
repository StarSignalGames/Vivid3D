#version 450
#extension GL_GOOGLE_include_directive : require

#include "atmosphere_common.glsl"
#ifndef VOLUMETRIC_SKYBOX
#define VOLUMETRIC_SKYBOX 0
#endif
#if VOLUMETRIC_SKYBOX
#include "volumetric_common.glsl"
#endif

layout (location = 0) noperspective in vec3 vRayDir;
layout (location = 0) out vec4 outColor;

layout (set = 0, binding = 0) uniform samplerCube uSkybox;
layout (set = 0, binding = 1) uniform sampler3D uFroxelVolume;
layout (set = 0, binding = 2) uniform sampler2D uTransmittance;
layout (set = 0, binding = 3) uniform sampler2D uMultiScatter;
// 1× depth — used when Scene MSAA is off.
layout (set = 0, binding = 4) uniform sampler2D uDepth1x;
// MSAA depth after all opaque (mesh + terrain). Clear samples = true sky.
layout (set = 0, binding = 5) uniform sampler2DMS uDepthMS;

layout(push_constant) uniform Constants {
    mat4 uProjection;
    mat4 uView;
    vec2 uResolution;
    int uFroxelGridZ;
    int uEnvironmentMode; // 0 cubemap, 1 color, 2 pbr sky
    vec3 uEnvironmentColor;
    float uEnvironmentColorPad;
    vec3 uSunDir;
    float uSunDiscIntensity;
    vec3 uMoonDir;
    float uMoonDiscIntensity;
    vec3 uMoonTint;
    float uMoonPhase;
    float uNightFactor;
    float uStarSeed;
    float uMsaaSamples; // 1 = off; 2/4/8 = scene MSAA
    float uPad1;
    float uNearPlane;
    float uFarPlane;
} push;

float SkyCoverage()
{
    ivec2 p = ivec2(gl_FragCoord.xy);
    int msaa = int(push.uMsaaSamples + 0.5);
    if (msaa <= 1) {
        float d = texelFetch(uDepth1x, p, 0).r;
        return d >= 0.999999 ? 1.0 : 0.0;
    }

    // Constant bound — AMD hangs on non-uniform fragment loops.
    const int kMaxMsaa = 8;
    int n = min(msaa, kMaxMsaa);
    float clear = 0.0;
    for (int s = 0; s < kMaxMsaa; ++s) {
        if (s >= n) break;
        if (texelFetch(uDepthMS, p, s).r >= 0.999999)
            clear += 1.0;
    }
    return clear / float(n);
}

void main()
{
    vec3 ray = normalize(vRayDir);
    vec3 skyColor;

    if (push.uEnvironmentMode == 1) {
        skyColor = push.uEnvironmentColor;
    } else if (push.uEnvironmentMode == 2) {
        vec3 sunDir = normalize(push.uSunDir);
        vec3 moonDir = normalize(push.uMoonDir);

        if (ray.y < 0.0) {
            // No geo below camera — fill with ground + horizon blend (not empty void / stars underfoot).
            vec3 horizonRay = normalize(vec3(ray.x, 0.02, ray.z));
            vec3 horizonCol = atmSkyLuminance(uTransmittance, uMultiScatter, horizonRay, sunDir, 16);
            skyColor = atmBelowHorizon(ray, horizonCol, push.uNightFactor);
        } else {
            skyColor = atmSkyLuminance(uTransmittance, uMultiScatter, ray, sunDir, 28);
            // Only draw discs when looking at sky and body is near/above horizon
            if (sunDir.y > -0.02)
                skyColor += atmSunDisc(ray, sunDir, push.uSunDiscIntensity);
            if (moonDir.y > -0.05)
                skyColor += atmMoonDisc(ray, moonDir, push.uMoonPhase, push.uMoonDiscIntensity, push.uMoonTint);
            skyColor += atmProceduralStars(ray, push.uNightFactor, push.uStarSeed);
        }
    } else {
        skyColor = textureLod(uSkybox, ray, 0.0).rgb;
    }

    if (any(isnan(skyColor))) skyColor = vec3(0.0);
    // Clamp Inf HDR (sun/hot spots) — do not black the whole pixel.
    skyColor = clamp(skyColor, vec3(0.0), vec3(65504.0));

    vec3 volumetricLight = vec3(0.0);
    float transmittance = 1.0;
#if VOLUMETRIC_SKYBOX
    if (push.uFroxelGridZ > 0) {
        vec2 froxelUV = gl_FragCoord.xy / push.uResolution;
        // This pixel is sky. A mesh-centered froxel stops its ray early and leaves
        // a low-res halo; only sky-centered cells may tint this pixel. z=1 keeps
        // the same far-edge sample as before (do not switch to the slice center).
        float skyDepth = 1.0;
        int msaa = int(push.uMsaaSamples + 0.5);
        if (msaa <= 1) {
            ivec2 p = ivec2(gl_FragCoord.xy);
            skyDepth = texelFetch(uDepth1x, p, 0).r;
        }
        vec4 froxelSample = sampleFroxelMatched(uFroxelVolume, uDepth1x, froxelUV, 1.0, skyDepth);
        // Cleared volume is (0,0,0,0). Treating that as T=1 shows the raw HDR,
        // which tonemaps white for one frame when the opening shot looks up.
        // T=0 was the black frame. A mid transmittance stays in the fogged range.
        bool empty = froxelSample.a < 1e-4 && dot(froxelSample.rgb, froxelSample.rgb) < 1e-8;
        if (empty) {
            transmittance = mix(0.62, 0.34, clamp(ray.y, 0.0, 1.0));
        } else {
            volumetricLight = froxelSample.rgb;
            transmittance = max(froxelSample.a, 0.0);
        }
        // Cut frame: history was dropped, so this integrate is unsmoothed. An
        // un-extinguished sample (T near 1) or a raw sun spike whites the sky.
        if (push.uPad1 > 0.5) {
            float capT = mix(0.62, 0.34, clamp(ray.y, 0.0, 1.0));
            if (transmittance > 0.82) {
                volumetricLight *= capT / max(transmittance, 1e-3);
                transmittance = capT;
            }
            float skyL = max(dot(skyColor, vec3(0.2126, 0.7152, 0.0722)), 0.05);
            float volL = dot(volumetricLight, vec3(0.2126, 0.7152, 0.0722));
            if (volL > skyL)
                volumetricLight *= skyL / volL;
        }
    }
#endif

    float skyW = SkyCoverage();
    if (skyW < 1e-4)
        discard;

    // Alpha = sky fraction of MSAA samples still clear after opaque (mesh + terrain).
    // Blend: SrcAlpha / OneMinusSrcAlpha → lit*(1-skyW) + sky*skyW.
    outColor = vec4(volumetricLight + skyColor * transmittance, skyW);
}
