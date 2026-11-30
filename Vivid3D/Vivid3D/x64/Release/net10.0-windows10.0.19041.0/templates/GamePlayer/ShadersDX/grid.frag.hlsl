// Ported from ShadersVK/grid.frag

struct PSInput
{
    float4 position     : SV_Position;
    float4 vColor         : TEXCOORD0;
    float  vLinearDepth     : TEXCOORD1;
};

struct PSOutput
{
    float4 FragColor       : SV_Target0;
    float  OutLinearDepth   : SV_Target1;
};

PSOutput main(PSInput input)
{
    PSOutput o;
    o.FragColor = input.vColor;
    o.OutLinearDepth = input.vLinearDepth;
    return o;
}
