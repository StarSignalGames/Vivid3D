// Ported from ShadersVK/pbrbf.vert
// Push constant layout: GLSL std430 aligns `vec3 camPos` to 16 bytes (after the leading
// `int lightCount`), which HLSL's default "don't cross a 16-byte register" packing would
// NOT reproduce on its own (a float3 fits in the remaining 12 bytes of register 0) - so
// camPos is pinned explicitly with packoffset to match the Vulkan byte layout.

cbuffer PushConstants : register(b0)
{
    int      lightCount                  : packoffset(c0.x);
    float3   camPos                       : packoffset(c1.x);
    column_major float4x4 model             : packoffset(c2);
    column_major float4x4 view               : packoffset(c6);
    column_major float4x4 proj                : packoffset(c10);
};

struct VSInput
{
    float3 aPos          : POSITION;
    float3 aNormal        : NORMAL0;
    float2 aUV              : TEXCOORD0;
    float3 aTangent           : TANGENT0;
    float4 aColor                : COLOR0;
    int4   aBoneIndices             : BLENDINDICES0;
    float4 aBoneWeights                : BLENDWEIGHT0;
};

struct VSOutput
{
    float4 position      : SV_Position;
    float2 vTexCoords      : TEXCOORD0;
    float4 vColor            : TEXCOORD1;
    float3 vWorldPos            : TEXCOORD2;
    float3 vTBN_T                  : TEXCOORD3;
    float3 vTBN_B                    : TEXCOORD4;
    float3 vTBN_N                      : TEXCOORD5;
};

VSOutput main(VSInput input)
{
    VSOutput o;
    o.vTexCoords = input.aUV;
    o.vColor = input.aColor;
    float4 worldPos = mul(model, float4(input.aPos, 1.0));
    o.vWorldPos = worldPos.xyz;

    float3 normal = input.aNormal * 2.0 - 1.0;
    float3 tangent = input.aTangent * 2.0 - 1.0;

    float3 T = normalize(mul(model, float4(tangent, 0.0)).xyz);
    float3 N = normalize(mul(model, float4(normal, 0.0)).xyz);
    float3 B = cross(N, T);
    // mat3(T,B,N) columns in GLSL -> stored here as rows; reconstruct with
    // float3x3(vTBN_T, vTBN_B, vTBN_N) and use mul(v, TBN) in the pixel shader
    // (see Common/PortingNotes.hlsli section 2).
    o.vTBN_T = T;
    o.vTBN_B = B;
    o.vTBN_N = N;

    o.position = mul(proj, mul(view, worldPos));
    return o;
}
