#version 330 core
in vec3 vWorldPos;
in vec3 vNormal;
in vec2 vTexCoord;
in vec4 vColor;
in mat3 vTBN;

out vec4 FragColor;

uniform vec4 uColor;

// Textures
uniform sampler2D uDiffuseTex;
uniform bool uHasDiffuseTex;
uniform sampler2D uNormalMap;
uniform bool uHasNormalMap;
uniform vec4 uClipPlane;

void main()
{
    // Manual fragment-side clipping check (Safeguard)
    if (dot(vec4(vWorldPos, 1.0), uClipPlane) < -0.001) discard;

    // Determine normal (use normal map if available)
    vec3 normal;
    if (uHasNormalMap)
    {
        vec3 mapNormal = texture(uNormalMap, vTexCoord).rgb;
        mapNormal = mapNormal * 2.0 - 1.0; // Remap from [0,1] to [-1,1]
        normal = normalize(vTBN * mapNormal);
    }
    else
    {
        normal = normalize(vNormal);
    }

    // Basic ambient + directional lighting
    vec3 lightDir = normalize(vec3(0.5, 1.0, 0.7));
    float diff = max(dot(normal, lightDir), 0.0);
    
    vec3 ambient = vec3(0.2, 0.2, 0.2);
    vec3 diffuse = vec3(0.8, 0.8, 0.8) * diff;
    
    // Sample diffuse texture or use white
    vec4 texColor = vec4(1.0);
    if (uHasDiffuseTex)
    {
        texColor = texture(uDiffuseTex, vTexCoord);
    }
    
    FragColor = vec4(ambient + diffuse, 1.0) * texColor * vColor * uColor;
}
