#include "forward_contract.hlsli"

struct PSInput
{
    float4 position : SV_Position;
    float3 worldPosCamRel : TEXCOORD0;
};

float3 SrgbToLinear(float3 c)
{
    return lerp(c / 12.92, pow((c + 0.055) / 1.055, 2.4), step(0.04045, c));
}

float4 main(PSInput input) : SV_Target0
{
    // Reconstruct absolute world position after precise camera-relative interpolation.
    float3 worldPosition = input.worldPosCamRel + VE_FORWARD_CAMERA_POSITION;

    float fadeStartHeights = max(uParams[2].x, 0.05);
    float bandCount = uParams[2].y;
    float bandBias = max(uParams[2].z, 0.25);

    // Screen distance below the horizon falls off as 1/depth, so the gradient is built on
    // that ratio rather than on depth itself. Measuring the start in camera heights keeps
    // the blocks spread across the visible ground at any altitude.
    float cameraHeight = max(VE_FORWARD_CAMERA_POSITION.y - worldPosition.y, 0.001);
    float viewDepth = max(-mul(VE_FORWARD_VIEW, float4(worldPosition, 1.0)).z, 0.001);
    float nearDepth = cameraHeight * fadeStartHeights;
    float fade = saturate(1.0 - nearDepth / viewDepth);

    if (bandCount >= 2.0)
    {
        // Quantising a biased fade is what staggers the blocks: bandBias above 1 packs the
        // steps towards the horizon, so near blocks stay tall while far ones thin out.
        // Bands span 0..1 inclusive so the nearest block is the ground colour and the last
        // one at the horizon is the full bright haze colour.
        float biased = pow(fade, bandBias);
        float band = min(floor(biased * bandCount), bandCount - 1.0);
        fade = pow(band / (bandCount - 1.0), 1.0 / bandBias);
    }

    float3 groundColor = lerp(
        SrgbToLinear(uParams[0].rgb),
        SrgbToLinear(uParams[1].rgb),
        fade) * uParams[3].x;

    float shadowVisibility = 1.0;
    const float3 groundNormal = float3(0.0, 1.0, 0.0);

    for (int i = 0; i < VE_FORWARD_LIGHT_COUNT; ++i)
    {
        RTLight light = veLights[i];
        // VSM (Pad2 == 1) is not exposed to custom forward shaders yet.
        // Traditional shadows and directional CSM (Pad2 == 2) are supported.
        if (light.ShadowMapIdx < 0 || light.Pad2 == 1)
            continue;

        // Punctual lights only shadow within their own range; sampling beyond it would
        // stamp their falloff volume across the whole plane.
        if (light.Type != 1
            && length(light.Position - worldPosition) >= max(light.Range, 0.01))
            continue;

        float3 lightDirection = light.Type == 1
            ? normalize(-light.Direction)
            : normalize(light.Position - worldPosition);
        if (dot(groundNormal, lightDirection) <= 0.0)
            continue;

        shadowVisibility = min(
            shadowVisibility,
            VEForwardShadowVisibility(
                worldPosition,
                groundNormal,
                lightDirection,
                light));
    }

    float shadowStrength = saturate(uParams[2].w);
    groundColor *= lerp(1.0, shadowVisibility, shadowStrength);
    return float4(groundColor, 1.0);
}
