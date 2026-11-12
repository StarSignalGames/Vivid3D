// Ported from ShadersVK/ssr_depth_pyramid.comp
// Bindings:
//   t0/s0 - uInputDepth   (Vulkan binding 0, sampler2D)
//   u1    - uOutputDepth  (Vulkan binding 1, r32f storage image, write-only)
//   b0    - PushConstants (push_constant Constants)

Texture2D uInputDepth : register(t0);
SamplerState sInputDepth : register(s0);

RWTexture2D<float> uOutputDepth : register(u1);

cbuffer PushConstants : register(b0)
{
    float2 uInputSize;
};

[numthreads(16, 16, 1)]
void main(uint3 dispatchThreadID : SV_DispatchThreadID)
{
    int2 coords = int2(dispatchThreadID.xy);
    uint outWidth, outHeight;
    uOutputDepth.GetDimensions(outWidth, outHeight);
    int2 size = int2(outWidth, outHeight);
    if (coords.x >= size.x || coords.y >= size.y) return;

    float2 basePos = float2(coords.x * 2, coords.y * 2);

    float d1 = uInputDepth.SampleLevel(sInputDepth, (basePos + float2(0.5, 0.5)) / uInputSize, 0.0).r;
    float d2 = uInputDepth.SampleLevel(sInputDepth, (basePos + float2(1.5, 0.5)) / uInputSize, 0.0).r;
    float d3 = uInputDepth.SampleLevel(sInputDepth, (basePos + float2(0.5, 1.5)) / uInputSize, 0.0).r;
    float d4 = uInputDepth.SampleLevel(sInputDepth, (basePos + float2(1.5, 1.5)) / uInputSize, 0.0).r;

    float outDepth = min(min(d1, d2), min(d3, d4));
    uOutputDepth[coords] = outDepth;
}
