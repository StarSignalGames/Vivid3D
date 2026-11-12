// Diffuse irradiance convolution from environment cubemap.
TextureCube uEnvironmentMap : register(t0, space0);
SamplerState uEnvironmentMap_s : register(s0, space0);
RWTexture2DArray<float4> oIrradianceMap : register(u1, space0);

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

float3 ImportanceSampleDiffuse(float2 Xi, float3 N)
{
    float phi = 2.0 * PI * Xi.x;
    float cosTheta = sqrt(1.0 - Xi.y);
    float sinTheta = sqrt(Xi.y);
    float3 H = float3(cos(phi) * sinTheta, sin(phi) * sinTheta, cosTheta);
    float3 up = abs(N.z) < 0.999 ? float3(0, 0, 1) : float3(1, 0, 0);
    float3 tangent = normalize(cross(up, N));
    float3 bitangent = cross(N, tangent);
    return normalize(tangent * H.x + bitangent * H.y + N * H.z);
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

[numthreads(16, 16, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    uint w, h, layers;
    oIrradianceMap.GetDimensions(w, h, layers);
    if (id.x >= w || id.y >= h || id.z >= layers)
        return;

    float2 uv = float2(id.xy) / float2(w, h);
    float3 N = GetCubeDirection(uv, (int)id.z);
    float3 irradiance = 0;
    const uint SAMPLE_COUNT = 1024u;
    for (uint i = 0u; i < SAMPLE_COUNT; i++)
    {
        float2 Xi = Hammersley(i, SAMPLE_COUNT);
        float3 L = ImportanceSampleDiffuse(Xi, N);
        irradiance += uEnvironmentMap.SampleLevel(uEnvironmentMap_s, L, 0).rgb;
    }
    oIrradianceMap[id] = float4(irradiance / float(SAMPLE_COUNT), 1.0);
}
