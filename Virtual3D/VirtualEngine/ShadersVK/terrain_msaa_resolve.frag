#version 450

// Resolve MSAA terrain G-buffer into the 1× G-buffer (LoadOp Load).
// Uncovered samples become coverage in velocity.z so skybox/lighting match vis MSAA.

layout(set = 0, binding = 0) uniform sampler2DMS uLitMS;
layout(set = 0, binding = 1) uniform sampler2DMS uAlbedoMS;
layout(set = 0, binding = 2) uniform sampler2DMS uNormalMS;
layout(set = 0, binding = 3) uniform sampler2DMS uVelocityMS;
layout(set = 0, binding = 4) uniform sampler2DMS uLinearDepthMS;

layout(push_constant) uniform Constants {
    uint uMsaaSamples;
} push;

layout(location = 0) out vec4 outLitColor;
layout(location = 1) out vec4 outAlbedoRough;
layout(location = 2) out vec4 outNormalMetallic;
layout(location = 3) out vec4 outVelocityAO;
layout(location = 4) out float outLinearDepth;

void main()
{
    const int kMaxMsaa = 8;
    int sampleCount = int(min(push.uMsaaSamples, uint(kMaxMsaa)));
    ivec2 p = ivec2(gl_FragCoord.xy);

    vec4 accLit = vec4(0.0);
    vec4 accAlbedo = vec4(0.0);
    vec4 accNormal = vec4(0.0);
    vec4 accVel = vec4(0.0);
    float accDepth = 0.0;
    int hits = 0;

    for (int s = 0; s < kMaxMsaa; ++s) {
        if (s >= sampleCount) break;
        float ld = texelFetch(uLinearDepthMS, p, s).r;
        if (ld <= 0.0)
            continue;
        hits++;
        accLit += texelFetch(uLitMS, p, s);
        accAlbedo += texelFetch(uAlbedoMS, p, s);
        accNormal += texelFetch(uNormalMS, p, s);
        accVel += texelFetch(uVelocityMS, p, s);
        accDepth += ld;
    }

    if (hits == 0)
        discard;

    float inv = 1.0 / float(hits);

    outLitColor = accLit * inv;
    outAlbedoRough = accAlbedo * inv;
    vec3 avgN = normalize(accNormal.xyz * inv * 2.0 - 1.0);
    outNormalMetallic = vec4(avgN * 0.5 + 0.5, accNormal.w * inv);

    // Full coverage — sky AA comes from MSAA depth clear fraction after all opaque.
    vec4 vel = accVel * inv;
    float skip = vel.z < 0.0 ? 1.0 : 0.0;
    vel.z = skip > 0.5 ? -1.0 : 1.0;
    outVelocityAO = vel;
    outLinearDepth = accDepth * inv;
}
