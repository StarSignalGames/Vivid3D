// Ported from ShadersVK/ssr_composite.comp
// Bindings:
//   t0/s0 - uMainColorMap      (Vulkan binding 0, sampler2D)
//   t1/s1 - uBlurredReflection (Vulkan binding 1, sampler2D)
//   u2    - uCompositeOutput   (Vulkan binding 2, rgba16f storage image, write-only)

Texture2D uMainColorMap : register(t0);
SamplerState sMainColorMap : register(s0);

Texture2D uBlurredReflection : register(t1);
SamplerState sBlurredReflection : register(s1);

RWTexture2D<float4> uCompositeOutput : register(u2);

[numthreads(16, 16, 1)]
void main(uint3 dispatchThreadID : SV_DispatchThreadID)
{
    int2 coords = int2(dispatchThreadID.xy);
    uint outWidth, outHeight;
    uCompositeOutput.GetDimensions(outWidth, outHeight);
    int2 size = int2(outWidth, outHeight);
    if (coords.x >= size.x || coords.y >= size.y) return;

    float2 uv = (float2(coords) + 0.5) / float2(size);

    float3 base = uMainColorMap.SampleLevel(sMainColorMap, uv, 0.0).rgb;
    float3 refl = uBlurredReflection.SampleLevel(sBlurredReflection, uv, 0.0).rgb;

    uCompositeOutput[coords] = float4(base + refl, 1.0);
}
