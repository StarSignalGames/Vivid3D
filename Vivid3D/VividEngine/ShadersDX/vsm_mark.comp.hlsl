// Ported from ShadersVK/vsm_mark.comp — GPU page demand for Virtual Shadow Maps.
// Bindings mirror Vulkan sets remapped to DX12 spaces:
//   space0 t3/s3  — uGDepth (G-buffer depth)
//   space1 t0     — LightBuffer (RTLight[])
//   space1 t2     — LightIndexList (unused by this port but kept for layout parity)
//   space1 t3     — ClusterLightList (unused here; mark iterates VSM slots directly)
//   space2 t0/u0  — VsmPageTable (UAV)
//   space2 t1     — VsmLightDescBuffer
//   space2 t2     — VsmGlobalsBuffer
//   space2 t3     — VsmPointFaceBuffer
//   space2 u1     — PageDemandBuffer (UAV)

#include "Common/volumetric_common.hlsli"
#include "Common/vsm_common.hlsli"
#include "Common/vsm_coords.hlsli"

Texture2D uGDepth : register(t3, space0);
SamplerState uGDepth_s : register(s3, space0);

StructuredBuffer<RTLight> lights : register(t0, space1);

RWStructuredBuffer<VsmPageEntry> pages : register(u0, space2);
StructuredBuffer<VsmLightDesc> vsmLights : register(t1, space2);
StructuredBuffer<VsmGlobals> vsmGlobalsBuffer : register(t2, space2);
StructuredBuffer<VsmPointFace> pointFaces : register(t3, space2);
// Binding 4 → UAV register u4 (DX12 BaseShaderRegister = binding index).
RWStructuredBuffer<uint> demand : register(u4, space2);

cbuffer MarkPC : register(b0)
{
    column_major float4x4 uInverseProjection;
    column_major float4x4 uInverseView;
    float uNear;
    float uFar;
    int3  uGridSize;
    int   uFroxelGridZ;
    float2 uResolution;
    float2 uJitter;
    uint  uDownsample;
    uint  uFrameIndex;
    uint  uShadowLightCount;
    uint  uPad1;
};

static VsmGlobals vsmGlobals;

void markPage(uint pageIdx)
{
    if (pageIdx >= vsmGlobals.pageTableCapacity) return;
    VsmPageEntry e = pages[pageIdx];
    e.packed = e.packed | VSM_FLAG_REQUEST;
    e.lastFrame = vsmGlobals.frameIndex;
    pages[pageIdx] = e;
    if (pageIdx < vsmGlobals.demandBitsCapacity * 32u)
    {
        uint bit = 1u << (pageIdx & 31u);
        InterlockedOr(demand[pageIdx >> 5u], bit);
    }
}

void markPointPages(uint face, uint2 vt, VsmLightDesc ld)
{
    uint tilesXY = ld.virtualTilesXY;
    markPage(vsmPageIndexPoint(ld, face, vt));
    if (vt.x > 0u) markPage(vsmPageIndexPoint(ld, face, vt - uint2(1u, 0u)));
    if (vt.y > 0u) markPage(vsmPageIndexPoint(ld, face, vt - uint2(0u, 1u)));
    if (vt.x + 1u < tilesXY) markPage(vsmPageIndexPoint(ld, face, vt + uint2(1u, 0u)));
    if (vt.y + 1u < tilesXY) markPage(vsmPageIndexPoint(ld, face, vt + uint2(0u, 1u)));
}

void mark2D(float3 worldPos, VsmLightDesc ld)
{
    uint virtualRes = ld.virtualTilesXY * vsmGlobals.tileSize;
    if (!vsmWorldToVirtualTileVisible2D(worldPos, ld)) return;
    uint2 vt = vsmWorldToVirtualTile2D(worldPos, ld, virtualRes, vsmGlobals.tileSize);
    uint tilesXY = ld.virtualTilesXY;
    markPage(vsmPageIndex2D(ld, vt));
    if (vt.x > 0u) markPage(vsmPageIndex2D(ld, vt - uint2(1u, 0u)));
    if (vt.y > 0u) markPage(vsmPageIndex2D(ld, vt - uint2(0u, 1u)));
    if (vt.x + 1u < tilesXY) markPage(vsmPageIndex2D(ld, vt + uint2(1u, 0u)));
    if (vt.y + 1u < tilesXY) markPage(vsmPageIndex2D(ld, vt + uint2(0u, 1u)));
}

void markPoint(float3 worldPos, VsmLightDesc ld)
{
    float3 toFrag = worldPos - ld.lightPos;
    float dist = length(toFrag);
    if (dist > ld.range) return;
    float3 dir = normalize(toFrag);
    int face = vsmSelectCubeFace(dir);
    VsmPointFace pf = pointFaces[ld.pointFaceBase + uint(face)];
    float2 uv;
    if (!vsmPointFaceUv(worldPos, pf, uv))
        return;
    uint virtualRes = ld.virtualTilesXY * vsmGlobals.tileSize;
    uint2 vt = vsmVirtTileFromNdc(uv, virtualRes, vsmGlobals.tileSize, ld);
    markPointPages(uint(face), vt, ld);
}

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    vsmGlobals = vsmGlobalsBuffer[0];

    int2 pix = int2(id.xy) * int(uDownsample);
    if (pix.x >= int(uResolution.x) || pix.y >= int(uResolution.y))
        return;

    float depth = uGDepth.Load(int3(pix, 0)).r;
    if (depth >= 1.0) return;

    float2 snc = (float2(pix) + 0.5) / uResolution * 2.0 - 1.0;
    snc.y = -snc.y;
    float4 clip = float4(snc, depth, 1.0);
    float4 viewPos = mul(uInverseProjection, clip);
    float3 vView = viewPos.xyz / max(viewPos.w, 1e-6);
    float3 worldPos = mul(uInverseView, float4(vView, 1.0)).xyz;

    // Walk every slot — ShadowMapIdx is not dense when CSM takes early indices.
    // Inactive / unconfigured lights have pageCount==0 and are skipped.
    for (uint slot = 0u; slot < vsmGlobals.maxLights; ++slot)
    {
        VsmLightDesc ld = vsmLights[slot];
        if (ld.pageCount == 0u) continue;
        if (ld.lightType == VSM_LIGHT_POINT)
            markPoint(worldPos, ld);
        else
            mark2D(worldPos, ld);
    }
}
