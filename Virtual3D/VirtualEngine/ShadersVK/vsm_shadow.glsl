#ifndef VSM_SHADOW_GLSL
#define VSM_SHADOW_GLSL

#include "vsm_common.glsl"
#include "vsm_coords.glsl"

layout(set = 2, binding = 2) readonly buffer VsmPageTableLighting { VsmPageEntry vsmPages[]; };
layout(set = 2, binding = 3) readonly buffer VsmLightDescLighting { VsmLightDesc vsmLights[]; };
layout(set = 2, binding = 4) uniform sampler2D uVsmDepthAtlas;
layout(set = 2, binding = 5) readonly buffer VsmGlobalsLighting { VsmGlobals vsmGlobals; };
layout(set = 2, binding = 6) readonly buffer VsmPointFaceLighting { VsmPointFace pointFaces[]; };

uint vsmVirtualResForDesc(VsmLightDesc ld) {
    return ld.virtualTilesXY * vsmGlobals.tileSize;
}

float vsmPcfAtlas(vec2 atlasUv, float receiverDepth, VsmGlobals g, float bias) {
    vec2 texelSize = vec2(1.0 / float(g.physicalAtlasRes));
    float shadow = 0.0;
    for (int y = -1; y <= 1; ++y) {
        for (int x = -1; x <= 1; ++x) {
            float closest = texture(uVsmDepthAtlas, atlasUv + vec2(x, y) * texelSize).r;
            shadow += (receiverDepth - bias > closest) ? 1.0 : 0.0;
        }
    }
    return 1.0 - (shadow / 9.0);
}

float vsmPcfAtlasKernel(vec2 atlasUv, float receiverDepth, VsmGlobals g, float bias, float kernelTexels) {
    vec2 texelSize = vec2(1.0 / float(g.physicalAtlasRes));
    float step = max(kernelTexels, 1.0) * texelSize.x;
    float shadow = 0.0;
    for (int y = -1; y <= 1; ++y) {
        for (int x = -1; x <= 1; ++x) {
            float closest = texture(uVsmDepthAtlas, atlasUv + vec2(x, y) * step).r;
            shadow += (receiverDepth - bias > closest) ? 1.0 : 0.0;
        }
    }
    return 1.0 - (shadow / 9.0);
}

float vsmShadowCompare(float receiverDepth, float closest, float bias) {
    return (receiverDepth - bias > closest) ? 0.0 : 1.0;
}

// texelFetch stays inside the owning phys tile (never bleed into neighbor atlas tiles).
float vsmFetchTileDepth(VsmTileMapping map, ivec2 texelOffset) {
    if (!map.valid)
        return 1.0;
    int ts = int(vsmGlobals.tileSize);
    ivec2 tileMin = ivec2(map.physTile) * ts + ivec2(1);
    ivec2 tileMax = tileMin + ivec2(ts) - ivec2(2);
    ivec2 tap = clamp(map.atlasTexel + texelOffset, tileMin, tileMax);
    return texelFetch(uVsmDepthAtlas, tap, 0).r;
}

VsmTileMapping vsmLookupWithFallback2D(vec3 worldPos, VsmLightDesc ld, uint virtualRes) {
    uvec2 vt = vsmWorldToVirtualTile2D(worldPos, ld, virtualRes, vsmGlobals.tileSize);
    uint pageIdx = vsmPageIndex2D(ld, vt);
    VsmPageEntry entry = vsmPages[pageIdx];
    VsmTileMapping map = vsmLookupMapping2D(worldPos, ld, entry, vsmGlobals, virtualRes, vt, 0u);
    if (map.valid) return map;
    VsmTileMapping miss;
    miss.valid = false;
    return miss;
}

// Same omnidirectional VSM face as the center tap; only NDC is offset (no legacy cubemap sampling).
VsmTileMapping vsmLookupPointFaceNdc(vec3 worldPos, VsmLightDesc ld, uint virtualRes, uint face, vec2 ndcXY) {
    VsmTileMapping miss;
    miss.valid = false;

    if (length(worldPos - ld.lightPos) > ld.range)
        return miss;

    if (any(lessThan(ndcXY, vec2(0.0))) || any(greaterThan(ndcXY, vec2(1.0))))
        return miss;

    uvec2 vt = vsmVirtTileFromNdc(ndcXY, virtualRes, vsmGlobals.tileSize, ld);
    uint pageIdx = vsmPageIndexPoint(ld, face, vt);
    VsmPageEntry entry = vsmPages[pageIdx];

    VsmTileMapping m;
    m.cubeFace = face;
    m.virtUv = ndcXY;
    m.virtTile = vt;
    m.mipLevel = 0u;
    m.valid = (entry.packed & VSM_FLAG_VALID) != 0u;
    if (!m.valid) {
        m.atlasTexel = ivec2(-1);
        return m;
    }

    uint physX = entry.packed & 0xFFFu;
    uint physY = (entry.packed >> 12u) & 0xFFFu;
    m.physTile = uvec2(physX, physY);

    VsmPointFace pf = pointFaces[ld.pointFaceBase + face];
    m.atlasTexel = vsmPointAtlasTexelForFaceUv(ndcXY, worldPos, pf, ld, vt, m.physTile, virtualRes, vsmGlobals.tileSize);
    m.atlasUv = vsmAtlasUvFromTexel(m.atlasTexel, vsmGlobals.physicalAtlasRes);
    return m;
}

float vsmFetchPointFaceDepth(vec3 worldPos, VsmLightDesc ld, uint virtualRes, int face) {
    VsmPointFace pf = pointFaces[ld.pointFaceBase + uint(face)];
    vec2 uv;
    if (!vsmPointFaceUv(worldPos, pf, uv))
        return 1.0;
    VsmTileMapping map = vsmLookupPointFaceNdc(worldPos, ld, virtualRes, uint(face), uv);
    return vsmFetchTileDepth(map, ivec2(0));
}

float vsmPointClosestDepth(vec3 worldPos, VsmLightDesc ld, uint virtualRes) {
    vec3 dir = normalize(worldPos - ld.lightPos);
    int faceA, faceB;
    bool dual;
    vsmPointSeamFaces(dir, faceA, faceB, dual);

    float closest = vsmFetchPointFaceDepth(worldPos, ld, virtualRes, faceA);
    if (dual && faceB >= 0)
        closest = min(closest, vsmFetchPointFaceDepth(worldPos, ld, virtualRes, faceB));
    return closest;
}

float vsmPointShadowMain(vec3 worldPos, VsmLightDesc ld, uint virtualRes, float receiverZ, float bias) {
    float closest = vsmPointClosestDepth(worldPos, ld, virtualRes);
    return vsmShadowCompare(receiverZ, closest, bias);
}

VsmTileMapping vsmLookupWithFallbackPoint(vec3 worldPos, VsmLightDesc ld, uint virtualRes) {
    VsmTileMapping miss;
    miss.valid = false;

    vec3 toFrag = worldPos - ld.lightPos;
    if (dot(toFrag, toFrag) > ld.range * ld.range)
        return miss;

    int face = vsmSelectCubeFace(normalize(toFrag));
    VsmPointFace pf = pointFaces[ld.pointFaceBase + uint(face)];
    vec2 uv;
    if (!vsmPointFaceUv(worldPos, pf, uv))
        return miss;

    return vsmLookupPointFaceNdc(worldPos, ld, virtualRes, uint(face), uv);
}

bool vsmPointFetchDepth(vec3 fragWorldPos, VsmLightDesc ld, uint virtualRes, uint face, vec2 ndcXY, out float dMap) {
    VsmTileMapping map = vsmLookupPointFaceNdc(fragWorldPos, ld, virtualRes, face, ndcXY);
    if (!map.valid) {
        dMap = 1.0;
        return false;
    }
    dMap = texelFetch(uVsmDepthAtlas, map.atlasTexel, 0).r;
    return true;
}

// PCSS-style contact hardening: filter width grows with receiver–blocker distance, not uniformly with source radius.
float vsmPointSoftShadow(vec3 fragWorldPos, VsmLightDesc ld, uint virtualRes, float zReceiver,
    float bias, VsmTileMapping centerMap) {
    float sourceRadius = ld.sourceRadius;
    if (sourceRadius <= 1e-6)
        return -1.0;

    const float blockerSearchNdc = 0.005;
    const float penumbraScale = 0.28;
    const float maxFilterNdc = 0.032;
    const float minFilterNdc = 0.0015;

    float dist = length(fragWorldPos - ld.lightPos);
    vec2 centerNdc = centerMap.virtUv;
    uint face = centerMap.cubeFace;

    float blockerSum = 0.0;
    int blockerCount = 0;
    for (int by = -1; by <= 1; ++by) {
        for (int bx = -1; bx <= 1; ++bx) {
            vec2 ndc = centerNdc + vec2(float(bx), float(by)) * blockerSearchNdc;
            float dMap;
            if (!vsmPointFetchDepth(fragWorldPos, ld, virtualRes, face, ndc, dMap))
                continue;
            if (zReceiver - bias > dMap) {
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

    if (ndcKernel < minFilterNdc) {
        float dMap;
        if (!vsmPointFetchDepth(fragWorldPos, ld, virtualRes, face, centerNdc, dMap))
            return -1.0;
        return vsmShadowCompare(zReceiver, dMap, bias);
    }

    float vis = 0.0;
    float weightSum = 0.0;
    float step = ndcKernel * 0.5;
    for (int fy = -1; fy <= 1; ++fy) {
        for (int fx = -1; fx <= 1; ++fx) {
            vec2 ndc = centerNdc + vec2(float(fx), float(fy)) * step;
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

float vsm2DSoftShadow(vec3 fragWorldPos, VsmLightDesc ld, uint virtualRes, float zReceiver,
    float bias, VsmTileMapping centerMap) {
    float sourceRadius = ld.sourceRadius;
    if (sourceRadius <= 1e-6)
        return -1.0;

    const float maxKernelTexels = 5.0;
    const float minKernelTexels = 1.0;

    float dist = length(fragWorldPos - ld.lightPos);
    vec2 texelSize = vec2(1.0 / float(vsmGlobals.physicalAtlasRes));
    float searchStep = texelSize.x * 2.0;

    float blockerSum = 0.0;
    int blockerCount = 0;
    for (int by = -1; by <= 1; ++by) {
        for (int bx = -1; bx <= 1; ++bx) {
            vec2 uv = centerMap.atlasUv + vec2(float(bx), float(by)) * searchStep;
            float dMap = texture(uVsmDepthAtlas, uv).r;
            if (zReceiver - bias > dMap) {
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

float vsmPointShadowBias(vec3 fragWorldPos, vec3 N, vec3 L_world, VsmLightDesc ld, uint virtualRes) {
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
float vsmPointHardPcf(vec3 worldPos, VsmLightDesc ld, uint virtualRes, float receiverZ,
    float bias, VsmTileMapping centerMap) {
    float vis = 0.0;
    float weightSum = 0.0;
    vec2 centerNdc = centerMap.virtUv;
    uint face = centerMap.cubeFace;

    // Uniform 1-texel step, 3×3 PCF (same technique as before; was 5×5).
    // Each tap re-resolves its own tile/page (handles tile crossing).
    float ndcStep = 1.0 / float(virtualRes);
    int radius = 1;

    for (int y = -radius; y <= radius; ++y) {
        for (int x = -radius; x <= radius; ++x) {
            vec2 ndc = centerNdc + vec2(float(x), float(y)) * ndcStep;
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

bool ShadowVsmHasValidPage(vec3 fragWorldPos, RTLight light) {
    if (light.ShadowMapIdx < 0 || light.Pad2 == 0) return false;

    uint slot = uint(light.ShadowMapIdx);
    if (slot >= vsmGlobals.maxLights) return false;

    VsmLightDesc ld = vsmLights[slot];
    uint virtualRes = vsmVirtualResForDesc(ld);
    VsmTileMapping map;

    if (ld.lightType == VSM_LIGHT_POINT)
        map = vsmLookupWithFallbackPoint(fragWorldPos, ld, virtualRes);
    else {
        if (!vsmWorldToVirtualTileVisible2D(fragWorldPos, ld)) return false;
        map = vsmLookupWithFallback2D(fragWorldPos, ld, virtualRes);
    }

    return map.valid;
}

float ShadowVsm(vec3 fragWorldPos, vec3 N, vec3 L_world, RTLight light) {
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
    vec3 biasedWorldPos = fragWorldPos + N * max(worldTexelSize * 1.5, 0.002);

    VsmTileMapping map;
    if (ld.lightType == VSM_LIGHT_POINT) {
        map = vsmLookupWithFallbackPoint(biasedWorldPos, ld, virtualRes);
    } else {
        if (!vsmWorldToVirtualTileVisible2D(biasedWorldPos, ld)) return 1.0;
        map = vsmLookupWithFallback2D(biasedWorldPos, ld, virtualRes);
    }

    bool debug = (vsmGlobals.pad0 & 1u) != 0u;
    if (debug && !map.valid)
        return 0.35; // gray = no page resolved

    if (!map.valid) return 1.0;

    float cosTheta = clamp(dot(N, L_world), 0.0, 1.0);
    float bias;
    if (ld.lightType == VSM_LIGHT_POINT) {
        bias = vsmPointShadowBias(biasedWorldPos, N, L_world, ld, virtualRes);
    } else {
        // Slope-scaled bias: depthBias and slopeBias are already resolution-scaled on the CPU side
        // (see VulkanVsmManager.ConfigureLight2D), so the per-fragment formula stays simple.
        float sinTheta = sqrt(max(1.0 - cosTheta * cosTheta, 0.0));
        float tanTheta = min(sinTheta / max(cosTheta, 1e-3), 6.0);
        bias = max(ld.depthBias * (1.0 + tanTheta), ld.slopeBias);
    }

    float receiverZ;
    if (ld.lightType == VSM_LIGHT_POINT) {
        receiverZ = length(biasedWorldPos - ld.lightPos) / max(ld.range, 1e-6);
    } else {
        receiverZ = vsmReceiverDepthTile2D(biasedWorldPos, ld, map.virtTile, virtualRes, vsmGlobals.tileSize);
    }

    if (debug) {
        float closest = texture(uVsmDepthAtlas, map.atlasUv).r;
        if ((vsmGlobals.pad0 & 4u) != 0u)
            return closest;
        if ((vsmGlobals.pad0 & 2u) != 0u)
            return receiverZ;
        return vsmShadowCompare(receiverZ, closest, bias);
    }

    // PCSS contact-hardening for point + 2D (also used by lightmap_forward dynamic receive).
    // Default a readable source radius when unset.
    VsmLightDesc ldSoft = ld;
    if (ldSoft.sourceRadius <= 1e-6)
        ldSoft.sourceRadius = clamp(max(ld.range, 1.0) * 0.05, 0.18, 0.85);

    float soft = (ld.lightType == VSM_LIGHT_POINT)
        ? vsmPointSoftShadow(biasedWorldPos, ldSoft, virtualRes, receiverZ, bias, map)
        : vsm2DSoftShadow(biasedWorldPos, ldSoft, virtualRes, receiverZ, bias, map);
    if (soft >= 0.0)
        return mix(0.12, 1.0, soft); // ambient floor in deep umbra

    if (ld.lightType == VSM_LIGHT_POINT) {
        float pcf = vsmPointHardPcf(biasedWorldPos, ld, virtualRes, receiverZ, bias, map);
        if (pcf >= 0.0)
            return mix(0.12, 1.0, pcf);
        return mix(0.12, 1.0, vsmPointShadowMain(biasedWorldPos, ld, virtualRes, receiverZ, bias));
    }

    return mix(0.12, 1.0, vsmPcfAtlas(map.atlasUv, receiverZ, vsmGlobals, bias));
}

#endif
