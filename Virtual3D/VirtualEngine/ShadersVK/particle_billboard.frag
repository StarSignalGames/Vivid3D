#version 460
#extension GL_EXT_nonuniform_qualifier : require

layout(location = 0) in vec4 vColor;
layout(location = 1) in vec2 vUV;
layout(location = 2) flat in uint vTexIndex;
layout(location = 3) flat in uint vTypeFlags;
layout(location = 4) in float vRainFar;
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
    vec4 tex = texture(uTextures[nonuniformEXT(vTexIndex)], vUV);
    bool isRain = (vTypeFlags & (1u << 11)) != 0u;
    if (isRain)
    {
        // Soft streak: near drops keep a readable core, far drops thin out so they don't
        // stack into a glowing curtain (additive blend).
        float x = abs(vUV.x * 2.0 - 1.0);
        float y = vUV.y;
        float aa = max(fwidth(x) * 1.15, 0.03);
        float halfW = mix(0.16, 0.055, clamp(vRainFar, 0.0, 1.0));
        float core = 1.0 - smoothstep(aa, halfW + aa, x);
        float head = smoothstep(0.0, 0.10, y) * smoothstep(1.0, 0.78, y);
        float a = clamp(vColor.a * core * head, 0.0, 1.0);
        oColor = vec4(vColor.rgb, a);
    }
    else
    {
        oColor = vColor * tex;
    }
    outOverlayLinearDepth = (oColor.a > 1e-4) ? particleLinearViewDepth() : kOverlayDepthClear;
}
