// Editor gizmo overlay — display-referred colors after tonemap (SDR UNORM).
// Do not write HDR + ACES or axis R/G/B wash out to pastel.

cbuffer PushConstants : register(b0)
{
    column_major float4x4 uMVP;
};

struct VSInput
{
    float3 aPos   : POSITION;
    float4 aColor : COLOR0;
};

struct VSOutput
{
    float4 position : SV_Position;
    float4 vColor   : TEXCOORD0;
};

VSOutput main(VSInput input)
{
    VSOutput o;
    o.vColor = input.aColor;
    o.position = mul(uMVP, float4(input.aPos, 1.0));
    return o;
}
