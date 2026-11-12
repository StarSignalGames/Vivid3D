// One-shot IBL stub fill: constant irradiance/prefilter + analytical BRDF LUT.
RWTexture2DArray<float4> uIrradiance : register(u0);
RWTexture2DArray<float4> uPrefilter : register(u1);
RWTexture2D<float2> uBrdfLut : register(u2);

cbuffer PushConstants : register(b0)
{
    float3 uSkyColor;
    float uPad;
};

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    uint irrW, irrH, irrD;
    uIrradiance.GetDimensions(irrW, irrH, irrD);
    if (id.z < irrD && id.x < irrW && id.y < irrH)
        uIrradiance[id] = float4(uSkyColor, 1.0);

    uint prefW, prefH, prefD;
    uPrefilter.GetDimensions(prefW, prefH, prefD);
    if (id.z < prefD && id.x < prefW && id.y < prefH)
        uPrefilter[id] = float4(uSkyColor * 1.2, 1.0);

    uint lutW, lutH;
    uBrdfLut.GetDimensions(lutW, lutH);
    if (id.z == 0 && id.x < lutW && id.y < lutH)
    {
        float2 uv = (float2(id.xy) + 0.5) / float2(lutW, lutH);
        // Cheap Schlick-GGX DFG approximation
        float NdotV = max(uv.x, 0.001);
        float roughness = max(uv.y, 0.001);
        float a = roughness * roughness;
        float k = a * 0.5;
        float G = NdotV / (NdotV * (1.0 - k) + k);
        float2 brdf = float2(1.0 - roughness, roughness) * G;
        uBrdfLut[id.xy] = saturate(brdf);
    }
}
