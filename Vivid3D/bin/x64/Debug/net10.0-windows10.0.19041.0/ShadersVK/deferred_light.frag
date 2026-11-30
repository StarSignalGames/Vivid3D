#version 330 core
layout(location = 0) out vec4 FragColor;

// G-Buffer Textures
uniform sampler2D uGNormal;
uniform sampler2D uGProps;
uniform sampler2D uGAlbedo;
uniform sampler2D uGDepth;

// Used to convert gl_FragCoord -> G-Buffer UV (works with both fullscreen tri and sphere mesh)
uniform vec2 uResolution;

// Camera
uniform vec3 uCamPos;
uniform mat4 uInverseView;
uniform mat4 uInverseProjection;

// Punctual Light
struct Light {
    vec3  Position;
    vec3  Color;
    float Intensity;
    float Range;
    int   Type;
};
uniform Light uLight;

// Shadows
uniform samplerCube uShadowMap;
uniform bool  uHasShadowMap;
uniform float uShadowBias;

const float PI = 3.14159265359;

vec3 fresnelSchlick(float cosTheta, vec3 F0) {
    return F0 + (1.0 - F0) * pow(clamp(1.0 - cosTheta, 0.0, 1.0), 5.0);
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

float attenuatePoint(float dist, float range) {
    if (range <= 0.0) return 1.0;
    float x = dist / range;
    if (x >= 1.0) return 0.0;
    float atten = 1.0 - x * x;
    return atten * atten;
}

float ShadowCalculation(vec3 fragPos, vec3 normal) {
    if (!uHasShadowMap) return 0.0;

    vec3 lightDir    = normalize(uLight.Position - fragPos);
    vec3 fragToLight = (fragPos + normal * 0.02) - uLight.Position;
    float currentDepth = length(fragToLight) / max(uLight.Range, 0.01);

    float bias = max(uShadowBias * (1.0 - dot(normal, lightDir)), uShadowBias * 0.1);

    float viewDistance = length(uCamPos - fragPos);
    float diskRadius   = (1.0 + (viewDistance / uLight.Range)) / 200.0;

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

void main()
{
    // Derive G-Buffer UV from fragment screen position
    // Works with both the legacy fullscreen triangle and the new sphere mesh light volumes
    vec2 uv = gl_FragCoord.xy / uResolution;

    float depth = texture(uGDepth, uv).r;
    if (depth == 1.0) discard; // Sky/Background - no geometry here

    vec3  albedo    = texture(uGAlbedo, uv).rgb;
    vec3  N         = texture(uGNormal, uv).rgb;
    vec3  props     = texture(uGProps,  uv).rgb;
    float roughness = props.r;
    float metallic  = props.g;

    // Reconstruct World Position from depth
    vec4 clipSpace = vec4(uv * 2.0 - 1.0, depth * 2.0 - 1.0, 1.0);
    vec4 viewSpace = uInverseProjection * clipSpace;
    viewSpace /= viewSpace.w;
    vec3 vWorldPos = (uInverseView * viewSpace).xyz;

    // Hard range cutoff - crucial for the camera-inside-sphere fallback path
    // (the stencil already handles this for the normal path)
    float dist = length(uLight.Position - vWorldPos);
    if (dist >= uLight.Range) discard;

    vec3 V  = normalize(uCamPos - vWorldPos);
    vec3 F0 = mix(vec3(0.04), albedo, metallic);
    vec3 Lo = vec3(0.0);

    if (uLight.Intensity > 0.0) {
        vec3  L = normalize(uLight.Position - vWorldPos);
        vec3  H = normalize(V + L);

        float attenuation = attenuatePoint(dist, uLight.Range);
        vec3  radiance    = uLight.Color * uLight.Intensity * attenuation;

        float NDF = DistributionGGX(N, H, roughness);
        float G   = GeometrySmith(N, V, L, roughness);
        vec3  F   = fresnelSchlick(max(dot(H, V), 0.0), F0);

        vec3  numerator   = NDF * G * F;
        float denominator = 4.0 * max(dot(N, V), 0.0) * max(dot(N, L), 0.0) + 1e-6;
        vec3  specBRDF    = numerator / denominator;

        vec3  kD          = (vec3(1.0) - F) * (1.0 - metallic);
        vec3  diffuseBRDF = kD * albedo / PI;

        float NdotL = max(dot(N, L), 0.0);
        float shadow = ShadowCalculation(vWorldPos, N);

        Lo = (diffuseBRDF + specBRDF) * radiance * NdotL * (1.0 - shadow);
    }

    FragColor = vec4(Lo, 1.0);
}
