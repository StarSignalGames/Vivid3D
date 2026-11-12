#version 460

// Procedural lightning:
// - 1 GPU instance = 1 branch strip (16 instances max per particle)
// - vertexCount = LightningMaxSegments * 2 per instance
// - Extra.xyz = branchGrowDuration, holdDuration, fadeOutDuration (seconds)

struct ParticleFull
{
    vec4 Position;
    vec4 Velocity;
    vec4 Color;
    float Age;
    float MaxAge;
    float Size;
    uint TypeFlags;
    uint ParentIndex;
    uint SegmentIndex;
    uint EmitterId;
    uint TextureIndex;
    vec4 Extra;
};

layout(std430, set = 0, binding = 0) readonly buffer Particles
{
    ParticleFull Particles[];
} gParticles;

layout(std430, set = 0, binding = 7) readonly buffer AliveLightning
{
    uint Indices[];
} gAlive;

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

layout(location = 0) out vec4 vColor;
layout(location = 1) out vec2 vUV;
layout(location = 2) out vec4 vGlow;
layout(location = 3) out float vLifeFade;

const uint MAX_BRANCH_SLOTS = 16u;
const float NODE_COUNT_F = 32.0;

vec3 safeNormalize(vec3 v, vec3 fallback)
{
    float l2 = dot(v, v);
    if (l2 < 1e-10) return fallback;
    return v * inversesqrt(l2);
}

uint wang_hash(uint seed)
{
    seed = (seed ^ 61u) ^ (seed >> 16u);
    seed *= 9u;
    seed = seed ^ (seed >> 4u);
    seed *= 0x27d4eb2du;
    seed = seed ^ (seed >> 15u);
    return seed;
}

vec3 unpackRgb(uint packed)
{
    return vec3(
        float((packed >> 16) & 255u) / 255.0,
        float((packed >> 8) & 255u) / 255.0,
        float(packed & 255u) / 255.0);
}

vec3 boltPoint(vec3 origin, vec3 targetOffset, vec3 perp1, vec3 perp2, uint seed, float t, float amp, float chaos, float ageAmp)
{
    vec3 base = origin + targetOffset * t;

    float envelope = 1.0 - abs(t * 2.0 - 1.0);
    float midBulge = pow(envelope, 0.78);

    float d = 0.0;
    float freq = 5.5;
    float a = 1.0;
    uint s = seed;
    for (int o = 0; o < 3; o++)
    {
        float ph = float(wang_hash(s)) * (1.0 / 4294967295.0) * 6.2831853;
        d += sin(t * freq * 6.2831853 + ph) * a;
        freq *= 2.05;
        a *= 0.52;
        s = wang_hash(s);
    }

    float d2 = 0.0;
    freq = 4.5;
    a = 1.0;
    s = seed ^ 0x9E3779B9u;
    for (int o = 0; o < 2; o++)
    {
        float ph = float(wang_hash(s)) * (1.0 / 4294967295.0) * 6.2831853;
        d2 += sin(t * freq * 6.2831853 + ph) * a;
        freq *= 2.1;
        a *= 0.55;
        s = wang_hash(s);
    }

    float chaosN = clamp(chaos * 0.08, 0.0, 1.0);
    float chaosScale = mix(0.3, 0.85, chaosN);

    vec3 disp = (perp1 * d + perp2 * d2) * (amp * chaosScale * 0.28 * midBulge);
    disp *= ageAmp;
    return base + disp;
}

vec3 branchTarget(vec3 scaledTarget, vec3 dir, vec3 perp1, vec3 perp2, uint seed, uint branchSlot, uint branchCount)
{
    if (branchSlot == 0u)
        return scaledTarget;

    float len = length(scaledTarget);
    if (len < 1e-5)
        return scaledTarget;

    uint bSeed = seed ^ (branchSlot * 19349663u);
    float planeAng = float(wang_hash(bSeed) & 0xFFFFu) / 65535.0 * 6.2831853;
    float tilt = (0.18 + 0.32 * float(branchSlot) / max(1.0, float(branchCount - 1u)));
    tilt *= 0.7 + 0.3 * float(wang_hash(bSeed ^ 0x9E3779B9u) & 0xFFFFu) / 65535.0;
    vec3 off = (perp1 * cos(planeAng) + perp2 * sin(planeAng)) * tilt;
    vec3 bDir = safeNormalize(dir + off, dir);
    float bLen = len * (0.55 + 0.35 * float(wang_hash(bSeed ^ 0x517CC1B7u) & 0xFFFFu) / 65535.0);
    return bDir * bLen;
}

void emitHidden(vec3 origin)
{
    gl_Position = uSim.uViewProj * vec4(origin, 1.0);
    vColor = vec4(0.0);
    vGlow = vec4(0.0);
    vLifeFade = 0.0;
    vUV = vec2(0.0);
}

void main()
{
    uint branchSlot = gl_InstanceIndex % MAX_BRANCH_SLOTS;
    uint particleSlot = gl_InstanceIndex / MAX_BRANCH_SLOTS;
    uint aliveIndex = gAlive.Indices[particleSlot];
    ParticleFull p = gParticles.Particles[aliveIndex];

    vec3 origin = p.Position.xyz;

    uint seed = p.ParentIndex & 0x0FFFFFFFu;
    uint branchCount = ((p.ParentIndex >> 28) & 0xFu) + 1u;
    branchCount = min(branchCount, MAX_BRANCH_SLOTS);
    seed = seed ^ (branchCount * 9781u);

    if (branchSlot >= branchCount)
    {
        emitHidden(origin);
        return;
    }

    vec3 targetOffset = p.Velocity.xyz;
    float segmentLength = max(0.01, p.Velocity.w);

    float amp = clamp(max(0.0, p.Position.w), 0.0, 1.25);
    float chaos = float((p.EmitterId >> 16) & 0xFFFFu) * 0.001;
    chaos = clamp(chaos, 0.0, 20.0);

    float lengthScale = clamp(segmentLength / 0.25, 0.35, 3.0);
    vec3 scaledTarget = targetOffset * lengthScale;

    vec3 dir = safeNormalize(scaledTarget, vec3(0.0, 1.0, 0.0));
    vec3 up = abs(dir.y) > 0.85 ? vec3(1.0, 0.0, 0.0) : vec3(0.0, 1.0, 0.0);
    vec3 perp1 = safeNormalize(cross(dir, up), vec3(1.0, 0.0, 0.0));
    vec3 perp2 = cross(dir, perp1);

    vec3 branchOff = branchTarget(scaledTarget, dir, perp1, perp2, seed, branchSlot, branchCount);
    uint branchSeed = seed ^ (branchSlot * 747796405u);

    float node = floor(float(gl_VertexIndex) * 0.5);
    float t = node / (NODE_COUNT_F - 1.0);
    float dt = 1.0 / (NODE_COUNT_F - 1.0);

    float ageS = max(0.0, p.Age);
    float growDur = max(0.01, p.Extra.x);
    float holdDur = max(0.0, p.Extra.y);
    float fadeDur = max(0.05, p.Extra.z);

    float growProgress = clamp(ageS / growDur, 0.0, 1.0);
    float branchStep = growProgress * float(branchCount - 1u);
    float visibleCountF = 1.0 + branchStep;
    uint visibleBase = uint(floor(visibleCountF + 1e-4));
    float newestFrac = clamp(visibleCountF - float(visibleBase), 0.0, 1.0);

    bool branchActive = branchSlot < visibleBase
        || (branchSlot == visibleBase && newestFrac > 0.001 && visibleBase < branchCount);
    float branchSoft = (branchSlot < visibleBase)
        ? 1.0
        : smoothstep(0.0, 1.0, newestFrac);

    if (!branchActive)
    {
        emitHidden(origin);
        return;
    }

    // Quick fade-in, slower fade-out.
    float appear = smoothstep(0.0, growDur * 0.35, ageS);
    float fadeStart = growDur + holdDur;
    float fadeOut = 1.0 - smoothstep(0.0, fadeDur, max(0.0, ageS - fadeStart));
    fadeOut = pow(fadeOut, 1.35);
    float lifeFade = appear * fadeOut * branchSoft;
    vLifeFade = lifeFade;

    if (lifeFade < 0.001)
    {
        emitHidden(origin);
        return;
    }

    float ageAmp = mix(1.0, 0.15, smoothstep(fadeStart, fadeStart + fadeDur, ageS));

    vec3 c0 = boltPoint(origin, branchOff, perp1, perp2, branchSeed, t, amp, chaos, ageAmp);
    vec3 c1 = boltPoint(origin, branchOff, perp1, perp2, branchSeed, min(1.0, t + dt), amp, chaos, ageAmp);
    vec3 tangent = safeNormalize(c1 - c0, safeNormalize(branchOff, dir));

    vec3 toCam = safeNormalize(uSim.uCameraPosition.xyz - c0, uSim.uCameraRight.xyz);
    vec3 right = safeNormalize(cross(tangent, toCam), perp1);

    float taper = mix(1.0, 0.2, t);
    float halfW = max(0.0025, p.Size) * 1.5 * taper;
    float side = (gl_VertexIndex & 1) == 0 ? -1.0 : 1.0;
    vec3 worldPos = c0 + right * (halfW * side);

    gl_Position = uSim.uViewProj * vec4(worldPos, 1.0);
    vColor = vec4(p.Color.rgb, p.Color.a * lifeFade);
    vUV = vec2((gl_VertexIndex & 1) == 0 ? 0.0 : 1.0, t);
    vGlow = vec4(unpackRgb(p.SegmentIndex), float((p.SegmentIndex >> 24) & 255u) / 255.0);
}
