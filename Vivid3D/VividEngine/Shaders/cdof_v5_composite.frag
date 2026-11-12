#version 330 core
out vec4 FragColor;
in vec2 vTexCoord;

uniform sampler2D uColorMap;
uniform sampler2D uBlurMap;
uniform sampler2D uCoCMap;
uniform int uDebugMode;

void main() {
    vec4 sharp = texture(uColorMap, vTexCoord);
    vec4 blurred = texture(uBlurMap, vTexCoord);
    float coc = texture(uCoCMap, vTexCoord).r;
    
    // Safety check for NaN or infinity which could cause black screens
    if (isnan(coc) || isinf(coc)) coc = 0.0;
    
    float weight = coc;
    
    vec4 result = mix(sharp, blurred, weight);
    
    // Diagnostic overrides
    if (uDebugMode == 1) { // Show CoC Mask
        result = vec4(coc, coc, coc, 1.0);
    } else if (uDebugMode == 2) { // Show Blur Only
        result = blurred;
    } else if (uDebugMode == 3) { // Show Linear Depth
        float rawDepth = texture(uCoCMap, vTexCoord).g; // LinearDepth * 0.01 (1.0 = 100m)
        result = vec4(rawDepth, rawDepth, rawDepth, 1.0);
    }
    
    FragColor = result;
}
