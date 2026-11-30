#version 330 core

in vec2 vTexCoord;
out vec4 FragColor;

uniform sampler2D texture0;      // Sharp high-res source
uniform sampler2D uBlurredMap;   // Blurred half-res source
uniform sampler2D uCocMap;       // Near/Far CoC mask

void main() {
    vec4 sharp = texture(texture0, vTexCoord);
    vec4 blurred = texture(uBlurredMap, vTexCoord);
    vec2 coc = texture(uCocMap, vTexCoord).rg;
    
    // Determine total blur mask (Near or Far)
    float blurMask = clamp(max(coc.r, coc.g), 0.0, 1.0);
    
    // We use a smooth transition to blend between the sharp and blurred buffers
    float alpha = smoothstep(0.01, 0.5, blurMask);
    
    // Final composite
    FragColor = vec4(mix(sharp.rgb, blurred.rgb, alpha), 1.0);
}
