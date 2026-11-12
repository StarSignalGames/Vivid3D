// Port of ShadersVK/default.vert — Draw2D UI vertex shader (DX12 / DXIL)

cbuffer PushConstants : register(b0)
{
    float4x4 projection;
};

struct VSInput
{
    float4 aPosition : POSITION;
    float2 aTexCoord : TEXCOORD0;
    float4 aColor : COLOR0;
};

struct VSOutput
{
    float4 position : SV_Position;
    float2 TexCoord : TEXCOORD0;
    float4 Color : COLOR0;
};

VSOutput main(VSInput input)
{
    VSOutput o;
    o.TexCoord = input.aTexCoord;
    o.Color = input.aColor;
    // mul(matrix, vector) == GLSL push.projection * aPosition (column-major)
    o.position = mul(projection, input.aPosition);
    return o;
}
