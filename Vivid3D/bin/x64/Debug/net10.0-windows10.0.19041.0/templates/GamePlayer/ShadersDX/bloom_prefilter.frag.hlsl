// Ported from ShadersVK/bloom_prefilter.frag
// Half-res emissive capture: 2x2 max-downsample from full-res resolve output + soft threshold.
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
    int2 fullPx = outPx * 2;

    float3 c = float3(0.0, 0.0, 0.0);
    for (int dy = 0; dy < 2; ++dy)
    {
        for (int dx = 0; dx < 2; ++dx)
        {
            int2 sp = min(fullPx + int2(dx, dy), fullSize - int2(1, 1));
            c = max(c, uSrcTexture.Load(int3(sp, 0)).rgb);
        }
    }

    float l = max(c.r, max(c.g, c.b));
    float knee = 0.04;
    float amount = smoothstep(uThreshold - knee, uThreshold + knee, l);
    return float4(c * amount * uBoost, 1.0);
}
