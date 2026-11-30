// Simple lit mesh PS — writes HDR color + GBuffer albedo/normal for GTAO/SSR.
cbuffer PushConstants : register(b0)
{
    float4x4 uMVP;
    float4x4 uModel;
    float4x4 uNormalMatrix;
    float3 uCamPos;
    float uMetallic;
    float3 uLightDir;
    float uRoughness;
    float3 uAlbedo;
    float uPad;
};

struct PSInput
{
    float4 Position : SV_Position;
    float3 WorldPos : TEXCOORD0;
    float3 WorldNormal : TEXCOORD1;
    float2 UV : TEXCOORD2;
    float4 Color : COLOR0;
};

struct PSOutput
{
    float4 Color : SV_Target0;
    float4 Albedo : SV_Target1;
    float4 Normal : SV_Target2;
};

PSOutput main(PSInput input)
{
    PSOutput o;
    float3 N = normalize(input.WorldNormal);
    float3 L = normalize(-uLightDir);
    float ndotl = saturate(dot(N, L));
    float3 albedo = uAlbedo * input.Color.rgb;
    float3 lit = albedo * (0.18 + 0.82 * ndotl);

    // Specular hint for metals so SSR has something to hitch onto.
    float3 V = normalize(uCamPos - input.WorldPos);
    float3 H = normalize(V + L);
    float spec = pow(saturate(dot(N, H)), lerp(8.0, 64.0, 1.0 - uRoughness)) * uMetallic;
    lit += spec * 0.6;

    o.Color = float4(lit, 1.0);
    o.Albedo = float4(albedo, uRoughness);
    o.Normal = float4(N * 0.5 + 0.5, uMetallic);
    return o;
}
