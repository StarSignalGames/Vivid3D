#version 450
layout(location = 0) in vec2 vTexCoords;
layout(location = 1) in vec4 vColor;
layout(location = 2) in vec3 vWorldPos;
layout(location = 3) in mat3 vTBN;

layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D albedoMap;
layout(set = 0, binding = 1) uniform sampler2D normalMap;
layout(set = 0, binding = 2) uniform sampler2D metallicMap;
layout(set = 0, binding = 3) uniform sampler2D roughnessMap;
layout(set = 0, binding = 4) uniform sampler2D lightmapMap;

// MUST match RTLight in C# exactly (136 bytes)
// Type: 0=Point, 1=Directional, 2=Spot
struct RTLight {
    mat4  ShadowView;   // 64
    mat4  ShadowProj;   // 64
    vec3  Position;     // 12
    float Intensity;    // 4
    vec3  Color;        // 12
    float Range;        // 4
    vec3  Direction;    // 12
    int   Type;         // 4
    float InnerAngle;   // 4
    float OuterAngle;   // 4
    int   ShadowMapIdx; // 4
    int   IsVolumetric; // 4
    int   HasSpecular;  // 4
    int   Pad;          // 4
    int   Pad1;         // 4
    int   Pad2;         // 4
};

layout(set = 1, binding = 0) readonly buffer Lights {
    RTLight l[];
} lights;

layout(set = 2, binding = 0) uniform samplerCube shadowMaps[16];

layout(push_constant) uniform Constants {
    int lightCount;
    int hasLightmap;
    int pad0;
    int pad1;
    vec3 camPos;
    mat4 model;
    mat4 view;
    mat4 proj;
} push;

const float PI = 3.14159265359;

float DistributionGGX(vec3 N, vec3 H, float roughness) {
    float a = roughness*roughness;
    float a2 = a*a;
    float NdotH = max(dot(N, H), 0.0);
    float NdotH2 = NdotH*NdotH;
    float num = a2;
    float denom = (NdotH2 * (a2 - 1.0) + 1.0);
    denom = PI * denom * denom;
    return num / denom;
}

float GeometrySchlickGGX(float NdotV, float roughness) {
    float r = (roughness + 1.0);
    float k = (r*r) / 8.0;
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

void main() {
    vec4 albedoAlpha = texture(albedoMap, vTexCoords) * vColor;
    
    if (push.hasLightmap != 0) {
        vec3 lightmapColor = texture(lightmapMap, vTexCoords).rgb;
        outColor = vec4(lightmapColor, albedoAlpha.a);
        return;
    }

    vec3 albedo = pow(albedoAlpha.rgb, vec3(2.2));
    
    vec3 tangentNormal = texture(normalMap, vTexCoords).xyz * 2.0 - 1.0;
    vec3 N = normalize(vTBN * tangentNormal);
    vec3 V = normalize(push.camPos - vWorldPos);

    vec3 Lo = vec3(0.0);
    for (int i = 0; i < push.lightCount; i++) {
        RTLight light = lights.l[i];
        vec3 L = normalize(light.Position - vWorldPos);
        vec3 H = normalize(V + L);
        float distance = length(light.Position - vWorldPos);
        float x = distance / max(light.Range, 0.01);
        float attenuation = clamp(1.0 - x * x, 0.0, 1.0);
        attenuation *= attenuation;
        vec3 radiance = light.Color * light.Intensity * attenuation;

        // Shadow calculation (point lights only)
        float shadow = 1.0;
        if (light.ShadowMapIdx >= 0 && light.ShadowMapIdx < 16 && light.Type == 0) {
            vec3 fragToLight = vWorldPos - light.Position;
            float closestDepth = texture(shadowMaps[light.ShadowMapIdx], fragToLight).r;
            float currentDepth = length(fragToLight) / max(light.Range, 0.01);
            float bias = max(0.05 / max(light.Range, 1.0), 0.0002);
            shadow = (currentDepth - bias < closestDepth) ? 1.0 : 0.0;
        }

        float metallic = texture(metallicMap, vTexCoords).r;
        float roughness = texture(roughnessMap, vTexCoords).r;

        float NDF = DistributionGGX(N, H, roughness);
        float G = GeometrySmith(N, V, L, roughness);
        vec3 F = fresnelSchlick(max(dot(H, V), 0.0), mix(vec3(0.04), albedo, metallic));

        vec3 numerator = NDF * G * F;
        float denominator = 4.0 * max(dot(N, V), 0.0) * max(dot(N, L), 0.0) + 0.0001;
        vec3 specular = (light.HasSpecular != 0) ? (numerator / denominator) : vec3(0.0);

        vec3 kS = F;
        vec3 kD = vec3(1.0) - kS;

        float NdotL = max(dot(N, L), 0.0);
        Lo += (kD * albedo / PI + specular) * radiance * NdotL * shadow;
    }   
    
    vec3 color = Lo;
    color = color / (color + vec3(1.0));
    color = pow(color, vec3(1.0/2.2)); 

    outColor = vec4(color, albedoAlpha.a);
}




