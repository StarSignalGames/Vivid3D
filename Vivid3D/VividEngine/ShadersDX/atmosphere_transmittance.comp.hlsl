// Ported from ShadersVK/atmosphere_transmittance.comp
#include "Common/atmosphere_common.hlsli"

RWTexture2D<float4> oTransmittance : register(u0);

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    uint width, height;
    oTransmittance.GetDimensions(width, height);
    if (id.x >= width || id.y >= height) return;

    float2 uv = (float2(id.xy) + 0.5) / float2(width, height);
    float heightAtm;
    float sunCos;
    atmUvToHeightSun(uv, heightAtm, sunCos);

    float3 worldPos = float3(0.0, heightAtm, 0.0);
    float sinZen = atmSafeSqrt(max(1.0 - sunCos * sunCos, 0.0));
    float3 sunDir = float3(0.0, sunCos, sinZen);
    float3 T = atmTransmittance(worldPos, sunDir, 40);
    oTransmittance[id.xy] = float4(T, 1.0);
}
