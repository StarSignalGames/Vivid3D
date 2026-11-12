#version 330 core

in vec2 vTexCoord;
out vec4 FragColor;

uniform sampler2D texture0;      // Sharp high-res source
uniform sampler2D uBlurredMap;   // Blurred half-res source
uniform sampler2D uDepthMap;     // For re-calculating CoC mask
uniform float uNear;
uniform float uFar;
uniform float uFocusPoint;
uniform float uFocusRange;
uniform float uFocusThickness;

float GetLinearDepth(vec2 uv) {
    float depth = texture(uDepthMap, uv).r;
    float z = depth * 2.0 - 1.0; 
    return (2.0 * uNear * uFar) / (uFar + uNear - z * (uFar - uNear));
}

float GetCoC(float depth) {
    float dist = abs(depth - uFocusPoint);
    float falloff = smoothstep(uFocusThickness, uFocusThickness + uFocusRange, dist);
    return falloff;
}

void main() {
    vec4 sharp = texture(texture0, vTexCoord);
    vec4 blurred = texture(uBlurredMap, vTexCoord);
    
    float depth = GetLinearDepth(vTexCoord);
    float coc = GetCoC(depth);
    
    // Smoothly blend based on CoC
    // We use a slight offset to ensure the sharp center is perfectly crisp
    float alpha = smoothstep(0.05, 0.5, coc);
    
    FragColor = vec4(mix(sharp.rgb, blurred.rgb, alpha), 1.0);
}
