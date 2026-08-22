#version 460

// Halo-style hex shield: a single continuous honeycomb spanning the sphere,
// radiating from the impact point around to the far side.
//
// Uses the standard, well-tested hex-grid formulation (aka "Art of Code" /
// BigWings hex distance + dual-cell lattice) instead of a hand-derived metric —
// prior attempts used a slightly-off metric that left gaps, which rendered as
// glowing triangles between the hex outlines.
//
// Projection:
// - Sphere: triplanar on the model-local normal (direction space). Bounded
//   distortion, continuous across cube seams.
// - Mesh: triplanar on object-space POSITION with absolute Hex Size. The mesh
//   is only a surface that samples a fixed hex field — shape/topology does
//   not stretch or collapse the honeycomb.

layout(location = 0) in vec4 vColor;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in vec3 vWorldPos;
layout(location = 3) in vec3 vImpactN;
layout(location = 4) in vec4 vRipple;
layout(location = 5) in vec4 vParams; // x hexSize, y lineWidth, z rippleWidth, w rippleSpeed
layout(location = 6) in float vAge01;
layout(location = 7) flat in uint vFlags;
layout(location = 8) in vec4 vInternal; // xyz internal hex color, w internal hex strength
layout(location = 9) in vec3 vLocalPos;  // object-space position (mesh)
layout(location = 10) in vec2 vZBounds;  // mesh zMin, zMax

layout(location = 0) out vec4 oColor;
layout(location = 1) out float outOverlayLinearDepth;

const float kOverlayDepthClear = 9999.0;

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

float particleLinearViewDepth()
{
    float near = max(1e-3, uSim.uCameraRight.w);
    float far = max(near + 1e-3, uSim.uCameraUp.w);
    float zNdc = gl_FragCoord.z * 2.0 - 1.0;
    return (2.0 * near * far) / max(1e-4, (far + near - zNdc * (far - near)));
}

// Hex metric normalized so tessellating cells meet exactly at 0.5 (no gaps).
float hexDist(vec2 p)
{
    p = abs(p);
    return max(dot(p, vec2(0.5, 0.86602540378)), p.x);
}

// Proven dual-cell hex lattice snap. Returns local coords relative to the
// nearest hex center; hexDist(local) is guaranteed <= 0.5 (fills the plane
// with zero interstitial gaps).
vec2 hexLocal(vec2 uv)
{
    const vec2 r = vec2(1.0, 1.73205080757);
    const vec2 h = r * 0.5;
    vec2 a = mod(uv, r) - h;
    vec2 b = mod(uv - h, r) - h;
    return (dot(a, a) < dot(b, b)) ? a : b;
}

// d in [0, 0.5]: 0.5 at cell center, 0 exactly on the shared hex edge.
float hexEdgeField(vec2 uv)
{
    return 0.5 - hexDist(hexLocal(uv));
}

float hash21(vec2 p)
{
    p = fract(p * vec2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return fract(p.x * p.y);
}

// Stable per-cell random id in [0,1), derived from the hex lattice center
// (not the fragment position within the cell) — every fragment inside the
// same hex gets the identical value. Shared by the sparkle flicker and the
// staggered-reveal cascade below so both effects agree on "this cell's" seed.
float hexCellRand(vec2 uv)
{
    vec2 local = hexLocal(uv);
    vec2 cellId = uv - local; // unique per hex cell, stable across frames
    return hash21(cellId);
}

// Per-hex random flicker: each cell gets its own pseudo-random pulse rate and
// phase (derived from its lattice center) so cells sparkle independently
// instead of the whole grid flashing in sync.
float hexSparkle(vec2 uv, float time)
{
    float cellRand = hexCellRand(uv);
    float freq = 0.35 + cellRand * 0.9;
    float phase = fract(time * freq + cellRand * 17.0);
    return pow(max(0.0, sin(phase * 6.28318530718)), 24.0);
}

// Thin outline mask (only near d == 0) — the honeycomb walls.
float hexOutline(vec2 uv, float lineWidth)
{
    float d = hexEdgeField(uv);
    float halfW = clamp(lineWidth, 0.01, 0.45) * 0.5;
    float aa = max(fwidth(d) * 1.5, halfW * 0.3);
    return 1.0 - smoothstep(halfW - aa, halfW + aa, abs(d));
}

vec3 hash33(vec3 p)
{
    p = vec3(dot(p, vec3(127.1, 311.7, 74.7)),
             dot(p, vec3(269.5, 183.3, 246.1)),
             dot(p, vec3(113.5, 271.9, 124.6)));
    return fract(sin(p) * 43758.5453123) * 2.0 - 1.0;
}

// Cheap 3D gradient noise, sampled directly on the sphere normal (not the
// azimuthal UV) so it has zero seams/singularities anywhere on the sphere.
float noise3D(vec3 p)
{
    vec3 i = floor(p);
    vec3 f = fract(p);
    vec3 u = f * f * (3.0 - 2.0 * f);

    float n000 = dot(hash33(i + vec3(0.0, 0.0, 0.0)), f - vec3(0.0, 0.0, 0.0));
    float n100 = dot(hash33(i + vec3(1.0, 0.0, 0.0)), f - vec3(1.0, 0.0, 0.0));
    float n010 = dot(hash33(i + vec3(0.0, 1.0, 0.0)), f - vec3(0.0, 1.0, 0.0));
    float n110 = dot(hash33(i + vec3(1.0, 1.0, 0.0)), f - vec3(1.0, 1.0, 0.0));
    float n001 = dot(hash33(i + vec3(0.0, 0.0, 1.0)), f - vec3(0.0, 0.0, 1.0));
    float n101 = dot(hash33(i + vec3(1.0, 0.0, 1.0)), f - vec3(1.0, 0.0, 1.0));
    float n011 = dot(hash33(i + vec3(0.0, 1.0, 1.0)), f - vec3(0.0, 1.0, 1.0));
    float n111 = dot(hash33(i + vec3(1.0, 1.0, 1.0)), f - vec3(1.0, 1.0, 1.0));

    float nx00 = mix(n000, n100, u.x);
    float nx10 = mix(n010, n110, u.x);
    float nx01 = mix(n001, n101, u.x);
    float nx11 = mix(n011, n111, u.x);

    float nxy0 = mix(nx00, nx10, u.y);
    float nxy1 = mix(nx01, nx11, u.y);

    return mix(nxy0, nxy1, u.z);
}

// Two drifting octaves of noise moving in different directions/speeds —
// gives the membrane a constant, subtle "living energy" flow that is fully
// independent of the impact ripple (still present on idle shields too).
float flowNoise(vec3 n, float time)
{
    const vec3 driftA = vec3(0.35, 0.82, -0.45);
    const vec3 driftB = vec3(-0.6, 0.2, 0.75);

    float n1 = noise3D(n * 2.2 + driftA * time * 0.15);
    float n2 = noise3D(n * 4.5 - driftB * time * 0.22);
    float combined = n1 * 0.65 + n2 * 0.35; // roughly [-1, 1]
    return clamp(combined * 0.5 + 0.5, 0.0, 1.0);
}

// Any single azimuthal projection from a pole is forced to distort either
// SHAPE (equidistant — hexes stretch into elongated spikes far from the
// pole, since tangential scale grows like theta/sin(theta) while radial
// scale stays fixed) or DENSITY (stereographic — hexes shrink and alias
// into speckle near the far pole, since scale grows without bound). Neither
// can look right everywhere; a sphere fundamentally can't be flattened
// without distortion somewhere (Theorema Egregium).
//
// Triplanar cube projection sidesteps this: project onto all 3 axis planes
// and blend by how closely the normal aligns with each axis. Every face
// sees at most ~1.5x scale distortion near its own edges (bounded, constant
// everywhere on the sphere — no pole to blow up near). Blending (rather
// than a hard face-select that fades to nothing at the seam) means the
// hex content is always present and continuous — no blank seam lines.
//
// Sampled on the model-local normal (not rotated by the impact gizmo), so
// the grid itself never swims when the impact point is re-aimed — only the
// separate ripple/reveal sweep (driven by `ang` against `impactN`) does.
vec3 triplanarWeights(vec3 n)
{
    vec3 w = pow(abs(n), vec3(6.0));
    return w / max(w.x + w.y + w.z, 1e-5);
}

vec2 cubeFaceUv(vec3 n, int axis)
{
    if (axis == 0) return vec2(n.y, n.z) / max(abs(n.x), 1e-4);
    if (axis == 1) return vec2(n.x, n.z) / max(abs(n.y), 1e-4);
    return vec2(n.x, n.y) / max(abs(n.z), 1e-4);
}

// Absolute object-space UVs — hexSize is world/object units (center→vertex-ish).
vec2 posFaceUv(vec3 p, int axis, float invHex)
{
    if (axis == 0) return p.yz * invHex;
    if (axis == 1) return p.xz * invHex;
    return p.xy * invHex;
}

void main()
{
    vec3 n = normalize(vNormal);
    vec3 impactN = normalize(vImpactN);
    vec3 toCam = normalize(uSim.uCameraPosition.xyz - vWorldPos);
    float ndv = abs(dot(n, toCam));
    float fresnel = pow(clamp(1.0 - ndv, 0.0, 1.0), 2.2);

    float hexSize = clamp(vParams.x, 0.08, 1.75);
    float lineWidth = clamp(vParams.y, 0.02, 0.45);
    float ripW = max(0.04, vParams.z);
    float ripSpeed = max(0.05, vParams.w);
    float intensity = clamp(vRipple.a, 0.0, 2.0);
    bool idle = (vFlags & 1u) != 0u;
    bool meshMode = (vFlags & 2u) != 0u;

    // Normals only choose which planar projection dominates — they do not
    // define hex spacing. Sphere keeps direction-space UVs; mesh samples a
    // fixed object-space hex lattice from local position.
    vec3 triW = triplanarWeights(n);
    vec2 uvX, uvY, uvZ;
    vec3 noiseP;
    if (meshMode)
    {
        float invHex = 1.0 / max(0.05, hexSize);
        uvX = posFaceUv(vLocalPos, 0, invHex);
        uvY = posFaceUv(vLocalPos, 1, invHex);
        uvZ = posFaceUv(vLocalPos, 2, invHex);
        noiseP = vLocalPos;
    }
    else
    {
        float density = 1.6 / hexSize; // hexes across each cube face's [-1,1] extent
        uvX = cubeFaceUv(n, 0) * density;
        uvY = cubeFaceUv(n, 1) * density;
        uvZ = cubeFaceUv(n, 2) * density;
        noiseP = n;
    }

    float outline = hexOutline(uvX, lineWidth) * triW.x
                   + hexOutline(uvY, lineWidth) * triW.y
                   + hexOutline(uvZ, lineWidth) * triW.z;

    float cellGlow = clamp(hexEdgeField(uvX) / 0.5, 0.0, 1.0) * triW.x
                    + clamp(hexEdgeField(uvY) / 0.5, 0.0, 1.0) * triW.y
                    + clamp(hexEdgeField(uvZ) / 0.5, 0.0, 1.0) * triW.z;

    float sparkle = hexSparkle(uvX, uSim.uTime) * triW.x
                   + hexSparkle(uvY, uSim.uTime) * triW.y
                   + hexSparkle(uvZ, uSim.uTime) * triW.z;

    float flow = flowNoise(noiseP, uSim.uTime);

    const float PI = 3.14159265;
    // Sphere: angular distance from impact pole. Mesh: normalized local +Z → -Z
    // so the same Ripple Speed takes the same time regardless of mesh depth.
    float ang;
    if (meshMode)
    {
        float zMin = vZBounds.x;
        float zMax = vZBounds.y;
        float zSpan = max(1e-5, zMax - zMin);
        float zT = clamp((zMax - vLocalPos.z) / zSpan, 0.0, 1.0); // 0 at +Z front
        ang = zT * PI;
    }
    else
    {
        ang = acos(clamp(dot(n, impactN), -1.0, 1.0));
    }
    float lifeT = clamp(vAge01, 0.0, 1.0);

    // Single universal speed (Ripple Speed) drives the entire life cycle: how
    // fast the wave sweeps from the impact point to the far pole, and — since
    // the fade envelope below is keyed off that same sweep — how fast the
    // whole shield (hex grid AND sphere membrane) fades in and back out.
    float rippleFront = lifeT * ripSpeed * PI;
    float travel = clamp(rippleFront / PI, 0.0, 1.0); // 0 at impact .. 1 at the far pole

    // Organic wavefront: perturb with static noise in the same space as the
    // hex projection (normal on sphere, object-pos on mesh).
    float frontNoise = noise3D(noiseP * 2.4 + vec3(11.3, 4.7, 8.1));
    float angFront = max(0.0, ang + frontNoise * ripW * 0.9);

    // Staggered per-hex reveal: each hex cell (via the same per-cell hash used
    // for sparkle) gets its own small timing offset around the front, so cells
    // snap on in a cascading, semi-random order instead of every hex lighting
    // in perfect lockstep — reads as an organic "power-up" rather than a single
    // mechanically uniform sweep. Only gates the reveal/fill/sparkle state, not
    // the hex outline geometry itself, so the honeycomb shape stays crisp.
    float staggerX = hexCellRand(uvX);
    float staggerY = hexCellRand(uvY);
    float staggerZ = hexCellRand(uvZ);
    float hexStagger01 = staggerX * triW.x + staggerY * triW.y + staggerZ * triW.z;
    float angReveal = max(0.0, angFront + (hexStagger01 - 0.5) * ripW * 1.3);

    float band = 1.0 - smoothstep(0.0, ripW, abs(angFront - rippleFront));
    float revealed = 1.0 - smoothstep(rippleFront, rippleFront + ripW * 1.55, angReveal);
    float trail = smoothstep(rippleFront + ripW * 2.0, max(0.0, rippleFront - ripW * 2.6), angFront);
    float impactGlow = exp(-ang * ang * 9.0) * (1.0 - travel * 0.8);

    // Fade the whole shield in as the wave leaves the impact point.
    float fadeIn = smoothstep(0.0, 0.10, travel);
    // Global dimming that declines steadily across the ENTIRE sweep and
    // reaches exactly zero the instant the wave reaches the far pole. Must be
    // a continuous, visible decline the whole way (linear) — anything that
    // stays near-full brightness for most of the travel and only drops near
    // the end reads as "arrives, then fades," which is the opposite of what
    // we want ("already faded out by the time it arrives").
    float globalTravelFade = clamp(1.0 - travel, 0.0, 1.0);
    // Safety net in case Ripple Speed is slow enough that the wave never
    // reaches the far pole before the particle actually dies.
    float deathFade = 1.0 - smoothstep(0.92, 1.0, lifeT);

    // Comet-trail: each point fades the moment the wave sweeps past it, so
    // only a band behind the front stays lit — not the whole traveled path.
    // Measured in arc-length (radians) behind the front rather than time, so
    // the glowing trail always covers the same portion of the sphere no
    // matter how fast Ripple Speed is set. Ripple Width doubles as the
    // trail's decay length (widened for a longer, slower-fading tail).
    float behindRad = max(0.0, rippleFront - angFront);
    float trailLenRad = clamp(ripW * 4.5, 0.25, 2.8);
    float cometFade = exp(-behindRad / trailLenRad);

    float lifeFade = idle
        ? mix(0.75, 1.0, smoothstep(0.0, 0.05, lifeT))
        : (fadeIn * globalTravelFade * deathFade * cometFade);

    // Sparkle/flow/internal-fill only show up where the shield has actually
    // been revealed — no flickering, drifting energy, or filled hexes ahead
    // of the wavefront on cells that aren't lit yet.
    float sparkleGate = idle ? 1.0 : revealed;
    float sparkleVis = sparkle * sparkleGate;
    float flowVis = flow * sparkleGate;

    // Internal hex fill: at strength 0 the hex interiors stay as before
    // (dark, just the faint membrane glow); at strength 1 they're fully
    // solid, opaque Internal Hex Color — an exact flat-filled hexagon, not a
    // translucent wash on top. Excludes the outline itself (that stays its
    // own crisp bright line on top of the fill) and fades in/out with the
    // same lifeFade/reveal timeline as the rest of the shield. `fillT` is
    // used as a straight replace (mix), not an additive layer, further down
    // — that's what makes strength read as a true 0..1 alpha over a solid
    // color rather than an overlay glow.
    float internalStrength = clamp(vInternal.w, 0.0, 1.0);
    vec3 internalColor = vInternal.xyz;
    float interiorMask = clamp(1.0 - outline, 0.0, 1.0); // exact hex-shaped interior, flat inside, 0 right on the line
    float fillT = internalStrength * lifeFade * sparkleGate * interiorMask;

    // The honeycomb outlines themselves fade in/out with the ripple front.
    float outlineVis = idle
        ? (0.55 + fresnel * 0.35 + sparkleVis * 0.9)
        : ((0.20 + revealed * 0.55 + band * 1.25 + trail * 0.35 + impactGlow + sparkleVis * 0.85) * intensity);

    float shellVis = idle ? (0.55 + sparkleVis * 0.20) : (0.32 + revealed * 0.32 + fresnel * 0.50 + sparkleVis * 0.15);
    // Gentle undulation from the drifting noise — subtle, never overpowers
    // the ripple/hex read of the shield.
    shellVis *= mix(0.82, 1.18, flowVis);

    // Membrane: soft, subtly brighter toward hex centers — never as bright as outlines.
    float shell = shellVis * max(0.35, vColor.a) * lifeFade * mix(0.65, 1.0, cellGlow);
    float grid = outline * outlineVis * lifeFade;

    vec3 shellRgb = vColor.rgb * (0.40 + fresnel * 0.65 + flowVis * 0.12);
    vec3 edgeRgb = mix(vColor.rgb * 1.8, vRipple.rgb, 0.55) * (1.1 + band * 1.6 + impactGlow * 2.2);

    vec3 baseRgb = shellRgb * shell + edgeRgb * grid;
    float baseAlpha = clamp(shell * 1.25 + grid * 1.55, 0.0, 1.0);

    // Replace (not add) — at fillT 1 this is exactly internalColor at full
    // opacity, with zero contribution left over from the shell/glow layers.
    vec3 rgb = mix(baseRgb, internalColor, fillT);
    float a = mix(baseAlpha, 1.0, fillT);

    if (a < 0.01)
        discard;

    oColor = vec4(rgb, a);
    outOverlayLinearDepth = particleLinearViewDepth();
}
