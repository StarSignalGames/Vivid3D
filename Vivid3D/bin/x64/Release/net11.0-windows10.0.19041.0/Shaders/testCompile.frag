#version 330 core
layout(location = 0) out vec4 FragColor;
layout(location = 1) out vec3 gNormal;
layout(location = 2) out vec3 gProps;
layout(location = 3) out vec2 gVelocity;
layout(location = 4) out vec3 gAlbedo;

in vec3 vWorldPos;
in vec3 vNormal;
in vec2 vTexCoord;
in vec4 vColor;
in mat3 vTBN;
in vec3 vTangentCamPos;
in vec3 vTangentPos;
in vec3 vTangentLightPos;
in vec4 vCurrentPos;
in vec4 vPrevPos;

// Camera
uniform vec3 uCamPos;

// PBR Material
uniform vec4  uAlbedoColor;
uniform float uMetallic;
uniform float uRoughness;
uniform float uAO;
uniform vec3  uEmissiveColor;

// Motion Matrices
uniform mat4 uPrevView;
uniform mat4 uPrevProjection;

// Texture Maps
uniform sampler2D uAlbedoMap;     uniform bool uHasAlbedoMap;
uniform sampler2D uNormalMap;     uniform bool uHasNormalMap;
uniform sampler2D uMetallicMap;   uniform bool uHasMetallicMap;
uniform sampler2D uRoughnessMap;  uniform bool uHasRoughnessMap;
uniform sampler2D uAOMap;         uniform bool uHasAOMap;
uniform sampler2D uEmissiveMap;   uniform bool uHasEmissiveMap;
uniform sampler2D uHeightMap;     uniform bool uHasHeightMap;
uniform float     uHeightScale;
uniform bool      uUsePOM;
uniform bool      uUseSelfShadows;

// Punctual Light (Forward multi-pass)
struct Light {
    vec3  Position;
    vec3  Color;
    float Intensity;
    float Range;
    int   Type;
};

uniform Light uLight;
uniform bool  uIsAdditivePass;

// Shadows (Omnidirectional PCF)
uniform samplerCube uShadowMap;
uniform bool  uHasShadowMap;
uniform float uShadowBias;

// Image-Based Lighting (Split-Sum)
uniform samplerCube uIrradianceMap;
uniform samplerCube uPrefilterMap;
uniform sampler2D   uBrdfLut;
uniform bool        uHasEnvironmentMap;
uniform float       uEnvironmentIntensity;
uniform vec3        uAmbientColor;

uniform vec4        uClipPlane;

const float PI = 3.14159265359;

// --- BRDF Functions ---

vec2 ParallaxMapping(vec2 texCoords, vec3 viewDir)
{
    // number of depth layers (Maxed out to 128 for perfectly solid vertical walls)
    const float minLayers = 32.0;
    const float maxLayers = 128.0;
    float numLayers = mix(maxLayers, minLayers, abs(dot(vec3(0.0, 0.0, 1.0), viewDir)));
    
    // calculate the size of each layer
    float layerDepth = 1.0 / numLayers;
    float currentLayerDepth = 0.0;
    
    // Reduced height scale to 50% based on user preference
    vec2 P = (viewDir.xy / max(viewDir.z, 0.02)) * uHeightScale * 0.5; 
    P.y = -P.y; // Invert bitangent (Z-axis in world) to correct reverse depth
    
    // Removing the maxOffset clamp to prevent "flattening" when very close/steep
    vec2 deltaTexCoords = P / numLayers;
  
    // get initial values
    vec2  currentTexCoords     = texCoords;
    float currentDepthMapValue = 1.0 - textureLod(uHeightMap, currentTexCoords, 0.0).r;
      
    while(currentLayerDepth < currentDepthMapValue)
    {
        // shift texture coordinates along direction of P
        currentTexCoords -= deltaTexCoords;
        // get depthmap value at current texture coordinates
        currentDepthMapValue = 1.0 - textureLod(uHeightMap, currentTexCoords, 0.0).r;  
        // get depth of next layer
        currentLayerDepth += layerDepth;  
    }
    
    // Binary Search refinement for exact intersection (12 steps for sub-pixel smoothness)
    int binarySearchCount = 12;
    for (int i = 0; i < binarySearchCount; i++) {
        deltaTexCoords /= 2.0;
        layerDepth     /= 2.0;
        if (currentDepthMapValue > currentLayerDepth) {
            currentTexCoords -= deltaTexCoords;
            currentLayerDepth += layerDepth;
        } else {
            currentTexCoords += deltaTexCoords;
            currentLayerDepth -= layerDepth;
        }
        currentDepthMapValue = 1.0 - textureLod(uHeightMap, currentTexCoords, 0.0).r;
    }

    return currentTexCoords;
}

// Displacement Self-Shadowing
float ParallaxShadow(vec3 lightDir, vec2 texCoords, float initialDepth) {
    if (lightDir.z <= 0.0) return 0.0;
    
    // Maxed out shadow precision (128 samples) to match displacement quality
    const float numSamples = 128.0;
    float stepSize = initialDepth / numSamples;
    
    // Synchronized parallax vector (Final sign-correction for directional alignment)
    vec2 P = (lightDir.xy / max(lightDir.z, 0.02)) * uHeightScale * 0.5;
    P.y = -P.y; // Correct Bitangent flip (Must match ParallaxMapping)
    
    // Physical shadow length clamp (Prevents "Infinite" stretching at low angles)
    float maxOffset = 0.07;
    if (length(P) > maxOffset) P = normalize(P) * maxOffset;
    
    vec2 deltaTex = P / numSamples;
    
    // Dynamic angle-based bias to prevent "self-overshadowing" (Self-Acne)
    float bias = 0.005 * (1.0 - lightDir.z); 
    float currentDepth = initialDepth - bias; 
    vec2  currentTex   = texCoords;
    float shadowMask   = 1.0;
    
    // Safety jump to clear the current pixel's precision gap
    currentDepth -= stepSize * 0.5;
    currentTex   += deltaTex * 0.5;
    
    for (int i = 0; i < int(numSamples); i++) {
        // High-LOD (0.0) sampling for exact alignment with the visual floor
        float h = 1.0 - textureLod(uHeightMap, currentTex, 0.0).r;
        if (h < currentDepth) {
            // Shadow Hit: Deterministic hard-block to kill light leaks
            shadowMask = 0.0; 
            break;
        }
        currentDepth -= stepSize;
        currentTex   += deltaTex;
    }
    return shadowMask;
}

vec3 fresnelSchlick(float cosTheta, vec3 F0) {
    return F0 + (1.0 - F0) * pow(clamp(1.0 - cosTheta, 0.0, 1.0), 5.0);
}

vec3 fresnelSchlickRoughness(float cosTheta, vec3 F0, float roughness) {
    return F0 + (max(vec3(1.0 - roughness), F0) - F0) * pow(clamp(1.0 - cosTheta, 0.0, 1.0), 5.0);
}

float DistributionGGX(vec3 N, vec3 H, float roughness) {
    float a  = roughness * roughness;
    float a2 = a * a;
    float NdotH  = max(dot(N, H), 0.0);
    float NdotH2 = NdotH * NdotH;
    float denom  = NdotH2 * (a2 - 1.0) + 1.0;
    denom = PI * denom * denom;
    return a2 / max(denom, 1e-6);
}

float GeometrySchlickGGX(float NdotV, float roughness) {
    float r = roughness + 1.0;
    float k = (r * r) / 8.0;
    return NdotV / (max(NdotV * (1.0 - k) + k, 1e-6));
}

float GeometrySmith(vec3 N, vec3 V, vec3 L, float roughness) {
    float NdotV = max(dot(N, V), 0.0);
    float NdotL = max(dot(N, L), 0.0);
    return GeometrySchlickGGX(NdotV, roughness) * GeometrySchlickGGX(NdotL, roughness);
}

// --- Point Light Attenuation (Range-normalized smooth falloff) ---
float attenuatePoint(float distance, float range) {
    if (range <= 0.0) return 1.0;
    float x = distance / range;
    if (x >= 1.0) return 0.0;
    float atten = 1.0 - x * x;
    return atten * atten;
}

// --- Shadow Calculation (Omnidirectional PCF) ---
float ShadowCalculation(vec3 fragPos, vec3 normal) {
    if (!uHasShadowMap) return 0.0;

    vec3 lightDir = normalize(uLight.Position - fragPos);
    vec3 fragToLight = (fragPos + normal * 0.02) - uLight.Position;
    float currentDepth = length(fragToLight) / max(uLight.Range, 0.01);

    float bias = max(uShadowBias * (1.0 - dot(normal, lightDir)), uShadowBias * 0.1);

    float viewDistance = length(uCamPos - fragPos);
    float diskRadius = (1.0 + (viewDistance / uLight.Range)) / 200.0;

    vec3 offsets[20] = vec3[](
        vec3( 1,  1,  1), vec3( 1, -1,  1), vec3(-1, -1,  1), vec3(-1,  1,  1),
        vec3( 1,  1, -1), vec3( 1, -1, -1), vec3(-1, -1, -1), vec3(-1,  1, -1),
        vec3( 1,  1,  0), vec3( 1, -1,  0), vec3(-1, -1,  0), vec3(-1,  1,  0),
        vec3( 1,  0,  1), vec3(-1,  0,  1), vec3( 1,  0, -1), vec3(-1,  0, -1),
        vec3( 0,  1,  1), vec3( 0, -1,  1), vec3( 0, -1, -1), vec3( 0,  1, -1)
    );

    float shadow = 0.0;
    for (int i = 0; i < 20; ++i) {
        float closestDepth = texture(uShadowMap, normalize(fragToLight) + offsets[i] * diskRadius).r;
        shadow += (currentDepth - bias > closestDepth) ? 1.0 : 0.0;
    }
    return shadow / 20.0;
}

// --- Specular Anti-Aliasing ---
float adjustRoughnessGeometric(float roughness, vec3 normal) {
    vec3 ddx = dFdx(normal);
    vec3 ddy = dFdy(normal);
    float variance = 0.5 * (dot(ddx, ddx) + dot(ddy, ddy));
    return clamp(roughness + variance, 0.04, 1.0);
}

// --- Main ---
void main()
{
    // Manual fragment-side clipping check (Safeguard)
    if (dot(vec4(vWorldPos, 1.0), uClipPlane) < -0.001) discard;

    vec3 V = normalize(uCamPos - vWorldPos);
    vec2 texCoord = vTexCoord;

    // Apply Parallax Mapping (POM) if available and enabled
    if (uHasHeightMap && uUsePOM) {
        vec3 vTS = normalize(vTangentCamPos - vTangentPos);
        texCoord = ParallaxMapping(vTexCoord, vTS);
    }
    
    vec3 albedo     = uHasAlbedoMap    ? pow(texture(uAlbedoMap, texCoord).rgb, vec3(2.2)) * pow(uAlbedoColor.rgb, vec3(2.2)) * vColor.rgb : uAlbedoColor.rgb;
    float alpha     = uHasAlbedoMap    ? texture(uAlbedoMap, texCoord).a * uAlbedoColor.a * vColor.a : uAlbedoColor.a * vColor.a;
    if (alpha < 0.1) discard;

    vec3 N;
    if (uHasNormalMap) {
        vec3 tangentNormal = texture(uNormalMap, texCoord).rgb * 2.0 - 1.0;
        N = normalize(vTBN * tangentNormal);
    } else {
        N = normalize(vNormal);
    }

    float metallic  = uHasMetallicMap  ? texture(uMetallicMap, texCoord).r  : uMetallic;
    float roughness = uHasRoughnessMap ? texture(uRoughnessMap, texCoord).r : uRoughness;
    float ao        = uHasAOMap        ? texture(uAOMap, texCoord).r        : uAO;
    vec3  emissive  = uHasEmissiveMap  ? texture(uEmissiveMap, texCoord).rgb : uEmissiveColor;

        vec4 node_v4_27257214 = vec4(1, 1, 0, 1);

    // --- Graph Output Overrides (Simple) ---
    albedo = node_v4_27257214.rgb;
    alpha = node_v4_27257214.a;


    vec3 F0 = mix(vec3(0.04), albedo, metallic);

    // 2. Parallax Self-Shadowing (Calculate once for all passes if enabled)
    float selfShadow = 1.0;
    if (uHasHeightMap && uUsePOM && uUseSelfShadows && uLight.Intensity > 0.0) {
        vec3 T_L = normalize(vTangentLightPos - vTangentPos);
        float currentDepth = 1.0 - textureLod(uHeightMap, texCoord, 0.0).r;
        selfShadow = ParallaxShadow(T_L, texCoord, currentDepth);
    }

    // 3. Direct (Punctual) Lighting
    vec3 Lo = vec3(0.0);

    if (uLight.Intensity > 0.0) {
        vec3  L = normalize(uLight.Position - vWorldPos);
        vec3  H = normalize(V + L);
        float dist = length(uLight.Position - vWorldPos);

        float attenuation = attenuatePoint(dist, uLight.Range);
        vec3  radiance = uLight.Color * uLight.Intensity * attenuation;

        // Cook-Torrance BRDF
        float NDF = DistributionGGX(N, H, roughness);
        float G   = GeometrySmith(N, V, L, roughness);
        vec3  F   = fresnelSchlick(max(dot(H, V), 0.0), F0);

        vec3  numerator   = NDF * G * F;
        float denominator = 4.0 * max(dot(N, V), 0.0) * max(dot(N, L), 0.0) + 1e-6;
        vec3  specBRDF    = numerator / denominator;

        vec3 kD = (vec3(1.0) - F) * (1.0 - metallic);
        vec3 diffuseBRDF = kD * albedo / PI;

        float NdotL = max(dot(N, L), 0.0);
        float shadow = ShadowCalculation(vWorldPos, N);

        Lo += (diffuseBRDF + specBRDF) * radiance * NdotL * (1.0 - shadow) * selfShadow;
    }

    // 4. Ambient / IBL
    vec3 ambient = vec3(0.0);
    if (!uIsAdditivePass) {
        if (!uHasEnvironmentMap) {
            ambient = uAmbientColor * albedo * ao;
        } else {
            vec3 F = fresnelSchlickRoughness(max(dot(N, V), 0.0), F0, roughness);
            vec3 kS = F;
            vec3 kD = (vec3(1.0) - kS) * (1.0 - metallic);
            
            vec3 irradiance = texture(uIrradianceMap, N).rgb;
            vec3 diffuse    = irradiance * albedo;
            
            vec3  R = reflect(-V, N);
            const float MAX_REFLECTION_LOD = 4.0;
            vec3  prefilteredColor = textureLod(uPrefilterMap, R, roughness * MAX_REFLECTION_LOD).rgb;
            vec2  brdf             = texture(uBrdfLut, vec2(max(dot(N, V), 0.0), roughness)).rg;
            vec3  specular         = prefilteredColor * (F * brdf.x + brdf.y);
            
            ambient = (kD * diffuse + specular) * ao * uEnvironmentIntensity;
        }

        // Depth-based Ambient Occlusion
        if (uHasHeightMap) {
            float depth = 1.0 - textureLod(uHeightMap, texCoord, 0.0).r;
            ambient *= (1.0 - depth * 0.8); 
        }
    }

    // 5. Combine (LINEAR HDR ONLY)
    vec3 color = Lo + ambient;
    if (!uIsAdditivePass) {
        color += emissive;
    }

    // Output MRT
    FragColor = vec4(color, alpha);


    
    // Normal storage (mapped to 0..1 if using Rgba8, but we use Rgba16f)
    gNormal = normalize(N);
    
    // PBR Props - R: Roughness, G: Metallic, B: AO
    gProps = vec3(roughness, metallic, ao);

    // Velocity Output
    vec2 vel = vec2(0.0);
    if (vCurrentPos.w > 0.0001 && vPrevPos.w > 0.0001) {
        vec2 a = (vCurrentPos.xy / vCurrentPos.w);
        vec2 b = (vPrevPos.xy / vPrevPos.w);
        
        // (a - b) is in NDC [-2, 2] space. 
        // We multiply by 0.5 to get UV-space delta [-1, 1].
        vel = (a - b) * 0.5; 
    }

    // Denoiser: Clamp jitter and protect against NaN/Inf pollution
    // Aggressive Cutoff (0.001) wipes out camera micro-drift and precision jitter
    if (length(vel) < 0.001 || any(isnan(vel)) || any(isinf(vel))) vel = vec2(0.0);
    gVelocity = vel; 

    // Albedo Output (Clean, linear color for SSGI/SSR)
    gAlbedo = albedo;
}
