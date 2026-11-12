// Ported from ShadersVK/gbuffer_upsample.frag
// Bindings:
//   t0/s0 (space0) - uHalfSource  (binding 0)
//   t1/s1 (space0) - uFullDepth    (binding 1)
//   t2/s2 (space0) - uFullNormal     (binding 2)
//   b0             - PushConstants (push_constant Constants)

Texture2D uHalfSource : register(t0, space0);
SamplerState uHalfSource_s : register(s0, space0);
Texture2D uFullDepth : register(t1, space0);
SamplerState uFullDepth_s : register(s1, space0);
Texture2D uFullNormal : register(t2, space0);
SamplerState uFullNormal_s : register(s2, space0);

cbuffer PushConstants : register(b0)
{
    float2 uFullResolution;
    float2 uHalfResolution;
    int    uSampleComponents; // 1 = depth-like (R), 4 = color-like
    int    uDepthGuideScale;
    int    uNormalGuideScale;
};

struct PSInput
{
    float4 position : SV_Position;
};

float4 main(PSInput input) : SV_Target0
{
    // Bilinear upscale half-res resolve targets to full-res G-buffer.
    // (Edge-aware upsample was removed - bilateral weights collapsed to black with bad guides.)
    float2 uv = (input.position.xy + 0.5) / uFullResolution;
    float4 v = uHalfSource.Sample(uHalfSource_s, uv);
    if (uSampleComponents == 1)
    {
        return float4(v.r, 0.0, 0.0, 1.0);
    }
    else
    {
        return v;
    }
}
