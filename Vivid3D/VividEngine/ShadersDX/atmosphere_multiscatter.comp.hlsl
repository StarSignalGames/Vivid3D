// Ported from ShadersVK/atmosphere_multiscatter.comp
#include "Common/atmosphere_common.hlsli"

Texture2D uTransmittance : register(t0);
SamplerState sTransmittance : register(s0);

RWTexture2D<float4> oMultiScatter : register(u1);

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    uint width, height;
    oMultiScatter.GetDimensions(width, height);
    if (id.x >= width || id.y >= height) return;

    float2 uv = (float2(id.xy) + 0.5) / float2(width, height);
    float sunCos = uv.x * 2.0 - 1.0;
    float heightAtm = uv.y * (ATM_TOP_RADIUS - ATM_BOTTOM_RADIUS);

    float3 worldPos = float3(0.0, ATM_BOTTOM_RADIUS + heightAtm, 0.0);
    float sinZen = atmSafeSqrt(max(1.0 - sunCos * sunCos, 0.0));
    float3 sunDir = float3(0.0, sunCos, sinZen);

    static const int SQRT_SAMPLES = 8;
    float3 multi = float3(0.0, 0.0, 0.0);
    float weightSum = 0.0;
    for (int i = 0; i < SQRT_SAMPLES; i++)
    {
        for (int j = 0; j < SQRT_SAMPLES; j++)
        {
            float u = (float(i) + 0.5) / float(SQRT_SAMPLES);
            float v = (float(j) + 0.5) / float(SQRT_SAMPLES);
            float phi = u * 2.0 * PI_ATM;
            float cosTheta = 1.0 - 2.0 * v;
            float sinTheta = atmSafeSqrt(max(1.0 - cosTheta * cosTheta, 0.0));
            float3 omega = float3(cos(phi) * sinTheta, cosTheta, sin(phi) * sinTheta);

            float tMax = atmDistanceToSphere(worldPos, omega, ATM_TOP_RADIUS);
            if (tMax < 0.0) continue;
            float3 p = worldPos + omega * (tMax * 0.5);
            float h = length(p) - ATM_BOTTOM_RADIUS;
            float3 dens = atmDensity(h);
            float3 scat = atmScatteringRayleigh(dens) + atmScatteringMie(dens);
            float sunC = clamp(dot(normalize(p), sunDir), -1.0, 1.0);
            float3 tSun = uTransmittance.SampleLevel(sTransmittance, atmTransmittanceUv(ATM_BOTTOM_RADIUS + h, sunC), 0.0).rgb;
            float tPlanet = atmDistanceToSphere(p, sunDir, ATM_BOTTOM_RADIUS);
            if (tPlanet > 0.0) tSun = float3(0.0, 0.0, 0.0);
            multi += scat * tSun * ATM_SOLAR_IRRADIANCE;
            weightSum += 1.0;
        }
    }
    if (weightSum > 0.0) multi /= weightSum;
    multi *= 0.35;
    oMultiScatter[id.xy] = float4(multi, 1.0);
}
