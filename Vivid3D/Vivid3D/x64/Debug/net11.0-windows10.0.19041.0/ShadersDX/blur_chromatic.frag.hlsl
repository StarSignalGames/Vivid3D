// Port of ShadersVK/blur_chromatic.frag — Draw2D blur (DX12 / DXIL)

Texture2D texture0 : register(t0);
SamplerState sampler0 : register(s0);

cbuffer PushConstants : register(b0)
{
    float4x4 _padProjection;
    float2 resolution;
    float radius;
    float amount;
    float2 quadSize;
    float cornerRadius;
    float _pad;
    float2 uvMin;
    float2 uvMax;
};

struct PSInput
{
    float4 position : SV_Position;
    float2 TexCoord : TEXCOORD0;
    float4 Color : COLOR0;
};

float roundedRectSDF(float2 p, float2 b, float r)
{
    float2 q = abs(p) - b + r;
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
}

float2 quadLocalUv(float2 texCoord)
{
    float2 span = max(uvMax - uvMin, float2(1e-5, 1e-5));
    return saturate((texCoord - uvMin) / span);
}

float4 applyCornerClip(float4 color, float2 texCoord)
{
    if (cornerRadius < 0.5 || quadSize.x < 1.0)
        return color;
    float2 local = quadLocalUv(texCoord);
    float2 p = (local - 0.5) * quadSize;
    float2 b = max(quadSize * 0.5 - 1.0, 0.0);
    float rr = min(cornerRadius, min(b.x, b.y));
    float d = roundedRectSDF(p, b, rr);
    color.a *= smoothstep(1.0, -1.0, d);
    clip(color.a - 0.001);
    return color;
}

float4 samplePremul(float2 uv, bool backdrop, bool chroma, float chromOffset)
{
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
    if (backdrop)
        s.a = 1.0;
    return float4(s.rgb * s.a, s.a);
}

float4 main(PSInput input) : SV_Target
{
    float2 texelSize = 1.0 / max(resolution, float2(1.0, 1.0));

    // Separable Gaussian. amount < -2.5 is the vertical pass, otherwise horizontal.
    // radius is sigma in source pixels. A tap whose UV leaves [uvMin, uvMax]
    // is not read. The center tap's weight is 1.0; an excluded tap adds nothing
    // to samples, so rgb / samples stays normalized inside the control.
    if (amount < -1.5)
    {
        float2 axis = amount < -2.5 ? float2(0.0, 1.0) : float2(1.0, 0.0);
        float sigma = max(radius, 0.75);
        float reach = sigma * 3.0;
        float stepPx = max(reach / 64.0, 1.0);
        float3 rgb = float3(0.0, 0.0, 0.0);
        float samples = 0.0;
        float weight = 0.0;
        [loop]
        for (int i = -64; i <= 64; i++)
        {
            float dist = float(i) * stepPx;
            if (abs(dist) > reach + 0.001)
                continue;
            float g = exp(-0.5 * dist * dist / (sigma * sigma));
            float2 suv = input.TexCoord + axis * dist * texelSize;
            if (suv.x < uvMin.x || suv.y < uvMin.y || suv.x > uvMax.x || suv.y > uvMax.y)
                continue;
            rgb += texture0.Sample(sampler0, suv).rgb * g;
            weight += g;
            samples += 1.0;
        }
        float3 outRgb = samples > 0.5 ? rgb / weight : float3(0.0, 0.0, 0.0);
        float4 covered = float4(outRgb * input.Color.rgb, samples > 0.5 ? 1.0 : 0.0);
        return applyCornerClip(covered, input.TexCoord);
    }

    bool backdrop = amount < 0.0;
    float chromOffset = backdrop ? 0.0 : amount * 0.015;
    float r = clamp(radius, 0.0, 40.0);
    bool chroma = chromOffset > 1e-5;

    if (r < 0.5)
        return applyCornerClip(texture0.Sample(sampler0, input.TexCoord) * input.Color, input.TexCoord);

    float stepPx = 1.0;
    int halfTaps = (int)clamp(ceil(r / stepPx), 1.0, 20.0);
    float sigma = max(r * 0.4, 0.75);
    float invTwoSigmaSq = 1.0 / (2.0 * sigma * sigma);

    float4 accum = float4(0.0, 0.0, 0.0, 0.0);
    float totalWeight = 0.0;

    [loop]
    for (int iy = -halfTaps; iy <= halfTaps; iy++)
    {
        [loop]
        for (int ix = -halfTaps; ix <= halfTaps; ix++)
        {
            float x = float(ix) * stepPx;
            float y = float(iy) * stepPx;
            float distSq = x * x + y * y;
            if (distSq > r * r)
                continue;

            float w = exp(-distSq * invTwoSigmaSq);
            float2 uv = saturate(input.TexCoord + float2(x, y) * texelSize);
            accum += samplePremul(uv, backdrop, chroma, chromOffset) * w;
            totalWeight += w;
        }
    }

    if (totalWeight < 1e-5)
        return float4(0.0, 0.0, 0.0, 0.0);

    accum /= totalWeight;
    float outA = backdrop ? 1.0 : saturate(accum.a);
    float3 outRgb = outA > 1e-4 ? saturate(accum.rgb / outA) : float3(0.0, 0.0, 0.0);
    if (!backdrop)
    {
        float luma = max(outRgb.r, max(outRgb.g, outRgb.b));
        outRgb = lerp(outRgb, float3(1.0, 1.0, 1.0), smoothstep(0.05, 0.4, luma));
    }
    return applyCornerClip(float4(outRgb, outA) * input.Color, input.TexCoord);
}
