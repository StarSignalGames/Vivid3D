#version 330 core
in vec2 vTexCoord;
out vec4 FragColor;

uniform sampler2D texture0;   // Lighting Buffer (Half-Res)
uniform sampler2D uDepthMap;  // Scene Depth (Full-Res)
uniform sampler2D uNormalMap; // World Normals (Full-Res)

uniform float uStep;          // 1, 2, 4, 8...
uniform float uNear;
uniform float uFar;

const float DEPTH_THRESHOLD = 0.05; 
const float NORMAL_THRESHOLD = 0.95;

float linearizeDepth(float d) {
    return (2.0 * uNear * uFar) / (uFar + uNear - (d * 2.0 - 1.0) * (uFar - uNear));
}

void main() {
    ivec2 res = textureSize(texture0, 0);
    ivec2 ipos = ivec2(gl_FragCoord.xy);
    ivec2 gpos = ipos * 2;
    
    vec3  centerNormal = texelFetch(uNormalMap, gpos, 0).rgb;
    float centerRawDepth = texelFetch(uDepthMap, gpos, 0).r;
    
    if (centerRawDepth >= 1.0) {
        FragColor = vec4(0.0);
        return;
    }

    float centerLinearDepth = linearizeDepth(centerRawDepth);
    vec3  centerColor = texelFetch(texture0, ipos, 0).rgb;
    
    // Balanced A-Trous Kernel (3x3)
    // Center: 1/4, Neighbors: 1/8, Corners: 1/16
    vec3  sumColor = centerColor * 4.0;
    float sumWeight = 4.0;
    
    int s = int(uStep);
    
    for (int x = -1; x <= 1; x++) {
        for (int y = -1; y <= 1; y++) {
            if (x == 0 && y == 0) continue;
            
            // EDGE HARDENING: Clamp sample position to keep energy within the screen
            ivec2 sampleIpos = clamp(ipos + ivec2(x, y) * s, ivec2(0), res - 1);
            ivec2 sampleGpos = sampleIpos * 2;
            
            vec3  sampleColor  = texelFetch(texture0, sampleIpos, 0).rgb;
            vec3  sampleNormal = texelFetch(uNormalMap, sampleGpos, 0).rgb;
            float sampleRawDepth = texelFetch(uDepthMap, sampleGpos, 0).r;
            float sampleLinearDepth = linearizeDepth(sampleRawDepth);
            
            float depthWeight  = exp(-abs(centerLinearDepth - sampleLinearDepth) / DEPTH_THRESHOLD);
            float normalWeight = pow(clamp(dot(centerNormal, sampleNormal), 0.0, 1.0), 32.0);
            
            // LUMA-AWARE POLISH: Blur high-brightness spots more aggressively
            float centerLuma = dot(centerColor, vec3(0.299, 0.587, 0.114));
            float sampleLuma = dot(sampleColor, vec3(0.299, 0.587, 0.114));
            float lumaWeight = exp(-abs(centerLuma - sampleLuma) / 1.0);
            
            // Spatial weights: Neighbors (2.0), Corners (1.0)
            float spatialWeight = (abs(x) + abs(y) > 1) ? 1.0 : 2.0;
            float weight = depthWeight * normalWeight * spatialWeight * lumaWeight;
            
            sumColor += sampleColor * weight;
            sumWeight += weight;
        }
    }
    
    FragColor = vec4(sumColor / sumWeight, 1.0);
}
