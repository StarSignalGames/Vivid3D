// Ported from ShadersVK/tonemap.frag
// Bindings:
//   t0/s0 (space0) - uHdrScene (binding 0)
//   t1/s1 (space0) - uGtao     (binding 1; kept for layout parity — not applied here;
//                               Vulkan tonemap never multiplies AO; lighting already does)
//   b0             - PushConstants (push_constant ToneMapPush)

Texture2D uHdrScene : register(t0, space0);
SamplerState uHdrScene_s : register(s0, space0);

Texture2D uGtao : register(t1, space0);
SamplerState uGtao_s : register(s1, space0);

cbuffer PushConstants : register(b0)
{
    float uExposure;
    float uContrast;
    float uSaturation;
    float uPad0;
};

struct PSInput
{
    float4 position : SV_Position;
    float2 vTexCoord : TEXCOORD0;
};

// Narkowicz ACES fitted curve. Input is scene-linear HDR; output is display-linear.
float3 ACESFilm(float3 x)
{
    const float a = 2.51;
    const float b = 0.03;
    const float c = 2.43;
    const float d = 0.59;
    const float e = 0.14;
    return clamp((x * (a * x + b)) / (x * (c * x + d) + e), 0.0, 1.0);
}

float4 main(PSInput input) : SV_Target0
{
    float3 color = max(uHdrScene.Sample(uHdrScene_s, input.vTexCoord).rgb, float3(0.0, 0.0, 0.0));
    // Match Vulkan: do not re-apply GTAO in tonemap (would double-darken when AO is on).
    color *= max(uExposure, 0.0);
    color = pow(color, float3(1.0, 1.0, 1.0) / max(uContrast, 0.01));
    color = ACESFilm(color);
    float luminance = dot(color, float3(0.2126, 0.7152, 0.0722));
    color = lerp(float3(luminance, luminance, luminance), color, max(uSaturation, 0.0));
    // The SDR target is UNORM (not an sRGB attachment), so encode explicitly.
    color = pow(color, float3(1.0 / 2.2, 1.0 / 2.2, 1.0 / 2.2));
    return float4(color, 1.0);
}
