// DX12 IBL: analytical BRDF LUT + constant-sky irradiance/prefilter fill (until HDR path lands).
RWTexture2DArray<float4> uIrradiance : register(u0);
RWTexture2DArray<float4> uPrefilter : register(u1);
RWTexture2D<float2> uBrdfLut : register(u2);

cbuffer PushConstants : register(b0)
{
    float3 uSkyColor;
    uint uMode; // 0=all, 1=irr+pref only, 2=lut only
};

static const float PI = 3.14159265;

float RadicalInverse_VdC(uint bits)
{
    bits = (bits << 16u) | (bits >> 16u);
    bits = ((bits & 0x55555555u) << 1u) | ((bits & 0xAAAAAAAAu) >> 1u);
    bits = ((bits & 0x33333333u) << 2u) | ((bits & 0xCCCCCCCCu) >> 2u);
    bits = ((bits & 0x0F0F0F0Fu) << 4u) | ((bits & 0xF0F0F0F0u) >> 4u);
    bits = ((bits & 0x00FF00FFu) << 8u) | ((bits & 0xFF00FF00u) >> 8u);
    return float(bits) * 2.3283064365386963e-10;
}

float2 Hammersley(uint i, uint N) { return float2(float(i) / float(N), RadicalInverse_VdC(i)); }

float3 ImportanceSampleGGX(float2 Xi, float3 N, float roughness)
{
    float a = roughness * roughness;
    float phi = 2.0 * PI * Xi.x;
    float cosTheta = sqrt((1.0 - Xi.y) / (1.0 + (a * a - 1.0) * Xi.y));
    float sinTheta = sqrt(1.0 - cosTheta * cosTheta);
    float3 H = float3(cos(phi) * sinTheta, sin(phi) * sinTheta, cosTheta);
    float3 up = abs(N.z) < 0.999 ? float3(0, 0, 1) : float3(1, 0, 0);
    float3 tangent = normalize(cross(up, N));
    float3 bitangent = cross(N, tangent);
    return normalize(tangent * H.x + bitangent * H.y + N * H.z);
}

float GeometrySchlickGGX(float NdotV, float roughness)
{
    float a = roughness;
    float k = (a * a) / 2.0;
    return NdotV / (NdotV * (1.0 - k) + k);
}

float GeometrySmith(float3 N, float3 V, float3 L, float roughness)
{
    return GeometrySchlickGGX(max(dot(N, V), 0.0), roughness) * GeometrySchlickGGX(max(dot(N, L), 0.0), roughness);
}

float2 IntegrateBRDF(float NdotV, float roughness)
{
    float3 V = float3(sqrt(1.0 - NdotV * NdotV), 0.0, NdotV);
    float A = 0.0, B = 0.0;
    float3 N = float3(0, 0, 1);
    const uint SAMPLE_COUNT = 256u;
    for (uint i = 0u; i < SAMPLE_COUNT; ++i)
    {
        float2 Xi = Hammersley(i, SAMPLE_COUNT);
        float3 H = ImportanceSampleGGX(Xi, N, roughness);
        float3 L = normalize(2.0 * dot(V, H) * H - V);
        float NdotL = max(L.z, 0.0);
        float NdotH = max(H.z, 0.0);
        float VdotH = max(dot(V, H), 0.0);
        if (NdotL > 0.0)
        {
            float G = GeometrySmith(N, V, L, roughness);
            float G_Vis = (G * VdotH) / max(NdotH * NdotV, 1e-5);
            float Fc = pow(1.0 - VdotH, 5.0);
            A += (1.0 - Fc) * G_Vis;
            B += Fc * G_Vis;
        }
    }
    A /= float(SAMPLE_COUNT);
    B /= float(SAMPLE_COUNT);
    return float2(A, B);
}

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    if (uMode != 2)
    {
        uint irrW, irrH, irrD;
        uIrradiance.GetDimensions(irrW, irrH, irrD);
        if (id.z < irrD && id.x < irrW && id.y < irrH)
        {
            // Hemisphere-ish variation by face
            float faceBoost = 0.85 + 0.05 * float(id.z);
            uIrradiance[id] = float4(uSkyColor * faceBoost, 1.0);
        }
        uint prefW, prefH, prefD;
        uPrefilter.GetDimensions(prefW, prefH, prefD);
        if (id.z < prefD && id.x < prefW && id.y < prefH)
            uPrefilter[id] = float4(uSkyColor * 1.15, 1.0);
    }

    if (uMode != 1)
    {
        uint lutW, lutH;
        uBrdfLut.GetDimensions(lutW, lutH);
        if (id.z == 0 && id.x < lutW && id.y < lutH)
        {
            float2 uv = (float2(id.xy) + 0.5) / float2(lutW, lutH);
            uBrdfLut[id.xy] = IntegrateBRDF(max(uv.x, 0.001), max(uv.y, 0.001));
        }
    }
}
