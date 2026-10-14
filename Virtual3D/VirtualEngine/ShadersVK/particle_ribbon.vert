#version 460

// Modern camera-facing ribbon / streak:
// - 1 instance = 1 moving streak head (alive ribbon index)
// - vertexCount = RibbonMaxNodes * 2  (triangle strip: left/right per spine node)
// - Spine = live tip (particle Position) + ring-buffer of committed past positions
// - Extrusion is camera-facing so ribbons stay visible from any angle

struct ParticleFull
{
    vec4 Position;   // xyz head, w nodeSpacing
    vec4 Velocity;   // xyz motion, w trailDrag
    vec4 Color;      // start / head color
    float Age;
    float MaxAge;
    float Size;      // half-width at head
    uint TypeFlags;
    uint ParentIndex;  // packed end RGB (0xRRGGBB)
    // SegmentIndex packing:
    //   bits 0-15  = stiffness * 1000
    //   bits 16-23 = history write cursor (newest COMMIT)
    //   bits 24-31 = filled commit count
    uint SegmentIndex;
    uint EmitterId;
    uint TextureIndex;
    vec4 Extra;
};

layout(std430, set = 0, binding = 0) readonly buffer Particles
{
    ParticleFull Particles[];
} gParticles;

layout(std430, set = 0, binding = 6) readonly buffer AliveRibbons
{
    uint Indices[];
} gAlive;

layout(std430, set = 0, binding = 12) readonly buffer RibbonHistory
{
    // Flat array: particleIndex * RibbonMaxNodes + slot  (COMMITTED samples only)
    vec4 Nodes[];
} gRibbonHistory;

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
layout(location = 2) flat out uint vTexIndex;

const uint RIBBON_MAX_NODES = 100u;
// Must match ParticleTopologyConstants.RibbonHistorySlots.
const uint RIBBON_HISTORY_SLOTS = 8192u;

vec3 safeNormalize(vec3 v, vec3 fallback)
{
    float l2 = dot(v, v);
    if (l2 < 1e-10) return fallback;
    return v * inversesqrt(l2);
}

vec3 unpackEndRgb(uint packed)
{
    float r = float((packed >> 16) & 255u) * (1.0 / 255.0);
    float g = float((packed >> 8)  & 255u) * (1.0 / 255.0);
    float b = float( packed        & 255u) * (1.0 / 255.0);
    return vec3(r, g, b);
}

// spineAge 0 = live tip, 1..filled = committed history (1 = newest commit).
vec3 spinePos(vec3 tip, uint histBase, uint cursor, uint filled, uint spineAge)
{
    if (spineAge == 0u)
        return tip;
    uint sampleCount = max(1u, filled);
    uint commitAge = min(spineAge - 1u, sampleCount - 1u); // 0 = newest commit
    uint slot = (cursor + RIBBON_MAX_NODES - commitAge) % RIBBON_MAX_NODES;
    return gRibbonHistory.Nodes[histBase + slot].xyz;
}

// History Node.w = sim time at commit. Tip uses current uTime (age 0).
float spineSampleTime(uint histBase, uint cursor, uint filled, uint spineAge, float tipTime)
{
    if (spineAge == 0u)
        return tipTime;
    uint sampleCount = max(1u, filled);
    uint commitAge = min(spineAge - 1u, sampleCount - 1u);
    uint slot = (cursor + RIBBON_MAX_NODES - commitAge) % RIBBON_MAX_NODES;
    return gRibbonHistory.Nodes[histBase + slot].w;
}

void main()
{
    uint aliveIndex = gAlive.Indices[gl_InstanceIndex];
    ParticleFull p = gParticles.Particles[aliveIndex];

    float node = floor(float(gl_VertexIndex) * 0.5);
    uint nodeIndex = uint(node);

    float stiffness = clamp(float(p.SegmentIndex & 0xFFFFu) * 0.001, 0.05, 1.5);
    uint cursor = (p.SegmentIndex >> 16) & 0xFFu;
    uint filled = clamp((p.SegmentIndex >> 24) & 0xFFu, 0u, RIBBON_MAX_NODES);
    uint histBase = (aliveIndex % RIBBON_HISTORY_SLOTS) * RIBBON_MAX_NODES;

    // Spine length = live tip + committed samples. Cap at strip budget.
    uint spineCount = min(RIBBON_MAX_NODES, filled + 1u);
    bool activeNode = nodeIndex < spineCount;
    uint age0 = min(nodeIndex, spineCount - 1u);
    uint age1 = min(nodeIndex + 1u, spineCount - 1u);

    vec3 tip = p.Position.xyz;
    vec3 dirFallback = safeNormalize(p.Velocity.xyz, vec3(0.0, 1.0, 0.0));
    float spacing = max(0.01, p.Position.w);

    vec3 c0 = spinePos(tip, histBase, cursor, filled, age0);
    vec3 c1 = spinePos(tip, histBase, cursor, filled, age1);

    // Last spine node has age1 == age0, so c0 == c1. Using world -Z as a stub
    // there made a NodeSpacing spike flicker at the far end every wrap.
    if (age0 + 1u >= spineCount && age0 > 0u)
        c1 = spinePos(tip, histBase, cursor, filled, age0 - 1u);

    if (filled <= 1u && age0 == 0u)
    {
        // Brand-new ribbon: single commit + tip may coincide — synthesize a stub.
        c0 = tip;
        c1 = tip - dirFallback * spacing;
    }
    else if (dot(c0 - c1, c0 - c1) < 1e-10 && age0 == 0u)
    {
        c1 = c0 - dirFallback * spacing;
    }

    vec3 tangent = safeNormalize(c0 - c1, dirFallback);

    float pathBlend = mix(0.65, 1.0, clamp(stiffness, 0.0, 1.0));
    if (spineCount > 2u && age0 + 1u < spineCount)
    {
        vec3 cPrev = spinePos(tip, histBase, cursor, filled, age0 + 1u);
        vec3 softTan = safeNormalize(cPrev - c1, tangent);
        tangent = safeNormalize(mix(softTan, tangent, pathBlend), tangent);
    }

    vec3 toCam = safeNormalize(uSim.uCameraPosition.xyz - c0, uSim.uCameraRight.xyz);
    vec3 right = safeNormalize(cross(tangent, toCam), uSim.uCameraRight.xyz);
    if (dot(right, right) < 1e-8)
        right = safeNormalize(cross(dirFallback, toCam), uSim.uCameraRight.xyz);

    float age01 = clamp(p.Age / max(0.0001, p.MaxAge), 0.0, 1.0);
    float lifeFade = 1.0 - age01;

    float s = (spineCount <= 1u) ? 0.0 : float(age0) / float(spineCount - 1u);
    float growth = activeNode ? 1.0 : 0.0;

    // Fade by age, and taper the far end so a wrapping/oldest sample cannot flash.
    float sampleT = spineSampleTime(histBase, cursor, max(1u, filled), age0, uSim.uTime);
    float histAge01 = clamp((uSim.uTime - sampleT) / max(0.0001, p.MaxAge), 0.0, 1.0);
    float histFade = (1.0 - histAge01) * (1.0 - s);

    float taper = mix(1.0, 0.08, s * s);
    float halfW = max(0.0015, p.Size) * taper * mix(1.0, 0.55, age01) * mix(1.0, 0.35, histAge01);
    float side = (gl_VertexIndex & 1) == 0 ? -1.0 : 1.0;
    vec3 worldPos = c0 + right * (halfW * side);

    vec3 endRgb = (p.Extra.x > 1.5) ? clamp(p.Extra.yzw, vec3(0.0), vec3(1.0)) : unpackEndRgb(p.ParentIndex);
    vec3 rgb = mix(p.Color.rgb, endRgb, clamp(histAge01, 0.0, 1.0));
    float a = p.Color.a * lifeFade * histFade * growth;

    gl_Position = uSim.uViewProj * vec4(worldPos, 1.0);
    vColor = vec4(rgb, a);
    vUV = vec2((gl_VertexIndex & 1) == 0 ? 0.0 : 1.0, s);
    vTexIndex = p.TextureIndex;
}
