// Ported from ShadersVK/bloom_composite.frag
// Additive bloom onto an already-loaded scene color (LoadOp.Load + One+One blend).
// Bindings:
//   t0/s0 (space0) - uBloomTexture (binding 0)
//   b0             - PushConstants (push_constant Push)

Texture2D uBloomTexture : register(t0, space0);
SamplerState uBloomTexture_s : register(s0, space0);

cbuffer PushConstants : register(b0)
{
    float2 uResolution;
    float  uIntensity;
    float  uPad0;
};

struct PSInput
{
    float4 position : SV_Position;
    float2 vTexCoord : TEXCOORD0;
};

float4 main(PSInput input) : SV_Target0
{
    float2 uv = (input.position.xy + 0.5) / max(uResolution, float2(1.0, 1.0));
    float3 bloom = uBloomTexture.Sample(uBloomTexture_s, uv).rgb;
    return float4(bloom * uIntensity, 1.0);
}
