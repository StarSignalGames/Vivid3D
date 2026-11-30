#version 450

// Dual-filter bloom upsample — 3x3 tent filter, radius in source pixels.

layout(location = 0) in vec2 vTexCoord;
layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D uSrcTexture;
layout(push_constant) uniform Push {
    float uFilterRadius;
    float uPad0;
    vec2 uSrcResolution;
    vec2 uDstResolution;
} push;

void main()
{
    vec2 uv = (gl_FragCoord.xy + 0.5) / push.uDstResolution;
    float x = push.uFilterRadius / push.uSrcResolution.x;
    float y = push.uFilterRadius / push.uSrcResolution.y;

    vec3 a = texture(uSrcTexture, uv + vec2(-x,  y)).rgb;
    vec3 b = texture(uSrcTexture, uv + vec2( 0,  y)).rgb;
    vec3 c = texture(uSrcTexture, uv + vec2( x,  y)).rgb;

    vec3 d = texture(uSrcTexture, uv + vec2(-x,  0)).rgb;
    vec3 e = texture(uSrcTexture, uv + vec2( 0,  0)).rgb;
    vec3 f = texture(uSrcTexture, uv + vec2( x,  0)).rgb;

    vec3 g = texture(uSrcTexture, uv + vec2(-x, -y)).rgb;
    vec3 h = texture(uSrcTexture, uv + vec2( 0, -y)).rgb;
    vec3 i = texture(uSrcTexture, uv + vec2( x, -y)).rgb;

    vec3 upsample = e * 4.0;
    upsample += (b + d + f + h) * 2.0;
    upsample += (a + c + g + i);
    upsample *= (1.0 / 16.0);

    outColor = vec4(upsample, 1.0);
}
