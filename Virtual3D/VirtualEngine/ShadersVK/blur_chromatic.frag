#version 450
layout (location = 0) in vec2 TexCoord;
layout (location = 1) in vec4 Color;

layout (location = 0) out vec4 FragColor;

layout (binding = 0) uniform sampler2D texture0;

layout(push_constant) uniform PushConstants {
    layout(offset = 64) vec2 resolution; // Resolution of the texture
    float radius;    // Blur radius in pixels (CSS/AE title range ~12–40)
    float amount;    // Chromatic aberration amount (0.0 to 1.0)
} push;

void main()
{
    vec2 texelSize = 1.0 / max(push.resolution, vec2(1.0));
    float chromOffset = push.amount * 0.015;
    float r = clamp(push.radius, 0.0, 40.0);

    if (r < 0.5)
    {
        FragColor = texture(texture0, TexCoord) * Color;
        return;
    }

    // ~29 taps across the diameter. Bilinear sampling fills gaps (CSS-like soft focus).
    float stepPx = max(1.0, r / 14.0);
    vec4 accum = vec4(0.0);
    float totalWeight = 0.0;
    float sigma = max(r * 0.45, 0.5);
    float invTwoSigmaSq = 1.0 / (2.0 * sigma * sigma);
    bool chroma = chromOffset > 1e-5;

    for (float y = -r; y <= r + 0.001; y += stepPx)
    {
        for (float x = -r; x <= r + 0.001; x += stepPx)
        {
            float distSq = x * x + y * y;
            if (distSq > r * r)
                continue;

            float w = exp(-distSq * invTwoSigmaSq);
            vec2 uv = TexCoord + vec2(x, y) * texelSize;

            vec4 s;
            if (chroma)
            {
                float rr = texture(texture0, uv + vec2(chromOffset, 0.0)).r;
                float gg = texture(texture0, uv).g;
                float bb = texture(texture0, uv - vec2(chromOffset, 0.0)).b;
                float aa = texture(texture0, uv).a;
                s = vec4(rr, gg, bb, aa);
            }
            else
            {
                s = texture(texture0, uv);
            }

            accum += vec4(s.rgb * s.a, s.a) * w;
            totalWeight += w;
        }
    }

    if (totalWeight < 1e-5)
    {
        FragColor = vec4(0.0);
        return;
    }

    accum /= totalWeight;
    float outA = clamp(accum.a, 0.0, 1.0);
    vec3 outRgb = outA > 1e-4 ? clamp(accum.rgb / outA, 0.0, 1.0) : vec3(0.0);

    float luma = max(outRgb.r, max(outRgb.g, outRgb.b));
    outRgb = mix(outRgb, vec3(1.0), smoothstep(0.05, 0.4, luma));

    FragColor = vec4(outRgb, outA) * Color;
}
