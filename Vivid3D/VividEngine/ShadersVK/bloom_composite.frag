#version 450

// Additive bloom onto an already-loaded scene color (LoadOp.Load + One+One blend).

layout(location = 0) in vec2 vTexCoord;
layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D uBloomTexture;
layout(push_constant) uniform Push {
    vec2 uResolution;
    float uIntensity;
    float uPad0;
} push;

void main()
{
    vec2 uv = (gl_FragCoord.xy + 0.5) / max(push.uResolution, vec2(1.0));
    vec3 bloom = texture(uBloomTexture, uv).rgb;
    outColor = vec4(bloom * push.uIntensity, 1.0);
}
