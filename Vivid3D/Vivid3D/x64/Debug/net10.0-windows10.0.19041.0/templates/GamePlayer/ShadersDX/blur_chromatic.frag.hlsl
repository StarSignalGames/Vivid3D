// Port of ShadersVK/blur_chromatic.frag — Draw2D blur (DX12 / DXIL)

Texture2D texture0 : register(t0);
SamplerState sampler0 : register(s0);

cbuffer PushConstants : register(b0)
{
    float4x4 _padProjection;
    float2 resolution;
    float radius;
    float amount;
};

struct PSInput
{
    float4 position : SV_Position;
    float2 TexCoord : TEXCOORD0;
    float4 Color : COLOR0;
};

float4 main(PSInput input) : SV_Target
{
    float2 texelSize = 1.0 / max(resolution, float2(1.0, 1.0));
    float chromOffset = amount * 0.015;
    float r = clamp(radius, 0.0, 40.0);

    if (r < 0.5)
        return texture0.Sample(sampler0, input.TexCoord) * input.Color;

    float stepPx = max(1.0, r / 14.0);
    float4 accum = float4(0.0, 0.0, 0.0, 0.0);
    float totalWeight = 0.0;
    float sigma = max(r * 0.45, 0.5);
    float invTwoSigmaSq = 1.0 / (2.0 * sigma * sigma);
    bool chroma = chromOffset > 1e-5;

    [loop]
    for (float y = -r; y <= r + 0.001; y += stepPx)
    {
        [loop]
        for (float x = -r; x <= r + 0.001; x += stepPx)
        {
            float distSq = x * x + y * y;
            if (distSq > r * r)
                continue;

            float w = exp(-distSq * invTwoSigmaSq);
            float2 uv = input.TexCoord + float2(x, y) * texelSize;

            float4 s;
            if (chroma)
            {
                float rr = texture0.Sample(sampler0, uv + float2(chromOffset, 0.0)).r;
                float gg = texture0.Sample(sampler0, uv).g;
                float bb = texture0.Sample(sampler0, uv - float2(chromOffset, 0.0)).b;
                float aa = texture0.Sample(sampler0, uv).a;
                s = float4(rr, gg, bb, aa);
            }
            else
            {
                s = texture0.Sample(sampler0, uv);
            }

            accum += float4(s.rgb * s.a, s.a) * w;
            totalWeight += w;
        }
    }

    if (totalWeight < 1e-5)
        return float4(0.0, 0.0, 0.0, 0.0);

    accum /= totalWeight;
    float outA = saturate(accum.a);
    float3 outRgb = outA > 1e-4 ? saturate(accum.rgb / outA) : float3(0.0, 0.0, 0.0);
    float luma = max(outRgb.r, max(outRgb.g, outRgb.b));
    outRgb = lerp(outRgb, float3(1.0, 1.0, 1.0), smoothstep(0.05, 0.4, luma));
    return float4(outRgb, outA) * input.Color;
}
