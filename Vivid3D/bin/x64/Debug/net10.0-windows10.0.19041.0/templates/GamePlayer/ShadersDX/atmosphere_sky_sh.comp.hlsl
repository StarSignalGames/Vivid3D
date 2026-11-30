// Ported from ShadersVK/atmosphere_sky_sh.comp
#include "Common/atmosphere_common.hlsli"

Texture2D uTransmittance : register(t0);
SamplerState sTransmittance : register(s0);

Texture2D uMultiScatter : register(t1);
SamplerState sMultiScatter : register(s1);

struct SkyShOutput
{
    float4 coeffs[9]; // RGB + pad; radiance SH L2
    float useSkySh;   // 1 when valid — deferred samples this instead of irradiance cube
    float padA;
    float padB;
    float padC;
};

RWStructuredBuffer<SkyShOutput> shOut : register(u2);

cbuffer PushConstants : register(b0)
{
    float3 sunDir;
    float sunIntensity;
    float3 moonDir;
    float moonIntensity;
    float3 moonTint;
    float moonPhase;
    float nightFactor;
    float exposure;
    float pad0;
    float pad1;
};

groupshared float3 sSh[9][64];

void evalShBasis(float3 d, out float y[9])
{
    float x = d.x, yy = d.y, z = d.z;
    y[0] = 0.282095;
    y[1] = 0.488603 * yy;
    y[2] = 0.488603 * z;
    y[3] = 0.488603 * x;
    y[4] = 1.092548 * x * yy;
    y[5] = 1.092548 * yy * z;
    y[6] = 0.315392 * (3.0 * z * z - 1.0);
    y[7] = 1.092548 * x * z;
    y[8] = 0.546274 * (x * x - yy * yy);
}

float3 fibonacciSphere(uint i, uint n)
{
    float phi = acos(1.0 - 2.0 * (float(i) + 0.5) / float(n));
    float theta = 2.399963229728653 * float(i);
    float s = sin(phi);
    return float3(cos(theta) * s, cos(phi), sin(theta) * s);
}

float3 sampleSky(float3 dir)
{
    float3 d = normalize(dir);
    float3 sky = atmSkyLuminance(uTransmittance, sTransmittance, uMultiScatter, sMultiScatter,
        d, normalize(sunDir), 16);
    float sunDot = max(dot(d, normalize(sunDir)), 0.0);
    sky += ATM_SOLAR_IRRADIANCE * max(sunIntensity, 0.0) * pow(sunDot, 256.0) * 4.0;
    float moonDot = max(dot(d, normalize(moonDir)), 0.0);
    sky += moonTint * max(moonIntensity, 0.0) * pow(moonDot, 128.0) * 1.5;
    sky += float3(0.002, 0.003, 0.006) * nightFactor;
    if (atmAnyBad(sky)) sky = float3(0.0, 0.0, 0.0);
    return sky * exposure;
}

[numthreads(64, 1, 1)]
void main(uint3 id : SV_DispatchThreadID, uint3 gtid : SV_GroupThreadID)
{
    static const uint SAMPLE_COUNT = 512u;
    uint lid = gtid.x;

    float3 local[9];
    for (int k = 0; k < 9; k++) local[k] = float3(0.0, 0.0, 0.0);

    for (uint i = lid; i < SAMPLE_COUNT; i += 64u)
    {
        float3 dir = fibonacciSphere(i, SAMPLE_COUNT);
        float3 col = sampleSky(dir);
        float y[9];
        evalShBasis(dir, y);
        float w = 4.0 * PI_ATM / float(SAMPLE_COUNT);
        for (int k = 0; k < 9; k++)
            local[k] += col * y[k] * w;
    }

    for (int k = 0; k < 9; k++)
        sSh[k][lid] = local[k];
    GroupMemoryBarrierWithGroupSync();

    for (uint stride = 32u; stride > 0u; stride >>= 1u)
    {
        if (lid < stride)
        {
            for (int k = 0; k < 9; k++)
                sSh[k][lid] += sSh[k][lid + stride];
        }
        GroupMemoryBarrierWithGroupSync();
    }

    if (lid == 0u)
    {
        SkyShOutput outData;
        for (int k = 0; k < 9; k++)
            outData.coeffs[k] = float4(sSh[k][0], 0.0);
        outData.useSkySh = 1.0;
        outData.padA = 0.0;
        outData.padB = 0.0;
        outData.padC = 0.0;
        shOut[0] = outData;
    }
}
