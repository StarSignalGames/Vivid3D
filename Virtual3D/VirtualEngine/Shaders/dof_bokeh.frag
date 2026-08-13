#version 330 core
out vec4 FragColor;
in vec2 vTexCoord;

uniform sampler2D uColorMap;
uniform sampler2D uCocMap; 
uniform float uBlurAmount;
uniform vec2 uTexelSize;
uniform bool uUsePhysicalLens;
uniform int uBladeCount;

#define PI 3.14159265359
#define SAMPLE_COUNT 64

// Pseudo-random function for per-pixel rotation and radial jitter
float InterleavedGradientNoise(vec2 uv) {
    vec3 magic = vec3(0.06711056, 0.00583715, 52.9829189);
    return fract(magic.z * fract(dot(uv, magic.xy)));
}

vec2 Rotate(vec2 v, float angle) {
    float s = sin(angle);
    float c = cos(angle);
    return vec2(v.x * c - v.y * s, v.x * s + v.y * c);
}

vec2 GetSamplePoint(int i) {
    // Using a slightly more jittered golden angle distribution
    float theta = 2.0 * PI * float(i) * (3.0 - sqrt(5.0)); 
    float r = sqrt(float(i) / float(SAMPLE_COUNT));
    return vec2(cos(theta), sin(theta)) * r;
}

float GetBladeWeight(vec2 p, int n) {
    if (n < 3) return 1.0;
    float angle = atan(p.y, p.x) + PI;
    float sector = 2.0 * PI / float(n);
    float cosPart = cos(angle - sector * floor(angle / sector + 0.5));
    if (abs(cosPart) < 0.0001) return 1.0;
    return cos(sector * 0.5) / cosPart;
}

void main() {
    vec2 coc = texture(uCocMap, vTexCoord).rg;
    float nearCoc = coc.g;
    float farCoc = coc.r;
    float blurRadius = (nearCoc + farCoc) * uBlurAmount;
    
    if (blurRadius < 0.1) {
        FragColor = texture(uColorMap, vTexCoord);
        return;
    }

    vec4 accumulation = vec4(0.0);
    float totalWeight = 0.0;
    
    // Per-pixel noise for rotation AND radial jitter
    float noise = InterleavedGradientNoise(gl_FragCoord.xy);
    float rotation = noise * 2.0 * PI;
    // Radial jitter helps fill the gaps by slightly pushing samples inwards/outwards
    float radialJitter = (noise - 0.5) * 0.15; 

    for (int i = 0; i < SAMPLE_COUNT; i++) {
        vec2 offset = GetSamplePoint(i);
        
        // Apply rotation jitter
        offset = Rotate(offset, rotation);
        
        // Apply radial jitter
        float dist = length(offset); 
        offset *= (1.0 + radialJitter);
        
        if (uUsePhysicalLens) {
            offset *= GetBladeWeight(offset, uBladeCount);
        }
        
        vec2 sampleUv = vTexCoord + offset * blurRadius * uTexelSize;
        vec4 col = texture(uColorMap, sampleUv);
        
        // Bokeh V2: Edge Highlight
        float edgeBoost = 1.0 + smoothstep(0.8, 1.0, dist) * 0.6;
        
        // Bokeh V2: Bleeding Correction (Now multi-channel aware)
        vec2 sCoc = texture(uCocMap, sampleUv).rg;
        float sampleBlurRadius = (sCoc.r + sCoc.g) * uBlurAmount;
        
        // Coverage weighting
        float weight = smoothstep(dist - 0.1, dist + 0.1, sampleBlurRadius / (blurRadius + 0.001));
        
        // HDR Weighting (Bokeh Pop)
        float luminance = dot(col.rgb, vec3(0.2126, 0.7152, 0.0722));
        weight *= 1.0 + clamp(max(0.0, luminance - 0.9), 0.0, 1.0) * 15.0;
        weight *= edgeBoost;
        
        accumulation += col * weight;
        totalWeight += weight;
    }
    
    if (totalWeight > 0.01) {
        FragColor = accumulation / totalWeight;
    } else {
        FragColor = texture(uColorMap, vTexCoord);
    }
    
    if (any(isnan(FragColor)) || any(isinf(FragColor))) {
        FragColor = vec4(0.0, 0.0, 0.0, 1.0);
    }
}
