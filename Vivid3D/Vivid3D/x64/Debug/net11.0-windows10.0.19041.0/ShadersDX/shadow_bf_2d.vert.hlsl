// Ported from ShadersVK/shadow_bf_2d.vert
// Bindless per-vertex pull (see Common/Bindings.hlsli - LoadVertexBuffer()).

#include "Common/Bindings.hlsli"

cbuffer PushConstants : register(b0)
{
    column_major float4x4 model     : packoffset(c0);
    column_major float4x4 view       : packoffset(c4);
    column_major float4x4 proj        : packoffset(c8);
    float3   lightPos                  : packoffset(c12.x);
    float    farPlane                    : packoffset(c12.w);
    uint64_t vertexAddress                : packoffset(c13.x);
    int      albedoMapIdx                  : packoffset(c13.z);
    int      lightType                       : packoffset(c13.w);
    float4   albedoColor                      : packoffset(c14);
};

struct VSOutput
{
    float4 position   : SV_Position;
    float3 vWorldPos    : TEXCOORD0;
    float2 vUV            : TEXCOORD1;
};

VSOutput main(uint vertexID : SV_VertexID)
{
    VSOutput o;
    StructuredBuffer<VertexData> vBuf = LoadVertexBuffer(vertexAddress);
    float3 pos = vBuf[vertexID].pos;
    o.vUV = vBuf[vertexID].uv;

    float4 worldPos = mul(model, float4(pos, 1.0));
    o.vWorldPos = worldPos.xyz;
    // OpenTK uploads view/proj separately - use proj * view (same as shadow_bf.vert.hlsl / point cubemaps)
    o.position = mul(proj, mul(view, worldPos));
    return o;
}
