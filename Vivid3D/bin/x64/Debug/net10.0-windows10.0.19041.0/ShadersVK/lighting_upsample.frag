#version 450

layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D uHalfLit;
layout(set = 0, binding = 1) uniform sampler2D uFullDepth;
layout(set = 0, binding = 2) uniform sampler2D uFullNormal;

layout(push_constant) uniform Constants {
    vec2 uFullResolution;
    vec2 uHalfResolution;
} push;

void main() {
    vec2 uv = (gl_FragCoord.xy + 0.5) / push.uFullResolution;
    outColor = vec4(texture(uHalfLit, uv).rgb, 1.0);
}
