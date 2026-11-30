#ifndef VSM_COORDS_GLSL
#define VSM_COORDS_GLSL

#include "vsm_common.glsl"

struct VsmTileMapping {
    uvec2 virtTile;
    uvec2 physTile;
    vec2  virtUv;
    vec2  atlasUv;
    ivec2 atlasTexel;
    bool  valid;
    uint  mipLevel;
    uint  cubeFace;
};

ivec2 vsmAtlasTexelFromVirtTexel(uvec2 physTile, uvec2 virtTexel, uvec2 virtTile, uint tileSize, bool flipY) {
    uvec2 inTile = virtTexel - virtTile * tileSize;
    if (flipY)
        inTile.y = tileSize - 1u - inTile.y;
    return ivec2(physTile) * int(tileSize) + ivec2(inTile);
}

vec2 vsmAtlasUvFromTexel(ivec2 atlasTexel, uint physicalAtlasRes) {
    return (vec2(atlasTexel) + 0.5) / float(physicalAtlasRes);
}

uint vsmPageIndex2D(VsmLightDesc ld, uvec2 virtTile) {
    return ld.pageTableBase + virtTile.y * ld.virtualTilesXY + virtTile.x;
}

uint vsmPageIndexPoint(VsmLightDesc ld, uint face, uvec2 virtTile) {
    return ld.pageTableBase + face * ld.pagesPerFace + virtTile.y * ld.virtualTilesXY + virtTile.x;
}

vec3 vsmWorldToShadowNdc2D(vec3 worldPos, VsmLightDesc ld) {
    vec4 c = ld.shadowProj * ld.shadowView * vec4(worldPos, 1.0);
    vec3 ndc = c.xyz / max(c.w, 1e-6);
    ndc.xy = ndc.xy * 0.5 + 0.5;
    return clamp(ndc, vec3(0.0), vec3(1.0));
}

int vsmSelectCubeFace(vec3 dir) {
    vec3 a = abs(dir);
    if (a.x >= a.y && a.x >= a.z) return dir.x >= 0.0 ? 0 : 1;
    if (a.y >= a.z) return dir.y >= 0.0 ? 2 : 3;
    return dir.z >= 0.0 ? 4 : 5;
}

bool vsmPointFaceVisible(vec3 worldPos, VsmPointFace pf) {
    vec4 c = pf.proj * pf.view * vec4(worldPos, 1.0);
    vec3 ndc = c.xyz / max(c.w, 1e-6);
    ndc.xy = ndc.xy * 0.5 + 0.5;
    return all(greaterThanEqual(ndc.xy, vec2(0.0))) && all(lessThanEqual(ndc.xy, vec2(1.0)))
        && ndc.z >= 0.0 && ndc.z <= 1.0;
}

uvec2 vsmVirtTexelFromNdc(vec2 ndcXY, uint virtualRes) {
    return min(uvec2(clamp(ndcXY, vec2(0.0), vec2(1.0)) * float(virtualRes)), uvec2(virtualRes - 1u));
}

uvec2 vsmVirtTileFromNdc(vec2 ndcXY, uint virtualRes, uint tileSize, VsmLightDesc ld) {
    return vsmVirtTexelFromNdc(ndcXY, virtualRes) / tileSize + ld.virtualOrigin;
}

// Face UV in [0,1] — must match shadow_bf.vert raster (no extra Y flip).
bool vsmPointFaceUv(vec3 worldPos, VsmPointFace pf, out vec2 uv) {
    vec4 clip = pf.proj * pf.view * vec4(worldPos, 1.0);
    if (clip.w <= 1e-6) {
        uv = vec2(0.0);
        return false;
    }
    uv = clip.xy / clip.w * 0.5 + 0.5;
    return all(greaterThanEqual(uv, vec2(0.0))) && all(lessThanEqual(uv, vec2(1.0)));
}

// Near cubemap face edges, two faces can disagree — sample both when axes are nearly equal.
void vsmPointSeamFaces(vec3 dir, out int faceA, out int faceB, out bool useDual) {
    vec3 a = abs(dir);
    const float seam = 0.09;
    useDual = false;
    faceB = -1;
    faceA = vsmSelectCubeFace(dir);

    float m = max(max(a.x, a.y), a.z);
    if (m < 1e-6)
        return;

    if (a.z <= m * (1.0 - seam * 0.5)) {
        float mn = min(a.x, a.y);
        float mx = max(a.x, a.y);
        if (mx > 0.0 && mn / mx > (1.0 - seam)) {
            useDual = true;
            faceA = dir.x >= 0.0 ? 0 : 1;
            faceB = dir.y >= 0.0 ? 2 : 3;
            return;
        }
    }
    if (a.y <= m * (1.0 - seam * 0.5)) {
        float mn = min(a.x, a.z);
        float mx = max(a.x, a.z);
        if (mx > 0.0 && mn / mx > (1.0 - seam)) {
            useDual = true;
            faceA = dir.x >= 0.0 ? 0 : 1;
            faceB = dir.z >= 0.0 ? 4 : 5;
            return;
        }
    }
    if (a.x <= m * (1.0 - seam * 0.5)) {
        float mn = min(a.y, a.z);
        float mx = max(a.y, a.z);
        if (mx > 0.0 && mn / mx > (1.0 - seam)) {
            useDual = true;
            faceA = dir.y >= 0.0 ? 2 : 3;
            faceB = dir.z >= 0.0 ? 4 : 5;
        }
    }
}

bool vsmWorldToVirtualTileVisible2D(vec3 worldPos, VsmLightDesc ld) {
    vec3 ndc = vsmWorldToShadowNdc2D(worldPos, ld);
    vec2 boundsMin = ld.clipPlanes.xy;
    vec2 boundsMax = vec2(1.0) - ld.clipPlanes.xy;
    return all(greaterThanEqual(ndc.xy, boundsMin)) && all(lessThanEqual(ndc.xy, boundsMax))
        && ndc.z >= 0.0 && ndc.z <= 1.0;
}

uvec2 vsmWorldToVirtualTile2D(vec3 worldPos, VsmLightDesc ld, uint virtualRes, uint tileSize) {
    vec3 ndc = vsmWorldToShadowNdc2D(worldPos, ld);
    return vsmVirtTileFromNdc(ndc.xy, virtualRes, tileSize, ld);
}

// Must match VulkanVsmManager.BuildTileBiasMat (OpenTK row bias → GLSL column mat4).
// guardTexels > 0 expands the raster frustum so adjacent virtual tiles overlap slightly.
mat4 vsmTileBiasMat(uvec2 virtTile, uint virtualRes, uint tileSize, float guardTexels) {
    float ts = float(tileSize);
    float virtualResF = float(virtualRes);
    float padded = ts + 2.0 * guardTexels;
    float ox = max(float(virtTile.x) * ts - guardTexels, 0.0) / virtualResF;
    float oy = max(float(virtTile.y) * ts - guardTexels, 0.0) / virtualResF;
    float sx = min(padded / virtualResF, max(1.0 - ox, 1e-6));
    float sy = min(padded / virtualResF, max(1.0 - oy, 1e-6));
    float tx = (1.0 - 2.0 * ox - sx) / sx;
    float ty = (1.0 - 2.0 * oy - sy) / sy;
    // No Y flip: tile Y must increase with face UV.y, matching the single-tile (128) raster/sample convention.
    return mat4(
        vec4(1.0 / sx, 0.0, 0.0, 0.0),
        vec4(0.0, 1.0 / sy, 0.0, 0.0),
        vec4(0.0, 0.0, 1.0, 0.0),
        vec4(tx, ty, 0.0, 1.0));
}

vec2 vsmAtlasUvFromTileLocal(uvec2 physTile, vec2 tileLocal, VsmGlobals g) {
    vec2 atlasTexel = vec2(physTile) * float(g.tileSize) + tileLocal * float(g.tileSize);
    return atlasTexel / float(g.physicalAtlasRes);
}

vec2 vsmTileLocalFromFaceClip(mat4 bias, vec4 faceClip) {
    vec4 tileClip = bias * faceClip;
    return clamp(tileClip.xy / max(tileClip.w, 1e-6) * 0.5 + 0.5, vec2(0.0), vec2(1.0));
}

ivec2 vsmAtlasTexelFromTileLocal01(uvec2 physTile, vec2 tileLocal01, uint tileSize) {
    uvec2 inTile = min(uvec2(clamp(tileLocal01, vec2(0.0), vec2(1.0)) * float(tileSize)), uvec2(tileSize - 1u));
    return ivec2(physTile) * int(tileSize) + ivec2(inTile);
}

// Multi-tile raster post-multiplies face clip by vsmTileBiasMat in shadow_bf.vert.
ivec2 vsmAtlasTexelFromBiasedFaceClip(vec4 faceClip, uvec2 virtTile, uvec2 physTile,
    uint virtualRes, uint tileSize, float guardTexels) {
    mat4 bias = vsmTileBiasMat(virtTile, virtualRes, tileSize, guardTexels);
    vec2 tileLocal = vsmTileLocalFromFaceClip(bias, faceClip);
    return vsmAtlasTexelFromTileLocal01(physTile, tileLocal, tileSize);
}

// Multi-tile raster post-multiplies vsmTileBiasMat (+ guard) in shadow_bf.vert — sampling must use the same bias.
ivec2 vsmPointAtlasTexelForFaceUv(vec2 faceUv, vec3 worldPos, VsmPointFace pf, VsmLightDesc ld,
    uvec2 virtTile, uvec2 physTile, uint virtualRes, uint tileSize) {
    if (ld.virtualTilesXY <= 1u) {
        uvec2 virtTexel = vsmVirtTexelFromNdc(faceUv, virtualRes);
        return vsmAtlasTexelFromVirtTexel(physTile, virtTexel, virtTile, tileSize, false);
    }

    vec4 faceClip = pf.proj * pf.view * vec4(worldPos, 1.0);
    if (faceClip.w <= 1e-6)
        return ivec2(-1);

    vec2 clipNdc = faceUv * 2.0 - 1.0;
    faceClip.xy = clipNdc * faceClip.w;

    return vsmAtlasTexelFromBiasedFaceClip(faceClip, virtTile, physTile, virtualRes, tileSize, VSM_TILE_GUARD_TEXELS);
}

float vsmReceiverDepthTile2D(vec3 worldPos, VsmLightDesc ld, uvec2 virtTile, uint virtualRes, uint tileSize) {
    vec4 faceClip = ld.shadowProj * ld.shadowView * vec4(worldPos, 1.0);
    mat4 bias = vsmTileBiasMat(virtTile, virtualRes, tileSize, 0.0);
    vec4 tileClip = bias * faceClip;
    return tileClip.z / max(tileClip.w, 1e-6);
}

VsmTileMapping vsmLookupMapping2D(vec3 worldPos, VsmLightDesc ld, VsmPageEntry entry, VsmGlobals g,
                                    uint virtualRes, uvec2 virtTileMip, uint mipLevel) {
    VsmTileMapping m;
    m.cubeFace = 0u;
    m.virtUv = vsmWorldToShadowNdc2D(worldPos, ld).xy;
    m.virtTile = virtTileMip;
    m.mipLevel = mipLevel;

    m.valid = (entry.packed & VSM_FLAG_VALID) != 0u;
    if (!m.valid) {
        m.atlasTexel = ivec2(-1);
        return m;
    }

    uint physX = entry.packed & 0xFFFu;
    uint physY = (entry.packed >> 12u) & 0xFFFu;
    m.physTile = uvec2(physX, physY);

    if (ld.virtualTilesXY > 1u) {
        vec4 faceClip = ld.shadowProj * ld.shadowView * vec4(worldPos, 1.0);
        vec2 clipNdc = m.virtUv * 2.0 - 1.0;
        faceClip.xy = clipNdc * faceClip.w;
        m.atlasTexel = vsmAtlasTexelFromBiasedFaceClip(faceClip, m.virtTile, m.physTile, virtualRes, g.tileSize, VSM_TILE_GUARD_TEXELS);
    } else {
        uvec2 virtTexel = vsmVirtTexelFromNdc(m.virtUv, virtualRes);
        m.atlasTexel = vsmAtlasTexelFromVirtTexel(m.physTile, virtTexel, m.virtTile, g.tileSize, false);
    }
    m.atlasUv = vsmAtlasUvFromTexel(m.atlasTexel, g.physicalAtlasRes);
    return m;
}

VsmTileMapping vsmLookupPoint(vec3 worldPos, VsmLightDesc ld, VsmPageEntry entry, VsmGlobals g,
                              VsmPointFace pf, uint face, uint virtualRes, uvec2 virtTileMip, uint mipLevel) {
    VsmTileMapping m;
    m.cubeFace = face;
    vec2 uv;
    if (!vsmPointFaceUv(worldPos, pf, uv)) {
        m.valid = false;
        m.atlasTexel = ivec2(-1);
        return m;
    }
    m.virtUv = uv;
    m.virtTile = virtTileMip;
    m.mipLevel = mipLevel;

    m.valid = (entry.packed & VSM_FLAG_VALID) != 0u;
    if (!m.valid) {
        m.atlasTexel = ivec2(-1);
        return m;
    }

    uint physX = entry.packed & 0xFFFu;
    uint physY = (entry.packed >> 12u) & 0xFFFu;
    m.physTile = uvec2(physX, physY);

    m.atlasTexel = vsmPointAtlasTexelForFaceUv(m.virtUv, worldPos, pf, ld, m.virtTile, m.physTile, virtualRes, g.tileSize);
    m.atlasUv = vsmAtlasUvFromTexel(m.atlasTexel, g.physicalAtlasRes);
    return m;
}

mat4 vsmBuildTileRasterMatrix(mat4 view, mat4 proj, uvec2 virtTile, VsmGlobals g, uint virtualRes) {
    return vsmTileBiasMat(virtTile, virtualRes, g.tileSize, VSM_TILE_GUARD_TEXELS) * proj * view;
}

#endif
