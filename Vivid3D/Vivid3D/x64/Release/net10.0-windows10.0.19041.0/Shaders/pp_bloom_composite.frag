#version 330 core
in vec2 vTexCoord;
in vec4 vColor;
out vec4 FragColor;
uniform sampler2D texture0; // Original
uniform sampler2D texture1; // Bloom
uniform float uIntensity;
void main() {
    vec3 hdrColor = texture(texture0, vTexCoord).rgb;      
    vec3 bloomColor = texture(texture1, vTexCoord).rgb;
    hdrColor += bloomColor * uIntensity; // additive blending
    FragColor = vec4(hdrColor, 1.0);
}
