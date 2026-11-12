#version 330 core
in vec2 vTexCoord;
in vec4 vColor;
out vec4 FragColor;
uniform sampler2D texture0; // Original scene
uniform sampler2D texture1; // Emissive bloom
uniform float uIntensity;

void main() {
    vec3 scene  = texture(texture0, vTexCoord).rgb;
    vec3 bloom  = texture(texture1, vTexCoord).rgb;
    // Purely additive - bloom on top of emissive areas only
    FragColor = vec4(scene + bloom * uIntensity, 1.0);
}
