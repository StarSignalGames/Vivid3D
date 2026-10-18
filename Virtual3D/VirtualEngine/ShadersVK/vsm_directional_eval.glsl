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

// Interleaved gradient noise — per-pixel rotation for Vogel disk (three.js / Jimenez).
float VsmIgn(vec2 p) {
    return fract(52.9829189 * fract(dot(p, vec2(0.06711056, 0.00583715))));
}

// Golden-angle Vogel disk sample in [-1,1] disk.
vec2 VsmVogel(int i, int n, float phi) {
    float r = sqrt((float(i) + 0.5) / float(n));
    float theta = float(i) * 2.399963229728653 + phi;
    return vec2(cos(theta), sin(theta)) * r;
}

// Sample one clipmap page at light-space (r,u). Returns depth in [0,1], or -1 if page missing.
float VsmSampleAt(uint lightIndex, uint level, int worldX, int worldY,
                  float r, float u, float pageWorld, float pageRes,
                  float atlasAxis, int originX, int originY)
{
    if (worldX < originX || worldY < originY || worldX >= originX + 8 || worldY >= originY + 8)
        return -1.0;
    uint localX = uint(worldX & 7);
    uint localY = uint(worldY & 7);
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
    // Keep bilinear inside this physical tile (neighbor pages cover the rest).
    vec2 pageUv = clamp(vec2(pu, pv), texel * atlasAxis, vec2(1.0) - texel * atlasAxis);
    vec2 atlasUv = (tile + pageUv) / atlasAxis;
    return texture(uVsmAtlas, atlasUv).r;
}

// Resolve (r,u) to its owning page, with fallback to a known page if the neighbor is unfinished.
float VsmSampleResolved(uint lightIndex, uint level, float r, float u, float pageWorld, float pageRes,
                        float atlasAxis, int originX, int originY,
                        int fallbackX, int fallbackY)
{
    int worldX = int(floor(r / pageWorld));
    int worldY = int(floor(u / pageWorld));
    float d = VsmSampleAt(lightIndex, level, worldX, worldY, r, u, pageWorld, pageRes, atlasAxis, originX, originY);
    if (d >= 0.0)
        return d;
    return VsmSampleAt(lightIndex, level, fallbackX, fallbackY, r, u, pageWorld, pageRes, atlasAxis, originX, originY);
}

float VsmPcfHard(uint lightIndex, uint level, int worldX, int worldY,
                 float r, float u, float pageWorld, float pageRes,
                 float atlasAxis, int originX, int originY)
{
    float worldPerTexel = pageWorld * (1.0 + 1.0 / pageRes) / pageRes;
    float blocked = 0.0;
    for (int y = 0; y <= 1; y++) {
        for (int x = 0; x <= 1; x++) {
            float sr = r + (float(x) - 0.5) * worldPerTexel;
            float su = u + (float(y) - 0.5) * worldPerTexel;
            float d = VsmSampleResolved(lightIndex, level, sr, su, pageWorld, pageRes, atlasAxis, originX, originY, worldX, worldY);
            blocked += max(d, 0.0);
        }
    }
    return blocked * 0.25;
}

// Vogel-disk PCF: light-space taps so page crossings hit neighbors; radius from level-0
// world texels so coarser levels do not thicken the penumbra.
float VsmPcfSoft(uint lightIndex, uint level, int worldX, int worldY,
                 float r, float u, float pageWorld, float pageWorld0, float pageRes,
                 float atlasAxis, int originX, int originY,
                 int taps, float radiusTexels)
{
    float phi = VsmIgn(gl_FragCoord.xy) * 6.28318530718;
    float worldPerTexel0 = pageWorld0 * (1.0 + 1.0 / pageRes) / pageRes;
    float radius = radiusTexels * worldPerTexel0;
    float blocked = 0.0;
    float weight = 0.0;
    for (int i = 0; i < taps; i++) {
        vec2 o = VsmVogel(i, taps, phi) * radius;
        float d = VsmSampleResolved(lightIndex, level, r + o.x, u + o.y, pageWorld, pageRes,
                                    atlasAxis, originX, originY, worldX, worldY);
        if (d >= 0.0) {
            blocked += d;
            weight += 1.0;
        }
    }
    return weight > 0.0 ? blocked / weight : 1.0;
}

float EvaluateDirectionalVSM(uint lightIndex, vec3 worldPos, vec3 normal) {
    if (lightIndex >= 16u) return 1.0;
    uint base = lightIndex * 8u;
    vec4 orientation = uVsmLights[base + 0u];
    if (orientation.w < 0.5) return 1.0;
    // softTier: 0 hard, 1 Low (4), 2 Mid (8), 3 High (16)
    float softTier = clamp(orientation.w - 1.0, 0.0, 3.0);
    vec4 right4 = uVsmLights[base + 1u];
    vec4 up4 = uVsmLights[base + 2u];
    vec3 right = right4.xyz;
    vec3 upv = up4.xyz;
    float pageRes = max(right4.w, 1.0);
    float atlasAxis = max(up4.w, 1.0);
    vec4 depth = uVsmLights[base + 3u];
    float pageWorld0 = max(uVsmLights[base + 4u].z, 1e-4);
    // Small normal bias; keep it modest so RU stays on the same page.
    vec3 samplePos = worldPos + normal * 0.02;
    float r = dot(samplePos, right);
    float u = dot(samplePos, upv);
    for (uint level = 0u; level < 4u; level++) {
        vec4 info = uVsmLights[base + 4u + level];
        float pageWorld = info.z;
        int originX = int(info.x);
        int originY = int(info.y);
        int worldX = int(floor(r / pageWorld));
        int worldY = int(floor(u / pageWorld));
        if (worldX < originX || worldY < originY || worldX >= originX + 8 || worldY >= originY + 8)
            continue;
        uint localX = uint(worldX & 7);
        uint localY = uint(worldY & 7);
        uint pageIndex = lightIndex * VSM_PAGES_PER_LIGHT + level * VSM_PAGES_PER_LEVEL + localY * VSM_AXIS + localX;
        ClipmapPage page = uVsmPages[pageIndex];
        if (page.physical == 0xFFFFFFFFu || page.state != 1u || page.worldX != worldX || page.worldY != worldY)
            continue;

        float lz = dot(samplePos, orientation.xyz);
        float receiver = (lz - depth.x) / max(depth.y, 0.001);
        if (receiver < 0.0 || receiver > 1.0)
            continue;

        float closest;
        if (softTier < 0.5) {
            closest = VsmPcfHard(lightIndex, level, worldX, worldY, r, u, pageWorld, pageRes,
                                 atlasAxis, originX, originY);
        } else {
            int taps = softTier < 1.5 ? 4 : (softTier < 2.5 ? 8 : 16);
            float radiusTexels = softTier < 1.5 ? 1.5 : (softTier < 2.5 ? 2.5 : 3.5);
            closest = VsmPcfSoft(lightIndex, level, worldX, worldY, r, u, pageWorld, pageWorld0, pageRes,
                                 atlasAxis, originX, originY, taps, radiusTexels);
        }
        // Cleared page — try coarser. Do not fall through on "lit": open ground also
        // has closest≈receiver, and coarse levels then paint blocky false shadows.
        if (closest > 0.998)
            continue;
        float bias = 0.1 / max(depth.y, 0.001);
        return (receiver - bias) > closest ? 0.0 : 1.0;
    }
    return 1.0;
}
