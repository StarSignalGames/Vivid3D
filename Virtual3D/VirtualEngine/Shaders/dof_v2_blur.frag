#version 330 core

in vec2 vTexCoord;
out vec4 FragColor;

uniform sampler2D texture0;
uniform sampler2D uCocMap;
uniform vec2 uDirection;
uniform float uBlurAmount;
uniform vec2 uTexelSize;

void main() {
    vec2 coc = texture(uCocMap, vTexCoord).rg;
    float spread = max(coc.r, coc.g) * uBlurAmount;
    
    // V2: Stabilized 1D Box Blur with CoC-aware weighting
    // Using a 7-tap filter for a good balance of quality and speed.
    vec4 accumulation = vec4(0.0);
    float totalWeight = 0.0;
    
    for (float i = -3.0; i <= 3.0; i++) {
        vec2 offset = uDirection * i * uTexelSize * (spread / 3.0);
        vec4 sampleColor = texture(texture0, vTexCoord + offset);
        
        // Weight by basic gaussian-ish curve
        float weight = 1.0 - abs(i) / 4.0;
        accumulation += sampleColor * weight;
        totalWeight += weight;
    }
    
    FragColor = accumulation / max(1e-4, totalWeight);
}
