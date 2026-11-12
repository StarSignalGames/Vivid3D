#version 330 core
out vec4 FragColor;
in vec2 vTexCoord;

uniform sampler2D texture0;
uniform sampler2D uCocMap;  
uniform vec2 uDirection;
uniform float uBlurAmount;
uniform vec2 uTexelSize;

#define MAX_SAMPLES 64 

void main() {
    vec2 coc = texture(uCocMap, vTexCoord).rg;
    float nearCoc = coc.g;
    float farCoc = coc.r;
    float blurRadius = (nearCoc + farCoc) * uBlurAmount;
    
    // V12: Hard-Stabilize - If blur is negligible, return source immediately.
    if (blurRadius < 0.2) {
        FragColor = texture(texture0, vTexCoord);
        return;
    }

    vec4 accumulation = vec4(0.0);
    float totalWeight = 0.0;
    
    // V12: Adaptive step density. 
    // We aim for approx 1.5 samples per texel to ensure solidity and avoid gaps.
    int baseSamples = int(clamp(blurRadius * 2.0, 4.0, float(MAX_SAMPLES)));
    float stepDelta = (2.0 * blurRadius) / float(baseSamples);
    
    for (int i = 0; i <= baseSamples; i++) {
        float offset = -blurRadius + (float(i) * stepDelta);
        vec2 uv = vTexCoord + uDirection * (offset * uTexelSize);
        
        // Safety: Clamp UV to [0, 1] explicitly even if using ClampToEdge.
        uv = clamp(uv, 0.0, 1.0);
        vec4 col = texture(texture0, uv);
        
        // V21: Weighting by luminance and NaN check
        if (!any(isnan(col.rgb)) && !any(isinf(col.rgb))) {
            // Slight weighting bias towards the center (Gaussian-ish but fast)
            float distNorm = abs(offset / max(1.0, blurRadius));
            float w = 1.0 - distNorm * 0.5; 
            
            // HDR "Pop" - give more weight to bright highlights
            float lum = dot(col.rgb, vec3(0.2126, 0.7152, 0.0722));
            w *= 1.0 + smoothstep(0.8, 1.0, lum) * 5.0;
            
            accumulation.rgb += col.rgb * w;
            totalWeight += w;
        }
    }
    
    if (totalWeight > 0.001) {
        FragColor = vec4(accumulation.rgb / totalWeight, 1.0);
    } else {
        // Fallback to center pixel if all neighbors were invalid
        FragColor = vec4(texture(texture0, vTexCoord).rgb, 1.0);
    }
    
    // FINAL SAFETY: Prevent propagation of NaNs into the combine pass.
    if (any(isnan(FragColor)) || any(isinf(FragColor))) {
        FragColor = texture(texture0, vTexCoord);
    }
}
