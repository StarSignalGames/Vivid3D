#version 450
#extension GL_GOOGLE_include_directive : require

#include "forward_contract.glsl"

layout(location = 0) in vec3 aPosition;
layout(location = 2) in vec2 aUV;
layout(location = 4) in vec4 aColor;

layout(location = 0) out vec4 vColor;
layout(location = 1) out float vFade;
layout(location = 2) out vec2 vUV;
layout(location = 3) out float vTrail;

void main()
{
    vec3 worldCenter = (VE_FORWARD_MODEL * vec4(aPosition, 1.0)).xyz;
    vec3 cam = VE_FORWARD_CAMERA_POSITION;
    float dist = max(length(cam - worldCenter), 0.001);

    float bri = clamp(aColor.a, 0.2, 1.0);
    float angular = max(veForward.uParams[1].w, 0.0012);
    float maxHalf = max(veForward.uParams[2].y, 4.0);
    float halfSize = min(dist * angular, maxHalf);

    vec3 towardCam = (cam - worldCenter) / dist;
    vec3 worldUp = abs(towardCam.y) > 0.95 ? vec3(1.0, 0.0, 0.0) : vec3(0.0, 1.0, 0.0);
    vec3 camRight = normalize(cross(worldUp, towardCam));
    vec3 camUp = cross(towardCam, camRight);

    float speed01 = clamp(veForward.uParams[2].z, 0.0, 1.25);
    float thresh = max(veForward.uParams[2].w, 0.0);
    float wantStreak = smoothstep(0.40, 0.72, bri);
    float trail = smoothstep(thresh, thresh + 0.22, speed01) * wantStreak;

    vec4 clipCurr = VE_FORWARD_PROJECTION * VE_FORWARD_VIEW * vec4(worldCenter, 1.0);
    vec4 clipPrev = VE_FORWARD_PROJECTION * VE_FORWARD_PREV_VIEW * vec4(worldCenter, 1.0);

    vec3 worldPos = worldCenter
        + camRight * (aUV.x * halfSize)
        + camUp * (aUV.y * halfSize);
    vec4 clip = VE_FORWARD_PROJECTION * VE_FORWARD_VIEW * vec4(worldPos, 1.0);

    float dt = max(veForward.uParams[3].x, 1.0 / 1000.0);
    float shutter = max(veForward.uParams[2].x, 0.008);

    if (trail > 0.04 && clipCurr.w > 1e-4 && clipPrev.w > 1e-4)
    {
        vec2 ndcCurr = clipCurr.xy / clipCurr.w;
        vec2 ndcPrev = clipPrev.xy / clipPrev.w;
        vec2 delta = ndcCurr - ndcPrev;
        float dlen = length(delta);
        vec2 vel = delta / dt;
        float speedNdc = length(vel);
        if (dlen < 0.45 && speedNdc > 0.04)
        {
            vec2 dir = vel / speedNdc;
            vec2 perp = vec2(-dir.y, dir.x);
            // Rigid trail: head locked to this pixel, length = velocity × shutter (not one frame).
            float mag = clamp(speedNdc * shutter * mix(0.45, 1.0, bri), 0.0, 0.11);
            float u = aUV.x * 0.5 + 0.5;
            vec2 ndc = mix(ndcCurr - dir * mag, ndcCurr, u) + perp * (aUV.y * 0.00165);
            clip = vec4(ndc * clipCurr.w, clipCurr.z, clipCurr.w);
        }
        else
        {
            trail = 0.0;
        }
    }

    float bubble = max(veForward.uParams[1].z, 1.0);
    float wrapStart = max(veForward.uParams[1].y, bubble * 0.88);
    float wrapFade = clamp((bubble - dist) / max(bubble - wrapStart, 0.001), 0.0, 1.0);
    wrapFade = wrapFade * wrapFade * (3.0 - 2.0 * wrapFade);
    float proxBri = mix(0.4, 1.2, pow(clamp(1.0 - dist / bubble, 0.0, 1.0), 0.5));

    vFade = wrapFade * proxBri;
    vColor = vec4(aColor.rgb, bri);
    vUV = aUV;
    vTrail = trail;

    if (clip.w > 0.0)
    {
        float ndcZ = clip.z / clip.w;
        if (ndcZ > 0.998)
            clip.z = clip.w * 0.998;
    }
    gl_Position = clip;
}
