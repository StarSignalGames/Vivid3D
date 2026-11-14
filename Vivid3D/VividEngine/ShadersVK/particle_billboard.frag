#version 460
#extension GL_EXT_nonuniform_qualifier : require

layout(location = 0) in vec4 vColor;
layout(location = 1) in vec2 vUV;
layout(location = 2) flat in uint vTexIndex;
layout(location = 3) flat in uint vTypeFlags;
layout(location = 4) in float vRainFar;
layout(location = 5) in vec2 vRainAtlas;
layout(location = 6) in float vRainLit;
layout(location = 7) flat in uint vTwinkleSeed;
layout(location = 0) out vec4 oColor;
layout(location = 1) out float outOverlayLinearDepth;

const float kOverlayDepthClear = 9999.0;

layout(set = 1, binding = 0) uniform sampler2D uTextures[1024];
layout(set = 0, binding = 15) uniform sampler2D uSceneDepth;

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

float sceneSoftFade(float bandMeters, float biasMeters)
{
    vec2 uv = gl_FragCoord.xy / vec2(textureSize(uSceneDepth, 0));
    float rawDepth = textureLod(uSceneDepth, uv, 0.0).r;
    if (rawDepth >= 0.9999)
        return 1.0;
    float near = max(1e-3, uSim.uCameraRight.w);
    float far = max(near + 1e-3, uSim.uCameraUp.w);
    float zNdc = rawDepth * 2.0 - 1.0;
    float sceneLinear = (2.0 * near * far) / max(1e-4, (far + near - zNdc * (far - near)));
    float delta = sceneLinear - particleLinearViewDepth();
    return smoothstep(-max(0.0, biasMeters), max(0.08, bandMeters), delta);
}

// Twinkle (generic per-billboard option). Flags: bit 16 = on, bits 17-20 = amount (0..15), bits 21-24 = speed (0..15).
// Each particle has its own phase from vTwinkleSeed, so neighbours do not flash together. Brightness only.
float twinkleFactor(uint flags, uint seed)
{
    float amt = float((flags >> 17u) & 15u) / 15.0;
    float spd = 0.25 + float((flags >> 21u) & 15u) * 0.25;
    float ph = float(seed & 1023u) / 1024.0 * 6.2831853;
    float g = float((seed >> 10u) & 7u);
    float w1 = (1.3 + g * 0.37) * spd;
    float w2 = (3.1 + g * 0.53) * spd;
    float s = 0.6 * sin(uSim.uTime * w1 + ph) + 0.4 * sin(uSim.uTime * w2 + ph * 2.3);
    float p = 0.5 + 0.5 * s;
    p = p * p * p * p;
    // baseline dims a little, glints overshoot (same curve the old star twinkle used)
    return 1.0 - 0.55 * amt + 2.0 * amt * p;
}

void main()
{
    bool isRain = (vTypeFlags & (1u << 11)) != 0u;
    bool isMist = (vTypeFlags & (1u << 14)) != 0u;
    if (isRain)
    {
        // Garg/Nayar atlas cell. R=luminance, G=highlight, B=speckle, A=mask.
        // Inset UVs so wrap/filter does not bleed into the neighbouring lighting cell.
        vec2 atlasUv = vRainAtlas + mix(vec2(0.012), vec2(0.238), vUV);
        vec4 streak = textureLod(uTextures[nonuniformEXT(vTexIndex)], atlasUv, 0.0);
        float lum = max(streak.r, streak.g * 0.65);
        lum += streak.b * 0.35;
        float mask = streak.a;
        float farThin = mix(1.0, 0.42, clamp(vRainFar, 0.0, 1.0));
        // Garg/Nayar: a streak is a motion-blurred drop — bright head, faded tail.
        float head = smoothstep(0.02, 0.22, vUV.y);
        float tail = mix(0.22, 1.0, pow(clamp(vUV.y, 0.0, 1.0), 0.55));
        float profile = head * tail;
        // Soft depth: skip only for far outdoor streaks (42k quads). Under a roof/bridge
        // far rain sits behind the deck and must fade, or it draws through the underside.
        bool indoor = uSim.uRainMapOrigin.z > 0.5;
        float soft = (!indoor && vRainFar > 0.55) ? 1.0 : sceneSoftFade(0.55, 0.0);
        float a = clamp(vColor.a * mask * farThin * profile * soft, 0.0, 1.0);
        if (a < 0.004)
        {
            oColor = vec4(0.0);
            outOverlayLinearDepth = kOverlayDepthClear;
            return;
        }
        vec3 rgb = vColor.rgb * mix(vec3(0.58), vec3(1.02), clamp(lum, 0.0, 1.0));
        // Additive pipeline is SrcAlpha/One — leave RGB unpremultiplied.
        oColor = vec4(rgb, a);
    }
    else if (isMist)
    {
        vec2 warp = 0.07 * vec2(
            sin(uSim.uTime * 0.55 + vUV.y * 6.2831853),
            cos(uSim.uTime * 0.41 + vUV.x * 6.2831853));
        vec2 uv = clamp(vUV + warp, 0.02, 0.98);
        vec4 blob = texture(uTextures[nonuniformEXT(vTexIndex)], uv);
        float radial = 1.0 - smoothstep(0.12, 0.78, length(vUV * 2.0 - 1.0));
        float farThin = mix(1.0, 0.25, clamp(vRainFar, 0.0, 1.0));
        float soft = sceneSoftFade(0.70, 0.28);
        float a = clamp(vColor.a * blob.a * radial * farThin * soft, 0.0, 1.0);
        vec3 rgb = vColor.rgb * mix(0.55, 1.0, blob.r);
        oColor = vec4(rgb, a);
    }
    else if ((vTypeFlags & (1u << 12)) != 0u)
    {
        vec4 drop = texture(uTextures[nonuniformEXT(vTexIndex)], vUV);
        float r = length(vUV * 2.0 - 1.0);
        float mask = 1.0 - smoothstep(0.20, 0.82, r);
        float farThin = mix(1.0, 0.22, clamp(vRainFar, 0.0, 1.0));
        float soft = sceneSoftFade(0.45, 0.18);
        float a = clamp(vColor.a * drop.a * mask * farThin * soft, 0.0, 1.0);
        vec3 rgb = vColor.rgb * mix(vec3(0.70), vec3(1.0), drop.r);
        oColor = vec4(rgb, a);
    }
    else
    {
        // Generic billboards (muzzle flash, sparks): discard empty texels before ROP.
        // Additive stacks of large soft sprites are fill-rate bound — early-out is free FPS.
        vec4 tex = texture(uTextures[nonuniformEXT(vTexIndex)], vUV);
        vec4 c = vColor * tex;
        float a = c.a;
        if (a < 0.004 && max(c.r, max(c.g, c.b)) < 0.004)
        {
            oColor = vec4(0.0);
            outOverlayLinearDepth = kOverlayDepthClear;
            return;
        }
        if ((vTypeFlags & (1u << 16)) != 0u)
            c.rgb *= twinkleFactor(vTypeFlags, vTwinkleSeed);
        oColor = c;
    }
    outOverlayLinearDepth = (oColor.a > 1e-4)
        ? max(0.05, particleLinearViewDepth() - ((isMist || (vTypeFlags & (1u << 12)) != 0u) ? 0.55 : 0.0))
        : kOverlayDepthClear;
}
