#version 450

layout(location = 0) in vec2 vTexCoord;
layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D uHdrScene;

layout(push_constant) uniform ToneMapPush {
    float uExposure;
    float uContrast;
    float uSaturation;
    float uPad0;
} push;

// Narkowicz ACES fitted curve. Input is scene-linear HDR; output is display-linear.
vec3 ACESFilm(vec3 x) {
    const float a = 2.51;
    const float b = 0.03;
    const float c = 2.43;
    const float d = 0.59;
    const float e = 0.14;
    return clamp((x * (a * x + b)) / (x * (c * x + d) + e), 0.0, 1.0);
}

void main() {
    vec3 color = max(texture(uHdrScene, vTexCoord).rgb, vec3(0.0));
    color *= max(push.uExposure, 0.0);
    color = pow(color, vec3(1.0 / max(push.uContrast, 0.01)));
    color = ACESFilm(color);
    float luminance = dot(color, vec3(0.2126, 0.7152, 0.0722));
    color = mix(vec3(luminance), color, max(push.uSaturation, 0.0));
    // The SDR target is UNORM (not an sRGB attachment), so encode explicitly.
    color = pow(color, vec3(1.0 / 2.2));
    outColor = vec4(color, 1.0);
}
