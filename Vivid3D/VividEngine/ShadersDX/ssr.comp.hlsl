// Ported from ShadersVK/ssr.comp
// Bindings:
//   t0/s0 - uMainColorMap    (Vulkan binding 0, sampler2D)
//   t1/s1 - uDepthMap        (Vulkan binding 1, sampler2D)
//   t2/s2 - uNormalMap       (Vulkan binding 2, sampler2D) RGB: view-space Normal (*0.5+0.5), A: Metallic
//   t3/s3 - uAlbedoRoughMap  (Vulkan binding 3, sampler2D) RGB: Albedo, A: Roughness
//   t4/s4 - uDepthPyramid    (Vulkan binding 4, sampler2D) (unused for now - was Hi-Z)
//   u5    - uSsrOutput       (Vulkan binding 5, rgba16f storage image, write-only)
//   b0    - PushConstants    (push_constant Constants)

Texture2D uMainColorMap : register(t0);
SamplerState sMainColorMap : register(s0);

Texture2D uDepthMap : register(t1);
SamplerState sDepthMap : register(s1);

Texture2D uNormalMap : register(t2);
SamplerState sNormalMap : register(s2);

Texture2D uAlbedoRoughMap : register(t3);
SamplerState sAlbedoRoughMap : register(s3);

Texture2D uDepthPyramid : register(t4);
SamplerState sDepthPyramid : register(s4);

RWTexture2D<float4> uSsrOutput : register(u5);

cbuffer PushConstants : register(b0)
{
    float4x4 uProjection;
    float4x4 uInvProjection;
    float4x4 uView;
    float uIntensity;
    int uMaxSteps;
    float uStepSize;
    float uThickness;
};

// Reconstruct view-space position from UV and [0,1] hardware depth.
// Matches vis_resolve.frag: flip Y after uv->snc so projection math is consistent.
float3 GetViewPos(float2 uv, float depth)
{
    float2 snc = uv * 2.0 - 1.0;
    snc.y = -snc.y;
    float4 clip = float4(snc, depth, 1.0);
    float4 vpos = mul(uInvProjection, clip);
    return vpos.xyz / vpos.w;
}

// Project a view-space point back to screen UV.
float2 ViewToUV(float3 vp)
{
    float4 clip = mul(uProjection, float4(vp, 1.0));
    // clip.xy / clip.w is Y-up NDC; flip Y back to screen UV (Y-down)
    return (float2(clip.x, -clip.y) / clip.w) * 0.5 + 0.5;
}

float FresnelSchlick(float cosTheta, float F0)
{
    return F0 + (1.0 - F0) * pow(max(1.0 - cosTheta, 0.0), 5.0);
}

float2 BinarySearch(float3 rayDir, inout float3 currentPos, out float hitAlpha)
{
    for (int i = 0; i < 8; i++)
    {
        float2 uv = ViewToUV(currentPos);

        float sampledDepth = uDepthMap.SampleLevel(sDepthMap, uv, 0.0).r;
        float3 sampledViewPos = GetViewPos(uv, sampledDepth);
        float depthDiff = currentPos.z - sampledViewPos.z;

        if (depthDiff < 0.0)
        {
            currentPos -= rayDir;
        }
        rayDir *= 0.5;
        currentPos += rayDir;
    }

    float2 uv = ViewToUV(currentPos);
    float sampledDepth = uDepthMap.SampleLevel(sDepthMap, uv, 0.0).r;
    float3 sampledViewPos = GetViewPos(uv, sampledDepth);
    float depthDiff = currentPos.z - sampledViewPos.z;
    hitAlpha = (depthDiff < 0.0 && depthDiff > -uThickness) ? 1.0 : 0.0;

    return uv;
}

static const int MAX_MIP_LEVEL = 5;

[numthreads(16, 16, 1)]
void main(uint3 dispatchThreadID : SV_DispatchThreadID)
{
    int2 coords = int2(dispatchThreadID.xy);
    uint outWidth, outHeight;
    uSsrOutput.GetDimensions(outWidth, outHeight);
    int2 size = int2(outWidth, outHeight);
    if (coords.x >= size.x || coords.y >= size.y) return;

    float2 uv = (float2(coords) + 0.5) / float2(size);

    float roughness = uAlbedoRoughMap.SampleLevel(sAlbedoRoughMap, uv, 0.0).a;
    // Normal alpha: metallic, or -1.0 for skeletal (no IBL) -> clamp to [0,1]
    float metallic = clamp(uNormalMap.SampleLevel(sNormalMap, uv, 0.0).a, 0.0, 1.0);

    // Only compute SSR for surfaces that have some metalness or low roughness
    if (metallic < 0.01 && roughness > 0.95)
    {
        uSsrOutput[coords] = float4(0.0, 0.0, 0.0, 0.0);
        return;
    }

    float depth = uDepthMap.SampleLevel(sDepthMap, uv, 0.0).r;
    // Skip sky / cleared pixels
    if (depth >= 0.9999)
    {
        uSsrOutput[coords] = float4(0.0, 0.0, 0.0, 0.0);
        return;
    }

    float3 viewPos = GetViewPos(uv, depth);

    // Normal is stored as view-space, encoded N*0.5+0.5 - decode only, NO uView multiply
    float3 viewNormal = normalize(uNormalMap.SampleLevel(sNormalMap, uv, 0.0).rgb * 2.0 - 1.0);

    float3 viewDir = normalize(viewPos);
    float3 reflectDir = normalize(reflect(viewDir, viewNormal));

    float3 currentPos = viewPos;
    float stepSize = uStepSize;
    int currentMip = 0;
    float3 reflectionColor = float3(0.0, 0.0, 0.0);
    float hitAlpha = 0.0;

    for (int i = 0; i < uMaxSteps; i++)
    {
        currentPos += reflectDir * (stepSize * (1.0 + float(currentMip)));

        float2 uvS = ViewToUV(currentPos);

        if (uvS.x < 0.0 || uvS.x > 1.0 || uvS.y < 0.0 || uvS.y > 1.0) break;

        // Sample Hi-Z depth
        float minDepth = uDepthPyramid.SampleLevel(sDepthPyramid, uvS, float(currentMip)).r;
        float3 minViewPos = GetViewPos(uvS, minDepth);
        float depthDiff = currentPos.z - minViewPos.z;

        if (depthDiff < 0.0)
        {
            if (currentMip == 0)
            {
                float refineAlpha = 0.0;
                float2 refinedUV = BinarySearch(reflectDir * stepSize, currentPos, refineAlpha);
                if (refineAlpha > 0.0)
                {
                    float lod = roughness * 8.0;
                    reflectionColor = clamp(uMainColorMap.SampleLevel(sMainColorMap, refinedUV, lod).rgb, float3(0.0, 0.0, 0.0), float3(10.0, 10.0, 10.0));

                    float2 dCoords = smoothstep(0.2, 0.6, abs(float2(0.5, 0.5) - refinedUV));
                    float screenFade = clamp(1.0 - (dCoords.x + dCoords.y), 0.0, 1.0);
                    float distFade = 1.0 - clamp(length(currentPos - viewPos) / 20.0, 0.0, 1.0);
                    float fresnel = FresnelSchlick(dot(-viewDir, viewNormal), 0.04);
                    float scattering = lerp(1.0, 0.4, roughness);

                    hitAlpha = screenFade * distFade * max(metallic, fresnel) * scattering;
                }
                break;
            }
            else
            {
                currentPos -= reflectDir * (stepSize * (1.0 + float(currentMip)));
                currentMip--;
            }
        }
        else
        {
            if (currentMip < MAX_MIP_LEVEL) currentMip++;
        }
    }

    uSsrOutput[coords] = float4(reflectionColor * hitAlpha * uIntensity, hitAlpha);
}
