#version 330 core
in vec2 vTexCoord;
out vec4 FragColor;

uniform sampler2D texture0;   // Isolated reflection
uniform sampler2D uDepthMap;  // Scene Depth
uniform sampler2D uNormalMap; // World Normals
uniform sampler2D uPropsMap;  // R: Roughness

uniform vec2  uTexelSize;
uniform float uRadius = 4.0;

const float DEPTH_THRESHOLD = 0.05;
const float NORMAL_THRESHOLD = 0.8;

void main() {
    float centerRoughness = texture(uPropsMap, vTexCoord).r;
    
    if (centerRoughness < 0.05) {
        FragColor = texture(texture0, vTexCoord);
        return;
    }

    vec3  centerNormal = texture(uNormalMap, vTexCoord).rgb;
    float centerDepth  = texture(uDepthMap, vTexCoord).r;
    
    vec4  result = vec4(0.0);
    float totalWeight = 0.0;
    
    // Scale radius by roughness
    float blurRadius = uRadius * centerRoughness;
    
    for (int x = -2; x <= 2; x++) {
        for (int y = -2; y <= 2; y++) {
            vec2 offset = vec2(x, y) * uTexelSize * blurRadius;
            vec2 sampleCoord = vTexCoord + offset;
            
            vec4  sampleColor  = texture(texture0, sampleCoord);
            vec3  sampleNormal = texture(uNormalMap, sampleCoord).rgb;
            float sampleDepth  = texture(uDepthMap, sampleCoord).r;
            
            float depthWeight  = 1.0 - clamp(abs(centerDepth - sampleDepth) / DEPTH_THRESHOLD, 0.0, 1.0);
            float normalWeight = clamp(dot(centerNormal, sampleNormal), 0.0, 1.0);
            normalWeight = pow(normalWeight, 16.0);
            
            float weight = depthWeight * normalWeight;
            
            result += sampleColor * weight;
            totalWeight += weight;
        }
    }
    
    FragColor = result / max(totalWeight, 0.001);
}
