// Traditional VB vis pass (DX12) — same transform path as gbuffer_fill.vert.
// Bindless vertex-pull + instance-rate aModel was collapsing the scene to a center blob;
// MVP = model*view*proj with IA vertex buffers matches the known-good GBuffer path.

cbuffer PushConstants : register(b0)
{
    float4x4 uMVP;
    uint uInstanceId;
    uint _pad0;
    uint _pad1;
    uint _pad2;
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
    float4 position : SV_Position;
    nointerpolation uint vInstanceID : TEXCOORD0;
    float2 vUV : TEXCOORD1;
};

VSOutput main(VSInput input)
{
    VSOutput o;
    o.position = mul(uMVP, float4(input.Position, 1.0));
    o.vInstanceID = uInstanceId;
    o.vUV = input.UV;
    return o;
}
