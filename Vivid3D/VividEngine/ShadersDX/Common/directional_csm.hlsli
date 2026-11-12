// Ported from ShadersVK/directional_csm.glsl
// Cascaded shadow map entry buffer for directional lights (Vulkan set 2, binding 7).

#ifndef VE_DIRECTIONAL_CSM_HLSLI
#define VE_DIRECTIONAL_CSM_HLSLI

struct DirectionalCsmEntry
{
    float4x4 cascadeViewProj0;
    float4x4 cascadeViewProj1;
    float4x4 cascadeViewProj2;
    float4x4 cascadeViewProj3;
    float4   splits;
    float4   info;
};

StructuredBuffer<DirectionalCsmEntry> directionalCsm : register(t7, space2);

#endif // VE_DIRECTIONAL_CSM_HLSLI
