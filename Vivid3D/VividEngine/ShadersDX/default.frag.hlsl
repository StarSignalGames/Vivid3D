// Port of ShadersVK/default.frag — Draw2D UI textured tint (DX12 / DXIL)

Texture2D texture0 : register(t0);
SamplerState sampler0 : register(s0);

struct PSInput
{
    float4 position : SV_Position;
    float2 TexCoord : TEXCOORD0;
    float4 Color : COLOR0;
};

float4 main(PSInput input) : SV_Target
{
    return texture0.Sample(sampler0, input.TexCoord) * input.Color;
}
