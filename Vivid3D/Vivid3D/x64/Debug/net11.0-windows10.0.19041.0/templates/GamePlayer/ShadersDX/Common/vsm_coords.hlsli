// Ported from ShadersVK/vsm_coords.glsl
// Pure coordinate-math helpers for the virtual shadow map atlas. No resource bindings
// here (matches the GLSL source). GLSL's `any(lessThan(a,b))` / `all(greaterThanEqual(a,b))`
// style vector-relational calls collapse to plain HLSL vector comparison operators
// (`any(a < b)` / `all(a >= b)`) since HLSL comparison operators are already
// component-wise and return bool vectors.

#ifndef VE_VSM_COORDS_HLSLI
#define VE_VSM_COORDS_HLSLI

#include "vsm_common.hlsli"

struct VsmTileMapping
{
    uint2 virtTile;
    uint2 physTile;
    float2 virtUv;
    float2 atlasUv;
    int2 atlasTexel;
    bool valid;
    uint mipLevel;
    uint cubeFace;
};

int2 vsmAtlasTexelFromVirtTexel(uint2 physTile, uint2 virtTexel, uint2 virtTile, uint tileSize, bool flipY)
{
    uint2 inTile = virtTexel - virtTile * tileSize;
    if (flipY)
        inTile.y = tileSize - 1u - inTile.y;
    return int2(physTile) * int(tileSize) + int2(inTile);
}

float2 vsmAtlasUvFromTexel(int2 atlasTexel, uint physicalAtlasRes)
{
    return (float2(atlasTexel) + 0.5) / float(physicalAtlasRes);
}

uint vsmPageIndex2D(VsmLightDesc ld, uint2 virtTile)
{
    return ld.pageTableBase + virtTile.y * ld.virtualTilesXY + virtTile.x;
}

uint vsmPageIndexPoint(VsmLightDesc ld, uint face, uint2 virtTile)
{
    return ld.pageTableBase + face * ld.pagesPerFace + virtTile.y * ld.virtualTilesXY + virtTile.x;
}

float3 vsmWorldToShadowNdc2D(float3 worldPos, VsmLightDesc ld)
{
    float4 c = mul(ld.shadowProj, mul(ld.shadowView, float4(worldPos, 1.0)));
    float3 ndc = c.xyz / max(c.w, 1e-6);
    ndc.xy = ndc.xy * 0.5 + 0.5;
    return clamp(ndc, float3(0.0, 0.0, 0.0), float3(1.0, 1.0, 1.0));
}

int vsmSelectCubeFace(float3 dir)
{
    float3 a = abs(dir);
    if (a.x >= a.y && a.x >= a.z) return dir.x >= 0.0 ? 0 : 1;
    if (a.y >= a.z) return dir.y >= 0.0 ? 2 : 3;
    return dir.z >= 0.0 ? 4 : 5;
}

bool vsmPointFaceVisible(float3 worldPos, VsmPointFace pf)
{
    float4 c = mul(pf.proj, mul(pf.view, float4(worldPos, 1.0)));
    float3 ndc = c.xyz / max(c.w, 1e-6);
    ndc.xy = ndc.xy * 0.5 + 0.5;
    return all(ndc.xy >= 0.0) && all(ndc.xy <= 1.0) && ndc.z >= 0.0 && ndc.z <= 1.0;
}

uint2 vsmVirtTexelFromNdc(float2 ndcXY, uint virtualRes)
{
    return min(uint2(clamp(ndcXY, float2(0.0, 0.0), float2(1.0, 1.0)) * float(virtualRes)), uint2(virtualRes - 1u, virtualRes - 1u));
}

uint2 vsmVirtTileFromNdc(float2 ndcXY, uint virtualRes, uint tileSize, VsmLightDesc ld)
{
    return vsmVirtTexelFromNdc(ndcXY, virtualRes) / tileSize + ld.virtualOrigin;
}

// Face UV in [0,1] - must match shadow_vsm_tile.vert.hlsl raster (no extra Y flip).
bool vsmPointFaceUv(float3 worldPos, VsmPointFace pf, out float2 uv)
{
    float4 clip = mul(pf.proj, mul(pf.view, float4(worldPos, 1.0)));
    if (clip.w <= 1e-6)
    {
        uv = float2(0.0, 0.0);
        return false;
    }
    uv = clip.xy / clip.w * 0.5 + 0.5;
    return all(uv >= 0.0) && all(uv <= 1.0);
}

// Near cubemap face edges, two faces can disagree - sample both when axes are nearly equal.
void vsmPointSeamFaces(float3 dir, out int faceA, out int faceB, out bool useDual)
{
    float3 a = abs(dir);
    const float seam = 0.09;
    useDual = false;
    faceB = -1;
    faceA = vsmSelectCubeFace(dir);

    float m = max(max(a.x, a.y), a.z);
    if (m < 1e-6)
        return;

    if (a.z <= m * (1.0 - seam * 0.5))
    {
        float mn = min(a.x, a.y);
        float mx = max(a.x, a.y);
        if (mx > 0.0 && mn / mx > (1.0 - seam))
        {
            useDual = true;
            faceA = dir.x >= 0.0 ? 0 : 1;
            faceB = dir.y >= 0.0 ? 2 : 3;
            return;
        }
    }
    if (a.y <= m * (1.0 - seam * 0.5))
    {
        float mn = min(a.x, a.z);
        float mx = max(a.x, a.z);
        if (mx > 0.0 && mn / mx > (1.0 - seam))
        {
            useDual = true;
            faceA = dir.x >= 0.0 ? 0 : 1;
            faceB = dir.z >= 0.0 ? 4 : 5;
            return;
        }
    }
    if (a.x <= m * (1.0 - seam * 0.5))
    {
        float mn = min(a.y, a.z);
        float mx = max(a.y, a.z);
        if (mx > 0.0 && mn / mx > (1.0 - seam))
        {
            useDual = true;
            faceA = dir.y >= 0.0 ? 2 : 3;
            faceB = dir.z >= 0.0 ? 4 : 5;
        }
    }
}

bool vsmWorldToVirtualTileVisible2D(float3 worldPos, VsmLightDesc ld)
{
    float3 ndc = vsmWorldToShadowNdc2D(worldPos, ld);
    float2 boundsMin = ld.clipPlanes.xy;
    float2 boundsMax = float2(1.0, 1.0) - ld.clipPlanes.xy;
    return all(ndc.xy >= boundsMin) && all(ndc.xy <= boundsMax) && ndc.z >= 0.0 && ndc.z <= 1.0;
}

uint2 vsmWorldToVirtualTile2D(float3 worldPos, VsmLightDesc ld, uint virtualRes, uint tileSize)
{
    float3 ndc = vsmWorldToShadowNdc2D(worldPos, ld);
    return vsmVirtTileFromNdc(ndc.xy, virtualRes, tileSize, ld);
}

// Must match VulkanVsmManager.BuildTileBiasMat (OpenTK row bias -> GLSL column mat4).
// guardTexels > 0 expands the raster frustum so adjacent virtual tiles overlap slightly.
float4x4 vsmTileBiasMat(uint2 virtTile, uint virtualRes, uint tileSize, float guardTexels)
{
    float ts = float(tileSize);
    float virtualResF = float(virtualRes);
    float padded = ts + 2.0 * guardTexels;
    float ox = max(float(virtTile.x) * ts - guardTexels, 0.0) / virtualResF;
    float oy = max(float(virtTile.y) * ts - guardTexels, 0.0) / virtualResF;
    float sx = min(padded / virtualResF, max(1.0 - ox, 1e-6));
    float sy = min(padded / virtualResF, max(1.0 - oy, 1e-6));
    float tx = (1.0 - 2.0 * ox - sx) / sx;
    float ty = (1.0 - 2.0 * oy - sy) / sy;
    // No Y flip: tile Y must increase with face UV.y, matching the raster convention.
    // NOTE: GLSL's mat4(col0,col1,col2,col3) constructor takes COLUMNS, while HLSL's
    // float4x4(16 scalars) constructor fills ROW-MAJOR - so the translation (tx,ty), which
    // lived in GLSL's 4th *column*, must be written into HLSL's 4th *row* here to build the
    // same mathematical matrix (see Common/PortingNotes.hlsli section 2).
    return float4x4(
        1.0 / sx, 0.0, 0.0, tx,
        0.0, 1.0 / sy, 0.0, ty,
        0.0, 0.0, 1.0, 0.0,
        0.0, 0.0, 0.0, 1.0);
}

float2 vsmAtlasUvFromTileLocal(uint2 physTile, float2 tileLocal, VsmGlobals g)
{
    float2 atlasTexel = float2(physTile) * float(g.tileSize) + tileLocal * float(g.tileSize);
    return atlasTexel / float(g.physicalAtlasRes);
}

float2 vsmTileLocalFromFaceClip(float4x4 bias, float4 faceClip)
{
    float4 tileClip = mul(bias, faceClip);
    return clamp(tileClip.xy / max(tileClip.w, 1e-6) * 0.5 + 0.5, float2(0.0, 0.0), float2(1.0, 1.0));
}

int2 vsmAtlasTexelFromTileLocal01(uint2 physTile, float2 tileLocal01, uint tileSize)
{
    uint2 inTile = min(uint2(clamp(tileLocal01, float2(0.0, 0.0), float2(1.0, 1.0)) * float(tileSize)), uint2(tileSize - 1u, tileSize - 1u));
    return int2(physTile) * int(tileSize) + int2(inTile);
}

// Multi-tile raster post-multiplies face clip by vsmTileBiasMat in shadow_bf.vert.hlsl.
int2 vsmAtlasTexelFromBiasedFaceClip(float4 faceClip, uint2 virtTile, uint2 physTile,
    uint virtualRes, uint tileSize, float guardTexels)
{
    float4x4 bias = vsmTileBiasMat(virtTile, virtualRes, tileSize, guardTexels);
    float2 tileLocal = vsmTileLocalFromFaceClip(bias, faceClip);
    return vsmAtlasTexelFromTileLocal01(physTile, tileLocal, tileSize);
}

// Multi-tile raster post-multiplies vsmTileBiasMat (+ guard) in shadow_bf.vert.hlsl - sampling must use the same bias.
int2 vsmPointAtlasTexelForFaceUv(float2 faceUv, float3 worldPos, VsmPointFace pf, VsmLightDesc ld,
    uint2 virtTile, uint2 physTile, uint virtualRes, uint tileSize)
{
    if (ld.virtualTilesXY <= 1u)
    {
        uint2 virtTexel = vsmVirtTexelFromNdc(faceUv, virtualRes);
        return vsmAtlasTexelFromVirtTexel(physTile, virtTexel, virtTile, tileSize, false);
    }

    float4 faceClip = mul(pf.proj, mul(pf.view, float4(worldPos, 1.0)));
    if (faceClip.w <= 1e-6)
        return int2(-1, -1);

    float2 clipNdc = faceUv * 2.0 - 1.0;
    faceClip.xy = clipNdc * faceClip.w;

    return vsmAtlasTexelFromBiasedFaceClip(
        faceClip, virtTile, physTile, virtualRes, tileSize, VSM_TILE_GUARD_TEXELS);
}

float vsmReceiverDepthTile2D(float3 worldPos, VsmLightDesc ld, uint2 virtTile, uint virtualRes, uint tileSize)
{
    float4 faceClip = mul(ld.shadowProj, mul(ld.shadowView, float4(worldPos, 1.0)));
    float4x4 bias = vsmTileBiasMat(virtTile, virtualRes, tileSize, 0.0);
    float4 tileClip = mul(bias, faceClip);
    return tileClip.z / max(tileClip.w, 1e-6);
}

VsmTileMapping vsmLookupMapping2D(float3 worldPos, VsmLightDesc ld, VsmPageEntry entry, VsmGlobals g,
    uint virtualRes, uint2 virtTileMip, uint mipLevel)
{
    VsmTileMapping m;
    m.cubeFace = 0u;
    m.virtUv = vsmWorldToShadowNdc2D(worldPos, ld).xy;
    m.virtTile = virtTileMip;
    m.mipLevel = mipLevel;

    m.valid = (entry.packed & VSM_FLAG_VALID) != 0u;
    if (!m.valid)
    {
        m.atlasTexel = int2(-1, -1);
        return m;
    }

    uint physX = entry.packed & 0xFFFu;
    uint physY = (entry.packed >> 12u) & 0xFFFu;
    m.physTile = uint2(physX, physY);

    if (ld.virtualTilesXY > 1u)
    {
        float4 faceClip = mul(ld.shadowProj, mul(ld.shadowView, float4(worldPos, 1.0)));
        float2 clipNdc = m.virtUv * 2.0 - 1.0;
        faceClip.xy = clipNdc * faceClip.w;
        m.atlasTexel = vsmAtlasTexelFromBiasedFaceClip(faceClip, m.virtTile, m.physTile, virtualRes, g.tileSize, VSM_TILE_GUARD_TEXELS);
    }
    else
    {
        uint2 virtTexel = vsmVirtTexelFromNdc(m.virtUv, virtualRes);
        m.atlasTexel = vsmAtlasTexelFromVirtTexel(m.physTile, virtTexel, m.virtTile, g.tileSize, false);
    }
    m.atlasUv = vsmAtlasUvFromTexel(m.atlasTexel, g.physicalAtlasRes);
    return m;
}

VsmTileMapping vsmLookupPoint(float3 worldPos, VsmLightDesc ld, VsmPageEntry entry, VsmGlobals g,
    VsmPointFace pf, uint face, uint virtualRes, uint2 virtTileMip, uint mipLevel)
{
    VsmTileMapping m;
    m.cubeFace = face;
    float2 uv;
    if (!vsmPointFaceUv(worldPos, pf, uv))
    {
        m.valid = false;
        m.atlasTexel = int2(-1, -1);
        return m;
    }
    m.virtUv = uv;
    m.virtTile = virtTileMip;
    m.mipLevel = mipLevel;

    m.valid = (entry.packed & VSM_FLAG_VALID) != 0u;
    if (!m.valid)
    {
        m.atlasTexel = int2(-1, -1);
        return m;
    }

    uint physX = entry.packed & 0xFFFu;
    uint physY = (entry.packed >> 12u) & 0xFFFu;
    m.physTile = uint2(physX, physY);

    m.atlasTexel = vsmPointAtlasTexelForFaceUv(m.virtUv, worldPos, pf, ld, m.virtTile, m.physTile, virtualRes, g.tileSize);
    m.atlasUv = vsmAtlasUvFromTexel(m.atlasTexel, g.physicalAtlasRes);
    return m;
}

float4x4 vsmBuildTileRasterMatrix(float4x4 view, float4x4 proj, uint2 virtTile, VsmGlobals g, uint virtualRes)
{
    return mul(vsmTileBiasMat(virtTile, virtualRes, g.tileSize, VSM_TILE_GUARD_TEXELS), mul(proj, view));
}

#endif // VE_VSM_COORDS_HLSLI
