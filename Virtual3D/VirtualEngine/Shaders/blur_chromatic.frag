#version 330 core
in vec2 TexCoord;
in vec4 Color;

out vec4 FragColor;

uniform sampler2D texture0;
uniform vec2 resolution;
uniform float radius;
uniform float amount;
uniform vec2 quadSize;
uniform float cornerRadius;

float roundedRectSDF(vec2 p, vec2 b, float r)
{
    vec2 q = abs(p) - b + r;
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
}

vec4 applyCornerClip(vec4 color)
{
    if (cornerRadius < 0.5 || quadSize.x < 1.0)
        return color;
    vec2 p = (TexCoord - 0.5) * quadSize;
    vec2 b = max(quadSize * 0.5 - vec2(1.0), vec2(0.0));
    float rr = min(cornerRadius, min(b.x, b.y));
    float d = roundedRectSDF(p, b, rr);
    color.a *= smoothstep(1.0, -1.0, d);
    if (color.a < 0.001)
        discard;
    return color;
}

void main()
{
    vec2 texelSize = 1.0 / max(resolution, vec2(1.0));
    bool backdrop = amount < 0.0;
    float chromOffset = backdrop ? 0.0 : amount * 0.015;
    float r = clamp(radius, 0.0, 96.0);

    if (r < 0.5)
    {
        FragColor = applyCornerClip(texture(texture0, TexCoord) * Color);
        return;
    }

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

            if (backdrop)
                s.a = 1.0;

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
    float outA = backdrop ? 1.0 : clamp(accum.a, 0.0, 1.0);
    vec3 outRgb = outA > 1e-4 ? clamp(accum.rgb / outA, 0.0, 1.0) : vec3(0.0);

    if (!backdrop)
    {
        float luma = max(outRgb.r, max(outRgb.g, outRgb.b));
        outRgb = mix(outRgb, vec3(1.0), smoothstep(0.05, 0.4, luma));
    }

    FragColor = applyCornerClip(vec4(outRgb, outA) * Color);
}
