#version 330 core

in vec2 vTexCoord;
out vec4 FragColor;

uniform sampler2D texture0;      // Scene
uniform sampler2D uDepthMap;     // G-Buffer Depth
uniform float uNear;
uniform float uFar;
uniform float uFocusPoint;
uniform float uFocusRange;
uniform float uFocusThickness;
uniform float uBlurAmount;
uniform vec2 uTexelSize;

// Poisson Disk for 16-tap bokeh
const vec2 POISSON_DISK[16] = vec2[](
    vec2(-0.94201624, -0.39906216), vec2(0.94558609, -0.76890725),
    vec2(-0.094184101, -0.92938870), vec2(0.34495938, 0.29387760),
    vec2(-0.91588581, 0.45771432), vec2(-0.81544232, -0.87912464),
    vec2(-0.38204462, 0.62463220), vec2(0.12123577, 0.25548456),
    vec2(0.51305270, 0.64061214), vec2(0.17122895, -0.61985850),
    vec2(0.27061325, -0.21169281), vec2(-0.95733797, -0.16133749),
    vec2(-0.45527911, -0.45330383), vec2(0.56221060, -0.71606885),
    vec2(-0.040733051, 0.93810349), vec2(0.64133972, 0.54061865)
);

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
    float centerDepth = GetLinearDepth(vTexCoord);
    float coc = GetCoC(centerDepth);
    
    // Perform blur
    vec4 accumulation = vec4(0.0);
    float spread = coc * uBlurAmount;
    
    for (int i = 0; i < 16; i++) {
        vec2 offset = POISSON_DISK[i] * spread * uTexelSize;
        accumulation += texture(texture0, vTexCoord + offset);
    }
    
    FragColor = accumulation / 16.0;
}
