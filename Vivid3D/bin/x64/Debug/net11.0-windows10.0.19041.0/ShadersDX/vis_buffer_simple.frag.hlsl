// Bindless vis-buffer PS without texture array (material alpha from MaterialData only).
#include "Common/Bindings.hlsli"

StructuredBuffer<InstanceData> instances : register(t3, space0);
StructuredBuffer<MaterialData> materials : register(t4, space0);

struct PSInput
{
    float4 position : SV_Position;
    nointerpolation uint vInstanceID : TEXCOORD0;
    float2 vUV : TEXCOORD1;
    uint primitiveID : SV_PrimitiveID;
};

uint2 main(PSInput input) : SV_Target0
{
    uint instIdx = input.vInstanceID & 0xFFFFFu;
    InstanceData instance = instances[instIdx];
    MaterialData mat = materials[instance.materialIndex];

    float alpha = mat.albedoColor.a;
    bool isSkeletal = (instance.flags & 1u) != 0u;
    if (!isSkeletal && alpha < 0.5)
        discard;

    return uint2(instIdx + 1u, input.primitiveID);
}
