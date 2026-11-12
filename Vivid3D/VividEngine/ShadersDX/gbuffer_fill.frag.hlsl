// GBuffer MRT fill matching vis_resolve material sampling for clustered deferred lighting.
// Uses SM6.6 ResourceDescriptorHeap bindless pulls (map indices in push constants).
// Epoch 40: SampleGrad for maps (matches Vulkan vis_resolve textureGrad) — soft hex-edge roughness.

cbuffer PushConstants : register(b0)
{
    float4x4 uMVP        : packoffset(c0);
    float4x4 uModelView  : packoffset(c4);
    float4x4 uNormalMV   : packoffset(c8);
    float3   uAlbedo     : packoffset(c12);
    float    uRoughness  : packoffset(c12.w);
    float    uMetallic   : packoffset(c13.x);
    float    uAO         : packoffset(c13.y);
    uint     uInstanceId : packoffset(c13.z);
    uint     uFlags      : packoffset(c13.w);
    int      uAlbedoMapIdx    : packoffset(c14.x);
    int      uNormalMapIdx    : packoffset(c14.y);
    int      uMetallicMapIdx  : packoffset(c14.z);
    int      uRoughnessMapIdx : packoffset(c14.w);
    int      uAOMapIdx        : packoffset(c15.x);
    int      uMaterialFlags   : packoffset(c15.y);
};

// Static linear-wrap sampler (s0) — matches VulkanRTManager material sampler (Repeat).
SamplerState gLinearWrap : register(s0);

struct PSInput
{
    float4 Position : SV_Position;
    float3 ViewNormal : TEXCOORD0;
    float3 ViewTangent : TEXCOORD1;
    float3 ViewPos : TEXCOORD2;
    float2 UV : TEXCOORD3;
    float4 Color : COLOR0;
    nointerpolation uint InstanceId : TEXCOORD4;
    uint PrimitiveId : SV_PrimitiveID;
};

struct PSOutput
{
    uint2 Vis : SV_Target0;
    float4 AlbedoRough : SV_Target1;
    float4 NormalMetallic : SV_Target2;
    float4 VelocityAO : SV_Target3;
};

Texture2D LoadTex(int heapIndex)
{
    return ResourceDescriptorHeap[NonUniformResourceIndex((uint)heapIndex)];
}

PSOutput main(PSInput input)
{
    PSOutput o;
    o.Vis = uint2(input.InstanceId + 1u, input.PrimitiveId);

    // Explicit grads — same idea as Vulkan vis_resolve textureGrad(uv, duv_dx, duv_dy).
    float2 duvdx = ddx(input.UV);
    float2 duvdy = ddy(input.UV);

    float3 albedo = pow(max(uAlbedo, 0.0), 2.2);
    if (any(input.Color.rgb > 0.001))
        albedo *= input.Color.rgb;

    // Match Vulkan vis_resolve: albedo maps are sRGB — decode to linear.
    if (uAlbedoMapIdx >= 0)
    {
        float4 sampled = LoadTex(uAlbedoMapIdx).SampleGrad(gLinearWrap, input.UV, duvdx, duvdy);
        albedo *= pow(max(sampled.rgb, 0.0), 2.2);
    }

    float3 N = normalize(input.ViewNormal);
    if (uNormalMapIdx >= 0)
    {
        float3 T = normalize(input.ViewTangent);
        T = normalize(T - N * dot(N, T));
        float3 B = cross(N, T);
        float3 tangentNormal = LoadTex(uNormalMapIdx).SampleGrad(gLinearWrap, input.UV, duvdx, duvdy).xyz * 2.0 - 1.0;
        if (length(tangentNormal) > 0.01)
        {
            // Match GLSL mat3(T,B,N)*tn: build columns explicitly, then mul(M, v).
            float3x3 tbn = float3x3(
                T.x, B.x, N.x,
                T.y, B.y, N.y,
                T.z, B.z, N.z);
            N = normalize(mul(tbn, tangentNormal));
        }
    }

    // Separate metal/rough: REPLACE with .r (original VK). Avoid max(RGB) — inflates
    // metalness from G/B noise and over-brightens character IBL on both backends.
    float roughness = uRoughness;
    if (uRoughnessMapIdx >= 0)
        roughness = LoadTex(uRoughnessMapIdx).SampleGrad(gLinearWrap, input.UV, duvdx, duvdy).r;
    if ((uMaterialFlags & 1) != 0) // InvertRoughness (gloss maps)
        roughness = 1.0 - roughness;
    roughness = clamp(roughness, 0.04, 1.0);

    float metallic = uMetallic;
    if (uMetallicMapIdx >= 0)
        metallic = LoadTex(uMetallicMapIdx).SampleGrad(gLinearWrap, input.UV, duvdx, duvdy).r;
    metallic = saturate(metallic);

    float ao = uAO;
    if (uAOMapIdx >= 0)
        ao *= LoadTex(uAOMapIdx).SampleGrad(gLinearWrap, input.UV, duvdx, duvdy).r;
    ao = saturate(ao);

    float3 nEnc = N * 0.5 + 0.5;
    float skipEnv = ((uFlags & 2u) != 0u) ? 1.0 : 0.0;
    // Keep authored metallic (incl. skeletal). Do not write -1 sentinel — that skipped IBL
    // and left characters on unscaled hemi while EnvironmentIntensity=0.35 scales floor IBL.

    o.AlbedoRough = float4(albedo, roughness);
    o.NormalMetallic = float4(nEnc, metallic);
    // DX12: store view-space position (same space as ViewNormal).
    // skipEnv packed as sign of AO.
    float aoOut = skipEnv > 0.5 ? -max(ao, 1e-4) : ao;
    o.VelocityAO = float4(input.ViewPos, aoOut);
    return o;
}
