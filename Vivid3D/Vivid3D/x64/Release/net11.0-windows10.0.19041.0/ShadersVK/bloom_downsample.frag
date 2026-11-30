#version 450

// Dual-filter bloom downsample (Jorge Jimenez / CoD AW, SIGGRAPH 2014).

layout(location = 0) in vec2 vTexCoord;
layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D uSrcTexture;
layout(push_constant) uniform Push {
    vec2 uSrcResolution;
    vec2 uDstResolution;
    float uBoost;
    float uPad0;
} push;

void main()
{
    vec2 uv = (gl_FragCoord.xy + 0.5) / push.uDstResolution;
    vec2 texel = 1.0 / push.uSrcResolution;
    float x = texel.x;
    float y = texel.y;

    vec3 a = texture(uSrcTexture, uv + vec2(-2.0 * x,  2.0 * y)).rgb;
    vec3 b = texture(uSrcTexture, uv + vec2( 0.0,       2.0 * y)).rgb;
    vec3 c = texture(uSrcTexture, uv + vec2( 2.0 * x,  2.0 * y)).rgb;

    vec3 d = texture(uSrcTexture, uv + vec2(-2.0 * x,  0.0)).rgb;
    vec3 e = texture(uSrcTexture, uv + vec2( 0.0,       0.0)).rgb;
    vec3 f = texture(uSrcTexture, uv + vec2( 2.0 * x,  0.0)).rgb;

    vec3 g = texture(uSrcTexture, uv + vec2(-2.0 * x, -2.0 * y)).rgb;
    vec3 h = texture(uSrcTexture, uv + vec2( 0.0,      -2.0 * y)).rgb;
    vec3 i = texture(uSrcTexture, uv + vec2( 2.0 * x, -2.0 * y)).rgb;

    vec3 j = texture(uSrcTexture, uv + vec2(-x,  y)).rgb;
    vec3 k = texture(uSrcTexture, uv + vec2( x,  y)).rgb;
    vec3 l = texture(uSrcTexture, uv + vec2(-x, -y)).rgb;
    vec3 m = texture(uSrcTexture, uv + vec2( x, -y)).rgb;

    vec3 downsample = e * 0.125;
    downsample += (a + c + g + i) * 0.03125;
    downsample += (b + d + f + h) * 0.0625;
    downsample += (j + k + l + m) * 0.125;

    outColor = vec4(downsample * max(push.uBoost, 1.0), 1.0);
}
