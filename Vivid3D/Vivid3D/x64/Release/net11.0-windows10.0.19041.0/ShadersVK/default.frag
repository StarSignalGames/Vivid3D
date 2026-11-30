#version 450
layout (location = 0) out vec4 FragColor;

layout (location = 0) in vec2 TexCoord;
layout (location = 1) in vec4 Color;

layout(binding = 0) uniform sampler2D texture0;

// Shared with vertex: mat4 at 0..63, HDR params at 64..79
layout(push_constant) uniform PushConstants {
    mat4 projection;
    float outputMode;    // 0 SDR, 1 scRGB, 2 HDR10
    float paperWhite;    // nits
    float uiBrightness;
    float contentHdr;    // 1 = texture already in present HDR space (SceneView)
} push;

vec3 SrgbToLinear(vec3 c) {
    bvec3 cutoff = lessThanEqual(c, vec3(0.04045));
    vec3 higher = pow((c + 0.055) / 1.055, vec3(2.4));
    vec3 lower = c / 12.92;
    return mix(higher, lower, cutoff);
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

void main()
{
    vec4 c = texture(texture0, TexCoord) * Color;
    int mode = int(push.outputMode + 0.5);

    // Already-encoded HDR content (SceneView) or SDR swapchain — pass through unchanged.
    if (push.contentHdr > 0.5 || mode == 0) {
        FragColor = c;
        return;
    }

    // Match SDR GUI appearance: UI was authored as sRGB display values (same as SDR path).
    // Decode to linear, then scale so SDR white (1.0) → paper white nits.
    // paper=80 + uiBrightness=1 ≈ identical to SDR; higher paper = same look, brighter.
    vec3 lin = SrgbToLinear(max(c.rgb, vec3(0.0)));
    float paper = max(push.paperWhite, 80.0);
    float uiScale = clamp(push.uiBrightness, 0.25, 1.5);
    float nitsScale = (paper / 80.0) * uiScale;

    if (mode == 1) {
        // scRGB: 1.0 ≈ 80 nits
        FragColor = vec4(lin * nitsScale, c.a);
    } else {
        // HDR10 PQ — same luminance intent as scRGB
        lin = Rec709ToRec2020(lin * paper * uiScale);
        FragColor = vec4(LinearToPq(lin / 10000.0), c.a);
    }
}
