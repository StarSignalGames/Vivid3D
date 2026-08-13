#version 450

layout(location = 0) out vec4 outColor;

float interleaved_gradient_noise(vec2 uv) {
    vec3 magic = vec3(0.06711056, 0.00583715, 52.9829189);
    return fract(magic.z * fract(dot(uv, magic.xy)));
}

struct PointLight {
    vec3 Position;
    float Intensity;
    vec3 Color;
    float Range;
    int ShadowMapIdx;
    int IsVolumetric;
    int HasSpecular;
    int Pad2;
};

struct ClusterLightList {
    uint count;
    uint offset;
};

layout(std430, set = 1, binding = 0) readonly buffer LightBuffer { PointLight lights[]; };
layout(std430, set = 1, binding = 2) readonly buffer LightIndexList { uint indices[]; };
layout(std430, set = 1, binding = 3) readonly buffer ClusterLightListBuffer { ClusterLightList item[]; };

layout(set = 0, binding = 0) uniform sampler2D uGAlbedoRough;
layout(set = 0, binding = 1) uniform sampler2D uGNormalMetallic;
layout(set = 0, binding = 2) uniform sampler2D uGVelocityAO;
layout(set = 0, binding = 3) uniform sampler2D uGDepth;
layout(set = 0, binding = 4) uniform samplerCube uIrradianceMap;
layout(set = 0, binding = 5) uniform samplerCube uPrefilterMap;
layout(set = 0, binding = 6) uniform sampler2D uBrdfLUT;
layout(set = 0, binding = 7) uniform sampler3D uFroxelVolume;

layout(push_constant) uniform Constants {
    mat4 uInverseProjection; // 0
    mat4 uView;              // 64
    mat4 uInverseView;       // 128
    vec3 uCamPos;            // 192
    float uNear;             // 204
    float uFar;              // 208
    int uLightCount;         // 212
    vec2 uResolution;        // 216
    vec2 uJitter;            // 224
    ivec2 uFroxelGridXY;     // 232
    ivec3 uGridSize;         // 240
    int uFroxelGridZ;        // 252
} push;

layout(set = 2, binding = 0) uniform samplerCube uShadowMaps[16];

const float PI = 3.14159265359;

float DistributionGGX(vec3 N, vec3 H, float roughness) {
    float a = roughness * roughness;
    float a2 = a * a;
    float NdotH = max(dot(N, H), 0.0);
    float NdotH2 = NdotH * NdotH;
    float num = a2;
    float denom = (NdotH2 * (a2 - 1.0) + 1.0);
    denom = PI * denom * denom;
    return num / max(denom, 0.0000001);
}

float GeometrySchlickGGX(float NdotV, float roughness) {
    float r = (roughness + 1.0);
    float k = (r * r) / 8.0;
    float num = NdotV;
    float denom = NdotV * (1.0 - k) + k;
    return num / denom;
}

float GeometrySmith(vec3 N, vec3 V, vec3 L, float roughness) {
    float NdotV = max(dot(N, V), 0.0);
    float NdotL = max(dot(N, L), 0.0);
    float ggx2 = GeometrySchlickGGX(NdotV, roughness);
    float ggx1 = GeometrySchlickGGX(NdotL, roughness);
    return ggx1 * ggx2;
}

vec3 fresnelSchlick(float cosTheta, vec3 F0) {
    return F0 + (1.0 - F0) * pow(clamp(1.0 - cosTheta, 0.0, 1.0), 5.0);
}

vec3 fresnelSchlickRoughness(float cosTheta, vec3 F0, float roughness) {
    return F0 + (max(vec3(1.0 - roughness), F0) - F0) * pow(clamp(1.0 - cosTheta, 0.0, 1.0), 5.0);
}
float ShadowCalculation(vec3 fragWorldPos, vec3 normal, vec3 L, PointLight light) {
    if (light.ShadowMapIdx < 0 || light.ShadowMapIdx >= 16) return 1.0;
    
    // Slope-scaled bias
    float cosTheta = clamp(dot(normal, L), 0.0, 1.0);
    float bias_world = max(0.18 * (1.0 - cosTheta), 0.05);
    float bias = max(bias_world / max(light.Range, 1.0), 0.0002);
    
    vec3 fragToLight = fragWorldPos - light.Position;
    float currentDepth = length(fragToLight) / max(light.Range, 0.01);
    
    vec3 dir = normalize(fragToLight);
    float closestDepth = texture(uShadowMaps[light.ShadowMapIdx], dir).r;
    return (currentDepth - bias > closestDepth) ? 0.0 : 1.0;
}

void main() 
{
    ivec2 iuv = ivec2(gl_FragCoord.xy);
    float depth = texelFetch(uGDepth, iuv, 0).r;
    if (depth >= 1.0) {
        outColor = vec4(0.0); // skybox is composited elsewhere
        return;
    }

    // Stable screen-aligned coordinates
    vec2 snc = (gl_FragCoord.xy / push.uResolution) * 2.0 - 1.0;
    snc.y = -snc.y; // Correct for Vulkan's Y-down coordinate system
    vec4 albedoRough = texelFetch(uGAlbedoRough, iuv, 0);
    vec3 albedo = albedoRough.rgb;
    float roughness = albedoRough.a;

    vec4 normMet = texelFetch(uGNormalMetallic, iuv, 0);
    vec3 N_vs = normalize(normMet.xyz * 2.0 - 1.0);
    float metallic = normMet.a;
    
    // Check for skeletal flag (magic negative metallic)
    bool isSkeletal = metallic < 0.0 && metallic > -1.5;
    bool skipLighting = metallic < -1.5;
    if (isSkeletal || skipLighting) metallic = 0.0;

    vec4 velAO = texelFetch(uGVelocityAO, iuv, 0);

    // Position reconstruction
    vec4 clip = vec4(snc.x, snc.y, depth, 1.0);
    vec4 viewPos = push.uInverseProjection * clip;
    vec3 vViewPos = viewPos.xyz / max(viewPos.w, 0.00001);
    float zLinear = -vViewPos.z;
    vec3 V_vs = normalize(-vViewPos + vec3(0.00001)); // Prevent zero-length normalization
    
    // Transform to World Space for IBL and Shadows
    vec3 vWorldPos = (push.uInverseView * vec4(vViewPos, 1.0)).xyz;
    // Normal and View vectors
    vec3 N = normalize((push.uInverseView * vec4(N_vs, 0.0)).xyz);
    vec3 V = normalize((push.uInverseView * vec4(V_vs, 0.0)).xyz);

    float NdotV_safe = max(dot(N, V), 0.00001);
    vec3 R = reflect(-V, N);

    uint clusterX = uint(clamp((gl_FragCoord.x - push.uJitter.x * push.uResolution.x * 0.5) * float(push.uGridSize.x) / push.uResolution.x, 0.0, float(push.uGridSize.x - 1)));
    uint clusterY = uint(clamp((gl_FragCoord.y - push.uJitter.y * push.uResolution.y * 0.5) * float(push.uGridSize.y) / push.uResolution.y, 0.0, float(push.uGridSize.y - 1)));
    float stableZ = max(push.uNear + 0.01, zLinear);
    uint clusterZ = uint(clamp(log(stableZ / push.uNear) * float(push.uGridSize.z) / log(push.uFar / push.uNear), 0.0, float(push.uGridSize.z - 1)));
    uint clusterIdx = clusterX + clusterY * uint(push.uGridSize.x) + clusterZ * uint(push.uGridSize.x * push.uGridSize.y);
    
    uint lightCount = item[clusterIdx].count;
    uint listOffset = item[clusterIdx].offset;

    vec3 F0 = mix(vec3(0.04), albedo, metallic);
    vec3 totalLo = vec3(0.0); 

    // Analytic Lights
    for (uint i = 0; i < lightCount; i++) {
        uint lightIdx = indices[listOffset + i];
        PointLight light = lights[lightIdx];

        vec3 lightViewPos = (push.uView * vec4(light.Position, 1.0)).xyz;
        vec3 L = normalize(lightViewPos - vViewPos);
        vec3 H = normalize(V_vs + L);
        float dist = length(lightViewPos - vViewPos);
        
        if (dist < light.Range) {
            float x = dist / light.Range;
            float attenuation = (1.0 - x * x);
            attenuation *= attenuation;
            
            vec3 L_world = normalize(light.Position - vWorldPos);
            float shadow = ShadowCalculation(vWorldPos, N, L_world, light); 
            vec3 radiance = light.Color.rgb * light.Intensity * attenuation * shadow;

            float NDF = DistributionGGX(N_vs, H, roughness);
            float G = GeometrySmith(N_vs, V_vs, L, roughness);
            vec3 F = fresnelSchlick(max(dot(H, V_vs), 0.0), F0);

            vec3 numerator = NDF * G * F;
            float NdotV = max(dot(N_vs, V_vs), 0.0);
            float NdotL = max(dot(N_vs, L), 0.0);
            float denominator = 4.0 * NdotV * NdotL + 0.0001;
            vec3 specular = (light.HasSpecular != 0) ? (numerator / denominator) : vec3(0.0);

            vec3 kS = F;
            vec3 kD = (vec3(1.0) - kS) * (1.0 - metallic);
            totalLo += (kD * albedo / PI + specular) * radiance * NdotL;
        }
    }

    // IBL — split-sum + hemisphere fill (matches Vulkan deferred path)
    float ao = velAO.a;
    bool skipEnv = velAO.z > 0.5;
    metallic = clamp(metallic, 0.0, 1.0);
    roughness = clamp(roughness, 0.04, 1.0);

    vec3 hemiSky = vec3(0.42, 0.52, 0.72);
    vec3 hemiGnd = vec3(0.10, 0.09, 0.08);
    float hemiT = clamp(N.y * 0.5 + 0.5, 0.0, 1.0);
    vec3 hemiAmb = mix(albedo, F0, metallic) * mix(hemiGnd, hemiSky, hemiT) * ao;
    vec3 ambient = hemiAmb;

    if (!skipLighting && !skipEnv) {
        vec3 irradiance = texture(uIrradianceMap, N).rgb;
        vec3 F_ibl = fresnelSchlickRoughness(NdotV_safe, F0, roughness);
        vec3 diffuseIBL = (1.0 - metallic) * irradiance * albedo;
        vec3 prefilteredColor = textureLod(uPrefilterMap, R, roughness * 4.0).rgb;
        vec2 envBRDF = texture(uBrdfLUT, vec2(NdotV_safe, roughness)).rg;
        vec3 specularIBL = prefilteredColor * (F_ibl * envBRDF.x + envBRDF.y);
        float ec = 1.0 + max(max(F0.x, F0.y), F0.z) * (1.0 / max(envBRDF.y, 1e-3) - 1.0);
        specularIBL *= ec;
        vec3 iblAmb = (diffuseIBL + specularIBL) * ao;
        if (dot(iblAmb, iblAmb) > 1e-8)
            ambient = iblAmb;
    }
    
    vec3 volumetricLight = vec3(0.0);
    float transmittance = 1.0;
    
    if (push.uFroxelGridZ > 0) {
        vec2 froxelUV = gl_FragCoord.xy / push.uResolution;
        float volNear = 0.5;
        float volFar = 145.0;
        float sliceZ = log(max(stableZ, volNear) / volNear) / log(volFar / volNear);
        vec4 froxelSample = texture(uFroxelVolume, vec3(froxelUV, clamp(sliceZ, 0.0, 1.0)));
        volumetricLight = froxelSample.rgb;
        transmittance = froxelSample.a;
    }

    // Apply volumetric fog and compose final lit color
    vec3 finalColor = volumetricLight;
    if (skipLighting) {
        finalColor = albedo;
    } else {
        finalColor += (totalLo + ambient) * transmittance;
    }
    outColor = vec4(finalColor, 1.0);
}
