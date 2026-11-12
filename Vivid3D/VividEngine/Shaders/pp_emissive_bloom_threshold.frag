#version 330 core
in vec2 vTexCoord;
in vec4 vColor;
out vec4 FragColor;
uniform sampler2D texture0;
uniform float uThreshold; // Minimum brightness to consider emissive (e.g. 1.5, sky-high for HDR)

void main() {
    vec3 col = texture(texture0, vTexCoord).rgb;
    // Luminance-weighed check. Values > 1.0 are "over-bright" emissives since scene is LDR 0-1 for regular lit objects.
    float brightness = dot(col, vec3(0.2126, 0.7152, 0.0722));
    float knee = 0.1; // Soft knee to avoid harsh cut
    float amount = smoothstep(uThreshold - knee, uThreshold + knee, brightness);
    FragColor = vec4(col * amount, 1.0);
}
