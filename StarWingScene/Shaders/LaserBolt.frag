#version 450
#extension GL_GOOGLE_include_directive : require

#include "forward_contract.glsl"

layout(location = 0) in vec2 vUV;
layout(location = 0) out vec4 outColor;

void main()
{
    // Parameter0.rgb scales the laser hue; Parameter0.w is linear brightness.
    // Keep peak HDR modest so tonemap does not crush the red into gray/white.
    vec3 tint = max(veForward.uParams[0].rgb, vec3(0.0));
    // Bias toward pure red so a washed/default param still reads as a red bolt.
    tint = mix(vec3(1.0, 0.04, 0.02), tint, 0.65);
    tint.g = min(tint.g, tint.r * 0.12);
    tint.b = min(tint.b, tint.r * 0.08);

    float brightness = max(veForward.uParams[0].w, 0.0);

    float along = 1.0 - abs(vUV.y * 2.0 - 1.0);
    along = along * along;
    float radial = 1.0 - abs(vUV.x * 2.0 - 1.0);
    radial = clamp(radial, 0.0, 1.0);
    radial = radial * radial;

    float core = 0.35 + 0.85 * along + 0.45 * radial;
    vec3 rgb = tint * brightness * core;
    outColor = vec4(rgb, 1.0);
}
