// Simple lit mesh VS for DX12 deferred path — position + packed normal.
cbuffer PushConstants : register(b0)
{
    float4x4 uMVP;
    float4x4 uModel;
    float4x4 uNormalMatrix;
};

struct VSInput
{
    float3 Position : POSITION;
    uint PackedNormal : NORMAL;
    float2 UV : TEXCOORD0;
    uint PackedTangent : TANGENT;
    uint PackedColor : COLOR;
    int4 BoneIndices : BLENDINDICES;
    float4 BoneWeights : BLENDWEIGHT;
};

struct VSOutput
{
    float4 Position : SV_Position;
    float3 WorldPos : TEXCOORD0;
    float3 WorldNormal : TEXCOORD1;
    float2 UV : TEXCOORD2;
    float4 Color : COLOR0;
};

float3 UnpackNormal(uint packed)
{
    float x = ((packed & 1023u) / 1023.0) * 2.0 - 1.0;
    float y = (((packed >> 10) & 1023u) / 1023.0) * 2.0 - 1.0;
    float z = (((packed >> 20) & 1023u) / 1023.0) * 2.0 - 1.0;
    return normalize(float3(x, y, z));
}

float4 UnpackColor(uint packed)
{
    return float4(
        (packed & 255u) / 255.0,
        ((packed >> 8) & 255u) / 255.0,
        ((packed >> 16) & 255u) / 255.0,
        ((packed >> 24) & 255u) / 255.0);
}

VSOutput main(VSInput input)
{
    VSOutput o;
    float4 world = mul(uModel, float4(input.Position, 1.0));
    o.WorldPos = world.xyz;
    o.WorldNormal = normalize(mul((float3x3)uNormalMatrix, UnpackNormal(input.PackedNormal)));
    o.UV = input.UV;
    o.Color = UnpackColor(input.PackedColor);
    o.Position = mul(uMVP, float4(input.Position, 1.0));
    return o;
}
