#version 460

// Mesh force-field shield: indexed mesh replaces the procedural UV sphere.
// Impact / reveal travel along authored local +Z (normalized across AABB),
// so Ripple Speed timing is independent of mesh depth.
// Push constants carry per-draw style + model transform (see ForceFieldMeshPush).

layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;

layout(location = 0) out vec4 vColor;
layout(location = 1) out vec3 vNormal;
layout(location = 2) out vec3 vWorldPos;
layout(location = 3) out vec3 vImpactN;
layout(location = 4) out vec4 vRipple; // rgb ripple, a intensity
layout(location = 5) out vec4 vParams; // x hexSize, y lineWidth, z rippleWidth, w rippleSpeed
layout(location = 6) out float vAge01;
layout(location = 7) flat out uint vFlags; // bit0 idleShell, bit1 meshMode
layout(location = 8) out vec4 vInternal; // xyz internal hex color, w strength
layout(location = 9) out vec3 vLocalPos; // object-space position (mesh hex + ripple Z)
layout(location = 10) out vec2 vZBounds; // zMin, zMax (mesh ripple)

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

// 128 bytes — matches ForceFieldMeshPush on the CPU.
layout(push_constant) uniform Push
{
    vec4 ModelRow0; // mat3x4 row 0 (xyz basis + translation.x in w)
    vec4 ModelRow1;
    vec4 ModelRow2;
    vec4 ShellColor;
    vec4 RippleColorIntensity; // xyz ripple rgb, w intensity
    vec4 Params;               // hexSize, lineWidth, rippleWidth, rippleSpeed
    vec4 Internal;             // rgb + strength
    vec4 AgeIdleZMinZMax;      // age01, idle (0/1), zMin, zMax
} uPush;

vec3 safeNormalize(vec3 v, vec3 fallback)
{
    float l2 = dot(v, v);
    if (l2 < 1e-10) return fallback;
    return v * inversesqrt(l2);
}

vec3 mulModelPoint(vec3 p)
{
    return vec3(
        dot(uPush.ModelRow0.xyz, p) + uPush.ModelRow0.w,
        dot(uPush.ModelRow1.xyz, p) + uPush.ModelRow1.w,
        dot(uPush.ModelRow2.xyz, p) + uPush.ModelRow2.w);
}

vec3 mulModelNormal(vec3 n)
{
    // Inverse-transpose ≈ rotation part for uniform FX scale.
    return safeNormalize(vec3(
        dot(uPush.ModelRow0.xyz, n),
        dot(uPush.ModelRow1.xyz, n),
        dot(uPush.ModelRow2.xyz, n)), vec3(0.0, 0.0, 1.0));
}

void main()
{
    vec3 worldPos = mulModelPoint(inPosition);
    vec3 worldN = mulModelNormal(inNormal);
    // Impact pole = model +Z column of the 3x4.
    vec3 impactN = safeNormalize(vec3(
        uPush.ModelRow0.z,
        uPush.ModelRow1.z,
        uPush.ModelRow2.z), vec3(0.0, 0.0, 1.0));

    float age01 = clamp(uPush.AgeIdleZMinZMax.x, 0.0, 1.0);
    uint idle = uPush.AgeIdleZMinZMax.y > 0.5 ? 1u : 0u;

    gl_Position = uSim.uViewProj * vec4(worldPos, 1.0);
    vColor = uPush.ShellColor;
    vNormal = worldN;
    vWorldPos = worldPos;
    vImpactN = impactN;
    vRipple = uPush.RippleColorIntensity;
    vParams = uPush.Params;
    vAge01 = age01;
    vFlags = idle | 2u; // mesh mode
    vInternal = uPush.Internal;
    vLocalPos = inPosition;
    vZBounds = uPush.AgeIdleZMinZMax.zw;
}
