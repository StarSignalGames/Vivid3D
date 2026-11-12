// Ported from ShadersVK/lighting_upsample.frag
// Bindings:
//   t0/s0 (space0) - uHalfLit    (binding 0)
//   t1/s1 (space0) - uFullDepth   (binding 1)
//   t2/s2 (space0) - uFullNormal    (binding 2)
//   b0             - PushConstants (push_constant Constants)

Texture2D uHalfLit : register(t0, space0);
SamplerState uHalfLit_s : register(s0, space0);
Texture2D uFullDepth : register(t1, space0);
SamplerState uFullDepth_s : register(s1, space0);
Texture2D uFullNormal : register(t2, space0);
SamplerState uFullNormal_s : register(s2, space0);

cbuffer PushConstants : register(b0)
{
    float2 uFullResolution;
    float2 uHalfResolution;
};

struct PSInput
{
    float4 position : SV_Position;
};

float4 main(PSInput input) : SV_Target0
{
    float2 uv = (input.position.xy + 0.5) / uFullResolution;
    return float4(uHalfLit.Sample(uHalfLit_s, uv).rgb, 1.0);
}
