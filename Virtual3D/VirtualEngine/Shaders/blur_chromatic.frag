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
uniform vec2 uvMin;
uniform vec2 uvMax;

float roundedRectSDF(vec2 p, vec2 b, float r)
{
    vec2 q = abs(p) - b + r;
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
}

vec2 quadLocalUv()
{
    vec2 span = max(uvMax - uvMin, vec2(1e-5));
    return clamp((TexCoord - uvMin) / span, vec2(0.0), vec2(1.0));
}

vec4 applyCornerClip(vec4 color)
{
    if (cornerRadius < 0.5 || quadSize.x < 1.0)
        return color;
    vec2 local = quadLocalUv();
    vec2 p = (local - 0.5) * quadSize;
    vec2 b = max(quadSize * 0.5 - vec2(1.0), vec2(0.0));
    float rr = min(cornerRadius, min(b.x, b.y));
    float d = roundedRectSDF(p, b, rr);
    color.a *= smoothstep(1.0, -1.0, d);
    if (color.a < 0.001)
        discard;
    return color;
}

vec4 samplePremul(vec2 uv, bool backdrop, bool chroma, float chromOffset)
{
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
    return vec4(s.rgb * s.a, s.a);
}

void main()
{
    vec2 texelSize = 1.0 / max(resolution, vec2(1.0));

    // Separable Gaussian. amount < -2.5 is the vertical pass, otherwise horizontal.
    // radius is sigma in source pixels. A tap whose UV leaves [uvMin, uvMax]
    // is not read. The center tap's weight is 1.0; an excluded tap adds nothing
    // to samples, so rgb / samples stays normalized inside the control.
    if (amount < -1.5)
    {
        vec2 axis = amount < -2.5 ? vec2(0.0, 1.0) : vec2(1.0, 0.0);
        float sigma = max(radius, 0.75);
        float reach = sigma * 3.0;
        float stepPx = max(reach / 64.0, 1.0);
        vec3 rgb = vec3(0.0);
        float samples = 0.0;
        float weight = 0.0;
        for (int i = -64; i <= 64; i++)
        {
            float dist = float(i) * stepPx;
            if (abs(dist) > reach + 0.001)
                continue;
            float g = exp(-0.5 * dist * dist / (sigma * sigma));
            vec2 suv = TexCoord + axis * dist * texelSize;
            if (suv.x < uvMin.x || suv.y < uvMin.y || suv.x > uvMax.x || suv.y > uvMax.y)
                continue;
            rgb += texture(texture0, suv).rgb * g;
            weight += g;
            samples += 1.0;
        }
        vec3 outRgb = samples > 0.5 ? rgb / weight : vec3(0.0);
        vec4 covered = vec4(outRgb * Color.rgb, samples > 0.5 ? 1.0 : 0.0);
        FragColor = applyCornerClip(covered);
        return;
    }

    bool backdrop = amount < 0.0;
    float chromOffset = backdrop ? 0.0 : amount * 0.015;
    float r = clamp(radius, 0.0, 40.0);
    bool chroma = chromOffset > 1e-5;

    if (r < 0.5)
    {
        FragColor = applyCornerClip(texture(texture0, TexCoord) * Color);
        return;
    }

    float stepPx = 1.0;
    int halfTaps = int(clamp(ceil(r / stepPx), 1.0, 20.0));
    float sigma = max(r * 0.4, 0.75);
    float invTwoSigmaSq = 1.0 / (2.0 * sigma * sigma);

    vec4 accum = vec4(0.0);
    float totalWeight = 0.0;

    for (int iy = -halfTaps; iy <= halfTaps; iy++)
    {
        for (int ix = -halfTaps; ix <= halfTaps; ix++)
        {
            float x = float(ix) * stepPx;
            float y = float(iy) * stepPx;
            float distSq = x * x + y * y;
            if (distSq > r * r)
                continue;

            float w = exp(-distSq * invTwoSigmaSq);
            vec2 uv = clamp(TexCoord + vec2(x, y) * texelSize, vec2(0.0), vec2(1.0));
            accum += samplePremul(uv, backdrop, chroma, chromOffset) * w;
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
