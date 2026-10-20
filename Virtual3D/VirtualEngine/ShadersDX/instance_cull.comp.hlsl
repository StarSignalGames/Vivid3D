// Ported from ShadersVK/instance_cull.comp
// Bindings (space0):
//   t0 - InstanceBuffer
//   t1 - BoundsBuffer (local AABB)
//   u2 - CommandBuffer
//   u3 - CulledInstanceBuffer
//   u4 - CullCounterBuffer
//   t5/s5 - uHiZPyramid
//   b0 - PushConstants (CPU frustum planes + prev VP + Hi-Z params)

#include "Common/Bindings.hlsli"

struct MeshBounds
{
    float4 aabbMin; // xyz = local min
    float4 aabbMax; // xyz = local max
    uint   groupIndex;
    uint   meshletCount;
    uint   meshletOffset;
    uint   pad;
};

struct DrawCommand
{
    uint indexCount;
    uint instanceCount;
    uint firstIndex;
    int  vertexOffset;
    uint firstInstance;
};

struct CulledInstanceData
{
    float4x4 model;
    uint     instanceID;
    uint     pad0;
    uint     pad1;
    uint     pad2;
};

StructuredBuffer<InstanceData> instances : register(t0, space0);
StructuredBuffer<MeshBounds> bounds : register(t1, space0);
RWStructuredBuffer<DrawCommand> commands : register(u2, space0);
RWStructuredBuffer<CulledInstanceData> culledInstances : register(u3, space0);
RWStructuredBuffer<uint> cullCounter : register(u4, space0);
Texture2D uHiZPyramid : register(t5, space0);
SamplerState uHiZPyramid_s : register(s5, space0);

cbuffer PushConstants : register(b0)
{
    float4 uPlanes[6];
    column_major float4x4 uPrevViewProj;
    float2 uScreenSize;
    float  uMaxMip;
    uint   uInstanceCount;
    uint   uBypassDepthFilter;
};

void LocalAabbToWorld(float4x4 model, float3 bmin, float3 bmax, out float3 wmin, out float3 wmax)
{
    wmin = float3(1e30, 1e30, 1e30);
    wmax = float3(-1e30, -1e30, -1e30);
    [unroll]
    for (int i = 0; i < 8; i++)
    {
        float3 lp = float3(
            (i & 1) == 0 ? bmin.x : bmax.x,
            (i & 2) == 0 ? bmin.y : bmax.y,
            (i & 4) == 0 ? bmin.z : bmax.z);
        float3 wp = mul(model, float4(lp, 1.0)).xyz;
        wmin = min(wmin, wp);
        wmax = max(wmax, wp);
    }
}

bool FrustumCheckAabb(float3 bmin, float3 bmax)
{
    [unroll]
    for (int i = 0; i < 6; i++)
    {
        float4 p = uPlanes[i];
        float px = p.x > 0.0 ? bmax.x : bmin.x;
        float py = p.y > 0.0 ? bmax.y : bmin.y;
        float pz = p.z > 0.0 ? bmax.z : bmin.z;
        if (p.x * px + p.y * py + p.z * pz + p.w < 0.0)
            return false;
    }
    return true;
}

bool IsAabbOccluded(float3 wmin, float3 wmax)
{
    bool allInFront = true;
    float2 minUV = float2(1.0, 1.0);
    float2 maxUV = float2(0.0, 0.0);
    float minLinearDepth = 100000.0;

    [unroll]
    for (int i = 0; i < 8; i++)
    {
        float3 corner = float3(
            (i & 1) == 0 ? wmin.x : wmax.x,
            (i & 2) == 0 ? wmin.y : wmax.y,
            (i & 4) == 0 ? wmin.z : wmax.z);
        float4 clip = mul(uPrevViewProj, float4(corner, 1.0));
        if (clip.w <= 0.1)
        {
            allInFront = false;
            break;
        }
        float3 ndc = clip.xyz / clip.w;
        float2 uv = float2(ndc.x * 0.5 + 0.5, 0.5 - ndc.y * 0.5);
        minUV = min(minUV, uv);
        maxUV = max(maxUV, uv);
        minLinearDepth = min(minLinearDepth, clip.w);
    }

    if (!allInFront)
        return false;

    minUV = clamp(minUV, float2(0.0, 0.0), float2(1.0, 1.0));
    maxUV = clamp(maxUV, float2(0.0, 0.0), float2(1.0, 1.0));

    float2 size = (maxUV - minUV) * uScreenSize;
    float maxDim = max(size.x, size.y);
    if (maxDim <= 0.0)
        return false;

    float mip = ceil(log2(maxDim));
    mip = clamp(mip, 0.0, uMaxMip);

    uint mipW, mipH, mipLevels;
    uHiZPyramid.GetDimensions(uint(mip), mipW, mipH, mipLevels);
    int2 mipSize = int2(mipW, mipH);
    int2 p00 = int2(clamp(minUV * float2(mipSize), float2(0.0, 0.0), float2(mipSize - int2(1, 1))));
    int2 p11 = int2(clamp(maxUV * float2(mipSize), float2(0.0, 0.0), float2(mipSize - int2(1, 1))));
    int2 p10 = int2(p11.x, p00.y);
    int2 p01 = int2(p00.x, p11.y);

    float d00 = uHiZPyramid.Load(int3(p00, int(mip))).r;
    float d10 = uHiZPyramid.Load(int3(p10, int(mip))).r;
    float d01 = uHiZPyramid.Load(int3(p01, int(mip))).r;
    float d11 = uHiZPyramid.Load(int3(p11, int(mip))).r;
    float conservativeOccluder = max(max(d00, d10), max(d01, d11));

    return minLinearDepth > conservativeOccluder + 0.05;
}

[numthreads(64, 1, 1)]
void main(uint3 dispatchThreadID : SV_DispatchThreadID)
{
    uint gIdx = dispatchThreadID.x;
    if (gIdx >= uInstanceCount) return;

    InstanceData instance = instances[gIdx];
    MeshBounds b = bounds[gIdx];

    float3 localMin = b.aabbMin.xyz;
    float3 localMax = b.aabbMax.xyz;

    float3 worldMin, worldMax;
    LocalAabbToWorld(instance.model, localMin, localMax, worldMin, worldMax);

    if (!FrustumCheckAabb(worldMin, worldMax))
        return;

    bool isOccluded = false;
    if (uBypassDepthFilter == 0)
    {
        float3 prevMin, prevMax;
        LocalAabbToWorld(instance.prevModel, localMin, localMax, prevMin, prevMax);
        isOccluded = IsAabbOccluded(prevMin, prevMax);
    }

    if (isOccluded)
        return;

    uint prevVisible;
    InterlockedAdd(cullCounter[0], 1, prevVisible);
    uint drawIdx = b.groupIndex;
    uint localIdx;
    InterlockedAdd(commands[drawIdx].instanceCount, 1, localIdx);
    uint outIdx = commands[drawIdx].firstInstance + localIdx;

    culledInstances[outIdx].model = instance.model;
    uint originalID = (drawIdx << 20) | (gIdx & 0xFFFFF);
    culledInstances[outIdx].instanceID = originalID;
}
