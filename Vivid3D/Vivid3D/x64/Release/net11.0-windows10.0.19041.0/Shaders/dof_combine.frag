#version 330 core
out vec4 FragColor;
in vec2 vTexCoord;
in vec4 vColor;

uniform sampler2D texture0;    // Sharp source
uniform sampler2D uBlurredMap; // Blurred target (Bokeh)
uniform sampler2D uCocMap;     // Dilated CoC (R=Far, G=Near)

void main() {
    // V24: Sample both Near (Green) and Far (Red) masks
    vec2 coc = texture(uCocMap, vTexCoord).rg;
    float blurMask = clamp(max(coc.r, coc.g), 0.0, 1.0);
    
    vec4 sharp = texture(texture0, vTexCoord);
    vec4 blurred = texture(uBlurredMap, vTexCoord);
    
    // Smooth transition from sharp to blurred
    float alpha = smoothstep(0.01, 0.7, blurMask);
    
    // DIAGNOSTIC: Ignore safety check to see exactly what is in the blurred buffer.
    FragColor = vec4(mix(sharp.rgb, blurred.rgb, alpha), 1.0);
}
