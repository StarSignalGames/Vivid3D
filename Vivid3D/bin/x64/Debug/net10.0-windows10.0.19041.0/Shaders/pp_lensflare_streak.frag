#version 330 core
in vec2 vTexCoord;
out vec4 FragColor;

uniform sampler2D texture0;
uniform int uSamples;
uniform float uSpacing;
uniform vec3 uStreakColor;

void main() {
    vec3 result = vec3(0.0);
    
    for (int i = -uSamples; i <= uSamples; i++) {
        // Horizontal stretch
        vec2 offset = vec2(float(i) * uSpacing, 0.0);
        float weight = 1.0 - (abs(float(i)) / float(uSamples));
        // Exponential falloff for softer edges
        weight = pow(weight, 2.0);
        
        vec2 suv = vTexCoord + offset;
        if (suv.x >= 0.0 && suv.x <= 1.0) {
            result += texture(texture0, suv).rgb * weight;
        }
    }
    
    FragColor = vec4(result * uStreakColor, 1.0);
}
