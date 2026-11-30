#version 330 core
in vec2 vTexCoord;
out vec4 FragColor;

uniform sampler2D texture0; // Original Scene
uniform sampler2D texture1; // Generated Flare
uniform float uIntensity;

void main() {
    vec3 sceneColor = texture(texture0, vTexCoord).rgb;
    vec3 flareColor = texture(texture1, vTexCoord).rgb;
    
    // Additive blend with intensity control
    FragColor = vec4(sceneColor + flareColor * uIntensity, 1.0);
}
