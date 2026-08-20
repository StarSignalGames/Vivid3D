#version 450
#extension GL_GOOGLE_include_directive : require

#include "forward_contract.glsl"

layout(location = 0) in vec4 vColor;
layout(location = 1) in float vFade;
layout(location = 2) in vec2 vUV;
layout(location = 3) in float vTrail;
layout(location = 0) out vec4 outColor;

vec3 WarpSegmentColor(float t, float seed)
{
    float u = fract(t * 3.15 + seed * 2.7);
    vec3 cWhite = vec3(0.92, 0.95, 1.00);
    vec3 cBlue = vec3(0.06, 0.28, 1.00);
    vec3 cRed = vec3(1.00, 0.07, 0.05);
    vec3 cOrange = vec3(1.00, 0.48, 0.08);
    vec3 c0 = u < 0.25 ? cWhite : (u < 0.50 ? cBlue : (u < 0.75 ? cRed : cOrange));
    vec3 c1 = u < 0.25 ? cBlue : (u < 0.50 ? cRed : (u < 0.75 ? cOrange : cWhite));
    float edge = abs(fract(u * 4.0) - 0.5) * 2.0;
    float blend = smoothstep(0.78, 1.0, edge);
    return mix(c0, c1, blend * 0.35);
}

void main()
{
    if (vFade < 0.02)
        discard;

    float brightness = max(veForward.uParams[0].w, 0.0);
    float distBri = vColor.a * vFade;

    float r2 = dot(vUV, vUV);
    float dotMask = exp(-r2 * 5.2);
    float core = exp(-r2 * 14.0);
    vec3 stillCol = mix(vColor.rgb, vec3(0.88, 0.93, 1.0), 0.22);
    vec3 stillRgb = stillCol * (dotMask * 0.7 + core * 0.85) * brightness * distBri * 0.65;

    float t = clamp(vUV.x * 0.5 + 0.5, 0.0, 1.0);
    float across = abs(vUV.y);
    float shaft = 1.0 - smoothstep(0.16, 0.62, across);
    float ends = smoothstep(0.0, 0.03, t) * smoothstep(1.0, 0.97, t);
    float trailMask = shaft * ends;
    vec3 trailCol = WarpSegmentColor(t, vColor.a);
    vec3 trailRgb = trailCol * trailMask * 0.95;

    if (vTrail < 0.05)
    {
        if (r2 > 1.0)
            discard;
        outColor = vec4(stillRgb, 1.0);
        return;
    }

    if (trailMask < 0.02 && r2 > 1.0)
        discard;

    vec3 rgb = mix(stillRgb, trailRgb, clamp(vTrail, 0.0, 1.0));
    outColor = vec4(rgb, 1.0);
}
