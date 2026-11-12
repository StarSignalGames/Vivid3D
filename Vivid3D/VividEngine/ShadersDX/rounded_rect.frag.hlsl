// Port of ShadersVK/rounded_rect.frag — Draw2D rounded rect / glass (DX12 / DXIL)
//
// Vulkan: layout(offset = 64) after the 64-byte mat4 projection in the shared
// push-constant blob. Keep float4x4 _padProjection so the C# blob stays identical.

Texture2D texture0 : register(t0);
SamplerState sampler0 : register(s0);

cbuffer PushConstants : register(b0)
{
    float4x4 _padProjection; // offset 0..63 (VS projection; unused in PS)
    float2 size;             // offset 64
    float radius;
    float thickness;         // 0 for solid fill
    float4 borderColor;
    float blurRadius;
    float glassBrightness;   // multiplier for blurred content
};

struct PSInput
{
    float4 position : SV_Position;
    float2 TexCoord : TEXCOORD0;
    float4 Color : COLOR0;
};

float roundedRectSDF(float2 p, float2 b, float r)
{
    float2 q = abs(p) - b + r;
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
}

float4 main(PSInput input) : SV_Target
{
    // Center of the quad is (0.5, 0.5) in TexCoord space
    float2 p = (input.TexCoord - 0.5) * size;
    float2 b = size * 0.5;

    // Slightly smaller than the quad to allow anti-aliasing at the edges
    float d = roundedRectSDF(p, b - 1.0, radius);

    float smoothing = 1.0;
    float fillAlpha = smoothstep(smoothing, -smoothing, d);

    float4 texColor = float4(0.0, 0.0, 0.0, 0.0);
    if (blurRadius > 0.01)
    {
        float totalWeight = 0.0;
        int iRadius = (int)blurRadius;
        int iStep = (iRadius > 5) ? 2 : 1; // renamed: HLSL has built-in step()
        float2 texelSize = 1.0 / size;

        for (int x = -iRadius; x <= iRadius; x += iStep)
        {
            for (int y = -iRadius; y <= iRadius; y += iStep)
            {
                float2 offset = float2((float)x, (float)y) * texelSize;
                float dist = length(float2(x, y));
                float weight = 1.0 - (dist / (float)(iRadius + 1));
                if (weight > 0.0)
                {
                    texColor += texture0.Sample(sampler0, input.TexCoord + offset) * weight;
                    totalWeight += weight;
                }
            }
        }
        if (totalWeight > 0.0)
            texColor /= totalWeight;
        texColor.rgb *= glassBrightness;
    }
    else
    {
        texColor = texture0.Sample(sampler0, input.TexCoord);
        if (blurRadius > 0.01)
            texColor.rgb *= glassBrightness; // Also boost if blur radius is set but loop skipped (shouldn't happen with 0.01 check)
    }

    float4 baseColor = input.Color * texColor;
    float4 FragColor;

    if (thickness > 0.0)
    {
        // Border: d is distance to edge.
        float borderDist = abs(d + thickness * 0.5) - thickness * 0.5;
        float borderAlpha = smoothstep(smoothing, -smoothing, borderDist);

        // Inner fill (if any)
        float innerFillAlpha = smoothstep(smoothing, -smoothing, d + thickness);

        float4 resColor = lerp(float4(borderColor.rgb, 0.0), borderColor, borderAlpha);
        resColor = lerp(resColor, baseColor, innerFillAlpha * baseColor.a);

        FragColor = resColor;
    }
    else
    {
        FragColor = float4(baseColor.rgb, baseColor.a * fillAlpha);
    }

    if (FragColor.a < 0.001)
        discard;

    return FragColor;
}
