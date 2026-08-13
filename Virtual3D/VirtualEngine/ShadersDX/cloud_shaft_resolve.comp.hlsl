// Ported from ShadersVK/cloud_shaft_resolve.comp
// Depth-aware upsample of the half-res shaft march buffer, additive into HDR.

RWTexture2D<float4> uHdr : register(u0);
Texture2D uShaft : register(t1);
SamplerState sShaft : register(s1);
Texture2D uDepth : register(t2);
SamplerState sDepth : register(s2);

cbuffer PushConstants : register(b0)
{
    float2 resolution;
    float nearPlane;
    float farPlane;
};

float depthW(float sampleZ, float pixelZ)
{
    if (pixelZ < 18.0 && sampleZ > 150.0)
        return 0.0;
    if (sampleZ < 18.0 && pixelZ > 150.0)
        return 0.0;
    float denom = max(max(pixelZ, sampleZ), 1.0);
    float rel = abs(sampleZ - pixelZ) / denom;
    if (rel > 0.45)
        return 0.0;
    return exp(-rel * 12.0);
}

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    int2 pixel = int2(id.xy);
    uint sw, sh;
    uHdr.GetDimensions(sw, sh);
    if (pixel.x >= (int)sw || pixel.y >= (int)sh)
        return;

    float2 uv = (float2(pixel) + 0.5) / resolution;
    float pixelZ = max(uDepth.SampleLevel(sDepth, uv, 0.0).r, nearPlane);

    uint texW, texH;
    uShaft.GetDimensions(texW, texH);
    float2 texel = 1.0 / float2(texW, texH);
    float3 shaft =
        uShaft.SampleLevel(sShaft, uv, 0.0).rgb * 0.40 +
        uShaft.SampleLevel(sShaft, uv + float2(texel.x, 0.0), 0.0).rgb * 0.15 +
        uShaft.SampleLevel(sShaft, uv - float2(texel.x, 0.0), 0.0).rgb * 0.15 +
        uShaft.SampleLevel(sShaft, uv + float2(0.0, texel.y), 0.0).rgb * 0.15 +
        uShaft.SampleLevel(sShaft, uv - float2(0.0, texel.y), 0.0).rgb * 0.15;

    // Depth-check center sample so bilinear upsample can't bleed shaft color
    // across a near-geometry silhouette edge (e.g. onto a character).
    float4 c = uShaft.SampleLevel(sShaft, uv, 0.0);
    float w = depthW(c.a, pixelZ);
    if (w < 0.2)
        return;
    shaft *= w;

    float L = dot(shaft, float3(0.2126, 0.7152, 0.0722));
    if (L > 0.55)
        shaft *= 0.55 / L;

    float4 hdr = uHdr[pixel];
    uHdr[pixel] = float4(hdr.rgb + shaft, hdr.a);
}
