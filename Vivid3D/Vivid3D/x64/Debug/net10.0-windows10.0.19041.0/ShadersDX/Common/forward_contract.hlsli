#ifndef VE_FORWARD_CONTRACT_HLSLI
#define VE_FORWARD_CONTRACT_HLSLI

#include "volumetric_common.hlsli"
#include "directional_csm.hlsli"

cbuffer VEForwardConstants : register(b0)
{
    column_major float4x4 uModel;
    column_major float4x4 uView;
    column_major float4x4 uProjection;
    float4 uCameraNear;
    float4 uFarTimeReceive;
    float4 uParams[4];
    column_major float4x4 uPrevView;
};

#define VE_FORWARD_MODEL uModel
#define VE_FORWARD_VIEW uView
#define VE_FORWARD_PROJECTION uProjection
#define VE_FORWARD_VIEW_PROJECTION mul(uProjection, uView)
#define VE_FORWARD_PREV_VIEW uPrevView
#define VE_FORWARD_CAMERA_POSITION uCameraNear.xyz
#define VE_FORWARD_NEAR uCameraNear.w
#define VE_FORWARD_FAR uFarTimeReceive.x
#define VE_FORWARD_TIME uFarTimeReceive.y
#define VE_FORWARD_RECEIVE_SHADOWS (uFarTimeReceive.z >= 0.5)
#define VE_FORWARD_LIGHT_COUNT ((int)uFarTimeReceive.w)

StructuredBuffer<RTLight> veLights : register(t0, space1);
TextureCube veShadowCubes[] : register(t0, space3);
SamplerState veShadowCubesSampler : register(s0, space3);
Texture2D veShadowMaps2D[] : register(t0, space4);
SamplerState veShadowMaps2DSampler : register(s0, space4);

float VEForwardTraditionalShadow(float3 worldPos, float3 normal, float3 lightDirection, RTLight light)
{
    // Pad2 selects VSM (1) or CSM (2). Their page/cascade metadata is deliberately
    // not exposed by the generic contract, so never reinterpret their descriptors.
    if (!VE_FORWARD_RECEIVE_SHADOWS || light.Pad2 != 0
        || light.ShadowMapIdx < 0 || light.ShadowMapIdx >= 16)
        return 1.0;
    float ndl = saturate(dot(normal, lightDirection));
    if (light.Type == 0) {
        float3 fromLight = worldPos - light.Position;
        float receiver = length(fromLight) / max(light.Range, 0.01);
        // Cube depth is stored normalised to the light range, so anything beyond it has no
        // occluder data. Comparing out there reports a false hit and paints the light's
        // range sphere onto distant geometry.
        if (receiver >= 1.0) return 1.0;
        float stored = veShadowCubes[NonUniformResourceIndex((uint)light.ShadowMapIdx)]
            .Sample(veShadowCubesSampler, normalize(fromLight)).r;
        float bias = max(0.18 * (1.0 - ndl) / max(light.Range, 1.0), 0.0002);
        return receiver - bias > stored ? 0.0 : 1.0;
    }
    float4 clip = mul(light.ShadowProj, mul(light.ShadowView, float4(worldPos, 1.0)));
    float3 p = clip.xyz / max(clip.w, 0.00001);
    p.xy = p.xy * 0.5 + 0.5;
    if (any(p < 0.0) || any(p > 1.0)) return 1.0;
    float bias = max(0.002 * (1.0 - ndl), 0.0005);
    float2 texel = float2(light.ShadowTexelSizeX, light.ShadowTexelSizeY);
    float blocked = 0.0;
    for (int y = -1; y <= 1; ++y)
        for (int x = -1; x <= 1; ++x)
            blocked += p.z - bias > veShadowMaps2D[NonUniformResourceIndex((uint)light.ShadowMapIdx)]
                .Sample(veShadowMaps2DSampler, p.xy + float2(x,y) * texel).r ? 1.0 : 0.0;
    return 1.0 - blocked / 9.0;
}

float4x4 VEForwardCsmMatrix(DirectionalCsmEntry entry, int cascade)
{
    if (cascade == 0) return entry.cascadeViewProj0;
    if (cascade == 1) return entry.cascadeViewProj1;
    if (cascade == 2) return entry.cascadeViewProj2;
    return entry.cascadeViewProj3;
}

int VEForwardCsmCascade(float viewDepth, DirectionalCsmEntry entry)
{
    int count = clamp(int(entry.info.z + 0.5), 1, 4);
    if (count <= 1 || viewDepth <= entry.splits.x) return 0;
    if (count <= 2 || viewDepth <= entry.splits.y) return 1;
    if (count <= 3 || viewDepth <= entry.splits.z) return 2;
    return 3;
}

float2 VEForwardCsmAtlasOffset(int cascade)
{
    return float2(float(cascade % 2), float(cascade / 2)) * 0.5;
}

float VEForwardDirectionalCsmShadow(
    float3 worldPos,
    float3 normal,
    float3 lightDirection,
    RTLight light)
{
    if (!VE_FORWARD_RECEIVE_SHADOWS
        || light.ShadowMapIdx < 0
        || light.ShadowMapIdx >= 16)
        return 1.0;

    DirectionalCsmEntry entry = directionalCsm[light.ShadowMapIdx];
    if (entry.info.w < 0.5)
        return 1.0;

    float cosTheta = saturate(dot(normal, lightDirection));
    float sinTheta = sqrt(max(1.0 - cosTheta * cosTheta, 0.0));
    float tanTheta = min(sinTheta / max(cosTheta, 0.001), 4.0);
    float2 cascadeTexel =
        float2(light.ShadowTexelSizeX, light.ShadowTexelSizeY) * 2.0;
    float normalOffset =
        max(cascadeTexel.x, cascadeTexel.y) * 2.5 * (1.0 + tanTheta * 0.5);
    float3 samplePos = worldPos + normal * normalOffset;

    float viewDepth =
        -mul(VE_FORWARD_VIEW, float4(samplePos, 1.0)).z;
    int cascade = VEForwardCsmCascade(viewDepth, entry);
    float4 lightSpace = mul(
        VEForwardCsmMatrix(entry, cascade),
        float4(samplePos, 1.0));
    float3 projected = lightSpace.xyz / max(lightSpace.w, 0.00001);
    projected.xy = projected.xy * 0.5 + 0.5;

    float2 tileMin = VEForwardCsmAtlasOffset(cascade);
    float2 tileMax = tileMin + entry.info.xy;
    float2 atlasUv = projected.xy * entry.info.xy + tileMin;
    if (atlasUv.x < tileMin.x || atlasUv.x > tileMax.x
        || atlasUv.y < tileMin.y || atlasUv.y > tileMax.y
        || projected.z < 0.0 || projected.z > 1.0)
        return 1.0;

    float slopeFactor = 1.0 - cosTheta;
    float bias = max(
        0.0012 * slopeFactor + 0.00035 * tanTheta,
        max(cascadeTexel.x, cascadeTexel.y) * 1.5);
    float blocked = 0.0;
    for (int y = -1; y <= 1; ++y)
    {
        for (int x = -1; x <= 1; ++x)
        {
            float2 sampleUv = clamp(
                atlasUv + float2(float(x), float(y)) * cascadeTexel,
                tileMin,
                tileMax);
            float depth = veShadowMaps2D[
                NonUniformResourceIndex((uint)light.ShadowMapIdx)]
                .Sample(veShadowMaps2DSampler, sampleUv).r;
            blocked += projected.z - bias > depth ? 1.0 : 0.0;
        }
    }
    return 1.0 - blocked / 9.0;
}

float VEForwardShadowVisibility(float3 worldPos, float3 normal, float3 lightDirection, RTLight light)
{
    if (!VE_FORWARD_RECEIVE_SHADOWS)
        return 1.0;
    if (light.Pad2 == 2)
        return VEForwardDirectionalCsmShadow(
            worldPos,
            normal,
            lightDirection,
            light);
    if (light.Pad2 != 0)
        return 1.0;
    return VEForwardTraditionalShadow(worldPos, normal, lightDirection, light);
}

#endif
