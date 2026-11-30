#version 330 core
in vec2 vTexCoord;
out vec4 FragColor;

uniform sampler2D texture0; // Thresholded/Bloom input
uniform int uGhostCount;
uniform float uGhostSpacing;
uniform vec3 uFlareColor;

void main() {
    vec2 uv = vTexCoord;
    vec2 center = vec2(0.5);
    
    // Classic mirrored sampling
    // Light at (0.1, 0.1) should produce ghosts around (0.9, 0.9)
    vec2 flipped_uv = vec2(1.0) - uv;
    vec2 ghostVec = (center - flipped_uv) * uGhostSpacing;
    
    vec3 result = vec3(0.0);
    
    // 1. Ghosts
    for (int i = 0; i < uGhostCount; i++) {
        vec2 suv = flipped_uv + ghostVec * float(i);
        
        if (suv.x >= 0.0 && suv.x <= 1.0 && suv.y >= 0.0 && suv.y <= 1.0) {
            vec3 ghost = texture(texture0, suv).rgb;
            
            // Radial falloff (fade near screen edges)
            float dist = length(center - suv);
            float weight = pow(1.0 - clamp(dist / 0.707, 0.0, 1.0), 5.0);
            
            // Vary intensity per ghost
            float i_weight = 1.0 - (float(i) / float(uGhostCount));
            result += ghost * weight * i_weight;
        }
    }
    
    // 2. Halo
    // Use the vector from center to the mirrored light position
    vec2 toCenter = center - flipped_uv;
    float distToCenter = length(toCenter);
    if (distToCenter > 0.001) {
        vec2 haloVec = normalize(toCenter) * 0.45;
        vec2 haloUV = flipped_uv + haloVec;
        
        if (haloUV.x >= 0.0 && haloUV.x <= 1.0 && haloUV.y >= 0.0 && haloUV.y <= 1.0) {
            float distFromHaloCenter = length(center - haloUV);
            float haloWeight = smoothstep(0.45 + 0.1, 0.45, distFromHaloCenter) * 
                               smoothstep(0.45 - 0.1, 0.45, distFromHaloCenter);
            result += texture(texture0, haloUV).rgb * haloWeight * 0.5;
        }
    }

    // 3. Chromatic Aberration (Optional but nice)
    // Simply sampling RGB with slight offsets
    vec2 caOffset = normalize(center - uv) * 0.005;
    float r = texture(texture0, flipped_uv + ghostVec * 2.0 + caOffset).r;
    float g = texture(texture0, flipped_uv + ghostVec * 2.0).g;
    float b = texture(texture0, flipped_uv + ghostVec * 2.0 - caOffset).b;
    result += vec3(r, g, b) * 0.1;

    FragColor = vec4(result * uFlareColor, 1.0);
}
