// Ported from ShadersVK/vsm_shadow.glsl
// Virtual shadow map sampling/filtering. Declares the VSM resource set (Vulkan set 2,
// bindings 2-6) and the ShadowVsm() / ShadowVsmHasValidPage() entry points consumed by
// deferred_light_clustered.frag.hlsl.
//
// Bindings (space2, matching Vulkan set = 2):
//   t2 - VsmPageTableLighting  (StructuredBuffer<VsmPageEntry>, binding 2)
//   t3 - VsmLightDescLighting  (StructuredBuffer<VsmLightDesc>, binding 3)
//   t4/s4 - uVsmDepthAtlas     (Texture2D sampler2D, binding 4)
//   t5 - VsmGlobalsLighting    (StructuredBuffer<VsmGlobals> — single element, binding 5)
//   t6 - VsmPointFaceLighting  (StructuredBuffer<VsmPointFace>, binding 6)

#ifndef VE_VSM_SHADOW_HLSLI
#define VE_VSM_SHADOW_HLSLI

#include "vsm_common.hlsli"
#include "vsm_coords.hlsli"
#include "volumetric_common.hlsli"

StructuredBuffer<VsmPageEntry> vsmPages : register(t2, space2);
StructuredBuffer<VsmLightDesc> vsmLights : register(t3, space2);
Texture2D uVsmDepthAtlas : register(t4, space2);
SamplerState uVsmDepthAtlas_s : register(s4, space2);
StructuredBuffer<VsmGlobals> vsmGlobalsBuffer : register(t5, space2);
StructuredBuffer<VsmPointFace> pointFaces : register(t6, space2);

// Populated once per invocation from vsmGlobalsBuffer[0] before any of the functions
// below are called (mirrors the GLSL single-instance `readonly buffer { VsmGlobals vsmGlobals; }`).
static VsmGlobals vsmGlobals;

uint vsmVirtualResForDesc(VsmLightDesc ld)
{
    return ld.virtualTilesXY * vsmGlobals.tileSize;
}

float vsmPcfAtlas(float2 atlasUv, float receiverDepth, VsmGlobals g, float bias)
{
    float2 texelSize = float2(1.0 / float(g.physicalAtlasRes), 1.0 / float(g.physicalAtlasRes));
    float shadow = 0.0;
    for (int y = -1; y <= 1; ++y)
    {
        for (int x = -1; x <= 1; ++x)
        {
            float closest = uVsmDepthAtlas.Sample(uVsmDepthAtlas_s, atlasUv + float2(x, y) * texelSize).r;
            shadow += (receiverDepth - bias > closest) ? 1.0 : 0.0;
        }
    }
    return 1.0 - (shadow / 9.0);
}

float vsmPcfAtlasKernel(float2 atlasUv, float receiverDepth, VsmGlobals g, float bias, float kernelTexels)
{
    float2 texelSize = float2(1.0 / float(g.physicalAtlasRes), 1.0 / float(g.physicalAtlasRes));
    float step = max(kernelTexels, 1.0) * texelSize.x;
    float shadow = 0.0;
    for (int y = -1; y <= 1; ++y)
    {
        for (int x = -1; x <= 1; ++x)
        {
            float closest = uVsmDepthAtlas.Sample(uVsmDepthAtlas_s, atlasUv + float2(x, y) * step).r;
            shadow += (receiverDepth - bias > closest) ? 1.0 : 0.0;
        }
    }
    return 1.0 - (shadow / 9.0);
}

float vsmShadowCompare(float receiverDepth, float closest, float bias)
{
    return (receiverDepth - bias > closest) ? 0.0 : 1.0;
}

// Load stays inside the owning phys tile (never bleed into neighbor atlas tiles).
float vsmFetchTileDepth(VsmTileMapping map, int2 texelOffset)
{
    if (!map.valid)
        return 1.0;
    int ts = int(vsmGlobals.tileSize);
    int2 tileMin = int2(map.physTile) * ts + int2(1, 1);
    int2 tileMax = tileMin + int2(ts, ts) - int2(2, 2);
    int2 tap = clamp(map.atlasTexel + texelOffset, tileMin, tileMax);
    return uVsmDepthAtlas.Load(int3(tap, 0)).r;
}

VsmTileMapping vsmLookupWithFallback2D(float3 worldPos, VsmLightDesc ld, uint virtualRes)
{
    uint2 vt = vsmWorldToVirtualTile2D(worldPos, ld, virtualRes, vsmGlobals.tileSize);
    uint pageIdx = vsmPageIndex2D(ld, vt);
    VsmPageEntry entry = vsmPages[pageIdx];
    VsmTileMapping map = vsmLookupMapping2D(worldPos, ld, entry, vsmGlobals, virtualRes, vt, 0u);
    if (map.valid) return map;
    VsmTileMapping miss;
    miss.valid = false;
    return miss;
}

// Same omnidirectional VSM face as the center tap; only NDC is offset (no legacy cubemap sampling).
VsmTileMapping vsmLookupPointFaceNdc(float3 worldPos, VsmLightDesc ld, uint virtualRes, uint face, float2 ndcXY)
{
    VsmTileMapping miss;
    miss.valid = false;

    if (length(worldPos - ld.lightPos) > ld.range)
        return miss;

    if (any(ndcXY < 0.0) || any(ndcXY > 1.0))
        return miss;

    uint2 vt = vsmVirtTileFromNdc(ndcXY, virtualRes, vsmGlobals.tileSize, ld);
    uint pageIdx = vsmPageIndexPoint(ld, face, vt);
    VsmPageEntry entry = vsmPages[pageIdx];

    VsmTileMapping m;
    m.cubeFace = face;
    m.virtUv = ndcXY;
    m.virtTile = vt;
    m.mipLevel = 0u;
    m.valid = (entry.packed & VSM_FLAG_VALID) != 0u;
    if (!m.valid)
    {
        m.atlasTexel = int2(-1, -1);
        return m;
    }

    uint physX = entry.packed & 0xFFFu;
    uint physY = (entry.packed >> 12u) & 0xFFFu;
    m.physTile = uint2(physX, physY);

    VsmPointFace pf = pointFaces[ld.pointFaceBase + face];
    m.atlasTexel = vsmPointAtlasTexelForFaceUv(ndcXY, worldPos, pf, ld, vt, m.physTile, virtualRes, vsmGlobals.tileSize);
    m.atlasUv = vsmAtlasUvFromTexel(m.atlasTexel, vsmGlobals.physicalAtlasRes);
    return m;
}

float vsmFetchPointFaceDepth(float3 worldPos, VsmLightDesc ld, uint virtualRes, int face)
{
    VsmPointFace pf = pointFaces[ld.pointFaceBase + uint(face)];
    float2 uv;
    if (!vsmPointFaceUv(worldPos, pf, uv))
        return 1.0;
    VsmTileMapping map = vsmLookupPointFaceNdc(worldPos, ld, virtualRes, uint(face), uv);
    return vsmFetchTileDepth(map, int2(0, 0));
}

float vsmPointClosestDepth(float3 worldPos, VsmLightDesc ld, uint virtualRes)
{
    float3 dir = normalize(worldPos - ld.lightPos);
    int faceA, faceB;
    bool dual;
    vsmPointSeamFaces(dir, faceA, faceB, dual);

    float closest = vsmFetchPointFaceDepth(worldPos, ld, virtualRes, faceA);
    if (dual && faceB >= 0)
        closest = min(closest, vsmFetchPointFaceDepth(worldPos, ld, virtualRes, faceB));
    return closest;
}

float vsmPointShadowMain(float3 worldPos, VsmLightDesc ld, uint virtualRes, float receiverZ, float bias)
{
    float closest = vsmPointClosestDepth(worldPos, ld, virtualRes);
    return vsmShadowCompare(receiverZ, closest, bias);
}

VsmTileMapping vsmLookupWithFallbackPoint(float3 worldPos, VsmLightDesc ld, uint virtualRes)
{
    VsmTileMapping miss;
    miss.valid = false;

    float3 toFrag = worldPos - ld.lightPos;
    if (dot(toFrag, toFrag) > ld.range * ld.range)
        return miss;

    int face = vsmSelectCubeFace(normalize(toFrag));
    VsmPointFace pf = pointFaces[ld.pointFaceBase + uint(face)];
    float2 uv;
    if (!vsmPointFaceUv(worldPos, pf, uv))
        return miss;

    return vsmLookupPointFaceNdc(worldPos, ld, virtualRes, uint(face), uv);
}

bool vsmPointFetchDepth(float3 fragWorldPos, VsmLightDesc ld, uint virtualRes, uint face, float2 ndcXY, out float dMap)
{
    VsmTileMapping map = vsmLookupPointFaceNdc(fragWorldPos, ld, virtualRes, face, ndcXY);
    if (!map.valid)
    {
        dMap = 1.0;
        return false;
    }
    dMap = uVsmDepthAtlas.Load(int3(map.atlasTexel, 0)).r;
    return true;
}

// PCSS-style contact hardening: filter width grows with receiver-blocker distance, not uniformly with source radius.
float vsmPointSoftShadow(float3 fragWorldPos, VsmLightDesc ld, uint virtualRes, float zReceiver,
    float bias, VsmTileMapping centerMap)
{
    float sourceRadius = ld.sourceRadius;
    if (sourceRadius <= 1e-6)
        return -1.0;

    const float blockerSearchNdc = 0.005;
    const float penumbraScale = 0.28;
    const float maxFilterNdc = 0.032;
    const float minFilterNdc = 0.0015;

    float dist = length(fragWorldPos - ld.lightPos);
    float2 centerNdc = centerMap.virtUv;
    uint face = centerMap.cubeFace;

    float blockerSum = 0.0;
    int blockerCount = 0;
    for (int by = -1; by <= 1; ++by)
    {
        for (int bx = -1; bx <= 1; ++bx)
        {
            float2 ndc = centerNdc + float2(bx, by) * blockerSearchNdc;
            float dMap;
            if (!vsmPointFetchDepth(fragWorldPos, ld, virtualRes, face, ndc, dMap))
                continue;
            if (zReceiver - bias > dMap)
            {
                blockerSum += dMap;
                blockerCount++;
            }
        }
    }

    if (blockerCount == 0)
        return 1.0;

    float avgBlocker = blockerSum / float(blockerCount);
    float penumbraSpan = clamp((zReceiver - avgBlocker) / max(avgBlocker, 1e-4), 0.0, 1.0);
    float lightAngular = sourceRadius / max(dist, 1e-3);
    float ndcKernel = clamp(penumbraSpan * lightAngular * penumbraScale, 0.0, maxFilterNdc);

    if (ndcKernel < minFilterNdc)
    {
        float dMap;
        if (!vsmPointFetchDepth(fragWorldPos, ld, virtualRes, face, centerNdc, dMap))
            return -1.0;
        return vsmShadowCompare(zReceiver, dMap, bias);
    }

    float vis = 0.0;
    float weightSum = 0.0;
    float step = ndcKernel * 0.5;
    for (int fy = -1; fy <= 1; ++fy)
    {
        for (int fx = -1; fx <= 1; ++fx)
        {
            float2 ndc = centerNdc + float2(fx, fy) * step;
            float dMap;
            if (!vsmPointFetchDepth(fragWorldPos, ld, virtualRes, face, ndc, dMap))
                continue;
            float w = (fx == 0 && fy == 0) ? 2.0 : 1.0;
            vis += vsmShadowCompare(zReceiver, dMap, bias) * w;
            weightSum += w;
        }
    }

    if (weightSum <= 0.0)
        return -1.0;

    return vis / weightSum;
}

float vsm2DSoftShadow(float3 fragWorldPos, VsmLightDesc ld, uint virtualRes, float zReceiver,
    float bias, VsmTileMapping centerMap)
{
    float sourceRadius = ld.sourceRadius;
    if (sourceRadius <= 1e-6)
        return -1.0;

    const float maxKernelTexels = 5.0;
    const float minKernelTexels = 1.0;

    float dist = length(fragWorldPos - ld.lightPos);
    float2 texelSize = float2(1.0 / float(vsmGlobals.physicalAtlasRes), 1.0 / float(vsmGlobals.physicalAtlasRes));
    float searchStep = texelSize.x * 2.0;

    float blockerSum = 0.0;
    int blockerCount = 0;
    for (int by = -1; by <= 1; ++by)
    {
        for (int bx = -1; bx <= 1; ++bx)
        {
            float2 uv = centerMap.atlasUv + float2(bx, by) * searchStep;
            float dMap = uVsmDepthAtlas.Sample(uVsmDepthAtlas_s, uv).r;
            if (zReceiver - bias > dMap)
            {
                blockerSum += dMap;
                blockerCount++;
            }
        }
    }

    if (blockerCount == 0)
        return 1.0;

    float avgBlocker = blockerSum / float(blockerCount);
    float penumbraSpan = clamp((zReceiver - avgBlocker) / max(avgBlocker, 1e-4), 0.0, 1.0);
    float kernelTexels = clamp(
        penumbraSpan * sourceRadius / max(dist, 1e-3) * float(vsmGlobals.physicalAtlasRes) * 0.006,
        minKernelTexels, maxKernelTexels);

    return vsmPcfAtlasKernel(centerMap.atlasUv, zReceiver, vsmGlobals, bias, kernelTexels);
}

float vsmPointShadowBias(float3 fragWorldPos, float3 N, float3 L_world, VsmLightDesc ld, uint virtualRes)
{
    float cosTheta = clamp(dot(N, L_world), 0.0, 1.0);
    float dist = length(fragWorldPos - ld.lightPos);
    float biasWorld = max(0.08 * (1.0 - cosTheta), 0.02);
    float normBias = biasWorld / max(ld.range, 1e-3);
    // Radial depth over a flat floor rises toward the nadir, so the PCF kernel reads closer
    // neighbor texels and the floor self-shadows. Cover the 5x5 kernel (~2.83 texels at corners).
    const float pcfKernelTexels = 2.85;
    // Ultra (2048) halves the texel term vs High; keep bias at least High-strength.
    uint biasRes = min(virtualRes, 1024u);
    float normalizedTexel = (dist / max(ld.range, 1e-3)) * (2.0 / max(float(biasRes), 1.0));
    float sinTheta = sqrt(max(1.0 - cosTheta * cosTheta, 0.0));
    float tanTheta = min(sinTheta / max(cosTheta, 1e-2), 8.0);
    float texelRadial = normalizedTexel * pcfKernelTexels * (1.0 + tanTheta);
    float worldFloor = 0.004 / max(ld.range, 1e-3);
    return max(max(normBias, texelRadial), worldFloor);
}

// Tile-aware filter in face NDC space (each tap resolves its own VSM page).
float vsmPointHardPcf(float3 worldPos, VsmLightDesc ld, uint virtualRes, float receiverZ,
    float bias, VsmTileMapping centerMap)
{
    float vis = 0.0;
    float weightSum = 0.0;
    float2 centerNdc = centerMap.virtUv;
    uint face = centerMap.cubeFace;

    // Uniform 1-texel step. Each tap re-resolves its own tile/page (handles tile crossing).
    float ndcStep = 1.0 / float(virtualRes);
    int radius = 2;

    for (int y = -radius; y <= radius; ++y)
    {
        for (int x = -radius; x <= radius; ++x)
        {
            float2 ndc = centerNdc + float2(x, y) * ndcStep;
            float dMap;
            if (!vsmPointFetchDepth(worldPos, ld, virtualRes, face, ndc, dMap))
                continue;
            vis += vsmShadowCompare(receiverZ, dMap, bias);
            weightSum += 1.0;
        }
    }

    if (weightSum <= 0.0)
        return -1.0;
    return vis / weightSum;
}

bool ShadowVsmHasValidPage(float3 fragWorldPos, RTLight light)
{
    if (light.ShadowMapIdx < 0 || light.Pad2 == 0) return false;

    uint slot = uint(light.ShadowMapIdx);
    if (slot >= vsmGlobals.maxLights) return false;

    VsmLightDesc ld = vsmLights[slot];
    uint virtualRes = vsmVirtualResForDesc(ld);
    VsmTileMapping map;

    if (ld.lightType == VSM_LIGHT_POINT)
        map = vsmLookupWithFallbackPoint(fragWorldPos, ld, virtualRes);
    else
    {
        if (!vsmWorldToVirtualTileVisible2D(fragWorldPos, ld)) return false;
        map = vsmLookupWithFallback2D(fragWorldPos, ld, virtualRes);
    }

    return map.valid;
}

float ShadowVsm(float3 fragWorldPos, float3 N, float3 L_world, RTLight light)
{
    if (light.ShadowMapIdx < 0 || light.Pad2 == 0) return 1.0;

    uint slot = uint(light.ShadowMapIdx);
    if (slot >= vsmGlobals.maxLights) return 1.0;

    VsmLightDesc ld = vsmLights[slot];
    uint virtualRes = vsmVirtualResForDesc(ld);

    // Resolution-aware normal offset to eliminate shadow acne without losing contact precision.
    // For directional lights use the ortho half-extent (ld.range * 0.5) as the reference distance;
    // for point lights use the actual receiver-to-light distance.
    float refDist = (ld.lightType == VSM_LIGHT_POINT)
        ? length(fragWorldPos - ld.lightPos)
        : (ld.range * 0.5);
    float worldTexelSize = refDist * (2.0 / max(float(virtualRes), 1.0));
    // Small normal offset only — a large floor (e.g. 2cm) shifts the shadow lookup along the
    // light ray and detaches umbras from feet (looks like tile-sized broken shadows).
    float3 biasedWorldPos = fragWorldPos + N * max(worldTexelSize * 1.5, 0.002);

    VsmTileMapping map;
    if (ld.lightType == VSM_LIGHT_POINT)
    {
        map = vsmLookupWithFallbackPoint(biasedWorldPos, ld, virtualRes);
    }
    else
    {
        if (!vsmWorldToVirtualTileVisible2D(biasedWorldPos, ld)) return 1.0;
        map = vsmLookupWithFallback2D(biasedWorldPos, ld, virtualRes);
    }

    bool debug = (vsmGlobals.pad0 & 1u) != 0u;
    if (debug && !map.valid)
        return 0.35; // gray = no page resolved

    if (!map.valid) return 1.0;

    float cosTheta = clamp(dot(N, L_world), 0.0, 1.0);
    float bias;
    if (ld.lightType == VSM_LIGHT_POINT)
    {
        bias = vsmPointShadowBias(biasedWorldPos, N, L_world, ld, virtualRes);
    }
    else
    {
        // Slope-scaled bias: depthBias and slopeBias are already resolution-scaled on the CPU side
        // (see VulkanVsmManager.ConfigureLight2D), so the per-fragment formula stays simple.
        float sinTheta = sqrt(max(1.0 - cosTheta * cosTheta, 0.0));
        float tanTheta = min(sinTheta / max(cosTheta, 1e-3), 6.0);
        bias = max(ld.depthBias * (1.0 + tanTheta), ld.slopeBias);
    }

    float receiverZ;
    if (ld.lightType == VSM_LIGHT_POINT)
    {
        receiverZ = length(biasedWorldPos - ld.lightPos) / max(ld.range, 1e-6);
    }
    else
    {
        receiverZ = vsmReceiverDepthTile2D(biasedWorldPos, ld, map.virtTile, virtualRes, vsmGlobals.tileSize);
    }

    float closest = uVsmDepthAtlas.Sample(uVsmDepthAtlas_s, map.atlasUv).r;

    if (debug)
    {
        if ((vsmGlobals.pad0 & 4u) != 0u)
            return closest;
        if ((vsmGlobals.pad0 & 2u) != 0u)
            return receiverZ;
        return vsmShadowCompare(receiverZ, closest, bias);
    }

    float soft = (ld.lightType == VSM_LIGHT_POINT)
        ? -1.0
        : vsm2DSoftShadow(biasedWorldPos, ld, virtualRes, receiverZ, bias, map);
    if (soft >= 0.0)
        return soft;

    if (ld.lightType == VSM_LIGHT_POINT)
    {
        float pcf = vsmPointHardPcf(biasedWorldPos, ld, virtualRes, receiverZ, bias, map);
        if (pcf >= 0.0)
            return pcf;
        return vsmPointShadowMain(biasedWorldPos, ld, virtualRes, receiverZ, bias);
    }

    return vsmPcfAtlas(map.atlasUv, receiverZ, vsmGlobals, bias);
}

#endif // VE_VSM_SHADOW_HLSLI
