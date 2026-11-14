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
    float uFrameDelta;
    vec4  uWindIntensity;
    vec4  uRainBoxCenter;
    vec4  uRainBoxHalfExtents;
    vec4  uRainMapOrigin;
    vec4  uRainLight;
} uSim;

layout(location = 0) out vec4 vColor;
layout(location = 1) out vec2 vUV;
layout(location = 2) flat out uint vTexIndex;
layout(location = 3) flat out uint vTypeFlags;
layout(location = 4) out float vRainFar;
layout(location = 5) out vec2 vRainAtlas;
layout(location = 6) out float vRainLit;
// Per-particle twinkle seed (flat). Used only when the twinkle flag is set in TypeFlags (bit 16).
layout(location = 7) flat out uint vTwinkleSeed;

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

    // Unity VFX: axisY = velocity, axisX = SafeCross(velocity, toCamera).
    // Lock the sign to a world fallback so the quad cannot flip 180° and scribble loops.
    vec3 fallback = cross(along, vec3(0.0, 0.0, 1.0));
    float fb2 = dot(fallback, fallback);
    if (fb2 < 1e-8)
        fallback = cross(along, vec3(1.0, 0.0, 0.0));
    fallback *= inversesqrt(max(dot(fallback, fallback), 1e-12));

    vec3 toCam = camPos - pos;
    across = cross(along, toCam);
    float ac2 = dot(across, across);
    if (ac2 < 1e-8)
        across = fallback;
    else
    {
        across *= inversesqrt(ac2);
        if (dot(across, fallback) < 0.0)
            across = -across;
    }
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
    bool isMist = (p.TypeFlags & (1u << 14)) != 0u;
    bool isSplash = (p.TypeFlags & (1u << 12)) != 0u;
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
    vRainAtlas = vec2(0.0);
    vRainLit = 1.0;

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
        // Billboard Euler = offset on the velocity-aligned basis (yaw around up, pitch around right, roll around forward).
        float pitchDeg = p.Position.w;
        float yawDeg = p.Velocity.w;
        int rollCenti = int(p.SegmentIndex) >> 16;
        float rollDeg = float(rollCenti) * 0.01;
        if (abs(pitchDeg) + abs(yawDeg) + abs(rollDeg) > 1e-4)
        {
            vec3 fwd = normalize(cross(right, up));
            float cy = cos(radians(yawDeg)), sy = sin(radians(yawDeg));
            float cp = cos(radians(pitchDeg)), sp = sin(radians(pitchDeg));
            float cr = cos(radians(rollDeg)), sr = sin(radians(rollDeg));
            // yaw around up, then pitch around right, then roll around forward
            vec3 r1 = right * cy + fwd * sy;
            vec3 f1 = -right * sy + fwd * cy;
            vec3 u2 = up * cp - f1 * sp;
            vec3 f2 = up * sp + f1 * cp;
            right = r1 * cr + u2 * sr;
            up = -r1 * sr + u2 * cr;
            // keep orthonormal with f2
            right = normalize(right);
            up = normalize(cross(f2, right));
        }
    }
    else if (mode == 3u)
    {
        basisFaceCameraDirection(p.Velocity.xyz, uSim.uCameraRight.xyz, uSim.uCameraUp.xyz, right, up);
        float pitchDeg = p.Position.w;
        float yawDeg = p.Velocity.w;
        int rollCenti = int(p.SegmentIndex) >> 16;
        float rollDeg = float(rollCenti) * 0.01;
        if (abs(rollDeg) > 1e-4 || abs(pitchDeg) + abs(yawDeg) > 1e-4)
        {
            // Prefer roll around view forward for Face+Direction; fold small pitch/yaw as roll bias.
            float twist = radians(rollDeg + yawDeg * 0.25 + pitchDeg * 0.25);
            float c = cos(twist), s = sin(twist);
            vec3 nr = right * c + up * s;
            vec3 nu = -right * s + up * c;
            right = normalize(nr);
            up = normalize(nu);
        }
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
            // One hash drives size + tint variation (was 4× sin/fract).
            float h0 = fract(sin(float(aliveIndex) * 12.9898) * 43758.5453);
            float h1 = fract(h0 * 43758.5453);
            stretchAlong = mix(6.2, 10.5, clamp(speed / 10.0, 0.0, 1.0)) * mix(0.85, 1.12, h0);
            stretchAcross = mix(0.30, 0.44, h1);

            float dist = length(p.Position.xyz - uSim.uCameraPosition.xyz);
            float layer = p.Extra.y;
            bool nearLayer = layer > 0.5 && layer < 1.5;
            bool farLayer = layer > 1.5;
            vec3 camFwd = cross(uSim.uCameraRight.xyz, uSim.uCameraUp.xyz);
            float cf2 = dot(camFwd, camFwd);
            if (cf2 > 1e-8)
                camFwd *= inversesqrt(cf2);
            // Cheap side-on factor (skip cross length for far drops).
            float sideOn = farLayer
                ? 1.0
                : pow(clamp(length(cross(along, camFwd)), 0.0, 1.0), 1.15);
            stretchAlong *= mix(0.14, 1.0, sideOn);
            stretchAcross *= mix(0.55, 1.0, sideOn);
            float depthW = smoothstep(2.5, 38.0, dist);
            stretchAlong *= mix(1.06, 0.64, depthW);
            stretchAcross *= mix(1.12, 0.72, depthW);
            if (nearLayer)
            {
                stretchAlong *= 0.90;
                stretchAcross *= 1.20;
                vRainFar = 0.0;
            }
            else if (farLayer)
            {
                stretchAlong *= 0.74;
                stretchAcross *= 0.80;
                vRainFar = mix(0.35, 1.0, smoothstep(12.0, 48.0, dist));
            }
            else
                vRainFar = smoothstep(8.0, 36.0, dist);

            float sizeMul = mix(0.65, 1.55, clamp(-log(max(1e-4, 1.0 - h0)) / 4.5, 0.0, 1.0));
            stretchAlong *= sizeMul;
            stretchAcross *= mix(0.80, 1.08, sizeMul * 0.45);

            float viewAlong = clamp(abs(dot(camFwd, along)), 0.0, 1.0);
            vec3 toCam = uSim.uCameraPosition.xyz - p.Position.xyz;
            float tc2 = dot(toCam, toCam);
            if (tc2 > 1e-8)
                toCam *= inversesqrt(tc2);
            vec3 L = uSim.uRainLight.xyz;
            float Llen = length(L);
            if (Llen > 1e-5)
                L *= inversesqrt(Llen);
            else
                L = vec3(0.2, 0.9, 0.3);
            float backlit = clamp(dot(L, toCam), 0.0, 1.0);
            float sideLit = 1.0 - abs(dot(L, along));
            float col = clamp(floor(viewAlong * 3.99 + (h0 - 0.5) * 0.35), 0.0, 3.0);
            float row = 3.0;
            if (backlit > 0.45)
                row = 0.0;
            else if (sideLit > 0.55)
                row = 1.0;
            else if (L.y > 0.62)
                row = 2.0;
            vRainAtlas = vec2(col, row) / 4.0;
            vRainLit = clamp(uSim.uRainLight.w, 0.28, 1.05) * mix(0.62, 1.05, backlit);
        }
    }

    if (isMist)
    {
        vec3 toCam = uSim.uCameraPosition.xyz - p.Position.xyz;
        toCam.y = 0.0;
        vec3 worldUp = vec3(0.0, 1.0, 0.0);
        vec3 acrossH = cross(worldUp, toCam);
        float ac2 = dot(acrossH, acrossH);
        if (ac2 < 1e-8)
            acrossH = vec3(uSim.uCameraRight.x, 0.0, uSim.uCameraRight.z);
        ac2 = dot(acrossH, acrossH);
        if (ac2 > 1e-8)
            acrossH *= inversesqrt(ac2);
        else
            acrossH = vec3(1.0, 0.0, 0.0);
        across = acrossH;
        along = worldUp;
        stretchAcross = 1.75;
        stretchAlong = 0.34;
        float mistDist = length(p.Position.xyz - uSim.uCameraPosition.xyz);
        vRainFar = smoothstep(10.0, 28.0, mistDist);
    }

    if (isSplash)
    {
        basisStretchedBillboard(
            p.Position.xyz,
            p.Velocity.xyz,
            uSim.uCameraPosition.xyz,
            uSim.uCameraRight.xyz,
            across,
            along);
        float speed = length(p.Velocity.xyz);
        stretchAlong = mix(0.90, 1.25, clamp(speed / 5.5, 0.0, 1.0));
        stretchAcross = 0.85;
        float splashDist = length(p.Position.xyz - uSim.uCameraPosition.xyz);
        vRainFar = smoothstep(8.0, 22.0, splashDist);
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
        rgb *= mix(0.42, 0.92, nearW) * mix(0.85, 1.0, h2);
        a *= mix(0.28, 0.82, nearW) * mix(0.80, 1.0, h2);
        float sizeMul = mix(0.65, 1.55, clamp(-log(max(1e-4, 1.0 - fract(sin(float(aliveIndex) * 12.9898) * 43758.5453))) / 4.5, 0.0, 1.0));
        a *= mix(0.50, 1.0, smoothstep(0.38, 1.15, sizeMul));
        rgb *= vRainLit;
    }
    else if (isMist)
    {
        float nearW = 1.0 - vRainFar;
        a *= mix(0.35, 1.0, nearW);
        rgb *= mix(0.70, 0.95, nearW);
    }
    else if (isSplash)
    {
        float nearW = 1.0 - vRainFar;
        float fade = smoothstep(0.0, 0.12, lifeT) * (1.0 - smoothstep(0.40, 1.0, lifeT));
        a *= mix(0.30, 1.0, nearW) * fade;
        rgb *= mix(0.72, 0.95, nearW);
    }
    else
        vRainFar = 0.0;
    vColor = vec4(rgb, a);
    vUV = corner * 0.5 + 0.5;
    vTexIndex = p.TextureIndex & 0xFFFFu;
    vTypeFlags = p.TypeFlags;
    vTwinkleSeed = aliveIndex * 2654435761u + 1u;
}
