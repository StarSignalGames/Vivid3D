#version 460
#extension GL_EXT_nonuniform_qualifier : require

layout(location = 0) in vec4 vColor;
layout(location = 1) in vec2 vUV;
layout(location = 2) in vec4 vGlow;
layout(location = 3) in float vLifeFade;
layout(location = 0) out vec4 oColor;
layout(location = 1) out float outOverlayLinearDepth;

const float kOverlayDepthClear = 9999.0;

layout(set = 1, binding = 0) uniform sampler2D uTextures[1024];

layout(std140, set = 0, binding = 8) uniform SimParams
{
    float uDeltaTime;
    float uTime;
    uint  uFrameIndex;
    uint  uRandomSeed;
    vec4  uGravityDrag;
    vec4  uCameraPosition;
    vec4  uCameraRight;
    vec4  uCameraUp;
    mat4  uViewProj;
    uint  uActiveEmitterCount;
    uint  uTotalParticleCapacity;
    uint  uParticleTextureIndex;
    uint  _pad1;
} uSim;

float particleLinearViewDepth()
{
    float near = max(1e-3, uSim.uCameraRight.w);
    float far = max(near + 1e-3, uSim.uCameraUp.w);
    float zNdc = gl_FragCoord.z * 2.0 - 1.0;
    return (2.0 * near * far) / max(1e-4, (far + near - zNdc * (far - near)));
}

void main()
{
    if (vLifeFade < 0.001 || vColor.a < 0.001)
    {
        discard;
        return;
    }

    float x = abs(vUV.x * 2.0 - 1.0);
    float core = exp(-x * 14.0);
    float glow = exp(-x * 2.8);

    float along = vUV.y;
    float tipFade = smoothstep(0.0, 0.16, along) * smoothstep(0.0, 0.22, 1.0 - along);

    float s = sin(uSim.uTime * 88.0 + along * 15.0) * sin(uSim.uTime * 53.0 + along * 8.0);
    float pulse = mix(0.88, 1.0, abs(s));
    pulse = mix(pulse, 1.0, vLifeFade * 0.75);

    vec3 coreRgb = vColor.rgb;
    float glowStrength = max(0.05, vGlow.a) * mix(0.25, 1.0, vLifeFade);
    vec3 glowRgb = mix(vColor.rgb, vGlow.rgb, 0.88);
    vec3 rgb = (coreRgb * (core * 3.6) + glowRgb * (glow * 1.7 * glowStrength)) * pulse;

    float bodyAlpha = core * 1.1 + glow * 0.45 * glowStrength;
    float a = vColor.a * tipFade * bodyAlpha;
    oColor = vec4(rgb, a);
    outOverlayLinearDepth = (a > 1e-4) ? particleLinearViewDepth() : kOverlayDepthClear;
}
