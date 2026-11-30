#version 330 core
in vec2 vTexCoord;
out vec4 FragColor;

uniform sampler2D texture0;   // Raw GI (Half-Res)
uniform sampler2D uDepthMap;  // Scene Depth (Full-Res)
uniform sampler2D uNormalMap; // World Normals (Full-Res)

uniform vec2 uTexelSize;
uniform float uNear;
uniform float uFar;

const int SAMPLES = 24; 
const float RADIUS = 12.0;

float linearizeDepth(float d) {
    return (2.0 * uNear * uFar) / (uFar + uNear - (d * 2.0 - 1.0) * (uFar - uNear));
}

// Lower-discrepancy spiral pattern for better noise washing
vec2 getOffset(int i) {
    float angle = float(i) * 2.399963; // Golden angle
    float r = sqrt(float(i) + 0.5) / sqrt(float(SAMPLES));
    return vec2(cos(angle), sin(angle)) * r;
}

void main() {
    ivec2 ipos = ivec2(gl_FragCoord.xy);
    ivec2 gpos = ipos * 2;
    
    vec3 centerColor = texelFetch(texture0, ipos, 0).rgb;
    vec3 centerNormal = texelFetch(uNormalMap, gpos, 0).rgb;
    float centerDepth = linearizeDepth(texelFetch(uDepthMap, gpos, 0).r);
    
    vec3  sumColor = centerColor * 4.0;
    float sumWeight = 4.0;

    for (int i = 0; i < SAMPLES; i++) {
        vec2 offset = getOffset(i) * RADIUS * uTexelSize;
        vec2 uv = vTexCoord + offset;
        
        // Use Texture LOD 0 for sharpest bilateral rejection
        vec3  sampleNormal = texture(uNormalMap, uv).rgb;
        float sampleRawDepth = texture(uDepthMap, uv).r;
        float sampleDepth = linearizeDepth(sampleRawDepth);
        
        // Edge-stopping weights
        float depthWeight = exp(-abs(centerDepth - sampleDepth) * 15.0);
        float normalWeight = pow(max(dot(centerNormal, sampleNormal), 0.0), 32.0);
        float weight = depthWeight * normalWeight;
        
        if (weight > 0.001) {
            vec3 sampleColor = texture(texture0, uv).rgb;
            sumColor += sampleColor * weight;
            sumWeight += weight;
        }
    }
    
    FragColor = vec4(sumColor / sumWeight, 1.0);
}
