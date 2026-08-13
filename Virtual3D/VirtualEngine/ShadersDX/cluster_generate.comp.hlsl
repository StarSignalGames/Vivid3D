// Ported from ShadersVK/cluster_generate.comp
// Bindings:
//   u1 (space0) - ClusterAABB (RWStructuredBuffer<Cluster>, binding 1)
//   b0          - PushConstants (push_constant Constants)

struct Cluster
{
    float4 Min;
    float4 Max;
};

RWStructuredBuffer<Cluster> clusters : register(u1, space0);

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
    int3   uGridSize                                      : packoffset(c15.x); // 240 (16-aligned)
};

float4 screenToView(float4 screen)
{
    // Un-jitter the screen coordinates to get stable, screen-aligned clusters
    float2 texCoord = (screen.xy - uJitter) / uResolution;
    // Account for flipped viewport: top (y=0) is NDC 1.0
    float4 clip = float4(texCoord.x * 2.0 - 1.0, 1.0 - texCoord.y * 2.0, screen.z, 1.0);
    float4 view = mul(uInverseProjection, clip);
    return view / view.w;
}

float3 lineIntersectionToZPlane(float3 A, float3 B, float zDistance)
{
    float3 normal = float3(0.0, 0.0, 1.0);
    float3 ab = B - A;
    float t = (zDistance - dot(normal, A)) / dot(normal, ab);
    return A + t * ab;
}

[numthreads(1, 1, 1)]
void main(uint3 groupID : SV_GroupID)
{
    uint clusterIdx = groupID.x +
                      groupID.y * uint(uGridSize.x) +
                      groupID.z * uint(uGridSize.x * uGridSize.y);

    float tileSizeX = uResolution.x / float(uGridSize.x);
    float tileSizeY = uResolution.y / float(uGridSize.y);

    // 4 corner rays
    float3 rays[4];
    rays[0] = screenToView(float4(float2(groupID.xy) * float2(tileSizeX, tileSizeY), 0.0, 1.0)).xyz;
    rays[1] = screenToView(float4(float2(groupID.x + 1u, groupID.y) * float2(tileSizeX, tileSizeY), 0.0, 1.0)).xyz;
    rays[2] = screenToView(float4(float2(groupID.x, groupID.y + 1u) * float2(tileSizeX, tileSizeY), 0.0, 1.0)).xyz;
    rays[3] = screenToView(float4(float2(groupID.xy + 1u) * float2(tileSizeX, tileSizeY), 0.0, 1.0)).xyz;

    float zNear = uNear;
    float zFar = uFar;
    float sliceNear = -zNear * pow(zFar / zNear, float(groupID.z) / float(uGridSize.z));
    float sliceFar = -zNear * pow(zFar / zNear, float(groupID.z + 1u) / float(uGridSize.z));

    float3 minBounds = float3(1e30, 1e30, 1e30);
    float3 maxBounds = float3(-1e30, -1e30, -1e30);

    for (int i = 0; i < 4; i++)
    {
        float3 pNear = lineIntersectionToZPlane(float3(0.0, 0.0, 0.0), rays[i], sliceNear);
        float3 pFar = lineIntersectionToZPlane(float3(0.0, 0.0, 0.0), rays[i], sliceFar);
        minBounds = min(minBounds, min(pNear, pFar));
        maxBounds = max(maxBounds, max(pNear, pFar));
    }

    clusters[clusterIdx].Min = float4(minBounds, 0.0);
    clusters[clusterIdx].Max = float4(maxBounds, 0.0);
}
