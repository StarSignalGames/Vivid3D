#version 460
#extension GL_EXT_nonuniform_qualifier : require

layout(location = 0) in vec4 vColor;
layout(location = 1) in vec2 vUV;
layout(location = 2) flat in uint vTexIndex;
layout(location = 3) flat in uint vTypeFlags;
layout(location = 4) in float vRainFar;
layout(location = 5) in vec2 vRainAtlas;
layout(location = 6) in float vRainLit;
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
    float uFrameDelta;
    vec4  uWindIntensity;
    vec4  uRainBoxCenter;
    vec4  uRainBoxHalfExtents;
    vec4  uRainMapOrigin;
    vec4  uRainLight;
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
    bool isRain = (vTypeFlags & (1u << 11)) != 0u;
    if (isRain)
    {
        // Garg/Nayar atlas cell. R=luminance, G=highlight, B=speckle, A=mask.
        // Inset UVs so wrap/filter does not bleed into the neighbouring lighting cell.
        vec2 atlasUv = vRainAtlas + mix(vec2(0.012), vec2(0.238), vUV);
        vec4 streak = texture(uTextures[nonuniformEXT(vTexIndex)], atlasUv);
        float lum = max(streak.r, streak.g * 0.65);
        lum += streak.b * 0.35;
        float mask = streak.a;
        float farThin = mix(1.0, 0.58, clamp(vRainFar, 0.0, 1.0));
        float a = clamp(vColor.a * mask * farThin, 0.0, 1.0);
        vec3 rgb = vColor.rgb * mix(vec3(0.58), vec3(1.02), clamp(lum, 0.0, 1.0));
        // Additive pipeline is SrcAlpha/One — leave RGB unpremultiplied.
        oColor = vec4(rgb, a);
    }
    else
    {
        vec4 tex = texture(uTextures[nonuniformEXT(vTexIndex)], vUV);
        oColor = vColor * tex;
    }
    outOverlayLinearDepth = (oColor.a > 1e-4) ? particleLinearViewDepth() : kOverlayDepthClear;
}
