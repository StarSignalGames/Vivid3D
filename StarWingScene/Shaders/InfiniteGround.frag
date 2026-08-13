#version 450
#extension GL_EXT_nonuniform_qualifier : require
#extension GL_GOOGLE_include_directive : require

#include "forward_contract.glsl"

layout(location = 0) in vec3 vWorldPosCamRel;
layout(location = 0) out vec4 outColor;

vec3 SrgbToLinear(vec3 c)
{
    return mix(c / 12.92, pow((c + 0.055) / 1.055, vec3(2.4)), step(0.04045, c));
}

void main()
{
    // Reconstruct absolute world position after precise camera-relative interpolation.
    vec3 vWorldPosition = vWorldPosCamRel + VE_FORWARD_CAMERA_POSITION;

    float fadeStartHeights = max(veForward.uParams[2].x, 0.05);
    float bandCount = veForward.uParams[2].y;
    float bandBias = max(veForward.uParams[2].z, 0.25);

    // Screen distance below the horizon falls off as 1/depth, so the gradient is built on
    // that ratio rather than on depth itself. Measuring the start in camera heights keeps
    // the blocks spread across the visible ground at any altitude.
    float cameraHeight = max(VE_FORWARD_CAMERA_POSITION.y - vWorldPosition.y, 0.001);
    float viewDepth = max(-(VE_FORWARD_VIEW * vec4(vWorldPosition, 1.0)).z, 0.001);
    float nearDepth = cameraHeight * fadeStartHeights;
    float fade = clamp(1.0 - nearDepth / viewDepth, 0.0, 1.0);

    if (bandCount >= 2.0)
    {
        // Quantising a biased fade is what staggers the blocks: bandBias above 1 packs the
        // steps towards the horizon, so near blocks stay tall while far ones thin out.
        // Bands span 0..1 inclusive so the nearest block is the ground colour and the last
        // one at the horizon is the full bright haze colour.
        float biased = pow(fade, bandBias);
        float band = min(floor(biased * bandCount), bandCount - 1.0);
        fade = pow(band / (bandCount - 1.0), 1.0 / bandBias);
    }

    vec3 groundColor = mix(
        SrgbToLinear(veForward.uParams[0].rgb),
        SrgbToLinear(veForward.uParams[1].rgb),
        fade) * veForward.uParams[3].x;

    float shadowVisibility = 1.0;
    vec3 groundNormal = vec3(0.0, 1.0, 0.0);
    for (int i = 0; i < VE_FORWARD_LIGHT_COUNT; ++i)
    {
        RTLight light = veLights[i];
        // VSM (Pad2 == 1) is not exposed to custom forward shaders yet.
        // Traditional shadows and directional CSM (Pad2 == 2) are supported.
        if (light.ShadowMapIdx < 0 || light.Pad2 == 1)
            continue;

        // Punctual lights only shadow within their own range; sampling beyond it would
        // stamp their falloff volume across the whole plane.
        if (light.Type != 1
            && length(light.Position - vWorldPosition) >= max(light.Range, 0.01))
            continue;

        vec3 lightDirection = light.Type == 1
            ? normalize(-light.Direction)
            : normalize(light.Position - vWorldPosition);
        if (dot(groundNormal, lightDirection) <= 0.0)
            continue;

        shadowVisibility = min(
            shadowVisibility,
            VEForwardShadowVisibility(vWorldPosition, groundNormal, lightDirection, light));
    }

    float shadowStrength = clamp(veForward.uParams[2].w, 0.0, 1.0);
    groundColor *= mix(1.0, shadowVisibility, shadowStrength);
    outColor = vec4(groundColor, 1.0);
}
