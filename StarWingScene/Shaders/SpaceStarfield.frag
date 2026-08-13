#version 450
#extension GL_GOOGLE_include_directive : require

#include "forward_contract.glsl"

layout(location = 0) in vec4 vColor;
layout(location = 1) in float vFade;
layout(location = 0) out vec4 outColor;

void main()
{
    if (vFade < 0.02)
        discard;

    float brightness = max(veForward.uParams[0].w, 0.0);
    // Opaque: fade modulates RGB, not alpha — avoids translucent depth sparkle.
    vec3 rgb = veForward.uParams[0].rgb * vColor.rgb * brightness * vColor.a * vFade;
    outColor = vec4(rgb, 1.0);
}
