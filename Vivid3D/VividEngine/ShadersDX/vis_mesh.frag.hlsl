// Vis buffer PS for traditional mesh VS (vis_mesh.vert.hlsl).
// Writes packed (instanceId+1, primitiveId) — same encoding as vis_buffer_simple.frag.

struct PSInput
{
    float4 position : SV_Position;
    nointerpolation uint vInstanceID : TEXCOORD0;
    float2 vUV : TEXCOORD1;
    uint primitiveID : SV_PrimitiveID;
};

uint2 main(PSInput input) : SV_Target0
{
    uint instIdx = input.vInstanceID & 0xFFFFFu;
    return uint2(instIdx + 1u, input.primitiveID);
}
