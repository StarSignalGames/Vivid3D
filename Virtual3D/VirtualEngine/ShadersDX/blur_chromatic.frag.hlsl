// Port of ShadersVK/blur_chromatic.frag — Draw2D blur + chromatic aberration (DX12 / DXIL)
//
// Vulkan: layout(offset = 64) after the 64-byte mat4 projection in the shared
// push-constant blob. Keep float4x4 _padProjection so the C# blob stays identical.

Texture2D texture0 : register(t0);
SamplerState sampler0 : register(s0);

cbuffer PushConstants : register(b0)
{
    float4x4 _padProjection; // offset 0..63 (VS projection; unused in PS)
    float2 resolution;       // offset 64 — resolution of the texture
    float radius;            // blur radius in pixels
    float amount;            // chromatic aberration amount (0.0 to 1.0)
};

struct PSInput
{
    float4 position : SV_Position;
    float2 TexCoord : TEXCOORD0;
    float4 Color : COLOR0;
};

float4 main(PSInput input) : SV_Target
{
    float2 texelSize = 1.0 / resolution;
    float chromOffset = amount * 0.02; // Scaled offset

    // Chromatic sampling (R, G, B with offsets)
    float4 result = float4(0.0, 0.0, 0.0, 0.0);
    float totalWeight = 0.0;

    int iRadius = (int)radius;
    int iStep = 1; // renamed: HLSL has built-in step()
    if (iRadius > 5)
        iStep = 2;
    if (iRadius > 10)
        iStep = 3;

    for (int x = -iRadius; x <= iRadius; x += iStep)
    {
        for (int y = -iRadius; y <= iRadius; y += iStep)
        {
            float dist = length(float2(x, y));
            float weight = 1.0;
            if (iRadius > 0)
                weight = 1.0 - (dist / (float)iRadius);

            if (weight > 0.0 || dist < 0.01)
            {
                float2 offset = float2((float)x, (float)y) * texelSize;

                // Sample R with positive offset, B with negative offset, G centered
                float r = texture0.Sample(sampler0, input.TexCoord + offset + float2(chromOffset, 0.0)).r;
                float g = texture0.Sample(sampler0, input.TexCoord + offset).g;
                float b = texture0.Sample(sampler0, input.TexCoord + offset - float2(chromOffset, 0.0)).b;
                float a = texture0.Sample(sampler0, input.TexCoord + offset).a;

                result += float4(r, g, b, a) * weight;
                totalWeight += weight;
            }
        }
    }

    if (totalWeight > 0.0)
    {
        result /= totalWeight;
    }

    return result * input.Color;
}
