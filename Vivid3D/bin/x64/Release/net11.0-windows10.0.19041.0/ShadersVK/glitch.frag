#version 450
layout (location = 0) in vec2 TexCoord;
layout (location = 1) in vec4 Color;

layout (location = 0) out vec4 FragColor;

layout (binding = 0) uniform sampler2D texture0;

layout(push_constant) uniform PushConstants {
    layout(offset = 64) vec2 resolution;
    float intensity;
    float time;
    float rgbSplit;
    float bandCount;
    float blockPx;
    float decode;
} push;

float hash12(vec2 p)
{
    vec3 p3 = fract(vec3(p.xyx) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return fract((p3.x + p3.y) * p3.z);
}

float decodeGate(vec2 uv, float decode)
{
    if (decode >= 0.999)
        return 1.0;
    if (decode < 0.001)
        return 0.0;

    float blockPx = max(push.blockPx, 8.0);
    vec2 blockId = floor(uv * push.resolution / blockPx);
    float reveal = hash12(blockId + vec2(3.17, 8.91));
    float bands = max(push.bandCount, 8.0);
    float bandOrder = (floor(uv.y * bands) + 0.5) / bands;
    float order = mix(reveal, bandOrder, 0.4);
    return smoothstep(order - 0.06, order + 0.04, decode);
}

void main()
{
    vec2 uv = TexCoord;
    float decode = clamp(push.decode, 0.0, 1.0);
    float intensity = clamp(push.intensity, 0.0, 1.0);
    float assemble = 1.0 - decode;
    float work = max(intensity, assemble * 0.5);
    float gate = decodeGate(uv, decode);
    if (gate < 0.001)
        discard;

    if (work < 0.001)
    {
        vec4 c = texture(texture0, uv) * Color;
        c.a *= gate;
        FragColor = c;
        return;
    }

    vec2 texel = 1.0 / max(push.resolution, vec2(1.0));
    float t = floor(push.time * 18.0);

    vec2 shake = vec2(
        hash12(vec2(t, 1.7)) - 0.5,
        hash12(vec2(t, 3.1)) - 0.5) * 2.0 * mix(1.0, 3.0, work) * texel;
    uv += shake;

    float bands = max(push.bandCount, 8.0);
    float band = floor(uv.y * bands);
    float bandHash = hash12(vec2(band, t));
    float tearThresh = 1.0 - mix(0.07, 0.18, work);
    float torn = step(tearThresh, bandHash);
    float jumpPx = floor((bandHash - 0.5) * mix(12.0, 40.0, work)) * 4.0;
    uv.x += torn * jumpPx * texel.x;

    float blockPx = max(push.blockPx, 8.0);
    vec2 blockId = floor(uv * push.resolution / blockPx);
    float blockHash = hash12(blockId + vec2(t * 0.17, 9.2));
    float nBlocks = max((push.resolution.x / blockPx) * (push.resolution.y / blockPx), 1.0);
    float remapChance = clamp(mix(2.0, 8.0, work) / nBlocks, 0.0, 0.05);
    float remapped = step(1.0 - remapChance, blockHash);
    vec2 neighbor = vec2(
        floor((hash12(blockId + vec2(t, 2.3)) - 0.5) * 3.0),
        floor((hash12(blockId + vec2(t, 4.7)) - 0.5) * 3.0));
    uv += remapped * neighbor * blockPx * texel;

    uv = clamp(uv, texel, vec2(1.0) - texel);

    float splitPx = max(push.rgbSplit, 0.0) * mix(0.5, 1.0, work) * (1.0 + torn * 1.5);
    vec2 split = vec2(splitPx * texel.x, 0.0);
    vec4 mid = texture(texture0, uv);
    float r = texture(texture0, uv + split).r;
    float b = texture(texture0, uv - split).b;
    vec3 col = vec3(r, mid.g, b);

    float worst = remapped * step(0.5, fract(blockHash * 7.13));
    col = mix(col, col.gbr, worst);

    FragColor = vec4(col, mid.a * gate) * Color;
}
