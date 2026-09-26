// Ported from ShadersVK/deferred_light_clustered.frag
//
// Bindings:
//   t0/s0 (space0) - uGAlbedoRough     (binding 0)
//   t1/s1 (space0) - uGNormalMetallic   (binding 1)
//   t2/s2 (space0) - uGVelocityAO        (binding 2)
//   t3/s3 (space0) - uGDepth               (binding 3)
//   t4/s4 (space0) - uIrradianceMap (TextureCube, binding 4)
//   t5/s5 (space0) - uPrefilterMap  (TextureCube, binding 5) — unused by specular (ladder below)
//   t6/s6 (space0) - uBrdfLUT        (binding 6)
//   t7/s7 (space0) - uFroxelVolume    (Texture3D, binding 7)
//   t8/s8 (space0) - uGtao             (binding 8)
//   t9–t16         - pref mips 0..7 as TextureCube (1 mip each) — SampleLevel(0)+lerp
//                    lod = roughness*10 (clamped to mip7). Proven by mip7 litmus.
//   t17            - SkyShBuffer (PBR sky SH L2; useSkySh>=0.5 → diffuse from SH)
//   t0 (space1)     - LightBuffer            (StructuredBuffer<RTLight>, binding 0)
//   t2 (space1)     - LightIndexList          (StructuredBuffer<uint>, binding 2)
//   t3 (space1)     - ClusterLightListBuffer   (StructuredBuffer<ClusterLightList>, binding 3)
//   t0/s0 (space3) - uShadowMaps[]     (Vulkan set2 binding 0 — dedicated space for unbounded array)
//   t0/s0 (space4) - uShadowMaps2D[]   (Vulkan set2 binding 1 — dedicated space for unbounded array)
//   (space2 bindings 2-6 VSM + 7 directional CSM come from the includes below)
//   b0              - PushConstants (push_constant Constants)

#include "Common/volumetric_common.hlsli"
#include "Common/vsm_shadow.hlsli"
#include "Common/directional_csm.hlsli"

struct ClusterLightList
{
    uint count;
    uint offset;
};

StructuredBuffer<RTLight> lights : register(t0, space1);
StructuredBuffer<uint> indices : register(t2, space1);
StructuredBuffer<ClusterLightList> item : register(t3, space1);

Texture2D uGAlbedoRough : register(t0, space0);
SamplerState uGAlbedoRough_s : register(s0, space0);
Texture2D uGNormalMetallic : register(t1, space0);
SamplerState uGNormalMetallic_s : register(s1, space0);
Texture2D uGVelocityAO : register(t2, space0);
SamplerState uGVelocityAO_s : register(s2, space0);
Texture2D uGDepth : register(t3, space0);
SamplerState uGDepth_s : register(s3, space0);
// Split-sum IBL (Sketchfab / Epic / Filament): diffuse irradiance + roughness-mipped specular + BRDF LUT
TextureCube uIrradianceMap : register(t4, space0);
SamplerState uIrradianceMap_s : register(s4, space0);
TextureCube uPrefilterMap : register(t5, space0);
SamplerState uPrefilterMap_s : register(s5, space0);
Texture2D uBrdfLUT : register(t6, space0);
SamplerState uBrdfLUT_s : register(s6, space0);
Texture3D uFroxelVolume : register(t7, space0);
SamplerState uFroxelVolume_s : register(s7, space0);
Texture2D uGtao : register(t8, space0);
SamplerState uGtao_s : register(s8, space0);
// Pref ladder: single-mip TextureCube SRVs (mip7 litmus proved SampleLevel(0) is soft).
// Do NOT use multi-mip TextureCube/Texture2DArray SampleLevel(lod) — sticks at mip0 on DX12.
TextureCube uPrefMip0 : register(t9, space0);
SamplerState uPrefMip0_s : register(s9, space0);
TextureCube uPrefMip1 : register(t10, space0);
SamplerState uPrefMip1_s : register(s10, space0);
TextureCube uPrefMip2 : register(t11, space0);
SamplerState uPrefMip2_s : register(s11, space0);
TextureCube uPrefMip3 : register(t12, space0);
SamplerState uPrefMip3_s : register(s12, space0);
TextureCube uPrefMip4 : register(t13, space0);
SamplerState uPrefMip4_s : register(s13, space0);
TextureCube uPrefMip5 : register(t14, space0);
SamplerState uPrefMip5_s : register(s14, space0);
TextureCube uPrefMip6 : register(t15, space0);
SamplerState uPrefMip6_s : register(s15, space0);
TextureCube uPrefMip7 : register(t16, space0);
SamplerState uPrefMip7_s : register(s16, space0);

// Clear-sky SH L2 (PBR sky). When useSkySh >= 0.5, diffuse uses this instead of uIrradianceMap.
// Binding 17 — t9–t16 already used by the pref mip ladder (Vulkan uses binding 9).
struct SkyShData
{
    float4 coeffs[9];
    float useSkySh;
    float padA;
    float padB;
    float padC;
};
StructuredBuffer<SkyShData> skySh : register(t17, space0);

cbuffer PushConstants : register(b0)
{
    column_major float4x4 uInverseProjection : packoffset(c0);
    column_major float4x4 uView               : packoffset(c4);
    column_major float4x4 uInverseView        : packoffset(c8);
    float3 uCamPos                             : packoffset(c12.x);
    float  uNear                                : packoffset(c12.w);
    float  uFar                                  : packoffset(c13.x);
    // Offset 212: lighting pass stores EnvironmentIntensity (float);
    // cluster cull/volumetric still write LightCount (int) into the same slot.
    float  uEnvironmentIntensity                  : packoffset(c13.y);
    float2 uResolution                              : packoffset(c13.z);
    float2 uJitter                                    : packoffset(c14.x);
    float  uVolNear                                    : packoffset(c14.z); // when froxel off: mip0 heap
    float  uVolFar                                      : packoffset(c14.w); // when froxel off: mip7 heap
    int3   uGridSize                                     : packoffset(c15.x);
    // <=0: froxel off. -1: metal/rough debug viz. When froxel off, VolNear/VolFar hold
    // bindless pref/irr heap indices (float-encoded ints; -1 = use table SRVs).
    int    uFroxelGridZ                                    : packoffset(c15.w);
};

// Shadow map arrays live in dedicated spaces so they do not collide with VSM/CSM
// SRVs in space2. DXC treats unbounded arrays as occupying all registers from the
// start slot onward within a space (Vulkan set=2 binding 0/1 → DX12 space3/space4).
TextureCube uShadowMaps[] : register(t0, space3);
SamplerState uShadowMaps_s : register(s0, space3);
Texture2D uShadowMaps2D[] : register(t0, space4);
SamplerState uShadowMaps2D_s : register(s0, space4);

TextureCube LoadCube(int heapIndex)
{
    return ResourceDescriptorHeap[NonUniformResourceIndex((uint)heapIndex)];
}

// Pref lod via single-mip cube ladder (mip7 litmus-proven SampleLevel(0) path).
float3 SamplePrefMip(int mip, float3 R)
{
    if (mip <= 0) return uPrefMip0.SampleLevel(uPrefMip0_s, R, 0).rgb;
    if (mip == 1) return uPrefMip1.SampleLevel(uPrefMip1_s, R, 0).rgb;
    if (mip == 2) return uPrefMip2.SampleLevel(uPrefMip2_s, R, 0).rgb;
    if (mip == 3) return uPrefMip3.SampleLevel(uPrefMip3_s, R, 0).rgb;
    if (mip == 4) return uPrefMip4.SampleLevel(uPrefMip4_s, R, 0).rgb;
    if (mip == 5) return uPrefMip5.SampleLevel(uPrefMip5_s, R, 0).rgb;
    if (mip == 6) return uPrefMip6.SampleLevel(uPrefMip6_s, R, 0).rgb;
    return uPrefMip7.SampleLevel(uPrefMip7_s, R, 0).rgb;
}

float3 SamplePrefilterVK(float3 R, float roughness)
{
    float lod = saturate(roughness) * 10.0;
    int i0 = (int)floor(lod);
    int i1 = min(i0 + 1, 7);
    float t = saturate(lod - float(i0));
    return lerp(SamplePrefMip(i0, R), SamplePrefMip(i1, R), t);
}

float4x4 csmSelectMatrix(DirectionalCsmEntry entry, int cascade)
{
    if (cascade == 0) return entry.cascadeViewProj0;
    if (cascade == 1) return entry.cascadeViewProj1;
    if (cascade == 2) return entry.cascadeViewProj2;
    return entry.cascadeViewProj3;
}

int csmSelectCascade(float viewDepth, DirectionalCsmEntry entry)
{
    int count = int(entry.info.z + 0.5);
    count = clamp(count, 1, 4);
    if (count <= 1 || viewDepth <= entry.splits.x) return 0;
    if (count <= 2 || viewDepth <= entry.splits.y) return 1;
    if (count <= 3 || viewDepth <= entry.splits.z) return 2;
    return 3;
}

float2 csmAtlasOffset(int cascade)
{
    return float2(float(cascade % 2), float(cascade / 2)) * 0.5;
}

bool csmProjectToCascade(int ci, DirectionalCsmEntry entry, float3 worldPos, out float2 atlasUv, out float receiverZ)
{
    float4x4 lightSpaceMat = csmSelectMatrix(entry, ci);
    float4 lightSpace = mul(lightSpaceMat, float4(worldPos, 1.0));
    float3 projCoords = lightSpace.xyz / max(lightSpace.w, 0.00001);
    projCoords.xy = projCoords.xy * 0.5 + 0.5;
    projCoords.xy = projCoords.xy * entry.info.xy + csmAtlasOffset(ci);
    receiverZ = clamp(projCoords.z, 0.0, 1.0);

    float2 tileMin = csmAtlasOffset(ci);
    float2 tileMax = tileMin + entry.info.xy;
    if (projCoords.x < tileMin.x || projCoords.x > tileMax.x ||
        projCoords.y < tileMin.y || projCoords.y > tileMax.y)
        return false;
    atlasUv = projCoords.xy;
    return true;
}

float csmFetchBlockerDepth(int ci, DirectionalCsmEntry entry, RTLight light, float3 worldPos, float2 texelOffset, out float receiverZ, out bool valid)
{
    float2 atlasUv;
    valid = csmProjectToCascade(ci, entry, worldPos, atlasUv, receiverZ);
    if (!valid)
        return 1.0;
    // Clamp PCF taps to the cascade tile - never bleed into adjacent atlas tiles.
    float2 tileMin = csmAtlasOffset(ci);
    float2 tileMax = tileMin + entry.info.xy;
    float2 sampleUv = clamp(atlasUv + texelOffset, tileMin, tileMax);
    return uShadowMaps2D[NonUniformResourceIndex((uint) light.ShadowMapIdx)].Sample(uShadowMaps2D_s, sampleUv).r;
}

float ShadowDirectionalCsm(float3 fragWorldPos, float3 N, float3 L_world, RTLight light, float4x4 viewMat)
{
    if (light.ShadowMapIdx < 0 || light.ShadowMapIdx >= 16) return 1.0;

    DirectionalCsmEntry entry = directionalCsm[light.ShadowMapIdx];
    if (entry.info.w < 0.5) return 1.0;

    int cascadeCount = clamp(int(entry.info.z + 0.5), 1, 4);

    float cosTheta = clamp(dot(N, L_world), 0.0, 1.0);
    float sinTheta = sqrt(max(1.0 - cosTheta * cosTheta, 0.0));
    float tanTheta = min(sinTheta / max(cosTheta, 1e-3), 4.0);
    float2 cascadeTexel = float2(light.ShadowTexelSizeX, light.ShadowTexelSizeY) * 2.0;
    // Atlas UV texel ≠ world metres — flat decks need a real world normal offset.
    float normalOffset = max(0.06 * (1.0 + tanTheta * 0.5), max(cascadeTexel.x, cascadeTexel.y) * 2.5);
    float3 samplePos = fragWorldPos + N * normalOffset;

    float viewDepth = -mul(viewMat, float4(samplePos, 1.0)).z;
    int cascade = csmSelectCascade(viewDepth, entry);

    float slopeFactor = 1.0 - cosTheta;
    float bias = max(0.0012 * slopeFactor + 0.00035 * tanTheta, max(cascadeTexel.x, cascadeTexel.y) * 1.5);
    bias = max(bias, lerp(0.0045, 0.0018, cosTheta));

            // Cross-cascade: compare depth within each cascade's own light-space (depth ranges differ).
            // A nearer cascade may hold the mountain occluder even when the receiver uses a farther cascade.
            float shadow = 0.0;
    for (int x = -1; x <= 1; ++x)
    {
        for (int y = -1; y <= 1; ++y)
        {
            float2 texelOffset = float2(float(x), float(y)) * cascadeTexel;
            float tapShadow = 0.0;
            for (int ci = 0; ci <= cascade; ++ci)
            {
                if (ci >= cascadeCount) break;
                bool valid;
                float recvZ;
                float blockerDepth = csmFetchBlockerDepth(ci, entry, light, samplePos, texelOffset, recvZ, valid);
                if (valid && (recvZ - bias > blockerDepth))
                    tapShadow = 1.0;
            }
            shadow += tapShadow;
        }
    }

    float result = 1.0 - (shadow / 9.0);

    // Soft blend at cascade boundaries to reduce popping when moving toward shadows.
    if (cascade > 0)
    {
        float prevSplit = (cascade == 1) ? entry.splits.x : ((cascade == 2) ? entry.splits.y : entry.splits.z);
        float blendStart = prevSplit * 0.92;
        float blendEnd = prevSplit * 1.04;
        float t = clamp((viewDepth - blendStart) / max(blendEnd - blendStart, 1e-3), 0.0, 1.0);
        if (t > 0.0 && t < 1.0)
        {
            float prevShadow = 0.0;
            for (int x = -1; x <= 1; ++x)
            {
                for (int y = -1; y <= 1; ++y)
                {
                    float2 texelOffset = float2(float(x), float(y)) * cascadeTexel;
                    float tapShadow = 0.0;
                    for (int ci = 0; ci <= cascade - 1; ++ci)
                    {
                        if (ci >= cascadeCount) break;
                        bool valid;
                        float recvZ;
                        float blockerDepth = csmFetchBlockerDepth(ci, entry, light, samplePos, texelOffset, recvZ, valid);
                        if (valid && (recvZ - bias > blockerDepth))
                            tapShadow = 1.0;
                    }
                    prevShadow += tapShadow;
                }
            }
            result = lerp(1.0 - (prevShadow / 9.0), result, t);
        }
    }

    return result;
}

// VSM bindings 2-4 declared in Common/vsm_shadow.hlsli

static const float DEG2RAD = PI / 180.0;

float DistributionGGX(float3 N, float3 H, float roughness)
{
    float a = roughness * roughness;
    float a2 = a * a;
    float NdotH = max(dot(N, H), 0.0);
    float NdotH2 = NdotH * NdotH;
    float num = a2;
    float denom = (NdotH2 * (a2 - 1.0) + 1.0);
    denom = PI * denom * denom;
    return num / max(denom, 0.0000001);
}

float GeometrySchlickGGX(float NdotV, float roughness)
{
    float r = (roughness + 1.0);
    float k = (r * r) / 8.0;
    return NdotV / (NdotV * (1.0 - k) + k);
}

float GeometrySmith(float3 N, float3 V, float3 L, float roughness)
{
    float NdotV = max(dot(N, V), 0.0);
    float NdotL = max(dot(N, L), 0.0);
    return GeometrySchlickGGX(NdotV, roughness) * GeometrySchlickGGX(NdotL, roughness);
}

// Fresnel: (1-cosTheta)^5 expanded as c2*c2*c - avoids pow() transcendental
float3 fresnelSchlick(float cosTheta, float3 F0)
{
    float c = clamp(1.0 - cosTheta, 0.0, 1.0);
    float c2 = c * c;
    return F0 + (1.0 - F0) * (c2 * c2 * c);
}

// Roughness-aware Fresnel for IBL (Epic / LearnOpenGL / Filament)
float3 fresnelSchlickRoughness(float cosTheta, float3 F0, float roughness)
{
    float c = clamp(1.0 - cosTheta, 0.0, 1.0);
    float c2 = c * c;
    return F0 + (max(float3(1.0 - roughness, 1.0 - roughness, 1.0 - roughness), F0) - F0) * (c2 * c2 * c);
}

// Ramamoorthi & Hanrahan irradiance from radiance SH L2 (PBR sky diffuse).
float3 skyShIrradiance(float3 n)
{
    float3 L00 = skySh[0].coeffs[0].rgb;
    float3 L1_1 = skySh[0].coeffs[1].rgb;
    float3 L10 = skySh[0].coeffs[2].rgb;
    float3 L11 = skySh[0].coeffs[3].rgb;
    float3 L2_2 = skySh[0].coeffs[4].rgb;
    float3 L2_1 = skySh[0].coeffs[5].rgb;
    float3 L20 = skySh[0].coeffs[6].rgb;
    float3 L21 = skySh[0].coeffs[7].rgb;
    float3 L22 = skySh[0].coeffs[8].rgb;

    const float c1 = 0.429043;
    const float c2 = 0.511664;
    const float c3 = 0.743125;
    const float c4 = 0.886227;
    const float c5 = 0.247708;

    float x = n.x, y = n.y, z = n.z;
    return c1 * L22 * (x * x - y * y)
         + c3 * L20 * z * z
         + c4 * L00
         - c5 * L20
         + 2.0 * c1 * (L2_2 * x * y + L21 * x * z + L2_1 * y * z)
         + 2.0 * c2 * (L11 * x + L1_1 * y + L10 * z);
}

float ShadowPoint(float3 fragWorldPos, float3 N, float3 L_world, RTLight light)
{
    if (light.ShadowMapIdx < 0 || light.ShadowMapIdx >= 16) return 1.0;

    // Match Vulkan deferred_light_clustered + DX12 RecordPointShadowCube (radial lightType==0).
    float cosTheta = clamp(dot(N, L_world), 0.0, 1.0);
    float biasWorld = max(0.18 * (1.0 - cosTheta), 0.05);
    float bias = max(biasWorld / max(light.Range, 1.0), 0.0002);

    float3 fragToLight = fragWorldPos - light.Position;
    float currentDepth = length(fragToLight) / max(light.Range, 0.01);
    float3 dir = normalize(fragToLight);
    float closestDepth = uShadowMaps[NonUniformResourceIndex((uint) light.ShadowMapIdx)].Sample(uShadowMaps_s, dir).r;
    return (currentDepth - bias > closestDepth) ? 0.0 : 1.0;
}

float Shadow2D(float3 fragWorldPos, float3 N, float3 L_world, RTLight light)
{
    if (light.ShadowMapIdx < 0 || light.ShadowMapIdx >= 16) return 1.0;

    // Match shadow raster / VSM: proj * view (uploaded separately).
    float4 lightSpace = mul(light.ShadowProj, mul(light.ShadowView, float4(fragWorldPos, 1.0)));
    float3 projCoords = lightSpace.xyz / max(lightSpace.w, 0.00001);
    projCoords.xy = projCoords.xy * 0.5 + 0.5;
    projCoords.z = clamp(projCoords.z, 0.0, 1.0);
    if (projCoords.x < 0.0 || projCoords.x > 1.0 || projCoords.y < 0.0 || projCoords.y > 1.0) return 1.0;

    float cosTheta = clamp(dot(N, L_world), 0.0, 1.0);
    float bias;
    if (light.Type == 2)
    {
        // Perspective depth is non-linear. A fixed depth-space bias produces a
        // world-space contact gap that grows with light-to-receiver distance.
        // Convert a small slope-aware world bias to projective depth units.
        const float spotNear = 0.1;
        float viewDepth = max(abs(lightSpace.w), spotNear);
        float worldBias = max(0.04 * (1.0 - cosTheta), 0.003);
        bias = max(worldBias * spotNear / (viewDepth * viewDepth), 1e-7);
    }
    else
    {
        bias = max(0.002 * (1.0 - cosTheta), 0.0005);
    }
    float shadow = 0.0;
    // Use CPU-precomputed texel size - avoids dynamic textureSize() query inside the per-light loop
    float2 texelSize = float2(light.ShadowTexelSizeX, light.ShadowTexelSizeY);
    for (int x = -1; x <= 1; ++x)
    {
        for (int y = -1; y <= 1; ++y)
        {
            float pcfDepth = uShadowMaps2D[NonUniformResourceIndex((uint) light.ShadowMapIdx)].Sample(uShadowMaps2D_s, projCoords.xy + float2(x, y) * texelSize).r;
            shadow += (projCoords.z - bias > pcfDepth) ? 1.0 : 0.0;
        }
    }
    return 1.0 - (shadow / 9.0);
}

float ShadowForLight(float3 fragWorldPos, float3 N, float3 L_world, RTLight light, bool isPoint, float4x4 viewMat)
{
    if (light.ShadowMapIdx < 0) return 1.0;
    if (light.Pad2 == 1) return ShadowVsm(fragWorldPos, N, L_world, light);
    // Prefer CSM whenever the cascade buffer marks this slot valid — even if Pad2 was
    // lost to a layout mismatch. Using CascadeViewProj0 through Shadow2D samples the
    // full atlas as one map and paints a hard half-floor lit/shadow split.
    if (light.Pad2 == 2 || (!isPoint && light.Type == 1
        && light.ShadowMapIdx < 16
        && directionalCsm[light.ShadowMapIdx].info.w >= 0.5))
        return ShadowDirectionalCsm(fragWorldPos, N, L_world, light, viewMat);
    return isPoint
        ? ShadowPoint(fragWorldPos, N, L_world, light)
        : Shadow2D(fragWorldPos, N, L_world, light);
}

float SpotAttenuation(float3 L_world, RTLight light)
{
    float cosOuter = cos(light.OuterAngle * DEG2RAD);
    float cosInner = cos(light.InnerAngle * DEG2RAD);
    float cosAngle = dot(-L_world, normalize(light.Direction));
    return clamp((cosAngle - cosOuter) / max(cosInner - cosOuter, 0.001), 0.0, 1.0);
}

bool FroxelCellMatchesPixel(float pixelRaw, float cellRaw)
{
    bool pixelSky = pixelRaw >= 0.999999;
    bool cellSky = cellRaw >= 0.999999;
    if (pixelSky || cellSky)
        return pixelSky == cellSky;
    float a = max(1.0 - pixelRaw, 1e-6);
    float b = max(1.0 - cellRaw, 1e-6);
    float ratio = a > b ? a / b : b / a;
    return ratio < 1.8;
}

float4 SampleFroxelMatched(float2 fragUV, float sliceZ, float pixelRaw)
{
    uint gw, gh, gd;
    uFroxelVolume.GetDimensions(gw, gh, gd);
    int2 grid = max(int2(gw, gh), int2(1, 1));
    float2 gridF = float2(grid);
    float2 tc = fragUV * gridF - 0.5;
    int2 base = int2(floor(tc));
    float2 f = tc - float2(base);
    float z = clamp(sliceZ, 0.0, 1.0);

    float4 acc = float4(0.0, 0.0, 0.0, 0.0);
    float wsum = 0.0;
    float4 fallback = float4(0.0, 0.0, 0.0, 0.0);
    float bestW = -1.0;

    [unroll]
    for (int j = 0; j < 2; j++)
    {
        [unroll]
        for (int i = 0; i < 2; i++)
        {
            int2 c = base + int2(i, j);
            c = (c % grid + grid) % grid;
            float2 uv = (float2(c) + 0.5) / gridF;
            float w = (i == 0 ? (1.0 - f.x) : f.x) * (j == 0 ? (1.0 - f.y) : f.y);
            float4 s = uFroxelVolume.SampleLevel(uFroxelVolume_s, float3(uv, z), 0.0);
            if (w > bestW)
            {
                bestW = w;
                fallback = s;
            }
            uint dw, dh;
            uGDepth.GetDimensions(dw, dh);
            int2 dp = int2(clamp(uv, 0.0, 0.999999) * float2(dw, dh));
            dp = clamp(dp, int2(0, 0), int2(dw, dh) - 1);
            float cellRaw = uGDepth.Load(int3(dp, 0)).r;
            if (!FroxelCellMatchesPixel(pixelRaw, cellRaw))
                continue;
            acc += s * w;
            wsum += w;
        }
    }
    if (wsum > 1e-4)
        return acc / wsum;

    float4 found = fallback;
    float bestD = 1e9;
    [unroll]
    for (int j = -2; j <= 2; j++)
    {
        [unroll]
        for (int i = -2; i <= 2; i++)
        {
            int2 c = int2(round(tc)) + int2(i, j);
            c = (c % grid + grid) % grid;
            float2 uv = (float2(c) + 0.5) / gridF;
            uint dw, dh;
            uGDepth.GetDimensions(dw, dh);
            int2 dp = int2(clamp(uv, 0.0, 0.999999) * float2(dw, dh));
            dp = clamp(dp, int2(0, 0), int2(dw, dh) - 1);
            float cellRaw = uGDepth.Load(int3(dp, 0)).r;
            if (!FroxelCellMatchesPixel(pixelRaw, cellRaw))
                continue;
            float d = float(i * i + j * j);
            if (d < bestD)
            {
                bestD = d;
                found = uFroxelVolume.SampleLevel(uFroxelVolume_s, float3(uv, z), 0.0);
            }
        }
    }
    return found;
}

struct PSInput
{
    float4 position : SV_Position;
};

float4 main(PSInput input) : SV_Target0
{
    vsmGlobals = vsmGlobalsBuffer[0];

    float2 shadingRes = max(uResolution, float2(1.0, 1.0));
    // Avoid per-fragment textureSize() calls for uniform values - derive from push constants instead.
    // When HalfResShading is off (the common path), depth and gbuf both equal shadingRes.
    int2 depthSize = int2(shadingRes);
    int2 gbufSize = int2(shadingRes);
    // Hardware depth is always full-res; G-buffer may be half-res when HalfResResolve is on.
    int2 depthCoord = clamp(
        int2((input.position.xy + 0.5) * float2(depthSize) / shadingRes - 0.5),
        int2(0, 0), depthSize - int2(1, 1));
    int2 gbufCoord = clamp(
        int2((input.position.xy + 0.5) * float2(gbufSize) / shadingRes - 0.5),
        int2(0, 0), gbufSize - int2(1, 1));
    float fullResX = float(depthSize.x);
    float fullResY = float(depthSize.y);
    // Precompute cluster Z scale once - avoids a second log() per fragment
    float clusterZScale = float(uGridSize.z) / log(uFar / uNear);
    float depth = uGDepth.Load(int3(depthCoord, 0)).r;
    // Match SSR sky threshold — cleared depth is 1.0 but float/remap can sit just under.
    // Treating those pixels as geometry (black albedo + hemi) produced the flat charcoal bg.
    if (depth >= 0.9999)
    {
        // Fill background from prefilter mip0 (clear-sky bake or HDR) — same probe that lights geo.
        float2 skyUv = (float2(depthCoord) + 0.5) / float2(fullResX, fullResY);
        float2 skyNdc = float2(skyUv.x * 2.0 - 1.0, 1.0 - skyUv.y * 2.0);
        float4 viewFarH = mul(uInverseProjection, float4(skyNdc.x, skyNdc.y, 1.0, 1.0));
        float3 rayView = normalize(viewFarH.xyz / max(viewFarH.w, 1e-5));
        float3 rayWorld = normalize(mul(uInverseView, float4(rayView, 0.0)).xyz);
        float3 skyColor = SamplePrefMip(0, rayWorld);
        if (any(isnan(skyColor)) || any(isinf(skyColor)))
            skyColor = float3(0.0, 0.0, 0.0);
        else
            skyColor = min(max(skyColor, float3(0.0, 0.0, 0.0)), float3(256.0, 256.0, 256.0));
        return float4(skyColor, 1.0);
    }

    float4 albedoRough = uGAlbedoRough.Load(int3(gbufCoord, 0));
    float3 albedo = albedoRough.rgb;
    float roughness = albedoRough.a;

    float4 normMet = uGNormalMetallic.Load(int3(gbufCoord, 0));
    float3 N_vs = normalize(normMet.xyz * 2.0 - 1.0);
    float metallic = normMet.a;

    bool isSkeletal = metallic < 0.0 && metallic > -1.5;
    bool skipLighting = metallic < -1.5;
    if (isSkeletal || skipLighting) metallic = 0.0;

    // (epoch 37 force r=1/m=1 litmus removed — viewing real GBuffer below)

    float4 velAO = uGVelocityAO.Load(int3(gbufCoord, 0));
    // vis_resolve.frag.hlsl packs float4(vel.xy, skipEnv 0/1, ao).
    bool skipEnv = velAO.z > 0.5;
    float aoMat = saturate(velAO.a);

    // Epoch 26: roughness→LOD = roughness*7 (Vulkan). Bindless pref via VolNear/VolFar
    // (indices must live inside the 256-byte push — past-256 fields were zero → heap[0]).
    // All-red ↔ all-cyan with CubeSampleDir means sample dirs collapsed to ±Z (camera
    // axis), not spanning world ±X. Prefer transpose(uView) for dirs: same inverse as
    // the proven light path L_vs = mul(uView, L_world), and only needs View (offset 64).
    // Keep InverseView for positions (shadows). No CubeSampleDir — skybox already matches.
    float2 uv = (float2(depthCoord) + 0.5) / float2(fullResX, fullResY);
    float2 snc = float2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0);

    // Match Vulkan deferred_light_clustered exactly for IBL dirs:
    // depth unproject + InverseView (no transpose(view), no N face-flip).
    // DX-only transpose+flip left a soft dark specular disc under the camera when
    // looking straight down (R locked toward a dark env zenith lobe).
    float4 viewPosH = mul(uInverseProjection, float4(snc.x, snc.y, depth, 1.0));
    float3 vViewPos = viewPosH.xyz / max(viewPosH.w, 1e-5);
    float zLinear = max(-vViewPos.z, uNear + 0.01);
    float3 V_vs = normalize(-vViewPos + float3(0.00001, 0.00001, 0.00001));

    float3 vWorldPos = mul(uInverseView, float4(vViewPos, 1.0)).xyz;
    float3 N = normalize(mul(uInverseView, float4(N_vs, 0.0)).xyz);
    float3 V = normalize(mul(uInverseView, float4(V_vs, 0.0)).xyz);
    float3 R = reflect(-V, N);

    uint clusterX = uint(clamp((float(depthCoord.x) - uJitter.x * fullResX * 0.5) * float(uGridSize.x) / fullResX, 0.0, float(uGridSize.x - 1)));
    uint clusterY = uint(clamp((float(depthCoord.y) - uJitter.y * fullResY * 0.5) * float(uGridSize.y) / fullResY, 0.0, float(uGridSize.y - 1)));
    float stableZ = max(uNear + 0.01, zLinear);
    uint clusterZ = uint(clamp(log(stableZ / uNear) * clusterZScale, 0.0, float(uGridSize.z - 1)));
    uint clusterIdx = clusterX + clusterY * uint(uGridSize.x) + clusterZ * uint(uGridSize.x * uGridSize.y);

    uint lightCount = min(item[clusterIdx].count, 16u);
    uint listOffset = item[clusterIdx].offset;

    float3 F0 = lerp(float3(0.04, 0.04, 0.04), albedo, metallic);
    float3 totalLo = float3(0.0, 0.0, 0.0);

    for (uint i = 0; i < lightCount; i++)
    {
        uint lightIdx = indices[listOffset + i];
        RTLight light = lights[lightIdx];

        float3 radiance = float3(0.0, 0.0, 0.0);
        float3 L;
        float3 L_world;

        if (light.Type == 1)
        {
            L_world = normalize(-light.Direction);
            L = normalize(mul(uView, float4(L_world, 0.0)).xyz);
            // Skip shadow and PBR for backfacing geometry - NdotL will be 0 anyway
            if (dot(N_vs, L) <= 0.0) continue;
            float shadow = ShadowForLight(vWorldPos, N, L_world, light, false, uView);
            radiance = light.Color.rgb * light.Intensity * shadow;
        }
        else if (light.Type == 2)
        {
            float3 lightViewPos = mul(uView, float4(light.Position, 1.0)).xyz;
            L = normalize(lightViewPos - vViewPos);
            float dist = length(lightViewPos - vViewPos);

            L_world = normalize(light.Position - vWorldPos);

            float range = max(light.Range, 0.01);
            float x = clamp(dist / range, 0.0, 1.0);
            float distAtten = (1.0 - x * x);
            distAtten *= distAtten;
            if (distAtten <= 0.00001) continue;

            float coneAtten = SpotAttenuation(L_world, light);
            if (coneAtten <= 0.0) continue;

            if (dot(N_vs, L) <= 0.0) continue;
            float shadow = ShadowForLight(vWorldPos, N, L_world, light, false, uView);
            radiance = light.Color.rgb * light.Intensity * distAtten * coneAtten * shadow;
        }
        else
        {
            float3 lightViewPos = mul(uView, float4(light.Position, 1.0)).xyz;
            L = normalize(lightViewPos - vViewPos);
            float dist = length(lightViewPos - vViewPos);

            float range = max(light.Range, 0.01);
            float x = clamp(dist / range, 0.0, 1.0);
            float attenuation = (1.0 - x * x);
            attenuation *= attenuation;
            if (attenuation <= 0.00001) continue;

            if (dot(N_vs, L) <= 0.0) continue;
            L_world = normalize(light.Position - vWorldPos);
            float shadow = ShadowForLight(vWorldPos, N, L_world, light, true, uView);
            radiance = light.Color.rgb * light.Intensity * attenuation * shadow;
        }

        float3 H = normalize(V_vs + L);

        float NDF = DistributionGGX(N_vs, H, roughness);
        float G = GeometrySmith(N_vs, V_vs, L, roughness);
        float3 F = fresnelSchlick(max(dot(H, V_vs), 0.0), F0);

        float3 numerator = NDF * G * F;
        float NdotV = max(dot(N_vs, V_vs), 0.0);
        float NdotL = max(dot(N_vs, L), 0.0);
        float denominator = 4.0 * NdotV * NdotL + 0.0001;
        float3 specular = (light.HasSpecular != 0) ? (numerator / denominator) : float3(0.0, 0.0, 0.0);

        float3 kS = F;
        float3 kD = (float3(1.0, 1.0, 1.0) - kS) * (1.0 - metallic);
        totalLo += (kD * albedo / PI + specular) * radiance * NdotL;
    }

    // Material AO preserves authored cavity detail. GTAO adds dynamic, screen-space
    // contact occlusion and is intentionally applied to ambient/IBL only.
    uint gAlbedoW, gAlbedoH;
    uGAlbedoRough.GetDimensions(gAlbedoW, gAlbedoH);
    float gtao = uGtao.Sample(uGtao_s, (float2(gbufCoord) + 0.5) / float2(gAlbedoW, gAlbedoH)).r;
    float ao = aoMat * gtao;
    metallic = clamp(metallic, 0.0, 1.0);
    roughness = clamp(roughness, 0.04, 1.0);

    // Hemisphere + probe IBL both gated by uEnvironmentIntensity (0 when EnableIBL off).
    // Skybox samples the env cube on its own pass and stays bright without this fill.
    float3 hemiSky = float3(0.42, 0.52, 0.72);
    float3 hemiGnd = float3(0.10, 0.09, 0.08);
    float hemiT = clamp(N.y * 0.5 + 0.5, 0.0, 1.0);
    float3 hemiLight = lerp(hemiGnd, hemiSky, hemiT);
    float3 hemiAmb = lerp(albedo, F0, metallic) * hemiLight * ao;

    // Split-sum IBL (Epic Karis / Filament): irradiance + prefilter x DFG LUT.
    float envIntensity = abs(uEnvironmentIntensity);
    bool enableIblProbes = uEnvironmentIntensity > 0.0;
    float3 ambient = hemiAmb * envIntensity;

    if (!skipLighting && !skipEnv && enableIblProbes && envIntensity > 1e-4)
    {
        float NdotV = max(dot(N, V), 0.0);
        float3 F_ibl = fresnelSchlickRoughness(NdotV, F0, roughness);

        // Diffuse: SH L2 (PBR sky) or cosine irradiance cube (HDR probes). No Fresnel kD (Filament).
        float3 irradiance = (skySh[0].useSkySh >= 0.5)
            ? max(skyShIrradiance(N), float3(0.0, 0.0, 0.0))
            : uIrradianceMap.SampleLevel(uIrradianceMap_s, N, 0.0).rgb;
        float3 diffuseIBL = (1.0 - metallic) * irradiance * albedo;

        // Roughness → soft env lobes (Vulkan textureLod via cube ladder).
        float3 prefilteredColor = SamplePrefilterVK(R, roughness);

        float2 envBRDF = uBrdfLUT.Sample(uBrdfLUT_s, saturate(float2(NdotV, roughness))).rg;
        float3 specularIBL = prefilteredColor * (F_ibl * envBRDF.x + envBRDF.y);
        float ec = 1.0 + max(max(F0.x, F0.y), F0.z) * (1.0 / max(envBRDF.y, 1e-3) - 1.0);
        specularIBL *= clamp(ec, 1.0, 4.0);

        float3 iblAmb = (diffuseIBL + specularIBL) * ao * envIntensity;
        if (dot(iblAmb, iblAmb) > 1e-8)
            ambient = max(iblAmb, hemiAmb * envIntensity * 0.25);
    }

    float3 volumetricLight = float3(0.0, 0.0, 0.0);
    float transmittance = 1.0;

    if (uFroxelGridZ > 0)
    {
        float2 froxelUV = float2(depthCoord) / float2(fullResX, fullResY);
        float sliceZ = froxelLinearDepthToSliceZ(stableZ, uVolNear, uVolFar);
        float4 froxelSample = SampleFroxelMatched(froxelUV, sliceZ, depth);
        volumetricLight = froxelSample.rgb;
        transmittance = froxelSample.a;
    }

    float3 finalColor = volumetricLight;
    if (skipLighting)
    {
        finalColor = albedo;
    }
    else
    {
        // Direct lights unscaled by path transmittance. Ambient/IBL fades with T;
        // replace with sky-colored inscatter so distant IBL look is preserved.
        float3 skyInscatter = float3(0.0, 0.0, 0.0);
        if (envIntensity > 1e-4 && transmittance < 0.999)
        {
            float3 skyDir = normalize(-V);
            if (skySh[0].useSkySh >= 0.5)
                skyInscatter = max(skyShIrradiance(skyDir), float3(0.0, 0.0, 0.0)) * envIntensity;
            else
            {
                float3 probe = uIrradianceMap.SampleLevel(uIrradianceMap_s, skyDir, 0.0).rgb;
                if (dot(probe, probe) > 1e-8)
                    skyInscatter = probe * envIntensity;
                else
                {
                    float skyHemiT = clamp(skyDir.y * 0.5 + 0.5, 0.0, 1.0);
                    skyInscatter = lerp(hemiGnd, hemiSky, skyHemiT) * envIntensity;
                }
            }
        }
        finalColor += totalLo
            + ambient * transmittance
            + skyInscatter * (1.0 - transmittance);
    }

    // Epoch 26 litmus: R=metallic G=roughness. Hex edges must show green variation if maps bind.
    // Pure replace (no lerp) so albedo cannot hide a flat GBuffer.
    if (uFroxelGridZ < 0)
        finalColor = float3(metallic, roughness, 0.05);

    return float4(finalColor, 1.0);
}
