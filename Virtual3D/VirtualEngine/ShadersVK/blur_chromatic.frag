#version 450
layout (location = 0) in vec2 TexCoord;
layout (location = 1) in vec4 Color;

layout (location = 0) out vec4 FragColor;

layout (binding = 0) uniform sampler2D texture0;

layout(push_constant) uniform PushConstants {
    layout(offset = 64) vec2 resolution; // Resolution of the texture
    float radius;    // Blur radius in pixels
    float amount;    // Chromatic aberration amount (0.0 to 1.0); <0 = backdrop
    vec2 quadSize;
    float cornerRadius;
    float _pad;
    vec2 uvMin;
    vec2 uvMax;
} push;

float roundedRectSDF(vec2 p, vec2 b, float r)
{
    vec2 q = abs(p) - b + r;
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
}

vec2 quadLocalUv()
{
    vec2 span = max(push.uvMax - push.uvMin, vec2(1e-5));
    return clamp((TexCoord - push.uvMin) / span, vec2(0.0), vec2(1.0));
}

vec4 applyCornerClip(vec4 color)
{
    if (push.cornerRadius < 0.5 || push.quadSize.x < 1.0)
        return color;
    vec2 local = quadLocalUv();
    vec2 p = (local - 0.5) * push.quadSize;
    vec2 b = max(push.quadSize * 0.5 - vec2(1.0), vec2(0.0));
    float rr = min(push.cornerRadius, min(b.x, b.y));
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
    vec2 texelSize = 1.0 / max(push.resolution, vec2(1.0));

    // Separable Gaussian. amount < -2.5 is the vertical pass, otherwise horizontal.
    // push.radius is sigma in source pixels. A tap whose UV leaves [uvMin, uvMax]
    // is not read and does not add 1.0 to samples. The divisor is the included
    // Gaussian weight (1.0 at the center) so the control does not darken.
    if (push.amount < -1.5)
    {
        vec2 axis = push.amount < -2.5 ? vec2(0.0, 1.0) : vec2(1.0, 0.0);
        float sigma = max(push.radius, 0.75);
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
            if (suv.x < push.uvMin.x || suv.y < push.uvMin.y || suv.x > push.uvMax.x || suv.y > push.uvMax.y)
                continue;
            rgb += texture(texture0, suv).rgb * g;
            weight += g;
            samples += 1.0;
        }
        // samples is the count of taps that were read. Dividing the weighted sum by
        // that count darkens the image, so the divisor is the included Gaussian
        // weight (1.0 at the center). An excluded tap added neither.
        vec3 outRgb = samples > 0.5 ? rgb / weight : vec3(0.0);
        // Backdrop blur covers the control. GUI opacity is already on the photo
        // underneath; multiplying it again would leave the sharp image showing through.
        vec4 covered = vec4(outRgb * Color.rgb, samples > 0.5 ? 1.0 : 0.0);
        FragColor = applyCornerClip(covered);
        return;
    }

    bool backdrop = push.amount < 0.0;
    float chromOffset = backdrop ? 0.0 : push.amount * 0.015;
    // Keep frost local — wide radii wash into a tint instead of a soft focus.
    float r = clamp(push.radius, 0.0, 40.0);
    bool chroma = chromOffset > 1e-5;

    if (r < 0.5)
    {
        FragColor = applyCornerClip(texture(texture0, TexCoord) * Color);
        return;
    }

    // Dense local Gaussian: ~1px steps, fixed iteration budget.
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
