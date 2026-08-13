// Ported from ShadersVK/pbrbf.frag
// Bindings:
//   t0/s0 (space0) - albedoMap    (binding 0)
//   t1/s1 (space0) - normalMap     (binding 1)
//   t2/s2 (space0) - metallicMap    (binding 2)
//   t3/s3 (space0) - roughnessMap    (binding 3)
//   t4/s4 (space0) - lightmapMap      (binding 4)
//   t0 (space1)    - Lights (StructuredBuffer<RTLight>, binding 0)
//   t0/s0 (space2) - shadowMaps[16] (TextureCube array, binding 0)
//   b0             - PushConstants (push_constant Constants)
//
// NOTE: this RTLight (136 bytes: ..., int Pad; int Pad1; int Pad2;) is a distinct, older
// layout from the one in Common/volumetric_common.hlsli (208 bytes, used by the clustered
// deferred path) - kept local exactly as the GLSL source declares it locally too.

Texture2D albedoMap : register(t0, space0);
SamplerState albedoMap_s : register(s0, space0);
Texture2D normalMap : register(t1, space0);
SamplerState normalMap_s : register(s1, space0);
Texture2D metallicMap : register(t2, space0);
SamplerState metallicMap_s : register(s2, space0);
Texture2D roughnessMap : register(t3, space0);
SamplerState roughnessMap_s : register(s3, space0);
Texture2D lightmapMap : register(t4, space0);
SamplerState lightmapMap_s : register(s4, space0);

// MUST match RTLight in C# exactly (136 bytes)
// Type: 0=Point, 1=Directional, 2=Spot
struct RTLight
{
    float4x4 ShadowView;   // 64
    float4x4 ShadowProj;   // 64
    float3   Position;     // 12
    float    Intensity;    // 4
    float3   Color;        // 12
    float    Range;        // 4
    float3   Direction;    // 12
    int      Type;         // 4
    float    InnerAngle;   // 4
    float    OuterAngle;   // 4
    int      ShadowMapIdx; // 4
    int      IsVolumetric; // 4
    int      HasSpecular;  // 4
    int      Pad;          // 4
    int      Pad1;         // 4
    int      Pad2;         // 4
};

StructuredBuffer<RTLight> lights : register(t0, space1);

TextureCube shadowMaps[] : register(t0, space2);
SamplerState shadowMaps_s : register(s0, space2);

cbuffer PushConstants : register(b0)
{
    int      lightCount                  : packoffset(c0.x);
    int      hasLightmap                   : packoffset(c0.y);
    int      pad0                            : packoffset(c0.z);
    int      pad1                              : packoffset(c0.w);
    float3   camPos                              : packoffset(c1.x);
    column_major float4x4 model                    : packoffset(c2);
    column_major float4x4 view                       : packoffset(c6);
    column_major float4x4 proj                         : packoffset(c10);
};

static const float PI = 3.14159265359;

float DistributionGGX(float3 N, float3 H, float roughness)
{
    float a = roughness * roughness;
    float a2 = a * a;
    float NdotH = max(dot(N, H), 0.0);
    float NdotH2 = NdotH * NdotH;
    float num = a2;
    float denom = (NdotH2 * (a2 - 1.0) + 1.0);
    denom = PI * denom * denom;
    return num / denom;
}

float GeometrySchlickGGX(float NdotV, float roughness)
{
    float r = (roughness + 1.0);
    float k = (r * r) / 8.0;
    float num = NdotV;
    float denom = NdotV * (1.0 - k) + k;
    return num / denom;
}

float GeometrySmith(float3 N, float3 V, float3 L, float roughness)
{
    float NdotV = max(dot(N, V), 0.0);
    float NdotL = max(dot(N, L), 0.0);
    float ggx2 = GeometrySchlickGGX(NdotV, roughness);
    float ggx1 = GeometrySchlickGGX(NdotL, roughness);
    return ggx1 * ggx2;
}

float3 fresnelSchlick(float cosTheta, float3 F0)
{
    return F0 + (1.0 - F0) * pow(clamp(1.0 - cosTheta, 0.0, 1.0), 5.0);
}

struct PSInput
{
    float4 position      : SV_Position;
    float2 vTexCoords      : TEXCOORD0;
    float4 vColor            : TEXCOORD1;
    float3 vWorldPos            : TEXCOORD2;
    float3 vTBN_T                  : TEXCOORD3;
    float3 vTBN_B                    : TEXCOORD4;
    float3 vTBN_N                      : TEXCOORD5;
};

float4 main(PSInput input) : SV_Target0
{
    float4 albedoAlpha = albedoMap.Sample(albedoMap_s, input.vTexCoords) * input.vColor;

    if (hasLightmap != 0)
    {
        float3 lightmapColor = lightmapMap.Sample(lightmapMap_s, input.vTexCoords).rgb;
        return float4(lightmapColor, albedoAlpha.a);
    }

    float3 albedo = pow(albedoAlpha.rgb, float3(2.2, 2.2, 2.2));

    float3 tangentNormal = normalMap.Sample(normalMap_s, input.vTexCoords).xyz * 2.0 - 1.0;
    float3x3 TBN = float3x3(input.vTBN_T, input.vTBN_B, input.vTBN_N); // rows == GLSL mat3(T,B,N) columns
    float3 N = normalize(mul(tangentNormal, TBN));
    float3 V = normalize(camPos - input.vWorldPos);

    float3 Lo = float3(0.0, 0.0, 0.0);
    for (int i = 0; i < lightCount; i++)
    {
        RTLight light = lights[i];
        float3 L = normalize(light.Position - input.vWorldPos);
        float3 H = normalize(V + L);
        float distance = length(light.Position - input.vWorldPos);
        float x = distance / max(light.Range, 0.01);
        float attenuation = clamp(1.0 - x * x, 0.0, 1.0);
        attenuation *= attenuation;
        float3 radiance = light.Color * light.Intensity * attenuation;

        // Shadow calculation (point lights only)
        float shadow = 1.0;
        if (light.ShadowMapIdx >= 0 && light.ShadowMapIdx < 16 && light.Type == 0)
        {
            float3 fragToLight = input.vWorldPos - light.Position;
            float closestDepth = shadowMaps[NonUniformResourceIndex((uint) light.ShadowMapIdx)].Sample(shadowMaps_s, fragToLight).r;
            float currentDepth = length(fragToLight) / max(light.Range, 0.01);
            float bias = max(0.05 / max(light.Range, 1.0), 0.0002);
            shadow = (currentDepth - bias < closestDepth) ? 1.0 : 0.0;
        }

        float metallic = metallicMap.Sample(metallicMap_s, input.vTexCoords).r;
        float roughness = roughnessMap.Sample(roughnessMap_s, input.vTexCoords).r;

        float NDF = DistributionGGX(N, H, roughness);
        float G = GeometrySmith(N, V, L, roughness);
        float3 F = fresnelSchlick(max(dot(H, V), 0.0), lerp(float3(0.04, 0.04, 0.04), albedo, metallic));

        float3 numerator = NDF * G * F;
        float denominator = 4.0 * max(dot(N, V), 0.0) * max(dot(N, L), 0.0) + 0.0001;
        float3 specular = (light.HasSpecular != 0) ? (numerator / denominator) : float3(0.0, 0.0, 0.0);

        float3 kS = F;
        float3 kD = float3(1.0, 1.0, 1.0) - kS;

        float NdotL = max(dot(N, L), 0.0);
        Lo += (kD * albedo / PI + specular) * radiance * NdotL * shadow;
    }

    float3 color = Lo;
    color = color / (color + float3(1.0, 1.0, 1.0));
    color = pow(color, float3(1.0 / 2.2, 1.0 / 2.2, 1.0 / 2.2));

    return float4(color, albedoAlpha.a);
}
