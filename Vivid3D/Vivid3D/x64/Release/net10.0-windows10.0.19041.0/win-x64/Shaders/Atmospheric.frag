#version 330 core
out vec4 FragColor;
in vec2 TexCoord;

uniform sampler2D texture0;
uniform float uTime;
uniform float uChrAbStrength; // 0.005 approx
uniform float uGrainStrength; // 0.05 approx
uniform float uVignetteStrength; // 0.5 approx

float hash(vec2 p) {
    p = fract(p * vec2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return fract(p.x * p.y);
}

void main() {
    // 1. Chromatic Aberration
    vec2 offset = vec2(uChrAbStrength, 0.0);
    float r = texture(texture0, TexCoord + offset).r;
    float g = texture(texture0, TexCoord).g;
    float b = texture(texture0, TexCoord - offset).b;
    vec3 color = vec3(r, g, b);

    // 2. Film Grain
    float grain = hash(TexCoord + fract(uTime)) * uGrainStrength;
    color += grain;

    // 3. Vignette
    vec2 center = vec2(0.5, 0.5);
    float dist = distance(TexCoord, center);
    float vignette = clamp(1.0 - (dist * uVignetteStrength), 0.0, 1.0);
    color *= vignette;

    FragColor = vec4(color, 1.0);
}
