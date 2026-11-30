// Ported from ShadersVK/ssr_blur.comp
// Bindings:
//   t0/s0 - uSsrMap          (Vulkan binding 0, sampler2D) Isolated reflection
//   t1/s1 - uDepthMap        (Vulkan binding 1, sampler2D) Scene Depth
//   t2/s2 - uNormalMap       (Vulkan binding 2, sampler2D) World Normals
//   t3/s3 - uAlbedoRoughMap  (Vulkan binding 3, sampler2D) RGB: Albedo, A: Roughness
//   u4    - uBlurOutput      (Vulkan binding 4, rgba16f storage image, write-only)
//   b0    - PushConstants    (push_constant Constants)

Texture2D uSsrMap : register(t0);
SamplerState sSsrMap : register(s0);

Texture2D uDepthMap : register(t1);
SamplerState sDepthMap : register(s1);

Texture2D uNormalMap : register(t2);
SamplerState sNormalMap : register(s2);

Texture2D uAlbedoRoughMap : register(t3);
SamplerState sAlbedoRoughMap : register(s3);

RWTexture2D<float4> uBlurOutput : register(u4);

cbuffer PushConstants : register(b0)
{
    float2 uTexelSize;
    float uRadius;
};

static const float DEPTH_THRESHOLD = 0.05;

[numthreads(16, 16, 1)]
void main(uint3 dispatchThreadID : SV_DispatchThreadID)
{
    int2 coords = int2(dispatchThreadID.xy);
    uint outWidth, outHeight;
    uBlurOutput.GetDimensions(outWidth, outHeight);
    int2 size = int2(outWidth, outHeight);
    if (coords.x >= size.x || coords.y >= size.y) return;

    float2 uv = (float2(coords) + 0.5) / float2(size);

    float centerRoughness = uAlbedoRoughMap.SampleLevel(sAlbedoRoughMap, uv, 0.0).a;

    if (centerRoughness < 0.05)
    {
        uBlurOutput[coords] = uSsrMap.SampleLevel(sSsrMap, uv, 0.0);
        return;
    }

    float3 centerNormal = uNormalMap.SampleLevel(sNormalMap, uv, 0.0).rgb * 2.0 - 1.0;
    float centerDepth = uDepthMap.SampleLevel(sDepthMap, uv, 0.0).r;

    float4 result = float4(0.0, 0.0, 0.0, 0.0);
    float totalWeight = 0.0;

    float blurRadius = uRadius * centerRoughness;

    for (int x = -2; x <= 2; x++)
    {
        for (int y = -2; y <= 2; y++)
        {
            float2 offset = float2(x, y) * uTexelSize * blurRadius;
            float2 sampleCoord = uv + offset;

            float4 sampleColor = uSsrMap.SampleLevel(sSsrMap, sampleCoord, 0.0);
            float3 sampleNormal = uNormalMap.SampleLevel(sNormalMap, sampleCoord, 0.0).rgb * 2.0 - 1.0;
            float sampleDepth = uDepthMap.SampleLevel(sDepthMap, sampleCoord, 0.0).r;

            float depthWeight = 1.0 - clamp(abs(centerDepth - sampleDepth) / DEPTH_THRESHOLD, 0.0, 1.0);
            float normalWeight = clamp(dot(centerNormal, sampleNormal), 0.0, 1.0);
            normalWeight = pow(normalWeight, 16.0);

            float weight = depthWeight * normalWeight;

            result += sampleColor * weight;
            totalWeight += weight;
        }
    }

    uBlurOutput[coords] = result / max(totalWeight, 0.001);
}
