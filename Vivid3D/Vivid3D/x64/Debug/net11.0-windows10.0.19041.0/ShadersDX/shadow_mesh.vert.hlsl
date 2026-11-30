// Traditional-VB shadow depth pass (point cubes / spot / directional 2D maps).

cbuffer PushConstants : register(b0)
{
    column_major float4x4 uMVP      : packoffset(c0);
    column_major float4x4 uModel    : packoffset(c4);
    float3 lightPos                 : packoffset(c8);
    float  farPlane                 : packoffset(c8.w);
    int    lightType                : packoffset(c9.x);
    int    _pad0                    : packoffset(c9.y);
    int    _pad1                    : packoffset(c9.z);
    int    _pad2                    : packoffset(c9.w);
};

struct VSInput
{
    float3 Position : POSITION;
    uint   PackedNormal : NORMAL;
    float2 UV : TEXCOORD0;
    uint   PackedTangent : TANGENT;
    uint   PackedColor : COLOR;
    int4   BoneIndices : BLENDINDICES;
    float4 BoneWeights : BLENDWEIGHT;
};

struct VSOutput
{
    float4 Position : SV_Position;
    float3 WorldPos : TEXCOORD0;
};

VSOutput main(VSInput input)
{
    VSOutput o;
    float4 world = mul(uModel, float4(input.Position, 1.0));
    o.WorldPos = world.xyz;
    o.Position = mul(uMVP, float4(input.Position, 1.0));
    return o;
}
