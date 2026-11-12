// Ported from ShadersVK/cluster_cull.comp
// Bindings (space0):
//   t0 - LightBuffer               (StructuredBuffer<RTLight>, binding 0)
//   t1 - ClusterAABB                 (StructuredBuffer<Cluster>, binding 1)
//   u2 - LightIndexList                 (RWStructuredBuffer<uint>, binding 2)
//   u3 - ClusterLightListBuffer            (RWStructuredBuffer<ClusterLightList>, binding 3)
//   u4 - GlobalCounter                        (RWStructuredBuffer<uint> single counter, binding 4)
//   b0 - PushConstants                           (push_constant Constants)

// MUST match RTLight in C# / volumetric_common.hlsli (224 bytes). Declared locally (not via the
// Common/volumetric_common.hlsli include) to mirror the GLSL source, which also redeclares
// this struct locally instead of #include-ing volumetric_common.glsl.
// A shorter stride mis-indexes lights[1+] so only the first (often directional) culls correctly.
// Type: 0=Point, 1=Directional, 2=Spot
struct RTLight
{
    float4x4 ShadowView;   // 64
    float4x4 ShadowProj;   // 64
    float3   Position;     // 12
    float    Intensity;    // 4
    float3   Color;        // 12
    float    Range;        // 4
    float3   Direction;    // 12
    int      Type;         // 4
    float    InnerAngle;   // 4
    float    OuterAngle;   // 4
    int      ShadowMapIdx; // 4
    int      IsVolumetric; // 4
    int      HasSpecular;  // 4
    float    ShadowTexelSizeX;
    float    ShadowTexelSizeY;
    int      Pad2;
    float    SourceRadius; // offset 208
    float    _padRadius0;
    float    _padRadius1;
    float    _padRadius2;
};

struct Cluster
{
    float4 Min;
    float4 Max;
};

struct ClusterLightList
{
    uint count;
    uint offset;
};

StructuredBuffer<RTLight> lights : register(t0, space0);
StructuredBuffer<Cluster> clusters : register(t1, space0);
RWStructuredBuffer<uint> indices : register(u2, space0);
RWStructuredBuffer<ClusterLightList> item : register(u3, space0);
RWStructuredBuffer<uint> globalCounter : register(u4, space0); // [0] == globalIndex

cbuffer PushConstants : register(b0)
{
    column_major float4x4 uInverseProjection : packoffset(c0);  // 0
    column_major float4x4 uView               : packoffset(c4);  // 64
    column_major float4x4 uInverseView        : packoffset(c8);  // 128
    float3 uCamPos                              : packoffset(c12.x); // 192
    float  uNear                                 : packoffset(c12.w); // 204
    float  uFar                                   : packoffset(c13.x); // 208
    int    uLightCount                              : packoffset(c13.y); // 212
    float2 uResolution                                : packoffset(c13.z); // 216
    float2 uJitter                                      : packoffset(c14.x); // 224
    int3   uGridSize                                      : packoffset(c15.x); // 240
};

bool sphereAABBIntersection(float3 center, float radius, float3 aabbMin, float3 aabbMax)
{
    float3 closest = max(aabbMin, min(center, aabbMax));
    float3 diff = center - closest;
    return dot(diff, diff) <= (radius * radius);
}

// Returns true if this light affects the given cluster AABB (view-space)
bool lightAffectsCluster(int lightIdx, float3 clusterMin, float3 clusterMax)
{
    // Type 1 = Directional: infinite range, always affects every cluster
    if (lights[lightIdx].Type == 1) return true;

    // Point (0) and Spot (2): test against the full depth column for this screen
    // tile so punctual lights are not dropped from far depth slices when they still
    // illuminate surfaces in front of the light along the same view column.
    float3 columnMin = float3(clusterMin.x, clusterMin.y, -uFar);
    float3 columnMax = float3(clusterMax.x, clusterMax.y, -uNear);

    float3 lightPosVS = mul(uView, float4(lights[lightIdx].Position, 1.0)).xyz;
    return sphereAABBIntersection(lightPosVS, lights[lightIdx].Range, columnMin, columnMax);
}

[numthreads(16, 16, 1)]
void main(uint3 dispatchThreadID : SV_DispatchThreadID)
{
    int3 id = int3(dispatchThreadID.xyz);
    if (id.x >= uGridSize.x || id.y >= uGridSize.y || id.z >= uGridSize.z) return;

    uint clusterIdx = uint(id.x + id.y * uGridSize.x + id.z * uGridSize.x * uGridSize.y);

    float3 clusterMin = clusters[clusterIdx].Min.xyz;
    float3 clusterMax = clusters[clusterIdx].Max.xyz;

    // Count phase
    uint localCount = 0;
    for (int i = 0; i < uLightCount; i++)
    {
        if (lightAffectsCluster(i, clusterMin, clusterMax))
        {
            localCount++;
        }
    }

    // Reserve phase
    uint offset;
    InterlockedAdd(globalCounter[0], localCount, offset);
    item[clusterIdx].offset = offset;
    item[clusterIdx].count = 0;

    // Write phase
    // Must match VulkanRasterManager.ClusterMaxLightsPerCluster.
    uint maxAssignments = uint(uGridSize.x * uGridSize.y * uGridSize.z * 32);
    for (int i = 0; i < uLightCount; i++)
    {
        if (lightAffectsCluster(i, clusterMin, clusterMax))
        {
            uint slot;
            InterlockedAdd(item[clusterIdx].count, 1, slot);
            if (offset + slot < maxAssignments)
            {
                indices[offset + slot] = uint(i);
            }
        }
    }
}
