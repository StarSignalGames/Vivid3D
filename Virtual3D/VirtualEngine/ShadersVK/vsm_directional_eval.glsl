// Directional clipmap shadow sampling — keep this path simple and stable.
// Prefer correct general-purpose bias over sealing every hairline interior leak.
layout(set = 2, binding = 12) uniform sampler2D uVsmAtlas;
struct ClipmapPage {
    uint physical;
    uint state;
    int worldX;
    int worldY;
};
layout(std430, set = 2, binding = 13) readonly buffer VsmPages { ClipmapPage uVsmPages[]; };
layout(std430, set = 2, binding = 14) readonly buffer VsmLights { vec4 uVsmLights[]; };

const uint VSM_PAGES_PER_LIGHT = 256u;
const uint VSM_PAGES_PER_LEVEL = 64u;
const uint VSM_AXIS = 8u;

float VsmIgn(vec2 p) {
    return fract(52.9829189 * fract(dot(p, vec2(0.06711056, 0.00583715))));
}

vec2 VsmVogel(int i, int n, float phi) {
    float r = sqrt((float(i) + 0.5) / float(n));
    float theta = float(i) * 2.399963229728653 + phi;
    return vec2(cos(theta), sin(theta)) * r;
}

float VsmSampleAt(uint lightIndex, uint level, int worldX, int worldY,
                  float r, float u, float pageWorld, float pageRes,
                  float atlasAxis, int originX, int originY)
{
    if (worldX < originX || worldY < originY || worldX >= originX + 8 || worldY >= originY + 8)
        return -1.0;
    // Must match FillRequests: slot = ly * 8 + lx with lx = worldX - originX.
    uint localX = uint(worldX - originX);
    uint localY = uint(worldY - originY);
    uint pageIndex = lightIndex * VSM_PAGES_PER_LIGHT + level * VSM_PAGES_PER_LEVEL + localY * VSM_AXIS + localX;
    ClipmapPage page = uVsmPages[pageIndex];
    if (page.physical == 0xFFFFFFFFu || page.state != 1u || page.worldX != worldX || page.worldY != worldY)
        return -1.0;

    float centerR = (float(worldX) + 0.5) * pageWorld;
    float centerU = (float(worldY) + 0.5) * pageWorld;
    float halfPage = pageWorld * 0.5 * (1.0 + 1.0 / pageRes);
    float pu = (r - centerR) / halfPage * 0.5 + 0.5;
    float pv = (u - centerU) / halfPage * 0.5 + 0.5;

    float atlasTexels = atlasAxis * pageRes;
    vec2 texel = vec2(1.0 / max(atlasTexels, 1.0));
    vec2 tile = vec2(float(page.physical % uint(atlasAxis)), float(page.physical / uint(atlasAxis)));
    vec2 pageUv = clamp(vec2(pu, pv), texel * atlasAxis, vec2(1.0) - texel * atlasAxis);
    vec2 atlasUv = (tile + pageUv) / atlasAxis;
    float depthSample = texture(uVsmAtlas, atlasUv).r;
    // Cleared tiles stay at 1.0. Treat as missing so sampling falls through to a
    // coarser page — ready-but-empty fine pages otherwise read as lit floor holes.
    if (depthSample >= 0.9999)
        return -1.0;
    return depthSample;
}

// Sample the page that owns (r,u). Missing pages return -1 (PCF skips that tap).
// Never fall back to a neighbor page — that remaps UVs onto the wrong depth tile and
// produces blocky black stair trails along page borders.
float VsmSampleResolved(uint lightIndex, uint level, float r, float u, float pageWorld, float pageRes,
                        float atlasAxis, int originX, int originY)
{
    int worldX = int(floor(r / pageWorld));
    int worldY = int(floor(u / pageWorld));
    return VsmSampleAt(lightIndex, level, worldX, worldY, r, u, pageWorld, pageRes, atlasAxis, originX, originY);
}

// 3×3 PCF in light-plane texels. Average visibility (not depth).
float VsmPcf3x3(uint lightIndex, uint level,
                float r, float u, float pageWorld, float pageRes,
                float atlasAxis, int originX, int originY,
                float receiver, float bias)
{
    float worldPerTexel = pageWorld * (1.0 + 1.0 / pageRes) / pageRes;
    float lit = 0.0;
    float weight = 0.0;
    for (int y = -1; y <= 1; y++) {
        for (int x = -1; x <= 1; x++) {
            float d = VsmSampleResolved(
                lightIndex, level,
                r + float(x) * worldPerTexel,
                u + float(y) * worldPerTexel,
                pageWorld, pageRes, atlasAxis, originX, originY);
            if (d < 0.0)
                continue;
            lit += ((receiver - bias) > d) ? 0.0 : 1.0;
            weight += 1.0;
        }
    }
    return weight > 0.0 ? lit / weight : -1.0;
}

float VsmPcfSoft(uint lightIndex, uint level,
                 float r, float u, float pageWorld, float pageWorld0, float pageRes,
                 float atlasAxis, int originX, int originY,
                 int taps, float radiusTexels,
                 float receiver, float bias)
{
    float phi = VsmIgn(gl_FragCoord.xy) * 6.28318530718;
    float worldPerTexel0 = pageWorld0 * (1.0 + 1.0 / pageRes) / pageRes;
    float radius = radiusTexels * worldPerTexel0;
    float lit = 0.0;
    float weight = 0.0;
    for (int i = 0; i < taps; i++) {
        vec2 o = VsmVogel(i, taps, phi) * radius;
        float d = VsmSampleResolved(lightIndex, level, r + o.x, u + o.y, pageWorld, pageRes,
                                    atlasAxis, originX, originY);
        if (d < 0.0)
            continue;
        lit += ((receiver - bias) > d) ? 0.0 : 1.0;
        weight += 1.0;
    }
    return weight > 0.0 ? lit / weight : -1.0;
}

float EvaluateDirectionalVSM(uint lightIndex, vec3 worldPos, vec3 normal, float lodSlack) {
    if (lightIndex >= 16u) return 1.0;
    uint base = lightIndex * 8u;
    vec4 orientation = uVsmLights[base + 0u];
    if (orientation.w < 0.5) return 1.0;

    float softTier = clamp(orientation.w - 1.0, 0.0, 3.0);
    vec4 right4 = uVsmLights[base + 1u];
    vec4 up4 = uVsmLights[base + 2u];
    vec3 right = right4.xyz;
    vec3 upv = up4.xyz;
    float pageRes = max(right4.w, 1.0);
    float atlasAxis = max(up4.w, 1.0);
    vec4 depth = uVsmLights[base + 3u];
    vec4 level0 = uVsmLights[base + 4u];
    float pageWorld0 = max(level0.z, 1e-4);
    // ShadowBias (world units). Default 0.005 ≈ half a centimetre + slope term below.
    float userBias = level0.w > 1e-6 ? level0.w : 0.005;

    vec3 L = -normalize(orientation.xyz);
    float cosTheta = clamp(dot(normal, L), 0.0, 1.0);
    float sinTheta = sqrt(max(1.0 - cosTheta * cosTheta, 0.0));
    float tanTheta = min(sinTheta / max(cosTheta, 1e-3), 8.0);

    float worldTexel0 = pageWorld0 / pageRes;
    // lodSlack is this receiver's Flux geometric error in world units.
    // Each coarser cut stores the max step, not the sum, so a High Performance
    // facet sits further inside the full-mesh shadow than that one number.
    // Three covers those steps. A leaf is zero, so a real shadow on the ground
    // is not lifted. Do not also scale this by the clipmap level.
    float slack = max(lodSlack, 0.0) * 3.0;
    // Keep slope modest. Vertical crate faces with a large tanTheta used to push
    // bias past the crate thickness, so backs went lit while the floor (deeper
    // along the ray) stayed shadowed. Camera move changed which level / normal
    // won and the leak flickered.
    float slopeTexels = min(0.5 + tanTheta, 1.5);
    // Comparison bias only — do not move the sample in world space.
    vec3 samplePos = worldPos;
    float r = dot(samplePos, right);
    float u = dot(samplePos, upv);
    float depthRange = max(depth.y, 0.001);
    // Always bias in finest texels. Scaling by the coarser page's worldTexel
    // doubled the leak every ring and erased self-shadow on thin casters.
    float bias = max((userBias + worldTexel0 * slopeTexels + slack) / depthRange, 1e-6);

    for (uint level = 0u; level < 4u; level++) {
        vec4 info = uVsmLights[base + 4u + level];
        float pageWorld = max(info.z, 1e-4);
        int originX = int(info.x);
        int originY = int(info.y);
        int worldX = int(floor(r / pageWorld));
        int worldY = int(floor(u / pageWorld));
        if (worldX < originX || worldY < originY || worldX >= originX + 8 || worldY >= originY + 8)
            continue;

        uint localX = uint(worldX - originX);
        uint localY = uint(worldY - originY);
        uint pageIndex = lightIndex * VSM_PAGES_PER_LIGHT + level * VSM_PAGES_PER_LEVEL + localY * VSM_AXIS + localX;
        ClipmapPage page = uVsmPages[pageIndex];
        if (page.physical == 0xFFFFFFFFu || page.state != 1u || page.worldX != worldX || page.worldY != worldY)
            continue;

        float lz = dot(samplePos, orientation.xyz);
        float receiver = (lz - depth.x) / depthRange;
        if (receiver < 0.0 || receiver > 1.0)
            continue;

        float visibility;
        if (softTier < 0.5) {
            visibility = VsmPcf3x3(lightIndex, level, r, u, pageWorld, pageRes,
                                   atlasAxis, originX, originY, receiver, bias);
        } else {
            int taps = softTier < 1.5 ? 4 : (softTier < 2.5 ? 8 : 16);
            float radiusTexels = softTier < 1.5 ? 1.5 : (softTier < 2.5 ? 2.5 : 3.5);
            visibility = VsmPcfSoft(lightIndex, level, r, u, pageWorld, pageWorld0, pageRes,
                                    atlasAxis, originX, originY, taps, radiusTexels, receiver, bias);
        }
        if (visibility < 0.0)
            continue;
        return visibility;
    }
    return 1.0;
}
