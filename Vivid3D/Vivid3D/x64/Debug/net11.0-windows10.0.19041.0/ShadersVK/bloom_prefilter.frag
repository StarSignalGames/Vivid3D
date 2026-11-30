#version 450

// Full-res emissive capture: bloom mip0 matches RenderColor (see CreateBloomImages).
// Soft threshold + mild HDR overdrive so neon factors bloom harder than 1,1,1
// without flooding the whole framebuffer.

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
    ivec2 sp = clamp(outPx, ivec2(0), fullSize - ivec2(1));
    vec4 src = texelFetch(uSrcTexture, sp, 0);
    vec3 c = src.rgb;
    // vis_resolve writes alpha 0.5 for nodes that opted out of bloom (GraphNode.RenderInBloom off).
    if (abs(src.a - 0.5) < 0.02)
        c = vec3(0.0);

    float l = max(c.r, max(c.g, c.b));
    float knee = 0.06;
    float amount = smoothstep(push.uThreshold, push.uThreshold + knee, l);
    // Mild HDR punch above 1: l=1 → 1x, l=10 → ~2.3x, l=55 → ~4.6x (before Boost).
    float overdrive = 1.0 + log2(1.0 + max(l - 1.0, 0.0)) * 0.85;
    vec3 bloom = c * amount * push.uBoost * overdrive;
    outColor = vec4(min(bloom, vec3(8000.0)), 1.0);
}
