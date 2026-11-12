// Ported from ShadersVK/cinematic_ssr.comp
// Bindings:
//   t0/s0 - uMainColorMap    (Vulkan binding 0, sampler2D)
//   t1/s1 - uDepthMap        (Vulkan binding 1, sampler2D)
//   t2/s2 - uNormalMap       (Vulkan binding 2, sampler2D)
//   t3/s3 - uAlbedoRoughMap  (Vulkan binding 3, sampler2D)
//   u4    - uSsrOutput       (Vulkan binding 4, rgba16f storage image, write-only)
//   t5/s5 - uSkybox          (samplerCube)
//   t6/s6 - uTransmittance   (PBR sky LUT)
//   t7/s7 - uMultiScatter    (PBR sky LUT)
//   b0    - PushConstants    (push_constant SSRConstants, 256 bytes)
//
// Primary SSR pass used by World/CinematicSSR.cs. Linear screen-space march with
// coarse crossing detection followed by an 8-step ping-pong binary search refine.
// Misses / sky-depth samples fall back to the active environment (cubemap or PBR).

#include "Common/atmosphere_common.hlsli"

Texture2D uMainColorMap : register(t0);
SamplerState sMainColorMap : register(s0);

Texture2D uDepthMap : register(t1);
SamplerState sDepthMap : register(s1);

Texture2D uNormalMap : register(t2);
SamplerState sNormalMap : register(s2);

Texture2D uAlbedoRoughMap : register(t3);
SamplerState sAlbedoRoughMap : register(s3);

RWTexture2D<float4> uSsrOutput : register(u4);

TextureCube uSkybox : register(t5);
SamplerState sSkybox : register(s5);

Texture2D uTransmittance : register(t6);
SamplerState sTransmittance : register(s6);

Texture2D uMultiScatter : register(t7);
SamplerState sMultiScatter : register(s7);

cbuffer PushConstants : register(b0)
{
    float4x4 uProjection;
    float4x4 uInvProjection;
    float4x4 uView;
    float uIntensity;
    int uMaxSteps;
    float uThickness;
    float uResolutionScale;
    int uDebugMode;
    int uEnvironmentMode;
    float uNightFactor;
    float uSunDiscIntensity;
    float4 uSunDir;
    float4 uEnvironmentColor;
};

float3 GetViewPos(float2 uv, float depth)
{
    float2 snc = uv * 2.0 - 1.0;
    snc.y = -snc.y; // Flip Y to match OpenGL view space
    float4 clip = float4(snc, depth, 1.0);
    float4 vpos = mul(uInvProjection, clip);
    return vpos.xyz / vpos.w;
}

float3 ViewToScreen(float3 vp)
{
    float4 clip = mul(uProjection, float4(vp, 1.0));
    float2 ndc = clip.xy / clip.w;
    ndc.y = -ndc.y;
    return float3(ndc * 0.5 + 0.5, clip.z / clip.w);
}

float FresnelSchlick(float cosTheta, float F0)
{
    return F0 + (1.0 - F0) * pow(max(1.0 - cosTheta, 0.0), 5.0);
}

float3x3 InverseViewBasis(float3x3 m)
{
    // _mn is row m, column n. transpose(view) is wrong once the camera pitches.
    float d = m._11 * (m._22 * m._33 - m._23 * m._32)
            - m._12 * (m._21 * m._33 - m._23 * m._31)
            + m._13 * (m._21 * m._32 - m._22 * m._31);
    float invd = abs(d) > 1e-8 ? 1.0 / d : 0.0;
    float3x3 r;
    r._11 =  (m._22 * m._33 - m._23 * m._32) * invd;
    r._12 = -(m._12 * m._33 - m._13 * m._32) * invd;
    r._13 =  (m._12 * m._23 - m._13 * m._22) * invd;
    r._21 = -(m._21 * m._33 - m._23 * m._31) * invd;
    r._22 =  (m._11 * m._33 - m._13 * m._31) * invd;
    r._23 = -(m._11 * m._23 - m._13 * m._21) * invd;
    r._31 =  (m._21 * m._32 - m._22 * m._31) * invd;
    r._32 = -(m._11 * m._32 - m._12 * m._31) * invd;
    r._33 =  (m._11 * m._22 - m._12 * m._21) * invd;
    return r;
}

float3 ViewToWorldDir(float3 v)
{
    return normalize(mul(InverseViewBasis((float3x3)uView), v));
}

float3 SampleSky(float3 viewReflect)
{
    float3 ray = ViewToWorldDir(viewReflect);
    float3 skyColor;
    if (uEnvironmentMode == 1)
    {
        skyColor = uEnvironmentColor.rgb;
    }
    else if (uEnvironmentMode == 2)
    {
        float3 sunDir = normalize(uSunDir.xyz);
        if (ray.y < 0.0)
        {
            float3 horizonRay = normalize(float3(ray.x, 0.02, ray.z));
            float3 horizonCol = atmSkyLuminance(uTransmittance, sTransmittance, uMultiScatter, sMultiScatter,
                horizonRay, sunDir, 8);
            skyColor = atmBelowHorizon(ray, horizonCol, uNightFactor);
        }
        else
        {
            skyColor = atmSkyLuminance(uTransmittance, sTransmittance, uMultiScatter, sMultiScatter,
                ray, sunDir, 12);
            if (sunDir.y > -0.02)
                skyColor += atmSunDisc(ray, sunDir, uSunDiscIntensity);
        }
    }
    else
    {
        skyColor = uSkybox.SampleLevel(sSkybox, ray, 0.0).rgb;
    }
    if (any(isnan(skyColor)) || any(isinf(skyColor)))
        skyColor = float3(0.0, 0.0, 0.0);
    return clamp(skyColor, float3(0.0, 0.0, 0.0), float3(16.0, 16.0, 16.0));
}

float3 FetchLitMax(int2 c)
{
    float3 s = uMainColorMap.Load(int3(c, 0)).rgb;
    s = max(s, uMainColorMap.Load(int3(c + int2(1, 0), 0)).rgb);
    s = max(s, uMainColorMap.Load(int3(c + int2(-1, 0), 0)).rgb);
    s = max(s, uMainColorMap.Load(int3(c + int2(0, 1), 0)).rgb);
    s = max(s, uMainColorMap.Load(int3(c + int2(0, -1), 0)).rgb);
    return clamp(s, float3(0.0, 0.0, 0.0), float3(16.0, 16.0, 16.0));
}

[numthreads(16, 16, 1)]
void main(uint3 dispatchThreadID : SV_DispatchThreadID)
{
    int2 coords = int2(dispatchThreadID.xy);
    uint outWidth, outHeight;
    uSsrOutput.GetDimensions(outWidth, outHeight);
    int2 size = int2(outWidth, outHeight);
    if (coords.x >= size.x || coords.y >= size.y) return;

    float2 uv = (float2(coords) + 0.5) / float2(size);

    // Use Load for exact discrete G-Buffer sampling (equivalent to texelFetch)
    float roughness = uAlbedoRoughMap.Load(int3(coords, 0)).a;
    float metallic = clamp(uNormalMap.Load(int3(coords, 0)).a, 0.0, 1.0);
    float depth = uDepthMap.Load(int3(coords, 0)).r;

    float3 sceneColor = uMainColorMap.Load(int3(coords, 0)).rgb;

    // Diffuse / fully rough: no mirror, no sky fallback.
    float dielectricGloss = (1.0 - roughness) * (1.0 - roughness);
    float envWeight = max(metallic, dielectricGloss);

    // Skip background sky pixels (nothing to reflect from).
    if (depth >= 0.9999 || envWeight < 0.02)
    {
        if (uDebugMode == 1) { uSsrOutput[coords] = float4((float3)pow(depth, 50.0), 1.0); return; }
        if (uDebugMode == 2) { uSsrOutput[coords] = float4(0.0, 0.0, 0.0, 1.0); return; }
        if (uDebugMode == 3) { uSsrOutput[coords] = float4(0.0, 0.0, 0.0, 1.0); return; }
        if (uDebugMode >= 4) { uSsrOutput[coords] = float4(0.0, 0.0, 0.0, 1.0); return; }
        uSsrOutput[coords] = float4(sceneColor, 1.0);
        return;
    }

    float3 viewPos = GetViewPos(uv, depth);
    float3 viewNormal = normalize(uNormalMap.Load(int3(coords, 0)).rgb * 2.0 - 1.0);

    if (uDebugMode == 1)
    {
        // Mode 1: Visualize non-linear depth buffer directly
        uSsrOutput[coords] = float4((float3)pow(depth, 50.0), 1.0);
        return;
    }
    if (uDebugMode == 2)
    {
        // Mode 2: Visualize View Normal
        uSsrOutput[coords] = float4(viewNormal * 0.5 + 0.5, 1.0);
        return;
    }
    if (uDebugMode == 3)
    {
        // Mode 3: Visualize View Position (frac to make positional gradients clear)
        uSsrOutput[coords] = float4(frac(abs(viewPos) / 5.0), 1.0);
        return;
    }

    float3 viewDir = normalize(viewPos);
    float3 reflectDir = normalize(reflect(viewDir, viewNormal));

    if (uDebugMode == 4)
    {
        // Mode 4: Visualize Reflection Direction
        uSsrOutput[coords] = float4(reflectDir * 0.5 + 0.5, 1.0);
        return;
    }

    // AAA Self-Intersection Defense #1: Advance ray start by 5cm along reflectDir
    // This completely clears normal map micro-bumps, roughness perturbations, and grazing floor depth undulations
    float3 vsRayStart = viewPos + reflectDir * 0.05;
    float maxDistance = 200.0;
    float3 vsRayEnd = viewPos + reflectDir * maxDistance;

    // Clip ray to near plane (z = -0.1 in OpenGL view space)
    if (vsRayEnd.z > -0.1)
    {
        float t = (-0.1 - vsRayStart.z) / reflectDir.z;
        vsRayEnd = vsRayStart + reflectDir * t;
    }

    float3 ssOrigin = ViewToScreen(vsRayStart);
    float3 ssEnd = ViewToScreen(vsRayEnd);
    float3 ssDelta = ssEnd - ssOrigin;

    float2 pixelDelta = ssDelta.xy * float2(size);
    float maxPixels = max(abs(pixelDelta.x), abs(pixelDelta.y));

    // Stride of 2 pixels
    float stride = 2.0;
    float stepCount = maxPixels / stride;

    float3 ssStep = ssDelta / max(stepCount, 0.001);

    float3 ssPos = ssOrigin;
    float3 reflectionColor = float3(0.0, 0.0, 0.0);
    float hitAlpha = 0.0;

    int maxSteps = min(int(stepCount), uMaxSteps);
    bool hit = false;
    float3 hitPos = float3(0.0, 0.0, 0.0);
    bool doMarch = envWeight >= 0.02;

    for (int i = 0; i < maxSteps; i++)
    {
        if (!doMarch)
            break;
        ssPos += ssStep;

        if (ssPos.x < 0.0 || ssPos.x > 1.0 || ssPos.y < 0.0 || ssPos.y > 1.0 || ssPos.z < 0.0 || ssPos.z > 1.0)
        {
            break;
        }

        // Step at least 2 strides away from origin to prevent self-intersection
        if (i > 1)
        {
            int2 fetchCoords = int2(ssPos.xy * float2(size));
            float sampledDepth = uDepthMap.Load(int3(fetchCoords, 0)).r;
            float zDiff = ssPos.z - sampledDepth;

            // In Frostbite SSSR, any depth crossing (zDiff > 0.0) triggers a coarse thickness check!
            if (zDiff > 0.0)
            {
                float3 actualViewPos = GetViewPos(ssPos.xy, sampledDepth);
                float3 rayViewPos = GetViewPos(ssPos.xy, ssPos.z);
                float coarseThickness = rayViewPos.z - actualViewPos.z;

                // If coarseThickness is within the catch-all range (e.g. 0.5m), perform binary search!
                if (coarseThickness <= 0.05 && coarseThickness >= -uThickness)
                {
                    // Ping-Pong Binary Search Refinement (8 iterations)
                    float3 searchPos = ssPos;
                    float3 step = ssStep;

                    for (int b = 0; b < 8; b++)
                    {
                        step *= 0.5;
                        int2 bCoords = int2(searchPos.xy * float2(size));
                        float bDepth = uDepthMap.Load(int3(bCoords, 0)).r;
                        float bDiff = searchPos.z - bDepth;

                        if (bDiff > 0.0)
                        {
                            searchPos -= step; // Still behind, go backwards
                        }
                        else
                        {
                            searchPos += step; // In front, go forwards
                        }
                    }

                    int2 finalCoords = int2(searchPos.xy * float2(size));
                    float finalDepth = uDepthMap.Load(int3(finalCoords, 0)).r;
                    float3 finalActualViewPos = GetViewPos(searchPos.xy, finalDepth);
                    float3 finalRayViewPos = GetViewPos(searchPos.xy, searchPos.z);
                    float viewThickness = finalRayViewPos.z - finalActualViewPos.z;

                    // Final tight silhouette check (8cm)
                    if (viewThickness <= 0.05 && viewThickness >= -0.08)
                    {
                        hit = true;
                        hitPos = searchPos; // Save the refined position!
                        break;              // We found a TRUE hit! Break out of the main march loop!
                    }
                    // Otherwise, binary search revealed this was a false silhouette hit!
                    // DO NOT BREAK! Let the outer loop continue marching from ssPos!
                }
            }
        }
    }

    if (uDebugMode == 5)
    {
        // Mode 5: Visualize Linear March Hit (Green) vs Miss (Red)
        uSsrOutput[coords] = float4(hit ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0), 1.0);
        return;
    }

    if (hit)
    {
        float3 searchPos = hitPos;

        int2 finalCoords = int2(searchPos.xy * float2(size));
        float finalDepth = uDepthMap.Load(int3(finalCoords, 0)).r;
        float3 actualViewPos = GetViewPos(searchPos.xy, finalDepth);
        float3 rayViewPos = GetViewPos(searchPos.xy, searchPos.z);
        float viewThickness = rayViewPos.z - actualViewPos.z;

        // Thickness check after binary search against uThickness
        if (viewThickness <= 0.05 && viewThickness >= -0.08)
        {
            reflectionColor = FetchLitMax(int2(searchPos.xy * float2(size)));

            float2 dCoords = smoothstep(0.2, 0.6, abs(float2(0.5, 0.5) - searchPos.xy));
            float screenFade = clamp(1.0 - (dCoords.x + dCoords.y), 0.0, 1.0);

            float3 hitViewPos = GetViewPos(searchPos.xy, searchPos.z);
            float distFade = 1.0 - clamp(length(hitViewPos - viewPos) / 40.0, 0.0, 1.0);

            float fresnel = FresnelSchlick(dot(-viewDir, viewNormal), 0.04);
            float scattering = lerp(1.0, 0.4, roughness);

            hitAlpha = screenFade * distFade * max(metallic, fresnel) * scattering;

            // AAA Self-Intersection Defense #2: Reject hits within 10 pixels of the origin to eliminate grazing floor noise
            float ssPixelDist = length((searchPos.xy - uv) * float2(size));
            if (ssPixelDist < 10.0)
            {
                hitAlpha = 0.0;
            }
        }

        if (uDebugMode == 6)
        {
            // Mode 6: Visualize Binary Search Hit Coordinates (UV + Depth)
            uSsrOutput[coords] = float4(searchPos.xy, searchPos.z, 1.0);
            return;
        }
        if (uDebugMode == 7)
        {
            // Mode 7: Visualize Thickness (Green if within threshold, Red if too thick, Blue if negative/behind)
            if (viewThickness <= 0.05 && viewThickness >= -0.08)
            {
                uSsrOutput[coords] = float4(0.0, 1.0, 0.0, 1.0); // Green = Valid
            }
            else if (viewThickness > 0.05)
            {
                uSsrOutput[coords] = float4(1.0, 0.0, 0.0, 1.0); // Red = Too thick
            }
            else
            {
                uSsrOutput[coords] = float4(0.0, 0.0, 1.0, 1.0); // Blue = Negative/Behind
            }
            return;
        }
        if (uDebugMode == 8)
        {
            // Mode 8: Visualize Hit Alpha / Fade
            uSsrOutput[coords] = float4((float3)hitAlpha, 1.0);
            return;
        }
    }

    if (uDebugMode == 6 || uDebugMode == 7 || uDebugMode == 8)
    {
        // If it missed, output black for Modes 6, 7, 8
        uSsrOutput[coords] = float4(0.0, 0.0, 0.0, 1.0);
        return;
    }

    // Sky only on a true miss, and only if this surface can actually reflect.
    if (hitAlpha < 0.001 && envWeight >= 0.02)
    {
        reflectionColor = SampleSky(reflectDir);
        float spec = max(metallic, FresnelSchlick(dot(-viewDir, viewNormal), 0.04));
        hitAlpha = spec * envWeight;
    }

    float3 finalColor = lerp(sceneColor, reflectionColor, saturate(hitAlpha * uIntensity));
    uSsrOutput[coords] = float4(finalColor, 1.0);
}
