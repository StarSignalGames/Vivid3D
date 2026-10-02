// Ported from ShadersVK/instance_cull.comp
// Bindings (space0):
//   t0 - InstanceBuffer        (StructuredBuffer<InstanceData>, binding 0)
//   t1 - BoundsBuffer            (StructuredBuffer<MeshBounds>, binding 1)
//   u2 - CommandBuffer             (RWStructuredBuffer<DrawCommand>, binding 2)
//   u3 - CulledInstanceBuffer        (RWStructuredBuffer<CulledInstanceData>, write-only, binding 3)
//   u4 - CullCounterBuffer             (RWStructuredBuffer<uint> single counter, binding 4)
//   t5/s5 - uHiZPyramid                  (binding 5)
//   b0 - PushConstants                     (push_constant Constants)

#include "Common/Bindings.hlsli"

// instance_cull.comp names the trailing uint64 field `padding0` (never read here) - reuses
// the shared InstanceData layout from Common/Bindings.hlsli, which is byte-identical.

struct MeshBounds
{
    float4 sphere;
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
RWStructuredBuffer<uint> cullCounter : register(u4, space0); // [0] == visibleCount
Texture2D uHiZPyramid : register(t5, space0);
SamplerState uHiZPyramid_s : register(s5, space0);

cbuffer PushConstants : register(b0)
{
    column_major float4x4 uViewProj;
    column_major float4x4 uPrevViewProj;
    float2 uScreenSize;
    float  uMaxMip;
    uint   uInstanceCount;
    uint   uBypassDepthFilter;
};

bool FrustumCheck(float3 center, float radius)
{
    float4 planes[6];
    float4x4 m = uViewProj;

    // GLSL `m[col][row]` indexing is reversed from HLSL's `m[row][col]` (see
    // Common/PortingNotes.hlsli section 2), so the classic Gribb/Hartmann plane-extraction
    // formula - originally written as per-component column/row lookups - collapses to plain
    // HLSL row math once the index swap is applied: each GLSL `vec4(m[c][K]+m[c][K2], ...)`
    // for c=0..3 is exactly `m[K] + m[K2]` (a full HLSL matrix row) in HLSL.
    // Left/Right
    planes[0] = m[3] + m[0];
    planes[1] = m[3] - m[0];
    // Bottom/Top
    planes[2] = m[3] + m[1];
    planes[3] = m[3] - m[1];
    // Near/Far
    planes[4] = m[2];
    planes[5] = m[3] - m[2];

    for (int i = 0; i < 6; i++)
    {
        // MUST normalize plane normals for correct radius-based culling
        float len = length(planes[i].xyz);
        planes[i] /= len;

        if (dot(planes[i], float4(center, 1.0)) < -radius) return false;
    }
    return true;
}

[numthreads(64, 1, 1)]
void main(uint3 dispatchThreadID : SV_DispatchThreadID)
{
    uint gIdx = dispatchThreadID.x;
    if (gIdx >= uInstanceCount) return;

    InstanceData instance = instances[gIdx];
    MeshBounds b = bounds[gIdx];

    float3 worldCenter = mul(instance.model, float4(b.sphere.xyz, 1.0)).xyz;
    // GLSL `model[0]/[1]/[2]` reads mat4 COLUMNS (basis vectors); HLSL `M[i]` reads ROWS,
    // so transpose first to recover the same basis vectors (see Common/PortingNotes.hlsli s2).
    float4x4 modelT = transpose(instance.model);
    float s = max(length(modelT[0].xyz), max(length(modelT[1].xyz), length(modelT[2].xyz)));
    float worldRadius = b.sphere.w * s;

    if (FrustumCheck(worldCenter, worldRadius))
    {
        bool isOccluded = false;

        // Hi-Z Occlusion Culling using the previous frame's depth buffer
        bool allInFront = true;
        float2 minUV = float2(1.0, 1.0);
        float2 maxUV = float2(0.0, 0.0);
        float minLinearDepth = 100000.0;

        float3 offsets[8] =
        {
            float3(-1, -1, -1), float3(1, -1, -1), float3(-1, 1, -1), float3(1, 1, -1),
            float3(-1, -1, 1), float3(1, -1, 1), float3(-1, 1, 1), float3(1, 1, 1)
        };

        float3 prevWorldCenter = mul(instance.prevModel, float4(b.sphere.xyz, 1.0)).xyz;
        float4x4 prevModelT = transpose(instance.prevModel);
        float prevS = max(length(prevModelT[0].xyz), max(length(prevModelT[1].xyz), length(prevModelT[2].xyz)));
        float prevWorldRadius = b.sphere.w * prevS;

        for (int i = 0; i < 8; i++)
        {
            float3 corner = prevWorldCenter + offsets[i] * prevWorldRadius;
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

        if (allInFront && uBypassDepthFilter == 0)
        {
            minUV = clamp(minUV, float2(0.0, 0.0), float2(1.0, 1.0));
            maxUV = clamp(maxUV, float2(0.0, 0.0), float2(1.0, 1.0));

            float2 size = (maxUV - minUV) * uScreenSize;
            float maxDim = max(size.x, size.y);
            if (maxDim > 0.0)
            {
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

                float maxOccluderDepth = max(max(d00, d10), max(d01, d11));

                // If our closest point is further away than the furthest occluder depth, it is occluded!
                if (minLinearDepth > maxOccluderDepth)
                {
                    isOccluded = true;
                }
            }
        }

        if (!isOccluded)
        {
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
    }
}
