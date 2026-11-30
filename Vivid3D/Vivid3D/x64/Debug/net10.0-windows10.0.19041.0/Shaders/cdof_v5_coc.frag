#version 330 core
out vec4 FragColor;
in vec2 vTexCoord;

uniform sampler2D uDepthMap;
uniform float uNear;
uniform float uFar;
uniform float uFocusPoint; // Distance from camera in meters
uniform float uFocusRange; // Distance over which blur ramps from 0 to 1

float linearize(float d) {
    float z = d * 2.0 - 1.0;
    return (2.0 * uNear * uFar) / (uFar + uNear - z * (uFar - uNear));
}

void main() {
    float depth = texture(uDepthMap, vTexCoord).r;
    
    // Smoothly handle the sky as infinite distance
    float linearDepth = (depth >= 0.9999) ? uFar : linearize(depth);
    
    // SIMPLE ARTISTIC COC
    // coc = (distance from focus point) / (range to full blur)
    float coc = abs(linearDepth - uFocusPoint) / max(0.001, uFocusRange);
    
    // Clamp to 0..1 to define the blur mask
    float normalizedCoC = clamp(coc, 0.0, 1.0);
    
    // Pass CoC in Red, and Raw Linear Depth in Green (diagnostic)
    FragColor = vec4(normalizedCoC, linearDepth * 0.01, 0.0, 1.0);
}
