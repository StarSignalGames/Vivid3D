// Ported from ShadersVK/gtao.comp
// Bindings:
//   t0/s0 - uDepth       (Vulkan binding 0, sampler2D)
//   t1/s1 - uNormal      (Vulkan binding 1, sampler2D)
//   u2    - uOutput      (Vulkan binding 2, r16f storage image, write-only)
//   b0    - PushConstants (push_constant GtaoConstants)
//
// Half-resolution, view-space GTAO. The deferred pass bilinearly upsamples this
// factor and combines it only with authored ambient/IBL occlusion.

Texture2D uDepth : register(t0);
SamplerState sDepth : register(s0);

Texture2D uNormal : register(t1);
SamplerState sNormal : register(s1);

RWTexture2D<float> uOutput : register(u2);

cbuffer PushConstants : register(b0)
{
    float4x4 invProjection;
    float2 fullResolution;
    float radius;
    float intensity;
    int quality;
};

float3 reconstructViewPosition(float2 uv, float depth)
{
    float2 ndc = uv * 2.0 - 1.0;
    ndc.y = -ndc.y;
    float4 position = mul(invProjection, float4(ndc, depth, 1.0));
    return position.xyz / max(position.w, 1e-5);
}

float interleavedGradientNoise(int2 pixel)
{
    return frac(52.9829189 * frac(dot(float2(pixel), float2(0.06711056, 0.00583715))));
}

[numthreads(8, 8, 1)]
void main(uint3 dispatchThreadID : SV_DispatchThreadID)
{
    int2 pixel = int2(dispatchThreadID.xy);
    uint outWidth, outHeight;
    uOutput.GetDimensions(outWidth, outHeight);
    int2 outputSize = int2(outWidth, outHeight);
    if (any(pixel >= outputSize))
        return;

    if (intensity <= 0.0)
    {
        uOutput[pixel] = 1.0;
        return;
    }

    float2 uv = (float2(pixel) + 0.5) / float2(outputSize);
    float depth = uDepth.SampleLevel(sDepth, uv, 0.0).r;
    if (depth >= 0.9999)
    {
        uOutput[pixel] = 1.0;
        return;
    }

    float3 position = reconstructViewPosition(uv, depth);
    float3 normal = normalize(uNormal.SampleLevel(sNormal, uv, 0.0).xyz * 2.0 - 1.0);
    int directions = quality == 0 ? 4 : (quality == 1 ? 6 : 8);
    int steps = quality == 0 ? 2 : (quality == 1 ? 3 : 4);
    float rotation = interleavedGradientNoise(pixel) * 6.2831853;
    float occlusion = 0.0;
    float samples = 0.0;

    // Project a world-space radius into pixels at the current view depth.
    float pixelRadius = clamp(radius / max(-position.z, 0.05) * fullResolution.y * 0.5, 2.0, 96.0);
    for (int d = 0; d < directions; ++d)
    {
        float angle = rotation + 6.2831853 * (float(d) / float(directions));
        float2 direction = float2(cos(angle), sin(angle));
        for (int s = 1; s <= steps; ++s)
        {
            float distancePixels = pixelRadius * (float(s) / float(steps));
            float2 sampleUv = uv + direction * distancePixels / fullResolution;
            if (any(sampleUv < 0.0) || any(sampleUv > 1.0))
                continue;

            float sampleDepth = uDepth.SampleLevel(sDepth, sampleUv, 0.0).r;
            if (sampleDepth >= 0.9999)
                continue;

            float3 samplePosition = reconstructViewPosition(sampleUv, sampleDepth);
            float3 horizonVector = samplePosition - position;
            float horizonLength = length(horizonVector);
            if (horizonLength < 1e-4 || horizonLength > radius)
                continue;

            float horizon = max(dot(normal, horizonVector / horizonLength), 0.0);
            float attenuation = 1.0 - horizonLength / radius;
            occlusion += horizon * attenuation;
            samples += 1.0;
        }
    }

    float ao = samples > 0.0 ? 1.0 - (occlusion / samples) * intensity * 2.0 : 1.0;
    uOutput[pixel] = clamp(ao, 0.0, 1.0);
}
