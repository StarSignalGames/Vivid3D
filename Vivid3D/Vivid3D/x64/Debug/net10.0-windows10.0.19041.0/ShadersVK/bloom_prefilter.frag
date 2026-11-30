#version 450

// Half-res emissive capture: 2x2 max-downsample from full-res resolve output + soft threshold.

layout(location = 0) in vec2 vTexCoord;
layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D uSrcTexture;
layout(push_constant) uniform Push {
    vec2 uSrcFullResolution;
    float uBoost;
    float uThreshold;
} push;

void main()
{
    ivec2 outPx = ivec2(gl_FragCoord.xy);
    ivec2 fullSize = max(ivec2(push.uSrcFullResolution), ivec2(1));
    ivec2 fullPx = outPx * 2;

    vec3 c = vec3(0.0);
    for (int dy = 0; dy < 2; ++dy) {
        for (int dx = 0; dx < 2; ++dx) {
            ivec2 sp = min(fullPx + ivec2(dx, dy), fullSize - ivec2(1));
            c = max(c, texelFetch(uSrcTexture, sp, 0).rgb);
        }
    }

    float l = max(c.r, max(c.g, c.b));
    float knee = 0.04;
    float amount = smoothstep(push.uThreshold - knee, push.uThreshold + knee, l);
    outColor = vec4(c * amount * push.uBoost, 1.0);
}
