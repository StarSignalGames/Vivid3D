#version 330 core
layout(location = 1) out vec4 gAlbedoRough;
layout(location = 2) out vec4 gNormalMetallic;
layout(location = 3) out vec4 gVelocityAO;

in vec3 vWorldPos;
in vec3 vNormal;
in vec2 vTexCoord;
in vec4 vColor;
in mat3 vTBN;
in vec3 vTangentCamPos;
in vec3 vTangentPos;
in vec4 vCurrentPos;
in vec4 vPrevPos;

uniform vec3 uCamPos;

// PBR Material
uniform vec4  uAlbedoColor;
uniform float uMetallic;
uniform float uRoughness;
uniform float uAO;

// Texture Maps
uniform sampler2D uAlbedoMap;     uniform bool uHasAlbedoMap;
uniform sampler2D uNormalMap;     uniform bool uHasNormalMap;
uniform sampler2D uMetallicMap;   uniform bool uHasMetallicMap;
uniform sampler2D uRoughnessMap;  uniform bool uHasRoughnessMap;
uniform sampler2D uAOMap;         uniform bool uHasAOMap;
uniform sampler2D uHeightMap;     uniform bool uHasHeightMap;
uniform float     uHeightScale;
uniform bool      uUsePOM;

uniform vec4        uClipPlane;

// --- Parallax Mapping ---
vec2 ParallaxMapping(vec2 texCoords, vec3 viewDir)
{
    const float minLayers = 32.0;
    const float maxLayers = 128.0;
    float numLayers = mix(maxLayers, minLayers, abs(dot(vec3(0.0, 0.0, 1.0), viewDir)));
    float layerDepth = 1.0 / numLayers;
    float currentLayerDepth = 0.0;
    
    vec2 P = (viewDir.xy / max(viewDir.z, 0.02)) * uHeightScale * 0.5; 
    P.y = -P.y; 
    
    vec2 deltaTexCoords = P / numLayers;
    vec2 currentTexCoords = texCoords;
    float currentDepthMapValue = 1.0 - textureLod(uHeightMap, currentTexCoords, 0.0).r;
      
    while(currentLayerDepth < currentDepthMapValue)
    {
        currentTexCoords -= deltaTexCoords;
        currentDepthMapValue = 1.0 - textureLod(uHeightMap, currentTexCoords, 0.0).r;  
        currentLayerDepth += layerDepth;  
    }
    
    int binarySearchCount = 12;
    for (int i = 0; i < binarySearchCount; i++) {
        deltaTexCoords /= 2.0;
        layerDepth /= 2.0;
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

void main()
{
    if (dot(vec4(vWorldPos, 1.0), uClipPlane) < -0.001) discard;

    vec2 texCoord = vTexCoord;

    if (uHasHeightMap && uUsePOM) {
        vec3 vTS = normalize(vTangentCamPos - vTangentPos);
        texCoord = ParallaxMapping(vTexCoord, vTS);
    }
    
    vec3 albedo     = uHasAlbedoMap    ? pow(texture(uAlbedoMap, texCoord).rgb, vec3(2.2)) * pow(uAlbedoColor.rgb, vec3(2.2)) * vColor.rgb : uAlbedoColor.rgb;
    
    vec3 N;
    if (uHasNormalMap) {
        vec3 tangentNormal = texture(uNormalMap, texCoord).rgb * 2.0 - 1.0;
        N = normalize(vTBN * tangentNormal);
    } else {
        N = normalize(vNormal);
    }

    float metallic  = texture(uMetallicMap, texCoord).r;
    float roughness = texture(uRoughnessMap, texCoord).r;
    float ao        = uHasAOMap        ? texture(uAOMap, texCoord).r        : uAO;

    // Optional Depth-based Ambient Occlusion
    if (uHasHeightMap) {
        float depth = 1.0 - textureLod(uHeightMap, texCoord, 0.0).r;
        ao *= (1.0 - depth * 0.8); 
    }

    // Output MRT - Packed Layout
    // 1: Albedo (RGB) + Roughness (A)
    gAlbedoRough = vec4(albedo, roughness);
    
    // 2: Normal (RGB) + Metallic (A)
    gNormalMetallic = vec4(normalize(N), metallic);

    // 3: Velocity (RG) + AO (B)
    vec2 vel = vec2(0.0);
    if (vCurrentPos.w > 0.0001 && vPrevPos.w > 0.0001) {
        vec2 a = (vCurrentPos.xy / vCurrentPos.w);
        vec2 b = (vPrevPos.xy / vPrevPos.w);
        vel = (a - b) * 0.5; 
        vel.y = -vel.y; // Match Vulkan compute UV space (Y points down)
    }
    if (length(vel) < 0.001 || any(isnan(vel)) || any(isinf(vel))) vel = vec2(0.0);
    
    gVelocityAO = vec4(vel, ao, 1.0);
}
