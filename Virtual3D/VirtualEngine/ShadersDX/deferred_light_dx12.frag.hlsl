// DX12 clustered deferred lighting (no VSM/CSM) — lights + IBL + 2D shadows.
// space0: GBuffer + IBL + froxel + GTAO
// space1: lights / indices / cluster lists
// space2: shadow 2D array [16]

struct ClusterLightList
{
    uint count;
    uint offset;
};

struct RTLight
{
    float4x4 ShadowView;
    float4x4 ShadowProj;
    float3   Position;
    float    Intensity;
    float3   Color;
    float    Range;
    float3   Direction;
    int      Type;
    float    InnerAngle;
    float    OuterAngle;
    int      ShadowMapIdx;
    int      IsVolumetric;
    int      HasSpecular;
    float    ShadowTexelSizeX;
    float    ShadowTexelSizeY;
    int      Pad2;
};

StructuredBuffer<RTLight> lights : register(t0, space1);
StructuredBuffer<uint> indices : register(t2, space1);
StructuredBuffer<ClusterLightList> item : register(t3, space1);

Texture2D uGAlbedoRough : register(t0, space0);
SamplerState uGAlbedoRough_s : register(s0, space0);
Texture2D uGNormalMetallic : register(t1, space0);
SamplerState uGNormalMetallic_s : register(s1, space0);
Texture2D uGVelocityAO : register(t2, space0);
SamplerState uGVelocityAO_s : register(s2, space0);
Texture2D uGDepth : register(t3, space0);
SamplerState uGDepth_s : register(s3, space0);
TextureCube uIrradianceMap : register(t4, space0);
SamplerState uIrradianceMap_s : register(s4, space0);
TextureCube uPrefilterMap : register(t5, space0);
SamplerState uPrefilterMap_s : register(s5, space0);
Texture2D uBrdfLUT : register(t6, space0);
SamplerState uBrdfLUT_s : register(s6, space0);
Texture3D uFroxelVolume : register(t7, space0);
SamplerState uFroxelVolume_s : register(s7, space0);
Texture2D uGtao : register(t8, space0);
SamplerState uGtao_s : register(s8, space0);

Texture2D uShadowMaps2D[16] : register(t0, space2);
SamplerState uShadowMaps2D_s : register(s0, space2);

cbuffer PushConstants : register(b0)
{
    column_major float4x4 uInverseProjection : packoffset(c0);
    column_major float4x4 uView               : packoffset(c4);
    column_major float4x4 uInverseView        : packoffset(c8);
    float3 uCamPos                             : packoffset(c12.x);
    float  uNear                                : packoffset(c12.w);
    float  uFar                                  : packoffset(c13.x);
    float  uEnvironmentIntensity                  : packoffset(c13.y);
    float2 uResolution                              : packoffset(c13.z);
    float2 uJitter                                    : packoffset(c14.x);
    float  uVolNear                                    : packoffset(c14.z);
    float  uVolFar                                      : packoffset(c14.w);
    int3   uGridSize                                     : packoffset(c15.x);
    int    uFroxelGridZ                                    : packoffset(c15.w);
};

static const float PI = 3.14159265359;

struct PSInput
{
    float4 position : SV_Position;
    float2 vTexCoord : TEXCOORD0;
};

float DistributionGGX(float3 N, float3 H, float roughness)
{
    float a = roughness * roughness;
    float a2 = a * a;
    float NdotH = max(dot(N, H), 0.0);
    float NdotH2 = NdotH * NdotH;
    float denom = (NdotH2 * (a2 - 1.0) + 1.0);
    denom = PI * denom * denom;
    return a2 / max(denom, 1e-7);
}

float GeometrySchlickGGX(float NdotV, float roughness)
{
    float r = roughness + 1.0;
    float k = (r * r) / 8.0;
    return NdotV / (NdotV * (1.0 - k) + k);
}

float GeometrySmith(float3 N, float3 V, float3 L, float roughness)
{
    float NdotV = max(dot(N, V), 0.0);
    float NdotL = max(dot(N, L), 0.0);
    return GeometrySchlickGGX(NdotV, roughness) * GeometrySchlickGGX(NdotL, roughness);
}

float3 fresnelSchlick(float cosTheta, float3 F0)
{
    return F0 + (1.0 - F0) * pow(saturate(1.0 - cosTheta), 5.0);
}

float3 fresnelSchlickRoughness(float cosTheta, float3 F0, float roughness)
{
    return F0 + (max(float3(1.0 - roughness, 1.0 - roughness, 1.0 - roughness), F0) - F0) * pow(saturate(1.0 - cosTheta), 5.0);
}

float SpotAttenuation(float3 L_world, RTLight light)
{
    float cosOuter = cos(light.OuterAngle * (PI / 180.0));
    float cosInner = cos(light.InnerAngle * (PI / 180.0));
    float cosAngle = dot(-L_world, normalize(light.Direction));
    return saturate((cosAngle - cosOuter) / max(cosInner - cosOuter, 0.001));
}

float Shadow2D(float3 worldPos, RTLight light)
{
    if (light.ShadowMapIdx < 0 || light.ShadowMapIdx >= 16)
        return 1.0;
    float4 ls = mul(light.ShadowProj, mul(light.ShadowView, float4(worldPos, 1.0)));
    float3 proj = ls.xyz / max(ls.w, 1e-5);
    float2 uv = proj.xy * 0.5 + 0.5;
    uv.y = 1.0 - uv.y;
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0)
        return 1.0;
    float closest = uShadowMaps2D[NonUniformResourceIndex(light.ShadowMapIdx)].Sample(uShadowMaps2D_s, uv).r;
    float bias = 0.002;
    return (proj.z - bias > closest) ? 0.0 : 1.0;
}

float4 main(PSInput input) : SV_Target0
{
    int2 coord = int2(input.position.xy);
    float depth = uGDepth.Load(int3(coord, 0)).r;
    if (depth >= 0.9999)
        return float4(0.02, 0.03, 0.05, 1.0);

    float4 albedoRough = uGAlbedoRough.Load(int3(coord, 0));
    float4 normalMet = uGNormalMetallic.Load(int3(coord, 0));
    float4 velAO = uGVelocityAO.Load(int3(coord, 0));

    float3 albedo = albedoRough.rgb;
    float roughness = clamp(albedoRough.a, 0.04, 1.0);
    float metallic = normalMet.a;
    bool isSkeletal = metallic > 1.05;
    metallic = clamp(metallic, 0.0, 1.0);

    float3 N_vs = normalize(normalMet.rgb * 2.0 - 1.0);
    float2 uv = (float2(coord) + 0.5 + uJitter) / uResolution;
    float2 ndc = float2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0);
    float4 clip = float4(ndc, depth, 1.0);
    float4 viewPos4 = mul(uInverseProjection, clip);
    float3 vViewPos = viewPos4.xyz / max(viewPos4.w, 1e-5);
    float3 vWorldPos = mul(uInverseView, float4(vViewPos, 1.0)).xyz;
    float3 N = normalize(mul((float3x3)uInverseView, N_vs));
    float3 V = normalize(uCamPos - vWorldPos);
    float3 V_vs = normalize(-vViewPos);
    float3 F0 = lerp(float3(0.04, 0.04, 0.04), albedo, metallic);

    float linearDepth = -vViewPos.z;
    float slice = log(max(linearDepth, uNear) / uNear) / log(uFar / uNear);
    int z = clamp(int(slice * float(uGridSize.z)), 0, uGridSize.z - 1);
    int x = clamp(int(uv.x * float(uGridSize.x)), 0, uGridSize.x - 1);
    int y = clamp(int(uv.y * float(uGridSize.y)), 0, uGridSize.y - 1);
    uint clusterIdx = uint(x + y * uGridSize.x + z * uGridSize.x * uGridSize.y);
    ClusterLightList list = item[clusterIdx];

    float3 totalLo = float3(0, 0, 0);
    uint lightCount = min(list.count, 256u);
    for (uint i = 0; i < lightCount; ++i)
    {
        uint li = indices[list.offset + i];
        RTLight light = lights[li];
        float3 L;
        float3 L_world;
        float3 radiance;

        if (light.Type == 1)
        {
            L_world = normalize(-light.Direction);
            L = normalize(mul(uView, float4(L_world, 0.0)).xyz);
            if (dot(N_vs, L) <= 0.0) continue;
            float shadow = Shadow2D(vWorldPos, light);
            radiance = light.Color.rgb * light.Intensity * shadow;
        }
        else if (light.Type == 2)
        {
            float3 lightViewPos = mul(uView, float4(light.Position, 1.0)).xyz;
            L = normalize(lightViewPos - vViewPos);
            float dist = length(lightViewPos - vViewPos);
            L_world = normalize(light.Position - vWorldPos);
            float range = max(light.Range, 0.01);
            float xAtten = saturate(dist / range);
            float distAtten = (1.0 - xAtten * xAtten);
            distAtten *= distAtten;
            if (distAtten <= 1e-5) continue;
            float cone = SpotAttenuation(L_world, light);
            if (cone <= 0.0) continue;
            if (dot(N_vs, L) <= 0.0) continue;
            float shadow = Shadow2D(vWorldPos, light);
            radiance = light.Color.rgb * light.Intensity * distAtten * cone * shadow;
        }
        else
        {
            float3 lightViewPos = mul(uView, float4(light.Position, 1.0)).xyz;
            L = normalize(lightViewPos - vViewPos);
            float dist = length(lightViewPos - vViewPos);
            float range = max(light.Range, 0.01);
            float xAtten = saturate(dist / range);
            float atten = (1.0 - xAtten * xAtten);
            atten *= atten;
            if (atten <= 1e-5) continue;
            if (dot(N_vs, L) <= 0.0) continue;
            radiance = light.Color.rgb * light.Intensity * atten;
        }

        float3 H = normalize(V_vs + L);
        float NDF = DistributionGGX(N_vs, H, roughness);
        float G = GeometrySmith(N_vs, V_vs, L, roughness);
        float3 F = fresnelSchlick(max(dot(H, V_vs), 0.0), F0);
        float NdotV = max(dot(N_vs, V_vs), 0.0);
        float NdotL = max(dot(N_vs, L), 0.0);
        float3 specular = (light.HasSpecular != 0)
            ? (NDF * G * F) / (4.0 * NdotV * NdotL + 1e-4)
            : float3(0, 0, 0);
        float3 kD = (float3(1, 1, 1) - F) * (1.0 - metallic);
        totalLo += (kD * albedo / PI + specular) * radiance * NdotL;
    }

    float gtao = uGtao.Sample(uGtao_s, uv).r;
    float ao = velAO.a * gtao;
    bool skipEnv = velAO.z > 0.5;

    float3 hemiSky = float3(0.42, 0.52, 0.72);
    float3 hemiGnd = float3(0.10, 0.09, 0.08);
    float hemiT = saturate(N.y * 0.5 + 0.5);
    float3 hemiAmb = lerp(albedo, F0, metallic) * lerp(hemiGnd, hemiSky, hemiT) * ao;

    // Ambient gated by uEnvironmentIntensity (0 when EnableIBL off).
    float envIntensity = abs(uEnvironmentIntensity);
    float3 ambient = hemiAmb * envIntensity;
    if (!skipEnv && envIntensity > 1e-4)
    {
        float NdotV = max(dot(N, V), 0.0);
        float3 F_ibl = fresnelSchlickRoughness(NdotV, F0, roughness);
        float3 irradiance = uIrradianceMap.Sample(uIrradianceMap_s, N).rgb;
        float3 diffuseIBL = (1.0 - metallic) * irradiance * albedo;
        float3 R = reflect(-V, N);
        float3 prefiltered = uPrefilterMap.SampleLevel(uPrefilterMap_s, R, roughness * 7.0).rgb;
        float2 envBRDF = uBrdfLUT.Sample(uBrdfLUT_s, float2(NdotV, roughness)).rg;
        float3 specularIBL = prefiltered * (F_ibl * envBRDF.x + envBRDF.y);
        float3 iblAmb = (diffuseIBL + specularIBL) * ao * envIntensity;
        if (dot(iblAmb, iblAmb) > 1e-8)
            ambient = max(iblAmb, hemiAmb * envIntensity * 0.25);
    }

    float3 fog = uFroxelVolume.Sample(uFroxelVolume_s, float3(uv, saturate((-vViewPos.z - uVolNear) / max(uVolFar - uVolNear, 0.01)))).rgb;
    return float4(totalLo + ambient + fog, 1.0);
}
