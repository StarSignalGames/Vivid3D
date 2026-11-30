// Editor gizmo overlay — after ACES into SDR UNORM (display-referred axis RGB).

struct PSInput
{
    float4 position : SV_Position;
    float4 vColor   : TEXCOORD0;
};

float4 main(PSInput input) : SV_Target0
{
    return input.vColor;
}
