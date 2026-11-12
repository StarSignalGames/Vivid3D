// Port of ShadersVK/glitch.frag — Draw2D digital glitch (DX12 / DXIL)

Texture2D texture0 : register(t0);
SamplerState sampler0 : register(s0);

cbuffer PushConstants : register(b0)
{
    float4x4 _padProjection;
    float2 resolution;
    float intensity;
    float time;
    float rgbSplit;
    float bandCount;
    float blockPx;
    float decode;
};

struct PSInput
{
    float4 position : SV_Position;
    float2 TexCoord : TEXCOORD0;
    float4 Color : COLOR0;
};

float hash12(float2 p)
{
    float3 p3 = frac(float3(p.xyx) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return frac((p3.x + p3.y) * p3.z);
}

float decodeGate(float2 uv, float dec)
{
    if (dec >= 0.999)
        return 1.0;
    if (dec < 0.001)
        return 0.0;

    float blk = max(blockPx, 8.0);
    float2 blockId = floor(uv * resolution / blk);
    float reveal = hash12(blockId + float2(3.17, 8.91));
    float bands = max(bandCount, 8.0);
    float bandOrder = (floor(uv.y * bands) + 0.5) / bands;
    float order = lerp(reveal, bandOrder, 0.4);
    return smoothstep(order - 0.06, order + 0.04, dec);
}

float4 main(PSInput input) : SV_Target
{
    float2 uv = input.TexCoord;
    float dec = saturate(decode);
    float i = saturate(intensity);
    float assemble = 1.0 - dec;
    float work = max(i, assemble * 0.5);
    float gate = decodeGate(uv, dec);
    clip(gate - 0.001);

    if (work < 0.001)
    {
        float4 c = texture0.Sample(sampler0, uv) * input.Color;
        c.a *= gate;
        return c;
    }

    float2 texel = 1.0 / max(resolution, 1.0);
    float t = floor(time * 18.0);

    float2 shake = float2(
        hash12(float2(t, 1.7)) - 0.5,
        hash12(float2(t, 3.1)) - 0.5) * 2.0 * lerp(1.0, 3.0, work) * texel;
    uv += shake;

    float bands = max(bandCount, 8.0);
    float band = floor(uv.y * bands);
    float bandHash = hash12(float2(band, t));
    float tearThresh = 1.0 - lerp(0.07, 0.18, work);
    float torn = step(tearThresh, bandHash);
    float jumpPx = floor((bandHash - 0.5) * lerp(12.0, 40.0, work)) * 4.0;
    uv.x += torn * jumpPx * texel.x;

    float blk = max(blockPx, 8.0);
    float2 blockId = floor(uv * resolution / blk);
    float blockHash = hash12(blockId + float2(t * 0.17, 9.2));
    float nBlocks = max((resolution.x / blk) * (resolution.y / blk), 1.0);
    float remapChance = saturate(lerp(2.0, 8.0, work) / nBlocks);
    remapChance = min(remapChance, 0.05);
    float remapped = step(1.0 - remapChance, blockHash);
    float2 neighbor = float2(
        floor((hash12(blockId + float2(t, 2.3)) - 0.5) * 3.0),
        floor((hash12(blockId + float2(t, 4.7)) - 0.5) * 3.0));
    uv += remapped * neighbor * blk * texel;

    uv = clamp(uv, texel, 1.0 - texel);

    float splitPx = max(rgbSplit, 0.0) * lerp(0.5, 1.0, work) * (1.0 + torn * 1.5);
    float2 split = float2(splitPx * texel.x, 0.0);
    float4 mid = texture0.Sample(sampler0, uv);
    float r = texture0.Sample(sampler0, uv + split).r;
    float b = texture0.Sample(sampler0, uv - split).b;
    float3 col = float3(r, mid.g, b);

    float worst = remapped * step(0.5, frac(blockHash * 7.13));
    col = lerp(col, col.gbr, worst);

    return float4(col, mid.a * gate) * input.Color;
}
