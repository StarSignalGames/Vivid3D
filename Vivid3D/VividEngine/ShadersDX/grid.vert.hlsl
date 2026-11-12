// Ported from ShadersVK/grid.vert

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
    float4 position     : SV_Position;
    float4 vColor        : TEXCOORD0;
    float  vLinearDepth    : TEXCOORD1;
};

VSOutput main(VSInput input)
{
    VSOutput o;
    o.vColor = input.aColor;
    o.position = mul(uMVP, float4(input.aPos, 1.0));
    o.vLinearDepth = o.position.w;
    return o;
}
