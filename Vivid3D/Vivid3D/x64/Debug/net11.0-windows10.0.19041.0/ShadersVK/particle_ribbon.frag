#version 460
#extension GL_EXT_nonuniform_qualifier : require

layout(location = 0) in vec4 vColor;
layout(location = 1) in vec2 vUV;
layout(location = 2) flat in uint vTexIndex;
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
    // Soft ribbon profile across strip width (core + soft edges).
    float x = abs(vUV.x * 2.0 - 1.0); // 0 center, 1 edges
    float soft = exp(-x * x * 4.5);
    float edge = 1.0 - smoothstep(0.55, 1.0, x);

    uint texIdx = vTexIndex;
    vec4 tex = texture(uTextures[nonuniformEXT(texIdx)], vUV);
    // Prefer procedural soft falloff; texture multiplies lightly if present.
    float texA = max(tex.a, soft);
    vec3 rgb = vColor.rgb * mix(vec3(1.0), tex.rgb, 0.35) * (0.65 + 0.85 * soft);
    float a = vColor.a * texA * edge;
    oColor = vec4(rgb, a);
    outOverlayLinearDepth = (a > 1e-4) ? particleLinearViewDepth() : kOverlayDepthClear;
}
