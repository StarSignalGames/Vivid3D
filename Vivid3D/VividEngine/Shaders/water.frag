#version 330 core
layout(location = 0) out vec4 FragColor;
layout(location = 1) out vec3 gNormal;
layout(location = 2) out vec3 gProps;
layout(location = 3) out vec2 gVelocity;

in vec3 vWorldPos;
in vec3 vNormal;
in vec2 vTexCoord;
in mat3 vTBN;
in vec4 vCurrentPos;
in vec4 vPrevPos;

uniform vec3 uCamPos;
uniform float uTime;
uniform float uNear;
uniform float uFar;

// Material Params
uniform vec4  uAlbedoColor;   
uniform float uMetallic;
uniform float uRoughness;
uniform float uRefractionStrength;
uniform float uDepthFade;
uniform vec3  uAbsorptionColor;

uniform sampler2D uNormalMap; 
uniform sampler2D uRefractionMap;
uniform sampler2D uRefractionDepthMap;
uniform sampler2D uReflectionMap;
uniform bool      uHasReflectionMap;

in vec4 vScreenPos;

uniform vec2 uSpeed1;
uniform vec2 uSpeed2;
uniform vec2 uWorldUvScale1;
uniform vec2 uWorldUvScale2;

// IBL
uniform samplerCube uIrradianceMap;
uniform samplerCube uPrefilterMap;
uniform sampler2D   uBrdfLut;
uniform bool        uHasEnvironmentMap;
uniform float       uEnvironmentIntensity;
uniform vec3        uAmbientColor;

struct Light {
    vec3  Position;
    vec3  Color;
    float Intensity;
    float Range;
    int   Type;
};
uniform Light uLight;

const float PI = 3.14159265359;

vec3 blend_rnm(vec3 n1, vec3 n2) {
    n1.z += 1.0;
    n2.xy *= -1.0;
    return n1 * dot(n1, n2) / n1.z - n2;
}

float LinearizeDepth(float depth) {
    float z = depth * 2.0 - 1.0;
    return (2.0 * uNear * uFar) / (uFar + uNear - z * (uFar - uNear));
}

vec3 fresnelSchlick(float cosTheta, vec3 F0) {
    return F0 + (1.0 - F0) * pow(clamp(1.0 - cosTheta, 0.0, 1.0), 5.0);
}

void main()
{
    vec3 V = normalize(uCamPos - vWorldPos);
    
    // --- UNIFORM NORMALS (ANIMATED) ---
    // World XZ so a camera-following infinite plane does not jump the ripples.
    vec2 uv1 = vWorldPos.xz * uWorldUvScale1 + uTime * uSpeed1;
    vec2 uv2 = vWorldPos.xz * uWorldUvScale2 + uTime * uSpeed2;
    
    vec3 nm1 = texture(uNormalMap, uv1).rgb * 2.0 - 1.0;
    vec3 nm2 = texture(uNormalMap, uv2).rgb * 2.0 - 1.0;
    
    // Distance-based Anti-Aliasing: reduce ripples far away
    float dist = length(uCamPos - vWorldPos);
    float fadeDist = 60.0; // Expanded fade 
    float distFactor = clamp(1.0 - (dist / fadeDist), 0.1, 1.0); 
    
    // Fine ripple strength (scaled by distance)
    float normalStrength = 0.6 * distFactor; 
    nm1.xy *= normalStrength;
    nm2.xy *= normalStrength;
    
    vec3 N = normalize(vTBN * blend_rnm(nm1, nm2));

    // --- PURE HDR REFLECTION (0.009375X BOOST) ---
    vec3 F0 = vec3(0.04);
    float NdotV = max(dot(N, V), 0.0);
    vec3 F = fresnelSchlick(NdotV, F0);
    
    vec3 reflection = vec3(0.0);
    if (uHasEnvironmentMap) {
        vec3 R = reflect(-V, N);
        reflection = textureLod(uPrefilterMap, R, uRoughness * 4.0).rgb * uEnvironmentIntensity;
        vec2 envBRDF = texture(uBrdfLut, vec2(NdotV, uRoughness)).rg;
        reflection *= (F * envBRDF.x + envBRDF.y);
    }

    // 0.009375X Reflection Boost (Reduced from 0.01875x)
    vec3 reflectionFinal = reflection * 22;

    // --- SCREEN SPACE COORDINATES ---
    vec2 screenUV = vScreenPos.xy / vScreenPos.w * 0.5 + 0.5;

    // --- REFRACTION (BELOW WATER) ---
    // Distort UVs based on normal for ripples
    vec2 refractUV = clamp(screenUV + N.xz * uRefractionStrength, 0.001, 0.999);
    
    // Sample depth to verify we aren't sampling things in FRONT of the water (distortion bleed)
    float sceneDepthZ = texture(uRefractionDepthMap, refractUV).r;
    float sceneLinearZ = LinearizeDepth(sceneDepthZ);
    float fragmentLinearZ = LinearizeDepth(gl_FragCoord.z);
    
    // If the distorted sample is in front of the water, fallback to undistorted
    if (sceneLinearZ < fragmentLinearZ) {
        refractUV = screenUV;
        sceneDepthZ = texture(uRefractionDepthMap, refractUV).r;
        sceneLinearZ = LinearizeDepth(sceneDepthZ);
    }
    
    vec3 refractionColor = texture(uRefractionMap, refractUV).rgb;
    
    // Water Depth Absorption (Beer-Lambert Approximation)
    float waterDepth = max(sceneLinearZ - fragmentLinearZ, 0.0);
    float absorption = exp(-waterDepth * uDepthFade);
    
    // REFRACTION BOOST: Make submerged objects much more prominent
    vec3 refractedFinal = mix(uAbsorptionColor, refractionColor * 4.0, absorption);

    // --- PLANAR REFLECTION (MIRRORED SCENE) ---
    if (uHasReflectionMap) {
        // Mirrored projection doesn't need much different UVs than refraction
        vec2 reflectUV = clamp(screenUV + N.xz * 0.05, 0.001, 0.999);
        vec3 planarReflection = texture(uReflectionMap, reflectUV).rgb;
        
        // PLANAR OVERRIDE: Favor the mirror map over the environmental IBL
        float reflectionWeight = clamp(F.x * 2.5, 0.1, 1.0); 
        reflectionFinal = mix(reflectionFinal, planarReflection * 10.0, reflectionWeight);
    }

    // Direct specular lighting based on Light Source (Bold)
    vec3 L = normalize(uLight.Position - vWorldPos);
    vec3 H = normalize(V + L);
    float spec = pow(max(dot(N, H), 0.0), 32.0) * uLight.Intensity;
    vec3 directSpecular = uLight.Color * spec * F;

    // Fresnel-based blend: Lean harder into the reflection side for high visibility
    vec3 finalColor = mix(refractedFinal, reflectionFinal, clamp(F.x * 2.0, 0.0, 1.0));
    
    // Add distance fade to deep horizon
    vec3 horizonColor = vec3(0.0, 0.2, 0.2); // Darker teal
    float horizonDist = 150.0; 
    float horizonMix = clamp(dist / horizonDist, 0.0, 1.0);
    finalColor = mix(finalColor, horizonColor, horizonMix);

    finalColor += directSpecular; // Sunlight glints on top

    FragColor = vec4(finalColor, 1.0);
    
    gNormal = N;
    gProps = vec3(uRoughness, uMetallic, 2.0);
    gVelocity = (vCurrentPos.xy / vCurrentPos.w - vPrevPos.xy / vPrevPos.w) * 0.5;
}
