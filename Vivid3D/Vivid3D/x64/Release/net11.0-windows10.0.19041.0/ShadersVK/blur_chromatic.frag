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

    // Separable Gaussian. amount < -2.5 is vertical, otherwise horizontal.
    // push.radius = sigma in source texels. Clamp UVs (never drop taps) and blur in
    // approximate linear space so wide kernels stay bright instead of muddy.
    if (push.amount < -1.5)
    {
        vec2 axis = push.amount < -2.5 ? vec2(0.0, 1.0) : vec2(1.0, 0.0);
        // Keep sigma in a range the tap budget can sample densely (IBlurBG may
        // run multiple passes for stronger frost instead of one huge kernel).
        float sigma = clamp(push.radius, 0.6, 6.0);
        float reach = sigma * 3.0;
        const int kMaxHalf = 12;
        float stepPx = max(reach / float(kMaxHalf), 0.75);
        vec3 rgbLin = vec3(0.0);
        float weight = 0.0;
        for (int i = -kMaxHalf; i <= kMaxHalf; i++)
        {
            float dist = float(i) * stepPx;
            float g = exp(-0.5 * dist * dist / (sigma * sigma));
            vec2 suv = clamp(TexCoord + axis * dist * texelSize, push.uvMin, push.uvMax);
            // gamma→linear (cheap); averaging in sRGB darkens highlights as sigma grows
            vec3 s = texture(texture0, suv).rgb;
            rgbLin += (s * s) * g;
            weight += g;
        }
        vec3 outLin = weight > 1e-5 ? rgbLin / weight : vec3(0.0);
        vec3 outRgb = sqrt(max(outLin, vec3(0.0)));
        vec4 covered = vec4(outRgb * Color.rgb, 1.0);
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

    // Local Gaussian. Radius 3 and up samples every second texel (bilinear filtering covers the gaps): about
    // half the taps at the same radius, approved as a pixel change for speed.
    float stepPx = r >= 3.0 ? 2.0 : 1.0;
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
