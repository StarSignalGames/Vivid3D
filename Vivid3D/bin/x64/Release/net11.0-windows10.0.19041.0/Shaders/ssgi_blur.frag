#version 330 core
in vec2 vTexCoord;
out vec4 FragColor;

uniform sampler2D texture0;   // Noisy SSGI Buffer
uniform sampler2D uDepthMap;  // Scene Depth
uniform sampler2D uNormalMap; // World Normals

uniform vec2  uTexelSize;
uniform float uRadius = 4.0;
uniform float uNear;
uniform float uFar;

// Thresholds in World-Space units (meters)
// Tighter thresholds to prevent "bloom" look on bright tiles
const float DEPTH_THRESHOLD = 0.05; 
const float NORMAL_THRESHOLD = 0.95;

float linearizeDepth(float d) {
    return (2.0 * uNear * uFar) / (uFar + uNear - (d * 2.0 - 1.0) * (uFar - uNear));
}

void main() {
    vec3  centerNormal = texture(uNormalMap, vTexCoord).rgb;
    float centerRawDepth = texture(uDepthMap, vTexCoord).r;
    
    if (centerRawDepth >= 0.9999) {
        FragColor = vec4(0.0);
        return;
    }

    float centerLinearDepth = linearizeDepth(centerRawDepth);
    vec4  result = vec4(0.0);
    float totalWeight = 0.0;
    
    for (int x = -3; x <= 3; x++) {
        for (int y = -3; y <= 3; y++) {
            vec2 offset = vec2(x, y) * uTexelSize * uRadius;
            vec2 sampleCoord = vTexCoord + offset;
            
            vec4  sampleColor  = texture(texture0, sampleCoord);
            vec3  sampleNormal = texture(uNormalMap, sampleCoord).rgb;
            float sampleRawDepth = texture(uDepthMap, sampleCoord).r;
            
            float sampleLinearDepth = linearizeDepth(sampleRawDepth);
            
            // Bilateral weight based on world-space distance (meters)
            float depthWeight  = exp(-abs(centerLinearDepth - sampleLinearDepth) / DEPTH_THRESHOLD);
            
            float normalWeight = clamp(dot(centerNormal, sampleNormal), 0.0, 1.0);
            normalWeight = pow(normalWeight, 8.0); // Sharpened normal threshold
            
            float distSq = float(x*x + y*y);
            float spatialWeight = exp(-distSq / (2.0 * 2.0)); 
            
            float weight = depthWeight * normalWeight * spatialWeight;
            
            result += sampleColor * weight;
            totalWeight += weight;
        }
    }
    
    FragColor = result / max(totalWeight, 0.0001);
}
