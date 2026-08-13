// Ported from ShadersVK/skybox.frag — includes PBR sky mode (Bruneton LUTs).
// Bindings:
//   t0/s0 - uSkybox        (TextureCube)
//   t1/s1 - uFroxelVolume  (Texture3D)
//   t2/s2 - uTransmittance (Texture2D) — PBR sky
//   t3/s3 - uMultiScatter  (Texture2D) — PBR sky

#include "Common/atmosphere_common.hlsli"

TextureCube uSkybox : register(t0, space0);
SamplerState uSkybox_s : register(s0, space0);
Texture3D uFroxelVolume : register(t1, space0);
SamplerState uFroxelVolume_s : register(s1, space0);
Texture2D uTransmittance : register(t2, space0);
SamplerState uTransmittance_s : register(s2, space0);
Texture2D uMultiScatter : register(t3, space0);
SamplerState uMultiScatter_s : register(s3, space0);

cbuffer PushConstants : register(b0)
{
    column_major float4x4 uProjection;
    column_major float4x4 uView;
    float2 uResolution;
    int    uFroxelGridZ;
    int    uEnvironmentMode; // 0 cubemap, 1 color, 2 pbr sky
    float3 uEnvironmentColor;
    float  uEnvironmentColorPad;
    float3 uSunDir;
    float  uSunDiscIntensity;
    float3 uMoonDir;
    float  uMoonDiscIntensity;
    float3 uMoonTint;
    float  uMoonPhase;
    float  uNightFactor;
    float  uStarSeed;
    float  uPad0;
    float  uPad1;
};

struct PSInput
{
    float4 position : SV_Position;
    float3 vRayDir : TEXCOORD0;
};

float4 main(PSInput input) : SV_Target0
{
    float3 ray = normalize(input.vRayDir);
    float3 skyColor;

    if (uEnvironmentMode == 1)
    {
        skyColor = uEnvironmentColor;
    }
    else if (uEnvironmentMode == 2)
    {
        float3 sunDir = normalize(uSunDir);
        float3 moonDir = normalize(uMoonDir);

        if (ray.y < 0.0)
        {
            float3 horizonRay = normalize(float3(ray.x, 0.02, ray.z));
            float3 horizonCol = atmSkyLuminance(uTransmittance, uTransmittance_s, uMultiScatter, uMultiScatter_s,
                horizonRay, sunDir, 16);
            skyColor = atmBelowHorizon(ray, horizonCol, uNightFactor);
        }
        else
        {
            skyColor = atmSkyLuminance(uTransmittance, uTransmittance_s, uMultiScatter, uMultiScatter_s,
                ray, sunDir, 28);
            if (sunDir.y > -0.02)
                skyColor += atmSunDisc(ray, sunDir, uSunDiscIntensity);
            if (moonDir.y > -0.05)
                skyColor += atmMoonDisc(ray, moonDir, uMoonPhase, uMoonDiscIntensity, uMoonTint);
            skyColor += atmProceduralStars(ray, uNightFactor, uStarSeed);
        }
    }
    else
    {
        float3 dir = normalize(input.vRayDir);
        skyColor = uSkybox.Sample(uSkybox_s, dir).rgb;
    }

    if (any(isnan(skyColor)) || any(isinf(skyColor)))
        skyColor = float3(0.0, 0.0, 0.0);
    else
        skyColor = min(max(skyColor, float3(0.0, 0.0, 0.0)), float3(256.0, 256.0, 256.0));

    float3 volumetricLight = float3(0.0, 0.0, 0.0);
    float transmittance = 1.0;
    if (uFroxelGridZ > 0)
    {
        float2 froxelUV = input.position.xy / uResolution;
        float4 froxelSample = uFroxelVolume.Sample(uFroxelVolume_s, float3(froxelUV, 1.0));
        volumetricLight = froxelSample.rgb;
        transmittance = froxelSample.a;
    }

    return float4(volumetricLight + skyColor * transmittance, 1.0);
}
