#version 330 core
out vec4 FragColor;
in vec2 vTexCoord;

uniform sampler2D uColorMap;
uniform sampler2D uCoCMap;
uniform float     uBlurAmount;
uniform vec2      uTexelSize;

// V6.1: Stable Uniform Radial Blur
// Removed Bokeh Intensity/Highlight weighting as requested.
// This is now a pure 'creamy' blur that doesn't cause artifacts or white blobs.
const float PI = 3.14159265;
const int RINGS = 5;
const int SAMPLES_PER_RING = 12;

float InterleavedGradientNoise(vec2 uv) {
    vec3 magic = vec3(0.06711056, 0.00583715, 52.9829189);
    return fract(magic.z * fract(dot(uv, magic.xy)));
}

void main() {
    float centerCoC = texture(uCoCMap, vTexCoord).r;
    
    // Safety check: if perfectly in focus, return sharp
    if (centerCoC < 0.001) {
        FragColor = texture(uColorMap, vTexCoord);
        return;
    }

    float maxRadius = centerCoC * uBlurAmount;
    float dither = InterleavedGradientNoise(gl_FragCoord.xy);
    float baseAngle = dither * PI * 2.0;

    vec4 totalColor = vec4(0.0);
    float totalWeight = 0.0;

    for (int i = 1; i <= RINGS; i++) {
        float ringRadius = float(i) / float(RINGS);
        float samples = float(i) * float(SAMPLES_PER_RING);
        
        for (int j = 0; j < samples; j++) {
            float angle = baseAngle + (float(j) / samples) * PI * 2.0;
            vec2 offset = vec2(cos(angle), sin(angle)) * ringRadius * maxRadius * uTexelSize;
            vec2 sampleUV = vTexCoord + offset;
            
            vec4 col = texture(uColorMap, sampleUV);
            float coc = texture(uCoCMap, sampleUV).r;
            
            // Standard CoC Weighting: Ensures that blur edges are smooth
            // but doesn't over-amplify bright pixels.
            float weight = max(coc, 0.01);
            
            totalColor += col * weight;
            totalWeight += weight;
        }
    }

    FragColor = totalColor / max(totalWeight, 0.001);
}
