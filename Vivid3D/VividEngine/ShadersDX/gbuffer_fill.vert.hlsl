// GBuffer fill (vis-buffer style MRT) — traditional VB path for DX12 parity slice.
// Push constants must stay ≤ 256 bytes (D3D12 root constant limit).
// Compiled as vs_6_6 when bindless material maps are enabled.

cbuffer PushConstants : register(b0)
{
    float4x4 uMVP        : packoffset(c0);
    float4x4 uModelView  : packoffset(c4);
    float4x4 uNormalMV   : packoffset(c8);
    float3   uAlbedo     : packoffset(c12);
    float    uRoughness  : packoffset(c12.w);
    float    uMetallic   : packoffset(c13.x);
    float    uAO         : packoffset(c13.y);
    uint     uInstanceId : packoffset(c13.z);
    uint     uFlags      : packoffset(c13.w);
    int      uAlbedoMapIdx    : packoffset(c14.x);
    int      uNormalMapIdx    : packoffset(c14.y);
    int      uMetallicMapIdx  : packoffset(c14.z);
    int      uRoughnessMapIdx : packoffset(c14.w);
    int      uAOMapIdx        : packoffset(c15.x);
    int      uMaterialFlags   : packoffset(c15.y);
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
    float3 ViewNormal : TEXCOORD0;
    float3 ViewTangent : TEXCOORD1;
    float3 ViewPos : TEXCOORD2;
    float2 UV : TEXCOORD3;
    float4 Color : COLOR0;
    nointerpolation uint InstanceId : TEXCOORD4;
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
    o.Position = mul(uMVP, float4(input.Position, 1.0));
    o.ViewPos = mul(uModelView, float4(input.Position, 1.0)).xyz;
    // Use ModelView (offset 64) for normals — same as the normal matrix for uniform
    // scale, and survives any push truncation of NormalMV at offset 128. Epoch 21.
    float3x3 nMV = (float3x3)uModelView;
    o.ViewNormal = normalize(mul(nMV, UnpackNormal(input.PackedNormal)));
    o.ViewTangent = normalize(mul(nMV, UnpackNormal(input.PackedTangent)));
    o.UV = input.UV;
    o.Color = UnpackColor(input.PackedColor);
    o.InstanceId = uInstanceId;
    return o;
}
