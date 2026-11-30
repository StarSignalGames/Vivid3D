#version 450

layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D uHalfSource;
layout(set = 0, binding = 1) uniform sampler2D uFullDepth;
layout(set = 0, binding = 2) uniform sampler2D uFullNormal;

layout(push_constant) uniform Constants {
    vec2 uFullResolution;
    vec2 uHalfResolution;
    int uSampleComponents; // 1 = depth-like (R), 4 = color-like
    int uDepthGuideScale;
    int uNormalGuideScale;
} push;

void main() {
    // Bilinear upscale half-res resolve targets to full-res G-buffer.
    // (Edge-aware upsample was removed — bilateral weights collapsed to black with bad guides.)
    vec2 uv = (gl_FragCoord.xy + 0.5) / push.uFullResolution;
    vec4 v = texture(uHalfSource, uv);
    if (push.uSampleComponents == 1) {
        outColor = vec4(v.r, 0.0, 0.0, 1.0);
    } else {
        outColor = v;
    }
}
