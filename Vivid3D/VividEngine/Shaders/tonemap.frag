#version 330 core
in vec2 vTexCoord;
out vec4 FragColor;

uniform sampler2D texture0; // HDR Input

// Use a simple ACES-ish tonemapping for rich look
vec3 ACESFilm(vec3 x) {
    float a = 2.51;
    float b = 0.03;
    float c = 2.43;
    float d = 0.59;
    float e = 0.14;
    return clamp((x * (a * x + b)) / (x * (c * x + d) + e), 0.0, 1.0);
}

void main() {
    vec3 hdrColor = texture(texture0, vTexCoord).rgb;
    
    // Scale intensity (re-adding the mesh-shader multiplier)
    hdrColor *= 0.6;
    
    // Tonemapping
    vec3 result = ACESFilm(hdrColor);
    
    // Gamma Correction
    result = pow(result, vec3(1.0 / 2.2));
    
    FragColor = vec4(result, 1.0);
}
