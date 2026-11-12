#version 460

// Halo-style spherical force field:
// - 1 instance = 1 energy shield pulse
// - UV-sphere tessellation via gl_VertexIndex (SegU*SegV quads * 6 verts)
// - Impact pole = baked Velocity.xyz (emitter local +Z at spawn)
// - Fragment does Fresnel shell + hex edges + expanding ripple

struct ParticleFull
{
    vec4 Position;   // xyz center, w radius
    vec4 Velocity;   // xyz impact normal, w hexDensity
    vec4 Color;      // shell rgba (a = base opacity)
    float Age;
    float MaxAge;
    float Size;
    uint TypeFlags;
    uint ParentIndex;  // ripple RGB + idle bit + seed nibble
    uint SegmentIndex; // lineW | ripW<<8 | inten<<16
    uint EmitterId;    // low: emitter, high: rippleSpeed*1000
    uint TextureIndex;
    vec4 Extra;        // xyz internal hex color, w internal hex strength
};

layout(std430, set = 0, binding = 0) readonly buffer Particles
{
    ParticleFull Particles[];
} gParticles;

layout(std430, set = 0, binding = 13) readonly buffer AliveForceFields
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
layout(location = 1) out vec3 vNormal;
layout(location = 2) out vec3 vWorldPos;
layout(location = 3) out vec3 vImpactN;
layout(location = 4) out vec4 vRipple; // rgb ripple, a intensity
layout(location = 5) out vec4 vParams; // x hexDensity, y lineWidth, z rippleWidth, w rippleSpeed
layout(location = 6) out float vAge01;
layout(location = 7) flat out uint vFlags; // bit0 = idleShell, bit1 = meshMode
layout(location = 8) out vec4 vInternal; // xyz internal hex color, w internal hex strength
layout(location = 9) out vec3 vLocalPos;  // object-space (mesh); unused on sphere
layout(location = 10) out vec2 vZBounds;  // mesh zMin/zMax; unused on sphere

const uint SEGU = 48u;
const uint SEGV = 24u;

vec3 safeNormalize(vec3 v, vec3 fallback)
{
    float l2 = dot(v, v);
    if (l2 < 1e-10) return fallback;
    return v * inversesqrt(l2);
}

void main()
{
    uint aliveIndex = gAlive.Indices[gl_InstanceIndex];
    ParticleFull p = gParticles.Particles[aliveIndex];

    uint vi = gl_VertexIndex;
    uint quad = vi / 6u;
    uint corner = vi % 6u;
    uint iu = quad % SEGU;
    uint iv = quad / SEGU;

    // Expand quad corners into 2 triangles: 0,1,2 / 0,2,3
    uint cu = 0u;
    uint cv = 0u;
    if (corner == 0u) { cu = 0u; cv = 0u; }
    else if (corner == 1u) { cu = 1u; cv = 0u; }
    else if (corner == 2u) { cu = 1u; cv = 1u; }
    else if (corner == 3u) { cu = 0u; cv = 0u; }
    else if (corner == 4u) { cu = 1u; cv = 1u; }
    else { cu = 0u; cv = 1u; }

    float u = float(iu + cu) / float(SEGU);
    float v = float(iv + cv) / float(SEGV);
    float theta = u * 6.28318530718;
    float phi = v * 3.14159265359;

    float sp = sin(phi);
    vec3 localN = vec3(sp * cos(theta), cos(phi), sp * sin(theta));

    float radius = max(0.05, p.Position.w);
    vec3 worldPos = p.Position.xyz + localN * radius;

    float age01 = clamp(p.Age / max(0.0001, p.MaxAge), 0.0, 1.0);
    float lineW = float(p.SegmentIndex & 255u) * (1.0 / 255.0);
    float ripW = float((p.SegmentIndex >> 8) & 255u) * (1.0 / 255.0);
    float inten = float((p.SegmentIndex >> 16) & 255u) * (1.0 / 255.0);
    float hexSize = max(0.05, p.Velocity.w);
    float ripSpeed = float((p.EmitterId >> 16) & 0xFFFFu) * 0.001;

    vec3 ripRgb = vec3(
        float((p.ParentIndex >> 16) & 255u) * (1.0 / 255.0),
        float((p.ParentIndex >> 8) & 255u) * (1.0 / 255.0),
        float(p.ParentIndex & 255u) * (1.0 / 255.0));
    uint idle = (p.ParentIndex >> 24) & 1u;

    gl_Position = uSim.uViewProj * vec4(worldPos, 1.0);
    vColor = p.Color;
    vNormal = localN;
    vWorldPos = worldPos;
    vImpactN = safeNormalize(p.Velocity.xyz, vec3(0.0, 0.0, 1.0));
    vRipple = vec4(ripRgb, inten);
    vParams = vec4(hexSize, max(0.02, lineW), max(0.02, ripW), max(0.05, ripSpeed));
    vAge01 = age01;
    vFlags = idle;
    vInternal = p.Extra;
    vLocalPos = vec3(0.0);
    vZBounds = vec2(0.0);
}
