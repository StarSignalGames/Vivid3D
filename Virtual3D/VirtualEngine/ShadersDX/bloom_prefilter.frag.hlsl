// Ported from ShadersVK/bloom_prefilter.frag
// Full-res emissive capture: bloom mip0 matches RenderColor.
// Soft threshold + mild HDR overdrive.
// Bindings:
//   t0/s0 (space0) - uSrcTexture (binding 0)
//   b0             - PushConstants (push_constant Push)

Texture2D uSrcTexture : register(t0, space0);
SamplerState uSrcTexture_s : register(s0, space0);

cbuffer PushConstants : register(b0)
{
    float2 uSrcFullResolution;
    float  uBoost;
    float  uThreshold;
};

struct PSInput
{
    float4 position : SV_Position;
    float2 vTexCoord : TEXCOORD0;
};

float4 main(PSInput input) : SV_Target0
{
    int2 outPx = int2(input.position.xy);
    int2 fullSize = max(int2(uSrcFullResolution), int2(1, 1));
    int2 sp = clamp(outPx, int2(0, 0), fullSize - int2(1, 1));
    float3 c = uSrcTexture.Load(int3(sp, 0)).rgb;

    float l = max(c.r, max(c.g, c.b));
    float knee = 0.06;
    float amount = smoothstep(uThreshold, uThreshold + knee, l);
    float overdrive = 1.0 + log2(1.0 + max(l - 1.0, 0.0)) * 0.85;
    float3 bloom = c * amount * uBoost * overdrive;
    return float4(min(bloom, float3(8000.0, 8000.0, 8000.0)), 1.0);
}
