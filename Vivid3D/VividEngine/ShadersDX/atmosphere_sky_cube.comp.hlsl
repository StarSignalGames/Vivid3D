// Ported from ShadersVK/atmosphere_sky_cube.comp
#include "Common/atmosphere_common.hlsli"

Texture2D uTransmittance : register(t0);
SamplerState sTransmittance : register(s0);

Texture2D uMultiScatter : register(t1);
SamplerState sMultiScatter : register(s1);

RWTexture2DArray<float4> oEnvCube : register(u2);

cbuffer PushConstants : register(b0)
{
    float3 sunDir;
    float sunIntensity;
    float3 moonDir;
    float moonIntensity;
    float3 moonTint;
    float moonPhase;
    float nightFactor;
    float starSeed;
    float pad0;
    float pad1;
};

float3 cubeDir(float2 uv, int face)
{
    float2 tex = uv * 2.0 - 1.0;
    if (face == 0) return normalize(float3(1.0, -tex.y, -tex.x));
    if (face == 1) return normalize(float3(-1.0, -tex.y, tex.x));
    if (face == 2) return normalize(float3(tex.x, 1.0, tex.y));
    if (face == 3) return normalize(float3(tex.x, -1.0, -tex.y));
    if (face == 4) return normalize(float3(tex.x, -tex.y, 1.0));
    return normalize(float3(-tex.x, -tex.y, -1.0));
}

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    uint width, height, layers;
    oEnvCube.GetDimensions(width, height, layers);
    if (id.x >= width || id.y >= height || id.z >= layers) return;

    float2 uv = (float2(id.xy) + 0.5) / float2(width, height);
    float3 viewDir = cubeDir(uv, int(id.z));

    float3 sky = atmSkyLuminance(uTransmittance, sTransmittance, uMultiScatter, sMultiScatter,
        viewDir, normalize(sunDir), 24);
    sky += atmSunDisc(viewDir, normalize(sunDir), sunIntensity);
    sky += atmMoonDisc(viewDir, normalize(moonDir), moonPhase, moonIntensity, moonTint);
    if (pad0 < 0.5)
        sky += atmProceduralStars(viewDir, nightFactor, starSeed);

    if (atmAnyBad(sky)) sky = float3(0.0, 0.0, 0.0);
    sky *= 16.0;
    if (pad0 >= 0.5)
        sky = min(sky, float3(80.0, 80.0, 80.0));
    oEnvCube[uint3(id.xy, id.z)] = float4(sky, 1.0);
}
