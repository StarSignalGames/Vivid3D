// Ported from ShadersVK/shadow_bf.frag
// Bindings:
//   t0/s0 (space0) - uTextures[] (unbounded bindless Texture2D array, binding 0)
//   b0             - PushConstants (same push_constant Constants block as shadow_bf.vert.hlsl)

Texture2D uTextures[] : register(t0, space0);
SamplerState uTextures_s : register(s0, space0);

cbuffer PushConstants : register(b0)
{
    column_major float4x4 model             : packoffset(c0);
    column_major float4x4 view               : packoffset(c4);
    column_major float4x4 proj                : packoffset(c8);
    float3   lightPos                          : packoffset(c12.x);
    float    farPlane                            : packoffset(c12.w);
    uint64_t vertexAddress                        : packoffset(c13.x);
    int      albedoMapIdx                          : packoffset(c13.z);
    int      lightType                               : packoffset(c13.w);
    float4   albedoColor                              : packoffset(c14);
    int      vsmTilePass                                : packoffset(c15.x);
    uint     vsmVirtTileXY                                : packoffset(c15.y);
    uint     vsmVirtualParams                              : packoffset(c15.z);
};

struct PSInput
{
    float4 position   : SV_Position;
    float3 vWorldPos    : TEXCOORD0;
    float2 vUV            : TEXCOORD1;
};

float main(PSInput input) : SV_Depth
{
    float alpha = albedoColor.a;
    if (albedoMapIdx >= 0)
    {
        alpha *= uTextures[NonUniformResourceIndex((uint) albedoMapIdx)].Sample(uTextures_s, input.vUV).a;
    }

    // Skeletal shadow casters often fail alpha cutout (bad/placeholder albedo alpha).
    // Depth-only pass - skip cutout so animated meshes cast shadows.
    // if (alpha < 0.1) discard;

    if (lightType == 0)
    {
        float distance = length(input.vWorldPos - lightPos);
        float normalized = distance / farPlane;
        return min(normalized, 1.0);
    }
    else
    {
        float4 clip = mul(proj, mul(view, float4(input.vWorldPos, 1.0)));
        return clip.z / max(clip.w, 0.00001);
    }
}
