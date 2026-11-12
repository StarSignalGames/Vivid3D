#version 330 core
out vec4 FragColor;

in vec2 vTexCoord;

uniform sampler2D uColorMap;
uniform sampler2D uDepthMap;
uniform sampler2D uVelocityMap;
uniform sampler2D uNeighborMaxMap;

uniform float uShutterAngle;
uniform float uStrength;
uniform int   uSampleCount;
uniform vec2  uTexelSize;
uniform int   uDebugMode;
uniform float uNear;
uniform float uFar;

float getDepth(vec2 uv) {
    return texture(uDepthMap, uv).r;
}

// Convert depth to view space linear meters
float linearize(float d) {
    float z = d * 2.0 - 1.0;
    return (2.0 * uNear * uFar) / (uFar + uNear - z * (uFar - uNear));
}

// Interleaved Gradient Noise (Industry Standard by Jorge Jimenez)
float InterleavedGradientNoise(vec2 uv) {
    vec3 magic = vec3(0.06711056, 0.00583715, 52.9829189);
    return fract(magic.z * fract(dot(uv, magic.xy)));
}

void main()
{
    if (uDebugMode == 1) { // Velocity Debug
        vec2 vel = texture(uVelocityMap, vTexCoord).rg;
        FragColor = vec4(abs(vel) * 20.0, 0.0, 1.0); // Amplified
        return;
    }
    if (uDebugMode == 2) { // NeighborMax Debug
        vec2 nmax = texture(uNeighborMaxMap, vTexCoord).rg;
        FragColor = vec4(abs(nmax) * 20.0, 0.0, 1.0);
        return;
    }

    // Velocity in UV space (per frame)
    float speedMult = uShutterAngle * uStrength * 5.0;
    
    vec2 neighborMax = texture(uNeighborMaxMap, vTexCoord).rg * speedMult;
    vec2 velocity    = texture(uVelocityMap, vTexCoord).rg * speedMult;
    
    // Convert to pixel/texel units for the weight formula
    vec2 neighborMaxPix = neighborMax / uTexelSize;
    vec2 velocityPix    = velocity / uTexelSize;
    
    float neighborMaxMagPix = length(neighborMaxPix);
    if (neighborMaxMagPix < 0.5) {
        FragColor = texture(uColorMap, vTexCoord);
        return;
    }

    float centerDepth = getDepth(vTexCoord);
    if (centerDepth >= 1.0) {
        FragColor = texture(uColorMap, vTexCoord); // Simple out for skybox
        return;
    }

    float centerDepthLin = linearize(centerDepth);
    
    // Use high-quality Interleaved Gradient Noise for dithering
    float jitter = InterleavedGradientNoise(gl_FragCoord.xy) - 0.5;
    
    float totalSamples = float(uSampleCount);
    float sumWeights = 1.0; 
    vec4 totalColor = texture(uColorMap, vTexCoord); 

    for (int i = 0; i < uSampleCount; i++)
    {
        float t = (float(i) + 0.5 + jitter) / float(uSampleCount) - 0.5;
        if (abs(t) < 0.01) continue; // Handle center separately

        vec2 offsetUV = vTexCoord + neighborMax * t;
        
        // Bounds Check: If OOB, allow it to be filled by the 'fillWeight' logic at the end
        if (any(lessThan(offsetUV, vec2(0.0))) || any(greaterThan(offsetUV, vec2(1.0)))) continue;

        vec4 sampleColor = texture(uColorMap, offsetUV);
        float sampleDepth = getDepth(offsetUV);
        float sampleDepthLin = linearize(sampleDepth);
        
        vec2 sampleVelPix = (texture(uVelocityMap, offsetUV).rg * speedMult) / uTexelSize;
        float distPix = length(neighborMaxPix * t);
        
        float depthDiff = centerDepthLin - sampleDepthLin;
        float fWeight = 0.0;
        float softDepthRange = 0.2; 

        if (depthDiff > softDepthRange) {
            // Case 1: Sample is foreground (Cube) over Center (Floor).
            // Cosine Shutter Curve: Smoother transition than linear falloff
            float distNorm = clamp(distPix * 2.0 / (length(sampleVelPix) + 0.01), 0.0, 1.0);
            float falloff = cos(distNorm * 1.570796); // Smooth PI/2 falloff
            fWeight = clamp(length(sampleVelPix) - distPix + 1.0, 0.0, 1.0) * falloff;
        } else if (depthDiff < -softDepthRange) {
            // Case 2: Center is foreground (Cube) sampling background (Floor).
            // Solidity fix: Deep-Masking 2.0 maintains object solidity.
            float overlap = clamp(length(velocityPix) - distPix + 1.0, 0.0, 1.0);
            fWeight = overlap * 0.02; // Slightly more aggressive for high-strength settings
        } else {
            // Case 3: Same depth layer.
            float localMotionPix = max(length(velocityPix), length(sampleVelPix));
            float distNorm = clamp(distPix * 2.0 / (localMotionPix + 0.01), 0.0, 1.0);
            float falloff = cos(distNorm * 1.570796);
            fWeight = clamp(localMotionPix - distPix + 1.0, 0.0, 1.0) * falloff;
        }
        
        totalColor += sampleColor * fWeight;
        sumWeights += fWeight;
    }

    // Fill remaining weight with original color to ensure stability and transparency
    float fillWeight = max(0.0, totalSamples - sumWeights);
    totalColor += texture(uColorMap, vTexCoord) * fillWeight;
    
    FragColor = totalColor / max(totalSamples, sumWeights);
}
