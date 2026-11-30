#version 330 core
in vec2 vTexCoord;
out vec4 FragColor;

uniform sampler2D texture0;           // Original HDR Scene
uniform sampler2D uBlurredReflection; // Output from ssr_blur.frag

void main() {
    vec3 base = texture(texture0, vTexCoord).rgb;
    vec3 refl = texture(uBlurredReflection, vTexCoord).rgb;
    FragColor = vec4(base + refl, 1.0);
}
