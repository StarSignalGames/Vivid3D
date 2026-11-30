#version 330 core
out vec4 FragColor;

in vec2 vTexCoord;

uniform sampler2D uColorMap;
uniform sampler2D uDepthMap;
uniform sampler2D uVelocityMap;
uniform sampler2D uDilatedVelocityMap;

uniform float uShutterAngle;
uniform float uStrength;
uniform int   uSampleCount;
uniform vec2  uTexelSize;
uniform float uNear;
uniform float uFar;
uniform float uFpsScale;

float getDepth(vec2 uv) {
    return texture(uDepthMap, uv).r;
}

float linearize(float d) {
    float z = d * 2.0 - 1.0;
    return (2.0 * uNear * uFar) / (uFar + uNear - z * (uFar - uNear));
}

// Interleaved Gradient Noise
float IGN(vec2 uv) {
    vec3 magic = vec3(0.06711056, 0.00583715, 52.9829189);
    return fract(magic.z * fract(dot(uv, magic.xy)));
}

void main()
{
    float speedMult = uShutterAngle * uStrength * uFpsScale;
    
    // 1. Fetch Motion Guides
    vec2  vC = texture(uVelocityMap, vTexCoord).rg * speedMult;
    float vCMag = length(vC / uTexelSize);
    
    // vMax comes from the dilated map - it tells us the maximum nearby motion influence
    vec2  vMax = texture(uDilatedVelocityMap, vTexCoord).rg * speedMult;
    float vMaxMag = length(vMax / uTexelSize);

    // NUCLEAR STATIONARY BYPASS
    // (If there is literally no motion in the immediate neighborhood, just return)
    if (vMaxMag < 0.25) {
        FragColor = texture(uColorMap, vTexCoord);
        return;
    }

    float zC = linearize(getDepth(vTexCoord));
    if (zC > uFar * 0.99) { // Skybox
        FragColor = texture(uColorMap, vTexCoord);
        return;
    }

    // 2. Setup Gatherer
    const float PI = 3.14159265;
    float noise = IGN(gl_FragCoord.xy);
    
    vec4  totalColor = texture(uColorMap, vTexCoord);
    float totalWeight = 1.0;
    
    // We sample along the line defined by vMax
    // Using a stochastic jitter to hide banding
    int samples = max(12, uSampleCount);
    for (int i = 0; i < samples; i++)
    {
        float t = (float(i) + noise) / float(samples) - 0.5;
        if (abs(t) < 0.01) continue;

        vec2  uvS = vTexCoord + vMax * t;
        if (any(lessThan(uvS, vec2(0.0))) || any(greaterThan(uvS, vec2(1.0)))) continue;

        float dist = abs(t) * vMaxMag;
        float zS = linearize(getDepth(uvS));
        vec2  vS = texture(uVelocityMap, uvS).rg * speedMult;
        float vSMag = length(vS / uTexelSize);

        // LAYER CLASSIFICATION (Sony/McGuire Weighting)
        // Background protection: if sample is too far behind, it shouldn't bleed over us.
        float softZ = 0.5; 
        
        // Weighting Logic:
        // Case 1: Sample is foreground (S in front of C)
        // Case 2: Sample is background (C in front of S)
        // Case 3: Same layer
        
        float f = clamp((zC - zS) / softZ, -1.0, 1.0);
        float b = clamp((zS - zC) / softZ, -1.0, 1.0);
        
        // Is sample S bleeding over us? (S is in front)
        float wS = clamp(vSMag - dist + 1.0, 0.0, 1.0) * clamp(f + 1.0, 0.0, 1.0);
        
        // Are we bleeding over sample S? (C is in front)
        float wC = clamp(vCMag - dist + 1.0, 0.0, 1.0) * clamp(b + 1.0, 0.0, 1.0);
        
        // Sum weights
        float shutter = cos(t * PI);
        float weight = (wS + wC) * shutter;
        
        if (weight > 0.001) {
            totalColor += texture(uColorMap, uvS) * weight;
            totalWeight += weight;
        }
    }

    FragColor = totalColor / totalWeight;
}
