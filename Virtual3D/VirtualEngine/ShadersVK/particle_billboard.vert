#version 460

layout(std430, set = 0, binding = 0) readonly buffer ParticleReadBuffer
{
    // Matches Virtual3D.Draw.Particles.GpuParticle
    vec4 position[];
} particlesPosition;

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

layout(std430, set = 0, binding = 11) readonly buffer AliveQuads
{
    uint Indices[];
} gAliveQuads;

layout(std140, set = 0, binding = 8) uniform SimParams
{
    float uDeltaTime;
    float uTime;
    uint  uFrameIndex;
    uint  uRandomSeed;
    vec4  uGravityDrag; // xyz gravity, w drag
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
layout(location = 3) flat out uint vTypeFlags;
layout(location = 4) out float vRainFar;

vec3 unpackEndRgb(uint packed)
{
    return vec3(
        float((packed >> 16) & 255u) / 255.0,
        float((packed >> 8) & 255u) / 255.0,
        float(packed & 255u) / 255.0);
}

// Yaw (Y) → Pitch (X) → Roll (Z), degrees in, orthonormal right/up for billboard corners.
void basisFromEulerDegrees(float pitchDeg, float yawDeg, float rollDeg, out vec3 right, out vec3 up)
{
    float pitch = radians(pitchDeg);
    float yaw = radians(yawDeg);
    float roll = radians(rollDeg);

    float cp = cos(pitch), sp = sin(pitch);
    float cy = cos(yaw), sy = sin(yaw);
    float cr = cos(roll), sr = sin(roll);

    // R = Rz(roll) * Ry(yaw) * Rx(pitch)
    vec3 col0 = vec3(cy * cr + sy * sp * sr, cp * sr, -sy * cr + cy * sp * sr);
    vec3 col1 = vec3(-cy * sr + sy * sp * cr, cp * cr, sy * sr + cy * sp * cr);
    right = normalize(col0);
    up = normalize(col1);
}

void basisForward(vec3 vel, out vec3 right, out vec3 up)
{
    vec3 fwd = vel;
    float len2 = dot(fwd, fwd);
    if (len2 < 1e-8)
        fwd = vec3(0.0, 0.0, 1.0);
    else
        fwd *= inversesqrt(len2);

    vec3 worldUp = (abs(fwd.y) > 0.99) ? vec3(1.0, 0.0, 0.0) : vec3(0.0, 1.0, 0.0);
    right = normalize(cross(worldUp, fwd));
    up = cross(fwd, right);
}

void basisFaceCameraDirection(vec3 vel, vec3 camRight, vec3 camUp, out vec3 right, out vec3 up)
{
    vec3 camFwd = cross(camRight, camUp);
    float cfLen2 = dot(camFwd, camFwd);
    if (cfLen2 > 1e-8)
        camFwd *= inversesqrt(cfLen2);

    vec3 projected = vel - camFwd * dot(vel, camFwd);
    float pLen2 = dot(projected, projected);
    if (pLen2 < 1e-8)
    {
        right = camRight;
        up = camUp;
        return;
    }

    up = projected * inversesqrt(pLen2);
    right = normalize(cross(camFwd, up));
    up = cross(right, camFwd);
}

// Unity Stretched Billboard / Niagara Velocity-Aligned:
// long axis = world velocity (never screen-projected), width = cross(vel, view).
// Projecting velocity onto the camera plane is what turns rain into horizontal
// lines when looking up (only wind remainder survives).
void basisStretchedBillboard(vec3 pos, vec3 vel, vec3 camPos, vec3 camRight, out vec3 across, out vec3 along)
{
    float len2 = dot(vel, vel);
    along = (len2 > 1e-10) ? vel * inversesqrt(len2) : vec3(0.0, -1.0, 0.0);

    vec3 toCam = camPos - pos;
    across = cross(along, toCam);
    float ac2 = dot(across, across);
    if (ac2 < 1e-8)
    {
        across = cross(along, camRight);
        ac2 = dot(across, across);
        if (ac2 < 1e-8)
            across = cross(along, vec3(1.0, 0.0, 0.0));
        ac2 = max(dot(across, across), 1e-12);
    }
    across *= inversesqrt(ac2);
}

void main()
{
    uint aliveIndex = gAliveQuads.Indices[gl_InstanceIndex];
    ParticleFull p = gParticles.Particles[aliveIndex];

    // gl_VertexIndex in [0..3] for triangle strip quad
    vec2 corner = vec2(
        (gl_VertexIndex == 1 || gl_VertexIndex == 3) ? 1.0 : -1.0,
        (gl_VertexIndex >= 2) ? 1.0 : -1.0
    );

    float sizeStart = max(0.0001, p.Size);
    float sizeEnd = max(0.0001, p.Extra.w);
    bool isRain = (p.TypeFlags & (1u << 11)) != 0u;
    float lifeT = (p.MaxAge > 1e-5) ? clamp(p.Age / p.MaxAge, 0.0, 1.0) : 1.0;
    if (isRain)
        lifeT = 0.0;
    // SizeInertia in TextureIndex high half (default ~1 when missing).
    float sizeInertia = unpackHalf2x16((p.TextureIndex >> 16) & 0xFFFFu).x;
    if (sizeInertia < 1e-4)
        sizeInertia = 1.0;
    float sizeT = pow(lifeT, sizeInertia);
    float size = mix(sizeStart, sizeEnd, sizeT);

    uint mode = (p.TypeFlags >> 8) & 3u;
    bool stretch = (p.TypeFlags & (1u << 13)) != 0u;
    vRainFar = 0.0;

    vec3 right = uSim.uCameraRight.xyz;
    vec3 up = uSim.uCameraUp.xyz;

    if (mode == 1u)
    {
        // Static: Position.w=pitch, Velocity.w=yaw, SegmentIndex high16=roll centi-degrees
        float pitchDeg = p.Position.w;
        float yawDeg = p.Velocity.w;
        int rollCenti = int(p.SegmentIndex) >> 16;
        float rollDeg = float(rollCenti) * 0.01;
        basisFromEulerDegrees(pitchDeg, yawDeg, rollDeg, right, up);
    }
    else if (mode == 2u)
    {
        basisForward(p.Velocity.xyz, right, up);
    }
    else if (mode == 3u)
    {
        basisFaceCameraDirection(p.Velocity.xyz, uSim.uCameraRight.xyz, uSim.uCameraUp.xyz, right, up);
    }
    // mode 0 = FaceCamera (default axes)

    float stretchAlong = 1.0;
    float stretchAcross = 1.0;
    vec3 along = up;
    vec3 across = right;
    if (stretch || isRain)
    {
        basisStretchedBillboard(
            p.Position.xyz,
            p.Velocity.xyz,
            uSim.uCameraPosition.xyz,
            uSim.uCameraRight.xyz,
            across,
            along);

        if (isRain)
        {
            float speed = length(p.Velocity.xyz);
            float h0 = fract(sin(float(aliveIndex) * 12.9898) * 43758.5453);
            float h1 = fract(sin(float(aliveIndex) * 78.233) * 43758.5453);
            // World length/width vary per drop so the field isn't a cloned stamp.
            stretchAlong = mix(3.6, 8.0, clamp(speed / 10.0, 0.0, 1.0)) * mix(0.70, 1.28, h0);
            stretchAcross = mix(0.38, 0.78, h1);

            float dist = length(p.Position.xyz - uSim.uCameraPosition.xyz);
            // Do NOT fatten distant streaks to a constant pixel width — that kills perspective.
            vec3 camFwd = cross(uSim.uCameraRight.xyz, uSim.uCameraUp.xyz);
            float cf2 = dot(camFwd, camFwd);
            if (cf2 > 1e-8)
                camFwd *= inversesqrt(cf2);
            float sinView = length(cross(along, camFwd));
            stretchAlong *= mix(0.5, 1.0, sinView);
            stretchAcross *= mix(1.12, 1.0, sinView);
            vRainFar = smoothstep(5.0, 28.0, dist);
        }
    }

    vec3 worldPos = p.Position.xyz + (across * corner.x * stretchAcross + along * corner.y * stretchAlong) * size;

    gl_Position = uSim.uViewProj * vec4(worldPos, 1.0);

    float t = lifeT;
    vec3 endRgb = unpackEndRgb(p.ParentIndex);
    float endA = float(p.SegmentIndex & 255u) / 255.0;
    vec3 rgb = mix(p.Color.rgb, endRgb, t);
    float a = mix(p.Color.a, endA, t);
    if (isRain)
    {
        float h2 = fract(sin(float(aliveIndex) * 37.719) * 24634.634);
        float nearW = 1.0 - vRainFar;
        // Additive billboards: far drops must add much less or the volume becomes a white curtain.
        rgb *= mix(0.55, 1.0, nearW) * mix(0.80, 1.0, h2);
        a *= mix(0.28, 0.85, nearW) * mix(0.65, 1.0, h2);
    }
    else
        vRainFar = 0.0;
    vColor = vec4(rgb, a);
    vUV = corner * 0.5 + 0.5;
    vTexIndex = p.TextureIndex & 0xFFFFu;
    vTypeFlags = p.TypeFlags;
}
