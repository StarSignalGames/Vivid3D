#version 330 core
in vec2 vTexCoord;
out vec4 FragColor;

uniform sampler2D texture0;      // HDR Scene Color (Was uMainTex)
uniform sampler2D uDepthMap;     // Scene Depth (Original)
uniform sampler2D uNormalMap;    // World Normals
uniform sampler2D uPropsMap;     // R: Roughness, G: Metallic
uniform sampler2D uDepthPyramid; // Hi-Z Mip-chain

uniform mat4 uProjection;
uniform mat4 uInvProjection;
uniform mat4 uView;
uniform mat4 uInvView;

uniform float uIntensity = 1.0;
uniform int   uMaxSteps = 32;
uniform float uStepSize = 0.2;
uniform float uThickness = 0.15;

const int MAX_MIP_LEVEL = 5;

vec3 GetViewPos(vec2 uv) {
    float depth = texture(uDepthMap, uv).r;
    vec4 clipPos = vec4(uv * 2.0 - 1.0, depth * 2.0 - 1.0, 1.0);
    vec4 viewPos = uInvProjection * clipPos;
    return viewPos.xyz / viewPos.w;
}

vec3 GetViewPosFromDepth(vec2 uv, float depth) {
    vec4 clipPos = vec4(uv * 2.0 - 1.0, depth * 2.0 - 1.0, 1.0);
    vec4 viewPos = uInvProjection * clipPos;
    return viewPos.xyz / viewPos.w;
}

// Schlick's approximation for Fresnel
float FresnelSchlick(float cosTheta, float F0) {
    return F0 + (1.0 - F0) * pow(max(1.0 - cosTheta, 0.0), 5.0);
}

vec2 BinarySearch(vec3 rayDir, inout vec3 currentPos, out float hitAlpha) {
    for (int i = 0; i < 8; i++) {
        vec4 projectedPos = uProjection * vec4(currentPos, 1.0);
        vec2 uv = (projectedPos.xy / projectedPos.w) * 0.5 + 0.5;
        
        float sampledDepth = texture(uDepthMap, uv).r;
        vec3 sampledViewPos = GetViewPosFromDepth(uv, sampledDepth);
        float depthDiff = currentPos.z - sampledViewPos.z;

        if (depthDiff < 0.0) {
            currentPos -= rayDir;
        }
        rayDir *= 0.5;
        currentPos += rayDir;
    }

    vec4 projectedPos = uProjection * vec4(currentPos, 1.0);
    vec2 uv = (projectedPos.xy / projectedPos.w) * 0.5 + 0.5;
    
    float sampledDepth = texture(uDepthMap, uv).r;
    vec3 sampledViewPos = GetViewPosFromDepth(uv, sampledDepth);
    float depthDiff = currentPos.z - sampledViewPos.z;
    hitAlpha = (depthDiff < 0.0 && depthDiff > -uThickness) ? 1.0 : 0.0;

    return uv;
}

void main() {
    float roughness = texture(uPropsMap, vTexCoord).r;
    float metallic  = texture(uPropsMap, vTexCoord).g;
    
    // Skip reflections for very rough non-metallic surfaces
    if (metallic < 0.01 && roughness > 0.95) {
        FragColor = vec4(0.0);
        return;
    }

    vec3 viewPos = GetViewPos(vTexCoord);
    vec3 worldNormal = texture(uNormalMap, vTexCoord).rgb;
    vec3 viewNormal = normalize((uView * vec4(worldNormal, 0.0)).xyz);

    vec3 viewDir = normalize(viewPos);
    vec3 reflectDir = normalize(reflect(viewDir, viewNormal));

    // Hi-Z Hierarchical Traversal
    vec3 currentPos = viewPos;
    float stepSize = uStepSize;
    int currentMip = 0;
    vec3 reflectionColor = vec3(0.0);
    float hitAlpha = 0.0;

    for (int i = 0; i < uMaxSteps; i++) {
        currentPos += reflectDir * (stepSize * (1.0 + float(currentMip)));

        vec4 projectedPos = uProjection * vec4(currentPos, 1.0);
        vec2 uv = (projectedPos.xy / projectedPos.w) * 0.5 + 0.5;

        if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0) break;

        float minDepth = textureLod(uDepthPyramid, uv, float(currentMip)).r;
        vec3 minViewPos = GetViewPosFromDepth(uv, minDepth);
        float depthDiff = currentPos.z - minViewPos.z;

        if (depthDiff < 0.0) {
            if (currentMip == 0) {
                float refineAlpha = 0.0;
                vec2 refinedUV = BinarySearch(reflectDir * stepSize, currentPos, refineAlpha);
                if (refineAlpha > 0.0) {
                    // SAMPLE COLOR WITH ROUGHNESS-BASED BLURRING
                    // Map 0..1 roughness to 0..8 mip levels for progressive blur
                    float lod = roughness * 8.0; 
                    reflectionColor = textureLod(texture0, refinedUV, lod).rgb;

                    // Distant objects and screen edges should fade out
                    vec2 dCoords = smoothstep(0.2, 0.6, abs(vec2(0.5, 0.5) - refinedUV));
                    float screenFade = clamp(1.0 - (dCoords.x + dCoords.y), 0.0, 1.0);
                    float distFade = 1.0 - clamp(length(currentPos - viewPos) / 20.0, 0.0, 1.0);
                    
                    // Fresnel Effect (grazing angles reflect more)
                    float fresnel = FresnelSchlick(dot(-viewDir, viewNormal), 0.04);
                    
                    // RAIN/SPECULAR SCATTERING: Rough surfaces dim the reflection because light spreads
                    float scattering = mix(1.0, 0.4, roughness); 
                    
                    // Final hit weight (Metals reflect more overall)
                    hitAlpha = screenFade * distFade * max(metallic, fresnel) * scattering;
                    break;
                }
            } else {
                currentPos -= reflectDir * (stepSize * (1.0 + float(currentMip)));
                currentMip--;
            }
        } else {
            if (currentMip < MAX_MIP_LEVEL) currentMip++;
        }
    }

    // Output only the isolated reflection component
    FragColor = vec4(reflectionColor * hitAlpha * uIntensity, hitAlpha);
}
