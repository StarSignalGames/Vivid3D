#version 450

layout(location = 0) in vec2 vTexCoord;
layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D uHdrScene;

layout(push_constant) uniform ToneMapPush {
    float uExposure;
    float uContrast;
    float uSaturation;
    float uOutputMode;   // 0 = SDR sRGB, 1 = scRGB linear, 2 = HDR10 PQ
    float uPaperWhite;   // nits (Windows SDR reference white, typically ~200)
    float uMaxNits;      // peak nits
    float uApplyAces;    // 1 = ACES film curve (ACES Tone Mapping PP); 0 = linear present resolve
    float uPad2;
} push;

// Narkowicz ACES fitted curve — SDR / LDR (display-linear 0..1).
vec3 ACESFilm(vec3 x) {
    const float a = 2.51;
    const float b = 0.03;
    const float c = 2.43;
    const float d = 0.59;
    const float e = 0.14;
    return clamp((x * (a * x + b)) / (x * (c * x + d) + e), 0.0, 1.0);
}

// Narkowicz ACES RRT+ODT fit for ~1000-nit scRGB (1.0 ≈ 80 nits, ~12.5 ≈ 1000 nits).
// https://knarkowicz.wordpress.com/2016/08/31/hdr-display-first-steps/
vec3 ACESFilmHdrScrgb(vec3 x) {
    x *= 0.6;
    const float a = 15.8;
    const float b = 2.12;
    const float c = 1.2;
    const float d = 5.92;
    const float e = 1.9;
    return (x * (a * x + b)) / (x * (c * x + d) + e);
}

vec3 Rec709ToRec2020(vec3 c) {
    const mat3 m = mat3(
        0.6274040, 0.0690970, 0.0163916,
        0.3292820, 0.9195400, 0.0880132,
        0.0433136, 0.0113612, 0.8955950
    );
    return m * c;
}

vec3 LinearToPq(vec3 L) {
    const float m1 = 2610.0 / 4096.0 / 4.0;
    const float m2 = 2523.0 / 4096.0 * 128.0;
    const float c1 = 3424.0 / 4096.0;
    const float c2 = 2413.0 / 4096.0 * 32.0;
    const float c3 = 2392.0 / 4096.0 * 32.0;
    vec3 Lp = pow(max(L, vec3(0.0)), vec3(m1));
    return pow((c1 + c2 * Lp) / (1.0 + c3 * Lp), vec3(m2));
}

void main() {
    vec3 color = max(texture(uHdrScene, vTexCoord).rgb, vec3(0.0));
    color *= max(push.uExposure, 0.0);
    color = pow(color, vec3(1.0 / max(push.uContrast, 0.01)));

    bool aces = push.uApplyAces >= 0.5;
    int mode = int(push.uOutputMode + 0.5);
    if (mode == 1 || mode == 2) {
        float paper = max(push.uPaperWhite, 80.0);
        float peak = max(push.uMaxNits, paper);

        vec3 scrgb = aces ? ACESFilmHdrScrgb(color) : color;
        scrgb *= (paper / 80.0);
        scrgb = min(scrgb, vec3(peak / 80.0));

        float luminance = dot(scrgb, vec3(0.2126, 0.7152, 0.0722));
        scrgb = mix(vec3(luminance), scrgb, max(push.uSaturation, 0.0));

        if (mode == 1) {
            outColor = vec4(scrgb, 1.0);
        } else {
            vec3 nits = Rec709ToRec2020(scrgb * 80.0);
            outColor = vec4(LinearToPq(nits / 10000.0), 1.0);
        }
        return;
    }

    // SDR UNORM — ACES only when the ACES Tone Mapping PP is enabled.
    if (aces)
        color = ACESFilm(color);
    else
        color = clamp(color, 0.0, 1.0);
    float luminance = dot(color, vec3(0.2126, 0.7152, 0.0722));
    color = mix(vec3(luminance), color, max(push.uSaturation, 0.0));
    color = pow(color, vec3(1.0 / 2.2));
    outColor = vec4(color, 1.0);
}
