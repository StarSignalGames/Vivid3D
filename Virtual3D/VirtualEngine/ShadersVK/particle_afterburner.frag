#version 460

// Side-on: tube sheath + shock rings (unchanged look).
// Head-on: soft discs ⊥ exhaust face the camera and fill the body; tube rings thicken.

layout(location = 0) in vec4 vCoreColor;
layout(location = 1) in vec4 vGlowColor;
layout(location = 2) in float vAlong01;
layout(location = 3) in float vAround01;
layout(location = 4) in float vRadial01;
layout(location = 5) flat in float vShell;
layout(location = 6) flat in float vIsDisc;
layout(location = 7) in vec4 vDiamonds;
layout(location = 8) in vec4 vStyle;
layout(location = 9) in float vViewDepth;
layout(location = 10) in vec3 vWorldNormal;
layout(location = 11) in vec3 vViewDir;
layout(location = 12) flat in float vHeadOn;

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

layout(set = 0, binding = 15) uniform sampler2D uSceneDepth;

layout(location = 0) out vec4 outColor;
layout(location = 1) out float outOverlayLinearDepth;

const float kOverlayDepthClear = 9999.0;

float saturate(float x) { return clamp(x, 0.0, 1.0); }

float hash11(float p)
{
    p = fract(p * 0.1031);
    p *= p + 33.33;
    p *= p + p;
    return fract(p);
}

float hash21(vec2 p)
{
    p = fract(p * vec2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return fract(p.x * p.y);
}

float valueNoise(vec2 p)
{
    vec2 i = floor(p);
    vec2 f = fract(p);
    float a = hash21(i);
    float b = hash21(i + vec2(1.0, 0.0));
    float c = hash21(i + vec2(0.0, 1.0));
    float d = hash21(i + vec2(1.0, 1.0));
    vec2 u = f * f * (3.0 - 2.0 * f);
    return mix(mix(a, b, u.x), mix(c, d, u.x), u.y);
}

vec3 neon(float intensity, vec3 color)
{
    float ramp = saturate(intensity);
    vec3 outCol = vec3(0.0);
    ramp *= ramp;
    outCol += pow(max(color, vec3(0.001)), vec3(3.0)) * ramp;
    ramp *= ramp;
    outCol += color * ramp;
    ramp *= ramp;
    outCol += vec3(1.0) * ramp;
    return outCol;
}

float softDepthFade(float particleViewDepth, float softMeters, float along01)
{
    vec2 uv = gl_FragCoord.xy / vec2(textureSize(uSceneDepth, 0));
    float rawDepth = textureLod(uSceneDepth, uv, 0.0).r;
    if (rawDepth >= 0.9999)
        return 1.0;

    float near = max(1e-3, uSim.uCameraRight.w);
    float far = max(near + 1e-3, uSim.uCameraUp.w);
    float zNdc = rawDepth * 2.0 - 1.0;
    float sceneLinear = (2.0 * near * far) / max(1e-4, (far + near - zNdc * (far - near)));
    float delta = sceneLinear - particleViewDepth;

    // From behind, the whole plume covers the engine in screen space. A hairline
    // depth compare then strobes. Keep anything within 20cm of the hull visible.
    float biasM = 0.20;
    float band = max(softMeters, 0.08);
    float fade = saturate((delta + biasM) / band);

    float nozzleEase = 1.0 - smoothstep(0.0, 0.20, along01);
    return mix(fade, 1.0, nozzleEase * 0.85);
}

float shockRings(float along01, float count, float width, float brightness, float sharpScale)
{
    if (count < 0.5 || brightness <= 1e-4)
        return 0.0;

    float n = clamp(count, 1.0, 16.0);
    float phase = along01 * n * 6.28318530718 - 1.2;
    float wave = 0.5 + 0.5 * sin(phase);
    float sharp = mix(14.0, 4.0, saturate((width - 0.03) / 0.17)) * sharpScale;
    sharp = max(sharp, 2.0);
    float rings = pow(wave, sharp);
    rings *= 1.0 - smoothstep(0.55, 0.95, along01);
    rings *= smoothstep(0.02, 0.12, along01);
    return rings * brightness;
}

void main()
{
    float along = clamp(vAlong01, 0.0, 1.0);
    float around = vAround01;
    float radial = clamp(vRadial01, 0.0, 1.0);
    float emissive = vStyle.x;
    float opacity = vStyle.y;
    float soft = vStyle.z;
    bool additive = vStyle.w < 0.5;
    bool isCore = vShell > 0.5;
    bool isDisc = vIsDisc > 0.5;

    vec3 N = normalize(vWorldNormal);
    vec3 V = normalize(vViewDir);
    float ndv = saturate(abs(dot(N, V)));
    float headOn = saturate(vHeadOn);

    float lengthFade = pow(1.0 - along, 0.65);
    lengthFade *= smoothstep(1.0, 0.90, along);

    float flickSpeed = max(0.0, vDiamonds.w);
    float flowMod = 1.0;
    float pulse = 1.0;
    if (flickSpeed > 1e-3)
    {
        float scroll = uSim.uTime * (1.1 + flickSpeed * 0.05);
        float flow = valueNoise(vec2(around * 3.0 + radial * 2.0, along * 4.0 - scroll));
        flowMod = mix(0.94, 1.06, flow);
        float h = hash11(floor(uSim.uTime * flickSpeed * 0.25));
        pulse = mix(0.92, 1.08, h);
    }

    float sheath;
    float shocks;

    if (isDisc)
    {
        // Discs are for the chase/head-on fill. Use the stable exhaust-vs-camera
        // term — per-pixel ndv on a disc is fine, but mixing with tube ndv is not.
        float facing = mix(pow(ndv, 1.15), 1.0, headOn);
        float disc = pow(saturate(1.0 - radial), isCore ? 1.05 : 1.35);
        disc *= smoothstep(1.0, 0.72, radial);
        sheath = disc * facing * mix(lengthFade, 1.0, 0.35) * flowMod * pulse;
        sheath *= isCore ? 1.25 : 1.05;
        shocks = shockRings(along, vDiamonds.x, vDiamonds.y, vDiamonds.z, 0.45);
        shocks *= disc * facing * (isCore ? 0.9 : 0.4) * flowMod * pulse;
    }
    else
    {
        float fresnelAmt = isCore ? 1.85 : 1.35;
        float fresnel = pow(1.0 - ndv, fresnelAmt);
        float rimAmp = isCore ? 1.55 : 1.25;
        float rimPow = isCore ? 1.55 : 1.1;
        float rim = saturate(pow(saturate((1.0 - fresnel) * rimAmp), rimPow));
        rim = max(rim, isCore ? 0.12 : 0.42);

        // Do not use per-pixel grazing as "looking down the barrel" — from behind
        // the tube walls are edge-on and that term chatters every frame.
        float headProxy = headOn;
        float orificeBoost = mix(1.0, 2.1, headProxy);
        float sharpScale = mix(1.0, 0.35, headProxy);

        shocks = shockRings(along, vDiamonds.x, vDiamonds.y, vDiamonds.z, sharpScale);
        shocks *= isCore ? 1.0 : 0.50;
        shocks *= lengthFade * flowMod * pulse;
        shocks *= mix(0.80, 1.0, rim);
        shocks *= mix(1.0, 0.55, headProxy);

        sheath = lengthFade * rim * flowMod * pulse * orificeBoost;
        sheath *= isCore ? 1.15 : 0.95;
        if (isCore)
        {
            float wallFill = mix(0.15, 1.0, pow(ndv, 1.25));
            wallFill = mix(wallFill, 1.0, headProxy);
            sheath *= wallFill;
        }
        sheath *= mix(1.0, 1.35, headProxy);
    }

    float intensity = sheath * 0.95 + shocks * (isDisc ? 0.85 : 1.15);

    float alpha = opacity * intensity;
    alpha *= isCore ? (0.65 + 0.45 * vCoreColor.a) : (0.50 + 0.55 * vGlowColor.a);
    alpha = saturate(alpha);
    alpha *= softDepthFade(vViewDepth, soft, along);

    vec3 base = isCore ? vCoreColor.rgb : vGlowColor.rgb;
    float heat = (isCore ? 0.62 : 0.40) + sheath * 0.50 + shocks * 0.65;
    heat *= emissive * pulse;
    vec3 rgb = neon(heat, base);
    rgb = mix(rgb, vec3(1.0), saturate(shocks * (isCore ? 0.50 : 0.22)));

    if (additive)
        outColor = vec4(rgb * alpha, alpha * 0.25);
    else
        outColor = vec4(rgb, alpha);

    outOverlayLinearDepth = (alpha > 1e-4) ? vViewDepth : kOverlayDepthClear;
}
