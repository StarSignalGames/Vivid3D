#version 460

// Flight-sim afterburner:
//   Dual tapered tubes (side-on body + shock rings)
//   Soft discs ⊥ exhaust (head-on body fill — fade via facing so side-on stays clean)
// Topology: ParticleTopologyConstants.Afterburner*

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

layout(std430, set = 0, binding = 14) readonly buffer AliveAfterburners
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

struct SpawnRequest
{
    vec4 PositionSpawnRate;
    vec4 Rotation;
    ivec4 IdTypeMaxSpawn;
    ivec4 SeedPad;
    vec4  SizeLifeAccDt;
    vec4 Params0;
    vec4 Params1;
    vec4 Params2;
    mat4 WorldTransform;
};

layout(std430, set = 0, binding = 2) readonly buffer SpawnRequests
{
    SpawnRequest Requests[];
} gReq;

layout(location = 0) out vec4 vCoreColor;
layout(location = 1) out vec4 vGlowColor;
layout(location = 2) out float vAlong01;
layout(location = 3) out float vAround01;
layout(location = 4) out float vRadial01;
layout(location = 5) flat out float vShell;
layout(location = 6) flat out float vIsDisc; // 0 tube, 1 soft cross-section disc
layout(location = 7) out vec4 vDiamonds;
layout(location = 8) out vec4 vStyle;
layout(location = 9) out float vViewDepth;
layout(location = 10) out vec3 vWorldNormal;
layout(location = 11) out vec3 vViewDir;
layout(location = 12) flat out float vHeadOn;

const uint SEG_AROUND = 32u;
const uint SEG_ALONG = 24u;
const uint DISC_COUNT = 8u;
const uint TUBE_VERTS = SEG_AROUND * SEG_ALONG * 6u;
const uint DISC_VERTS = DISC_COUNT * SEG_AROUND * 3u;
const uint VERTS_PER_SHELL = TUBE_VERTS + DISC_VERTS;

void main()
{
    uint aliveIndex = gAlive.Indices[gl_InstanceIndex];
    ParticleFull p = gParticles.Particles[aliveIndex];

    // Draw from this command buffer's spawn upload, not the simulated particle.
    // Attached cones use the FX node's WorldMatrix (same convention as vis_buffer.vert).
    vec3 nozzle = p.Position.xyz;
    vec3 exhaust = p.Velocity.xyz;
    float lengthM = max(0.0, p.Extra.w);
    float startR = max(0.01, p.Position.w);
    float endR = max(0.01, p.Size);
    mat4 worldMat;
    bool haveWorld = false;
    uint eid = p.EmitterId & 0xFFFFu;
    for (uint e = 0u; e < uSim.uActiveEmitterCount; e++)
    {
        SpawnRequest r = gReq.Requests[e];
        if ((uint(r.IdTypeMaxSpawn.x) & 0xFFFFu) != eid)
            continue;
        if ((uint(r.IdTypeMaxSpawn.y) & (1u << 6)) == 0u)
            continue;
        worldMat = r.WorldTransform;
        haveWorld = true;
        nozzle = worldMat[3].xyz;
        lengthM = max(0.0, r.PositionSpawnRate.w);
        startR = max(0.01, r.SizeLifeAccDt.x);
        endR = max(0.01, r.Params2.x);
        break;
    }

    uint vi = gl_VertexIndex;
    float shell = 0.0;
    if (vi >= VERTS_PER_SHELL)
    {
        vi -= VERTS_PER_SHELL;
        shell = 1.0;
    }

    vec2 gb = unpackHalf2x16(p.TextureIndex);
    float glowA = clamp(gb.x, 0.0, 1.0);
    float dBright = max(0.0, gb.y);
    float radiusScale = mix(1.0, 0.55, shell);

    float along01 = 0.0;
    float around01 = 0.0;
    float radial01 = 1.0;
    float isDisc = 0.0;
    vec3 localPos = vec3(0.0);
    vec3 localN = vec3(0.0, 0.0, 1.0);

    if (vi < TUBE_VERTS)
    {
        uint quad = vi / 6u;
        uint corner = vi % 6u;
        uint iu = quad % SEG_AROUND;
        uint iv = quad / SEG_AROUND;

        uint cu = 0u;
        uint cv = 0u;
        if (corner == 0u) { cu = 0u; cv = 0u; }
        else if (corner == 1u) { cu = 1u; cv = 0u; }
        else if (corner == 2u) { cu = 1u; cv = 1u; }
        else if (corner == 3u) { cu = 0u; cv = 0u; }
        else if (corner == 4u) { cu = 1u; cv = 1u; }
        else { cu = 0u; cv = 1u; }

        float u = float(iu + cu) / float(SEG_AROUND);
        float v = float(iv + cv) / float(SEG_ALONG);
        float theta = u * 6.28318530718;
        float radius = mix(startR, endR, v) * radiusScale;

        along01 = v;
        around01 = u;
        radial01 = 1.0;
        localPos = vec3(cos(theta) * radius, sin(theta) * radius, -v * lengthM);
        localN = normalize(vec3(cos(theta), sin(theta), 0.0));
        float dr = (endR - startR) * radiusScale;
        localN = normalize(vec3(localN.xy, -dr / max(lengthM, 0.05)));
    }
    else
    {
        isDisc = 1.0;
        uint discBase = vi - TUBE_VERTS;
        uint discIndex = discBase / (SEG_AROUND * 3u);
        uint triVert = discBase % (SEG_AROUND * 3u);
        uint tri = triVert / 3u;
        uint corner = triVert % 3u;

        // Spread discs along most of the plume (skip exact nozzle tip a bit).
        float v = mix(0.06, 0.88, (float(discIndex) + 0.5) / float(DISC_COUNT));
        float radius = mix(startR, endR, v) * radiusScale;
        along01 = v;
        // Disc faces along exhaust (local -Z); facing·view is high when head-on.
        localN = vec3(0.0, 0.0, -1.0);

        if (corner == 0u)
        {
            radial01 = 0.0;
            around01 = 0.0;
            localPos = vec3(0.0, 0.0, -v * lengthM);
        }
        else
        {
            uint iu = tri + (corner == 2u ? 1u : 0u);
            float theta = float(iu) / float(SEG_AROUND) * 6.28318530718;
            radial01 = 1.0;
            around01 = float(iu) / float(SEG_AROUND);
            localPos = vec3(cos(theta) * radius, sin(theta) * radius, -v * lengthM);
        }
    }

    vec3 worldPos;
    vec3 worldN;
    vec3 ez;
    if (haveWorld)
    {
        worldPos = (worldMat * vec4(localPos, 1.0)).xyz;
        worldN = normalize(mat3(worldMat) * localN);
        ez = mat3(worldMat) * vec3(0.0, 0.0, -1.0);
        float ezLen = length(ez);
        ez = ezLen > 1e-6 ? ez * inversesqrt(ezLen) : vec3(0.0, 0.0, -1.0);
        nozzle = worldMat[3].xyz;
    }
    else
    {
        ez = exhaust;
        float ezLen = length(ez);
        if (ezLen < 1e-6)
            ez = vec3(0.0, 0.0, -1.0);
        else
            ez *= inversesqrt(ezLen);
        vec3 upRef = abs(ez.y) < 0.9 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0);
        vec3 ex = normalize(cross(upRef, ez));
        vec3 ey = cross(ez, ex);
        worldPos = nozzle + ex * localPos.x + ey * localPos.y + ez * (-localPos.z);
        worldN = normalize(ex * localN.x + ey * localN.y + ez * (-localN.z));
    }

    float soft = float(p.ParentIndex & 0xFFFFu) * 0.001;
    float flicker = float((p.ParentIndex >> 16) & 0xFFFFu) * 0.001;
    float dCount = float((p.SegmentIndex >> 24) & 0xFFu);
    float dWidth = float((p.EmitterId >> 16) & 0xFFFFu) * 0.001;
    float emissive = float((p.SegmentIndex >> 8) & 0xFFu) * (2.0 / 255.0);
    float opacity = float((p.SegmentIndex >> 16) & 0xFFu) * (1.0 / 255.0);
    float blendMode = float(p.SegmentIndex & 0xFFu);

    gl_Position = uSim.uViewProj * vec4(worldPos, 1.0);

    vec3 camTo = worldPos - uSim.uCameraPosition.xyz;
    // Soft-depth must use the SAME linear eye-Z as the scene depth buffer, not
    // euclidean length — length over-fades off-axis and hides the nozzle end,
    // which then looks "stuck to" the nozzle from one view and floating from another.
    float nearP = max(1e-3, uSim.uCameraRight.w);
    float farP = max(nearP + 1e-3, uSim.uCameraUp.w);
    float zNdc01 = gl_Position.z / max(1e-6, gl_Position.w);
    float zNdcGl = zNdc01 * 2.0 - 1.0;
    vViewDepth = (2.0 * nearP * farP) / max(1e-4, (farP + nearP - zNdcGl * (farP - nearP)));
    vViewDir = normalize(-camTo);

    vec3 toCam = uSim.uCameraPosition.xyz - nozzle;
    float toCamLen2 = dot(toCam, toCam);
    vec3 toCamN = toCamLen2 > 1e-10 ? toCam * inversesqrt(toCamLen2) : vec3(0.0, 0.0, 1.0);
    // 1 = camera is in the exhaust wake (chase view from behind). Per-instance, not
    // per-pixel N·V — tube walls are edge-on from behind and ndv is numerical noise.
    vHeadOn = clamp(dot(ez, toCamN), 0.0, 1.0);

    vCoreColor = p.Color;
    vGlowColor = vec4(p.Extra.xyz, glowA);
    vAlong01 = along01;
    vAround01 = around01;
    vRadial01 = radial01;
    vShell = shell;
    vIsDisc = isDisc;
    vDiamonds = vec4(dCount, max(0.03, dWidth), dBright, max(0.0, flicker));
    vStyle = vec4(max(0.01, emissive), clamp(opacity, 0.0, 1.0), max(0.0, soft), blendMode);
    vWorldNormal = worldN;
}
