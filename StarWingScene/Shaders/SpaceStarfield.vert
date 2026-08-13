#version 450
#extension GL_GOOGLE_include_directive : require

#include "forward_contract.glsl"

layout(location = 0) in vec3 aPosition;
layout(location = 2) in vec2 aUV;
layout(location = 4) in vec4 aColor;

layout(location = 0) out vec4 vColor;
layout(location = 1) out float vFade;

void main()
{
    vec3 worldCenter = (VE_FORWARD_MODEL * vec4(aPosition, 1.0)).xyz;
    vec3 toCamera = VE_FORWARD_CAMERA_POSITION - worldCenter;
    float dist = length(toCamera);
    vec3 forward = dist > 1e-4 ? (toCamera / dist) : vec3(0.0, 0.0, 1.0);

    // Camera-facing basis from the star toward the camera (updates every frame on rotate).
    vec3 worldUp = abs(forward.y) > 0.95 ? vec3(1.0, 0.0, 0.0) : vec3(0.0, 1.0, 0.0);
    vec3 camRight = normalize(cross(worldUp, forward));
    vec3 camUp = cross(forward, camRight);

    bool isNear = aColor.a >= 0.5;
    float bri = isNear ? (aColor.a - 0.5) * 2.0 : aColor.a * 2.0;
    bri = clamp(bri, 0.15, 1.0);

    float worldHalf = max(isNear ? veForward.uParams[2].x : veForward.uParams[1].x, 0.01) * bri;
    float angular = max(veForward.uParams[1].w, 0.0);
    float halfSize = max(worldHalf, dist * angular);
    if (isNear)
        halfSize = max(worldHalf, dist * angular * 0.35);

    // Cap so fly-by stars keep parallax but never become huge.
    float maxHalf = max(veForward.uParams[2].y, worldHalf);
    halfSize = min(halfSize, maxHalf);

    vec3 worldPos = worldCenter
        + camRight * (aUV.x * halfSize)
        + camUp    * (aUV.y * halfSize);

    float fadeNear = veForward.uParams[1].y;
    float fadeFar = max(veForward.uParams[1].z, fadeNear + 0.001);
    float fade = isNear
        ? 1.0
        : clamp((fadeFar - dist) / (fadeFar - fadeNear), 0.0, 1.0);
    fade = fade * fade * (3.0 - 2.0 * fade);

    vFade = fade;
    vColor = vec4(aColor.rgb, bri);
    gl_Position = VE_FORWARD_PROJECTION * VE_FORWARD_VIEW * vec4(worldPos, 1.0);
}
