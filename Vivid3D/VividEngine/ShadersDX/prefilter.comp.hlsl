// Specular GGX prefilter — matches ShadersVK/prefilter.comp (Karis solid-angle LOD).
// Env mips are bound as single-mip Texture2DArray ladder t0..t11 (DX12 SampleLevel on
// multi-mip cubes/arrays sticks at mip0; ladder SampleLevel(0)+lerp matches textureLod).
Texture2DArray uEnvMip0 : register(t0, space0);
SamplerState uEnvMip0_s : register(s0, space0);
Texture2DArray uEnvMip1 : register(t1, space0);
SamplerState uEnvMip1_s : register(s1, space0);
Texture2DArray uEnvMip2 : register(t2, space0);
SamplerState uEnvMip2_s : register(s2, space0);
Texture2DArray uEnvMip3 : register(t3, space0);
SamplerState uEnvMip3_s : register(s3, space0);
Texture2DArray uEnvMip4 : register(t4, space0);
SamplerState uEnvMip4_s : register(s4, space0);
Texture2DArray uEnvMip5 : register(t5, space0);
SamplerState uEnvMip5_s : register(s5, space0);
Texture2DArray uEnvMip6 : register(t6, space0);
SamplerState uEnvMip6_s : register(s6, space0);
Texture2DArray uEnvMip7 : register(t7, space0);
SamplerState uEnvMip7_s : register(s7, space0);
Texture2DArray uEnvMip8 : register(t8, space0);
SamplerState uEnvMip8_s : register(s8, space0);
Texture2DArray uEnvMip9 : register(t9, space0);
SamplerState uEnvMip9_s : register(s9, space0);
Texture2DArray uEnvMip10 : register(t10, space0);
SamplerState uEnvMip10_s : register(s10, space0);
Texture2DArray uEnvMip11 : register(t11, space0);
SamplerState uEnvMip11_s : register(s11, space0);
RWTexture2DArray<float4> oPrefilterMap : register(u1, space0);

cbuffer PrefilterParams : register(b0, space0)
{
    float uRoughness;
    float uSourceResolution;
    float uMipIndex;
    float uEnvMipCount;
};

static const float PI = 3.14159265359;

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
    float sinTheta = sqrt(max(1.0 - cosTheta * cosTheta, 0.0));
    float3 H = float3(cos(phi) * sinTheta, sin(phi) * sinTheta, cosTheta);
    float3 up = abs(N.z) < 0.999 ? float3(0, 0, 1) : float3(1, 0, 0);
    float3 tangent = normalize(cross(up, N));
    float3 bitangent = cross(N, tangent);
    return normalize(tangent * H.x + bitangent * H.y + N * H.z);
}

float DistributionGGX(float3 N, float3 H, float roughness)
{
    float a = roughness * roughness;
    float a2 = a * a;
    float NdotH = max(dot(N, H), 0.0);
    float NdotH2 = NdotH * NdotH;
    float denom = NdotH2 * (a2 - 1.0) + 1.0;
    return a2 / max(PI * denom * denom, 1e-6);
}

float3 GetCubeDirection(float2 uv, int face)
{
    float2 tex = uv * 2.0 - 1.0;
    float3 dir = float3(0, 0, 1);
    if (face == 0) dir = float3(1.0, -tex.y, -tex.x);
    else if (face == 1) dir = float3(-1.0, -tex.y, tex.x);
    else if (face == 2) dir = float3(tex.x, 1.0, tex.y);
    else if (face == 3) dir = float3(tex.x, -1.0, -tex.y);
    else if (face == 4) dir = float3(tex.x, -tex.y, 1.0);
    else if (face == 5) dir = float3(-tex.x, -tex.y, -1.0);
    return normalize(dir);
}

void DirectionToCubeUV(float3 v, out float2 uv, out float face)
{
    float3 a = abs(v);
    float ma;
    if (a.z >= a.x && a.z >= a.y)
    {
        face = v.z < 0.0 ? 5.0 : 4.0;
        ma = a.z;
        uv = (face > 4.5) ? float2(-v.x, -v.y) : float2(v.x, -v.y);
    }
    else if (a.y >= a.x)
    {
        face = v.y < 0.0 ? 3.0 : 2.0;
        ma = a.y;
        uv = (face > 2.5) ? float2(v.x, -v.z) : float2(v.x, v.z);
    }
    else
    {
        face = v.x < 0.0 ? 1.0 : 0.0;
        ma = a.x;
        uv = (face > 0.5) ? float2(v.z, -v.y) : float2(-v.z, -v.y);
    }
    uv = (uv / max(ma, 1e-6) + 1.0) * 0.5;
}

float3 SampleEnvMip(int mip, float3 L)
{
    float2 uv;
    float face;
    DirectionToCubeUV(normalize(L), uv, face);
    float3 uvw = float3(uv, face);
    if (mip <= 0) return uEnvMip0.SampleLevel(uEnvMip0_s, uvw, 0).rgb;
    if (mip == 1) return uEnvMip1.SampleLevel(uEnvMip1_s, uvw, 0).rgb;
    if (mip == 2) return uEnvMip2.SampleLevel(uEnvMip2_s, uvw, 0).rgb;
    if (mip == 3) return uEnvMip3.SampleLevel(uEnvMip3_s, uvw, 0).rgb;
    if (mip == 4) return uEnvMip4.SampleLevel(uEnvMip4_s, uvw, 0).rgb;
    if (mip == 5) return uEnvMip5.SampleLevel(uEnvMip5_s, uvw, 0).rgb;
    if (mip == 6) return uEnvMip6.SampleLevel(uEnvMip6_s, uvw, 0).rgb;
    if (mip == 7) return uEnvMip7.SampleLevel(uEnvMip7_s, uvw, 0).rgb;
    if (mip == 8) return uEnvMip8.SampleLevel(uEnvMip8_s, uvw, 0).rgb;
    if (mip == 9) return uEnvMip9.SampleLevel(uEnvMip9_s, uvw, 0).rgb;
    if (mip == 10) return uEnvMip10.SampleLevel(uEnvMip10_s, uvw, 0).rgb;
    return uEnvMip11.SampleLevel(uEnvMip11_s, uvw, 0).rgb;
}

float3 SampleEnvLod(float3 L, float lod)
{
    float maxLod = max(uEnvMipCount - 1.0, 0.0);
    lod = clamp(lod, 0.0, maxLod);
    int i0 = (int)floor(lod);
    int i1 = min(i0 + 1, (int)maxLod);
    float t = saturate(lod - float(i0));
    return lerp(SampleEnvMip(i0, L), SampleEnvMip(i1, L), t);
}

[numthreads(16, 16, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    uint w, h, layers;
    oPrefilterMap.GetDimensions(w, h, layers);
    if (id.x >= w || id.y >= h || id.z >= layers)
        return;

    float roughness = saturate(uRoughness);

    float2 uv = float2(id.xy) / float2(max(w, 1u), max(h, 1u));
    float3 N = GetCubeDirection(uv, (int)id.z);
    float3 V = N;

    const uint SAMPLE_COUNT = 2048u;
    float sourceResolution = max(uSourceResolution, 1.0);
    float texelSolidAngle = 4.0 * PI / max(6.0 * sourceResolution * sourceResolution, 1.0);
    float totalWeight = 0.0;
    float3 prefilteredColor = 0;

    for (uint i = 0u; i < SAMPLE_COUNT; i++)
    {
        float2 Xi = Hammersley(i, SAMPLE_COUNT);
        float3 H = ImportanceSampleGGX(Xi, N, roughness);
        float3 L = normalize(2.0 * dot(V, H) * H - V);
        float NdotL = max(dot(N, L), 0.0);
        if (NdotL > 0.0)
        {
            // Karis / UE4 solid-angle LOD — same as ShadersVK/prefilter.comp.
            float NdotH = max(dot(N, H), 0.0);
            float HdotV = max(dot(H, V), 0.0);
            float pdf = DistributionGGX(N, H, roughness) * NdotH / max(4.0 * HdotV, 1e-4) + 1e-4;
            float sampleSolidAngle = 1.0 / (float(SAMPLE_COUNT) * pdf + 1e-4);
            float sourceMip = roughness <= 1e-4
                ? 0.0
                : max(0.0, 0.5 * log2(sampleSolidAngle / texelSolidAngle));

            prefilteredColor += SampleEnvLod(L, sourceMip) * NdotL;
            totalWeight += NdotL;
        }
    }

    prefilteredColor /= max(totalWeight, 1e-4);
    oPrefilterMap[id] = float4(prefilteredColor, 1.0);
}
