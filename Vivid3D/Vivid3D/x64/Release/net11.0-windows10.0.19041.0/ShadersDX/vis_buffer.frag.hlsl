// Ported from ShadersVK/vis_buffer.frag
//
// Bindings:
//   t3 (space0) - InstanceDataBuffer (StructuredBuffer<InstanceData>, binding 3)
//   t4 (space0) - MaterialBuffer      (StructuredBuffer<MaterialData>, binding 4)
//   t0/s0 (space1) - uTextures[1024]  (bindless Texture2D array, binding 0)

#include "Common/Bindings.hlsli"

StructuredBuffer<InstanceData> instances : register(t3, space0);
StructuredBuffer<MaterialData> materials : register(t4, space0);

Texture2D uTextures[1024] : register(t0, space1);
SamplerState uTextures_s : register(s0, space1);

struct PSInput
{
    float4 position   : SV_Position;
    nointerpolation uint vInstanceID : TEXCOORD0;
    float2 vUV                 : TEXCOORD1;
    uint   primitiveID         : SV_PrimitiveID;
};

uint2 main(PSInput input) : SV_Target0
{
    uint instIdx = input.vInstanceID & 0xFFFFFu;
    InstanceData instance = instances[instIdx];
    MaterialData mat = materials[instance.materialIndex];

    float alpha = mat.albedoColor.a;
    if (mat.albedoMapIdx >= 0)
    {
        uint texIdx = NonUniformResourceIndex((uint) mat.albedoMapIdx);
        alpha *= uTextures[texIdx].Sample(uTextures_s, input.vUV).a;

        uint texWidth, texHeight;
        uTextures[texIdx].GetDimensions(texWidth, texHeight);
        float2 texSize = float2(texWidth, texHeight);
        float2 dx = ddx(input.vUV) * texSize;
        float2 dy = ddy(input.vUV) * texSize;
        float maxD = max(dot(dx, dx), dot(dy, dy));
        float lod = max(0.0, 0.5 * log2(maxD));
        alpha = clamp(alpha * (1.0 + lod * 0.75), 0.0, 1.0);
    }

    // Skip alpha cutout for skeletal meshes - skinned UVs/materials often fail the
    // visibility alpha test (e.g. placeholder 16x16 textures), which drops all geometry.
    bool isSkeletal = (instance.flags & 1u) != 0u;
    if (!isSkeletal && alpha < 0.5)
        discard;

    return uint2(instIdx + 1u, input.primitiveID);
}
