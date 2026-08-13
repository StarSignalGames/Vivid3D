#version 450
#extension GL_GOOGLE_include_directive : require

#include "atmosphere_common.glsl"

layout (location = 0) in vec3 vRayDir;
layout (location = 0) out vec4 outColor;

layout (set = 0, binding = 0) uniform samplerCube uSkybox;
layout (set = 0, binding = 1) uniform sampler3D uFroxelVolume;
layout (set = 0, binding = 2) uniform sampler2D uTransmittance;
layout (set = 0, binding = 3) uniform sampler2D uMultiScatter;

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
    float uPad0;
    float uPad1;
} push;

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

    if (any(isnan(skyColor)) || any(isinf(skyColor))) skyColor = vec3(0.0);

    vec3 volumetricLight = vec3(0.0);
    float transmittance = 1.0;
    if (push.uFroxelGridZ > 0) {
        vec2 froxelUV = gl_FragCoord.xy / push.uResolution;
        // Far integrated slice = full ray contribution through the froxel volume
        vec4 froxelSample = texture(uFroxelVolume, vec3(froxelUV, 1.0));
        volumetricLight = froxelSample.rgb;
        transmittance = froxelSample.a;
    }

    outColor = vec4(volumetricLight + skyColor * transmittance, 1.0);
}
